using Photodock.Core.Import;
using SkiaSharp;

namespace Photodock.Core.Tests;

/// <summary>phone.heic is built like a Samsung photo: tiles, turned by 90 degrees, Exif data, and a motion video after the picture.
/// Upright it is 136 x 200 with the quarters blue, red / yellow, green. hdr.heic has colours that a JPEG cannot hold.</summary>
public sealed class HeicImportTests : IDisposable
{
    private static readonly string Media = Path.Combine(AppContext.BaseDirectory, "Media");
    private readonly string _dir = Directory.CreateTempSubdirectory("photodock-test-").FullName;

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        Directory.Delete(_dir, true);
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private string Photo(string source, string name)
    {
        var path = Path.Combine(_dir, name);
        File.Copy(Path.Combine(Media, source), path);
        return path;
    }

    [Fact]
    public void A_photo_becomes_an_upright_JPEG_with_the_same_colours()
    {
        var jpeg = HeicImport.Replace(Photo("phone.heic", "20260504_101112.heic"), Token);

        using var picture = SKBitmap.Decode(jpeg);
        Assert.Equal((136, 200), (picture.Width, picture.Height));
        Near(new SKColor(0, 0, 255), picture.GetPixel(30, 40));
        Near(new SKColor(255, 0, 0), picture.GetPixel(105, 40));
        Near(new SKColor(0xE0, 0xC0, 0x20), picture.GetPixel(30, 160));
        Near(new SKColor(0, 0xA0, 0), picture.GetPixel(105, 160));

        static void Near(SKColor expected, SKColor actual) =>
            Assert.True(Math.Abs(expected.Red - actual.Red) < 6 && Math.Abs(expected.Green - actual.Green) < 6 && Math.Abs(expected.Blue - actual.Blue) < 6, $"{expected} {actual}");
    }

