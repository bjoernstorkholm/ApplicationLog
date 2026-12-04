using Applications;
using Microsoft.AspNetCore.Components;

namespace ApplicationLog.Components;

public partial class ExcelPreview
{
    [Parameter, EditorRequired] public Sheet[] Sheets { get; set; } = [];

    private int _sheetIndex;

    private Sheet? SelectedSheet => Sheets.Length == 0 ? null : Sheets[_sheetIndex];

    protected override void OnParametersSet()
    {
        if (_sheetIndex >= Sheets.Length)
            _sheetIndex = 0;
    }

    private static string ColumnLabel(int column)
    {
        string label = "";
        while (column > 0)
        {
            column--;
            label = (char)('A' + column % 26) + label;
            column /= 26;
        }

        return label;
    }
}