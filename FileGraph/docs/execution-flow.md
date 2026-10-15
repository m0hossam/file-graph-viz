# Execution flow

These diagrams trace the current C# code and its XAML event bindings. Boxes name actual methods or describe their immediate work; arrows show execution order. Recursive calls are marked explicitly.

## 1. Startup and main operations

```mermaid
flowchart TD
    A["App.xaml: StartupUri = MainWindow.xaml"] --> B["MainWindow(): InitializeComponent<br/>Attach _graphTransform to GraphCanvas"]
    B --> C["Wait for user input"]
    C --> D["Select folder → LoadDirectoryAsync"]
    C --> E["Filters → FiltersWindow → ApplyFilterAndRender"]
    C --> F["Click folder card → toggle IsExpanded → RenderGraph"]
    C --> G["Pan / zoom / fit → update _graphTransform"]
    C --> H["Node buttons → OpenInExplorer / CopyPath"]
```

`MainWindow.xaml.cs` coordinates everything. `DirectoryScanner.cs` builds the tree; `FileNode.cs` stores it; `FiltersWindow.xaml.cs` collects selected extensions. `App.xaml.cs` has no custom startup logic.

## 2. Select and scan a folder

```mermaid
flowchart TD
    A["SelectFolderButton_Click: folder picker"] -->|Folder accepted| B["LoadDirectoryAsync: cancel previous scan<br/>Increment _scanGeneration"]
    B --> C["Clear _root, show scanning status<br/>RenderGraph clears old canvas"]
    C --> D["Task.Run: DirectoryScanner.Scan<br/>Build FileNode tree on background thread"]
    D --> E["await resumes on UI thread"]
    E -->|Current generation| F["Store result.Root in _root<br/>Root is expanded"]
    F --> G["ApplyFilterAndRender"]
    G --> H["Update scan status → FitToView"]
    E -->|Older generation| I["Discard result"]
    D -->|Cancelled| J["Show cancelled status if current scan"]
    D -->|Unexpected error| K["If current: clear graph<br/>Show failure status and error dialog"]
```

Cancelling the picker leaves the current graph alone. Progress reports update the status on the UI thread only for the current generation. Each scan disposes its cancellation source in `finally`; closing the window also requests cancellation.

### Inside DirectoryScanner

```mermaid
flowchart TD
    A["Scan: create root FileNode"] --> B["ScanChildren: enumerate directory entries<br/>Check cancellation"]
    B --> C["Read entry attributes"]
    C -->|Hidden or system| D["Skip entry"]
    C -->|Other entry| E["Create child FileNode<br/>Add to parent.Children; increment count"]
    E -->|Directory, not a reparse point| F["ScanChildren(child): recurse"]
    E -->|File or reparse point| G["Continue to next entry"]
    F --> G
    D --> G
    C -->|Recoverable access / I/O / security error| H["Count error and continue where possible"]
    H --> G
    B -->|Enumeration finished| I["Return to caller"]
    I -->|Root scan finished| J["Report final progress<br/>Return ScanResult"]
```

The complete accessible tree is scanned regardless of the active filter or expansion state. Directory reparse points are stored but not traversed. Progress is reported every 128 added entries and at completion; the entry count excludes skipped hidden/system entries and the root.

## 3. Apply filters

```mermaid
flowchart TD
    A["FiltersButton_Click → open FiltersWindow"] --> B["BuildFileTypeList: group extensions by label<br/>Initialize checkboxes from current filter"]
    B --> C["User changes checkboxes<br/>Synchronize All Files checkbox"]
    C --> D["ApplyFilters_Click: SelectedExtensions<br/>Either '*' or checked extensions; DialogResult = true"]
    D --> E["MainWindow: replace _activeFilter<br/>Update FiltersText visibility"]
    E --> F["ApplyFilterAndRender → BuildIncludedNodes"]
    F -->|Contains '*'| G["AddAllNodes: include entire tree"]
    F -->|Specific extensions| H["MarkMatchingFilesAndAncestors:<br/>include matching files and their folder paths"]
    G --> I["Always include root"]
    H --> I
    I -->|Specific extensions| J["ExpandIncludedPaths: expand folders<br/>with included children"]
    I -->|All files| K["RenderGraph"]
    J --> K
```

