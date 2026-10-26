using System.ComponentModel;
using System.IO;
using System.Reflection;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using FileGraph;

internal static class Program
{
    [STAThread]
    private static int Main()
    {
        string testRoot = Path.Combine(AppContext.BaseDirectory, $"transfer-tests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(testRoot);
        try
        {
            Run("Copy preserves contents, timestamp, attributes and alternate streams", () =>
            {
                (string source, string destination) = CreateFiles(testRoot);
                DateTime modified = new DateTime(2024, 3, 2, 1, 2, 3, DateTimeKind.Utc);
                File.WriteAllText(source + ":details", "alternate stream");
                File.SetLastWriteTimeUtc(source, modified);
                File.SetAttributes(source, File.GetAttributes(source) | FileAttributes.ReadOnly);
                FileTransfer.Execute(source, destination, false);
                Assert(File.ReadAllText(source) == "source contents", "Source changed");
                Assert(File.ReadAllText(destination) == "source contents", "Copy differs");
                Assert(File.ReadAllText(destination + ":details") == "alternate stream", "Alternate stream lost");
                Assert(File.GetLastWriteTimeUtc(destination) == modified, "Timestamp changed");
                Assert(File.GetAttributes(destination).HasFlag(FileAttributes.ReadOnly), "Read-only attribute lost");
                AssertNoStaging(destination);
            });
            Run("Cut moves contents and alternate streams", () =>
            {
                (string source, string destination) = CreateFiles(testRoot);
                File.WriteAllText(source + ":details", "alternate stream");
                FileTransfer.Execute(source, destination, true);
                Assert(!File.Exists(source), "Source was not moved");
                Assert(File.ReadAllText(destination) == "source contents", "Moved file differs");
                Assert(File.ReadAllText(destination + ":details") == "alternate stream", "Alternate stream lost");
            });
            foreach (bool isCut in new[] { false, true })
            {
                Run($"{(isCut ? "Cut" : "Copy")} replaces an existing destination", () =>
                {
                    (string source, string destination) = CreateFiles(testRoot);
                    File.WriteAllText(destination, "existing work");
                    FileTransfer.Execute(source, destination, isCut, true);
                    Assert(File.ReadAllText(destination) == "source contents", "Replacement failed");
                    Assert(File.Exists(source) == !isCut, "Unexpected source state");
                });
                Run($"{(isCut ? "Cut" : "Copy")} keeps both with the next available number", () =>
                {
                    (string source, string destination) = CreateFiles(testRoot);
                    string folder = Path.GetDirectoryName(destination)!;
                    File.WriteAllText(destination, "existing work");
                    File.WriteAllText(Path.Combine(folder, "source (1).txt"), "first copy");
                    Directory.CreateDirectory(Path.Combine(folder, "source (2).txt"));
                    string numbered = FileTransfer.GetAvailableDestination(destination);
                    Assert(numbered == Path.Combine(folder, "source (3).txt"), "Wrong copy number");
                    FileTransfer.Execute(source, numbered, isCut);
                    Assert(File.ReadAllText(destination) == "existing work", "Original overwritten");
                    Assert(File.ReadAllText(numbered) == "source contents", "Numbered transfer failed");
                    Assert(File.Exists(source) == !isCut, "Unexpected source state");
                });
                Run($"{(isCut ? "Cut" : "Copy")} refuses replacing its own source", () =>
                {
                    (string source, string destination) = CreateFiles(testRoot);
                    ExpectFailure(() => FileTransfer.Execute(source, source, isCut, true));
                    Assert(File.ReadAllText(source) == "source contents", "Source changed");
                });
                Run($"{(isCut ? "Cut" : "Copy")} refuses an existing destination", () =>
                {
                    (string source, string destination) = CreateFiles(testRoot);
                    File.WriteAllText(destination, "existing work");
                    ExpectFailure(() => FileTransfer.Execute(source, destination, isCut));
                    Assert(File.ReadAllText(source) == "source contents", "Source changed");
                    Assert(File.ReadAllText(destination) == "existing work", "Destination overwritten");
                    AssertNoStaging(destination);
                });
                Run($"{(isCut ? "Cut" : "Copy")} refuses its own source path", () =>
                {
                    (string source, string destination) = CreateFiles(testRoot);
                    ExpectFailure(() => FileTransfer.Execute(source, source.ToUpperInvariant(), isCut));
                    Assert(File.ReadAllText(source) == "source contents", "Source changed");
                    AssertNoStaging(destination);
                });
                Run($"{(isCut ? "Cut" : "Copy")} handles a locked source", () =>
                {
                    (string source, string destination) = CreateFiles(testRoot);
                    using (FileStream locked = new FileStream(source, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                    {
                        ExpectFailure(() => FileTransfer.Execute(source, destination, isCut));
                        Assert(!File.Exists(destination), "Unexpected destination");
                    }
                    Assert(File.ReadAllText(source) == "source contents", "Source changed");
                    AssertNoStaging(destination);
                });
                Run($"{(isCut ? "Cut" : "Copy")} handles a missing destination folder", () =>
                {
                    (string source, string destination) = CreateFiles(testRoot);
                    destination = Path.Combine(Path.GetDirectoryName(destination)!, "missing", "file.txt");
                    ExpectFailure(() => FileTransfer.Execute(source, destination, isCut));
                    Assert(File.ReadAllText(source) == "source contents", "Source changed");
                    Assert(!File.Exists(destination), "Unexpected destination");
                });
            }
            Run("Copy handles destination write denial without changing source", () =>
            {
                (string source, string destination) = CreateFiles(testRoot);
                string folder = Path.GetDirectoryName(destination)!;
                DirectoryInfo directory = new DirectoryInfo(folder);
                DirectorySecurity original = directory.GetAccessControl();
                DirectorySecurity restricted = directory.GetAccessControl();
                SecurityIdentifier user = WindowsIdentity.GetCurrent().User!;
                restricted.AddAccessRule(new FileSystemAccessRule(user,
                    FileSystemRights.CreateDirectories | FileSystemRights.CreateFiles, AccessControlType.Deny));
                directory.SetAccessControl(restricted);
                try
                {
                    ExpectFailure(() => FileTransfer.Execute(source, destination, false));
                    Assert(File.ReadAllText(source) == "source contents", "Source changed");
                    Assert(!File.Exists(destination), "Unexpected destination");
                }
                finally
                {
                    directory.SetAccessControl(original);
                }
                AssertNoStaging(destination);
            });
            Run("Copy preserves large-file contents", () =>
            {
                (string source, string destination) = CreateFiles(testRoot);
                byte[] contents = new byte[16 * 1024 * 1024];
                Random.Shared.NextBytes(contents);
                File.WriteAllBytes(source, contents);
                FileTransfer.Execute(source, destination, false);
                Assert(File.ReadAllBytes(destination).AsSpan().SequenceEqual(contents), "Copy differs");
                AssertNoStaging(destination);
            });
            TestDirectoryTransfers(testRoot);
            TestWindowState(testRoot);
            Console.WriteLine("All checks passed.");
            return 0;
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine(exception);
            return 1;
        }
        finally
        {
            string absoluteRoot = Path.GetFullPath(testRoot);
            if (!absoluteRoot.StartsWith(Path.GetFullPath(AppContext.BaseDirectory), StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("Test cleanup path is outside the test output directory.");
            }
            foreach (string file in Directory.EnumerateFiles(absoluteRoot, "*", SearchOption.AllDirectories))
            {
                File.SetAttributes(file, FileAttributes.Normal);
            }
            Directory.Delete(absoluteRoot, true);
        }
    }

    private static void TestDirectoryTransfers(string testRoot)
    {
        foreach (bool isCut in new[] { false, true })
        {
            Run($"Folder {(isCut ? "cut" : "copy")} transfers nested and empty folders", () =>
            {
                (string sourceFile, string destinationFile) = CreateFiles(testRoot);
                string source = Path.GetDirectoryName(sourceFile)!;
                string destination = Path.Combine(testRoot, Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(Path.Combine(source, "empty"));
                File.WriteAllText(Path.Combine(source, "destination", "nested.txt"), "nested contents");
                FileTransfer.Execute(source, destination, isCut);
                Assert(Directory.Exists(source) == !isCut, "Unexpected source folder state");
                Assert(File.ReadAllText(Path.Combine(destination, "source.txt")) == "source contents", "File differs");
                Assert(File.ReadAllText(Path.Combine(destination, "destination", "nested.txt")) == "nested contents", "Nested file differs");
                Assert(Directory.Exists(Path.Combine(destination, "empty")), "Empty folder missing");
            });
            Run($"Folder {(isCut ? "cut" : "copy")} merges only when overwrite is selected", () =>
            {
                (string sourceFile, string destinationFile) = CreateFiles(testRoot);
                string source = Path.GetDirectoryName(sourceFile)!;
                string destination = Directory.CreateDirectory(Path.Combine(testRoot, Guid.NewGuid().ToString("N"))).FullName;
                File.WriteAllText(Path.Combine(destination, "source.txt"), "existing contents");
                File.WriteAllText(Path.Combine(destination, "keep.txt"), "keep contents");
                ExpectFailure(() => FileTransfer.Execute(source, destination, isCut));
                Assert(File.ReadAllText(Path.Combine(destination, "source.txt")) == "existing contents", "Conflict changed destination");
                FileTransfer.Execute(source, destination, isCut, true);
                Assert(File.ReadAllText(Path.Combine(destination, "source.txt")) == "source contents", "Replacement failed");
                Assert(File.ReadAllText(Path.Combine(destination, "keep.txt")) == "keep contents", "Unrelated file lost");
                Assert(Directory.Exists(source) == !isCut, "Unexpected source folder state");
            });
            Run($"Folder {(isCut ? "cut" : "copy")} rejects overlapping paths and invalid destinations", () =>
            {
                (string sourceFile, string destinationFile) = CreateFiles(testRoot);
                string source = Path.GetDirectoryName(sourceFile)!;
                ExpectFailure(() => FileTransfer.Execute(source, source + Path.DirectorySeparatorChar, isCut, true));
                ExpectFailure(() => FileTransfer.Execute(source, Path.Combine(source, "child"), isCut, true));
                ExpectFailure(() => FileTransfer.Execute(source, testRoot, isCut, true));
                ExpectFailure(() => FileTransfer.Execute(source, Path.Combine(testRoot, Guid.NewGuid().ToString("N"), "missing"), isCut));
                string occupied = Path.Combine(testRoot, Guid.NewGuid().ToString("N"));
                File.WriteAllText(occupied, "existing file");
                ExpectFailure(() => FileTransfer.Execute(source, occupied, isCut, true));
                Assert(File.ReadAllText(sourceFile) == "source contents", "Source changed");
                Assert(File.ReadAllText(occupied) == "existing file", "Destination file changed");
                Assert(!Directory.Exists(Path.Combine(source, "child")), "Descendant destination created");
            });
            Run($"Folder {(isCut ? "cut" : "copy")} preserves a locked source after failure", () =>
            {
                (string sourceFile, string destinationFile) = CreateFiles(testRoot);
                string source = Path.GetDirectoryName(sourceFile)!;
                string destination = Path.Combine(testRoot, Guid.NewGuid().ToString("N"));
                using (FileStream locked = new FileStream(sourceFile, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                {
                    ExpectFailure(() => FileTransfer.Execute(source, destination, isCut));
                }
                Assert(File.ReadAllText(sourceFile) == "source contents", "Locked source lost");
                Assert(!File.Exists(Path.Combine(destination, "source.txt")), "Locked file transferred");
            });
        }
        Run("Folder Keep both numbers the complete dotted name", () =>
        {
            string destination = Directory.CreateDirectory(Path.Combine(testRoot, "folder.name")).FullName;
            Directory.CreateDirectory(destination + " (1)");
            File.WriteAllText(destination + " (2)", "occupied");
            string numbered = FileTransfer.GetAvailableDestination(destination, true);
            Assert(numbered == destination + " (3)", "Wrong folder copy name");
            (string sourceFile, string destinationFile) = CreateFiles(testRoot);
            FileTransfer.Execute(Path.GetDirectoryName(sourceFile)!, numbered, false);
            Assert(File.ReadAllText(Path.Combine(numbered, "source.txt")) == "source contents", "Numbered folder copy failed");
        });
    }

    private static void TestWindowState(string testRoot)
    {
        Application application = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        MainWindow window = new MainWindow();
        Type nodeType = typeof(MainWindow).Assembly.GetType("FileGraph.FileNode")!;
        (string sourcePath, string destination) = CreateFiles(testRoot);
        object file = Activator.CreateInstance(nodeType, "source.txt", sourcePath, false, false)!;
        object folder = Activator.CreateInstance(nodeType, "destination", Path.GetDirectoryName(destination)!, true, false)!;
        object root = Activator.CreateInstance(nodeType, "root", Path.GetDirectoryName(sourcePath)!, true, false)!;
        System.Collections.IList children = (System.Collections.IList)nodeType.GetProperty("Children")!.GetValue(root)!;
        children.Add(file);
        children.Add(folder);
        nodeType.GetProperty("IsExpanded")!.SetValue(root, true);
        typeof(MainWindow).GetField("_root", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(window, root);
        Border fileCard = new Border();
        Border folderCard = new Border();
        Run("File and folder menus contain Copy/Cut; folder Paste starts disabled", () =>
        {
            Invoke(window, "AddTransferMenu", fileCard, file);
            Invoke(window, "AddTransferMenu", folderCard, folder);
            Assert(fileCard.ContextMenu.Items.Cast<MenuItem>().Select(item => item.Header).SequenceEqual(new[] { "Copy", "Cut" }), "Wrong file menu");
            Assert(folderCard.ContextMenu.Items.Cast<MenuItem>().Select(item => item.Header).SequenceEqual(new[] { "New folder", "Copy", "Cut", "Paste" }), "Wrong folder menu");
            Assert(!((MenuItem)folderCard.ContextMenu.Items[3]).IsEnabled, "Paste initially enabled");
        });
        Run("Root menu contains only New folder and Paste", () =>
        {
            Border rootCard = new Border();
            Invoke(window, "AddTransferMenu", rootCard, root);
            Assert(rootCard.ContextMenu.Items.Cast<MenuItem>().Select(item => item.Header)
                .SequenceEqual(new[] { "New folder", "Paste" }), "Wrong root menu");
        });
        foreach (bool isCut in new[] { false, true })
        {
            Run($"Folder {(isCut ? "cut" : "copy")} cannot paste into itself", () =>
            {
                string folderPath = Path.GetDirectoryName(destination)!;
                object sameFolder = Activator.CreateInstance(nodeType, "destination",
                    folderPath.ToUpperInvariant() + Path.DirectorySeparatorChar, true, false)!;
                Invoke(window, "BeginTransfer", folder, isCut);
                folderCard.ContextMenu.RaiseEvent(new RoutedEventArgs(ContextMenu.OpenedEvent));
                Assert(!((MenuItem)folderCard.ContextMenu.Items[3]).IsEnabled, "Self-paste enabled");
                CompletePaste(window, sameFolder);
                Assert(!Directory.Exists(Path.Combine(folderPath, "destination")), "Folder pasted into itself");
                Assert(((TextBlock)window.FindName("TransferName")).Text == "destination", "Selection changed");
                Invoke(window, "ClearTransfer");
            });
        }
        Run("Selection fills preview and enables Paste; Escape clears both", () =>
        {
            Invoke(window, "BeginTransfer", file, true);
            TextBlock name = (TextBlock)window.FindName("TransferName");
            Image icon = (Image)window.FindName("TransferIcon");
            Assert(name.Text == "source.txt" && icon.Source is not null, "Preview missing file details");
            Canvas graph = (Canvas)window.FindName("GraphCanvas");
            Border sourceCard = graph.Children.OfType<Border>().Single(card => ReferenceEquals(card.Tag, file));
            Assert(((StackPanel)sourceCard.Child).Opacity == 0.45, "Source was not shaded");
            Invoke(window, "RenderGraph", null!, false);
            sourceCard = graph.Children.OfType<Border>().Single(card => ReferenceEquals(card.Tag, file));
            Assert(((StackPanel)sourceCard.Child).Opacity == 0.45, "Redraw lost source shading");
            folderCard.ContextMenu.RaiseEvent(new RoutedEventArgs(ContextMenu.OpenedEvent));
            Assert(((MenuItem)folderCard.ContextMenu.Items[3]).IsEnabled, "Paste disabled while selected");
            using System.Windows.Interop.HwndSource keyboardSource = new System.Windows.Interop.HwndSource(new System.Windows.Interop.HwndSourceParameters());
            KeyEventArgs escape = new KeyEventArgs(Keyboard.PrimaryDevice, keyboardSource, Environment.TickCount, Key.Escape)
            {
                RoutedEvent = Keyboard.PreviewKeyDownEvent
            };
            Invoke(window, "Transfer_PreviewKeyDown", folderCard.ContextMenu, escape);
            folderCard.ContextMenu.RaiseEvent(new RoutedEventArgs(ContextMenu.OpenedEvent));
            Assert(escape.Handled && name.Text.Length == 0 && icon.Source is null, "Escape did not clear selection");
            Assert(!((MenuItem)folderCard.ContextMenu.Items[3]).IsEnabled, "Paste remains enabled");
            sourceCard = graph.Children.OfType<Border>().Single(card => ReferenceEquals(card.Tag, file));
            Assert(((StackPanel)sourceCard.Child).Opacity == 1, "Escape did not restore source");
        });
        Run("Copy paste updates the graph and clears selection", () =>
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(window.Dispatcher));
            Invoke(window, "BeginTransfer", file, false);
            CompletePaste(window, folder);
            Assert(File.Exists(sourcePath) && File.ReadAllText(destination) == "source contents", "Copy paste failed");
            System.Collections.IList copiedChildren = (System.Collections.IList)nodeType.GetProperty("Children")!.GetValue(folder)!;
            Assert(copiedChildren.Count == 1, "Copy missing from graph");
            Assert(((TextBlock)window.FindName("TransferName")).Text.Length == 0, "Preview not cleared");
            folderCard.ContextMenu.RaiseEvent(new RoutedEventArgs(ContextMenu.OpenedEvent));
            Assert(!((MenuItem)folderCard.ContextMenu.Items[3]).IsEnabled, "Paste remains enabled after copy");
        });
        Run("Cut paste removes the source node and adds the destination node", () =>
        {
            string targetPath = Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(sourcePath)!, "move-target")).FullName;
            object target = Activator.CreateInstance(nodeType, "move-target", targetPath, true, false)!;
            children.Add(target);
            Invoke(window, "BeginTransfer", file, true);
            CompletePaste(window, target);
            Assert(!File.Exists(sourcePath), "Cut did not remove source");
            Assert(File.ReadAllText(Path.Combine(targetPath, "source.txt")) == "source contents", "Cut paste failed");
            Assert(!children.Contains(file), "Source node remains");
            Assert(((System.Collections.IList)nodeType.GetProperty("Children")!.GetValue(target)!).Count == 1, "Destination node missing");
            Assert(((TextBlock)window.FindName("TransferName")).Text.Length == 0, "Preview not cleared");
        });
        foreach (bool isCut in new[] { false, true })
        {
            Run($"Folder {(isCut ? "cut" : "copy")} updates nested graph paths and clears selection", () =>
            {
                string sourceFolder = Directory.CreateDirectory(Path.Combine(testRoot, Guid.NewGuid().ToString("N"))).FullName;
                string nested = Directory.CreateDirectory(Path.Combine(sourceFolder, "nested")).FullName;
                File.WriteAllText(Path.Combine(nested, "child.txt"), "child contents");
                string targetPath = Directory.CreateDirectory(Path.Combine(testRoot, Guid.NewGuid().ToString("N"))).FullName;
                object sourceNode = Activator.CreateInstance(nodeType, Path.GetFileName(sourceFolder), sourceFolder, true, false)!;
                object targetNode = Activator.CreateInstance(nodeType, Path.GetFileName(targetPath), targetPath, true, false)!;
                children.Add(sourceNode);
                children.Add(targetNode);
                Invoke(window, "BeginTransfer", sourceNode, isCut);
                Assert(((TextBlock)window.FindName("TransferName")).Text == Path.GetFileName(sourceFolder), "Folder preview missing");
                CompletePaste(window, targetNode);
                System.Collections.IList transferredChildren = (System.Collections.IList)nodeType.GetProperty("Children")!.GetValue(targetNode)!;
                object transferred = transferredChildren[0]!;
                Assert((bool)nodeType.GetProperty("IsDirectory")!.GetValue(transferred)!, "Folder became a file node");
                string transferredPath = Path.Combine(targetPath, Path.GetFileName(sourceFolder));
                Assert((string)nodeType.GetProperty("FullPath")!.GetValue(transferred)! == transferredPath, "Wrong folder path");
                System.Collections.IList nestedNodes = (System.Collections.IList)nodeType.GetProperty("Children")!.GetValue(transferred)!;
                System.Collections.IList files = (System.Collections.IList)nodeType.GetProperty("Children")!.GetValue(nestedNodes[0])!;
                Assert((string)nodeType.GetProperty("FullPath")!.GetValue(files[0])! == Path.Combine(transferredPath, "nested", "child.txt"), "Wrong descendant path");
                Assert(children.Contains(sourceNode) == !isCut, "Unexpected source node state");
                Assert(Directory.Exists(sourceFolder) == !isCut, "Unexpected source folder state");
                Assert(((TextBlock)window.FindName("TransferName")).Text.Length == 0, "Folder preview not cleared");
            });
        }
        Run("Paste in progress blocks closing and replacing the selection", () =>
        {
            FieldInfo busy = typeof(MainWindow).GetField("_isPasting", BindingFlags.NonPublic | BindingFlags.Instance)!;
            busy.SetValue(window, true);
            CancelEventArgs closing = new CancelEventArgs();
            Invoke(window, "OnClosing", closing);
            Invoke(window, "BeginTransfer", file, false);
            Assert(closing.Cancel, "Closing was allowed");
            Assert(((TextBlock)window.FindName("TransferName")).Text.Length == 0, "Selection changed during paste");
            busy.SetValue(window, false);
        });
        window.Close();
        application.Shutdown();
    }

    private static void CompletePaste(MainWindow window, object folder)
    {
        Task paste = (Task)typeof(MainWindow).GetMethod("PasteAsync", BindingFlags.NonPublic | BindingFlags.Instance)!
            .Invoke(window, new[] { folder })!;
        DispatcherFrame frame = new DispatcherFrame();
        paste.ContinueWith(_ => window.Dispatcher.BeginInvoke(new Action(() => frame.Continue = false)));
        Dispatcher.PushFrame(frame);
        paste.GetAwaiter().GetResult();
    }

    private static void Invoke(MainWindow window, string method, params object[] arguments)
    {
        typeof(MainWindow).GetMethod(method, BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, arguments);
    }

    private static (string Source, string Destination) CreateFiles(string testRoot)
    {
        string folder = Directory.CreateDirectory(Path.Combine(testRoot, Guid.NewGuid().ToString("N"))).FullName;
        string target = Directory.CreateDirectory(Path.Combine(folder, "destination")).FullName;
        string source = Path.Combine(folder, "source.txt");
        File.WriteAllText(source, "source contents");
        return (source, Path.Combine(target, "source.txt"));
    }

    private static void AssertNoStaging(string destination)
    {
        Assert(!Directory.EnumerateFileSystemEntries(Path.GetDirectoryName(destination)!, ".filegraph-*").Any(), "Unexpected temporary file or directory");
    }

    private static Exception ExpectFailure(Action action)
    {
        try
        {
            action();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or Win32Exception)
        {
            return exception;
        }
        throw new InvalidOperationException("Expected the operation to fail.");
    }

    private static void Run(string name, Action check)
    {
        check();
        Console.WriteLine($"PASS: {name}");
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }
}
