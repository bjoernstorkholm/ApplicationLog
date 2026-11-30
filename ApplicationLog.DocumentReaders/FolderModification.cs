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
            DateTime modified = file.LastWriteTimeUtc;
            if (latest is null || modified > latest.Value)
                latest = modified;
        }

        return latest?.ToLocalTime() ?? folder.LastWriteTime;
    }
}