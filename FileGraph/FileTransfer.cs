using System.IO;

namespace FileGraph;

internal static class FileTransfer
{
    public static void Execute(string source, string destination, bool isCut)
    {
        source = Path.GetFullPath(source);
        destination = Path.GetFullPath(destination);
        if (string.Equals(source, destination, StringComparison.OrdinalIgnoreCase))
        {
            throw new IOException("The source and destination are the same file.");
        }

        FileAttributes attributes = File.GetAttributes(source);
        if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
        {
            throw new IOException("Only regular files can be copied or cut. Reparse points are not supported.");
        }

        if (isCut)
        {
            File.Move(source, destination, false);
            return;
        }

        using FileStream sourceLock = new FileStream(
            source, FileMode.Open, FileAccess.Read, FileShare.Read);
        File.Copy(source, destination, false);
    }

}
