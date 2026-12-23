using Photodock.Core.Import;

namespace Photodock.Core.Tests;

/// <summary>A phone that converts photos and videos while it sends them lists an estimated size: 3 times the HEIF picture, 2 times the HEVC video.</summary>
public sealed class ConvertedCopyTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("photodock-test").FullName;

    // The Exif part holds a small picture with its own end mark, and the picture data a stuffed FF and a restart mark.
    private static readonly byte[] Jpeg = [0xFF, 0xD8, 0xFF, 0xE1, 0, 6, 0xFF, 0xD8, 0xFF, 0xD9, 0xFF, 0xDA, 0, 4, 1, 2, 7, 0xFF, 0, 8, 0xFF, 0xD0, 9, 0xFF, 0xD9];

    private static byte[] Box(string type, int content) =>
        [0, 0, 0, (byte)(8 + content), .. System.Text.Encoding.ASCII.GetBytes(type), .. Enumerable.Repeat((byte)5, content)];

    private static readonly byte[] Video = [.. Box("ftyp", 4), .. Box("mdat", 40), .. Box("moov", 12)];

    private string Write(string name, byte[] content)
    {
        var path = Path.Combine(_root, name);
        File.WriteAllBytes(path, content);
        return path;
    }

    [Fact]
    public void A_complete_picture_or_video_that_is_smaller_than_listed_is_accepted()
    {
        Assert.Equal(Jpeg.Length, ConvertedCopy.CompleteLength(Write("a.tmp", Jpeg), "a.jpg", 300));
        Assert.Equal(Video.Length, ConvertedCopy.CompleteLength(Write("b.tmp", Video), "b.MP4", 300));
    }

    [Fact]
    public void Zeros_that_fill_up_the_listed_size_do_not_belong_to_the_video()
    {
        byte[] padded = [.. Video, .. new byte[50]];

        Assert.Equal(Video.Length, ConvertedCopy.CompleteLength(Write("a.tmp", padded), "a.mp4", (ulong)padded.Length));
        Assert.Equal(Video.Length, ConvertedCopy.CompleteLength(Write("a.tmp", padded), "a.mp4", 300));
    }

    [Theory]
    [InlineData("a.jpg")]
    [InlineData("a.mp4")]
    public void A_copy_that_ends_early_is_not_accepted_at_any_length(string name)
    {
        var whole = name == "a.jpg" ? Jpeg : Video;
        for (var length = 0; length < whole.Length; length++)
            Assert.Null(ConvertedCopy.CompleteLength(Write("a.tmp", whole[..length]), name, 300));
    }

    [Fact]
    public void Data_after_the_picture_is_not_accepted_in_a_short_copy()
    {
        Assert.Null(ConvertedCopy.CompleteLength(Write("a.tmp", [.. Jpeg, 1, 2, 3]), "a.jpg", 300));
        Assert.Null(ConvertedCopy.CompleteLength(Write("b.tmp", [.. Video, 1, 2, 3]), "b.mp4", 300));
        Assert.Null(ConvertedCopy.CompleteLength(Write("c.tmp", Jpeg), "c.png", 300));
    }

    [Fact]
    public void A_short_copy_keeps_the_second_picture_or_video_of_an_HDR_or_motion_photo()
    {
        foreach (byte[] file in new byte[][] { [.. Jpeg, .. Jpeg], [.. Jpeg, .. Video], [.. Jpeg, 7, .. "SEFT"u8] })
            Assert.Equal(file.Length, ConvertedCopy.CompleteLength(Write("a.tmp", file), "a.jpg", 300));
        Assert.Null(ConvertedCopy.CompleteLength(Write("a.tmp", [.. Jpeg, .. Video[..^6]]), "a.jpg", 300));
    }

    /// <summary>Windows cuts a converted file that is larger than listed, so its size alone looks right.</summary>
    [Fact]
    public void A_copy_with_the_listed_size_is_checked_too()
    {
        var cut = Jpeg[..21];
        Assert.Null(ConvertedCopy.CompleteLength(Write("a.tmp", cut), "a.jpg", 21));
        Assert.Null(ConvertedCopy.CompleteLength(Write("b.tmp", Video[..40]), "b.mp4", 40));
        byte[] inParts = [.. Video, .. Box("moof", 40)];
        Assert.Null(ConvertedCopy.CompleteLength(Write("b.tmp", inParts[..100]), "b.mp4", 100));

        // Another phone may estimate the size differently.
        Assert.Null(ConvertedCopy.CompleteLength(Write("a.tmp", Jpeg[..20]), "a.jpg", 20));
        Assert.Null(ConvertedCopy.CompleteLength(Write("b.tmp", Video[..41]), "b.mp4", 41));

        // Not a multiple of 3: an ordinary photo, copied as it is on the phone.
        byte[] filled = [.. Jpeg, 0, 0, 0, 0];
        Assert.Equal(29, ConvertedCopy.CompleteLength(Write("a.tmp", filled), "a.jpg", 29));
        // Motion photos carry a video after the picture, and other programs write their own data after a video.
        byte[] motion = [.. Jpeg, 1, 2, 3, 4, 5];
        Assert.Equal(30, ConvertedCopy.CompleteLength(Write("a.tmp", motion), "a.jpg", 30));
        byte[] trailer = [.. Video, 9, 9, 9, 9, 9, 9, 9, 9];
        Assert.Equal(trailer.Length, ConvertedCopy.CompleteLength(Write("b.tmp", trailer), "b.mp4", (ulong)trailer.Length));
        Assert.Equal(6, ConvertedCopy.CompleteLength(Write("c.tmp", new byte[6]), "c.png", 6));
    }

    [Fact]
    public void A_file_that_the_phone_did_not_write_is_copied_as_it_is()
    {
        Assert.Equal(0, ConvertedCopy.CompleteLength(Write("a.tmp", []), "a.jpg", 0));
        Assert.Equal(0, ConvertedCopy.CompleteLength(Write("a.tmp", []), "a.mp4", 0));
        Assert.Null(ConvertedCopy.CompleteLength(Write("a.tmp", []), "a.jpg", 300));
        // A transport stream or WebM file with the name of a video, and an old MOV without the first part.
        Assert.Equal(40, ConvertedCopy.CompleteLength(Write("b.tmp", [0x47, .. new byte[39]]), "b.mp4", 40));
        Assert.Equal(20, ConvertedCopy.CompleteLength(Write("c.tmp", Box("mdat", 12)), "c.mov", 20));
    }

    /// <summary>The Galaxy A56 lists a converted .heic file as .jpg, but keeps the names .heif and .hif.</summary>
    [Fact]
    public void A_converted_picture_that_keeps_its_name_is_saved_as_jpg()
    {
        var jpeg = Write("a.tmp", Jpeg);
        var heif = Write("b.tmp", Box("ftyp", 13));

        Assert.Equal(Jpeg.Length, ConvertedCopy.CompleteLength(jpeg, "a.heif", 300));
        Assert.Null(ConvertedCopy.CompleteLength(Write("c.tmp", Jpeg[..21]), "a.hif", 21));
        Assert.Equal("a.jpg", ConvertedCopy.FileName(jpeg, "a.heif"));

        // Not converted: 21 bytes, a multiple of 3.
        Assert.Equal(21, ConvertedCopy.CompleteLength(heif, "b.heic", 21));
        Assert.Null(ConvertedCopy.CompleteLength(heif, "b.heic", 63));
        Assert.Equal("b.heic", ConvertedCopy.FileName(heif, "b.heic"));
        Assert.Equal("c.png", ConvertedCopy.FileName(jpeg, "c.png"));
    }

    /// <summary>A virus scanner opens each new file for a moment.</summary>
    [Fact]
    public async Task A_copy_in_use_by_another_program_is_checked_a_moment_later()
    {
        var path = Write("a.mp4", [.. Video, .. new byte[50]]);
        var other = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None);
        var free = Task.Run(async () => { await Task.Delay(500, TestContext.Current.CancellationToken); other.Dispose(); }, TestContext.Current.CancellationToken);

        Assert.Equal(Video.Length, ConvertedCopy.CompleteLength(path, "a.mp4", 300));
        await free;
    }

    [Fact]
    public void A_cut_copy_never_counts_as_imported()
    {
        var flushes = new CopyFlushes();
        var cut = Write("cut.jpg", Jpeg[..21]);

        Assert.False(flushes.Flush(cut, 1));
        Assert.False(flushes.Counts(cut, 1));
        Assert.Equal([cut], flushes.Cut);
        Assert.Empty(flushes.Flushed);
        Assert.True(flushes.Counts(Write("whole.jpg", [.. Jpeg, 1, 2, 3, 4, 5]), 1));
    }

    /// <summary>A photo that is broken on the phone looks the same as a cut one, so the user decides.</summary>
    [Fact]
    public void A_cut_copy_counts_when_the_user_wants_it_but_its_original_stays()
    {
        var flushes = new CopyFlushes(acceptCut: true);
        var cut = Write("cut.jpg", Jpeg[..21]);

        Assert.False(flushes.Flush(cut, 1));
        Assert.True(flushes.Counts(cut, 1));
        Assert.Empty(flushes.Cut);
        Assert.True(flushes.Flush(Write("whole.jpg", Jpeg), 1));
    }

    [Fact]
    public void The_original_of_an_incomplete_copy_is_never_deleted()
    {
        var flushes = new CopyFlushes(acceptCut: true);
        var broken = Write("broken.jpg", Jpeg[..20]);
        var video = Write("broken.mp4", Video[..41]);

        foreach (var copy in new[] { broken, video })
        {
            Assert.True(ConvertedCopy.IsIncomplete(copy));
            Assert.False(flushes.Flush(copy, 1));
            Assert.True(flushes.Counts(copy, 1));
        }
        Assert.Empty(flushes.Cut);
        Assert.False(ConvertedCopy.IsIncomplete(Write("whole.jpg", Jpeg)));
        Assert.False(ConvertedCopy.IsIncomplete(Write("empty.jpg", [])));
        Assert.False(ConvertedCopy.IsIncomplete(Write("other.png", [1, 2, 3])));
        Assert.False(ConvertedCopy.IsIncomplete(Write("other.mp4", [0x47, .. new byte[39]])));
    }

    /// <summary>An HDR or motion photo has more data after the picture, and the phone may cut the file there. The picture itself is then complete.</summary>
    [Fact]
    public void The_original_stays_when_the_data_after_the_picture_may_be_cut()
    {
        bool Stays(params byte[] after)
        {
            byte[] file = [.. Jpeg, .. after];
            Assert.Equal(file.Length, ConvertedCopy.CompleteLength(Write("a.jpg", file), "a.jpg", (ulong)file.Length));
            return ConvertedCopy.IsIncomplete(Write("a.jpg", file));
        }

        Assert.Equal(25, Jpeg.Length);
        Assert.True(Stays(0xFF, 0xD8, 0xFF, 0xDB, 1)); // 30 bytes
        Assert.True(Stays(Video[..^6])); // 99 bytes
        // Not a multiple of 3: not converted.
        Assert.False(Stays(0xFF, 0xD8, 0xFF, 0xDB));

        // Whole: a second picture, a video, the end mark of Samsung.
        Assert.False(Stays(0xFF, 0xD8, 1, 0xFF, 0xD9));
        Assert.False(Stays([.. Video, 0, 0, 0, 8, .. "free"u8, 0, 0, 0, 13, .. "free"u8, 0, 0, 0, 0, 0]));
        Assert.False(Stays([7, .. "SEFT"u8]));
        Assert.False(ConvertedCopy.IsIncomplete(Write("a.jpg", [.. Jpeg, .. new byte[5]])));
    }

    [Fact]
    public void The_original_of_a_video_stays_when_its_last_part_may_be_cut()
    {
        byte[] cut = [.. Video, 0, 0, 0, 50, .. "uuid"u8, 1, 2];
        Assert.Equal(90, cut.Length);
        Assert.Equal(90, ConvertedCopy.CompleteLength(Write("a.mp4", cut), "a.mp4", 90));
        Assert.True(ConvertedCopy.IsIncomplete(Write("a.mp4", cut)));

        // Not a multiple of 2: not converted.
        Assert.False(ConvertedCopy.IsIncomplete(Write("a.mp4", [.. cut, 3])));
        Assert.False(ConvertedCopy.IsIncomplete(Write("a.mp4", [.. Video, 7, 7, .. "SEFT"u8])));
        Assert.False(ConvertedCopy.IsIncomplete(Write("a.mp4", [.. Video, .. new byte[4]])));
        Assert.False(ConvertedCopy.IsIncomplete(Write("a.mp4", Video)));
    }

    [Fact]
    public void A_photo_that_was_imported_before_the_phone_began_to_convert_is_not_new()
    {
        var date = new DateTimeOffset(2026, 12, 23, 8, 45, 56, TimeSpan.FromHours(1));
        using var record = new ImportedRecord(Path.Combine(_root, "record.db"));
        record.Add("p", [new("a.heic", 100, date), new("b.mp4", 100, date), new("c.jpg", 300, date), new("d.mp4", 200, date), new("e.heif", 100, date), new("F.HEIC", 100, date), new("g.jpg", 300, date), new("H.JPG", 300, date)]);
        bool IsNew(string name, ulong size, int days = 0) => ImportSelector.IsNew([new(name, size, date.AddDays(days))], record, "p");

        Assert.False(IsNew("a.jpg", 300));
        Assert.False(IsNew("b.mp4", 200));
        // The switch was turned off again.
        Assert.False(IsNew("c.heic", 100));
        Assert.False(IsNew("d.mp4", 100));

        Assert.False(IsNew("e.heif", 300));

        // Names in capitals.
        Assert.False(IsNew("F.jpg", 300));
        Assert.False(IsNew("F.JPG", 300));
        Assert.False(IsNew("g.HEIC", 100));
        Assert.False(IsNew("H.HEIC", 100));

        Assert.True(IsNew("a.jpg", 301));
        Assert.True(IsNew("a.jpg", 300, 2));
        Assert.True(IsNew("a.png", 300));
        Assert.True(IsNew("x.jpg", 300));
        Assert.True(IsNew("b.mp4", 300));
    }

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        Directory.Delete(_root, true);
    }
}
