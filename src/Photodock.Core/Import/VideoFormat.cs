using System.Buffers.Binary;
using System.Text;

namespace Photodock.Core.Import;

/// <summary>Finds videos in the HEVC format, which many programs cannot play.</summary>
public static class VideoFormat
{
    // Where the format of a track is named; the last part starts with a version and a count.
    private static readonly string[] Parts = ["moov", "trak", "mdia", "minf", "stbl", "stsd"];
    private const int ListHeader = 8;

    /// <summary>False also for a file that is no MP4 or MOV video, or that cannot be read.</summary>
    public static bool IsHevc(string path)
    {
        if (Path.GetExtension(path).ToLowerInvariant() is not (".mp4" or ".mov" or ".m4v")) return false;
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return HasHevc(file, file.Length, 0);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static bool HasHevc(FileStream file, long end, int depth)
    {
        Span<byte> head = stackalloc byte[16];
        while (file.Position + 8 <= end)
        {
            var start = file.Position;
            var read = file.ReadAtLeast(head, 16, throwOnEndOfStream: false);
            if (read < 8) return false;
            long size = BinaryPrimitives.ReadUInt32BigEndian(head);
            var content = start + 8;
            if (size == 1 && read == 16)
            {
                size = BinaryPrimitives.ReadInt64BigEndian(head[8..]);
                content += 8;
            }
            else if (size == 0) size = end - start;
            if (size < content - start || size > end - start) return false;

            var type = Encoding.Latin1.GetString(head[4..8]);
            if (depth == Parts.Length)
            {
                if (type is "hvc1" or "hev1") return true;
            }
            else if (type == Parts[depth])
            {
                file.Position = depth == Parts.Length - 1 ? content + ListHeader : content;
                if (HasHevc(file, start + size, depth + 1)) return true;
            }
            file.Position = start + size;
        }
        return false;
    }
}
