namespace Applications;

public sealed record Entry(string Path, string Name, bool Folder, DateTime Modified)
{
    public bool IsRejected { get; init; }
    public string? Alert { get; init; }

    internal string DeletePrompt => (Folder ? $"Delete folder “{Name}” and all its contents?" : $"Delete file “{Name}”?") +
        Environment.NewLine + Path;

    internal string TargetFolder => Folder ? Path : ParentPath();

    private string ParentPath()
    {
        string? parent = System.IO.Path.GetDirectoryName(Path);

        return string.IsNullOrEmpty(parent) ? "." : parent;
    }
}

public enum TreeSortOrder
{
    Name,
    DateModified
}

public sealed class Library(string root)
{
    internal FileAlerts Alerts { get; } = new();
    private readonly Dictionary<string, (long Length, DateTime Write, bool Rejected)> _rejectionCache = new();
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

    public Entry[] List(string path, TreeSortOrder sortOrder = TreeSortOrder.Name, bool? descending = null, IReadOnlySet<string>? searchPaths = null)
    {
        FileSystemInfo[] siblings = new DirectoryInfo(Resolve(path)).GetFileSystemInfos("*", new EnumerationOptions
        {
            AttributesToSkip = FileAttributes.ReparsePoint
        });
        HashSet<long> minutes = FileAlerts.SharedMinutes(siblings);
        HashSet<string> rejected = RejectedFolders(siblings, searchPaths);

        return SortEntries(siblings
            .Where(item => searchPaths is null || searchPaths.Contains(Path.GetRelativePath(Root, item.FullName)))
            .Select(item => new Entry(Path.GetRelativePath(Root, item.FullName), item.Name,
                item is DirectoryInfo, item is DirectoryInfo folder
                    ? FolderModification.GetLastWriteTime(folder) : item.LastWriteTime)
            {
                IsRejected = item is DirectoryInfo && rejected.Contains(Path.GetRelativePath(Root, item.FullName)),
                Alert = Alerts.For(this, item, minutes)
            }), sortOrder, descending);
    }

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

    public HashSet<string> SearchTree(string query, string freeText = "", CancellationToken cancellationToken = default) => DirectoryNameSearch.Find(Resolve("."), query, freeText, cancellationToken);

    public int CountFolders() =>
        Directory.EnumerateDirectories(Resolve("."), "*", new EnumerationOptions
        {
            RecurseSubdirectories = true,
            AttributesToSkip = FileAttributes.ReparsePoint
        }).Count();

    internal string ResolveFolder(string path)
    {
        string folder = Resolve(path);
        if (!Directory.Exists(folder))
            throw new DirectoryNotFoundException();

        return folder;
    }

    internal void OpenFolderOnDesktop(string path)
    {
        if (!OperatingSystem.IsWindows())
            throw new InvalidOperationException("Opening folders in File Explorer is available on Windows.");

        string folder = ResolveFolder(path);
        using System.Diagnostics.Process? explorer = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(folder)
        {
            UseShellExecute = true,
            Verb = "open"
        });
    }

    internal string ResolveDragFile(string path)
    {
        string source = Resolve(path);
        if (!File.Exists(source))
            throw new FileNotFoundException();

        return source;
    }

    public FileStream Open(string path) =>
        new(Resolve(path), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

    public Task AddCompanyFileAsync(string company, string name, Stream content)
    {
        if (company is "" or "." or ".." || company.IndexOfAny(['/', '\\', ':']) >= 0)
            throw new ArgumentException("Select a company folder.");

        return AddFileAsync(company, name, content);
    }

    private string ChildPath(string folder, string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name is "." or ".." ||
            name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.IndexOfAny(['/', '\\', ':']) >= 0 ||
            name.EndsWith('.') || name.EndsWith(' '))
            throw new ArgumentException("Enter a single file or folder name.");

        string directory = Resolve(folder);
        if (!Directory.Exists(directory))
            throw new DirectoryNotFoundException();

        return Path.Combine(directory, name);
    }

    internal void CreateFolder(string folder, string name)
    {
        string destination = ChildPath(folder, name);
        if (Path.Exists(destination))
            throw new IOException("An entry with that name already exists.");

        Directory.CreateDirectory(destination);
    }

    internal void MoveFile(string path, string folder)
    {
        string source = Resolve(path);
        string destination = ChildPath(folder, Path.GetFileName(source));
        if (source == destination)
            return;

        File.Move(source, destination, overwrite: false);
    }

    internal void DeleteEntry(string path, bool folder)
    {
        string target = Resolve(path);
        if (Path.GetRelativePath(Root, target) == ".")
            throw new ArgumentException("The working folder cannot be deleted.");

        if (folder)
            Directory.Delete(target, recursive: true);
        else
            File.Delete(target);
    }

    internal Task AddFileAsync(string folder, string name, Stream content)
    {
        if (string.Equals(Path.GetExtension(name), ".zip", StringComparison.OrdinalIgnoreCase))
            return ZipImport.AddAsync(ChildPath(folder, name), content);

        return WriteFileAsync(folder, name, content);
    }

    internal async Task WriteFileAsync(string folder, string name, Stream content)
    {
        string destination = ChildPath(folder, name);
        string directory = Path.GetDirectoryName(destination)!;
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

    internal HashSet<string> RejectedFolders(FileSystemInfo[] siblings, IReadOnlySet<string>? searchPaths)
    {
        string[] paths = siblings.OfType<DirectoryInfo>()
            .Select(folder => Path.GetRelativePath(Root, folder.FullName))
            .Where(path => searchPaths is null || searchPaths.Contains(path))
            .ToArray();

        // Bound simultaneous text reads and avoid scheduling workers for small folders.
        if (paths.Length < 8)
            return paths.Where(HasRejection).ToHashSet();

        bool[] rejected = new bool[paths.Length];
        Parallel.For(0, paths.Length, new ParallelOptions { MaxDegreeOfParallelism = 4 },
            index => rejected[index] = HasRejection(paths[index]));

        return paths.Where((_, index) => rejected[index]).ToHashSet();
    }

    internal bool HasRejection(string folder)
    {
        try
        {
            DirectoryInfo directory = new(Resolve(folder));
            foreach (FileInfo file in directory.EnumerateFiles("*", new EnumerationOptions
            {
                AttributesToSkip = FileAttributes.ReparsePoint
            }))
            {
                if (!file.Extension.Equals(".txt", StringComparison.OrdinalIgnoreCase))
                    continue;

                try
                {
                    if (ContainsRejection(file))
                        return true;
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    // A disappearing or locked file does not prevent checking its siblings.
                }
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // The folder may disappear between listing and rendering.
        }

        return false;
    }

    private bool ContainsRejection(FileInfo file)
    {
        long length = file.Length;
        DateTime write = file.LastWriteTimeUtc;
        lock (_rejectionCache)
        {
            if (_rejectionCache.TryGetValue(file.FullName, out (long Length, DateTime Write, bool Rejected) previous)
                && previous.Length == length && previous.Write == write)
                return previous.Rejected;
        }

        using FileStream stream = Open(Path.GetRelativePath(Root, file.FullName));
        bool rejected = RejectionText.ContainsMarker(stream);
        lock (_rejectionCache)
        {
            if (_rejectionCache.Count >= 4096)
                _rejectionCache.Clear();
            _rejectionCache[file.FullName] = (length, write, rejected);
        }

        return rejected;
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