using SkiaSharp;

namespace Photodock.Core.Editing;

/// <summary>Spot fix and red-eye removal on the original pixels.</summary>
internal static class RetouchBrush
{
    private const int MaxBorder = 64;

    public static SKBitmap Apply(SKBitmap source, IReadOnlyList<Retouch> retouches)
    {
        var photo = source.Copy();
        foreach (var retouch in retouches)
        {
            var brush = new Brush(retouch, photo.Width, photo.Height);
            if (retouch.Kind == RetouchKind.RedEye) FixRedEye(photo, brush);
            else FixSpot(photo, brush);
        }
        return photo;
    }

    /// <summary>The brush path in pixels.</summary>
    private sealed class Brush
    {
        private readonly SKPoint[] _points;

        public Brush(Retouch retouch, int width, int height)
        {
            _points = retouch.Points.Select(p => new SKPoint(p.X * width, p.Y * height)).ToArray();
            Radius = Math.Max(1, retouch.Radius * width);
            var reach = Radius + 3;
            Left = Math.Clamp((int)(_points.Min(p => p.X) - reach), 0, width - 1);
            Right = Math.Clamp((int)(_points.Max(p => p.X) + reach), 0, width - 1);
            Top = Math.Clamp((int)(_points.Min(p => p.Y) - reach), 0, height - 1);
            Bottom = Math.Clamp((int)(_points.Max(p => p.Y) + reach), 0, height - 1);
        }

        public float Radius { get; }
        public int Left { get; }
        public int Right { get; }
        public int Top { get; }
        public int Bottom { get; }

        /// <summary>Distance from the centre of a pixel to the path.</summary>
        public float Distance(float x, float y)
        {
            x += 0.5f;
            y += 0.5f;
            var best = float.MaxValue;
            for (var i = 0; i < _points.Length; i++)
            {
                var a = _points[i];
                var b = _points[Math.Min(i + 1, _points.Length - 1)];
                float vx = b.X - a.X, vy = b.Y - a.Y, length = vx * vx + vy * vy;
                var t = length == 0 ? 0 : Math.Clamp(((x - a.X) * vx + (y - a.Y) * vy) / length, 0, 1);
                float dx = x - a.X - t * vx, dy = y - a.Y - t * vy;
                best = Math.Min(best, dx * dx + dy * dy);
            }
            return MathF.Sqrt(best);
        }

        /// <summary>True when the brush moved by the offset would overlap the brush itself.</summary>
        public bool Overlaps(int dx, int dy) => _points.Any(p => Distance(p.X + dx, p.Y + dy) < 2 * Radius + 2);
    }

    private static unsafe void FixRedEye(SKBitmap photo, Brush brush)
    {
        for (var y = brush.Top; y <= brush.Bottom; y++)
            for (var x = brush.Left; x <= brush.Right; x++)
            {
                if (brush.Distance(x, y) > brush.Radius) continue;
                var p = (byte*)photo.GetAddress(x, y);
                var calm = (p[0] + p[1]) / 2f;
                // Skin stays below 1.5; a flash pupil is several times redder than green and blue.
                var red = Math.Clamp((p[2] / (calm + 1) - 1.5f) / 0.7f, 0, 1);
                if (red == 0 || p[2] < 50) continue;
                p[2] = (byte)(p[2] + (calm * 0.8f - p[2]) * red);
                p[1] = (byte)(p[1] * (1 - 0.2f * red));
                p[0] = (byte)(p[0] * (1 - 0.2f * red));
            }
    }

