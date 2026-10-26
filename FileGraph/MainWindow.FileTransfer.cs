using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Security;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace FileGraph;

public partial class MainWindow
{
    private FileNode? _transferSource;
    private bool _transferIsCut;
    private bool _isPasting;

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (_isPasting)
        {
            e.Cancel = true;
            StatusText.Text = "Wait for the transfer to finish before closing.";
        }
    }

    private void AddTransferMenu(Border card, FileNode node)
    {
        ContextMenu menu = new ContextMenu();
        if (!ReferenceEquals(node, _root))
        {
            MenuItem copy = new MenuItem { Header = "Copy" };
            MenuItem cut = new MenuItem { Header = "Cut" };
            copy.Click += (_, _) => BeginTransfer(node, false);
            cut.Click += (_, _) => BeginTransfer(node, true);
            menu.Items.Add(copy);
            menu.Items.Add(cut);
            menu.Opened += (_, _) =>
            {
                copy.IsEnabled = !_isPasting;
                cut.IsEnabled = !_isPasting;
            };
        }

        if (node.IsDirectory)
        {
            MenuItem newFolder = new MenuItem { Header = "New folder" };
            newFolder.Click += (_, _) => CreateFolder(node);
            menu.Items.Insert(0, newFolder);
            menu.Opened += (_, _) => newFolder.IsEnabled = !_isPasting;

            MenuItem paste = new MenuItem { Header = "Paste", IsEnabled = false };
            paste.Click += async (_, _) => await PasteAsync(node);
            menu.Items.Add(paste);
            menu.Opened += (_, _) =>
                paste.IsEnabled = CanPaste(node);
        }

        menu.PreviewKeyDown += Transfer_PreviewKeyDown;
        card.ContextMenu = menu;
    }

    private void CreateFolder(FileNode parent)
    {
        if (_isPasting)
        {
            return;
        }

        Window dialog = new Window
        {
            Owner = this,
            Title = "New folder",
            Width = 380,
            SizeToContent = SizeToContent.Height,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false
        };
        StackPanel content = new StackPanel { Margin = new Thickness(20) };
        content.Children.Add(new TextBlock { Text = "Folder name:" });
        TextBox name = new TextBox
        {
            Text = "New folder",
            Margin = new Thickness(0, 8, 0, 16)
        };
        content.Children.Add(name);
        StackPanel buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right
        };
        Button create = new Button { Content = "Create", IsDefault = true };
        Button cancel = new Button { Content = "Cancel", IsCancel = true };
        create.Click += (_, _) =>
        {
            string folderName = name.Text;
            if (string.IsNullOrWhiteSpace(folderName) ||
                folderName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                folderName.EndsWith('.') || folderName.EndsWith(' '))
            {
                MessageBox.Show(dialog, "Enter a valid folder name without a trailing dot or space.",
                    "Invalid folder name", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            string destination = Path.Combine(parent.FullPath, folderName);
            try
            {
                if (!Directory.Exists(parent.FullPath))
                {
                    throw new DirectoryNotFoundException("The parent folder no longer exists.");
                }

                if (File.Exists(destination) || Directory.Exists(destination))
                {
                    throw new IOException("An item with this name already exists.");
                }

                Directory.CreateDirectory(destination);
            }
            catch (Exception exception) when (exception is
                IOException or UnauthorizedAccessException or SecurityException or ArgumentException)
            {
                MessageBox.Show(dialog, exception.Message, "Could not create folder",
                    MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }

            dialog.DialogResult = true;
            parent.Children.Add(new FileNode(folderName, destination, true));
            parent.IsExpanded = true;
            StatusText.Text = "Folder created";
            RenderGraph();
        };
        foreach (Button button in new[] { create, cancel })
        {
            button.Padding = new Thickness(12, 6, 12, 6);
            button.Margin = new Thickness(4, 0, 0, 0);
            buttons.Children.Add(button);
        }
        content.Children.Add(buttons);
        dialog.Content = content;
        dialog.Loaded += (_, _) =>
        {
            name.Focus();
            name.SelectAll();
        };
        dialog.ShowDialog();
    }

    private void BeginTransfer(FileNode source, bool isCut)
    {
        if (_isPasting)
        {
            return;
        }

        ClearTransfer();
        _transferSource = source;
        _transferIsCut = isCut;
        TransferIcon.Source = GetIcon(source);
        TransferName.Text = source.Name;
        CompositionTarget.Rendering += UpdateTransferPreview;
        UpdateTransferPreview(null, EventArgs.Empty);
        RenderGraph();
    }

    private async Task PasteAsync(FileNode folder)
    {
        if (!CanPaste(folder) || _transferSource is not FileNode source)
        {
            return;
        }

        bool isCut = _transferIsCut;
        string destination = Path.Combine(folder.FullPath, source.Name);
        bool committed = false;
        _isPasting = true;
        string itemType = source.IsDirectory ? "folder" : "file";
        StatusText.Text = isCut ? $"Moving {itemType}..." : $"Copying {itemType}...";

        try
        {
            bool overwrite = false;
            if (File.Exists(destination) || Directory.Exists(destination))
            {
                bool? replace = ShowTransferConflict(source.Name);
                if (replace is null)
                {
                    StatusText.Text = "Operation cancelled";
                    return;
                }

                overwrite = replace.Value;
                if (!overwrite)
                {
                    destination = FileTransfer.GetAvailableDestination(destination, source.IsDirectory);
                }
            }

            await Task.Run(() =>
            {
                FileTransfer.Execute(source.FullPath, destination, isCut, overwrite);

                #if !DEBUG
                try
                {
                    LogTransfer(source.FullPath, destination, isCut);
                }
                catch
                {
                }
                #endif
            });
            committed = true;

            ScanResult? scan = source.IsDirectory
                ? await Task.Run(() => DirectoryScanner.Scan(destination, null, CancellationToken.None))
                : null;
            FileNode transferred = scan?.Root
                ?? new FileNode(Path.GetFileName(destination), destination, false);

            if (isCut && _root is not null)
            {
                RemoveTransferredNode(_root, source);
            }

            folder.Children.RemoveAll(child =>
                string.Equals(child.FullPath, destination, StringComparison.OrdinalIgnoreCase));
            folder.Children.Add(transferred);
            folder.IsExpanded = true;
            StatusText.Text = isCut ? $"{itemType} moved" : $"{itemType} copied";
            if (scan is not null && scan.ErrorCount > 0)
            {
                StatusText.Text += $" · {scan.ErrorCount:N0} graph scan errors";
            }
            ClearTransfer();
            RenderGraph();
        }
        catch (Exception exception) when (committed || exception is
            IOException or UnauthorizedAccessException or SecurityException or Win32Exception)
        {
            StatusText.Text = committed ? "Transfer completed; graph update failed" : "Paste failed";
            string message = committed
                ? $"The transfer completed at {destination}. Reload the folder to refresh the graph.\n\n{exception.Message}"
                : source.IsDirectory
                    ? $"The folder transfer failed. Some items may already have transferred. Reload the folder to refresh the graph.\n\n{exception.Message}"
                    : exception.Message;
            MessageBox.Show(this, message, StatusText.Text,
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            _isPasting = false;
            ClearTransfer();
            foreach (Border card in GraphCanvas.Children.OfType<Border>())
            {
                if (ReferenceEquals(card.Tag, source) && card.Child is StackPanel content)
                {
                    content.Opacity = 1;
                }
            }
        }
    }

    private bool CanPaste(FileNode folder)
    {
        return _transferSource is FileNode source && !_isPasting &&
            (!source.IsDirectory || !string.Equals(
                Path.TrimEndingDirectorySeparator(Path.GetFullPath(source.FullPath)),
                Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder.FullPath)),
                StringComparison.OrdinalIgnoreCase));
    }

    private static void LogTransfer(string source, string destination, bool isCut)
    {
        try
        {
            string timestamp = DateTime.Now.ToString(
                "dd-MM-yyyy HH:mm:ss", CultureInfo.InvariantCulture);
            string folder = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "FileGraph");
            Directory.CreateDirectory(folder);

            string[] fields = [timestamp, isCut ? "Cut" : "Copy", source, destination];
            string row = string.Join(",", fields.Select(
                field => $"\"{field.Replace("\"", "\"\"")}\""));

            using FileStream stream = new(
                Path.Combine(folder, "file_operations.csv"),
                FileMode.Append,
                FileAccess.Write,
                FileShare.None);
            using StreamWriter writer = new(stream);
            writer.WriteLine(row);
        }
        catch
        {
        }
    }

    private bool? ShowTransferConflict(string fileName)
    {
        Window dialog = new Window
        {
            Owner = this,
            Title = "Item already exists",
            Width = 460,
            SizeToContent = SizeToContent.Height,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false
        };
        StackPanel content = new StackPanel { Margin = new Thickness(20) };
        content.Children.Add(new TextBlock
        {
            Text = $"An item named \"{fileName}\" already exists in this folder. " +
                "Replace merges folder contents and overwrites matching files.",
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 16)
        });
        StackPanel buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right
        };
        Button cancel = new Button
        {
            Content = "Cancel",
            IsCancel = true,
            IsDefault = true
        };
        Button replace = new Button { Content = "Replace (overwrite)" };
        Button keepBoth = new Button { Content = "Keep both" };
        bool overwrite = false;
        replace.Click += (_, _) =>
        {
            overwrite = true;
            dialog.DialogResult = true;
        };
        keepBoth.Click += (_, _) => dialog.DialogResult = true;
        foreach (Button button in new[] { replace, keepBoth, cancel })
        {
            button.Padding = new Thickness(12, 6, 12, 6);
            button.Margin = new Thickness(4, 0, 0, 0);
            buttons.Children.Add(button);
        }
        content.Children.Add(buttons);
        dialog.Content = content;
        return dialog.ShowDialog() == true ? overwrite : null;
    }

    private static bool RemoveTransferredNode(FileNode parent, FileNode source)
    {
        if (parent.Children.Remove(source))
        {
            return true;
        }

        foreach (FileNode child in parent.Children)
        {
            if (child.IsDirectory && RemoveTransferredNode(child, source))
            {
                return true;
            }
        }

        return false;
    }

    private void UpdateTransferPreview(object? sender, EventArgs e)
    {
        Point pointer = Mouse.GetPosition(TransferOverlay);
        bool inside = IsActive && pointer.X >= 0 && pointer.Y >= 0 &&
            pointer.X < TransferOverlay.ActualWidth &&
            pointer.Y < TransferOverlay.ActualHeight;
        TransferPreview.Visibility = inside ? Visibility.Visible : Visibility.Collapsed;
        Canvas.SetLeft(TransferPreview, Math.Max(0, Math.Min(pointer.X + 16,
            TransferOverlay.ActualWidth - TransferPreview.ActualWidth)));
        Canvas.SetTop(TransferPreview, Math.Max(0, Math.Min(pointer.Y + 16,
            TransferOverlay.ActualHeight - TransferPreview.ActualHeight)));
    }

    private void Transfer_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || _transferSource is null || _isPasting)
        {
            return;
        }

        if (sender is ContextMenu menu)
        {
            menu.IsOpen = false;
        }

        ClearTransfer();
        RenderGraph();
        e.Handled = true;
    }

    private void ClearTransfer()
    {
        CompositionTarget.Rendering -= UpdateTransferPreview;
        _transferSource = null;
        TransferPreview.Visibility = Visibility.Collapsed;
        TransferIcon.Source = null;
        TransferName.Text = string.Empty;
    }
}
