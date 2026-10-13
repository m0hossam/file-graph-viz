using System.IO;
using System.Security;

namespace FileGraph;

internal static class DirectoryScanner
{
    public static ScanResult Scan(string rootPath, IProgress<ScanProgress>? progress, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        string rootName = new DirectoryInfo(rootPath).Name;
        if (string.IsNullOrWhiteSpace(rootName))
        {
            rootName = rootPath;
        }

        FileNode root = new FileNode(rootName, rootPath, true)
        {
            IsExpanded = true
        };

        ScanState state = new ScanState(progress, cancellationToken);
        ScanChildren(root, state);
        progress?.Report(new ScanProgress(state.EntryCount, state.ErrorCount));
        return new ScanResult(root, state.EntryCount, state.ErrorCount);
    }

    private static void ScanChildren(FileNode parent, ScanState state)
    {
        state.CancellationToken.ThrowIfCancellationRequested();

        try
        {
            foreach (string entryPath in Directory.EnumerateFileSystemEntries(parent.FullPath))
            {
                state.CancellationToken.ThrowIfCancellationRequested();

                try
                {
                    FileAttributes attributes = File.GetAttributes(entryPath);
                    if ((attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0)
                    {
                        continue;
                    }

                    bool isDirectory = (attributes & FileAttributes.Directory) != 0;
                    bool isReparsePoint = (attributes & FileAttributes.ReparsePoint) != 0;
                    string trimmedPath = Path.TrimEndingDirectorySeparator(entryPath);
                    string name = Path.GetFileName(trimmedPath);
                    if (string.IsNullOrEmpty(name))
                    {
                        name = entryPath;
                    }

                    FileNode child = new FileNode(name, entryPath, isDirectory, isReparsePoint);
                    parent.Children.Add(child);
                    state.EntryCount++;

                    if (state.EntryCount % 128 == 0)
                    {
                        state.Progress?.Report(new ScanProgress(state.EntryCount, state.ErrorCount));
                    }

                    if (isDirectory && !isReparsePoint)
                    {
                        ScanChildren(child, state);
                    }
                }
                catch (Exception exception) when (IsRecoverableFileSystemError(exception))
                {
                    state.ErrorCount++;
                }
            }
        }
        catch (Exception exception) when (IsRecoverableFileSystemError(exception))
        {
            state.ErrorCount++;
        }
    }

    private static bool IsRecoverableFileSystemError(Exception exception) =>
        exception is IOException or UnauthorizedAccessException or SecurityException;

    private sealed class ScanState(IProgress<ScanProgress>? progress, CancellationToken cancellationToken)
    {
        public IProgress<ScanProgress>? Progress { get; } = progress;
        public CancellationToken CancellationToken { get; } = cancellationToken;
        public int EntryCount { get; set; }
        public int ErrorCount { get; set; }
    }
}

internal sealed record ScanProgress(int EntryCount, int ErrorCount);
internal sealed record ScanResult(FileNode Root, int EntryCount, int ErrorCount);
