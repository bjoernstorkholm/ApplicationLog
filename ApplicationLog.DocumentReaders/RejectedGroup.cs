namespace Applications;

internal static class RejectedGroup
{
    // A session key only. The library rejects colons in physical paths.
    private const string Name = ":rejected";

    internal static string In(string? parent) =>
        string.IsNullOrEmpty(parent) || parent == "." ? Name : Path.Combine(parent, Name);

    internal static bool IsKey(string path) => Path.GetFileName(path) == Name;
}