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
        List<string> documents = new();
        foreach (FileSystemInfo entry in Candidates(root, name, cancellationToken))
        {
            string relative = Path.GetRelativePath(root, entry.FullName);
            if (freeText.Length == 0 || entry.Name.Contains(freeText, StringComparison.OrdinalIgnoreCase))
                AddWithAncestors(matches, relative);
            else if (entry is FileInfo && DocumentSearch.Supports(relative))
                documents.Add(relative);
        }

        if (documents.Count > 0)
        {
            ParallelOptions options = new()
            {
                CancellationToken = cancellationToken,
                MaxDegreeOfParallelism = Math.Min(4, Environment.ProcessorCount)
            };
            Parallel.ForEach(documents, options, relative =>
            {
                if (DocumentSearch.Contains(library, relative, freeText, cancellationToken))
                {
                    lock (matches)
                        AddWithAncestors(matches, relative);
                }
            });
        }

        return matches;
    }

    private static void AddWithAncestors(HashSet<string> matches, string? path)
    {
        while (!string.IsNullOrEmpty(path) && matches.Add(path))
            path = Path.GetDirectoryName(path);
    }

    private static IEnumerable<FileSystemInfo> Candidates(string root, string name, CancellationToken cancellationToken)
    {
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
                if (matchesName)
                    yield return entry;
            }
        }
    }
}