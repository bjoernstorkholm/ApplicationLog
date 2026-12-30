using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using ApplicationLog.Wpf;
using Applications;

namespace ApplicationLog.Tests;

public sealed class WpfTreeSearchTests
{
    [Fact]
    public void ThemeSelectorRecolorsTheWindowAndRestoresTheChoiceOnRestart()
    {
        using TestDirectory documents = new();
        using TestDirectory settings = new();
        string sessionPath = Path.Combine(settings.Path, "session.json");
        RunOnStaThread(() =>
        {
            foreach (int previousChoice in new[] { 0, 1, 0 })
            {
                MainWindow window = new(new Library(documents.Path), sessionPath);
                try
                {
                    window.Show();
                    window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                    ComboBox selector = Assert.IsType<ComboBox>(window.FindName("ThemeSelector"));
                    Assert.Equal(previousChoice, selector.SelectedIndex);
                    int nextChoice = 1 - previousChoice;
                    selector.SelectedIndex = nextChoice;
                    System.Windows.Media.SolidColorBrush background = Assert.IsType<System.Windows.Media.SolidColorBrush>(window.Background);
                    Assert.Equal(nextChoice == 1 ? "#FF000000" : "#FFEDF2EF", background.Color.ToString());
                }
                finally
                {
                    window.Close();
                }
            }
        });
    }

    [Fact]
    public void TextEditorShowsLogicalPositionAlongsideSaveStatus()
    {
        using TestDirectory fixture = new();
        fixture.CreateText("log.txt", "First\r\nSecond");
        Library library = new(fixture.Path);
        RunOnStaThread(() =>
        {
            TextEditor control = new(library, library.Describe("log.txt"));
            DockPanel panel = Assert.IsType<DockPanel>(control.Content);
            TextBox editor = Assert.Single(panel.Children.OfType<TextBox>());
            DockPanel footer = Assert.Single(panel.Children.OfType<DockPanel>());
            editor.CaretIndex = 9;
            Assert.Contains(footer.Children.OfType<TextBlock>(), item => item.Text == "Line 2, Column 3");
            Assert.Contains(footer.Children.OfType<TextBlock>(), item => item.Text == "Autosave on");
        });
    }

