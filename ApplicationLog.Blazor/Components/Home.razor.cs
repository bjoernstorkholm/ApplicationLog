namespace ApplicationLog.Components;

public partial class Home
{
    private void RestoreSearchExpansion(string[]? saved)
    {
        if (_searchPaths is null)
            return;

        if (saved is not null)
        {
            _searchExpandedFolders.UnionWith(saved.Where(_searchPaths.Contains));
            return;
        }

        // Older sessions only recorded the selected search result.
        string? path = _state.SelectedTreePath;
        if (path is null || !_searchPaths.Contains(path))
            return;

        string? parent = Path.GetDirectoryName(path);
        while (!string.IsNullOrEmpty(parent))
        {
            _searchExpandedFolders.Add(parent);
            parent = Path.GetDirectoryName(parent);
        }
    }
}