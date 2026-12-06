using Applications;

namespace ApplicationLog.Tests;

public sealed class FolderWatcherTests
{
    [Fact]
    public async Task WatchesNestedChangesOnlyInsideConfiguredRoot()
    {
        using TestDirectory fixture = new();
        string root = fixture.CreateFolder("Applications");
        fixture.CreateFolder("Applications/Company");
        TaskCompletionSource notified = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using FolderWatcher? watcher = FolderWatcher.TryStart(root, () => notified.TrySetResult());
        Assert.NotNull(watcher);

        fixture.CreateText("Sibling/outside.txt", "");
        await Task.Delay(750);
        Assert.False(notified.Task.IsCompleted);

        fixture.CreateText("Applications/Company/inside.txt", "");
        await notified.Task.WaitAsync(TimeSpan.FromSeconds(8));
    }
}