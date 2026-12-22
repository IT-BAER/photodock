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
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                using var file = File.OpenHandle(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete);
                RandomAccess.FlushToDisk(file);
                return;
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
