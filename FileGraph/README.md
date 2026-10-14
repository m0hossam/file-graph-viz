# AEC File Graph

AEC File Graph is a small Windows desktop application for exploring a directory tree as a left-to-right graph. It uses WPF's `Canvas`, built-in transforms, and `System.IO`; it does not use a database or a graph-rendering library.

## Requirements

- Windows 10 or Windows 11, 64-bit
- .NET 10 SDK to build from source
- Internet access during the first build so NuGet can restore the folder-picker dependency

## Run from source

Open `FileGraph.csproj` in Visual Studio with the .NET desktop development workload, or run these commands from this directory:

```powershell
dotnet restore .\FileGraph.csproj
dotnet run --project .\FileGraph.csproj
```

Choose **Select folder** to select the directory to explore. The initial view shows the selected directory and its immediate entries. Use the plus/minus control above a folder to expand or collapse it. Pick an extension from the filter to show matching files and the folder paths leading to them. Use the mouse wheel or zoom buttons to zoom, drag empty canvas space to pan, and choose **Fit view** to fit the current graph into the viewport.

Each node has an **Open in Explorer** action. For folders, it opens the folder. For files, it asks File Explorer to open the parent folder and select the file. The copy button copies that node's full path to the clipboard.

## Publish as one standalone executable

Run the following command in PowerShell from this directory:

```powershell
dotnet publish .\FileGraph.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true
```

The standalone executable will be created at:

```text
bin\Release\net10.0-windows\win-x64\publish\FileGraph.exe
```

Copy `FileGraph.exe` to the target Windows 10/11 x64 PC and run it. The target PC does not need a separate .NET runtime installation. Publishing for another architecture requires using its runtime identifier, such as `win-arm64`.

## Read-only behavior and scan limitations

- Scanning only enumerates entries and reads their attributes. The application does not create, rename, move, edit, or delete the scanned files or directories.
- It does not create a database, cache, index, or log file. The only write action is copying a path to the Windows clipboard when the user clicks the copy button.
- Entries carrying the Windows `Hidden` or `System` attribute are not displayed.
- Directory junctions and symbolic-link directories are displayed as entries but are not traversed, which avoids common recursive loops.
- Access and I/O errors are counted and skipped where possible; scanning continues through other accessible entries.
- The scan runs on a background task so the window remains responsive. The full tree is stored in memory, but only expanded branches are rendered.
- If files are moved, deleted, or changed externally after scanning, the displayed graph may become stale. Select the directory again to refresh it.

## Project files

See [Execution flow](docs/execution-flow.md) for concise diagrams of scanning, filtering, rendering, expansion, and view controls.

- `MainWindow.xaml` defines the main UI and styles.
- `MainWindow.xaml.cs` contains graph layout/rendering, filtering, pan/zoom, and Explorer/clipboard actions.
- `FileNode.cs` defines the in-memory file/folder model.
- `DirectoryScanner.cs` performs the background read-only scan.
- `Assets/Icons/` contains the PNG resources bundled with the application.
