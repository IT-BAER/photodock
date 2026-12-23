using Photodock.Core.Catalog;

namespace Photodock.Core.Import;

/// <summary>
/// Files that the phone converts while it sends them: HEIF pictures to JPEG and HEVC videos to AVC. The phone does not know the size before
/// and lists an estimate, 3 times the picture or 2 times the video (Galaxy A56). Windows cuts a file that is larger than its listed size.
/// </summary>
public static class ConvertedCopy
{
    private const uint PictureFactor = 3;
    private const uint VideoFactor = 2;

    /// <summary>Checks a finished copy against its listed size.</summary>
    /// <param name="name">Name on the phone; <paramref name="path"/> may have a temporary one.</param>
    /// <param name="attempts">Tries, 200 ms apart, while another program has the file open.</param>
    /// <returns>How much of the file belongs to the photo or video; null when the copy is not complete.</returns>
    public static long? CompleteLength(string path, string name, ulong listedSize, int attempts = 10)
    {
        var length = new FileInfo(path).Length;
        var isPicture = IsPicture(name) || MediaFiles.IsHeif(name);
        if ((ulong)length > listedSize || (!isPicture && !IsVideo(name))) return (ulong)length == listedSize ? length : null;
        var hasListedSize = (ulong)length == listedSize;
        if (length == 0) return hasListedSize ? 0 : null;

        using var file = ImportVerifier.OpenRead(path, attempts);
        var end = isPicture ? PictureEnd(file) : VideoEnd(file);
        if (end is not { } used) return null;
        if (used == Unusual) return hasListedSize ? length : null;
        if (hasListedSize && listedSize % (isPicture ? PictureFactor : VideoFactor) != 0) return length;
        if (used == length || HasOnlyZeros(file, used)) return used;
        return hasListedSize || (isPicture && IsWholeAfter(file, used)) ? length : null;
    }

    /// <summary>
    /// True for a picture or video without its end, or one whose further data may be cut. The copy can count,
    /// because the file may be like that on the phone too, but the original must stay.
    /// </summary>
    public static bool IsIncomplete(string path, int attempts = 10)
    {
        var isPicture = IsPicture(path) || MediaFiles.IsHeif(path);
        if (!isPicture && !IsVideo(path)) return false;
        using var file = ImportVerifier.OpenRead(path, attempts);
        if (file.Length == 0) return false;
        if ((isPicture ? PictureEnd(file) : VideoEnd(file)) is not { } end) return true;
        return end != Unusual && end < file.Length && file.Length % (isPicture ? PictureFactor : VideoFactor) == 0 && !IsWholeAfter(file, end);
    }

    /// <summary>HDR and motion photos have a second picture or a video after the first picture. Samsung ends its own data with SEFT.</summary>
    private static bool IsWholeAfter(FileStream file, long end)
    {
        if (HasOnlyZeros(file, end)) return true;
        Span<byte> last = stackalloc byte[4];
        file.Position = file.Length - 4;
        file.ReadExactly(last);
        if (last is [.., 0xFF, 0xD9] || last.SequenceEqual("SEFT"u8)) return true;
        file.Position = end;
        return VideoEnd(file) is > 0;
    }

    /// <summary>The name for the copy: for some HEIF pictures the phone sends a JPEG but keeps the name.</summary>
    public static string FileName(string path, string name)
    {
        if (!MediaFiles.IsHeif(name)) return name;
        using var file = ImportVerifier.OpenRead(path, 10);
        return file.ReadByte() == 0xFF && file.ReadByte() == 0xD8 ? Path.ChangeExtension(name, ".jpg") : name;
    }

    /// <summary>The names and sizes under which the same photo is listed with the conversion switched on or off.</summary>
    public static IEnumerable<ImportItemKey> OtherForms(ImportItemKey file)
    {
        var size = file.SizeInBytes;
        if (IsPicture(file.Name) && size % PictureFactor == 0)
        {
            foreach (var type in new[] { ".heic", ".HEIC", ".heif", ".HEIF" })
                yield return file with { Name = Path.ChangeExtension(file.Name, type), SizeInBytes = size / PictureFactor };
        }
        if (MediaFiles.IsHeif(file.Name))
        {
            foreach (var type in new[] { ".jpg", ".JPG" })
                yield return file with { Name = Path.ChangeExtension(file.Name, type), SizeInBytes = size * PictureFactor };
            yield return file with { SizeInBytes = size * PictureFactor };
            if (size % PictureFactor == 0) yield return file with { SizeInBytes = size / PictureFactor };
        }
        if (!IsVideo(file.Name)) yield break;
        yield return file with { SizeInBytes = size * VideoFactor };
        if (size % VideoFactor == 0) yield return file with { SizeInBytes = size / VideoFactor };
    }

    private static bool IsPicture(string name) => Path.GetExtension(name).ToLowerInvariant() is ".jpg" or ".jpeg";

    private static bool IsVideo(string name) => Path.GetExtension(name).ToLowerInvariant() is ".mp4" or ".mov";

    /// <summary>The phone writes no such file when it converts; it says nothing about the length.</summary>
    private const long Unusual = -1;

    /// <summary>Position after the end mark of the picture; null when the file ends before it.</summary>
    private static long? PictureEnd(FileStream file)
    {
        if (file.Length < 2) return null;
        if (file.ReadByte() != 0xFF || file.ReadByte() != 0xD8) return Unusual;
        // Between the parts only marks are allowed; in the picture data FF 00 is a plain FF and D0 to D7 are restart marks.
        var inData = false;
        while (true)
        {
            int next = file.ReadByte();
            if (next < 0) return null;
            if (next != 0xFF)
            {
                if (inData) continue;
                return Unusual;
            }
            do next = file.ReadByte(); while (next == 0xFF);
            if (next < 0) return null;
            if (next == 0xD9) return file.Position;
            if (inData && next is 0 or >= 0xD0 and <= 0xD7) continue;
            int high = file.ReadByte(), low = file.ReadByte();
            if (low < 0) return null;
            file.Position += (high << 8) + low - 2;
            inData = next == 0xDA;
        }
    }

    /// <summary>Position after the last part of the video; null when its data or its index is missing or cut.</summary>
    private static long? VideoEnd(FileStream file)
    {
        var begin = file.Position;
        bool hasData = false, hasIndex = false;
        Span<byte> head = stackalloc byte[16];
        while (true)
        {
            var start = file.Position;
            var read = file.ReadAtLeast(head, 16, throwOnEndOfStream: false);
            long size = read < 8 ? 0 : System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(head);
            var type = read < 8 ? "" : System.Text.Encoding.Latin1.GetString(head[4..8]);
            if (size == 1 && read == 16) size = System.Buffers.Binary.BinaryPrimitives.ReadInt64BigEndian(head[8..]);
            // Only the last part may leave its size open.
            if (size == 0 && type is "mdat" or "moov") size = file.Length - start;
            // The phone starts each video with this part. Other files only have the name of a video.
            if (start == begin && type != "ftyp") return Unusual;
            var isKnown = type is "mdat" or "moov" or "moof";
            if (size < 8 || size > file.Length - start) return hasData && hasIndex && !isKnown ? start : null;
            hasData |= type == "mdat";
            hasIndex |= type == "moov";
            file.Position = start + size;
        }
    }

    private static bool HasOnlyZeros(FileStream file, long from)
    {
        file.Position = from;
        var buffer = new byte[1 << 16];
        for (int read; (read = file.Read(buffer)) > 0;)
            if (buffer.AsSpan(0, read).ContainsAnyExcept((byte)0)) return false;
        return true;
    }
}
