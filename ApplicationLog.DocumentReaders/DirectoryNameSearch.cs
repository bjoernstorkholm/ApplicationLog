namespace Applications;

public static class DirectoryNameSearch
{
    public static HashSet<string> Find(string root, string query)
    {
        HashSet<string> matches = new(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        string name = query.Trim();
        if (name.Length == 0)
            return matches;

        EnumerationOptions options = new()
        {
            RecurseSubdirectories = true,
            AttributesToSkip = FileAttributes.ReparsePoint
        };
        foreach (FileSystemInfo entry in new DirectoryInfo(root).EnumerateFileSystemInfos("*", options))
        {
            if (!entry.Name.Contains(name, StringComparison.OrdinalIgnoreCase))
                continue;

            string? relative = Path.GetRelativePath(root, entry.FullName);
            while (!string.IsNullOrEmpty(relative) && matches.Add(relative))
                relative = Path.GetDirectoryName(relative);
        }

        return matches;
    }
}