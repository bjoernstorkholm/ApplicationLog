using Applications;
using Microsoft.AspNetCore.Components;

namespace ApplicationLog.Components;

public partial class LogPreview : IDisposable
{
    [Parameter] public string Query { get; set; } = "";
    [Parameter, EditorRequired] public string RelativePath { get; set; } = "";
    [Parameter, EditorRequired] public string PreviewUrl { get; set; } = "";
    [Parameter, EditorRequired] public string PreviewStyle { get; set; } = "";

    private TextDocument? _original;
    private string _draft = "";
    private string _savedDraft = "";
    private string? _status;
    private bool _conflict;
    private CancellationTokenSource? _pendingSave;

    protected override void OnInitialized()
    {
        try
        {
            _original = Files.Library.ReadText(RelativePath);
            if (_original is null)
            {
                _status = "This log is too large or uses an unsupported text encoding.";
                return;
            }

            _draft = _savedDraft = _original.Text.ReplaceLineEndings("\n");
            _status = "Autosave on";
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            _status = "Could not read the log for editing.";
        }
    }

    private void Save()
    {
        if (_original is null || _draft == _savedDraft || _conflict)
            return;

        if (_draft.Length > TextDocument.MaxCharacters)
        {
            _status = "Shorten the log to 200,000 characters before saving.";
            return;
        }

        try
        {
            TextDocument? saved = Files.Library.SaveText(RelativePath, _original, _draft);
            if (saved is null)
            {
                _conflict = true;
                _status = "The log changed on disk. Copy your draft before selecting another file.";
                return;
            }

            _original = saved;
            _savedDraft = _draft;
            _status = "Saved";
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            _status = "Could not save the log. Your draft is still here.";
        }
    }

    private async Task QueueSaveAsync()
    {
        _pendingSave?.Cancel();
        if (_conflict || _draft == _savedDraft)
        {
            if (!_conflict)
                _status = "Autosave on";

            return;
        }

        _status = "Saving…";
        using CancellationTokenSource delay = new();
        _pendingSave = delay;
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(1), delay.Token);
            Save();
        }
        catch (OperationCanceledException) when (delay.IsCancellationRequested)
        {
        }
        finally
        {
            if (ReferenceEquals(_pendingSave, delay))
                _pendingSave = null;
        }
    }

    public void Dispose()
    {
        _pendingSave?.Cancel();
        Save();
    }
}