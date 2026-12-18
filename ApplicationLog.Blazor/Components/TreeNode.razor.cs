using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using System.Globalization;

namespace ApplicationLog.Components;

public partial class TreeNode
{
    [Inject]
    private ApplicationFiles Files { get; set; } = default!;

    [Parameter, EditorRequired] public FileEntry Entry { get; set; } = default!;
    [Parameter, EditorRequired] public IReadOnlySet<string> ExpandedFolders { get; set; } = default!;
    [Parameter] public string? SelectedPath { get; set; }
    [Parameter] public bool SortByDate { get; set; }
    [Parameter] public bool? SortDescending { get; set; }
    [Parameter] public IReadOnlySet<string>? SearchPaths { get; set; }
    [Parameter] public EventCallback<FileEntry> OnSelect { get; set; }
    [Parameter] public EventCallback<FileEntry> OnToggle { get; set; }

    [Parameter] public int FileRevision { get; set; }

    private int? _rejectionRevision;
    private bool _hasRejection;
    private int _loadedRevision;
    private FileEntry[] _children = [];
    private bool _expanded;
    private bool _loadedSortByDate;
    private bool? _loadedSortDescending;
    private IReadOnlySet<string>? _loadedSearchPaths;
    private string? _error;

    private string Selected => string.Equals(SelectedPath, Entry.RelativePath, StringComparison.OrdinalIgnoreCase)
        ? "true" : "false";
    private string Modified => Entry.Modified.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
    private string Timestamp => Entry.Modified.ToString("O", CultureInfo.InvariantCulture);

    private Task ToggleFolder() => OnToggle.InvokeAsync(Entry);

    private Task SelectFile() => OnSelect.InvokeAsync(Entry);

    protected override void OnParametersSet()
    {
        if (Entry.IsFolder && _rejectionRevision != FileRevision)
        {
            _hasRejection = Files.Library.HasRejection(Entry.RelativePath);
            _rejectionRevision = FileRevision;
        }

        bool expanded = Entry.IsFolder && ExpandedFolders.Contains(Entry.RelativePath);
        bool loadChildren = expanded && (!_expanded || _loadedRevision != FileRevision || _loadedSortByDate != SortByDate ||
            _loadedSortDescending != SortDescending || !ReferenceEquals(_loadedSearchPaths, SearchPaths));
        _expanded = expanded;
        if (!loadChildren)
            return;

        _loadedRevision = FileRevision;
        _loadedSortByDate = SortByDate;
        _loadedSortDescending = SortDescending;
        _loadedSearchPaths = SearchPaths;
        _error = null;
        try
        {
            FileEntry[] children = Files.List(Entry.RelativePath, SortByDate, SortDescending);
            _children = ApplicationFiles.FilterBySearchPaths(children, SearchPaths);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _error = "This folder could not be read.";
        }
    }
}