using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using Applications;
using Microsoft.VisualBasic;
using Microsoft.Win32;

namespace ApplicationLog.Wpf;

public partial class MainWindow
{
    private readonly Func<string, bool> _confirmDeletion;

    private const string TreeFileFormat = "ApplicationLog.TreeFile";

    internal DataObject CreateFileDragData(string path)
    {
        string source = _library.ResolveDragFile(path);
        DataObject data = new(TreeFileFormat, path);
        data.SetData(DataFormats.FileDrop, new[] { source });

        return data;
    }

    private void ConfigureTreeDrag(TextBlock label, Entry entry)
    {

        if (entry.Folder)
        {
            label.AllowDrop = true;
            label.DragOver += (_, e) =>
            {
                e.Effects = e.Data.GetDataPresent(TreeFileFormat) ? DragDropEffects.Move : DragDropEffects.None;
                e.Handled = true;
            };
            label.Drop += (_, e) =>
            {
                e.Handled = true;
                if (e.Data.GetData(TreeFileFormat) is not string path || !SaveDraft())
                    return;

                try
                {
                    _library.MoveFile(path, entry.Path);
                    RefreshWatchedTree();
                }
                catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException)
                {
                    MessageBox.Show(this, ex.Message, "Move file", MessageBoxButton.OK, MessageBoxImage.Warning);
                }
            };
            return;
        }

        Point? start = null;
        label.PreviewMouseLeftButtonDown += (_, e) => start = e.GetPosition(label);
        label.MouseMove += (_, e) =>
        {
            if (start is not Point origin || e.LeftButton != MouseButtonState.Pressed)
                return;

            Vector distance = e.GetPosition(label) - origin;
            if (Math.Abs(distance.X) < SystemParameters.MinimumHorizontalDragDistance &&
                Math.Abs(distance.Y) < SystemParameters.MinimumVerticalDragDistance)
                return;

            start = null;
            try
            {
                DragDrop.DoDragDrop(label, CreateFileDragData(entry.Path), DragDropEffects.Copy | DragDropEffects.Move);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                MessageBox.Show(this, ex.Message, "Drag file", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        };
        label.MouseLeave += (_, e) =>
        {
            if (e.LeftButton != MouseButtonState.Pressed)
                start = null;
        };
    }

    private void OpenTreeMenu(object sender, ExecutedRoutedEventArgs e)
    {
        if (FileTree.SelectedItem is not TreeViewItem { ContextMenu: ContextMenu menu } row || menu.IsOpen)
            return;

        menu.PlacementTarget = row;
        menu.Placement = PlacementMode.RelativePoint;
        if (row.Header is FrameworkElement header)
            menu.PlacementRectangle = new Rect(header.TranslatePoint(new Point(0, header.ActualHeight), row), new Size());

        menu.Closed += ClearKeyboardPlacement;
        menu.IsOpen = true;
        e.Handled = true;
    }

    private static void ClearKeyboardPlacement(object sender, RoutedEventArgs e)
    {
        ContextMenu menu = (ContextMenu)sender;
        menu.Closed -= ClearKeyboardPlacement;
        menu.ClearValue(ContextMenu.PlacementRectangleProperty);
        menu.ClearValue(ContextMenu.PlacementProperty);
        menu.ClearValue(ContextMenu.PlacementTargetProperty);
    }

    private static void PositionTreeMenu(object sender, ContextMenuEventArgs e)
    {
        TreeViewItem row = (TreeViewItem)sender;
        if (e.CursorLeft == -1 && e.CursorTop == -1)
        {
            row.ClearValue(ContextMenuService.PlacementProperty);
            row.ClearValue(ContextMenuService.PlacementRectangleProperty);
            return;
        }

        Point pointer = Mouse.GetPosition(row);
        ContextMenuService.SetPlacementRectangle(row, new Rect(pointer, new Size(0, 0)));
        ContextMenuService.SetPlacement(row, PlacementMode.Custom);
    }

    private ContextMenu CreateTreeMenu(Entry target)
    {
        ContextMenu menu = new()
        {
            Style = (Style)FindResource("TreeActionMenu"),
            CustomPopupPlacementCallback = (size, _, _) =>
            [
                new(new Point(0, 0), PopupPrimaryAxis.Vertical),
                new(new Point(0, -size.Height), PopupPrimaryAxis.Vertical),
                new(new Point(-size.Width, 0), PopupPrimaryAxis.Vertical),
                new(new Point(-size.Width, -size.Height), PopupPrimaryAxis.Vertical)
            ]
        };
        AddCommand("New file…", entry => CreateTreeEntry(entry, false));
        AddCommand("New folder…", entry => CreateTreeEntry(entry, true));
        AddCommand("Add files…", ImportTreeFiles);
        AddCommand("Open folder in File Explorer", entry =>
        {
            _library.OpenFolderOnDesktop(entry.TargetFolder);

            return Task.CompletedTask;
        });
        if (target.Path != ".")
            AddCommand("Delete…", DeleteTreeEntry).Tag = "delete";

        MenuItem AddCommand(string label, Func<Entry, Task> command)
        {
            MenuItem item = new() { Header = label, Style = (Style)FindResource("TreeActionItem") };
            item.Click += async (_, _) =>
            {
                try
                {
                    await command(target);
                }
                catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
                {
                    MessageBox.Show(this, ex.Message, "File tree", MessageBoxButton.OK, MessageBoxImage.Warning);
                }

                RefreshWatchedTree();
            };
            menu.Items.Add(item);

            return item;
        }

        return menu;
    }

    private async Task CreateTreeEntry(Entry entry, bool folder)
    {
        string name = Interaction.InputBox(folder ? "New folder name" : "New file name", $"Add to {entry.TargetFolder}");
        if (string.IsNullOrEmpty(name))
            return;

        if (folder)
            _library.CreateFolder(entry.TargetFolder, name);
        else
            await _library.WriteFileAsync(entry.TargetFolder, name, Stream.Null);
    }

    private async Task ImportTreeFiles(Entry entry)
    {
        OpenFileDialog picker = new() { Multiselect = true, Title = $"Add files to {entry.TargetFolder}" };
        if (picker.ShowDialog(this) != true)
            return;

        List<string> failed = [];
        foreach (string path in picker.FileNames)
        {
            try
            {
                await using FileStream source = File.OpenRead(path);
                await _library.AddFileAsync(entry.TargetFolder, Path.GetFileName(path), source);
            }
            catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException)
            {
                failed.Add(Path.GetFileName(path));
            }
        }

        if (failed.Count > 0)
            throw new IOException($"Could not add {string.Join(", ", failed)}. Check the names and whether the files already exist.");
    }

    private Task DeleteTreeEntry(Entry entry)
    {
        string message = entry.DeletePrompt;
        if (_confirmDeletion(message) && SaveDraft())
        {
            _library.DeleteEntry(entry.Path, entry.Folder);
            if (_selected is not null && (_selected.Path == entry.Path ||
                _selected.Path.StartsWith(entry.Path + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)))
                ClearPreview();
        }

        return Task.CompletedTask;
    }
}