using System.IO;

namespace FileGraph;

internal static class FileTransfer
{
    public static void Execute(string source, string destination, bool isCut, bool overwrite = false)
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
            File.Move(source, destination, overwrite);
            return;
        }

        using FileStream sourceLock = new FileStream(
            source, FileMode.Open, FileAccess.Read, FileShare.Read);
        File.Copy(source, destination, overwrite);
    }

    public static string GetAvailableDestination(string destination)
    {
        string folder = Path.GetDirectoryName(destination)!;
        string name = Path.GetFileNameWithoutExtension(destination);
        string extension = Path.GetExtension(destination);
        string candidate = destination;
        int copyNumber = 1;
        while (File.Exists(candidate) || Directory.Exists(candidate))
        {
            candidate = Path.Combine(folder, $"{name} ({copyNumber}){extension}");
            copyNumber++;
        }
        return candidate;
    }
}
