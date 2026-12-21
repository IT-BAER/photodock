using Photodock.Core.Editing;
using SkiaSharp;

namespace Photodock.Core.Tests;

public sealed class EditorTests
{
    private static readonly SKColor A = new(10, 0, 0), B = new(20, 0, 0), C = new(30, 0, 0), D = new(40, 0, 0), E = new(50, 0, 0), F = new(60, 0, 0);

    /// <summary>
    /// A B C
    /// D E F
    /// </summary>
    private static SKBitmap Letters() => Image(3, 2, (x, y) => new[] { A, B, C, D, E, F }[y * 3 + x]);

    private static SKBitmap Image(int width, int height, Func<int, int, SKColor> color)
    {
        var bitmap = PhotoRenderer.NewBitmap(width, height);
        for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++) bitmap.SetPixel(x, y, color(x, y));
        return bitmap;
    }

    private static SKBitmap Flat(byte value, int size = 9) => Image(size, size, (_, _) => new SKColor(value, value, value));

    private static SKColor[][] Rows(SKBitmap b) =>
        Enumerable.Range(0, b.Height).Select(y => Enumerable.Range(0, b.Width).Select(x => b.GetPixel(x, y)).ToArray()).ToArray();

    private static SKBitmap Adjusted(SKBitmap source, Adjustments a) => PhotoRenderer.Render(source, EditState.None with { Adjustments = a });

    // ---- Geometry

    [Fact]
    public void Rotating_right_turns_the_left_column_into_the_top_row()
    {
        using var result = PhotoRenderer.Render(Letters(), EditState.None.RotateRight());

        Assert.Equal([[D, A], [E, B], [F, C]], Rows(result));
    }

    [Fact]
    public void Flips_act_on_what_the_user_sees_also_after_a_rotation()
    {
        using var horizontal = PhotoRenderer.Render(Letters(), EditState.None.RotateRight().FlipHorizontal());
        using var vertical = PhotoRenderer.Render(Letters(), EditState.None.RotateRight().FlipVertical());
        using var back = PhotoRenderer.Render(Letters(), EditState.None.RotateRight().FlipHorizontal().FlipHorizontal().RotateLeft());

        Assert.Equal([[A, D], [B, E], [C, F]], Rows(horizontal));
        Assert.Equal([[F, C], [E, B], [D, A]], Rows(vertical));
        Assert.Equal([[A, B, C], [D, E, F]], Rows(back));
    }

    [Fact]
    public void Crop_keeps_exact_pixels_and_turns_with_the_photo()
    {
        var right = EditState.None with { Crop = new CropRect(2 / 3.0, 0, 1 / 3.0, 1) };

        using var cropped = PhotoRenderer.Render(Letters(), right);
        using var turned = PhotoRenderer.Render(Letters(), right.RotateRight());
        using var mirrored = PhotoRenderer.Render(Letters(), right.FlipHorizontal());

        Assert.Equal([[C], [F]], Rows(cropped));
        Assert.Equal([[F, C]], Rows(turned));
        Assert.Equal([[C], [F]], Rows(mirrored));
    }

    [Theory]
    [InlineData(10)]
    [InlineData(-7.5)]
    [InlineData(45)]
    public void Straightening_never_shows_empty_corners(double degrees)
    {
        using var white = Image(120, 80, (_, _) => SKColors.White);

        using var result = PhotoRenderer.Render(white, EditState.None with { Straighten = degrees });

        Assert.InRange(result.Width, 20, 119);
        Assert.InRange((double)result.Width / result.Height, 1.4, 1.6);
        Assert.All(Rows(result).SelectMany(r => r), c => Assert.True(c.Red > 250 && c.Alpha > 250, c.ToString()));
    }

    [Fact]
    public void A_flip_mirrors_the_straightening()
    {
        Assert.Equal(-5, (EditState.None with { Straighten = 5 }).FlipHorizontal().Straighten);
        Assert.Equal(5, (EditState.None with { Straighten = 5 }).RotateRight().Straighten);
    }

    [Fact]
    public void Points_on_the_preview_map_back_to_the_original()
    {
        var map = PhotoRenderer.OutputToSource(EditState.None.RotateRight(), 300, 200);

        // Rotated right, the output is 200 x 300; its top left corner is the original's bottom left.
        var corner = map.MapPoint(0, 0);
        var middle = map.MapPoint(100, 150);
        Assert.Equal((0, 200), (Math.Round(corner.X, 2), Math.Round(corner.Y, 2)));
        Assert.Equal((150, 100), (Math.Round(middle.X, 2), Math.Round(middle.Y, 2)));
    }

    // ---- Light and colour

    [Fact]
    public void Nothing_changed_gives_the_same_pixels()
    {
        using var source = Image(16, 16, (x, y) => new SKColor((byte)(x * 16), (byte)(y * 16), (byte)(x * y)));

        using var result = PhotoRenderer.Render(source, EditState.None);

        Assert.Equal(source.Bytes, result.Bytes);
    }

    [Fact]
    public void Exposure_50_doubles_the_light()
    {
        // sRGB 128 is 0.2159 linear; doubled 0.4317 is sRGB 175.
        using var result = Adjusted(Flat(128), new Adjustments { Exposure = 50 });

        Assert.InRange(result.GetPixel(4, 4).Red, 174, 177);
    }

    [Fact]
    public void Contrast_spreads_dark_and_bright_around_the_middle()
    {
        var more = new Adjustments { Contrast = 50 };
        Assert.True(Adjusted(Flat(60), more).GetPixel(0, 0).Red < 50);
        Assert.InRange(Adjusted(Flat(128), more).GetPixel(0, 0).Red, 126, 130);
        Assert.True(Adjusted(Flat(200), more).GetPixel(0, 0).Red > 210);
        Assert.True(Adjusted(Flat(60), new Adjustments { Contrast = -50 }).GetPixel(0, 0).Red > 70);
    }

    [Fact]
    public void Shadows_and_highlights_change_only_their_end()
    {
        var shadows = new Adjustments { Shadows = 100 };
        Assert.True(Adjusted(Flat(40), shadows).GetPixel(0, 0).Red > 60);
        Assert.InRange(Adjusted(Flat(230), shadows).GetPixel(0, 0).Red, 229, 233);

        var highlights = new Adjustments { Highlights = -100 };
        Assert.True(Adjusted(Flat(230), highlights).GetPixel(0, 0).Red < 210);
        Assert.InRange(Adjusted(Flat(40), highlights).GetPixel(0, 0).Red, 38, 41);
    }

    [Fact]
    public void Colour_sliders_move_the_expected_channels()
    {
        using var brown = Image(4, 4, (_, _) => new SKColor(160, 110, 70));
        var grey = Adjusted(brown, new Adjustments { Saturation = -100 }).GetPixel(0, 0);
        var strong = Adjusted(brown, new Adjustments { Saturation = 60 }).GetPixel(0, 0);
        var warm = Adjusted(Flat(128), new Adjustments { Warmth = 60 }).GetPixel(0, 0);
        var magenta = Adjusted(Flat(128), new Adjustments { Tint = 60 }).GetPixel(0, 0);
        var bright = Adjusted(Flat(128), new Adjustments { Brightness = 50 }).GetPixel(0, 0);

        Assert.Equal((grey.Red, grey.Red), (grey.Green, grey.Blue));
        Assert.True(strong.Red > 160 && strong.Blue < 70);
        Assert.True(warm.Red > 135 && warm.Blue < 121);
        Assert.True(magenta.Green < 122 && magenta.Red > magenta.Green);
        Assert.True(bright.Red > 140);
        Assert.Equal(0, Adjusted(Flat(0), new Adjustments { Brightness = 50 }).GetPixel(0, 0).Red);
    }

    [Fact]
    public void Vignette_darkens_the_corners_of_the_cropped_photo()
    {
        var state = EditState.None with { Adjustments = new Adjustments { Vignette = 80 }, Crop = new CropRect(0, 0, 0.5, 0.5) };

        using var result = PhotoRenderer.Render(Flat(200, size: 101), state);

        Assert.InRange(result.GetPixel(result.Width / 2, result.Height / 2).Red, 198, 200);
        Assert.True(result.GetPixel(0, 0).Red < 120);
        Assert.InRange(result.GetPixel(result.Width - 1, result.Height - 1).Red - result.GetPixel(0, 0).Red, -3, 3);
    }

    [Fact]
    public void Transparent_pixels_stay_transparent()
    {
        using var source = Image(2, 1, (x, _) => x == 0 ? SKColors.Transparent : new SKColor(100, 100, 100, 128));

        using var result = Adjusted(source, new Adjustments { Exposure = 50, Contrast = 20 });

        Assert.Equal((0, 128), (result.GetPixel(0, 0).Alpha, result.GetPixel(1, 0).Alpha));
        Assert.True(result.GetPixel(1, 0).Red > 120);
    }

    [Fact]
    public void Black_and_white_filter_removes_colour_and_adds_to_the_sliders()
    {
        using var brown = Image(4, 4, (_, _) => new SKColor(160, 110, 70));

        var plain = PhotoRenderer.Render(brown, EditState.None with { Filter = PhotoFilter.BlackWhite }).GetPixel(0, 0);
        var brighter = PhotoRenderer.Render(brown, EditState.None with { Filter = PhotoFilter.BlackWhite, Adjustments = new Adjustments { Exposure = 30 } }).GetPixel(0, 0);
        var sepia = PhotoRenderer.Render(brown, EditState.None with { Filter = PhotoFilter.Sepia }).GetPixel(0, 0);

        Assert.Equal((plain.Red, plain.Red), (plain.Green, plain.Blue));
        Assert.True(brighter.Red > plain.Red + 10);
        Assert.True(sepia.Red > sepia.Green && sepia.Green > sepia.Blue);
    }

    // ---- Retouch

    [Fact]
    public void Spot_fix_replaces_a_blemish_with_its_surroundings_and_touches_nothing_else()
    {
        static byte Sky(int x) => (byte)(100 + x);
        using var source = Image(100, 60, (x, y) => (x - 50) * (x - 50) + (y - 30) * (y - 30) <= 16
            ? SKColors.Black : new SKColor(Sky(x), Sky(x), 200));
        var spot = new Retouch(RetouchKind.Spot, [new SKPoint(0.505f, 0.51f)], Radius: 0.07f);

        using var result = PhotoRenderer.Render(source, EditState.None with { Retouches = [spot] });

        for (var y = 0; y < 60; y++)
            for (var x = 0; x < 100; x++)
            {
                var pixel = result.GetPixel(x, y);
                var inside = Math.Sqrt((x - 50) * (x - 50) + (y - 30) * (y - 30)) <= 8.5;
                if (inside) Assert.InRange(pixel.Red, Sky(x) - 6, Sky(x) + 6);
                else Assert.Equal(source.GetPixel(x, y), pixel);
            }
    }

    [Fact]
    public void Red_eye_fix_darkens_the_red_pupil_and_leaves_skin_alone()
    {
        var skin = new SKColor(200, 160, 140);
        using var source = Image(60, 60, (x, y) => (x - 30) * (x - 30) + (y - 30) * (y - 30) <= 64 ? new SKColor(210, 40, 50) : skin);
        var eye = new Retouch(RetouchKind.RedEye, [new SKPoint(0.508f, 0.508f)], Radius: 0.25f);

        using var result = PhotoRenderer.Render(source, EditState.None with { Retouches = [eye] });

        var pupil = result.GetPixel(30, 30);
        Assert.InRange(pupil.Red, 0, 60);
        Assert.Equal(skin, result.GetPixel(30, 42));
        Assert.Equal(skin, result.GetPixel(5, 5));
    }

    // ---- Markup

    [Fact]
    public void Pen_is_drawn_over_the_filter_and_follows_a_rotation()
    {
        var pen = new Stroke([new SKPoint(0, 0.1f), new SKPoint(1, 0.1f)], Width: 0.1f, SKColors.Red, Highlighter: false);
        var state = EditState.None with { Strokes = [pen], Filter = PhotoFilter.BlackWhite };

        using var upright = PhotoRenderer.Render(Flat(200, size: 100), state);
        using var turned = PhotoRenderer.Render(Flat(200, size: 100), state.RotateRight());

        Assert.Equal(SKColors.Red, upright.GetPixel(50, 10));
        Assert.Equal(new SKColor(202, 202, 202), upright.GetPixel(50, 50)); // the filter's contrast lifts 200 to 202
        // The top edge is the right edge after turning right.
        Assert.Equal(SKColors.Red, turned.GetPixel(89, 50));
        Assert.Equal(new SKColor(202, 202, 202), turned.GetPixel(10, 50));
    }

    [Fact]
    public void Highlighter_keeps_dark_text_readable_and_is_even_where_it_crosses_itself()
    {
        using var source = Image(100, 100, (x, _) => x == 50 ? SKColors.Black : SKColors.White);
        var marker = new Stroke([new SKPoint(0.1f, 0.5f), new SKPoint(0.9f, 0.5f), new SKPoint(0.3f, 0.5f)], Width: 0.2f, SKColors.Yellow, Highlighter: true);

        using var result = PhotoRenderer.Render(source, EditState.None with { Strokes = [marker] });

        Assert.Equal(result.GetPixel(20, 50), result.GetPixel(70, 50));
        Assert.True(result.GetPixel(20, 50).Blue < 180);
        Assert.Equal(SKColors.Black, result.GetPixel(50, 50));
    }

    // ---- Size and format

    [Theory]
    [InlineData(4000, 3000, 1920, 1920, 1440)]
    [InlineData(3000, 4000, 1920, 1440, 1920)]
    [InlineData(800, 600, 1920, 800, 600)]
    public void Resize_presets_limit_the_long_edge_and_never_enlarge(int w, int h, int edge, int expectedWidth, int expectedHeight)
    {
        using var source = PhotoRenderer.NewBitmap(w, h);
        using var result = PhotoRenderer.Shrink(source, edge);
        Assert.Equal((expectedWidth, expectedHeight), (result.Width, result.Height));
    }

    [Fact]
    public void WebP_can_be_read_back_and_quality_changes_the_size()
    {
        using var source = Image(200, 100, (x, y) => new SKColor((byte)(x * 7 % 256), (byte)(y * 13 % 256), (byte)(x * y % 256)));

        var good = PhotoRenderer.EncodeWebP(source, 95);
        var small = PhotoRenderer.EncodeWebP(source, 30);

        using var decoded = SKBitmap.Decode(good);
        Assert.Equal((200, 100), (decoded.Width, decoded.Height));
        Assert.True(small.Length < good.Length);
    }

    // ---- Crop frame

    [Fact]
    public void A_crop_with_a_fixed_ratio_is_the_largest_centred_one()
    {
        var square = CropRect.Fit(1, frameWidth: 400, frameHeight: 300);
        var wide = CropRect.Fit(16 / 9.0, frameWidth: 400, frameHeight: 300);

        Assert.Equal((0.125, 0, 0.75, 1), (square.X, square.Y, square.Width, square.Height));
        Assert.Equal((0, 1.0), (wide.X, wide.Width));
        Assert.Equal(0.75, wide.Height, 6);
        Assert.Equal(0.125, wide.Y, 6);
    }

    [Fact]
    public void Dragging_a_handle_stops_at_the_photo_edge_and_at_the_opposite_side()
    {
        var full = CropRect.Full;

        Assert.Equal(new CropRect(0, 0, 0.75, 1), full.Drag(CropHandle.Right, -0.25, 0.4, ratio: null));
        Assert.Equal(full, full.Drag(CropHandle.BottomRight, 0.5, 0.5, ratio: null));
        Assert.Equal(CropRect.MinSize, full.Drag(CropHandle.Left, 3, 0, ratio: null).Width, 6);
        Assert.Equal(new CropRect(0.5, 0.5, 0.5, 0.5), new CropRect(0.1, 0.2, 0.5, 0.5).Drag(CropHandle.Move, 2, 2, ratio: null));
    }

    [Theory]
    [InlineData(CropHandle.TopLeft, 0.3, 0.05)]
    [InlineData(CropHandle.BottomRight, -0.1, -0.4)]
    [InlineData(CropHandle.TopRight, 0.9, -0.9)]
    [InlineData(CropHandle.Left, 0.2, 0)]
    [InlineData(CropHandle.Bottom, 0, 0.9)]
    public void Dragging_with_a_fixed_ratio_keeps_the_ratio_inside_the_photo(CropHandle handle, double dx, double dy)
    {
        // ratio is width / height in frame units; 0.75 is a square on a 400 x 300 photo.
        var result = new CropRect(0.2, 0.1, 0.45, 0.6).Drag(handle, dx, dy, ratio: 0.75);

        Assert.Equal(0.75, result.Width / result.Height, 6);
        Assert.True(result.X >= -1e-9 && result.Y >= -1e-9 && result.X + result.Width <= 1 + 1e-9 && result.Y + result.Height <= 1 + 1e-9, result.ToString());
        Assert.True(result.Width >= CropRect.MinSize - 1e-9);
    }

    // ---- Undo

    [Fact]
    public void Undo_goes_back_step_by_step_and_one_slider_drag_is_one_step()
    {
        var history = new EditHistory();
        for (var v = 1; v <= 30; v++) history.Push(history.Current with { Adjustments = new Adjustments { Exposure = v } }, "Exposure");
        history.Push(history.Current.RotateRight());
        history.Push(history.Current.RotateRight());

        Assert.Equal(2, history.Current.QuarterTurns);
        Assert.Equal(1, history.Undo().QuarterTurns);
        Assert.Equal((0, 30.0), (history.Undo().QuarterTurns, history.Current.Adjustments.Exposure));
        Assert.Equal(EditState.None, history.Undo());
        Assert.False(history.CanUndo);
        Assert.Equal(30, history.Redo().Adjustments.Exposure);

        history.Push(history.Current.FlipHorizontal());
        Assert.False(history.CanRedo);
    }

    [Fact]
    public void Dragging_a_slider_back_to_zero_leaves_no_changes()
    {
        var history = new EditHistory();
        history.Push(EditState.None with { Adjustments = new Adjustments { Exposure = 10 } }, "Exposure");
        Assert.True(history.HasChanges);
        history.Push(EditState.None with { Adjustments = new Adjustments() }, "Exposure");
        Assert.False(history.HasChanges);
    }

    // ---- File names

    [Fact]
    public void A_copy_gets_a_free_name_next_to_the_original()
    {
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { @"C:\P\a (bearbeitet).jpg", @"C:\P\a (bearbeitet 2).jpg" };

        Assert.Equal(@"C:\P\b (bearbeitet).jpg", CopyName.For(@"C:\P\b.HEIC", "bearbeitet", ".jpg", taken.Contains));
        Assert.Equal(@"C:\P\a (bearbeitet 3).jpg", CopyName.For(@"C:\P\a.jpg", "bearbeitet", ".jpg", taken.Contains));
    }
}
