namespace Photodock.Core.Import;

/// <summary>Checks copies on disk before anything is deleted from the device.</summary>
public static class ImportVerifier
{
    /// <summary>True when every copy exists with exactly its source size.</summary>
    public static bool AllCopied(IEnumerable<(string Path, ulong SourceSize)> copies) =>
        copies.All(c => new FileInfo(c.Path) is { Exists: true } f && (ulong)f.Length == c.SourceSize);
}
