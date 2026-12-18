namespace Applications;

internal static class DocumentTextCache
{
    internal const int MaxDocumentBytes = 4 * 1024 * 1024;
    private const int BudgetBytes = 64 * 1024 * 1024;
    private static readonly Dictionary<string, LinkedListNode<CachedDocument>> Entries = new(StringComparer.Ordinal);
    private static readonly LinkedList<CachedDocument> Recent = new();
    private static long _size;

    internal static string[]? Get(string path, long length, DateTime modified)
    {
        lock (Entries)
        {
            if (!Entries.TryGetValue(path, out LinkedListNode<CachedDocument>? node))
                return null;

            if (node.Value.Length != length || node.Value.Modified != modified)
                return null;

            Recent.Remove(node);
            Recent.AddFirst(node);
            return node.Value.Lines;
        }
    }

    internal static void Store(string path, long length, DateTime modified, string[] lines, long size)
    {
        lock (Entries)
        {
            if (Entries.TryGetValue(path, out LinkedListNode<CachedDocument>? previous))
                Remove(previous);

            while (_size + size > BudgetBytes && Recent.Last is LinkedListNode<CachedDocument> oldest)
                Remove(oldest);

            Entries.Add(path, Recent.AddFirst(new CachedDocument(path, length, modified, lines, size)));
            _size += size;
        }
    }

    private static void Remove(LinkedListNode<CachedDocument> node)
    {
        Entries.Remove(node.Value.Path);
        Recent.Remove(node);
        _size -= node.Value.Size;
    }
}

internal sealed class CachedDocument(string path, long length, DateTime modified, string[] lines, long size)
{
    internal string Path { get; } = path;
    internal long Length { get; } = length;
    internal DateTime Modified { get; } = modified;
    internal string[] Lines { get; } = lines;
    internal long Size { get; } = size;
}