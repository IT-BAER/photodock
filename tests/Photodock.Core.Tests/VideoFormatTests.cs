using System.Text;
using Photodock.Core.Import;

namespace Photodock.Core.Tests;

public sealed class VideoFormatTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("photodock-test").FullName;

    private static byte[] Box(string type, params byte[][] content)
    {
        var all = content.SelectMany(c => c).ToArray();
        var size = 8 + all.Length;
        return [(byte)(size >> 24), (byte)(size >> 16), (byte)(size >> 8), (byte)size, .. Encoding.ASCII.GetBytes(type), .. all];
    }

    private static byte[] Track(string format) =>
        Box("trak", Box("tkhd", new byte[20]), Box("mdia", Box("minf", Box("stbl", Box("stsd", [0, 0, 0, 0, 0, 0, 0, 1], Box(format, new byte[30]))))));

    private bool IsHevc(string name, params byte[][] parts)
    {
        var path = Path.Combine(_root, name);
        File.WriteAllBytes(path, [.. parts.SelectMany(p => p)]);
        return VideoFormat.IsHevc(path);
    }

    [Fact]
    public void Finds_the_format_of_the_picture_track()
    {
        byte[] start = Box("ftyp", new byte[8]), data = Box("mdat", Encoding.ASCII.GetBytes("....hvc1...."));

        Assert.True(IsHevc("a.mp4", start, data, Box("moov", Track("mp4a"), Track("hvc1"))));
        Assert.True(IsHevc("b.MOV", start, Box("moov", Track("hev1")), data));
        Assert.False(IsHevc("c.mp4", start, data, Box("moov", Track("avc1"), Track("mp4a"))));
        Assert.False(IsHevc("d.jpg", start, data, Box("moov", Track("hvc1"))));
    }

    [Fact]
    public void A_damaged_or_missing_file_is_not_named_as_one()
    {
        var video = Box("moov", Track("hvc1"));

        for (var length = 0; length < video.Length; length++) Assert.False(IsHevc("a.mp4", video[..length]));
        Assert.False(VideoFormat.IsHevc(Path.Combine(_root, "missing.mp4")));
    }

    public void Dispose() => Directory.Delete(_root, true);
}
