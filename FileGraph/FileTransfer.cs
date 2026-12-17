using System.IO;

namespace FileGraph;

internal static class FileTransfer
{
    public static void Execute(string source, string destination, bool isCut, bool overwrite = false)
    {
        source = Path.TrimEndingDirectorySeparator(Path.GetFullPath(source));
        destination = Path.TrimEndingDirectorySeparator(Path.GetFullPath(destination));
        if (string.Equals(source, destination, StringComparison.OrdinalIgnoreCase))
        {
            throw new IOException("The source and destination are the same item.");
        }

        FileAttributes attributes = File.GetAttributes(source);
        if ((attributes & FileAttributes.ReparsePoint) != 0)
        {
            throw new IOException("Reparse points are not supported.");
        }

        if ((attributes & FileAttributes.Directory) != 0)
        {
            if (destination.StartsWith(
                    Path.EndsInDirectorySeparator(source) ? source : source + Path.DirectorySeparatorChar,
                    StringComparison.OrdinalIgnoreCase) ||
                source.StartsWith(
                    Path.EndsInDirectorySeparator(destination) ? destination : destination + Path.DirectorySeparatorChar,
                    StringComparison.OrdinalIgnoreCase))
            {
                throw new IOException("The source and destination folders cannot contain one another.");
            }

            TransferDirectory(source, destination, isCut, overwrite);
            return;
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

    public static string GetAvailableDestination(string destination, bool isDirectory = false)
    {
        string folder = Path.GetDirectoryName(destination)!;
        string name = isDirectory
            ? Path.GetFileName(destination)
            : Path.GetFileNameWithoutExtension(destination);
        string extension = isDirectory ? string.Empty : Path.GetExtension(destination);
        string candidate = destination;
        int copyNumber = 1;
        while (File.Exists(candidate) || Directory.Exists(candidate))
        {
            candidate = Path.Combine(folder, $"{name} ({copyNumber}){extension}");
            copyNumber++;
        }
        return candidate;
    }

    private static void TransferDirectory(
        string source, string destination, bool isCut, bool overwrite)
    {
        if (File.Exists(destination))
        {
            throw new IOException("A file already exists at the destination folder path.");
        }

        if (Directory.Exists(destination))
        {
            if (!overwrite)
            {
                throw new IOException("The destination folder already exists.");
            }

            if ((File.GetAttributes(destination) & FileAttributes.ReparsePoint) != 0)
            {
                throw new IOException("Reparse points are not supported.");
            }
        }

        if (!Directory.Exists(Path.GetDirectoryName(destination)))
        {
            throw new DirectoryNotFoundException("The destination parent folder does not exist.");
        }

        Directory.CreateDirectory(destination);
        foreach (string entry in Directory.EnumerateFileSystemEntries(source))
        {
            Execute(entry, Path.Combine(destination, Path.GetFileName(entry)), isCut, overwrite);
        }

        if (isCut)
        {
            Directory.Delete(source);
        }
    }
}