Closing the dialog without applying leaves the active filter unchanged. Filtering does not rescan the disk or remove nodes from `Children`. Selecting all listed types produces `'*'`, which also includes unlisted extensions. Returning to All Files preserves existing expansion states; applying specific extensions expands matching paths.

## 4. Render and lay out the graph

```mermaid
flowchart TD
    A["RenderGraph(centerOnNode = null)"] --> B["Clear GraphCanvas.Children"]
    B -->|No root| C["Reset canvas size<br/>Show initial empty state; return"]
    B -->|Root exists| D["Rebuild _includedNodes<br/>Always include root"]
    D --> E["LayoutNode: recursively calculate positions<br/>Only included children of expanded folders"]
    E --> F["Draw parent-child connector polylines"]
    F --> G["AddNodeVisual for each positioned node<br/>Card, icon, expansion label, action buttons"]
    G --> H["Set canvas dimensions<br/>Show no-matches message when appropriate"]
    H -->|Center requested and node visible| I["CenterOnNode: adjust transform offsets"]
```

`LayoutNode` places each depth in a column (`X = margin + depth × HorizontalStep`). A node with no visible children takes the next vertical slot; a parent sits halfway between its first and last visible child. Connectors are added before cards so they appear behind them. `GetIcon` loads bundled PNGs once and reuses `_iconCache`.

`RenderGraph` rebuilds the inclusion set even when `ApplyFilterAndRender` has just built it. It recreates all visible canvas elements on every call. The no-matches check is literally “only root positioned and filter is not `'*'`”; it does not separately count matching files.

## 5. Expand or collapse a folder

```mermaid
flowchart LR
    A["Folder card MouseLeftButtonUp"] --> B["Toggle node.IsExpanded"]
    B -->|Expanding| C["RenderGraph(node)"]
    C --> D["Rebuild visible graph<br/>Center expanded folder"]
    B -->|Collapsing| E["RenderGraph(null)"]
    E --> F["Rebuild visible graph<br/>Keep current transform"]
```

The clickable target is the folder card; the plus/minus label is only a visual indicator. Toggling is enabled only for directories with an included child that are not reparse points. Children are already in memory, so expanding never starts a scan.

## 6. View controls and node actions

```mermaid
flowchart LR
    A["Zoom +/- buttons"] --> B["ZoomAtViewportCenter"]
    B --> C["ZoomAt: clamp scale; ScaleAt"]
    D["Mouse wheel"] --> C
    E["Fit view button<br/>or successful folder load"] --> F["FitToView: calculate scale and offsets"]
    G["Left mouse down on empty canvas"] --> H["Capture mouse; store start position and offsets"]
    H --> I["MouseMove: update offsets while panning"]
    I --> J["Mouse up: stop panning; release capture"]
    C --> K["Update _graphTransform.Matrix"]
    F --> K
    I --> K
```

Zoom buttons use the viewport center; the wheel uses the pointer position. These operations transform the existing canvas without calling `RenderGraph` or changing the tree.

```mermaid
flowchart LR
    A["Open in Explorer button"] --> B["OpenInExplorer(node)"]
    B --> C["Process.Start explorer.exe<br/>Folder: open path; file: /select,path"]
    D["Copy button"] --> E["CopyPath(node.FullPath)"]
    E --> F["Clipboard.SetText"]
    C -->|Handled failure| G["Show error dialog"]
    F -->|Handled failure| G
```

## 7. Copy, cut, paste and cancellation

Before this change, right-clicking a node had no action. The existing copy button copied its path as text.

```mermaid
flowchart LR
    A["File or folder node"] --> B["Left-click actions"]
    A --> C["Right-click: no action"]
    B --> D["Expand folder / open file / open Explorer / copy path"]
```

