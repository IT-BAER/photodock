namespace Photodock.Core.Heif;

// Predicts a block from the samples around it (H.265 clause 8.4.4.2).
internal sealed partial class HevcPicture
{
    private static ReadOnlySpan<sbyte> Angles =>
        [0, 0, 32, 26, 21, 17, 13, 9, 5, 2, 0, -2, -5, -9, -13, -17, -21, -26, -32, -26, -21, -17, -13, -9, -5, -2, 0, 2, 5, 9, 13, 17, 21, 26, 32];

    // For the modes 11 to 25.
    private static ReadOnlySpan<short> InverseAngles =>
        [-4096, -1638, -910, -630, -482, -390, -315, -256, -315, -390, -482, -630, -910, -1638, -4096];

    // From the lowest sample at the left (index 0) over the corner (index 2n) to the last one above (index 4n).
    private readonly int[] _around = new int[4 * 32 + 1];
    private readonly int[] _smoothed = new int[4 * 32 + 1];
    private readonly int[] _line = new int[3 * 32 + 1];

    private void Predict(int component, int x, int y, int log2Size, int mode)
    {
        var plane = Planes[component];
        var samples = plane.Samples;
        var stride = plane.Width;
        var n = 1 << log2Size;
        var sub = component == 0 ? 0 : 1;
        var depth = component == 0 ? _sps.BitDepthLuma : _sps.BitDepthChroma;
        var p = _around;
        Collect(samples, stride, x, y, n, sub, depth);

        if (component == 0 && mode != DcMode && n != 4)
        {
            var distance = Math.Min(Math.Abs(mode - VerticalMode), Math.Abs(mode - HorizontalMode));
            if (distance > (n == 8 ? 7 : n == 16 ? 1 : 0)) p = Smooth(n, depth);
        }

        var corner = 2 * n;
        switch (mode)
        {
            case PlanarMode:
                for (var row = 0; row < n; row++)
                {
                    var target = samples.AsSpan((y + row) * stride + x, n);
                    var left = p[corner - 1 - row];
                    for (var i = 0; i < n; i++)
                        target[i] = (ushort)(((n - 1 - i) * left + (i + 1) * p[corner + 1 + n] + (n - 1 - row) * p[corner + 1 + i] + (row + 1) * p[corner - 1 - n] + n) >> (log2Size + 1));
                }
                break;
            case DcMode:
                var sum = n;
                for (var i = 1; i <= n; i++) sum += p[corner - i] + p[corner + i];
                var average = sum >> (log2Size + 1);
                for (var row = 0; row < n; row++) samples.AsSpan((y + row) * stride + x, n).Fill((ushort)average);
                if (component != 0 || n == 32) break;
                var start = y * stride + x;
                samples[start] = (ushort)((p[corner - 1] + 2 * average + p[corner + 1] + 2) >> 2);
                for (var i = 1; i < n; i++)
                {
                    samples[start + i] = (ushort)((p[corner + 1 + i] + 3 * average + 2) >> 2);
                    samples[start + i * stride] = (ushort)((p[corner - 1 - i] + 3 * average + 2) >> 2);
                }
                break;
            default:
                PredictAngle(samples, stride, x, y, n, mode, p, component == 0 && n < 32 ? (1 << depth) - 1 : 0);
                break;
        }
    }

    private void Collect(ushort[] samples, int stride, int x, int y, int n, int sub, int depth)
    {
        var p = _around;
        var corner = 2 * n;
        var unit = 4 >> sub;
        var found = -1;
        // Places without a sample take the value of the place before; the ones at the start take the first value.
        void Missing(int from, int count)
        {
            if (found >= 0) p.AsSpan(from, count).Fill(p[from - 1]);
        }
        void Found(int from)
        {
            if (found < 0) found = from;
        }
        for (var i = 2 * n - unit; i >= 0; i -= unit)
        {
            var from = corner - i - unit;
            if (IsAvailable((x - 1) << sub, (y + i) << sub))
            {
                Found(from);
                for (var k = 0; k < unit; k++) p[from + unit - 1 - k] = samples[(y + i + k) * stride + x - 1];
            }
            else Missing(from, unit);
        }
        if (IsAvailable((x - 1) << sub, (y - 1) << sub))
        {
            Found(corner);
            p[corner] = samples[(y - 1) * stride + x - 1];
        }
        else Missing(corner, 1);
        for (var i = 0; i < 2 * n; i += unit)
        {
            var from = corner + 1 + i;
            if (IsAvailable((x + i) << sub, (y - 1) << sub))
            {
                Found(from);
                for (var k = 0; k < unit; k++) p[from + k] = samples[(y - 1) * stride + x + i + k];
            }
            else Missing(from, unit);
        }
        if (found < 0) p.AsSpan(0, 4 * n + 1).Fill(1 << (depth - 1));
        else p.AsSpan(0, found).Fill(p[found]);
    }

    private int[] Smooth(int n, int depth)
    {
        var p = _around;
        var f = _smoothed;
        var last = 4 * n;
        var corner = 2 * n;
        f[0] = p[0];
        f[last] = p[last];
        if (_sps.StrongSmoothing && n == 32
            && Math.Abs(p[corner] + p[last] - 2 * p[corner + n]) < 1 << (depth - 5)
            && Math.Abs(p[corner] + p[0] - 2 * p[corner - n]) < 1 << (depth - 5))
        {
            for (var i = 0; i <= 64; i++)
            {
                f[i] = ((64 - i) * p[0] + i * p[corner] + 32) >> 6;
                f[corner + i] = ((64 - i) * p[corner] + i * p[last] + 32) >> 6;
            }
            return f;
        }
        for (var i = 1; i < last; i++) f[i] = (p[i - 1] + 2 * p[i] + p[i + 1] + 2) >> 2;
        return f;
    }

    /// <param name="edgeMax">Largest sample value when the first line of straight modes follows the neighbours, otherwise 0.</param>
    private void PredictAngle(ushort[] samples, int stride, int x, int y, int n, int mode, int[] p, int edgeMax)
    {
        var vertical = mode >= 18;
        var angle = Angles[mode];
        var corner = 2 * n;
        // Direction along the main side in p: to the right above the block, or down at its left.
        var along = vertical ? 1 : -1;
        var line = _line;
        const int zero = 32;
        for (var i = 0; i <= n; i++) line[zero + i] = p[corner + along * i];
        if (angle < 0)
        {
            var last = (n * angle) >> 5;
            if (last < -1)
            {
                var inverse = InverseAngles[mode - 11];
                for (var i = last; i <= -1; i++) line[zero + i] = p[corner - along * ((i * inverse + 128) >> 8)];
            }
        }
        else
            for (var i = n + 1; i <= 2 * n; i++) line[zero + i] = p[corner + along * i];

        var start = y * stride + x;
        int step = vertical ? 1 : stride, next = vertical ? stride : 1;
        for (var row = 0; row < n; row++)
        {
            var whole = ((row + 1) * angle) >> 5;
            var part = ((row + 1) * angle) & 31;
            var target = start + row * next;
            var source = zero + whole + 1;
            if (part == 0)
                for (var i = 0; i < n; i++) samples[target + i * step] = (ushort)line[source + i];
            else
                for (var i = 0; i < n; i++) samples[target + i * step] = (ushort)(((32 - part) * line[source + i] + part * line[source + i + 1] + 16) >> 5);
        }
        if (angle != 0 || edgeMax == 0) return;
        for (var row = 0; row < n; row++)
            samples[start + row * next] = (ushort)Math.Clamp(p[corner + along] + ((p[corner - along * (row + 1)] - p[corner]) >> 1), 0, edgeMax);
    }
}
