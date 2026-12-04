using Applications;
using Microsoft.AspNetCore.Components;

namespace ApplicationLog.Components;

public partial class WordParagraphPreview
{
    [Parameter, EditorRequired] public WordParagraph Paragraph { get; set; } = default!;
}