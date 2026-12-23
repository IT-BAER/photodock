using Microsoft.Win32.SafeHandles;

namespace Photodock.Core.Import;

/// <summary>Checks copies on disk before anything is deleted from the device.</summary>
public static class ImportVerifier
{
    /// <summary>True when every copy exists with exactly its source size.</summary>
    public static bool AllCopied(IEnumerable<(string Path, ulong SourceSize)> copies) =>
        copies.All(c => new FileInfo(c.Path) is { Exists: true } f && (ulong)f.Length == c.SourceSize);

    /// <summary>Waits until the file is on the disk itself, so a power loss cannot damage it any more.</summary>
    /// <param name="attempts">Tries, 200 ms apart, while another program has the file open.</param>
    public static void FlushToDisk(string path, int attempts = 10)
    {
        using var file = Open(path, FileShare.ReadWrite | FileShare.Delete, attempts);
        RandomAccess.FlushToDisk(file);
    }

    /// <summary>The place does not allow a flush at all, for example a read-only file or a drive that does not know it. Any other error is a write that may have failed.</summary>
    public static bool CannotFlush(Exception error) => error is UnauthorizedAccessException || error.HResult is unchecked((int)0x80070001) or unchecked((int)0x80070032);

    /// <summary>Keeps a finished copy open over its rename, so no other program can block the last flush.</summary>
    public static SafeFileHandle Hold(string path) => Open(path, FileShare.Read | FileShare.Delete, 10);

    internal static FileStream OpenRead(string path, int attempts) =>
        Retry(() => new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16), attempts);

    /// <summary>Removes what the phone added after the end of a photo or video.</summary>
    public static void Shorten(string path, long length)
    {
        using var file = Open(path, FileShare.ReadWrite | FileShare.Delete, 10);
        RandomAccess.SetLength(file, length);
    }

    private static SafeFileHandle Open(string path, FileShare share, int attempts) => Retry(() => File.OpenHandle(path, FileMode.Open, FileAccess.ReadWrite, share), attempts);

    private static T Retry<T>(Func<T> open, int attempts)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return open();
            }
            catch (IOException e) when (e.HResult == SharingViolation && attempt < attempts)
            {
                // A virus scanner or the search index reads new files for a moment.
                Thread.Sleep(200);
            }
        }
    }

    private const int SharingViolation = unchecked((int)0x80070020);

    /// <summary>
    /// Where the copy of a reported item lies. A path outside <paramref name="destination"/> is reduced to its file name,
    /// so a device-supplied rooted or UNC name cannot point the check at another file.
    /// </summary>
    public static string CopyPath(string destination, string reportedName)
    {
        if (Path.IsPathFullyQualified(reportedName))
        {
            var full = Path.GetFullPath(reportedName);
            if (full.StartsWith(Path.TrimEndingDirectorySeparator(destination) + "\\", StringComparison.OrdinalIgnoreCase)) return full;
        }
        return Path.Combine(destination, Path.GetFileName(reportedName));
    }
}
