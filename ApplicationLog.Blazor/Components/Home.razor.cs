using Applications;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.JSInterop;
using System.Globalization;

namespace ApplicationLog.Components;

public partial class Home : IAsyncDisposable
{
    [Inject]
    private ApplicationFiles Files { get; set; } = default!;

    [Inject]
    private IJSRuntime JS { get; set; } = default!;

    private const int MinZoom = 50;
    private const int MaxZoom = 200;
    private const int DefaultZoom = 100;
    private const int ZoomStep = 25;
    private const string TreePane = "tree";
    private const string PreviewPane = "preview";

    private BrowserSession _state = new();
    private readonly HashSet<string> _expandedFolders = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _searchExpandedFolders = new(StringComparer.OrdinalIgnoreCase);
    private ElementReference _searchInput;
    private ElementReference _freeTextInput;
    private HashSet<string>? _searchPaths;
    private string? _searchError;
    private CancellationTokenSource? _searchDelay;
    private FileEntry[] _entries = [];
    private FileEntry? _selected;
    private FileEntry? _uploadFolder;
    private int? _folderCount;
    private int _treeVersion;
    private int _fileRevision;
    private FolderWatcher? _folderWatcher;
    private bool _disposed;
    private string? _rootError;
    private string? _folderOpenError;
    private string? _openError;
    private ElementReference _tree;
    private ElementReference _preview;
    private IJSObjectReference? _sessionModule;
    private DotNetObjectReference<Home>? _interop;
    private bool _attached;
    private bool _savePending;
    private bool _focusTreeSelection;
    private bool _revealTreeSelection;

    private FileEntry[] VisibleEntries => ApplicationFiles.FilterBySearchPaths(_entries, _searchPaths);

    private string Theme
    {
        get => _state.DarkMode ? "dark" : "light";
        set
        {
            _state.DarkMode = value == "dark";
            _savePending = true;
        }
    }

    private string Query => (_state.FreeText ?? "").Trim();
    private bool Searching => Query.Length > 0 || !string.IsNullOrWhiteSpace(SearchText);
    private string SearchText => _state.SearchText ?? "";
    private bool SortDescending => _state.SortDescending ?? _state.SortByDate;
    private IReadOnlySet<string> VisibleExpandedFolders =>
        _searchPaths is null ? _expandedFolders : _searchExpandedFolders;