    [Fact]
    public void The_JPEG_keeps_name_dates_and_Exif_data_and_is_not_turned_again()
    {
        var photo = Photo("phone.heic", "a.heic");
        var date = new DateTime(2026, 5, 4, 8, 11, 12, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(photo, date);

        var jpeg = HeicImport.Replace(photo, Token);

        Assert.Equal([Path.Combine(_dir, "a.jpg")], Directory.GetFiles(_dir));
        Assert.Equal(date, File.GetLastWriteTimeUtc(jpeg));
        var bytes = File.ReadAllBytes(jpeg);
        Assert.True(bytes.AsSpan().IndexOf("SM-TEST\0"u8) > 0);
        Assert.True(bytes.AsSpan().IndexOf("2026:05:04 10:11:12\0"u8) > 0);
        Assert.True(bytes.AsSpan().IndexOf((byte[])[0x01, 0x12, 0, 3, 0, 0, 0, 1, 0, 1]) > 0);
        using var codec = SKCodec.Create(jpeg);
        Assert.Equal(SKEncodedOrigin.TopLeft, codec.EncodedOrigin);
    }

    [Fact]
    public void An_existing_JPEG_is_not_replaced()
    {
        File.WriteAllText(Path.Combine(_dir, "a.jpg"), "other");

        var jpeg = HeicImport.Replace(Photo("phone.heic", "a.heic"), Token);

        Assert.Equal(Path.Combine(_dir, "a (1).jpg"), jpeg);
        Assert.Equal("other", File.ReadAllText(Path.Combine(_dir, "a.jpg")));
    }

    [Fact]
    public void Photos_that_cannot_be_converted_stay_and_are_counted()
    {
        var hdr = Photo("hdr.heic", "hdr.heic");
        var good = Photo("phone.heic", "good.heic");
        var damaged = Path.Combine(_dir, "damaged.heic");
        File.WriteAllBytes(damaged, File.ReadAllBytes(good)[..900]);
        using var record = new ImportedRecord(Path.Combine(_dir, "test.db"));

        Assert.Equal(2, HeicImport.Replace([hdr, damaged, good], _dir, record, null, Token));

        Assert.Equal(["damaged.heic", "good.jpg", "hdr.heic"], Pictures());
        Assert.Empty(record.FindUnfinished());
    }

    [Fact]
    public void A_flipped_byte_never_removes_the_photo_without_a_complete_JPEG()
    {
        var original = File.ReadAllBytes(Path.Combine(Media, "phone.heic"));
        for (var at = 0; at < original.Length; at += 3)
        {
            var bytes = (byte[])original.Clone();
            bytes[at] ^= 0x55;
            var photo = Path.Combine(_dir, "x.heic");
            File.WriteAllBytes(photo, bytes);
            try
            {
                var jpeg = HeicImport.Replace(photo, Token);
                using var picture = SKBitmap.Decode(jpeg);
                Assert.NotNull(picture);
                Assert.False(File.Exists(photo));
                File.Delete(jpeg);
            }
            catch (Exception e) when (e is not Xunit.Sdk.XunitException)
            {
                Assert.Equal([photo], Directory.GetFiles(_dir));
            }
        }
    }

    [Fact]
    public void Exif_data_without_a_link_to_the_picture_is_kept()
    {
        var jpeg = File.ReadAllBytes(HeicImport.Replace(Patched("cdsc", "xxxx"), Token));

        Assert.True(jpeg.AsSpan().IndexOf("SM-TEST\0"u8) > 0);
    }

    [Fact]
    public void A_photo_with_metadata_of_an_unknown_kind_stays()
    {
        var photo = Patched("Exif", "mime");

        Assert.Throws<NotSupportedException>(() => HeicImport.Replace(photo, Token));
        Assert.Equal([photo], Directory.GetFiles(_dir));
    }

    /// <summary>xmp.heic has a rating, a keyword, an orientation and the note that it is a motion photo.</summary>
    [Fact]
    public void Rating_and_keywords_are_kept_but_nothing_that_describes_the_lost_video()
    {
        var jpeg = System.Text.Encoding.Latin1.GetString(File.ReadAllBytes(HeicImport.Replace(Photo("xmp.heic", "a.heic"), Token)));

        Assert.Contains("http://ns.adobe.com/xap/1.0/\0<", jpeg);
        Assert.Contains("holiday", jpeg);
        Assert.Contains("xmp:Rating=\"4\"", jpeg);
        Assert.DoesNotContain("MotionPhoto", jpeg);
        Assert.DoesNotContain("tiff:Orientation", jpeg);
    }

    private static string? Plain(string entries, bool turned = false)
    {
        var xmp = $"""<x:xmpmeta xmlns:x="adobe:ns:meta/"><rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#"><rdf:Description rdf:about="" {entries}</rdf:Description></rdf:RDF></x:xmpmeta>""";
        return Photodock.Core.Heif.HeicToJpeg.PlainXmp(System.Text.Encoding.UTF8.GetBytes(xmp), turned) is { } left ? System.Text.Encoding.UTF8.GetString(left) : null;
    }

    [Fact]
    public void Panorama_data_is_kept_and_motion_photo_data_is_not()
    {
        Assert.Contains("equirectangular", Plain("""xmlns:p="http://ns.google.com/photos/1.0/panorama/" p:ProjectionType="equirectangular">"""));
        Assert.Null(Plain("""xmlns:c="http://ns.google.com/photos/1.0/camera/" c:MotionPhoto="1">"""));
    }

    [Fact]
    public void Face_areas_of_a_turned_photo_are_removed_and_named_faces_keep_the_photo_HEIC()
    {
        const string start = """xmlns:m="http://www.metadataworkinggroup.com/schemas/regions/"><m:Regions><rdf:Bag><rdf:li m:Type="Face" """;
        const string end = "/></rdf:Bag></m:Regions>";

        Assert.Contains("Face", Plain(start + end));
        Assert.Null(Plain(start + end, turned: true));
        Assert.Throws<NotSupportedException>(() => Plain(start + "m:Name=\"Ann\"" + end, turned: true));
    }

    /// <summary>depth.heic holds a depth map, matte.heic the cut-out shape of a person as in an iPhone portrait.</summary>
    [Theory]
    [InlineData("gainmap.heic")]
    [InlineData("depth.heic")]
    [InlineData("matte.heic")]
    public void Brightness_map_and_depth_data_are_given_up(string source)
    {
        HeicImport.Replace(Photo(source, "a.heic"), Token);

        Assert.Equal(["a.jpg"], Pictures());
    }

    /// <summary>The entries as a Galaxy A56 writes them after a portrait photo: kind, length of the name, name, data.</summary>
    [Theory]
    [InlineData(0x0AB1, "DualShot_DepthMap_1", "a.jpg")]
    [InlineData(0x0001, "DualShot_1", "a.heic")]
    [InlineData(0x0001, "SingleShot", "a.heic")]
    [InlineData(0x0A20, "FlipPhoto_002", "a.heic")]
    public void Samsung_depth_data_is_given_up_but_a_second_photo_in_the_file_keeps_it_HEIC(int kind, string name, string left)
    {
        var photo = Photo("phone.heic", "a.heic");
        File.AppendAllBytes(photo, [0, 0, (byte)kind, (byte)(kind >> 8), (byte)name.Length, 0, 0, 0, .. System.Text.Encoding.ASCII.GetBytes(name), 0xFF, 0xD8, 0xFF]);

        using var record = new ImportedRecord(Path.Combine(_dir, "test.db"));

        HeicImport.Replace([photo], _dir, record, null, Token);

        Assert.Equal([left], Pictures());
    }

    [Fact]
    public void A_transparent_photo_stays()
    {
        var photo = Patched("auxid:2", "auxid:1", "depth.heic");

        Assert.Throws<NotSupportedException>(() => HeicImport.Replace(photo, Token));
        Assert.Equal(["a.heic"], Pictures());
    }

    [Fact]
    public void Metadata_that_describes_the_lost_depth_data_is_removed()
    {
        Assert.Null(Plain("""xmlns:d="http://ns.google.com/photos/1.0/depthmap/" d:Format="RangeInverse">"""));
        Assert.Null(Plain("""xmlns:d="http://ns.google.com/photos/dd/1.0/device/"><d:Profiles>x</d:Profiles>"""));
    }

    [Theory]
    [InlineData("ipma", 8)]
    [InlineData("iloc", 6)]
    public void A_table_that_reads_past_its_box_is_refused(string box, int count)
    {
        var bytes = File.ReadAllBytes(Path.Combine(Media, "phone.heic"));
        var at = bytes.AsSpan().IndexOf(System.Text.Encoding.ASCII.GetBytes(box)) + 4;
        // Low byte of the number of entries.
        bytes[at + (box == "ipma" ? count - 1 : count + 1)]++;

        Assert.Equal("Table.", Assert.Throws<InvalidDataException>(() => Photodock.Core.Heif.HeicToJpeg.Convert(bytes, Token)).Message);
    }

    [Fact]
    public void A_colour_profile_that_only_the_tiles_have_is_kept()
    {
        var jpeg = File.ReadAllBytes(HeicImport.Replace(Photo("tileprofile.heic", "a.heic"), Token));

        Assert.True(jpeg.AsSpan().IndexOf("ICC_PROFILE\0"u8) > 0);
    }

    [Fact]
    public void A_file_that_uses_one_tile_many_times_is_refused()
    {
        var bytes = File.ReadAllBytes(Path.Combine(Media, "phone.heic"));
        var tiles = bytes.AsSpan().IndexOf("dimg"u8) + 8;
        Assert.Equal([0, 1, 0, 2], bytes[tiles..(tiles + 4)]);
        bytes[tiles + 3] = 1;
        // The second tile must not count as another picture, which is refused for a different reason.
        var second = bytes.AsSpan().IndexOf("hvc1"u8) + 1;
        second += bytes.AsSpan(second).IndexOf("hvc1"u8);
        "mime"u8.CopyTo(bytes.AsSpan(second));
        var photo = Path.Combine(_dir, "a.heic");
        File.WriteAllBytes(photo, bytes);

        Assert.Throws<InvalidDataException>(() => HeicImport.Replace(photo, Token));
    }

    private string Patched(string box, string other, string source = "phone.heic")
    {
        var bytes = File.ReadAllBytes(Path.Combine(Media, source));
        System.Text.Encoding.ASCII.GetBytes(other).CopyTo(bytes, bytes.AsSpan().IndexOf(System.Text.Encoding.ASCII.GetBytes(box)));
        var path = Path.Combine(_dir, "a.heic");
        File.WriteAllBytes(path, bytes);
        return path;
    }

    /// <summary>Samsung phones sometimes save one shot in both formats.</summary>
    [Fact]
    public void A_photo_that_the_phone_also_saved_as_JPEG_is_not_converted()
    {
        Assert.Equal([@"C:\p\b.HEIC", @"C:\p\2026\a.heic"],
            HeicImport.WithoutJpeg([@"C:\p\a.heic", @"C:\p\A.JPG", @"C:\p\b.HEIC", @"C:\p\c.jpg", @"C:\p\2026\a.heic", @"C:\p\d.heic", @"C:\p\d.jpeg"]));
    }

    [Fact]
    public void After_a_stop_the_remaining_photos_stay()
    {
        var photo = Photo("phone.heic", "a.heic");
        using var record = new ImportedRecord(Path.Combine(_dir, "test.db"));

        Assert.Equal(1, HeicImport.Replace([photo], _dir, record, null, new CancellationToken(true)));

        Assert.Equal(["a.heic"], Pictures());
        Assert.Empty(record.FindUnfinished());
    }

    [Fact]
    public void A_photo_that_another_program_holds_open_stays_alone()
    {
        var photo = Photo("phone.heic", "a.heic");
        using (File.Open(photo, FileMode.Open, FileAccess.Read, FileShare.Read)) Assert.Throws<IOException>(() => HeicImport.Replace(photo, Token));

        Assert.Equal([photo], Directory.GetFiles(_dir));
    }

    private string[] Pictures() => [.. Directory.GetFiles(_dir).Select(p => Path.GetFileName(p)).Where(n => !n.StartsWith("test.db")).Order()];
}