    /// <summary>
    /// Copies the nearby area whose border fits best and shifts its colours so that they meet the pixels around the spot.
    /// </summary>
    private static unsafe void FixSpot(SKBitmap photo, Brush brush)
    {
        var ring = new List<(int X, int Y)>();
        for (var y = brush.Top; y <= brush.Bottom; y++)
            for (var x = brush.Left; x <= brush.Right; x++)
                if (brush.Distance(x, y) is var d && d > brush.Radius + 1 && d <= brush.Radius + 2.5f) ring.Add((x, y));
        if (ring.Count == 0) return;
        var step = Math.Max(1.0, (double)ring.Count / MaxBorder);
        var border = Enumerable.Range(0, (int)(ring.Count / step)).Select(i => ring[(int)(i * step)]).ToArray();

        var offset = BestOffset(photo, brush, border);
        var shift = new (float B, float G, float R)[border.Length];
        for (var i = 0; i < border.Length; i++)
        {
            var at = (byte*)photo.GetAddress(border[i].X, border[i].Y);
            var from = offset is { } o ? (byte*)photo.GetAddress(border[i].X + o.X, border[i].Y + o.Y) : null;
            shift[i] = from is null ? (at[0], at[1], at[2]) : (at[0] - from[0], at[1] - from[1], at[2] - from[2]);
        }

        // Reads only the border and the copied area, writes only inside the brush, so the rows do not depend on each other.
        Parallel.For(brush.Top, brush.Bottom + 1, y =>
        {
            for (var x = brush.Left; x <= brush.Right; x++)
            {
                var cover = Math.Clamp(brush.Radius + 0.5f - brush.Distance(x, y), 0, 1);
                if (cover == 0) continue;
                float b = 0, g = 0, r = 0, total = 0;
                for (var i = 0; i < border.Length; i++)
                {
                    float dx = border[i].X - x, dy = border[i].Y - y;
                    var near = 1 / (dx * dx + dy * dy + 0.01f);
                    near *= near;
                    b += shift[i].B * near; g += shift[i].G * near; r += shift[i].R * near; total += near;
                }
                b /= total; g /= total; r /= total;
                if (offset is { } o && photo.Info.Rect.Contains(x + o.X, y + o.Y))
                {
                    var from = (byte*)photo.GetAddress(x + o.X, y + o.Y);
                    b += from[0]; g += from[1]; r += from[2];
                }
                var p = (byte*)photo.GetAddress(x, y);
                p[0] = Mix(p[0], b, cover, p[3]);
                p[1] = Mix(p[1], g, cover, p[3]);
                p[2] = Mix(p[2], r, cover, p[3]);
            }
        });
    }

    private static byte Mix(byte old, float value, float cover, byte alpha) =>
        (byte)Math.Clamp(old + (value - old) * cover + 0.5f, 0, alpha);

    /// <summary>The offset whose border looks most like the spot's border, apart from an even colour difference; null when nothing fits into the photo.</summary>
    private static unsafe (int X, int Y)? BestOffset(SKBitmap photo, Brush brush, (int X, int Y)[] border)
    {
        (int X, int Y)? best = null;
        var bestScore = double.MaxValue;
        foreach (var distance in new[] { 2.2f, 3f, 4.5f })
            for (var i = 0; i < 16; i++)
            {
                var angle = i * MathF.PI / 8;
                var dx = (int)MathF.Round(MathF.Cos(angle) * (distance * brush.Radius + 5));
                var dy = (int)MathF.Round(MathF.Sin(angle) * (distance * brush.Radius + 5));
                if (border.Any(p => !photo.Info.Rect.Contains(p.X + dx, p.Y + dy)) || brush.Overlaps(dx, dy)) continue;

                double score = 0;
                for (var channel = 0; channel < 3; channel++)
                {
                    double sum = 0, squares = 0;
                    foreach (var (x, y) in border)
                    {
                        double difference = ((byte*)photo.GetAddress(x, y))[channel] - ((byte*)photo.GetAddress(x + dx, y + dy))[channel];
                        sum += difference;
                        squares += difference * difference;
                    }
                    score += squares - sum * sum / border.Length + sum * sum / border.Length * 0.1;
                }
                if (score >= bestScore) continue;
                bestScore = score;
                best = (dx, dy);
            }
        return best;
    }
}
