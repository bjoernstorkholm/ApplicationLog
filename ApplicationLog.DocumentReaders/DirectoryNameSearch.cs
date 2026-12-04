namespace Applications;

public static class DirectoryNameSearch
{
    public static HashSet<string> Find(string root, string query)
    {
        HashSet<string> matches = new(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        string name = query.Trim();
        if (name.Length == 0)
            return matches;

        EnumerationOptions options = new() { AttributesToSkip = FileAttributes.ReparsePoint };
        Stack<(DirectoryInfo Folder, bool IncludeContents)> pending = new();
        pending.Push((new DirectoryInfo(root), false));
        while (pending.TryPop(out (DirectoryInfo Folder, bool IncludeContents) current))
        {
            foreach (FileSystemInfo entry in current.Folder.EnumerateFileSystemInfos("*", options))
            {
                bool matchesName = current.IncludeContents || entry.Name.Contains(name, StringComparison.OrdinalIgnoreCase);
                if (entry is DirectoryInfo folder)
                    pending.Push((folder, matchesName));
                if (!matchesName)
                    continue;

                string? relative = Path.GetRelativePath(root, entry.FullName);
                while (!string.IsNullOrEmpty(relative) && matches.Add(relative))
                    relative = Path.GetDirectoryName(relative);
            }
        }

        return matches;
    }
}