using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using ApplicationLog.Wpf;
using Applications;

namespace ApplicationLog.Tests;

public sealed class WpfTreeSearchTests
{
    [Fact]
    public void ClearingSearchAfterSelectingAFileKeepsAndRevealsOnlyItsBranch()
    {
        using TestDirectory fixtures = new();
        fixtures.CreateText("Archive/old.txt", "");
        fixtures.CreateText("Report/2026/selected.txt", "");

        ExceptionDispatchInfo? failure = null;
        Thread thread = new(() =>
        {
            try
            {
                MainWindow window = new(new Library(fixtures.Path), sessionPath: null);
                try
                {
                    TreeView tree = Assert.IsType<TreeView>(window.FindName("FileTree"));
                    TextBox search = Assert.IsType<TextBox>(window.FindName("TreeSearch"));
                    Button clear = Assert.IsType<Button>(window.FindName("ClearSearchButton"));

                    TreeViewItem archive = FindItem(Root(tree), "Archive");
                    archive.IsExpanded = true;
                    FindItem(archive, "Archive", "old.txt").IsSelected = true;

                    search.Text = "Report";
                    DateTime deadline = DateTime.UtcNow.AddSeconds(5);
                    while (Root(tree).Items.OfType<TreeViewItem>().Any(item => item.Tag is Entry { Name: "Archive" }))
                    {
                        Assert.True(DateTime.UtcNow < deadline, "The search did not filter the tree.");
                        Thread.Sleep(20);
                        window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                    }

                    TreeViewItem report = FindItem(Root(tree), "Report");
                    report.IsExpanded = true;
                    TreeViewItem year = FindItem(report, "Report", "2026");
                    year.IsExpanded = true;
                    FindItem(year, "Report", "2026", "selected.txt").IsSelected = true;

                    object? revealed = null;
                    tree.RequestBringIntoView += (_, args) => revealed = args.TargetObject;
                    clear.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);

                    TreeViewItem root = Root(tree);
                    Assert.False(FindItem(root, "Archive").IsExpanded);
                    report = FindItem(root, "Report");
                    Assert.True(report.IsExpanded);
                    year = FindItem(report, "Report", "2026");
                    Assert.True(year.IsExpanded);
                    TreeViewItem file = FindItem(year, "Report", "2026", "selected.txt");
                    Assert.Same(file, tree.SelectedItem);
                    Assert.Same(file.Header, revealed);
                }
                finally
                {
                    window.Close();
                }
            }
            catch (Exception exception)
            {
                failure = ExceptionDispatchInfo.Capture(exception);
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        failure?.Throw();
    }

    private static TreeViewItem Root(TreeView tree) => Assert.IsType<TreeViewItem>(Assert.Single(tree.Items));

    private static TreeViewItem FindItem(TreeViewItem parent, params string[] parts) =>
        Assert.Single(parent.Items.OfType<TreeViewItem>(), item => item.Tag is Entry entry && entry.Path == Path.Combine(parts));
}