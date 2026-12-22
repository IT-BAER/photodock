namespace Photodock.Core.Heif;

// Reads the differences to the prediction (H.265 clauses 7.3.8.11 and 8.6).
internal sealed partial class HevcPicture
{
    private static ReadOnlySpan<byte> SmallBlockContext => [0, 1, 4, 5, 2, 3, 4, 5, 6, 6, 8, 8, 7, 7, 8, 8];
    private static ReadOnlySpan<byte> ChromaQp => [29, 30, 31, 32, 33, 33, 34, 34, 35, 35, 36, 36, 37];
    private static ReadOnlySpan<byte> LevelScale => [40, 45, 51, 57, 64, 72];

    private readonly int[] _block = new int[32 * 32];

    private static int ChromaQpOf(int index) => index < 30 ? index : index >= 43 ? index - 6 : ChromaQp[index - 30];

    private int QuantiserOf(int component)
    {
        if (component == 0) return _qpY + 6 * (_sps.BitDepthLuma - 8);
        var offset = 6 * (_sps.BitDepthChroma - 8);
        var index = _qpY + (component == 1 ? _pps.CbQpOffset + _slice!.CbQpOffset : _pps.CrQpOffset + _slice!.CrQpOffset);
        return ChromaQpOf(Math.Clamp(index, -offset, 57)) + offset;
    }

    private int ReadLastPrefix(int context, int component, int log2Size)
    {
        var offset = component == 0 ? 3 * (log2Size - 2) + ((log2Size - 1) >> 2) : 15;
        var shift = component == 0 ? (log2Size + 1) >> 2 : log2Size - 2;
        var max = 2 * log2Size - 1;
        var value = 0;
        while (value < max && _cabac.Bin(context + offset + (value >> shift)) != 0) value++;
        return value;
    }

    private int ReadLastSuffix(int prefix)
    {
        if (prefix <= 3) return prefix;
        var bits = (prefix >> 1) - 1;
        return (1 << bits) * (2 + (prefix & 1)) + _cabac.Bypass(bits);
    }

    private int ReadRemaining(int rice)
    {
        var prefix = 0;
        while (_cabac.Bypass() != 0)
            if (++prefix > 31) throw new InvalidDataException("Coefficient.");
        if (prefix <= 3) return (prefix << rice) + _cabac.Bypass(rice);
        var bits = prefix - 3 + rice;
        if (bits > 28) throw new InvalidDataException("Coefficient.");
        return (((1 << (prefix - 3)) + 3 - 1) << rice) + _cabac.Bypass(bits);
    }