    private bool _restoringStartup = true;
    private int _refreshes;

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        try
        {
            if (firstRender)
            {
                StartWatching();
                _sessionModule = await JS.InvokeAsync<IJSObjectReference>("import", "./application-session.js");
                BrowserSession? saved = await _sessionModule.InvokeAsync<BrowserSession?>("load", Files.Root);
                if (saved is not null)
                    await Restore(saved);
                else
                    ReadRoot();

                return;
            }

            if (_sessionModule is null)
                return;

            if (!_attached)
            {
                _interop ??= DotNetObjectReference.Create(this);
                await _sessionModule.InvokeVoidAsync("attach", Files.Root, _tree, _preview, _interop);
                _attached = true;
            }

            if (_revealTreeSelection)
            {
                _revealTreeSelection = false;
                await _sessionModule.InvokeVoidAsync("revealSelectedTreeRow", _tree, _focusTreeSelection);
                _focusTreeSelection = false;
            }

            if (_savePending)
            {
                _savePending = false;
                _state.SearchExpandedFolders = _searchExpandedFolders.ToArray();
                await _sessionModule.InvokeVoidAsync("save", Files.Root, _state);
            }
        }
        catch (JSDisconnectedException)
        {
        }
        catch (JSException)
        {
            // Browser storage can be unavailable without preventing browsing.
            if (firstRender)
                ReadRoot();
        }
        finally
        {
            if (firstRender && !_disposed)
            {
                _restoringStartup = false;
                StateHasChanged();
            }
        }
    }

    private void RestoreSearchExpansion(string[]? saved)
    {
        if (_searchPaths is null)
            return;

        if (saved is not null)
        {
            _searchExpandedFolders.Clear();
            _searchExpandedFolders.UnionWith(saved.Where(path => RejectedGroup.IsKey(path) || _searchPaths.Contains(path)));
            return;
        }

        // Older sessions only recorded the selected search result.
        string? path = _state.SelectedTreePath;
        if (path is null || !_searchPaths.Contains(path))
            return;

        string? parent = Path.GetDirectoryName(path);
        while (!string.IsNullOrEmpty(parent))
        {
            _searchExpandedFolders.Add(parent);
            parent = Path.GetDirectoryName(parent);
        }
    }

    private async Task Restore(BrowserSession saved)
    {
        _state = saved;
        _state.TreeZoom = Math.Clamp(saved.TreeZoom, MinZoom, MaxZoom);
        _state.PreviewZoom = Math.Clamp(saved.PreviewZoom, MinZoom, MaxZoom);
        _expandedFolders.UnionWith(saved.ExpandedFolders ?? []);
        ReadRoot();
        if (!await QueueSearch(debounce: false))
            return;

        SetTreeSelection(TryDescribe(saved.SelectedTreePath));
        RestoreSearchExpansion(saved.SearchExpandedFolders);
        _selected = TryDescribe(saved.PreviewPath);
        _state.PreviewPath = _selected?.RelativePath;
        if (_selected is { IsFolder: false } document)
        {
            RevealPreviewDocument(document);

            _focusTreeSelection = true;
        }
    }

    private void RevealPreviewDocument(FileEntry document)
    {
        SetTreeSelection(document);
        HashSet<string> expanded = _searchPaths is null ? _expandedFolders : _searchExpandedFolders;
        _searchPaths?.Add(document.RelativePath);
        string? parent = Path.GetDirectoryName(document.RelativePath);
        while (!string.IsNullOrEmpty(parent))
        {
            AddExpandedAncestor(expanded, parent);
            _searchPaths?.Add(parent);
            parent = Path.GetDirectoryName(parent);
        }

        _revealTreeSelection = true;
    }

    private void StartWatching() =>
        _folderWatcher ??= FolderWatcher.TryStart(Files.Root, () => _ = InvokeAsync(RefreshWatchedTree));

    private Task RefreshWatchedTree() => WithRefreshProgress(RefreshWatchedViewAsync);

    private async Task WithRefreshProgress(Func<Task> refresh)
    {
        _refreshes++;
        try
        {
            StateHasChanged();
            await Task.Yield();
            if (!_disposed)
                await refresh();
        }
        finally
        {
            _refreshes--;
            if (!_disposed)
                StateHasChanged();
        }
    }

    private async Task RefreshWatchedViewAsync()
    {
        if (_disposed)
            return;

        ReadRoot();
        if (_searchDelay is null && Searching)
            await QueueSearch(debounce: false, preserveExpansion: true);

        if (_state.SelectedTreePath is not null && TryDescribe(_state.SelectedTreePath) is null)
        {
            SetTreeSelection(null);
            _savePending = true;
        }

        _fileRevision++;
        StateHasChanged();
    }

    private async Task TreeEdited()
    {
        if (_selected is not null && TryDescribe(_selected.RelativePath) is null)
        {
            _selected = null;
            _state.PreviewPath = null;
            _savePending = true;
        }

        await RefreshWatchedTree();
    }

    private Task Refresh() => WithRefreshProgress(RefreshViewAsync);

    private async Task RefreshViewAsync()
    {
        StartWatching();
        _rootError = null;
        _folderOpenError = null;
        _openError = null;
        _treeVersion++;
        _searchDelay?.Cancel();
        ReadRoot();
        if (!await QueueSearch(debounce: false))
            return;

        SetTreeSelection(TryDescribe(_state.SelectedTreePath));
        _selected = TryDescribe(_state.PreviewPath);
        _state.PreviewPath = _selected?.RelativePath;
        _revealTreeSelection = true;
        _savePending = true;
    }

    private void ReadRoot()
    {
        _rootError = null;
        _folderCount = null;
        try
        {
            _entries = Files.List("", _state.SortByDate, _state.SortDescending);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _entries = [];
            _rootError = "The Applications folder could not be read. Check the folder path and permissions.";

            return;
        }

        try
        {
            _folderCount = Files.CountFolders();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Root items can still be browsed if the folder count is unavailable.
        }
    }

    private void SetTreeSelection(FileEntry? entry)
    {
        _state.SelectedTreePath = entry?.RelativePath;
        _uploadFolder = entry is { IsFolder: true } ? entry : null;
    }

    private FileEntry? TryDescribe(string? path)
    {
        if (path is null)
            return null;

        try
        {
            return Files.Describe(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    private Task SearchChanged(ChangeEventArgs args)
    {
        _state.SearchText = args.Value as string ?? "";
        _savePending = true;
        return QueueSearch(cleared: _state.SearchText.Length == 0);
    }

    private Task FreeTextChanged(ChangeEventArgs args)
    {
        _state.FreeText = args.Value as string ?? "";
        _savePending = true;

        return QueueSearch(cleared: _state.FreeText.Length == 0);
    }

    private async Task<bool> QueueSearch(bool debounce = true, bool preserveExpansion = false, bool cleared = false)
    {
        _searchDelay?.Cancel();
        using CancellationTokenSource delay = new();
        _searchDelay = delay;
        try
        {

            HashSet<string>? matches = null;
            if (Searching && _rootError is null)
            {
                StateHasChanged();
                if (debounce)
                    await Task.Delay(250, delay.Token);

                string name = SearchText.Trim();
                string query = Query;
                matches = await Task.Run(() => Files.SearchTree(name, query, delay.Token), delay.Token);
                delay.Token.ThrowIfCancellationRequested();
            }
            if (cleared && !Searching)
            {
                StateHasChanged();
                await Task.Yield();
                delay.Token.ThrowIfCancellationRequested();
            }
            ApplySearch(preserveExpansion, matches, cleared);
            if (debounce)
                _savePending = true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (!delay.IsCancellationRequested)
                _searchError = "The Applications folder could not be searched.";
        }
        catch (OperationCanceledException) when (delay.IsCancellationRequested)
        {
            return false;
        }
        finally
        {
            if (ReferenceEquals(_searchDelay, delay))
                _searchDelay = null;
        }

        return !delay.IsCancellationRequested;
    }

    private Task ClearFreeText() => FreeTextChanged(new ChangeEventArgs { Value = "" });

    private Task ClearSearch() => SearchChanged(new ChangeEventArgs { Value = "" });

    private void ApplySearch(bool preserveExpansion, HashSet<string>? result, bool cleared)
    {
        if (!preserveExpansion)
            _searchExpandedFolders.Clear();

        _searchError = null;
        _searchPaths = result;
        if (cleared)
        {
            HashSet<string> expanded = Searching ? _searchExpandedFolders : _expandedFolders;
            expanded.Clear();
            FileEntry? active = TryDescribe(_state.SelectedTreePath) ?? _selected;
            if (active is not null)
            {
                SetTreeSelection(active);
                result?.Add(active.RelativePath);
                string? folder = active.IsFolder ? active.RelativePath : Path.GetDirectoryName(active.RelativePath);
                while (!string.IsNullOrEmpty(folder))
                {
                    AddExpandedAncestor(expanded, folder);
                    result?.Add(folder);
                    folder = Path.GetDirectoryName(folder);
                }
                _focusTreeSelection = true;
                _revealTreeSelection = true;
            }
            _state.ExpandedFolders = _expandedFolders.ToArray();
            return;
        }
        if (_rootError is not null || !Searching)
            return;

        if (result is not null && !preserveExpansion)
            foreach (string path in result)
            {
                string? parent = Path.GetDirectoryName(path);
                _searchExpandedFolders.Add(RejectedGroup.In(parent));
                if (!string.IsNullOrEmpty(parent) && Query.Length > 0)
                    _searchExpandedFolders.Add(parent);
            }

        if (result is not null && !string.IsNullOrWhiteSpace(SearchText) && _selected is { IsFolder: false } document)
            RevealPreviewDocument(document);
    }

    private void ToggleFolder(FileEntry folder)
    {
        if (string.IsNullOrEmpty(Path.GetDirectoryName(folder.RelativePath)))
        {
            SelectFolder(folder);
            return;
        }

        SelectFolder(folder);
        HashSet<string> expanded = _searchPaths is null ? _expandedFolders : _searchExpandedFolders;
        if (!expanded.Remove(folder.RelativePath))
            ExpandFolder(expanded, folder.RelativePath);

        _state.ExpandedFolders = _expandedFolders.ToArray();
        _revealTreeSelection = true;
        _savePending = true;
    }

    private void AddExpandedAncestor(HashSet<string> expanded, string path)
    {
        expanded.Add(path);
        if (Files.Library.HasRejection(path))
            expanded.Add(RejectedGroup.In(Path.GetDirectoryName(path)));
    }

    private void ToggleGroup(string key)
    {
        HashSet<string> expanded = Searching ? _searchExpandedFolders : _expandedFolders;
        if (!expanded.Remove(key))
            ExpandFolder(expanded, key);
        _state.ExpandedFolders = _expandedFolders.ToArray();
        _savePending = true;
    }

    private void ExpandFolder(HashSet<string> expanded, string path)
    {
        string? parent = Path.GetDirectoryName(path);
        expanded.RemoveWhere(other => string.Equals(Path.GetDirectoryName(other), parent, StringComparison.OrdinalIgnoreCase));
        expanded.Add(path);
        if (!RejectedGroup.IsKey(path) && Files.Library.HasRejection(path))
            expanded.Add(RejectedGroup.In(parent));
    }

    [JSInvokable]
    public Task SelectTreeRow(string path) => InvokeAsync(() =>
    {
        if (_searchPaths is not null && !_searchPaths.Contains(path))
            return;

        FileEntry? entry = TryDescribe(path);
        if (entry is null)
            return;

        if (entry.IsFolder)
        {
            SetTreeSelection(entry);
            _savePending = true;
            if (string.IsNullOrEmpty(Path.GetDirectoryName(entry.RelativePath)))
            {
                _openError = null;
                _selected = null;
                _state.PreviewPath = null;
            }
        }
        else
        {
            Select(entry);
        }

        _revealTreeSelection = true;
        StateHasChanged();
    });

    [JSInvokable]
    public Task SelectStartupFolder(string path) => InvokeAsync(() =>
    {
        if (TryDescribe(path) is { IsFolder: true } folder)
        {
            SelectFolder(folder);
            StateHasChanged();
        }
    });

    [JSInvokable]
    public Task ToggleTreeRow(string path) => InvokeAsync(() =>
    {
        if (TryDescribe(path) is not { IsFolder: true } folder)
            return;

        if (!string.IsNullOrEmpty(Path.GetDirectoryName(path)))
            ToggleFolder(folder);
        else
        {
            HashSet<string> expanded = _searchPaths is null ? _expandedFolders : _searchExpandedFolders;
            if (!expanded.Remove(path))
                ExpandFolder(expanded, path);

            _state.ExpandedFolders = _expandedFolders.ToArray();
            _savePending = true;
        }

        StateHasChanged();
    });

    private void SelectFolder(FileEntry folder)
    {
        SetTreeSelection(folder);
        _savePending = true;
        if (!string.IsNullOrEmpty(Path.GetDirectoryName(folder.RelativePath)))
            return;

        if (_searchPaths is null)
        {
            ExpandFolder(_expandedFolders, folder.RelativePath);
            _state.ExpandedFolders = _expandedFolders.ToArray();
        }
        else
        {
            ExpandFolder(_searchExpandedFolders, folder.RelativePath);
        }

        _focusTreeSelection = true;
        _revealTreeSelection = true;
        _openError = null;
        _selected = null;
        _state.PreviewPath = null;
    }

    private void Select(FileEntry entry)
    {
        SetTreeSelection(entry);
        _state.PreviewPath = entry.RelativePath;
        _selected = entry;
        _openError = null;
        _savePending = true;
    }

    private void ChangeSort(bool sortByDate)
    {
        _revealTreeSelection = true;
        if (_state.SortByDate == sortByDate)
            return;

        _state.SortByDate = sortByDate;
        ReadRoot();
        _savePending = true;
    }

    private void ChangeDirection(bool descending)
    {
        _revealTreeSelection = true;
        if (_state.SortDescending == descending)
            return;

        _state.SortDescending = descending;
        ReadRoot();
        _savePending = true;
    }

    [JSInvokable]
    public Task ChangeZoom(string pane, int step) => InvokeAsync(() =>
    {
        if (pane == TreePane)
        {
            _state.TreeZoom = NextZoom(_state.TreeZoom, step);
            _revealTreeSelection = true;
        }
        else if (pane == PreviewPane && _selected is not null)
            _state.PreviewZoom = NextZoom(_state.PreviewZoom, step);
        else
            return;

        _savePending = true;
        StateHasChanged();
    });

    private static int NextZoom(int current, int step) =>
        step == 0 ? DefaultZoom : Math.Clamp(current + Math.Sign(step) * ZoomStep, MinZoom, MaxZoom);

    private static string ZoomStyle(int percent) =>
        $"zoom:{(percent / 100.0).ToString(CultureInfo.InvariantCulture)}";

    private string FullPath(FileEntry entry) => Path.GetFullPath(entry.RelativePath, Files.Root);

    private void OpenRoot()
    {
        try
        {
            Files.OpenRootOnDesktop();
            _folderOpenError = null;
        }
        catch (InvalidOperationException ex)
        {
            _folderOpenError = ex.Message;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            _folderOpenError = "Windows could not open the Applications folder.";
        }
    }

    private void OpenSelected()
    {
        if (_selected is null)
            return;

        try
        {
            Files.OpenOnDesktop(_selected.RelativePath);
            _openError = null;
        }
        catch (InvalidOperationException ex)
        {
            _openError = ex.Message;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            _openError = "Windows could not open this file. Check that it still exists and has a default app.";
        }
    }

    public async ValueTask DisposeAsync()
    {
        _disposed = true;
        _folderWatcher?.Dispose();
        _searchDelay?.Cancel();
        try
        {
            if (_sessionModule is not null)
            {
                if (_attached)
                    await _sessionModule.InvokeVoidAsync("detach", Files.Root, _tree);
                await _sessionModule.DisposeAsync();
            }
        }
        catch (JSDisconnectedException)
        {
        }
        catch (JSException)
        {
        }
        finally
        {
            _interop?.Dispose();
        }
    }
}