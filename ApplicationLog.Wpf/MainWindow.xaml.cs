using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Applications;

namespace ApplicationLog.Wpf;

public partial class MainWindow : Window
{
    private const int MinimumZoom = 50;
    private const int DefaultZoom = 100;
    private const int MaximumZoom = 200;
    private const int ZoomStep = 25;

    private readonly Library _library;
    private readonly ResourceDictionary _palette;
    private readonly string? _sessionPath;
    private readonly object _unloaded = new();
    private readonly object _folderMessage = new();
    private readonly object _emptyPreview;
    private readonly DispatcherTimer _searchTimer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private HashSet<string>? _searchPaths;
    private HashSet<string>? _expandedBeforeSearch;
    private string? _selectionBeforeSearch;
    private int _searchVersion;
    private CancellationTokenSource? _activeSearch;
    private bool? _sortDescending;
    private bool _syncingSortDirection;
    private TreeViewItem? _root;
    private Entry? _selected;
    private FolderWatcher? _folderWatcher;
    private bool _restoringStartup = true;
    private bool _focusAfterClear;
    private int _updates;
    private bool _watchRefreshPending;
    private bool _closed;
    private bool _updatingTree;
    private Point? _pathClickStart;
    private int _treeZoom = DefaultZoom;
    private int _previewZoom = DefaultZoom;

    public MainWindow(Library library) : this(library, WindowSession.GetPath(library.Root))
    {
    }

