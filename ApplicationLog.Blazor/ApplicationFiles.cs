using System.Diagnostics;
using Applications;

namespace ApplicationLog;

public sealed record FileEntry(string Name, string RelativePath, bool IsFolder, DateTime Modified = default)
{
    public bool IsRejected { get; init; }
    public string? Alert { get; init; }
}

public sealed class ApplicationFiles(string root)
{
    private static readonly HashSet<string> DesktopDocuments = new(StringComparer.OrdinalIgnoreCase)
    {
        ".doc", ".docx", ".odt", ".rtf", ".xls", ".xlsx", ".ods",
        ".ppt", ".pptx", ".odp", ".msg", ".eml", ".heic", ".tif", ".tiff"
    };

    public string Root { get; } = Path.GetFullPath(root);

    internal Library Library { get; } = new(root);

    public FileEntry[] List(string relativePath, bool sortByDate = false, bool? descending = null, IReadOnlySet<string>? searchPaths = null)
    {
        DirectoryInfo directory = new DirectoryInfo(Resolve(relativePath));
        FileSystemInfo[] siblings = directory.EnumerateFileSystemInfos()
            .Where(entry => (entry.Attributes & FileAttributes.ReparsePoint) == 0).ToArray();
        HashSet<long> minutes = FileAlerts.SharedMinutes(siblings);
        HashSet<string> rejected = Library.RejectedFolders(siblings, searchPaths);
        IOrderedEnumerable<FileEntry> entries = siblings
            .Where(entry => searchPaths is null || searchPaths.Contains(Path.GetRelativePath(Root, entry.FullName)))
            .Select(entry => new FileEntry(entry.Name, Path.GetRelativePath(Root, entry.FullName),
                entry is DirectoryInfo, entry is DirectoryInfo folder
                    ? FolderModification.GetLastWriteTime(folder) : entry.LastWriteTime)
            {
                IsRejected = entry is DirectoryInfo && rejected.Contains(Path.GetRelativePath(Root, entry.FullName)),
                Alert = Library.Alerts.For(Library, entry, minutes)
            })
            .OrderByDescending(entry => !entry.IsFolder &&
                string.Equals(entry.Name, "log.txt", StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(entry => entry.IsFolder);

        StringComparer names = StringComparer.OrdinalIgnoreCase;
        if (sortByDate)
        {
            entries = descending == false
                ? entries.ThenBy(entry => entry.Modified.ToUniversalTime())
                : entries.ThenByDescending(entry => entry.Modified.ToUniversalTime());

            return entries.ThenBy(entry => entry.Name, names).ToArray();
        }

        return (descending == true
            ? entries.ThenByDescending(entry => entry.Name, names)
            : entries.ThenBy(entry => entry.Name, names)).ToArray();
    }

    internal static FileEntry[] FilterBySearchPaths(FileEntry[] entries, IReadOnlySet<string>? paths) =>
        paths is null ? entries : entries.Where(entry => paths.Contains(entry.RelativePath)).ToArray();

    public HashSet<string> SearchTree(string query, string freeText = "", CancellationToken cancellationToken = default) => DirectoryNameSearch.Find(Resolve(""), query, freeText, cancellationToken);

    public int CountFolders() =>
        Directory.EnumerateDirectories(Resolve(""), "*", new EnumerationOptions
        {
            RecurseSubdirectories = true,
            AttributesToSkip = FileAttributes.ReparsePoint
        }).Count();

    public FileEntry Describe(string relativePath)
    {
        string path = Resolve(relativePath);
        FileAttributes attributes = File.GetAttributes(path);
        bool isFolder = (attributes & FileAttributes.Directory) != 0;
        DateTime modified = isFolder
            ? FolderModification.GetLastWriteTime(new DirectoryInfo(path))
            : File.GetLastWriteTime(path);

        return new FileEntry(Path.GetFileName(Path.TrimEndingDirectorySeparator(path)),
            Path.GetRelativePath(Root, path), isFolder, modified);
    }

    public void OpenRootOnDesktop() => Library.OpenFolderOnDesktop(".");

    internal static string PreviewUrl(string relativePath) =>
        "preview?path=" + Uri.EscapeDataString(relativePath);

    public static string? PreviewType(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".pdf" => "application/pdf",
        ".png" => "image/png",
        ".jpg" or ".jpeg" => "image/jpeg",
        ".gif" => "image/gif",
        ".webp" => "image/webp",
        ".bmp" => "image/bmp",
        ".txt" or ".md" or ".csv" or ".log" => "text/plain; charset=utf-8",
        _ => null
    };

    public static bool CanOpenOnDesktop(string path) =>
        PreviewType(path) is not null || DesktopDocuments.Contains(Path.GetExtension(path));

    public static bool CanPreviewOffice(string path) =>
        Path.GetExtension(path).ToLowerInvariant() is ".docx" or ".xlsx";

    public Preview ReadOfficePreview(string relativePath)
    {
        if (!CanPreviewOffice(relativePath))
            throw new NotSupportedException("Only DOCX and XLSX can be previewed as Office documents.");

        string path = ResolveFile(relativePath);
        using FileStream file = new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

        return PreviewReader.Read(file, Path.GetExtension(path));
    }

    public string ResolveFile(string relativePath)
    {
        string path = Resolve(relativePath);
        if ((File.GetAttributes(path) & FileAttributes.Directory) != 0)
            throw new FileNotFoundException();

        return path;
    }

    public void OpenOnDesktop(string relativePath)
    {
        if (!OperatingSystem.IsWindows())
            throw new InvalidOperationException("Opening files in desktop apps is available on Windows.");
        if (!CanOpenOnDesktop(relativePath))
            throw new InvalidOperationException("This file type cannot be opened from ApplicationLog.");

        using Process? process = Process.Start(new ProcessStartInfo(ResolveFile(relativePath))
        {
            UseShellExecute = true,
            Verb = "open"
        });
    }

    private string Resolve(string relativePath)
    {
        string path = Root;
        RejectLink(path);
        char[] separators = new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar };
        foreach (string segment in relativePath.Split(separators, StringSplitOptions.RemoveEmptyEntries))
        {
            if (segment is "." or ".." || segment.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                throw new FileNotFoundException();

            path = Path.Join(path, segment);
            RejectLink(path);
        }

        return path;
    }

    private static void RejectLink(string path)
    {
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new FileNotFoundException();
    }
}