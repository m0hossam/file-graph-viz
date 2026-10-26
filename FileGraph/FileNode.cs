using System.IO;

namespace FileGraph;

internal class FileNode
{
    public FileNode(string name, string fullPath, bool isDirectory, bool isReparsePoint = false)
    {
        Name = name;
        FullPath = fullPath;
        IsDirectory = isDirectory;
        IsReparsePoint = isReparsePoint;
        Extension = isDirectory ? string.Empty : Path.GetExtension(name).ToLowerInvariant();
    }

    public string Name { get; }
    public string FullPath { get; }
    public string Extension { get; }
    public bool IsDirectory { get; }
    public bool IsReparsePoint { get; }
    public bool IsExpanded { get; set; }
    public List<FileNode> Children { get; } = [];
}

internal sealed class ParentNavigationNode(string name, string fullPath)
    : FileNode(name, fullPath, true)
{
}
