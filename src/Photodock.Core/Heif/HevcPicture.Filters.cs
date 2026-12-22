namespace Photodock.Core.Heif;

// Smooths block edges and corrects samples after all blocks are complete (H.265 clause 8.7).
internal sealed partial class HevcPicture
{
    private static ReadOnlySpan<byte> BetaTable =>
    [
        0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16, 17, 18, 20, 22, 24, 26, 28, 30, 32, 34, 36, 38, 40,
        42, 44, 46, 48, 50, 52, 54, 56, 58, 60, 62, 64,
    ];

    private static ReadOnlySpan<byte> TcTable =>
    [
        0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1, 1, 1, 1, 1, 1, 1, 1, 1, 2, 2, 2, 2, 3, 3, 3, 3, 4, 4, 4,
        5, 5, 6, 6, 7, 8, 9, 10, 11, 13, 14, 16, 18, 20, 22, 24,
    ];

    private int CtbOf(int unitX, int unitY) => (unitY >> (_ctbLog2 - 2)) * _widthInCtbs + (unitX >> (_ctbLog2 - 2));

    private void Deblock()
    {
        DeblockDirection(vertical: true);
        DeblockDirection(vertical: false);
    }

    private void DeblockDirection(bool vertical)
    {
        var flag = vertical ? LeftEdge : TopEdge;
        int columns = _sps.Width >> 2, rows = _sps.Height >> 2;
        for (var uy = 0; uy < rows; uy += vertical ? 1 : 2)
            for (var ux = 0; ux < columns; ux += vertical ? 2 : 1)
            {
                var unit = uy * _unitStride + ux;
                if ((vertical ? ux : uy) == 0 || (_edges[unit] & flag) == 0) continue;
                var slice = _sliceOf[CtbOf(ux, uy)]!;
                if (slice.DeblockingOff) continue;
                var before = vertical ? unit - 1 : unit - _unitStride;
                // The edge belongs to the slice below or to the right of it.
                if (_region[unit] != _region[before] && !MayUse(CtbOf(ux, uy), vertical ? CtbOf(ux - 1, uy) : CtbOf(ux, uy - 1))) continue;
                var qp = (_qp[unit] + _qp[before] + 1) >> 1;
                FilterLuma(ux << 2, uy << 2, vertical, qp, slice, _unfiltered[before], _unfiltered[unit]);
                // Chroma edges lie 8 chroma samples apart.
                if (Planes.Length == 1 || ((vertical ? ux : uy) & 3) != 0) continue;
                FilterChroma(1, ux << 1, uy << 1, vertical, ChromaQpOf(qp + _pps.CbQpOffset), slice, _unfiltered[before], _unfiltered[unit]);
                FilterChroma(2, ux << 1, uy << 1, vertical, ChromaQpOf(qp + _pps.CrQpOffset), slice, _unfiltered[before], _unfiltered[unit]);
            }
    }

    private static int Tc(int qp, Slice slice, int depth) => TcTable[Math.Clamp(qp + 2 + slice.TcOffset, 0, 53)] << (depth - 8);

