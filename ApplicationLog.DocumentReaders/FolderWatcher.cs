namespace Applications;

internal sealed class FolderWatcher : IDisposable
{
    private readonly FileSystemWatcher _watcher;
    private readonly Timer _timer;
    private readonly Action _refresh;
    private readonly object _gate = new();
    private bool _pending;
    private bool _disposed;

    private FolderWatcher(string root, Action refresh)
    {
        _refresh = refresh;
        _watcher = new FileSystemWatcher(root)
        {
            IncludeSubdirectories = true,
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite
        };
        _timer = new Timer(Flush);
        _watcher.Created += QueueRefresh;
        _watcher.Deleted += QueueRefresh;
        _watcher.Changed += QueueRefresh;
        _watcher.Renamed += QueueRefresh;
        _watcher.Error += QueueRefresh;
        try
        {
            _watcher.EnableRaisingEvents = true;
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public static FolderWatcher? TryStart(string root, Action refresh)
    {
        if (!Directory.Exists(root))
            return null;

        try
        {
            if (File.GetAttributes(root).HasFlag(FileAttributes.ReparsePoint))
                return null;

            return new FolderWatcher(root, refresh);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    private void QueueRefresh(object sender, EventArgs args)
    {
        lock (_gate)
        {
            if (_disposed || _pending)
                return;

            _pending = true;
            _timer.Change(250, Timeout.Infinite);
        }
    }

    private void Flush(object? state)
    {
        lock (_gate)
        {
            if (_disposed)
                return;

            _pending = false;
        }

        _refresh();
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            _timer.Dispose();
        }

        _watcher.Dispose();
    }
}