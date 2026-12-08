using System.IO.Compression;

namespace Applications;

internal static class ZipImport
{
    private const int MaxEntries = 10000;
    private const long MaxExpandedBytes = 512L * 1024 * 1024;

    private static readonly object PublishLock = new();

    internal static async Task AddAsync(string destination, Stream content)
    {
        DirectoryInfo staging = Directory.CreateTempSubdirectory("applicationlog-zip-");
        try
        {
            string original = Path.Combine(staging.FullName, "archive");
            await using (FileStream output = File.Create(original))
                await content.CopyToAsync(output);

            string contents = Directory.CreateDirectory(Path.Combine(staging.FullName, "contents")).FullName;
            try
            {
                using ZipArchive archive = ZipFile.OpenRead(original);
                await ExtractAsync(archive, contents);
            }
            catch (InvalidDataException ex)
            {
                throw new IOException("The ZIP archive could not be read.", ex);
            }

            lock (PublishLock)
                PublishArchive(original, destination, contents);
        }
        finally
        {
            staging.Delete(recursive: true);
        }
    }

    private static void PublishArchive(string original, string destination, string contents)
    {
        List<string> addedFiles = [];
        List<string> addedFolders = [];
        try
        {
            File.Move(original, destination);
            addedFiles.Add(destination);
            Publish(contents, Path.GetDirectoryName(destination)!, addedFiles, addedFolders);
        }
        catch
        {
            foreach (string file in addedFiles)
                File.Delete(file);

            for (int index = addedFolders.Count - 1; index >= 0; index--)
                Directory.Delete(addedFolders[index]);

            throw;
        }
    }

    private static async Task ExtractAsync(ZipArchive archive, string contents)
    {
        if (archive.Entries.Count > MaxEntries)
            throw new IOException("Too many entries in the ZIP archive.");

        long remaining = MaxExpandedBytes;
        byte[] buffer = new byte[81920];
        foreach (ZipArchiveEntry entry in archive.Entries)
        {
            string name = entry.FullName.Replace('\\', '/');
            bool folder = name.EndsWith('/');
            string[] parts = (folder ? name[..^1] : name).Split('/');
            if (parts.Length > 128 || parts.Any(part => string.IsNullOrWhiteSpace(part) ||
                part is "." or ".." || part.EndsWith('.') || part.EndsWith(' ') ||
                part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || part.Contains(':') ||
                IsDeviceName(part)))
                throw new IOException("The ZIP archive contains an invalid entry name.");

            string target = Path.Combine(contents, Path.Combine(parts));
            if (folder)
            {
                Directory.CreateDirectory(target);
                continue;
            }

            if (entry.Length > remaining)
                throw new IOException("The ZIP archive exceeds the extraction limit.");

            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            using Stream source = entry.Open();
            await using FileStream output = new(target, FileMode.CreateNew);
            long written = 0;
            int read;
            while ((read = await source.ReadAsync(buffer)) > 0)
            {
                written += read;
                remaining -= read;
                if (remaining < 0)
                    throw new IOException("The ZIP archive exceeds the extraction limit.");

                await output.WriteAsync(buffer.AsMemory(0, read));
            }

            if (written != entry.Length)
                throw new IOException("An entry in the ZIP archive is incomplete.");
        }
    }

    private static bool IsDeviceName(string part)
    {
        string stem = part.Split('.')[0].TrimEnd().ToUpperInvariant();
        if (stem is "CON" or "NUL" or "AUX" or "PRN" or "CONIN$" or "CONOUT$")
            return true;

        return stem.Length == 4 && (stem.StartsWith("COM", StringComparison.Ordinal) ||
            stem.StartsWith("LPT", StringComparison.Ordinal)) && "0123456789¹²³".Contains(stem[3]);
    }

    private static void Publish(string source, string destination, List<string> addedFiles, List<string> addedFolders)
    {
        foreach (string child in Directory.EnumerateDirectories(source))
        {
            string target = Path.Combine(destination, Path.GetFileName(child));
            if (!Directory.Exists(target))
            {
                Directory.CreateDirectory(target);
                addedFolders.Add(target);
            }

            if (File.GetAttributes(target).HasFlag(FileAttributes.ReparsePoint))
                throw new IOException("Linked folders are skipped.");

            Publish(child, target, addedFiles, addedFolders);
        }

        foreach (string file in Directory.EnumerateFiles(source))
        {
            string target = Path.Combine(destination, Path.GetFileName(file));
            File.Move(file, target);
            addedFiles.Add(target);
        }
    }
}