    private void FilterLuma(int x, int y, bool vertical, int qp, Slice slice, bool keepP, bool keepQ)
    {
        var s = Planes[0].Samples;
        int across = vertical ? 1 : Planes[0].Width, along = vertical ? Planes[0].Width : 1;
        var depth = _sps.BitDepthLuma;
        var beta = BetaTable[Math.Clamp(qp + slice.BetaOffset, 0, 51)] << (depth - 8);
        var tc = Tc(qp, slice, depth);
        var q = y * Planes[0].Width + x;
        int Bend(int at, int step) => Math.Abs(s[at + 2 * step] - 2 * s[at + step] + s[at]);
        var last = q + 3 * along;
        int dp0 = Bend(q - across, -across), dq0 = Bend(q, across), dp3 = Bend(last - across, -across), dq3 = Bend(last, across);
        if (dp0 + dq0 + dp3 + dq3 >= beta) return;

        bool IsFlat(int at, int bend) => 2 * bend < beta >> 2
            && Math.Abs(s[at - 4 * across] - s[at - across]) + Math.Abs(s[at] - s[at + 3 * across]) < beta >> 3
            && Math.Abs(s[at - across] - s[at]) < (5 * tc + 1) >> 1;
        var max = (1 << depth) - 1;
        if (IsFlat(q, dp0 + dq0) && IsFlat(last, dp3 + dq3))
        {
            for (var i = 0; i < 4; i++, q += along)
            {
                int p0 = s[q - across], p1 = s[q - 2 * across], p2 = s[q - 3 * across], p3 = s[q - 4 * across];
                int q0 = s[q], q1 = s[q + across], q2 = s[q + 2 * across], q3 = s[q + 3 * across];
                int Near(int value, int old) => Math.Clamp(value, old - 2 * tc, old + 2 * tc);
                if (!keepP)
                {
                    s[q - across] = (ushort)Near((p2 + 2 * p1 + 2 * p0 + 2 * q0 + q1 + 4) >> 3, p0);
                    s[q - 2 * across] = (ushort)Near((p2 + p1 + p0 + q0 + 2) >> 2, p1);
                    s[q - 3 * across] = (ushort)Near((2 * p3 + 3 * p2 + p1 + p0 + q0 + 4) >> 3, p2);
                }
                if (!keepQ)
                {
                    s[q] = (ushort)Near((p1 + 2 * p0 + 2 * q0 + 2 * q1 + q2 + 4) >> 3, q0);
                    s[q + across] = (ushort)Near((p0 + q0 + q1 + q2 + 2) >> 2, q1);
                    s[q + 2 * across] = (ushort)Near((p0 + q0 + q1 + 3 * q2 + 2 * q3 + 4) >> 3, q2);
                }
            }
            return;
        }
        var side = (beta + (beta >> 1)) >> 3;
        bool changeP1 = dp0 + dp3 < side, changeQ1 = dq0 + dq3 < side;
        for (var i = 0; i < 4; i++, q += along)
        {
            int p0 = s[q - across], p1 = s[q - 2 * across], p2 = s[q - 3 * across];
            int q0 = s[q], q1 = s[q + across], q2 = s[q + 2 * across];
            var delta = (9 * (q0 - p0) - 3 * (q1 - p1) + 8) >> 4;
            if (Math.Abs(delta) >= tc * 10) continue;
            delta = Math.Clamp(delta, -tc, tc);
            if (!keepP)
            {
                s[q - across] = (ushort)Math.Clamp(p0 + delta, 0, max);
                if (changeP1) s[q - 2 * across] = (ushort)Math.Clamp(p1 + Math.Clamp((((p2 + p0 + 1) >> 1) - p1 + delta) >> 1, -(tc >> 1), tc >> 1), 0, max);
            }
            if (!keepQ)
            {
                s[q] = (ushort)Math.Clamp(q0 - delta, 0, max);
                if (changeQ1) s[q + across] = (ushort)Math.Clamp(q1 + Math.Clamp((((q2 + q0 + 1) >> 1) - q1 - delta) >> 1, -(tc >> 1), tc >> 1), 0, max);
            }
        }
    }

    private void FilterChroma(int component, int x, int y, bool vertical, int qp, Slice slice, bool keepP, bool keepQ)
    {
        var plane = Planes[component];
        var s = plane.Samples;
        int across = vertical ? 1 : plane.Width, along = vertical ? plane.Width : 1;
        var tc = Tc(qp, slice, _sps.BitDepthChroma);
        var max = (1 << _sps.BitDepthChroma) - 1;
        var q = y * plane.Width + x;
        for (var i = 0; i < 2; i++, q += along)
        {
            int p0 = s[q - across], q0 = s[q];
            var delta = Math.Clamp((((q0 - p0) << 2) + s[q - 2 * across] - s[q + across] + 4) >> 3, -tc, tc);
            if (!keepP) s[q - across] = (ushort)Math.Clamp(p0 + delta, 0, max);
            if (!keepQ) s[q] = (ushort)Math.Clamp(q0 - delta, 0, max);
        }
    }

