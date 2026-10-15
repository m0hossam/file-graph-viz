using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using WindowsAPICodePack.Dialogs;

namespace FileGraph;

public partial class MainWindow : Window
{
    private const double NodeWidth = 236;
    private const double NodeHeaderHeight = 44;
    private const double HorizontalStep = 330;
    private const double LeafSpacing = 124;
    private const double GraphMargin = 44;
    private const double MinimumZoom = 0.08;
    private const double MaximumZoom = 3.0;
    private const string AllFilesExtension = "*";

    private readonly MatrixTransform _graphTransform = new(Matrix.Identity);
    private readonly Dictionary<string, ImageSource> _iconCache = new(StringComparer.OrdinalIgnoreCase);
    private FileNode? _root;
    private CancellationTokenSource? _scanCancellation;
    private int _scanGeneration;
    private bool _isPanning;
    private Point _panStart;
    private double _panStartOffsetX;
    private double _panStartOffsetY;
    private HashSet<FileNode> _includedNodes = [];
    private string _activeSearch = string.Empty;
    private HashSet<string> _activeFilter = new()
    {
        AllFilesExtension
    };
    private readonly Dictionary<string, (string Label, string Icon)> _extensionInfo = new()
    {
        [".xlsx"] = ("Excel", "xlsx.png"),
        [".xls"] = ("Excel", "xlsx.png"),
        [".xlsm"] = ("Excel", "xlsx.png"),
        [".xlsb"] = ("Excel", "xlsx.png"),
        [".xlam"] = ("Excel", "xlsx.png"),
        [".csv"] = ("Excel", "xlsx.png"),

        [".docx"] = ("Word", "docx.png"),
        [".doc"] = ("Word", "docx.png"),
        [".docm"] = ("Word", "docx.png"),
        [".dotx"] = ("Word", "docx.png"),
        [".dotm"] = ("Word", "docx.png"),

        [".pptx"] = ("Powerpoint", "pptx.png"),
        [".ppt"] = ("Powerpoint", "pptx.png"),
        [".ppsx"] = ("Powerpoint", "pptx.png"),
        [".pps"] = ("Powerpoint", "pptx.png"),
        [".potx"] = ("Powerpoint", "pptx.png"),
        [".pot"] = ("Powerpoint", "pptx.png"),
        [".pptm"] = ("Powerpoint", "pptx.png"),
        [".potm"] = ("Powerpoint", "pptx.png"),

        [".mpp"] = ("Project", "mpp.png"),
        [".mpt"] = ("Project", "mpp.png"),

        ["vsdx"] = ("Visio", "vsdx.png"),
        ["vsd"] = ("Visio", "vsdx.png"),
        ["vstx"] = ("Visio", "vsdx.png"),
        ["vst"] = ("Visio", "vsdx.png"),
        ["vsdm"] = ("Visio", "vsdx.png"),
        ["vdx"] = ("Visio", "vsdx.png"),
        ["vssx"] = ("Visio", "vsdx.png"),
        ["vss"] = ("Visio", "vsdx.png"),
        ["vdw"] = ("Visio", "vsdx.png"),
        ["vsx"] = ("Visio", "vsdx.png"),
        ["vtx"] = ("Visio", "vsdx.png"),

        [".pdf"] = ("PDF", "pdf.png"),

        [".rvt"] = ("Revit", "rvt.png"),
        [".rfa"] = ("Revit Family", "rfa.png"),

        [".dwg"] = ("AutoCAD", "dwg.png"),

        [".png"] = ("Images", "image.png"),
        [".jpg"] = ("Images", "image.png"),
        [".jpeg"] = ("Images", "image.png")
    };

    public MainWindow()
    {
        InitializeComponent();
        GraphCanvas.RenderTransform = _graphTransform;
    }