    internal MainWindow(Library library, string? sessionPath, Func<string, bool>? confirmDeletion = null)
    {
        _library = library;
        _confirmDeletion = confirmDeletion ?? (message => MessageBox.Show(this, message, "Confirm deletion",
            MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes);
        _sessionPath = sessionPath;
        InitializeComponent();
        _palette = Resources.MergedDictionaries[0];
        FileTree.SizeChanged += (_, _) => RevealSelectedTreeRow();
        _emptyPreview = PreviewPane.Content;
        _searchTimer.Tick += SearchTimerTick;
        RootPath.Text = library.Root;
        WindowSession session = WindowSession.Load(_sessionPath);
        ThemeSelector.SelectedIndex = session.DarkMode ? 1 : 0;
        if (session.DarkMode)
            ApplyTheme();

        ThemeSelector.SelectionChanged += (_, _) => ApplyTheme();
        RestoreWindowLayout(session);
        if (session.SortIndex == 1)
            SortByDate.IsChecked = true;
        _sortDescending = session.SortDescending;
        UpdateSortDirectionControls();
        SetTreeZoom(session.TreeZoom ?? DefaultZoom);
        _previewZoom = Math.Clamp(session.PreviewZoom ?? DefaultZoom, MinimumZoom, MaximumZoom);
        bool hasSession = File.Exists(sessionPath);
        if (hasSession)
            StartupProgress.Visibility = Visibility.Visible;
        else
            InitializeTree(session);

        Loaded += async (_, _) =>
        {
            try
            {
                if (hasSession)
                {
                    // Let the window and progress bar paint before loading folders and previews.
                    await Dispatcher.Yield(DispatcherPriority.Background);
                    if (_closed)
                        return;

                    InitializeTree(session);
                }

                int version = _searchVersion;
                if (Searching)
                    await SearchAsync(TreeSearch.Text.Trim(), version, session);

                await Dispatcher.InvokeAsync(() =>
                {
                    if (_closed || version != _searchVersion)
                        return;

                    RestoreScrollPositions(session);
                    FocusStartupSelection(_selected is { Folder: false } preview ? preview.Path : session.TreePath);
                }, DispatcherPriority.ContextIdle);
            }
            finally
            {
                StartupProgress.Visibility = Visibility.Collapsed;
                _restoringStartup = false;
                if (!_closed && _watchRefreshPending)
                {
                    _watchRefreshPending = false;
                    RefreshWatchedTree();
                }
            }
        };
    }

    private void ApplyTheme()
    {
        bool dark = ThemeSelector.SelectedIndex == 1;
        string palette = dark ? "Dark" : "Light";
        _palette.Source = new Uri($"/ApplicationLog.Wpf;component/Themes/{palette}.xaml", UriKind.Relative);
#pragma warning disable WPF0001 // WPF exposes per-window Fluent theming through this API.
        ThemeMode = dark ? System.Windows.ThemeMode.Dark : System.Windows.ThemeMode.None;
#pragma warning restore WPF0001
    }

    private void InitializeTree(WindowSession session)
    {
        StartWatching();
        RefreshTree();
        FreeTextSearch.Text = session.FreeText ?? "";
        RestoreSession(session);
        TreeSearch.Text = session.SearchText ?? "";
        _searchTimer.Stop();
    }

    private string? SelectedTreePath => FileTree.SelectedItem is TreeViewItem { Tag: Entry entry }
        ? entry.Path
        : null;

    private void RestoreSession(WindowSession session)
    {
        if (_root is null)
            return;

        _updatingTree = true;
        try
        {
            if (session.PreviewPath is string previewPath)
            {
                try
                {
                    Entry entry = _library.Describe(previewPath);
                    ShowPreview(entry);
                    DocumentPreviews.RestoreWorksheet(PreviewPane.Content as FrameworkElement, session.Worksheet);
                    if (PreviewPane.Content is PdfPreviewHost pdf)
                        pdf.RestorePosition(session.PdfPosition);
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
                {
                    // The previous document may have moved or been removed.
                }
            }

            if (session.ExpandedFolders is string[] expandedFolders)
            {
                _root.IsExpanded = expandedFolders.Contains(".", StringComparer.Ordinal);
                RestoreExpandedFolders(_root, expandedFolders.ToHashSet(StringComparer.Ordinal));
            }

            if (string.IsNullOrWhiteSpace(session.SearchText) && string.IsNullOrWhiteSpace(session.FreeText))
            {
                if (_selected is { Folder: false } preview)
                    RestoreTreePath(preview.Path);
                else if (session.TreePath is string treePath)
                {
                    if (session.ExpandedFolders is null || treePath == ".")
                        RestoreTreePath(treePath);
                    else
                        RestoreVisibleSelection(_root, treePath);
                }
            }
            else
            {
                RestoreVisibleSelection(_root, session.TreePathBeforeSearch);
            }
        }
        finally
        {
            _updatingTree = false;
        }
    }

    private void RestoreTreePath(string path)
    {
        TreeViewItem? item = _root;
        if (item is null)
            return;

        if (path != ".")
        {
            string relativePath = "";
            foreach (string part in path.Split(Path.DirectorySeparatorChar))
            {
                relativePath = Path.Combine(relativePath, part);
                if (!item.IsExpanded && item.Tag is Entry { Folder: true } folder)
                {
                    LoadChildren(item, folder);
                    item.IsExpanded = true;
                }

                TreeViewItem? group = item.Items.OfType<TreeViewItem>().FirstOrDefault(child => child.Tag is string);
                TreeViewItem? next = item.Items.OfType<TreeViewItem>().FirstOrDefault(child =>
                    child.Tag is Entry entry && entry.Path == relativePath);
                if (next is null && group is not null)
                {
                    next = group.Items.OfType<TreeViewItem>().FirstOrDefault(child =>
                        child.Tag is Entry entry && entry.Path == relativePath);
                    if (next is not null)
                        group.IsExpanded = true;
                }
                item = next;
                if (item is null)
                    return;
            }
        }

        item.IsSelected = true;
    }

    private void RestoreExpandedFolders(TreeViewItem item, HashSet<string> expanded)
    {
        if (item.Tag is string groupKey)
        {
            item.IsExpanded = expanded.Contains(groupKey);
            if (!item.IsExpanded)
                return;

            foreach (TreeViewItem child in item.Items.OfType<TreeViewItem>())
                RestoreExpandedFolders(child, expanded);
            return;
        }

        if (item.Tag is not Entry { Folder: true } folder || !expanded.Contains(folder.Path))
            return;

        if (!item.IsExpanded)
        {
            LoadChildren(item, folder);
            item.IsExpanded = true;
        }

        foreach (TreeViewItem child in item.Items.OfType<TreeViewItem>())
            RestoreExpandedFolders(child, expanded);
    }

    private static IEnumerable<TreeViewItem> ExpandedItems(TreeViewItem item)
    {
        if (!item.IsExpanded)
            yield break;

        if (item.Tag is string or Entry { Folder: true })
            yield return item;
        foreach (TreeViewItem child in item.Items.OfType<TreeViewItem>())
        foreach (TreeViewItem expanded in ExpandedItems(child))
            yield return expanded;
    }

    private static IEnumerable<string> ExpandedFolders(TreeViewItem item) =>
        ExpandedItems(item).Select(folder => folder.Tag is Entry entry ? entry.Path : (string)folder.Tag);

    private void FocusStartupSelection(string? savedPath)
    {
        if (_root is null)
            return;

        if (_selected is { Folder: false } preview && preview.Path == savedPath)
        {
            _updatingTree = true;
            try
            {
                RestoreTreePath(preview.Path);
                FileTree.UpdateLayout();
            }
            finally
            {
                _updatingTree = false;
            }
        }

        if (FileTree.SelectedItem is TreeViewItem selected && SelectedTreePath == savedPath)
        {
            selected.Focus();
            RevealSelectedTreeRow();
            return;
        }

        TreeViewItem folder = ExpandedItems(_root)
            .Where(item => item.Tag is Entry && !ReferenceEquals(item, _root))
            .OrderByDescending(item =>
            {
                string path = ((Entry)item.Tag).Path;

                return string.Equals(savedPath, path, StringComparison.OrdinalIgnoreCase) ||
                    savedPath?.StartsWith(path + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) == true;
            })
            .ThenByDescending(item => ((Entry)item.Tag).Path.Count(character => character == Path.DirectorySeparatorChar))
            .FirstOrDefault() ?? _root;

        folder.IsSelected = true;
        if (folder.IsSelected)
            folder.Focus();
        if (folder.IsSelected && folder.Tag is Entry startupEntry && IsTopFolder(startupEntry) && SaveDraft())
            SelectTopFolder(folder);
        RevealSelectedTreeRow();
    }

    private void RestoreWindowLayout(WindowSession session)
    {
        if (session.TreeWidthShare is double share && share is > 0 and < 1)
        {
            TreeColumn.Width = new GridLength(share, GridUnitType.Star);
            PreviewColumn.Width = new GridLength(1 - share, GridUnitType.Star);
        }

        if (session.WindowWidth is double width && double.IsFinite(width) && width >= MinWidth &&
            session.WindowHeight is double height && double.IsFinite(height) && height >= MinHeight)
        {
            Width = Math.Min(width, Math.Max(MinWidth, SystemParameters.VirtualScreenWidth));
            Height = Math.Min(height, Math.Max(MinHeight, SystemParameters.VirtualScreenHeight));
        }

        if (session.WindowLeft is double left && double.IsFinite(left) &&
            session.WindowTop is double top && double.IsFinite(top))
        {
            Left = Math.Clamp(left, SystemParameters.VirtualScreenLeft,
                SystemParameters.VirtualScreenLeft + Math.Max(0, SystemParameters.VirtualScreenWidth - Width));
            Top = Math.Clamp(top, SystemParameters.VirtualScreenTop,
                SystemParameters.VirtualScreenTop + Math.Max(0, SystemParameters.VirtualScreenHeight - Height));
        }

        if (session.Maximized)
            WindowState = WindowState.Maximized;
    }

    private void RestoreScrollPositions(WindowSession session)
    {
        RestoreScroll(FindScrollViewer(FileTree), session.TreeHorizontalOffset, session.TreeVerticalOffset);
        if (session.PreviewPath == _selected?.Path)
            RestoreScroll(FindScrollViewer(PreviewPane), session.PreviewHorizontalOffset, session.PreviewVerticalOffset);
    }

    private static void RestoreScroll(ScrollViewer? viewer, double? horizontal, double? vertical)
    {
        if (viewer is null)
            return;

        if (horizontal is double x && double.IsFinite(x) && x >= 0)
            viewer.ScrollToHorizontalOffset(x);
        if (vertical is double y && double.IsFinite(y) && y >= 0)
            viewer.ScrollToVerticalOffset(y);
    }

    internal static ScrollViewer? FindScrollViewer(DependencyObject parent)
    {
        if (parent is ScrollViewer viewer)
            return viewer;

        for (int index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
        {
            ScrollViewer? child = FindScrollViewer(VisualTreeHelper.GetChild(parent, index));
            if (child is not null)
                return child;
        }

        return null;
    }

    private TreeSortOrder CurrentSort => SortByDate.IsChecked == true
        ? TreeSortOrder.DateModified
        : TreeSortOrder.Name;

    private void SearchChanged(object sender, TextChangedEventArgs e)
    {
        if (ClearSearchButton is not null)
            ClearSearchButton.IsEnabled = TreeSearch.Text.Length > 0;

        ScheduleSearch(TreeSearch.Text.Length == 0);
    }

    private void ClearSearch(object sender, RoutedEventArgs e)
    {
        TreeSearch.Clear();

    }

    private string FreeText => FreeTextSearch.Text.Trim();
    private bool Searching => TreeSearch.Text.Trim().Length > 0 || FreeText.Length > 0;

    private void ClearFreeText(object sender, RoutedEventArgs e)
    {
        FreeTextSearch.Clear();

    }

    private void FreeTextChanged(object sender, TextChangedEventArgs e)
    {
        if (ClearFreeTextButton is not null)
            ClearFreeTextButton.IsEnabled = FreeTextSearch.Text.Length > 0;

        if (_root is null)
            return;

        ScheduleSearch(FreeTextSearch.Text.Length == 0);
        if (FreeText.Length == 0 && _selected is Entry selected && SaveDraft())
            ShowPreview(selected);
    }

    private async void ScheduleSearch(bool cleared = false)
    {
        _activeSearch?.Cancel();
        int version = ++_searchVersion;
        _focusAfterClear = cleared && !_restoringStartup;
        _searchTimer.Stop();
        if (Searching)
            _searchTimer.Start();
        else if (_searchPaths is not null || _focusAfterClear)
            await WithUpdateProgress(() =>
            {
                if (version == _searchVersion)
                    ApplySearchResult(null);
                return Task.CompletedTask;
            });
    }

    private async Task WithUpdateProgress(Func<Task> update)
    {
        _updates++;
        if (!_restoringStartup)
        {
            ProgressCaption.Text = "Updating view…";
            StartupProgress.Visibility = Visibility.Visible;
        }
        try
        {
            await Dispatcher.Yield(DispatcherPriority.Background);
            if (!_closed)
                await update();
        }
        finally
        {
            if (--_updates == 0 && !_restoringStartup)
                StartupProgress.Visibility = Visibility.Collapsed;
        }
    }

    private async void SearchTimerTick(object? sender, EventArgs e)
    {
        _searchTimer.Stop();
        int version = _searchVersion;
        await WithUpdateProgress(() => version == _searchVersion
            ? SearchAsync(TreeSearch.Text.Trim(), version)
            : Task.CompletedTask);
    }

    private async Task<HashSet<string>> FindMatchesAsync(string query, string freeText)
    {
        _activeSearch?.Cancel();
        using CancellationTokenSource search = new();
        _activeSearch = search;
        CancellationToken token = search.Token;
        try
        {
            HashSet<string> matches = await Task.Run(() => _library.SearchTree(query, freeText, token), token);
            token.ThrowIfCancellationRequested();
            return matches;
        }
        finally
        {
            if (_activeSearch == search)
            {
                _activeSearch = null;
            }
        }
    }

    private async Task SearchAsync(string query, int version, WindowSession? session = null)
    {
        try
        {
            string freeText = FreeText;
            HashSet<string> matches = await FindMatchesAsync(query, freeText);
            if (version == _searchVersion)
            {
                ApplySearchResult(matches, session);
                if (freeText.Length > 0 && _selected is Entry selected && SaveDraft())
                    ShowPreview(selected);
            }
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            if (version == _searchVersion)
            {
                SearchMessage.Text = "The folder search could not be completed.";
                SearchMessage.Visibility = Visibility.Visible;
            }
        }
    }

    private void ApplySearchResult(HashSet<string>? matches, WindowSession? session = null)
    {
        if (_root?.Tag is not Entry root)
            return;

        SearchMessage.Visibility = Visibility.Collapsed;
        if (matches is null && _searchPaths is null && !_focusAfterClear)
            return;

        string? selection = SelectedTreePath;
        bool focusSelection = _focusAfterClear && session is null;
        _focusAfterClear = false;
        if (focusSelection)
            selection ??= _selected?.Path ?? _selectionBeforeSearch ?? ".";
        if (_searchPaths is null)
        {
            _expandedBeforeSearch = ExpandedFolders(_root).ToHashSet(StringComparer.OrdinalIgnoreCase);
            _selectionBeforeSearch = selection;
        }

        _selectionBeforeSearch = selection ?? _selectionBeforeSearch;
        if (session is not null)
        {
            _selectionBeforeSearch = session.TreePathBeforeSearch;
            selection = session.TreePath;
        }
        bool keepPreview = session is not null || TreeSearch.Text.Trim().Length > 0;
        if (!focusSelection && keepPreview && _selected is { Folder: false } preview)
        {
            selection = preview.Path;
            if (matches is not null)
                for (string? path = selection; !string.IsNullOrEmpty(path); path = Path.GetDirectoryName(path))
                    matches.Add(path);
        }
        if (focusSelection && matches is not null)
            for (string? path = selection; !string.IsNullOrEmpty(path); path = Path.GetDirectoryName(path))
                matches.Add(path);

        _searchPaths = matches;
        // Restoring the selected path opens its ancestors without reopening old branches.
        HashSet<string>? expanded = session is not null
            ? (session.FilteredExpandedFolders ?? session.ExpandedFolders)?.ToHashSet(StringComparer.Ordinal)
            : matches is null && !focusSelection ? _expandedBeforeSearch : null;

        if (session is null && !focusSelection && FreeText.Length > 0 && matches is not null)
        {
            expanded = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "." };
            foreach (string path in matches)
            {
                string? parent = Path.GetDirectoryName(path);
                expanded.Add(RejectedGroup.In(parent));
                if (!string.IsNullOrEmpty(parent))
                    expanded.Add(parent);
            }
        }

        _updatingTree = true;
        try
        {
            FileTree.Items.Clear();
            _root = CreateItem(root);
            FileTree.Items.Add(_root);
            if (matches is not null || expanded?.Contains(".") == true)
            {
                _root.IsExpanded = true;
                LoadChildren(_root, root);
                if (expanded is not null)
                    RestoreExpandedFolders(_root, expanded);
            }

            selection ??= _selectionBeforeSearch;
            if (selection is not null && (matches is null || selection == "." ||
                ((focusSelection || session is not null || (keepPreview && selection == _selected?.Path) || string.IsNullOrEmpty(Path.GetDirectoryName(selection))) && matches.Contains(selection))))
            {
                RestoreTreePath(selection);
                if (focusSelection &&
                    FileTree.SelectedItem is TreeViewItem { IsExpanded: false, Tag: Entry { Folder: true } folder } selected)
                {
                    LoadChildren(selected, folder);
                    selected.IsExpanded = true;
                }
                if (focusSelection && FileTree.SelectedItem is TreeViewItem active)
                {
                    FileTree.UpdateLayout();
                    active.Focus();
                }
                if (session is null)
                    RevealSelectedTreeRow();
            }
        }
        finally
        {
            _updatingTree = false;
        }

        if (matches is null)
        {
            _expandedBeforeSearch = null;
            _selectionBeforeSearch = null;
        }
    }

    private void StartWatching() =>
        _folderWatcher ??= FolderWatcher.TryStart(_library.Root, () => Dispatcher.InvokeAsync(RefreshWatchedTree));

    private async void RefreshWatchedTree()
    {
        if (_closed)
            return;

        if (_restoringStartup)
        {
            _watchRefreshPending = true;
            return;
        }

        await WithUpdateProgress(RefreshWatchedViewAsync);
    }

    private async Task RefreshWatchedViewAsync()
    {
        string query = TreeSearch.Text.Trim();
        if (Searching)
        {
            int version = ++_searchVersion;
            try
            {
                string freeText = FreeText;
                HashSet<string> matches = await FindMatchesAsync(query, freeText);
                if (version != _searchVersion || _closed)
                    return;

                if (_selected is { Folder: false } preview && SelectedTreePath == preview.Path && File.Exists(Path.Combine(_library.Root, preview.Path)))
                    for (string? path = preview.Path; !string.IsNullOrEmpty(path); path = Path.GetDirectoryName(path))
                        matches.Add(path);

                if (_searchPaths is null)
                    ApplySearchResult(matches);
                else
                    _searchPaths = matches;
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (version != _searchVersion || _closed)
                    return;

                SearchMessage.Text = "The folder search could not be completed.";
                SearchMessage.Visibility = Visibility.Visible;
            }
        }

        RefreshTree(preserveView: true);
    }

    private static IEnumerable<TreeViewItem> TreeRows(TreeViewItem parent)
    {
        yield return parent;
        if (!parent.IsExpanded)
            yield break;

        foreach (TreeViewItem child in parent.Items.OfType<TreeViewItem>())
        foreach (TreeViewItem row in TreeRows(child))
            yield return row;
    }

    private static Dictionary<string, double> CaptureVisibleRows(TreeViewItem root, ScrollViewer scroll)
    {
        Dictionary<string, double> rows = new();
        foreach (TreeViewItem row in TreeRows(root))
        {
            if (row.Tag is not Entry entry || row.Header is not FrameworkElement header || !header.IsVisible)
                continue;

            double top = header.TranslatePoint(new Point(), scroll).Y;
            if (top >= scroll.ViewportHeight)
                break;

            if (top + header.ActualHeight > 0)
                rows.Add(entry.Path, top);
        }

        return rows;
    }

    private static double RestoredVerticalOffset(TreeViewItem root, ScrollViewer scroll,
        Dictionary<string, double> before, double fallback)
    {
        List<double> offsets = [];
        foreach (TreeViewItem row in TreeRows(root))
        {
            if (row.Tag is Entry entry && before.TryGetValue(entry.Path, out double previous) &&
                row.Header is FrameworkElement { IsVisible: true } header)
                offsets.Add(scroll.VerticalOffset + header.TranslatePoint(new Point(), scroll).Y - previous);
        }

        offsets.Sort();

        return offsets.Count == 0 ? fallback : offsets[offsets.Count / 2];
    }

    private void RefreshTree(bool preserveView = false)
    {
        string? treePath = SelectedTreePath;
        HashSet<string>? expanded = preserveView && _root is not null
            ? ExpandedFolders(_root).ToHashSet(StringComparer.OrdinalIgnoreCase) : null;
        bool restoreFocus = preserveView && FileTree.IsKeyboardFocusWithin;
        ScrollViewer? scroll = preserveView ? FindScrollViewer(FileTree) : null;
        double vertical = scroll?.VerticalOffset ?? 0;
        double horizontal = scroll?.HorizontalOffset ?? 0;
        Dictionary<string, double>? visibleRows = vertical > 0 && scroll is not null && _root is not null
            ? CaptureVisibleRows(_root, scroll) : null;
        _updatingTree = true;
        try
        {
            FileTree.Items.Clear();
            _root = null;
            FolderCount.Text = "";
            FolderMessage.Visibility = Visibility.Collapsed;
            try
            {
                Entry root = _library.Describe(".");
                if (!root.Folder)
                    throw new IOException();

                TreeViewItem rootItem = CreateItem(root);
                _root = rootItem;
                FileTree.Items.Add(rootItem);
                rootItem.IsExpanded = expanded?.Contains(".") ?? true;
                if (rootItem.IsExpanded)
                    LoadChildren(rootItem, root);
                if (expanded is not null)
                    RestoreExpandedFolders(rootItem, expanded);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                FolderMessage.Text = "The applications folder could not be opened. Check the configured folder path.";
                FolderMessage.Visibility = Visibility.Visible;
                if (!preserveView)
                    ClearPreview();

                return;
            }

            try
            {
                int count = _library.CountFolders();
                FolderCount.Text = count == 1 ? "1 folder" : $"{count:N0} folders";
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                FolderCount.Text = "Folder count unavailable";
            }

            if (preserveView)
            {
                if (treePath == ".")
                    _root.IsSelected = true;
                else
                    RestoreVisibleSelection(_root, treePath);
                if (restoreFocus && FileTree.SelectedItem is TreeViewItem selected)
                {
                    // The rebuilt row must be attached to the visual tree before it can take keyboard focus.
                    FileTree.UpdateLayout();
                    selected.Focus();
                }

                if (scroll is not null)
                {
                    FileTree.UpdateLayout();
                    if (visibleRows is { Count: > 0 })
                        vertical = RestoredVerticalOffset(_root, scroll, visibleRows, vertical);

                    scroll.ScrollToHorizontalOffset(horizontal);
                    scroll.ScrollToVerticalOffset(vertical);
                    // Apply the queued scroll commands before another watcher refresh can capture the viewport.
                    FileTree.UpdateLayout();
                }

                return;
            }

            if (treePath is not null)
            {
                RestoreTreePath(treePath);
                RevealSelectedTreeRow();
            }

            if (_selected is null)
                return;

            try
            {
                Entry updated = _library.Describe(_selected.Path);
                if (updated.Folder)
                    ClearPreview();
                else
                    ShowPreview(updated);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                ClearPreview();
            }
        }
        finally
        {
            _updatingTree = false;
        }
    }

    private TreeViewItem CreateItem(Entry entry)
    {
        TextBlock label = new TextBlock { Padding = new Thickness(2, 4, 8, 4) };
        Span date = Highlight(entry.Modified.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture));
        date.FontSize = 12;
        label.Inlines.Add(date);
        Span name = Highlight("  " + entry.Name);
        name.FontWeight = entry.Folder ? FontWeights.SemiBold : FontWeights.Normal;
        label.Inlines.Add(name);
        if (entry.Alert is string alert)
        {
            label.SetResourceReference(TextBlock.ForegroundProperty, "AlertBrush");
            label.ToolTip = alert;
            AutomationProperties.SetHelpText(label, alert);
        }
        TreeViewItem item = new TreeViewItem { Header = label, Tag = entry, ContextMenu = CreateTreeMenu(entry) };
        item.ContextMenuOpening += PositionTreeMenu;
        if (entry.Folder)
        {
            if (entry.IsRejected || (entry.Path == "." && _library.HasRejection(".")))
                MarkRejected(item);
            item.Items.Add(_unloaded);
            label.PreviewMouseLeftButtonDown += (_, e) =>
            {
                e.Handled = true;
                if (e.ClickCount != 1)
                    return;

                if (IsTopFolder(entry) && !ReferenceEquals(item, _root))
                {
                    item.IsSelected = true;
                    if (item.IsSelected && SaveDraft())
                        SelectTopFolder(item);

                    return;
                }

                item.Focus();
                item.IsExpanded = !item.IsExpanded;
            };
        }

        ConfigureTreeDrag(label, entry);

        return item;
    }

    private void MarkRejected(TreeViewItem item)
    {
        item.Loaded += (_, _) =>
        {
            if (item.Template.FindName("Expander", item) is System.Windows.Controls.Primitives.ToggleButton toggle)
            {
                toggle.Template = (ControlTemplate)FindResource("RejectedFolderExpander");
                toggle.ToolTip = "Rejection in a text file";
            }
        };
    }

    private void FolderExpanded(object sender, RoutedEventArgs e)
    {
        if (_updatingTree || e.OriginalSource is not TreeViewItem item ||
            item.Tag is not (string or Entry { Folder: true }))
            return;

        string? treePath = SelectedTreePath;
        _updatingTree = true;
        try
        {
            if (ItemsControl.ItemsControlFromItemContainer(item) is TreeViewItem parent)
            {
                foreach (TreeViewItem sibling in parent.Items.OfType<TreeViewItem>())
                {
                    if (!ReferenceEquals(sibling, item))
                        sibling.IsExpanded = false;
                }
            }

            if (item.Tag is not Entry entry)
                return;

            if (_searchPaths is not null && _searchPaths.Contains(entry.Path))
                item.IsSelected = true;

            LoadChildren(item, entry);
            RestoreVisibleSelection(item, treePath);
            RevealSelectedTreeRow();
        }
        finally
        {
            _updatingTree = false;
        }
    }

    private void LoadChildren(TreeViewItem parent, Entry entry)
    {
        try
        {
            Entry[] children = _library.List(entry.Path, CurrentSort, _sortDescending, _searchPaths);

            parent.Items.Clear();
            if (children.Length == 0)
                ShowFolderMessage(parent, _searchPaths is null ? "Empty folder" : "No matches");
            else
            {
                TreeViewItem? group = null;
                foreach (Entry child in children)
                {
                    if (child.IsRejected)
                    {
                        group ??= CreateRejectedGroup(entry.Path);
                        group.Items.Add(CreateItem(child));
                    }
                    else
                        parent.Items.Add(CreateItem(child));
                }
                if (group is not null)
                {
                    TextBlock label = new() { Text = $"Rejected ({group.Items.Count})" };
                    label.PreviewMouseLeftButtonDown += (_, args) =>
                    {
                        args.Handled = true;
                        if (args.ClickCount == 1)
                        {
                            group.Focus();
                            group.IsExpanded = !group.IsExpanded;
                        }
                    };
                    group.Header = label;
                    parent.Items.Add(group);
                }
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            parent.Items.Clear();
            ShowFolderMessage(parent, "This folder could not be read.");
        }
    }

    private TreeViewItem CreateRejectedGroup(string parentPath)
    {
        TreeViewItem group = new() { Tag = RejectedGroup.In(parentPath), IsExpanded = _searchPaths is not null };
        MarkRejected(group);

        return group;
    }

    private void ShowFolderMessage(TreeViewItem parent, string message)
    {
        parent.Items.Add(new TreeViewItem
        {
            Header = message,
            Tag = _folderMessage,
            Focusable = false,
            IsHitTestVisible = false,
            Margin = new Thickness(2, 2, 0, 2)
        });
    }

    private void SortOrderChanged(object sender, RoutedEventArgs e)
    {
        if (_root is null)
            return;

        UpdateSortDirectionControls();
        SortTree();
    }

    private void SortDirectionChanged(object sender, RoutedEventArgs e)
    {
        if (_syncingSortDirection || _root is null)
            return;

        _sortDescending = ReferenceEquals(sender, SortDescending);
        SortTree();
    }

    private void UpdateSortDirectionControls()
    {
        _syncingSortDirection = true;
        try
        {
            bool descending = _sortDescending ?? CurrentSort == TreeSortOrder.DateModified;
            if (descending)
                SortDescending.IsChecked = true;
            else
                SortAscending.IsChecked = true;
        }
        finally
        {
            _syncingSortDirection = false;
        }
    }

    private void SortTree()
    {
        if (_root is null)
            return;

        string? treePath = SelectedTreePath;
        _updatingTree = true;
        try
        {
            SortChildren(_root);
            if (treePath is not null)
                RestoreTreePath(treePath);

            RevealSelectedTreeRow();
        }
        finally
        {
            _updatingTree = false;
        }
    }

    private void SortOptionClicked(object sender, RoutedEventArgs e) => RevealSelectedTreeRow();

    private void SortDirectionClicked(object sender, RoutedEventArgs e)
    {
        _sortDescending = ReferenceEquals(sender, SortDescending);
        RevealSelectedTreeRow();
    }

    private void SortChildren(TreeViewItem parent)
    {
        TreeViewItem[] children = parent.Items.OfType<TreeViewItem>()
            .Where(item => item.Tag is Entry).ToArray();
        TreeViewItem? group = parent.Items.OfType<TreeViewItem>().FirstOrDefault(item => item.Tag is string);
        if (group is not null)
            SortChildren(group);
        if (children.Length == 0)
            return;

        Dictionary<string, TreeViewItem> byPath = children.ToDictionary(item => ((Entry)item.Tag).Path);
        Entry[] sorted = Library.SortEntries(children.Select(item => (Entry)item.Tag), CurrentSort, _sortDescending);
        parent.Items.Clear();
        foreach (Entry entry in sorted)
        {
            TreeViewItem item = byPath[entry.Path];
            parent.Items.Add(item);
            SortChildren(item);
        }
        if (group is not null)
            parent.Items.Add(group);
    }

    private static void RestoreVisibleSelection(TreeViewItem? parent, string? treePath)
    {
        if (parent is not { IsExpanded: true } || treePath is null)
            return;

        foreach (TreeViewItem child in parent.Items.OfType<TreeViewItem>())
        {
            if (child.Tag is Entry entry && entry.Path == treePath)
            {
                child.IsSelected = true;

                return;
            }

            RestoreVisibleSelection(child, treePath);
        }
    }

    private static bool IsTopFolder(Entry entry) =>
        entry.Folder && string.IsNullOrEmpty(Path.GetDirectoryName(entry.Path));

    private void SelectionChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        Entry? company = (e.NewValue as TreeViewItem)?.Tag as Entry;
        bool canUpload = company is { Folder: true } && company.Path != ".";
        CompanyUploadPane.Visibility = canUpload ? Visibility.Visible : Visibility.Collapsed;
        UploadHeading.Text = canUpload ? $"Upload files to {company!.Name}" : "";
        UploadStatus.Text = "";

        if (_updatingTree || e.NewValue is not TreeViewItem { Tag: Entry entry } item
            || (entry.Folder && !IsTopFolder(entry)) || entry.Path == _selected?.Path)
            return;

        if (SaveDraft())
        {
            if (entry.Folder)
                ClearPreview();
            else
                ShowPreview(entry);

            return;
        }

        _updatingTree = true;
        try
        {
            if (e.OldValue is TreeViewItem oldItem)
                oldItem.IsSelected = true;
            else
                item.IsSelected = false;
        }
        finally
        {
            _updatingTree = false;
        }
    }

    private async void ChooseUploadFiles(object sender, RoutedEventArgs e)
    {
        if (FileTree.SelectedItem is not TreeViewItem { Tag: Entry company })
            return;

        Microsoft.Win32.OpenFileDialog picker = new() { Multiselect = true, Title = $"Add files to {company.Name}" };
        if (picker.ShowDialog(this) == true)
            await UploadFiles(picker.FileNames);
    }

    private void UploadDragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private async void UploadDrop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        if (e.Data.GetData(DataFormats.FileDrop) is string[] paths)
            await UploadFiles(paths);
    }

