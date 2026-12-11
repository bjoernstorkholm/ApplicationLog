namespace Applications;

public static class DirectoryNameSearch
{
    public static HashSet<string> Find(string root, string query, string freeText = "", CancellationToken cancellationToken = default)
    {
        HashSet<string> matches = new(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        string name = query.Trim();
        freeText = freeText.Trim();
        Library library = new(root);
        if (name.Length == 0 && freeText.Length == 0)
            return matches;

        cancellationToken.ThrowIfCancellationRequested();
        EnumerationOptions options = new() { AttributesToSkip = FileAttributes.ReparsePoint };
        Stack<(DirectoryInfo Folder, bool IncludeContents)> pending = new();
        pending.Push((new DirectoryInfo(root), false));
        while (pending.TryPop(out (DirectoryInfo Folder, bool IncludeContents) current))
        {
            foreach (FileSystemInfo entry in current.Folder.EnumerateFileSystemInfos("*", options))
            {
                cancellationToken.ThrowIfCancellationRequested();
                bool matchesName = current.IncludeContents || entry.Name.Contains(name, StringComparison.OrdinalIgnoreCase);
                if (entry is DirectoryInfo folder)
                    pending.Push((folder, matchesName));
                if (!matchesName)
                    continue;

                string? relative = Path.GetRelativePath(root, entry.FullName);
                if (freeText.Length > 0 && !entry.Name.Contains(freeText, StringComparison.OrdinalIgnoreCase) &&
                    (entry is DirectoryInfo || !DocumentSearch.Contains(library, relative, freeText, cancellationToken)))
                    continue;

                while (!string.IsNullOrEmpty(relative) && matches.Add(relative))
                    relative = Path.GetDirectoryName(relative);
            }
        }

        return matches;
    }
}