    private async void SelectFolderButton_Click(object sender, RoutedEventArgs e)
    {
        using CommonOpenFileDialog dialog = new CommonOpenFileDialog
        {
            IsFolderPicker = true,
            Title = "Select the starting directory"
        };

        if (dialog.ShowDialog() != CommonFileDialogResult.Ok || string.IsNullOrWhiteSpace(dialog.FileName))
        {
            return;
        }

        await LoadDirectoryAsync(dialog.FileName);
    }

    private async Task LoadDirectoryAsync(string path)
    {
        _scanCancellation?.Cancel();
        CancellationTokenSource cancellation = new CancellationTokenSource();
        _scanCancellation = cancellation;
        int generation = ++_scanGeneration;

        _root = null;
        PathText.Text = path;
        StatusText.Text = "Scanning directory...";
        EmptyStatePanel.Visibility = Visibility.Visible;
        RenderGraph();

        Progress<ScanProgress> progress = new Progress<ScanProgress>(update =>
        {
            if (generation == _scanGeneration)
            {
                StatusText.Text = $"Scanning... {update.EntryCount:N0} entries checked, {update.ErrorCount:N0} access errors";
            }
        });

        try
        {
            ScanResult result = await Task.Run(() => DirectoryScanner.Scan(path, progress, cancellation.Token), cancellation.Token);
            if (generation != _scanGeneration)
            {
                return;
            }

            _root = result.Root;
            _root.IsExpanded = true;
            ApplyFilterAndRender();
            StatusText.Text = result.ErrorCount == 0
                ? $"{result.EntryCount:N0} entries scanned"
                : $"{result.EntryCount:N0} entries scanned · {result.ErrorCount:N0} access or I/O errors";
            FitToView();
        }
        catch (OperationCanceledException)
        {
            if (generation == _scanGeneration)
            {
                StatusText.Text = "Scan cancelled";
            }
        }
        catch (Exception exception)
        {
            if (generation == _scanGeneration)
            {
                _root = null;
                RenderGraph();
                StatusText.Text = "Could not scan this directory";
                MessageBox.Show(this, exception.Message, "Directory scan failed", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
        finally
        {
            if (ReferenceEquals(_scanCancellation, cancellation))
            {
                _scanCancellation = null;
            }

            cancellation.Dispose();
        }
    }

    private void ApplyFilterAndRender()
    {
        FiltersText.Visibility = _activeFilter.Contains(AllFilesExtension) && _activeSearch.Length == 0
            ? Visibility.Hidden
            : Visibility.Visible;

        if (_root is null)
        {
            RenderGraph();
            return;
        }

        _includedNodes = BuildIncludedNodes(_root, _activeFilter, _activeSearch);
        _includedNodes.Add(_root);

        bool hasFilters = !_activeFilter.Contains(AllFilesExtension) || _activeSearch.Length > 0;
        ExpandIncludedPaths(_root, _includedNodes, hasFilters);
        _root.IsExpanded = true;

        RenderGraph();
    }

    private static HashSet<FileNode> BuildIncludedNodes(FileNode root, HashSet<string> extensionFilter, string search)
    {
        HashSet<FileNode> included = new HashSet<FileNode>();
        if (extensionFilter.Contains(AllFilesExtension) && search.Length == 0)
        {
            AddAllNodes(root, included);
            return included;
        }

        MarkMatchingFilesAndAncestors(root, extensionFilter, search, included);
        return included;
    }

    private static void AddAllNodes(FileNode node, HashSet<FileNode> included)
    {
        included.Add(node);
        foreach (FileNode child in node.Children)
        {
            AddAllNodes(child, included);
        }
    }

    private static bool MarkMatchingFilesAndAncestors(FileNode node, HashSet<string> extensionFilter, string search, HashSet<FileNode> included)
    {
        if (!node.IsDirectory)
        {
            if ((!extensionFilter.Contains(AllFilesExtension) && !extensionFilter.Contains(node.Extension)) ||
                !node.Name.Contains(search, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            included.Add(node);
            return true;
        }

        bool hasMatchingDescendant = false;
        foreach (FileNode child in node.Children)
        {
            if (MarkMatchingFilesAndAncestors(child, extensionFilter, search, included))
            {
                hasMatchingDescendant = true;
            }
        }

        if (hasMatchingDescendant)
        {
            included.Add(node);
        }

        return hasMatchingDescendant;
    }

    private static void ExpandIncludedPaths(FileNode node, HashSet<FileNode> included, bool expand)
    {
        if (!node.IsDirectory)
        {
            return;
        }

        bool hasIncludedChild = false;
        foreach (FileNode child in node.Children)
        {
            if (included.Contains(child))
            {
                hasIncludedChild = true;
                ExpandIncludedPaths(child, included, expand);
            }
        }

        node.IsExpanded = expand && hasIncludedChild;
    }

    private void RenderGraph(FileNode? centerOnNode = null)
    {
        GraphCanvas.Children.Clear();

        if (_root is null)
        {
            GraphCanvas.Width = 1;
            GraphCanvas.Height = 1;
            EmptyTitleTextBlock.Text = "Explore your files";
            EmptyDescriptionTextBlock.Text = "Select a directory to build an interactive folder graph.";
            EmptyStatePanel.Visibility = Visibility.Visible;
            return;
        }

        _includedNodes = BuildIncludedNodes(_root, _activeFilter, _activeSearch);
        _includedNodes.Add(_root);
        Dictionary<FileNode, NodePosition> positions = new Dictionary<FileNode, NodePosition>();
        double nextLeafY = GraphMargin;
        LayoutNode(_root, 0, positions, ref nextLeafY);

        foreach (KeyValuePair<FileNode, NodePosition> pair in positions)
        {
            FileNode parent = pair.Key;
            NodePosition parentPosition = pair.Value;
            if (!parent.IsDirectory || !parent.IsExpanded)
            {
                continue;
            }

            foreach (FileNode child in parent.Children)
            {
                if (!positions.TryGetValue(child, out NodePosition? childPosition))
                {
                    continue;
                }

                double startX = parentPosition.X + NodeWidth;
                double endX = childPosition.X;
                double middleX = startX + (endX - startX) / 2;
                double parentY = parentPosition.Y + NodeHeaderHeight / 2;
                double childY = childPosition.Y + NodeHeaderHeight / 2;
                Polyline line = new Polyline
                {
                    Points = new PointCollection
                    {
                        new(startX, parentY),
                        new(middleX, parentY),
                        new(middleX, childY),
                        new(endX, childY)
                    },
                    Stroke = new SolidColorBrush(Color.FromRgb(190, 200, 214)),
                    StrokeThickness = 1.35,
                    StrokeLineJoin = PenLineJoin.Round,
                    IsHitTestVisible = false
                };
                GraphCanvas.Children.Add(line);
            }
        }

        foreach (KeyValuePair<FileNode, NodePosition> pair in positions)
        {
            AddNodeVisual(pair.Key, pair.Value);
        }

        double maximumX = positions.Values.Max(position => position.X + NodeWidth);
        GraphCanvas.Width = Math.Max(1, maximumX + GraphMargin);
        GraphCanvas.Height = Math.Max(1, nextLeafY + GraphMargin);
        bool noMatches = _includedNodes.Count == 1 &&
            (!_activeFilter.Contains(AllFilesExtension) || _activeSearch.Length > 0);
        EmptyStatePanel.Visibility = noMatches ? Visibility.Visible : Visibility.Collapsed;

        if (noMatches)
        {
            EmptyTitleTextBlock.Text = "No matching files";
            EmptyDescriptionTextBlock.Text = $"No matching files were found under this folder.";
        }

        if (centerOnNode is not null && positions.TryGetValue(centerOnNode, out NodePosition? centerPosition))
        {
            CenterOnNode(centerPosition);
        }
    }

    private double LayoutNode(FileNode node, int depth, Dictionary<FileNode, NodePosition> positions, ref double nextLeafY)
    {
        List<FileNode> visibleChildren = node.IsDirectory && node.IsExpanded
            ? node.Children.Where(_includedNodes.Contains).ToList()
            : [];

        double y;
        if (visibleChildren.Count == 0)
        {
            y = nextLeafY;
            nextLeafY += LeafSpacing;
        }
        else
        {
            double firstY = LayoutNode(visibleChildren[0], depth + 1, positions, ref nextLeafY);
            double lastY = firstY;
            for (int index = 1; index < visibleChildren.Count; index++)
            {
                lastY = LayoutNode(visibleChildren[index], depth + 1, positions, ref nextLeafY);
            }

            y = (firstY + lastY) / 2;
        }

        positions[node] = new NodePosition(GraphMargin + depth * HorizontalStep, y);
        return y;
    }

    private void AddNodeVisual(FileNode node, NodePosition position)
    {
        bool canToggleExpansion =
            node.IsDirectory &&
            node.Children.Any(_includedNodes.Contains) &&
            !node.IsReparsePoint;

        if (canToggleExpansion)
        {
            TextBlock expansionLabel = new TextBlock
            {
                Text = node.IsExpanded ? "−" : "+",
                Width = 25,
                Height = 19,
                TextAlignment = TextAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                FontSize = 14,
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(Color.FromRgb(65, 80, 100)),
                Background = Brushes.Transparent
            };

            Canvas.SetLeft(
                expansionLabel,
                position.X + (NodeWidth - expansionLabel.Width) / 2);

            Canvas.SetTop(expansionLabel, position.Y - 22);

            GraphCanvas.Children.Add(expansionLabel);
        }

        StackPanel nodeContent = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center
        };
        nodeContent.Children.Add(new Image
        {
            Source = GetIcon(node),
            Width = 29,
            Height = 29,
            Stretch = Stretch.Uniform,
            Margin = new Thickness(0, 0, 9, 0)
        });
        nodeContent.Children.Add(new TextBlock
        {
            Text = node.Name,
            MaxWidth = 178,
            FontSize = 12.5,
            FontWeight = node.IsDirectory ? FontWeights.SemiBold : FontWeights.Normal,
            Foreground = new SolidColorBrush(Color.FromRgb(49, 63, 82)),
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
            ToolTip = node.Name
        });

        Border card = new Border
        {
            Width = NodeWidth,
            Height = NodeHeaderHeight,
            Padding = new Thickness(10, 6, 10, 6),
            Background = Brushes.White,
            BorderBrush = new SolidColorBrush(node.IsDirectory
                ? Color.FromRgb(200, 211, 226)
                : Color.FromRgb(221, 226, 234)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            ToolTip = node.FullPath,
            Child = nodeContent,
            Cursor = canToggleExpansion || !node.IsDirectory ? Cursors.Hand : Cursors.Arrow
        };
        if (canToggleExpansion)
        {
            card.MouseLeftButtonUp += (_, e) =>
            {
                e.Handled = true;

                bool isExpanding = !node.IsExpanded;
                node.IsExpanded = isExpanding;

                RenderGraph(isExpanding ? node : null);
            };
        }
        else if (!node.IsDirectory)
        {
            card.MouseLeftButtonDown += (_, e) =>
            {
                if (e.ClickCount == 2)
                {
                    e.Handled = true;
                    OpenFile(node.FullPath);
                }
            };
        }
        Canvas.SetLeft(card, position.X);
        Canvas.SetTop(card, position.Y);
        GraphCanvas.Children.Add(card);

        Grid actionHost = new Grid
        {
            Width = NodeWidth,
            Height = 27
        };
        StackPanel actions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Center
        };
        actionHost.Children.Add(actions);
        Button openButton = new Button
        {
            Content = "Open in Explorer",
            Width = 169,
            Style = (Style)FindResource("NodeActionButtonStyle"),
            ToolTip = node.IsDirectory ? "Open this folder in File Explorer" : "Open the parent folder and select this file"
        };
        openButton.Click += (_, _) => OpenInExplorer(node);
        actions.Children.Add(openButton);

        Button copyButton = new Button
        {
            Width = 29,
            Margin = new Thickness(5, 0, 0, 0),
            Padding = new Thickness(4),
            Style = (Style)FindResource("NodeActionButtonStyle"),
            ToolTip = "Copy full path"
        };
        copyButton.Content = new Image
        {
            Source = GetIcon("copy.png"),
            Width = 15,
            Height = 15,
            Stretch = Stretch.Uniform
        };
        copyButton.Click += (_, _) => CopyPath(node.FullPath);
        actions.Children.Add(copyButton);

        Canvas.SetLeft(actionHost, position.X);
        Canvas.SetTop(actionHost, position.Y + NodeHeaderHeight + 4);
        GraphCanvas.Children.Add(actionHost);
    }

    private void OpenFile(string path)
    {
        try
        {
            Process.Start(new ProcessStartInfo(path)
            {
                UseShellExecute = true
            });
        }
        catch (Exception exception) when (exception is IOException or InvalidOperationException or System.ComponentModel.Win32Exception or UnauthorizedAccessException)
        {
            MessageBox.Show(this, exception.Message, "Could not open file", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private ImageSource GetIcon(FileNode node)
    {
        if (node.IsDirectory)
        {
            return GetIcon("folder.png");
        }

        if (_extensionInfo.TryGetValue(node.Extension, out var extensionInfo))
        {
            return GetIcon(extensionInfo.Icon);
        }

        return GetIcon("file.png");
    }

    private ImageSource GetIcon(string iconFile)
    {
        if (_iconCache.TryGetValue(iconFile, out ImageSource? cachedIcon))
        {
            return cachedIcon;
        }

        BitmapImage icon = new BitmapImage();
        icon.BeginInit();
        icon.UriSource = new Uri($"pack://application:,,,/Assets/Icons/{iconFile}", UriKind.Absolute);
        icon.CacheOption = BitmapCacheOption.OnLoad;
        icon.EndInit();
        icon.Freeze();
        _iconCache[iconFile] = icon;
        return icon;
    }

    private void OpenInExplorer(FileNode node)
    {
        try
        {
            string arguments = node.IsDirectory
                ? $"\"{node.FullPath}\""
                : $"/select,\"{node.FullPath}\"";
            Process.Start(new ProcessStartInfo("explorer.exe", arguments)
            {
                UseShellExecute = true
            });
        }
        catch (Exception exception) when (exception is IOException or InvalidOperationException or System.ComponentModel.Win32Exception or UnauthorizedAccessException)
        {
            MessageBox.Show(this, exception.Message, "Could not open File Explorer", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void CopyPath(string path)
    {
        try
        {
            Clipboard.SetText(path);
        }
        catch (Exception exception) when (exception is System.Runtime.InteropServices.ExternalException or InvalidOperationException)
        {
            MessageBox.Show(this, exception.Message, "Could not copy path", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void ZoomInButton_Click(object sender, RoutedEventArgs e) => ZoomAtViewportCenter(1.2);

    private void ZoomOutButton_Click(object sender, RoutedEventArgs e) => ZoomAtViewportCenter(1 / 1.2);

    private void FitViewButton_Click(object sender, RoutedEventArgs e) => FitToView();

    private void ZoomAtViewportCenter(double factor)
    {
        ZoomAt(new Point(GraphViewport.ActualWidth / 2, GraphViewport.ActualHeight / 2), factor);
    }

    private void ZoomAt(Point center, double factor)
    {
        Matrix matrix = _graphTransform.Matrix;
        double currentScale = matrix.M11;
        double targetScale = Math.Clamp(currentScale * factor, MinimumZoom, MaximumZoom);
        double adjustedFactor = targetScale / currentScale;
        matrix.ScaleAt(adjustedFactor, adjustedFactor, center.X, center.Y);
        _graphTransform.Matrix = matrix;
    }

    private void CenterOnNode(NodePosition position)
    {
        if (GraphViewport.ActualWidth <= 0 ||
            GraphViewport.ActualHeight <= 0)
        {
            return;
        }

        Matrix matrix = _graphTransform.Matrix;
        double scale = matrix.M11;

        double nodeCenterX = position.X + NodeWidth / 2;
        double nodeCenterY = position.Y + NodeHeaderHeight / 2;

        matrix.OffsetX = GraphViewport.ActualWidth / 2
            - nodeCenterX * scale;

        matrix.OffsetY = GraphViewport.ActualHeight / 2
            - nodeCenterY * scale;

        _graphTransform.Matrix = matrix;
    }

    private void FitToView()
    {
        if (_root is null || GraphViewport.ActualWidth <= 0 || GraphViewport.ActualHeight <= 0 || GraphCanvas.Width <= 0 || GraphCanvas.Height <= 0)
        {
            return;
        }

        double availableWidth = Math.Max(1, GraphViewport.ActualWidth - 64);
        double availableHeight = Math.Max(1, GraphViewport.ActualHeight - 64);
        double scale = Math.Clamp(Math.Min(availableWidth / GraphCanvas.Width, availableHeight / GraphCanvas.Height), MinimumZoom, 1.5);
        double offsetX = (GraphViewport.ActualWidth - GraphCanvas.Width * scale) / 2;
        double offsetY = (GraphViewport.ActualHeight - GraphCanvas.Height * scale) / 2;
        _graphTransform.Matrix = new Matrix(scale, 0, 0, scale, offsetX, offsetY);
    }

    private void GraphViewport_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        ZoomAt(e.GetPosition(GraphViewport), e.Delta > 0 ? 1.12 : 1 / 1.12);
        e.Handled = true;
    }

    private void GraphViewport_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Middle)
        {
            return;
        }

        _isPanning = true;
        _panStart = e.GetPosition(GraphViewport);
        Matrix matrix = _graphTransform.Matrix;
        _panStartOffsetX = matrix.OffsetX;
        _panStartOffsetY = matrix.OffsetY;
        GraphViewport.Cursor = Cursors.Hand;
        GraphViewport.CaptureMouse();
        e.Handled = true;
    }

    private void GraphViewport_MouseMove(object sender, MouseEventArgs e)
    {
        if (!_isPanning)
        {
            return;
        }

        Point current = e.GetPosition(GraphViewport);
        Vector delta = current - _panStart;
        Matrix matrix = _graphTransform.Matrix;
        matrix.OffsetX = _panStartOffsetX + delta.X;
        matrix.OffsetY = _panStartOffsetY + delta.Y;
        _graphTransform.Matrix = matrix;
    }

    private void GraphViewport_MouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isPanning || e.ChangedButton != MouseButton.Middle)
        {
            return;
        }

        _isPanning = false;
        GraphViewport.ReleaseMouseCapture();
        GraphViewport.Cursor = Cursors.Arrow;
    }

    private void FiltersButton_Click(object sender, RoutedEventArgs e)
    {
        FiltersWindow filtersWindow = new FiltersWindow(
            AllFilesExtension,
            _extensionInfo.ToDictionary(x => x.Key, x => x.Value.Label),
            _activeFilter)
        {
            Owner = this
        };

        if (filtersWindow.ShowDialog() == true)
        {
            _activeFilter = filtersWindow.SelectedExtensions;
            _activeSearch = SearchTextBox.Text.Trim();
            ApplyFilterAndRender();
        }
    }

    private void SearchButton_Click(object sender, RoutedEventArgs e)
    {
        _activeSearch = SearchTextBox.Text.Trim();
        ApplyFilterAndRender();
    }

    private void ResetSearchButton_Click(object sender, RoutedEventArgs e)
    {
        SearchTextBox.Clear();
        SearchButton_Click(sender, e);
    }

    protected override void OnClosed(EventArgs e)
    {
        _scanCancellation?.Cancel();
        base.OnClosed(e);
    }

    private sealed record NodePosition(double X, double Y);
}
