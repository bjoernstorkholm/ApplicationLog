using Applications;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;

namespace ApplicationLog.Components;

public partial class WordPreview
{
    [Parameter, EditorRequired] public WordBlock[] Blocks { get; set; } = [];
}