    [Fact]
    public void RejectedFolderUsesRedExpanderTemplate()
    {
        using TestDirectory fixture = new();
        fixture.CreateText(Path.Combine("Company", "response.txt"), "Rejected");
        fixture.CreateText(Path.Combine("Company", "second.txt"), "Afslag");
        fixture.CreateText(Path.Combine("Other", "response.txt"), "Rejected");
        fixture.CreateFolder("Active");
        RunOnStaThread(() =>
        {
            MainWindow window = new(new Library(fixture.Path), Path.Combine(fixture.Path, "session.json"));
            try
            {
                window.Show();
                window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                TreeView tree = Assert.IsType<TreeView>(window.FindName("FileTree"));
                TreeViewItem root = Root(tree);
                TreeViewItem group = Assert.IsType<TreeViewItem>(root.Items[^1]);
                Assert.Equal("Rejected (2)", Assert.IsType<TextBlock>(group.Header).Text);
                Assert.Equal(2, group.Items.Count);
                Assert.False(group.IsExpanded);
                TreeViewItem active = FindItem(root, "Active");
                active.IsExpanded = true;
                group.IsExpanded = true;
                Assert.False(active.IsExpanded);
                window.UpdateLayout();
                window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                ToggleButton groupToggle = Assert.IsType<ToggleButton>(group.Template.FindName("Expander", group));
                Assert.Same(window.FindResource("RejectedFolderExpander"), groupToggle.Template);
                TreeViewItem folder = FindItem(group, "Company");
                ToggleButton toggle = Assert.IsType<ToggleButton>(folder.Template.FindName("Expander", folder));
                Assert.Same(window.FindResource("RejectedFolderExpander"), toggle.Template);
                window.Close();
                window = new MainWindow(new Library(fixture.Path), Path.Combine(fixture.Path, "session.json"));
                window.Show();
                window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                root = Root(Assert.IsType<TreeView>(window.FindName("FileTree")));
                group = Assert.IsType<TreeViewItem>(root.Items[^1]);
                Assert.True(group.IsExpanded);
                FindItem(root, "Active").IsExpanded = true;
                Assert.False(group.IsExpanded);
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(true, true, false)]
    [InlineData(false, false, true)]
    [InlineData(true, false, true)]
    [InlineData(false, true, true)]
    [InlineData(true, true, true)]
    public void StartupSelectsAndFocusesThePreviewedDocument(bool filtered, bool topLevel, bool savedFileVisible)
    {
        using TestDirectory fixtures = new();
        string folderPath = topLevel ? "Report" : Path.Combine("Report", "2026");
        string filePath = Path.Combine(folderPath, "Report.txt");
        string previewPath = Path.Combine("Archive", "old.txt");
        fixtures.CreateText(previewPath, "Saved preview");
        fixtures.CreateText(Path.Combine(folderPath, "Report.txt"), "");
        string sessionPath = Path.Combine(fixtures.Path, "session.json");
        WindowSession session = new()
        {
            TreePath = savedFileVisible ? filePath : previewPath,
            PreviewPath = previewPath,
            ExpandedFolders = filtered ? [".", "Archive"] : [".", "Report", folderPath],
            FilteredExpandedFolders = filtered ? [".", "Report", folderPath] : null,
            SearchText = filtered ? "Report" : null
        };
        session.Save(sessionPath);

        RunOnStaThread(() =>
        {
            MainWindow window = new(new Library(fixtures.Path), sessionPath);
            try
            {
                TreeView tree = Assert.IsType<TreeView>(window.FindName("FileTree"));
                window.Show();
                DateTime deadline = DateTime.UtcNow.AddSeconds(5);
                while (tree.SelectedItem is not TreeViewItem { IsKeyboardFocused: true } item ||
                    item.Tag is not Entry entry || entry.Path != previewPath)
                {
                    Assert.True(DateTime.UtcNow < deadline, $"Expected {previewPath}. Selected {((tree.SelectedItem as TreeViewItem)?.Tag as Entry)?.Path}, focus {(Keyboard.FocusedElement as TreeViewItem)?.Tag}, preview {((TextBlock)window.FindName("DocumentName")).Text}.");
                    Thread.Sleep(20);
                    window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                }

                window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                TreeViewItem archive = FindItem(Root(tree), "Archive");
                Assert.True(archive.IsExpanded);
                TreeViewItem documentRow = FindItem(archive, previewPath);
                Assert.Same(documentRow, tree.SelectedItem);
                Assert.True(documentRow.IsKeyboardFocused);
                FrameworkElement header = Assert.IsAssignableFrom<FrameworkElement>(documentRow.Header);
                double headerTop = header.TranslatePoint(new Point(), tree).Y;
                Assert.InRange(headerTop, 0d, tree.ActualHeight - header.ActualHeight);
                TextBlock document = Assert.IsType<TextBlock>(window.FindName("DocumentName"));
                Assert.True(document.IsVisible);
                Assert.Equal("old.txt", document.Text);
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public void FirstLaunchSkipsRestoreProgressAndListsDocuments()
    {
        using TestDirectory documents = new();
        using TestDirectory settings = new();
        documents.CreateText("first.txt", "Example");
        RunOnStaThread(() =>
        {
            MainWindow window = new(new Library(documents.Path), Path.Combine(settings.Path, "session.json"));
            try
            {
                window.Show();
                Border progress = Assert.IsType<Border>(window.FindName("StartupProgress"));
                Assert.Equal(Visibility.Collapsed, progress.Visibility);
                TreeView tree = Assert.IsType<TreeView>(window.FindName("FileTree"));
                Assert.True(FindItem(Root(tree), "first.txt").IsVisible);
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public void ClosingDuringRestorePreservesTheSavedSession()
    {
        using TestDirectory documents = new();
        using TestDirectory settings = new();
        string path = Path.Combine(settings.Path, "session.json");
        documents.CreateText("notes.txt", "Example");
        new WindowSession { PreviewPath = "notes.txt", FreeText = "Example" }.Save(path);
        byte[] saved = File.ReadAllBytes(path);
        RunOnStaThread(() =>
        {
            MainWindow window = new(new Library(documents.Path), path);
            window.Show();
            try
            {
                Border progress = Assert.IsType<Border>(window.FindName("StartupProgress"));
                Grid content = Assert.IsType<Grid>(window.Content);
                Assert.True(progress.IsVisible);
                foreach (double width in new[] { 980d, 760d })
                {
                    window.Width = width;
                    window.Height = width * .7;
                    window.UpdateLayout();
                    Point center = progress.TranslatePoint(new Point(progress.ActualWidth / 2, progress.ActualHeight / 2), content);
                    Assert.InRange(Math.Abs(center.X - content.ActualWidth / 2), 0, 1);
                    Assert.InRange(Math.Abs(center.Y - content.ActualHeight / 2), 0, 1);
                }
            }
            finally
            {
                window.Close();
            }
            window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            Assert.Equal(saved, File.ReadAllBytes(path));
        });
    }

    [Fact]
    public void FreeTextOnlySearchRestoresInputAndResultsAfterClosing()
    {
        using TestDirectory documents = new();
        using TestDirectory settings = new();
        documents.CreateText("match.txt", "a needle");
        documents.CreateText("other.txt", "unrelated");
        string sessionPath = Path.Combine(settings.Path, "session.json");
        RunOnStaThread(() =>
        {
            MainWindow first = new(new Library(documents.Path), sessionPath);
            first.Show();
            Assert.IsType<TextBox>(first.FindName("FreeTextSearch")).Text = "needle";
            first.Close();

            MainWindow reopened = new(new Library(documents.Path), sessionPath);
            try
            {
                Border progress = Assert.IsType<Border>(reopened.FindName("StartupProgress"));
                Assert.Equal(Visibility.Visible, progress.Visibility);
                reopened.Show();
                DateTime restoreDeadline = DateTime.UtcNow.AddSeconds(10);
                while (progress.Visibility == Visibility.Visible)
                {
                    Assert.True(DateTime.UtcNow < restoreDeadline, "Startup progress did not finish.");
                    reopened.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                }
                Assert.Equal("needle", Assert.IsType<TextBox>(reopened.FindName("FreeTextSearch")).Text);
                TreeView tree = Assert.IsType<TreeView>(reopened.FindName("FileTree"));
                Root(tree).IsExpanded = true;
                DateTime deadline = DateTime.UtcNow.AddSeconds(10);
                while (Root(tree).Items.OfType<TreeViewItem>().Any(item => item.Tag is Entry { Name: "other.txt" }))
                {
                    Assert.True(DateTime.UtcNow < deadline, "The saved free-text filter was not applied.");
                    Thread.Sleep(20);
                    reopened.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                }
                FindItem(Root(tree), "match.txt");
            }
            finally
            {
                reopened.Close();
            }
        });
    }

    [Fact]
    public void FreeTextFindsDocumentContentsAndMarksMatchingRuns()
    {
        using TestDirectory fixture = new();
        fixture.CreateText("Company/note.txt", "Before Needle after NEEDLE");
        fixture.CreateText("Other.txt", "No match");
        RunOnStaThread(() =>
        {
            MainWindow window = new(new Library(fixture.Path), null);
            try
            {
                window.Show();
                TreeView tree = Assert.IsType<TreeView>(window.FindName("FileTree"));
                TextBox search = Assert.IsType<TextBox>(window.FindName("FreeTextSearch"));
                search.Text = "needle";
                DateTime deadline = DateTime.UtcNow.AddSeconds(10);
                while (Root(tree).Items.OfType<TreeViewItem>().Any(item => item.Tag is Entry { Name: "Other.txt" }))
                {
                    Assert.True(DateTime.UtcNow < deadline);
                    Thread.Sleep(20);
                    window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                }
                TreeViewItem folder = FindItem(Root(tree), "Company");
                FindItem(folder, "Company", "note.txt").IsSelected = true;
                ContentControl pane = Assert.IsType<ContentControl>(window.FindName("PreviewPane"));
                ScrollViewer scroll = Assert.IsType<ScrollViewer>(pane.Content);
                TextBlock text = Assert.IsType<TextBlock>(scroll.Content);
                System.Windows.Documents.Span span = Assert.IsType<System.Windows.Documents.Span>(Assert.Single(text.Inlines));
                Assert.Equal(["Needle", "NEEDLE"], span.Inlines.OfType<System.Windows.Documents.Run>()
                    .Where(run => run.Background == System.Windows.Media.Brushes.Yellow).Select(run => run.Text));
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public void SameMinuteFileRowsShowTheAlertReasonAndRedText()
    {
        using TestDirectory fixture = new();
        DateTime minute = new(2026, 12, 10, 12, 30, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(fixture.CreateText("first.txt", ""), minute);
        File.SetLastWriteTimeUtc(fixture.CreateText("second.txt", ""), minute.AddSeconds(12));

        RunOnStaThread(() =>
        {
            MainWindow window = new(new Library(fixture.Path), sessionPath: null);
            try
            {
                TreeView tree = Assert.IsType<TreeView>(window.FindName("FileTree"));
                TextBlock label = Assert.IsType<TextBlock>(FindItem(Root(tree), "first.txt").Header);
                Assert.Equal(System.Windows.Media.Brushes.Firebrick, label.Foreground);
                Assert.Equal("Other files in this folder share this modification minute.", label.ToolTip);
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public void NestedFolderMenuPromptsForTheChildWhileParentIsSelected()
    {
        using TestDirectory fixture = new();
        string childPath = Path.Combine("Company", "Interview");
        fixture.CreateFolder(childPath);
        RunOnStaThread(() =>
        {
            string? prompt = null;
            MainWindow window = new(new Library(fixture.Path), null, message => { prompt = message; return false; });
            try
            {
                window.Show();
                window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                TreeView tree = Assert.IsType<TreeView>(window.FindName("FileTree"));
                TreeViewItem parent = FindItem(Root(tree), "Company");
                parent.IsExpanded = true;
                parent.IsSelected = true;
                TreeViewItem child = FindItem(parent, "Company", "Interview");
                MenuItem delete = child.ContextMenu.Items.OfType<MenuItem>().Single(item => Equals(item.Tag, "delete"));
                delete.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                Assert.Equal($"Delete folder “Interview” and all its contents?{Environment.NewLine}{childPath}", prompt);
                Assert.True(Directory.Exists(Path.Combine(fixture.Path, childPath)));
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public void TreeActionsOfferCreationEverywhereAndDeletionOnlyBelowTheRoot()
    {
        using TestDirectory fixture = new();
        fixture.CreateText("Company/note.txt", "Example");
        RunOnStaThread(() =>
        {
            MainWindow window = new(new Library(fixture.Path), sessionPath: null);
            try
            {
                window.Show();
                window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                TreeView tree = Assert.IsType<TreeView>(window.FindName("FileTree"));
                TreeViewItem root = Root(tree);
                TreeViewItem company = FindItem(root, "Company");
                company.IsExpanded = true;
                TreeViewItem file = FindItem(company, "Company", "note.txt");
                file.IsSelected = true;
                file.Focus();
                KeyBinding shortcut = tree.InputBindings.OfType<KeyBinding>()
                    .Single(binding => binding.Key == Key.Space && binding.Modifiers == ModifierKeys.Control);
                RoutedCommand command = Assert.IsAssignableFrom<RoutedCommand>(shortcut.Command);
                command.Execute(null, file);
                Assert.True(file.ContextMenu.IsOpen);
                Assert.Same(file, file.ContextMenu.PlacementTarget);
                file.ContextMenu.IsOpen = false;

                string note = Path.Combine("Company", "note.txt");
                DataObject drag = window.CreateFileDragData(note);
                Assert.Equal(note, drag.GetData("ApplicationLog.TreeFile"));
                string dropped = Assert.Single(Assert.IsType<string[]>(drag.GetData(DataFormats.FileDrop)));
                Assert.Equal(Path.Combine(fixture.Path, note), dropped);
                Assert.Equal("Example", File.ReadAllText(dropped));
                Assert.Throws<FileNotFoundException>(() => window.CreateFileDragData("Company"));
                foreach (TreeViewItem row in new[] { root, company, file })
                {
                    ContextMenu menu = Assert.IsType<ContextMenu>(row.ContextMenu);
                    CustomPopupPlacementCallback placement = Assert.IsType<CustomPopupPlacementCallback>(menu.CustomPopupPlacementCallback);
                    Size menuSize = new(180, 140);
                    CustomPopupPlacement[] candidates = placement(menuSize, new Size(), new Point());
                    Assert.Equal(new[] { new Point(), new Point(0, -140), new Point(-180, 0), new Point(-180, -140) },
                        candidates.Select(candidate => candidate.Point));
                    menu.PlacementTarget = row;
                    menu.IsOpen = true;
                    window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                    string[] commands = menu.Items.Cast<MenuItem>().Select(item => (string)item.Header).ToArray();
                    Assert.Contains("New file…", commands);
                    Assert.Contains("New folder…", commands);
                    Assert.Contains("Add files…", commands);
                    Assert.Contains("Open folder in File Explorer", commands);
                    Assert.Equal(row != root, commands.Contains("Delete…"));
                    menu.IsOpen = false;
                }
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public void ImportingFilesUpdatesTheSelectedCompanyAndItsTree()
    {
        using TestDirectory fixture = new();
        using TestDirectory source = new();
        string company = fixture.CreateFolder("Company/Jobs");
        fixture.CreateFolder("Company/Other");
        string other = fixture.CreateFolder("Other");
        string path = source.CreateText("offer.txt", "Example offer");

        RunOnStaThread(() =>
        {
            MainWindow window = new(new Library(fixture.Path), sessionPath: null);
            try
            {
                window.Show();
                window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                TreeView tree = Assert.IsType<TreeView>(window.FindName("FileTree"));
                TreeViewItem parent = FindItem(Root(tree), "Company");
                parent.IsExpanded = true;
                TreeViewItem sibling = FindItem(parent, "Company", "Other");
                sibling.IsExpanded = true;
                TreeViewItem folder = FindItem(parent, "Company", "Jobs");
                folder.IsExpanded = true;
                folder.IsSelected = true;

                Assert.False(sibling.IsExpanded);
                Assert.True(parent.IsExpanded);
                Task upload = window.Dispatcher.InvokeAsync(() => window.UploadFiles([path])).Task.Unwrap();
                DateTime deadline = DateTime.UtcNow.AddSeconds(5);
                while (!upload.IsCompleted)
                {
                    Assert.True(DateTime.UtcNow < deadline, "The file import did not finish.");
                    window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                }

                upload.GetAwaiter().GetResult();
                Assert.Same(folder, tree.SelectedItem);
                Assert.Equal("offer.txt", Assert.IsType<Entry>(FindItem(folder, "Company", "Jobs", "offer.txt").Tag).Name);
                Assert.Equal("Example offer", File.ReadAllText(Path.Combine(company, "offer.txt")));
                Assert.Empty(Directory.GetFiles(other));
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void ExternalChangesPreserveSelectionAndKeyboardFocus(bool selectFolder, bool focusSearch)
    {
        using TestDirectory fixture = new();
        fixture.CreateText("Company/keep.txt", "Selected");
        for (int index = 0; index < 60; index++)
            fixture.CreateText($"row-{index:D2}.txt", "");

        RunOnStaThread(() =>
        {
            MainWindow window = new(new Library(fixture.Path), sessionPath: null);
            try
            {
                window.Show();
                window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                TreeView tree = Assert.IsType<TreeView>(window.FindName("FileTree"));
                TreeViewItem folder = FindItem(Root(tree), "Company");
                folder.IsExpanded = true;
                TreeViewItem selected = selectFolder ? folder : FindItem(folder, "Company", "keep.txt");
                selected.IsSelected = true;
                tree.UpdateLayout();
                TextBox search = Assert.IsType<TextBox>(window.FindName("TreeSearch"));
                if (focusSearch)
                    Assert.True(search.Focus());
                else
                    Assert.True(selected.Focus());
                window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                ScrollViewer scroll = Assert.IsType<ScrollViewer>(MainWindow.FindScrollViewer(tree));
                scroll.ScrollToVerticalOffset(scroll.ScrollableHeight / 2);
                window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                Assert.True(scroll.VerticalOffset > 0);
                TreeViewItem anchor = Root(tree).Items.OfType<TreeViewItem>().First(item =>
                    item.Header is FrameworkElement header && header.TranslatePoint(new Point(), scroll).Y >= 0);
                string anchorPath = Assert.IsType<Entry>(anchor.Tag).Path;
                double before = ((FrameworkElement)anchor.Header).TranslatePoint(new Point(), scroll).Y;
                Assert.InRange(before, 0, scroll.ViewportHeight);

                string created = fixture.CreateText("Company/new.txt", "External change");
                WaitForFile("new.txt", true);
                string renamed = Path.Combine(fixture.Path, "Company", "renamed.txt");
                File.Move(created, renamed);
                WaitForFile("renamed.txt", true);
                File.Delete(renamed);
                WaitForFile("renamed.txt", false);

                void WaitForFile(string name, bool exists)
                {
                    DateTime deadline = DateTime.UtcNow.AddSeconds(8);
                    while (FindItem(Root(tree), "Company").Items.OfType<TreeViewItem>()
                        .Any(item => item.Tag is Entry e && e.Name == name) != exists)
                    {
                        Assert.True(DateTime.UtcNow < deadline, $"The watched tree did not update {name}.");
                        Thread.Sleep(20);
                        window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                    }

                    FrameworkElement header = (FrameworkElement)FindItem(Root(tree), anchorPath).Header;
                    Assert.InRange(Math.Abs(header.TranslatePoint(new Point(), scroll).Y - before), 0, 1);
                }

                folder = FindItem(Root(tree), "Company");
                Assert.True(folder.IsExpanded);
                selected = selectFolder ? folder : FindItem(folder, "Company", "keep.txt");
                Assert.Same(selected, tree.SelectedItem);
                Assert.True(focusSearch ? search.IsKeyboardFocused : selected.IsKeyboardFocused);
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Theory]
    [InlineData("notes")]
    [InlineData("other")]
    public void FilteringKeepsPreviewSelectedAndKeyboardFocusInFilter(string filterText)
    {
        using TestDirectory documents = new();
        documents.CreateText("Archive/notes.txt", "Preview");
        documents.CreateText("other.txt", "Other");
        documents.CreateText("unrelated.txt", "");
        RunOnStaThread(() =>
        {
            MainWindow window = new(new Library(documents.Path), null);
            try
            {
                window.Show();
                TreeView tree = Assert.IsType<TreeView>(window.FindName("FileTree"));
                TreeViewItem folder = FindItem(Root(tree), "Archive");
                folder.IsExpanded = true;
                FindItem(folder, "Archive", "notes.txt").IsSelected = true;
                TextBox filter = Assert.IsType<TextBox>(window.FindName("TreeSearch"));
                window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                filter.Focus();
                filter.Text = filterText;
                DateTime deadline = DateTime.UtcNow.AddSeconds(10);
                while (Root(tree).Items.OfType<TreeViewItem>().Any(item => item.Tag is Entry { Name: "unrelated.txt" }))
                {
                    Assert.True(DateTime.UtcNow < deadline);
                    Thread.Sleep(20);
                    window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                }

                folder = FindItem(Root(tree), "Archive");
                Assert.True(folder.IsExpanded);
                Assert.Same(FindItem(folder, "Archive", "notes.txt"), tree.SelectedItem);
                Assert.Equal("notes.txt", Assert.IsType<TextBlock>(window.FindName("DocumentName")).Text);
                Assert.True(filter.IsKeyboardFocused);
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public void ClearingSearchAfterSelectingAFileKeepsAndRevealsOnlyItsBranch()
    {
        using TestDirectory fixtures = new();
        fixtures.CreateText("Archive/old.txt", "");
        fixtures.CreateText("Report/2026/selected.txt", "");
        fixtures.CreateText("unrelated.txt", "");

        RunOnStaThread(() =>
        {
            MainWindow window = new(new Library(fixtures.Path), sessionPath: null);
            try
            {
                window.Show();
                window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                TreeView tree = Assert.IsType<TreeView>(window.FindName("FileTree"));
                TextBox search = Assert.IsType<TextBox>(window.FindName("TreeSearch"));
                Button clear = Assert.IsType<Button>(window.FindName("ClearSearchButton"));

                TreeViewItem archive = FindItem(Root(tree), "Archive");
                archive.IsExpanded = true;
                FindItem(archive, "Archive", "old.txt").IsSelected = true;

                search.Text = "Report";
                DateTime deadline = DateTime.UtcNow.AddSeconds(5);
                while (Root(tree).Items.OfType<TreeViewItem>().Any(item => item.Tag is Entry { Name: "unrelated.txt" }))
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
                Assert.True(file.IsKeyboardFocused);
                FrameworkElement header = Assert.IsAssignableFrom<FrameworkElement>(file.Header);
                Assert.InRange(header.TranslatePoint(new Point(), tree).Y, 0, tree.ActualHeight - header.ActualHeight);
            }
            finally
            {
                window.Close();
            }
        });
    }

    private static void RunOnStaThread(Action action)
    {
        ExceptionDispatchInfo? failure = null;
        Thread thread = new(() =>
        {
            try
            {
                action();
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