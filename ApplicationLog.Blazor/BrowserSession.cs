namespace ApplicationLog;

public sealed class BrowserSession
{
    public bool DarkMode { get; set; }
    public int TreeZoom { get; set; } = 100;
    public int PreviewZoom { get; set; } = 100;
    public bool SortByDate { get; set; }
    public bool? SortDescending { get; set; }
    public string SearchText { get; set; } = "";
    public string FreeText { get; set; } = "";
    public string? SelectedTreePath { get; set; }
    public string? PreviewPath { get; set; }
    public string[]? SearchExpandedFolders { get; set; }
    public string[] ExpandedFolders { get; set; } = [];
}