    internal async Task UploadFiles(string[] paths)
    {
        if (FileTree.SelectedItem is not TreeViewItem { Tag: Entry company } ||
            !company.Folder || company.Path == "." || paths.Length == 0)
            return;

        CompanyUploadPane.IsEnabled = false;
        UploadStatus.Text = "Uploading…";
        List<string> failed = [];
        try
        {
            foreach (string path in paths)
            {
                string name = Path.GetFileName(path);
                try
                {
                    await using FileStream content = File.OpenRead(path);
                    await _library.AddFileAsync(company.Path, name, content);
                }
                catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException)
                {
                    failed.Add(name);
                }
            }

            if (FileTree.SelectedItem is TreeViewItem { Tag: Entry selected } item && selected.Path == company.Path)
            {
                if (_searchPaths is not null)
                    await SearchAsync(TreeSearch.Text.Trim(), _searchVersion);
                else if (item.IsExpanded)
                    LoadChildren(item, company);

                if (SelectedTreePath == company.Path)
                {
                    UploadStatus.Text = $"Added {paths.Length - failed.Count} of {paths.Length} files.";
                    if (failed.Count > 0)
                        UploadStatus.Text += $" Could not add {string.Join(", ", failed)}. Check the names and whether the files already exist.";
                }
            }
        }
        finally
        {
            CompanyUploadPane.IsEnabled = true;
        }
    }

    private void SelectTopFolder(TreeViewItem folder)
    {
        folder.IsExpanded = true;
        folder.Focus();
        ClearPreview();
        RevealSelectedTreeRow();
    }

    private bool SaveDraft() => PreviewPane.Content is not TextEditor editor || editor.SaveDraft();

    private void ClearPreview()
    {
        ReleasePreview();
        _selected = null;
        PreviewPane.Content = _emptyPreview;
        DocumentHeader.Visibility = Visibility.Collapsed;
        PreviewZoomControls.Visibility = Visibility.Collapsed;
    }

    private Span Highlight(string text)
    {
        Span span = new();
        foreach ((string part, bool match) in DocumentSearch.Highlight(text, FreeText))
        {
            Run run = new(part);
            if (match)
            {
                run.Background = Brushes.Yellow;
                run.Foreground = Brushes.Black;
            }
            span.Inlines.Add(run);
        }

        return span;
    }

    private void ShowPreview(Entry entry)
    {
        ReleasePreview();
        _selected = entry;
        if (FreeText.Length == 0)
            DocumentName.Text = entry.Name;
        else
        {
            DocumentName.Inlines.Clear();
            DocumentName.Inlines.Add(Highlight(entry.Name));
        }
        DocumentPath.Text = Path.GetFullPath(entry.Path, _library.Root);
        MarkedPath.Inlines.Clear();
        MarkedPath.Inlines.Add(Highlight(DocumentPath.Text));
        DocumentHeader.Visibility = Visibility.Visible;
        PreviewZoomControls.Visibility = Visibility.Collapsed;
        try
        {
            if (entry.Folder)
            {
                PreviewPane.Content = new TextBlock { Text = $"Folder · Last modified {entry.Modified:g}" };
                return;
            }

            string extension = Path.GetExtension(entry.Name).ToLowerInvariant();
            if (FreeText.Length > 0 && DocumentSearch.Supports(entry.Path))
            {
                TextBlock text = new() { TextWrapping = TextWrapping.Wrap, Padding = new Thickness(8) };
                try
                {
                    text.Inlines.Add(Highlight(string.Join(Environment.NewLine, DocumentSearch.Lines(_library, entry.Path))));
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    text.Text = "This document’s text could not be read.";
                }
                PreviewPane.Content = new ScrollViewer { Content = text };
                PreviewZoomControls.Visibility = Visibility.Visible;
                SetPreviewZoom(_previewZoom);
                return;
            }

            PreviewPane.Content = extension == ".txt"
                ? new TextEditor(_library, entry)
                : DocumentPreviews.Create(_library, entry);
            if (extension is ".txt" or ".pdf" or ".docx" or ".xlsx")
            {
                PreviewZoomControls.Visibility = Visibility.Visible;
                SetPreviewZoom(_previewZoom);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
            or ArgumentException or InvalidOperationException)
        {
            PreviewPane.Content = new TextBlock
            {
                Text = "This file could not be previewed.",
                TextWrapping = TextWrapping.Wrap
            };
        }
    }

    private void PathMouseDown(object sender, MouseButtonEventArgs e)
    {
        _pathClickStart = e.ClickCount == 1 && Keyboard.Modifiers == ModifierKeys.None
            ? e.GetPosition((TextBox)sender)
            : null;
    }

    private void PathMouseUp(object sender, MouseButtonEventArgs e)
    {
        Point? start = _pathClickStart;
        _pathClickStart = null;
        if (start is not Point origin || sender is not TextBox path || path.SelectionLength != 0)
            return;

        Vector movement = e.GetPosition(path) - origin;
        if (Math.Abs(movement.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(movement.Y) < SystemParameters.MinimumVerticalDragDistance)
            OpenPath(path);
    }

    private void PathKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || Keyboard.Modifiers != ModifierKeys.None || sender is not TextBox path)
            return;

        e.Handled = true;
        OpenPath(path);
    }

    private void OpenPath(TextBox path)
    {
        try
        {
            if (ReferenceEquals(path, RootPath))
            {
                _library.OpenFolderOnDesktop(".");

                return;
            }

            if (_selected is not Entry selected)
                return;

            _library.Describe(selected.Path);
            using Process? document = Process.Start(new ProcessStartInfo(path.Text) { UseShellExecute = true });
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or Win32Exception or ArgumentException)
        {
            string message = ReferenceEquals(path, RootPath)
                ? "This folder could not be opened in File Explorer."
                : "This document could not be opened in its default app.";
            MessageBox.Show(this, message, "ApplicationLog",
                MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }

    private void TreeToolbarSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (!e.WidthChanged)
            return;

        Size unconstrained = new Size(double.PositiveInfinity, double.PositiveInfinity);
        SearchLabel.Measure(unconstrained);
        SortLabel.Measure(unconstrained);
        SortByName.Measure(unconstrained);
        SortByDate.Measure(unconstrained);
        TreeZoomControls.Measure(unconstrained);
        DirectionLabel.Measure(unconstrained);
        SortAscending.Measure(unconstrained);
        SortDescending.Measure(unconstrained);
        double labelWidth = Math.Max(SearchLabel.DesiredSize.Width,
            Math.Max(SortLabel.DesiredSize.Width, DirectionLabel.DesiredSize.Width));
        double sortWidth = labelWidth + Math.Max(SortByName.DesiredSize.Width + SortByDate.DesiredSize.Width,
            SortAscending.DesiredSize.Width + SortDescending.DesiredSize.Width);
        double zoomWidth = TreeZoomControls.DesiredSize.Width - TreeZoomControls.Margin.Left;
        bool wraps = e.NewSize.Width < sortWidth + 8 + zoomWidth;
        TreeSortControls.MaxWidth = e.NewSize.Width;
        Grid.SetRow(TreeZoomControls, wraps ? 1 : 0);
        Grid.SetColumn(TreeZoomControls, wraps ? 0 : 1);
        Grid.SetColumnSpan(TreeZoomControls, wraps ? 2 : 1);
        TreeZoomControls.HorizontalAlignment = wraps ? HorizontalAlignment.Left : HorizontalAlignment.Right;
        TreeZoomControls.Margin = wraps ? new Thickness(labelWidth, 6, 0, 0) : new Thickness(8, 0, 0, 0);
    }

    private void RevealSelectedTreeRow()
    {
        if (FileTree.SelectedItem is not TreeViewItem { Header: FrameworkElement header } item)
            return;

        Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, () =>
        {
            if (ReferenceEquals(FileTree.SelectedItem, item))
                header.BringIntoView();
        });
    }

    private void SetTreeZoom(int percent)
    {
        _treeZoom = Math.Clamp(percent, MinimumZoom, MaximumZoom);
        FileTree.LayoutTransform = ScaleForZoom(_treeZoom);
        UpdateZoomButtons(TreeZoomOutButton, TreeZoomResetButton, TreeZoomInButton, _treeZoom, "folder tree");
        RevealSelectedTreeRow();
    }

    private void SetPreviewZoom(int percent)
    {
        if (PreviewZoomControls.Visibility != Visibility.Visible || PreviewPane.Content is not FrameworkElement preview)
            return;

        _previewZoom = Math.Clamp(percent, MinimumZoom, MaximumZoom);
        if (!DocumentPreviews.TrySetPdfZoom(preview, _previewZoom / 100.0))
            preview.LayoutTransform = ScaleForZoom(_previewZoom);

        UpdateZoomButtons(ZoomOutButton, ZoomResetButton, ZoomInButton, _previewZoom, "preview");
    }

    private static Transform ScaleForZoom(int percent) =>
        percent == DefaultZoom ? Transform.Identity : new ScaleTransform(percent / 100.0, percent / 100.0);

    private static void UpdateZoomButtons(Button zoomOut, Button reset, Button zoomIn, int percent, string region)
    {
        zoomOut.IsEnabled = percent > MinimumZoom;
        zoomIn.IsEnabled = percent < MaximumZoom;
        reset.Content = $"{percent}%";
        AutomationProperties.SetName(reset, $"Reset {region} zoom from {percent}% to 100%");
    }

    private void TreeZoomOut(object sender, RoutedEventArgs e) => SetTreeZoom(_treeZoom - ZoomStep);

    private void TreeZoomReset(object sender, RoutedEventArgs e) => SetTreeZoom(DefaultZoom);

    private void TreeZoomIn(object sender, RoutedEventArgs e) => SetTreeZoom(_treeZoom + ZoomStep);

    private void PreviewZoomOut(object sender, RoutedEventArgs e) => SetPreviewZoom(_previewZoom - ZoomStep);

    private void PreviewZoomReset(object sender, RoutedEventArgs e) => SetPreviewZoom(DefaultZoom);

    private void PreviewZoomIn(object sender, RoutedEventArgs e) => SetPreviewZoom(_previewZoom + ZoomStep);

    private void TreeZoomWheel(object sender, MouseWheelEventArgs e)
    {
        if (Keyboard.Modifiers != ModifierKeys.Control || e.Delta == 0)
            return;

        SetTreeZoom(_treeZoom + Math.Sign(e.Delta) * ZoomStep);
        e.Handled = true;
    }

    private void PreviewZoomWheel(object sender, MouseWheelEventArgs e)
    {
        if (Keyboard.Modifiers != ModifierKeys.Control || e.Delta == 0 ||
            PreviewZoomControls.Visibility != Visibility.Visible)
            return;

        SetPreviewZoom(_previewZoom + Math.Sign(e.Delta) * ZoomStep);
        e.Handled = true;
    }

    private void ZoomKeyDown(object sender, KeyEventArgs e)
    {
        bool tree = TreePane.IsKeyboardFocusWithin;
        if (!tree && (!DocumentPane.IsKeyboardFocusWithin || PreviewZoomControls.Visibility != Visibility.Visible))
            return;

        int currentZoom = tree ? _treeZoom : _previewZoom;
        ModifierKeys modifiers = Keyboard.Modifiers;
        bool control = modifiers == ModifierKeys.Control;
        int? requested = (e.Key, control) switch
        {
            (Key.OemPlus, _) when control || modifiers == (ModifierKeys.Control | ModifierKeys.Shift)
                => currentZoom + ZoomStep,
            (Key.Add, true) => currentZoom + ZoomStep,
            (Key.Subtract or Key.OemMinus, true) => currentZoom - ZoomStep,
            (Key.D0 or Key.NumPad0, true) => DefaultZoom,
            _ => null
        };
        if (requested is not int percent)
            return;

        if (tree)
            SetTreeZoom(percent);
        else
            SetPreviewZoom(percent);

        e.Handled = true;
    }

    private void ReleasePreview()
    {
        if (PreviewPane.Content is TextEditor editor)
            editor.StopAutosave();
        if (PreviewPane.Content is IDisposable disposable)
            disposable.Dispose();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (e.Cancel)
            return;

        e.Cancel = !SaveDraft();
        if (!e.Cancel && !(_restoringStartup && StartupProgress.Visibility == Visibility.Visible))
            SaveSession();
    }

    private void SaveSession()
    {
        ScrollViewer? tree = FindScrollViewer(FileTree);
        ScrollViewer? preview = FindScrollViewer(PreviewPane);
        Rect bounds = RestoreBounds;
        double paneWidth = TreeColumn.ActualWidth + PreviewColumn.ActualWidth;
        new WindowSession
        {
            DarkMode = ThemeSelector.SelectedIndex == 1,
            TreeZoom = _treeZoom,
            PreviewZoom = _previewZoom,
            TreePath = SelectedTreePath ?? _selectionBeforeSearch,
            PreviewPath = _selected?.Path,
            SortIndex = CurrentSort == TreeSortOrder.DateModified ? 1 : 0,
            SortDescending = _sortDescending,
            SearchText = TreeSearch.Text,
            FreeText = FreeTextSearch.Text,
            TreePathBeforeSearch = _selectionBeforeSearch,
            ExpandedFolders = _expandedBeforeSearch?.ToArray() ?? (_root is null ? null : ExpandedFolders(_root).ToArray()),
            FilteredExpandedFolders = _searchPaths is not null && _root is not null ? ExpandedFolders(_root).ToArray() : null,
            TreeHorizontalOffset = tree?.HorizontalOffset,
            TreeVerticalOffset = tree?.VerticalOffset,
            PreviewHorizontalOffset = preview?.HorizontalOffset,
            PreviewVerticalOffset = preview?.VerticalOffset,
            Worksheet = DocumentPreviews.GetWorksheet(PreviewPane.Content as FrameworkElement),
            PdfPosition = (PreviewPane.Content as PdfPreviewHost)?.Position,
            WindowLeft = bounds.IsEmpty ? null : bounds.Left,
            WindowTop = bounds.IsEmpty ? null : bounds.Top,
            WindowWidth = bounds.IsEmpty ? null : bounds.Width,
            WindowHeight = bounds.IsEmpty ? null : bounds.Height,
            Maximized = WindowState == WindowState.Maximized,
            TreeWidthShare = paneWidth > 0 ? TreeColumn.ActualWidth / paneWidth : null
        }.Save(_sessionPath);
    }

    protected override void OnClosed(EventArgs e)
    {
        _closed = true;
        _folderWatcher?.Dispose();
        _activeSearch?.Cancel();
        _searchVersion++;
        _searchTimer.Stop();
        ReleasePreview();
        base.OnClosed(e);
    }
}