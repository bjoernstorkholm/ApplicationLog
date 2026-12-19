using Microsoft.AspNetCore.Components;

namespace ApplicationLog.Components;

public partial class TreeEntries
{
    [Parameter, EditorRequired] public FileEntry[] Entries { get; set; } = [];
    [Parameter, EditorRequired] public IReadOnlySet<string> ExpandedFolders { get; set; } = default!;
    [Parameter] public string? SelectedPath { get; set; }
    [Parameter] public bool SortByDate { get; set; }
    [Parameter] public bool? SortDescending { get; set; }
    [Parameter] public IReadOnlySet<string>? SearchPaths { get; set; }
    [Parameter] public EventCallback<FileEntry> OnSelect { get; set; }
    [Parameter] public EventCallback<string> OnToggleGroup { get; set; }
    [Parameter] public EventCallback<FileEntry> OnToggle { get; set; }

    [Parameter] public string Query { get; set; } = "";
    [Parameter] public int FileRevision { get; set; }

    private FileEntry[] _rejectedEntries = [];
    private string GroupKey => Applications.RejectedGroup.In(Path.GetDirectoryName(_rejectedEntries[0].RelativePath));
    private bool Open => ExpandedFolders.Contains(GroupKey);

    protected override void OnParametersSet() =>
        _rejectedEntries = Entries.Where(entry => entry.IsRejected).ToArray();

    private Task Toggle() => OnToggleGroup.InvokeAsync(GroupKey);
}