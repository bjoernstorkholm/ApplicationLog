namespace Applications;

public sealed record Entry(string Path, string Name, bool Folder, DateTime Modified);

public enum TreeSortOrder
{
    Name,
    DateModified
}

public sealed class Library(string root)
{
    private readonly object _textSaveLock = new();

    public string Root { get; } = Path.GetFullPath(root);

    public Entry Describe(string path)
    {
        string fullPath = Resolve(path);
        FileAttributes attributes = File.GetAttributes(fullPath);

        bool isFolder = attributes.HasFlag(FileAttributes.Directory);
        DateTime modified = isFolder
            ? FolderModification.GetLastWriteTime(new DirectoryInfo(fullPath))
            : File.GetLastWriteTime(fullPath);

        return new Entry(path, Path.GetFileName(Path.TrimEndingDirectorySeparator(fullPath)), isFolder, modified);
    }

    public Entry[] List(string path, TreeSortOrder sortOrder = TreeSortOrder.Name, bool? descending = null) =>
        SortEntries(new DirectoryInfo(Resolve(path))
            .EnumerateFileSystemInfos("*", new EnumerationOptions
            {
                AttributesToSkip = FileAttributes.ReparsePoint
            })
            .Select(item => new Entry(Path.GetRelativePath(Root, item.FullName), item.Name,
                item is DirectoryInfo, item is DirectoryInfo folder
                    ? FolderModification.GetLastWriteTime(folder) : item.LastWriteTime)), sortOrder, descending);

    internal static Entry[] SortEntries(IEnumerable<Entry> entries, TreeSortOrder sortOrder, bool? descending = null)
    {
        IOrderedEnumerable<Entry> sorted = entries
            .OrderByDescending(entry => !entry.Folder && string.Equals(entry.Name, "log.txt", StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(entry => entry.Folder);
        StringComparer names = StringComparer.CurrentCultureIgnoreCase;
        if (sortOrder == TreeSortOrder.DateModified)
        {
            sorted = descending == false
                ? sorted.ThenBy(entry => entry.Modified.ToUniversalTime())
                : sorted.ThenByDescending(entry => entry.Modified.ToUniversalTime());

            return sorted.ThenBy(entry => entry.Name, names).ToArray();
        }

        return (descending == true
            ? sorted.ThenByDescending(entry => entry.Name, names)
            : sorted.ThenBy(entry => entry.Name, names)).ToArray();
    }

    public HashSet<string> SearchTree(string query) => DirectoryNameSearch.Find(Resolve("."), query);

    public int CountFolders() =>
        Directory.EnumerateDirectories(Resolve("."), "*", new EnumerationOptions
        {
            RecurseSubdirectories = true,
            AttributesToSkip = FileAttributes.ReparsePoint
        }).Count();

    public FileStream Open(string path) =>
        new(Resolve(path), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

    public async Task AddCompanyFileAsync(string company, string name, Stream content)
    {
        if (company is "" or "." or ".." || company.IndexOfAny(['/', '\\', ':']) >= 0)
            throw new ArgumentException("Select a company folder.");

        if (string.IsNullOrWhiteSpace(name) || name is "." or ".." ||
            name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.IndexOfAny(['/', '\\', ':']) >= 0 ||
            name.EndsWith('.') || name.EndsWith(' '))
            throw new ArgumentException("Invalid file name.");

        string directory = Resolve(company);
        string destination = Path.Combine(directory, name);
        string staging = Path.Combine(directory, $".{Guid.NewGuid():N}.tmp");
        FileStream pending = new(staging, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        try
        {
            await using (pending)
                await content.CopyToAsync(pending);

            File.Move(staging, destination, overwrite: false);
        }
        finally
        {
            File.Delete(staging);
        }
    }

    internal TextDocument? ReadText(string path)
    {
        EnsureTextFile(path);
        using FileStream stream = Open(path);

        return TextDocument.Read(stream);
    }

    internal TextDocument? SaveText(string path, TextDocument original, string draft)
    {
        EnsureTextFile(path);
        if (draft.Length > TextDocument.MaxCharacters)
            throw new ArgumentException("The draft exceeds the text editor limit.");

        byte[] bytes = original.Encode(draft);
        lock (_textSaveLock)
        {
            string fullPath = Resolve(path);
            string temporaryPath = Path.Combine(Path.GetDirectoryName(fullPath)!, $".{Guid.NewGuid():N}.tmp");
            FileStream pending = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write);
            try
            {
                using (pending)
                {
                    pending.Write(bytes);
                    pending.Flush(flushToDisk: true);
                }

                byte[]? currentBytes;
                using (FileStream current = Open(path))
                    currentBytes = TextDocument.ReadBytes(current);
                if (currentBytes is null || !currentBytes.AsSpan().SequenceEqual(original.Version))
                    return null;

                File.Replace(temporaryPath, fullPath, destinationBackupFileName: null);

                return original with { Version = bytes };
            }
            finally
            {
                File.Delete(temporaryPath);
            }
        }
    }

    private static void EnsureTextFile(string path)
    {
        if (!string.Equals(Path.GetExtension(path), ".txt", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Only TXT files can be edited.");
    }

    private string Resolve(string path)
    {
        if (Path.IsPathRooted(path) || path.Contains(':'))
            throw new ArgumentException("Invalid relative path.");

        string fullPath = Path.GetFullPath(path, Root);
        string relative = Path.GetRelativePath(Root, fullPath);
        if (relative == ".." || relative.StartsWith(".." + Path.DirectorySeparatorChar) || Path.IsPathRooted(relative))
            throw new ArgumentException("Path is outside the applications folder.");

        string current = Root;
        CheckLink(current);
        if (relative != ".")
        {
            foreach (string part in relative.Split(Path.DirectorySeparatorChar))
            {
                current = Path.Combine(current, part);
                CheckLink(current);
            }
        }

        return fullPath;
    }

    private static void CheckLink(string path)
    {
        if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
            throw new IOException("Linked folders and files are skipped.");
    }
}