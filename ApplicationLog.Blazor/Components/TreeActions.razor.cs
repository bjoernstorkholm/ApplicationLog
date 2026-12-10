using Applications;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.JSInterop;

namespace ApplicationLog.Components;

public partial class TreeActions : IAsyncDisposable
{
    [Inject] private ApplicationFiles Files { get; set; } = default!;
    [Inject] private IJSRuntime JS { get; set; } = default!;
    [Parameter] public EventCallback Changed { get; set; }

    private Entry? _target;
    private ElementReference _dialog;
    private IJSObjectReference? _module;
    private DotNetObjectReference<TreeActions>? _interop;
    private string? _error;

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (!firstRender)
            return;

        _module = await JS.InvokeAsync<IJSObjectReference>("import", "./tree-actions.js");
        _interop = DotNetObjectReference.Create(this);
        await _module.InvokeVoidAsync("attach", _dialog, _interop);
    }

    [JSInvokable]
    public bool SetTarget(string path)
    {
        _error = null;
        try
        {
            _target = Files.Library.Describe(path);
        }
        catch (Exception ex) when (IsFileError(ex))
        {
            _target = null;
            _error = ex.Message;
        }

        StateHasChanged();

        return _target is not null;
    }

    [JSInvokable]
    public async Task MoveFile(string path, string folder)
    {
        _error = null;
        try
        {
            Files.Library.MoveFile(path, folder);
            await Changed.InvokeAsync();
        }
        catch (Exception ex) when (IsFileError(ex))
        {
            _error = ex.Message;
        }

        StateHasChanged();
    }

    private async Task OpenFolder()
    {
        try
        {
            Files.Library.OpenFolderOnDesktop(_target!.TargetFolder);
        }
        catch (Exception ex) when (IsFileError(ex) || ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            _error = ex.Message;
        }

        await _module!.InvokeVoidAsync("close", _dialog);
    }

    private async Task Create(bool folder)
    {
        string destination = _target!.TargetFolder;
        string? name = await JS.InvokeAsync<string?>("prompt", folder ? "New folder name" : "New file name");
        if (string.IsNullOrEmpty(name))
        {
            await _module!.InvokeVoidAsync("close", _dialog);
            return;
        }

        try
        {
            if (folder)
                Files.Library.CreateFolder(destination, name);
            else
                await Files.Library.WriteFileAsync(destination, name, Stream.Null);
        }
        catch (Exception ex) when (IsFileError(ex))
        {
            _error = ex.Message;
        }

        await Finish();
    }

    private async Task Import(InputFileChangeEventArgs selection)
    {
        string destination = _target!.TargetFolder;
        List<string> failed = [];
        foreach (IBrowserFile file in selection.GetMultipleFiles(selection.FileCount))
        {
            try
            {
                await using Stream content = file.OpenReadStream(long.MaxValue);
                await Files.Library.AddFileAsync(destination, file.Name, content);
            }
            catch (Exception ex) when (IsFileError(ex) || ex is JSException or OperationCanceledException)
            {
                failed.Add(file.Name);
            }
        }

        if (failed.Count > 0)
            _error = $"Could not add {string.Join(", ", failed)}. Check the names and whether the files already exist.";

        await Finish();
    }

    private async Task Delete()
    {
        Entry target = _target!;
        string message = target.Folder ? $"Delete folder {target.Path} and all its contents?" : $"Delete file {target.Path}?";
        if (!await JS.InvokeAsync<bool>("confirm", message))
        {
            await _module!.InvokeVoidAsync("close", _dialog);
            return;
        }

        try
        {
            Files.Library.DeleteEntry(target.Path, target.Folder);
        }
        catch (Exception ex) when (IsFileError(ex))
        {
            _error = ex.Message;
        }

        await Finish();
    }

    private static bool IsFileError(Exception ex) => ex is IOException or ArgumentException or UnauthorizedAccessException;

    private async Task Finish()
    {
        await _module!.InvokeVoidAsync("close", _dialog);
        await Changed.InvokeAsync();
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            if (_module is not null)
            {
                await _module.InvokeVoidAsync("detach", _dialog);
                await _module.DisposeAsync();
            }
        }
        catch (JSDisconnectedException)
        {
        }
        finally
        {
            _interop?.Dispose();
        }
    }
}