    /// <summary>Leaves the differences in <see cref="_block"/>.</summary>
    private void ReadCoefficients(int component, int log2Size, int mode)
    {
        var n = 1 << log2Size;
        var block = _block.AsSpan(0, n * n);
        block.Clear();
        var chroma = component != 0;
        var withoutTransform = _pps.TransformSkip && !_bypassTransform && log2Size == 2 && _cabac.Bin(Cabac.TransformSkip + (chroma ? 1 : 0)) != 0;

        var lastX = ReadLastPrefix(Cabac.LastX, component, log2Size);
        var lastY = ReadLastPrefix(Cabac.LastY, component, log2Size);
        lastX = ReadLastSuffix(lastX);
        lastY = ReadLastSuffix(lastY);
        var kind = log2Size == 2 || (log2Size == 3 && !chroma) ? mode is >= 6 and <= 14 ? 2 : mode is >= 22 and <= 30 ? 1 : 0 : 0;
        if (kind == 2) (lastX, lastY) = (lastY, lastX);

        var groups = Scans.Get(kind, log2Size - 2);
        var inside = Scans.Get(kind, 2);
        var lastGroup = Array.IndexOf(groups, ((byte)(lastX >> 2), (byte)(lastY >> 2)));
        var lastPosition = Array.IndexOf(inside, ((byte)(lastX & 3), (byte)(lastY & 3)));

        var depth = chroma ? _sps.BitDepthChroma : _sps.BitDepthLuma;
        var qp = QuantiserOf(component);
        long scale = LevelScale[qp % 6] << (qp / 6);
        var shift = depth + log2Size - 5;
        var round = 1L << (shift - 1);
        var factors = _lists?.For(log2Size, component);
        int columns = 0, rows = 0;

        Span<bool> groupCoded = stackalloc bool[64];
        Span<byte> positions = stackalloc byte[16];
        Span<int> levels = stackalloc int[16];
        var groupsPerRow = 1 << (log2Size - 2);
        var greaterContext = 1;
        for (var g = lastGroup; g >= 0; g--)
        {
            var (gx, gy) = groups[g];
            var right = gx + 1 < groupsPerRow && groupCoded[(gy << 3) + gx + 1];
            var below = gy + 1 < groupsPerRow && groupCoded[((gy + 1) << 3) + gx];
            var coded = true;
            var inferFirst = false;
            if (g < lastGroup && g > 0)
            {
                coded = _cabac.Bin(Cabac.CodedSubBlock + (right || below ? 1 : 0) + (chroma ? 2 : 0)) != 0;
                inferFirst = true;
            }
            if (!coded) continue;
            groupCoded[(gy << 3) + gx] = true;

            var count = 0;
            var position = 15;
            if (g == lastGroup)
            {
                positions[count++] = (byte)lastPosition;
                position = lastPosition - 1;
            }
            for (; position >= 0; position--)
            {
                if (position == 0 && inferFirst)
                {
                    positions[count++] = 0;
                    break;
                }
                var (px, py) = inside[position];
                int context;
                if (log2Size == 2) context = SmallBlockContext[(py << 2) + px];
                else if (px + py + gx + gy == 0) context = 0;
                else
                {
                    context = (right, below) switch
                    {
                        (false, false) => px + py == 0 ? 2 : px + py < 3 ? 1 : 0,
                        (true, false) => py == 0 ? 2 : py == 1 ? 1 : 0,
                        (false, true) => px == 0 ? 2 : px == 1 ? 1 : 0,
                        _ => 2,
                    };
                    if (!chroma)
                    {
                        if (gx + gy > 0) context += 3;
                        context += log2Size == 3 ? kind == 0 ? 9 : 15 : 21;
                    }
                    else context += log2Size == 3 ? 9 : 12;
                }
                if (_cabac.Bin(Cabac.SigCoeff + (chroma ? 27 : 0) + context) == 0) continue;
                positions[count++] = (byte)position;
                inferFirst = false;
            }
            if (count == 0) continue;

            var contextSet = g == 0 || chroma ? 0 : 2;
            if (g != lastGroup && greaterContext == 0) contextSet++;
            greaterContext = 1;
            var firstGreater = -1;
            var flags = Math.Min(count, 8);
            for (var i = 0; i < flags; i++)
            {
                var greater = _cabac.Bin(Cabac.Greater1 + (chroma ? 16 : 0) + 4 * contextSet + greaterContext);
                levels[i] = 1 + greater;
                if (greater != 0)
                {
                    greaterContext = 0;
                    if (firstGreater < 0) firstGreater = i;
                }
                else if (greaterContext is > 0 and < 3) greaterContext++;
            }
            if (firstGreater >= 0) levels[firstGreater] += _cabac.Bin(Cabac.Greater2 + (chroma ? 4 : 0) + contextSet);

            var hidden = _pps.SignHiding && !_bypassTransform && positions[0] - positions[count - 1] > 3;
            var signs = _cabac.Bypass(hidden ? count - 1 : count) << (hidden ? 17 - count : 16 - count);

            var rice = 0;
            var sum = 0;
            for (var i = 0; i < count; i++)
            {
                var full = i >= 8 ? 1 : i == firstGreater ? 3 : 2;
                var level = i < 8 ? levels[i] : 1;
                if (level == full)
                {
                    level += ReadRemaining(rice);
                    if (level > 3 << rice) rice = Math.Min(rice + 1, 4);
                }
                sum += level;
                if ((signs & (1 << (15 - i))) != 0) level = -level;
                if (hidden && i == count - 1 && (sum & 1) != 0) level = -level;
                level = Math.Clamp(level, short.MinValue, short.MaxValue);

                var (px, py) = inside[positions[i]];
                int cx = (gx << 2) + px, cy = (gy << 2) + py;
                if (!_bypassTransform)
                {
                    var factor = factors is null || (withoutTransform && n > 4) ? 16 : factors[(cy << log2Size) + cx];
                    level = (int)Math.Clamp((level * factor * scale + round) >> shift, short.MinValue, short.MaxValue);
                }
                block[(cy << log2Size) + cx] = level;
                if (cx >= columns) columns = cx + 1;
                if (cy >= rows) rows = cy + 1;
            }
        }
        if (_bypassTransform) return;
        if (withoutTransform) Transform.Skip(_block, log2Size, depth);
        else Transform.Inverse(_block, log2Size, log2Size == 2 && !chroma, depth, columns, rows);
    }
}
