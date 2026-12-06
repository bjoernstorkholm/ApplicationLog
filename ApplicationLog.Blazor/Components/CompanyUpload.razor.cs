using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Forms;

namespace ApplicationLog.Components;

public partial class CompanyUpload
{
    [Inject] private ApplicationFiles Files { get; set; } = default!;
    [Parameter, EditorRequired] public string Company { get; set; } = "";
    [Parameter] public EventCallback Uploaded { get; set; }

    private bool _busy;
    private string? _status;

    private async Task Upload(InputFileChangeEventArgs selection)
    {
        if (_busy || selection.FileCount == 0)
            return;

        _busy = true;
        _status = "Uploading…";
        List<string> failed = [];
        int added = 0;
        try
        {
            foreach (IBrowserFile file in selection.GetMultipleFiles(selection.FileCount))
            {
                try
                {
                    await using Stream content = file.OpenReadStream(long.MaxValue);
                    await Files.Library.AddCompanyFileAsync(Company, file.Name, content);
                    added++;
                }
                catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException or Microsoft.JSInterop.JSException or OperationCanceledException)
                {
                    failed.Add(file.Name);
                }
            }

            _status = $"Added {added} of {selection.FileCount} files.";
            if (failed.Count > 0)
                _status += $" Could not add {string.Join(", ", failed)}. Check the names and whether the files already exist.";

            if (added > 0)
                await Uploaded.InvokeAsync();
        }
        finally
        {
            _busy = false;
        }
    }
}