    private void ApplySao()
    {
        if (!_sps.Sao) return;
        for (var c = 0; c < Planes.Length; c++)
        {
            if (!_sao[c].Any(s => s.Type != 0)) continue;
            var before = (ushort[])Planes[c].Samples.Clone();
            for (var ctb = 0; ctb < _sao[c].Length; ctb++)
                if (_sao[c][ctb].Type != 0) ApplySao(c, ctb, before);
        }
    }

    private void ApplySao(int component, int ctb, ushort[] before)
    {
        var plane = Planes[component];
        var sao = _sao[component][ctb];
        var sub = component == 0 ? 0 : 1;
        var depth = component == 0 ? _sps.BitDepthLuma : _sps.BitDepthChroma;
        var max = (1 << depth) - 1;
        var size = _ctbSize >> sub;
        int left = ctb % _widthInCtbs * size, top = ctb / _widthInCtbs * size;
        int right = Math.Min(left + size, plane.Width), bottom = Math.Min(top + size, plane.Height);
        var unitShift = 2 - sub;
        bool IsKept(int x, int y) => _unfiltered[(y >> unitShift) * _unitStride + (x >> unitShift)];

        if (sao.Type == 1)
        {
            Span<short> bands = stackalloc short[32];
            bands.Clear();
            bands[sao.Band] = sao.Offset1;
            bands[(sao.Band + 1) & 31] = sao.Offset2;
            bands[(sao.Band + 2) & 31] = sao.Offset3;
            bands[(sao.Band + 3) & 31] = sao.Offset4;
            for (var y = top; y < bottom; y++)
                for (var x = left; x < right; x++)
                {
                    var at = y * plane.Width + x;
                    if (!IsKept(x, y)) plane.Samples[at] = (ushort)Math.Clamp(before[at] + bands[before[at] >> (depth - 5)], 0, max);
                }
            return;
        }

        var (dx, dy) = sao.Class switch { 0 => (1, 0), 1 => (0, 1), 2 => (1, 1), _ => (-1, 1) };
        var step = dy * plane.Width + dx;
        // Valley, lower corner, flat, upper corner, peak.
        Span<int> offsets = [sao.Offset1, sao.Offset2, 0, sao.Offset3, sao.Offset4];
        for (var y = top; y < bottom; y++)
            for (var x = left; x < right; x++)
            {
                int ax = x - dx, ay = y - dy, bx = x + dx, by = y + dy;
                if (ax < 0 || ay < 0 || bx < 0 || ax >= plane.Width || bx >= plane.Width || by >= plane.Height) continue;
                if ((x == left || x == right - 1 || y == top || y == bottom - 1)
                    && (!MayUse(ctb, ay / size * _widthInCtbs + ax / size) || !MayUse(ctb, by / size * _widthInCtbs + bx / size))) continue;
                if (IsKept(x, y)) continue;
                var at = y * plane.Width + x;
                int value = before[at];
                var shape = 2 + Math.Sign(value - before[at - step]) + Math.Sign(value - before[at + step]);
                plane.Samples[at] = (ushort)Math.Clamp(value + offsets[shape], 0, max);
            }
    }

    /// <summary>Whether a filter may look from one block at a sample of another one.</summary>
    private bool MayUse(int ctb, int other)
    {
        if (_tileOf[other] != _tileOf[ctb] && !_pps.FilterAcrossTiles) return false;
        if (_sliceOf[other] == _sliceOf[ctb]) return true;
        // The slice that comes later decides.
        return _sliceOf[_toTile[other] > _toTile[ctb] ? other : ctb]!.FilterAcross;
    }
}
