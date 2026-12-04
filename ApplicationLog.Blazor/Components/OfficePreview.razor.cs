using Applications;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;

namespace ApplicationLog.Components;

public partial class OfficePreview
{
    [Inject]
    private ApplicationFiles Files { get; set; } = default!;

    [Parameter, EditorRequired] public string RelativePath { get; set; } = "";

    private Preview? _preview;
    private string? _openedPath;

    protected override void OnParametersSet()
    {
        if (_openedPath == RelativePath)
            return;

        _openedPath = RelativePath;
        try
        {
            _preview = Files.ReadOfficePreview(RelativePath);
        }
        catch (Exception)
        {
            // Malformed documents can fail in the ZIP, XML or workbook reader.
            _preview = null;
        }
    }
}