namespace Applications;

public static class FolderModification
{
    public static DateTime GetLastWriteTime(DirectoryInfo folder)
    {
        DateTime? latest = null;
        foreach (FileInfo file in folder.EnumerateFiles("*", new EnumerationOptions
        {
            RecurseSubdirectories = true,
            AttributesToSkip = FileAttributes.ReparsePoint
        }))
        {
            if (string.Equals(file.Name, "log.txt", StringComparison.OrdinalIgnoreCase))
                continue;

            DateTime modified = file.LastWriteTimeUtc;
            if (latest is null || modified > latest.Value)
                latest = modified;
        }

        return latest?.ToLocalTime() ?? folder.LastWriteTime;
    }
}