The added flow keeps one pending file in `MainWindow.FileTransfer.cs`. File cards expose native Copy/Cut menus and folder cards expose Paste, disabled without a pending file. Selecting Copy or Cut fades the file's content and fills an unscaled, noninteractive pointer preview. Rendering frames position the preview beside the pointer; graph animations do not overwrite the faded content opacity.

```mermaid
flowchart TD
    A["Right-click file → Copy or Cut"] --> B["BeginTransfer: remember file and operation"]
    B --> C["Fade source; show icon/name beside pointer"]
    C --> D{"Next action"}
    D -->|"Escape in window or menu"| E["ClearTransfer; restore source; disable Paste"]
    D -->|"Select another file"| B
    D -->|"Select another root"| E
    D -->|"Right-click folder → Paste"| F["PasteAsync: block duplicate paste and closing"]
    F --> G["Task.Run: FileTransfer.Execute"]
    G -->|"Committed"| H["Update in-memory tree; expand target; render graph"]
    G -->|"Failed"| I["Report error"]
    H -->|"Graph error after commit"| J["Report completed operation and advise reloading"]
    H --> E
    I --> E
    J --> E
    classDef added fill:#dcfce7,stroke:#16a34a
    class A,B,C,D,E,F,G,H,I,J added
```

`FileTransfer.cs` uses `File.Copy` and `File.Move` directly, with overwriting disabled. There are no volume checks or restrictions on cross-volume operations. File reparse points are rejected rather than copied with unintended link semantics.

The copy implementation was simplified to remove staging and cleanup writes:

```mermaid
flowchart LR
    subgraph Before
        A["Create staging directory"] --> B["Copy file into staging"]
        B --> C["Rename to destination"] --> D["Remove staging directory"]
        B -->|"Failure"| E["Change attributes if needed; delete staging file/directory"]
    end
    subgraph After
        F["Copy directly to destination; overwrite disabled"]
    end
    style F fill:#dcfce7,stroke:#16a34a
```

Volume checks and the native rename helper were also removed:

```mermaid
flowchart LR
    subgraph Before
        A["Check source and destination volumes"] --> B["Reject different volumes"]
        A --> C["Copy or native same-volume rename"]
    end
    subgraph After
        D["Validate regular source and distinct paths"] --> E["Copy: File.Copy directly"]
        D --> F["Cut: File.Move directly"]
    end
    style E fill:#dcfce7,stroke:#16a34a
    style F fill:#dcfce7,stroke:#16a34a
```

Each operation makes one mutating API call from application code: Copy uses `File.Copy`; Cut uses `File.Move`. There are no application staging files, directory writes, attribute changes or cleanup deletes. Copy is not atomic and may leave a partial destination after failure; the source and existing destination files are protected. Cut uses a same-volume rename or a cross-volume copy-then-delete performed by .NET; cross-volume Cut is not atomic. Escape cancels a pending selection, not an operation already executing.

Run the disposable-file checks with `dotnet run --project FileGraph.Tests/FileGraph.Tests.csproj`. They cover contents, timestamps, read-only attributes, alternate streams, destination conflicts, source locks, denied writes, missing folders, absence of staging artifacts, large-file copies, and WPF menu/cancellation/closing state. Cross-volume rejection tests were removed. These checks do not transfer files between volumes or perform interactive visual inspection.

## State to keep in mind

| State | Purpose |
| --- | --- |
| `_root` / `FileNode.Children` | Full scanned tree, retained until another folder load. |
| `_activeFilter` / `_includedNodes` | Selected extensions and the nodes eligible for display. |
| `FileNode.IsExpanded` | Whether eligible children participate in layout. |
| `_graphTransform` | Canvas scale and position; independent of filtering and layout. |
| `_scanCancellation` / `_scanGeneration` | Stop obsolete scans and ignore their late results/progress. |

Source files: [MainWindow.xaml.cs](../MainWindow.xaml.cs), [DirectoryScanner.cs](../DirectoryScanner.cs), [FiltersWindow.xaml.cs](../FiltersWindow.xaml.cs), [FileNode.cs](../FileNode.cs), and [App.xaml](../App.xaml).
