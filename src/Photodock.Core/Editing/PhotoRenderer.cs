using System.Numerics;
using SkiaSharp;

namespace Photodock.Core.Editing;

/// <summary>Applies an <see cref="EditState"/> to a photo. Preview and saved file use the same code, only the source size differs.</summary>
public static class PhotoRenderer
{
    /// <summary>The pixel format every method here expects: 8-bit BGRA, premultiplied, sRGB.</summary>
    public static SKBitmap NewBitmap(int width, int height) =>
        new(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul));

    /// <summary>Renders into a new bitmap; <paramref name="source"/> is not changed.</summary>
    public static SKBitmap Render(SKBitmap source, EditState state)
    {
        using var retouched = state.Retouches.Count > 0 ? RetouchBrush.Apply(source, state.Retouches) : null;
        var (matrix, width, height) = Layout(state, source.Width, source.Height);
        var output = NewBitmap(width, height);
        using var canvas = new SKCanvas(output);
        canvas.Clear(SKColors.Transparent);
        canvas.SetMatrix(ToSkia(matrix));
        using (var image = SKImage.FromBitmap(retouched ?? source))
            canvas.DrawImage(image, 0, 0, state.Straighten == 0 ? new SKSamplingOptions(SKFilterMode.Nearest) : new SKSamplingOptions(SKCubicResampler.CatmullRom));
        canvas.Flush();
        ColorPass.Apply(output, state.Adjustments, state.Filter);
        foreach (var stroke in state.Strokes) Draw(canvas, stroke, source.Width, source.Height);
        canvas.Flush();
        return output;
    }

    /// <summary>Maps a pixel of the rendered photo to a pixel of the original.</summary>
    public static SKMatrix OutputToSource(EditState state, int sourceWidth, int sourceHeight)
    {
        Matrix3x2.Invert(Layout(state, sourceWidth, sourceHeight).Matrix, out var inverse);
        return ToSkia(inverse);
    }

    /// <summary>Size of the turned and straightened photo before the crop.</summary>
    public static (int Width, int Height) FrameSize(EditState state, int sourceWidth, int sourceHeight)
    {
        var (w, h) = state.QuarterTurns % 2 == 0 ? (sourceWidth, sourceHeight) : (sourceHeight, sourceWidth);
        if (state.Straighten == 0) return (w, h);
        var angle = Math.Abs(state.Straighten) * Math.PI / 180;
        // The largest frame of the same shape that fits inside the turned photo; one pixel less keeps blended edges out.
        var shrink = Math.Cos(angle) + Math.Max((double)w / h, (double)h / w) * Math.Sin(angle);
        return (Math.Max(1, (int)(w / shrink) - 1), Math.Max(1, (int)(h / shrink) - 1));
    }

    /// <summary>Fits the photo into <paramref name="longEdge"/> pixels; a smaller photo keeps its size. Always a new bitmap.</summary>
    public static SKBitmap Shrink(SKBitmap source, int longEdge)
    {
        var scale = Math.Min(1.0, (double)longEdge / Math.Max(source.Width, source.Height));
        if (scale == 1) return source.Copy();
        var result = NewBitmap(Math.Max(1, (int)Math.Round(source.Width * scale)), Math.Max(1, (int)Math.Round(source.Height * scale)));
        source.ScalePixels(result, new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
        return result;
    }

    /// <summary>Longest side the WebP format can store.</summary>
    public const int WebPMaxEdge = 16383;

    /// <summary>Windows can read WebP but has no encoder for it.</summary>
    public static byte[] EncodeWebP(SKBitmap photo, int quality)
    {
        using var image = SKImage.FromBitmap(photo);
        using var data = image.Encode(SKEncodedImageFormat.Webp, quality);
        return data.ToArray();
    }

    /// <summary>Original pixel to output pixel, and the output size. The scale is always 1, so nothing is resampled without straightening.</summary>
    private static (Matrix3x2 Matrix, int Width, int Height) Layout(EditState state, int sourceWidth, int sourceHeight)
    {
        var m = state.Mirrored ? new Matrix3x2(-1, 0, 0, 1, sourceWidth, 0) : Matrix3x2.Identity;
        var (w, h) = (sourceWidth, sourceHeight);
        for (var i = 0; i < state.QuarterTurns; i++)
        {
            m *= new Matrix3x2(0, 1, -1, 0, h, 0);
            (w, h) = (h, w);
        }
        var (frameWidth, frameHeight) = FrameSize(state, sourceWidth, sourceHeight);
        if (state.Straighten != 0)
            m = m * Matrix3x2.CreateTranslation(-w / 2f, -h / 2f)
                * Matrix3x2.CreateRotation((float)(state.Straighten * Math.PI / 180))
                * Matrix3x2.CreateTranslation(frameWidth / 2f, frameHeight / 2f);

        var x = Math.Clamp((int)Math.Round(state.Crop.X * frameWidth), 0, frameWidth - 1);
        var y = Math.Clamp((int)Math.Round(state.Crop.Y * frameHeight), 0, frameHeight - 1);
        var width = Math.Clamp((int)Math.Round(state.Crop.Width * frameWidth), 1, frameWidth - x);
        var height = Math.Clamp((int)Math.Round(state.Crop.Height * frameHeight), 1, frameHeight - y);
        return (m * Matrix3x2.CreateTranslation(-x, -y), width, height);
    }

    private static SKMatrix ToSkia(Matrix3x2 m) => new(m.M11, m.M21, m.M31, m.M12, m.M22, m.M32, 0, 0, 1);

    private static void Draw(SKCanvas canvas, Stroke stroke, int width, int height)
    {
        if (stroke.Points.Count == 0) return;
        using var paint = new SKPaint
        {
            IsAntialias = true,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = Math.Max(1, stroke.Width * width),
            StrokeCap = SKStrokeCap.Round,
            StrokeJoin = SKStrokeJoin.Round,
            // Multiply keeps dark text under the marker dark.
            Color = stroke.Highlighter ? stroke.Color.WithAlpha(150) : stroke.Color,
            BlendMode = stroke.Highlighter ? SKBlendMode.Multiply : SKBlendMode.SrcOver,
        };
        var points = stroke.Points.Select(p => new SKPoint(p.X * width, p.Y * height)).ToArray();
        if (points.Length == 1)
        {
            paint.Style = SKPaintStyle.Fill;
            canvas.DrawCircle(points[0], paint.StrokeWidth / 2, paint);
            return;
        }
        // One path per stroke, so a highlighter that crosses itself does not get darker there.
        using var path = new SKPathBuilder();
        path.MoveTo(points[0]);
        for (var i = 1; i < points.Length - 1; i++)
            path.QuadTo(points[i], new SKPoint((points[i].X + points[i + 1].X) / 2, (points[i].Y + points[i + 1].Y) / 2));
        path.LineTo(points[^1]);
        using var line = path.Detach();
        canvas.DrawPath(line, paint);
    }
}
