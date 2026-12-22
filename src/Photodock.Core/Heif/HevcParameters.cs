namespace Photodock.Core.Heif;

/// <summary>Sequence parameter set (H.265 clause 7.3.2.2), reduced to what a still picture needs.</summary>
internal sealed class SequenceParameters
{
    public int Id, ChromaFormat, Width, Height, BitDepthLuma, BitDepthChroma;
    public int CropLeft, CropRight, CropTop, CropBottom;
    public int PocBits, MinCbLog2, CtbLog2, MinTbLog2, MaxTbLog2, MaxTransformDepth;
    public bool ScalingLists, Sao, Pcm, LongTermRefs, TemporalMvp, StrongSmoothing;
    public int PcmMinLog2, PcmMaxLog2;
    public ScalingLists? Lists;
    public int[] RefSetSizes = [];
    public bool? FullRange;
    public int Primaries = 2, Transfer = 2, Matrix = 2, ChromaLocation;

    public int WidthInCtbs => (Width + (1 << CtbLog2) - 1) >> CtbLog2;
    public int HeightInCtbs => (Height + (1 << CtbLog2) - 1) >> CtbLog2;

    public static SequenceParameters Read(byte[] unit)
    {
        var r = new BitReader(unit);
        r.Skip(16 + 4);
        var subLayers = (int)r.Bits(3) + 1;
        r.Skip(1);
        SkipProfile(r, subLayers);
        var s = new SequenceParameters { Id = r.Unsigned(15), ChromaFormat = r.Unsigned(3) };
        if (s.ChromaFormat > 1) throw new NotSupportedException("Colour format.");
        s.Width = r.Unsigned(16384);
        s.Height = r.Unsigned(16384);
        if (r.Flag())
        {
            var unitSize = s.ChromaFormat == 1 ? 2 : 1;
            s.CropLeft = unitSize * r.Unsigned(8192);
            s.CropRight = unitSize * r.Unsigned(8192);
            s.CropTop = unitSize * r.Unsigned(8192);
            s.CropBottom = unitSize * r.Unsigned(8192);
        }
        s.BitDepthLuma = 8 + r.Unsigned(8);
        s.BitDepthChroma = 8 + r.Unsigned(8);
        if (s.BitDepthLuma > 12 || s.BitDepthChroma > 12) throw new NotSupportedException("Bit depth.");
        s.PocBits = 4 + r.Unsigned(12);
        for (var i = r.Flag() ? 0 : subLayers - 1; i < subLayers; i++)
        {
            r.Unsigned();
            r.Unsigned();
            r.Unsigned();
        }
        s.MinCbLog2 = 3 + r.Unsigned(3);
        s.CtbLog2 = s.MinCbLog2 + r.Unsigned(3);
        s.MinTbLog2 = 2 + r.Unsigned(3);
        s.MaxTbLog2 = s.MinTbLog2 + r.Unsigned(3);
        if (s.CtbLog2 is < 4 or > 6 || s.MinTbLog2 >= s.MinCbLog2 || s.MaxTbLog2 > Math.Min(s.CtbLog2, 5)) throw new InvalidDataException("Block sizes.");
        var minCb = (1 << s.MinCbLog2) - 1;
        if (s.Width == 0 || s.Height == 0 || (s.Width & minCb) != 0 || (s.Height & minCb) != 0
            || s.CropLeft + s.CropRight >= s.Width || s.CropTop + s.CropBottom >= s.Height) throw new InvalidDataException("Picture size.");
        r.Unsigned(4);
        s.MaxTransformDepth = r.Unsigned(4);
        s.ScalingLists = r.Flag();
        if (s.ScalingLists) s.Lists = r.Flag() ? ScalingListsReader(r) : new ScalingLists();
        r.Skip(1);
        s.Sao = r.Flag();
        s.Pcm = r.Flag();
        if (s.Pcm)
        {
            r.Skip(8);
            s.PcmMinLog2 = 3 + r.Unsigned(2);
            s.PcmMaxLog2 = s.PcmMinLog2 + r.Unsigned(2);
            r.Skip(1);
        }
        s.RefSetSizes = new int[r.Unsigned(64)];
        for (var i = 0; i < s.RefSetSizes.Length; i++) s.RefSetSizes[i] = SkipRefSet(r, i, s.RefSetSizes, false);
        s.LongTermRefs = r.Flag();
        if (s.LongTermRefs)
        {
            // A slice that names one of these is not a still picture, so only their number matters.
            var count = r.Unsigned(32);
            s.LongTermCount = count;
            for (var i = 0; i < count; i++) r.Skip(s.PocBits + 1);
        }
        s.TemporalMvp = r.Flag();
        s.StrongSmoothing = r.Flag();
        if (r.Flag()) s.ReadUsability(r, subLayers);
        if (r.Flag() && r.Bits(8) != 0) throw new NotSupportedException("Extended profile.");
        return s;
    }

    public int LongTermCount;

    private static ScalingLists ScalingListsReader(BitReader r) => new(r);

    private static void SkipProfile(BitReader r, int subLayers)
    {
        r.Skip(88 + 8);
        var present = new List<(bool Profile, bool Level)>();
        for (var i = 0; i < subLayers - 1; i++) present.Add((r.Flag(), r.Flag()));
        if (subLayers > 1) r.Skip(2 * (9 - subLayers));
        foreach (var (profile, level) in present) r.Skip((profile ? 88 : 0) + (level ? 8 : 0));
    }

    /// <summary>Reads a short-term reference picture set and returns its number of pictures.</summary>
    public static int SkipRefSet(BitReader r, int index, int[] sizes, bool inSlice)
    {
        if (index != 0 && r.Flag())
        {
            var delta = inSlice ? r.Unsigned(index - 1) + 1 : 1;
            r.Skip(1);
            r.Unsigned(32767);
            var kept = 0;
            for (var i = 0; i <= sizes[index - delta]; i++)
                if (r.Flag() || r.Flag()) kept++;
            return kept <= 16 ? kept : throw new InvalidDataException("Reference pictures.");
        }
        var count = r.Unsigned(16) + r.Unsigned(16);
        if (count > 16) throw new InvalidDataException("Reference pictures.");
        for (var i = 0; i < count; i++)
        {
            r.Unsigned(32767);
            r.Skip(1);
        }
        return count;
    }

    private void ReadUsability(BitReader r, int subLayers)
    {
        if (r.Flag() && r.Bits(8) == 255) r.Skip(32);
        if (r.Flag()) r.Skip(1);
        if (r.Flag())
        {
            r.Skip(3);
            FullRange = r.Flag();
            if (r.Flag())
            {
                Primaries = (int)r.Bits(8);
                Transfer = (int)r.Bits(8);
                Matrix = (int)r.Bits(8);
            }
        }
        if (r.Flag())
        {
            ChromaLocation = r.Unsigned(5);
            r.Unsigned(5);
        }
        r.Skip(3);
        if (r.Flag())
            for (var i = 0; i < 4; i++) r.Unsigned();
        if (r.Flag())
        {
            r.Skip(64);
            if (r.Flag()) r.Unsigned();
            if (r.Flag()) SkipDecoderModel(r, subLayers);
        }
        if (!r.Flag()) return;
        r.Skip(3);
        for (var i = 0; i < 5; i++) r.Unsigned();
    }

    private static void SkipDecoderModel(BitReader r, int subLayers)
    {
        var nal = r.Flag();
        var vcl = r.Flag();
        var subPicture = false;
        if (nal || vcl)
        {
            subPicture = r.Flag();
            if (subPicture) r.Skip(19);
            r.Skip(8);
            if (subPicture) r.Skip(4);
            r.Skip(15);
        }
        for (var i = 0; i < subLayers; i++)
        {
            var fixedGeneral = r.Flag();
            var fixedInSequence = fixedGeneral || r.Flag();
            var lowDelay = false;
            if (fixedInSequence) r.Unsigned();
            else lowDelay = r.Flag();
            var count = lowDelay ? 1 : r.Unsigned(31) + 1;
            for (var kind = 0; kind < (nal ? 1 : 0) + (vcl ? 1 : 0); kind++)
                for (var c = 0; c < count; c++)
                {
                    r.Unsigned();
                    r.Unsigned();
                    if (subPicture)
                    {
                        r.Unsigned();
                        r.Unsigned();
                    }
                    r.Skip(1);
                }
        }
    }
}

/// <summary>Picture parameter set (H.265 clause 7.3.2.3).</summary>
internal sealed class PictureParameters
{
    public int Id, SequenceId, ExtraSliceBits, InitQp, QpDeltaDepth, CbQpOffset, CrQpOffset, BetaOffset, TcOffset;
    public bool DependentSlices, OutputFlag, SignHiding, TransformSkip, QpDelta, SliceChromaQp, TransquantBypass, Tiles, Wavefront,
        FilterAcrossTiles = true, FilterAcrossSlices, DeblockingOverride, DeblockingOff, SliceExtension;

    private int _columns = 1, _rows = 1;
    private int[]? _columnWidths, _rowHeights;

    public static PictureParameters Read(byte[] unit)
    {
        var r = new BitReader(unit);
        r.Skip(16);
        var p = new PictureParameters
        {
            Id = r.Unsigned(63), SequenceId = r.Unsigned(15), DependentSlices = r.Flag(), OutputFlag = r.Flag(), ExtraSliceBits = (int)r.Bits(3), SignHiding = r.Flag(),
        };
        r.Skip(1);
        r.Unsigned(14);
        r.Unsigned(14);
        p.InitQp = 26 + r.Signed(-74, 25);
        r.Skip(1);
        p.TransformSkip = r.Flag();
        p.QpDelta = r.Flag();
        if (p.QpDelta) p.QpDeltaDepth = r.Unsigned(3);
        p.CbQpOffset = r.Signed(-12, 12);
        p.CrQpOffset = r.Signed(-12, 12);
        p.SliceChromaQp = r.Flag();
        r.Skip(2);
        p.TransquantBypass = r.Flag();
        p.Tiles = r.Flag();
        p.Wavefront = r.Flag();
        if (p.Tiles)
        {
            p._columns = r.Unsigned(1023) + 1;
            p._rows = r.Unsigned(1023) + 1;
            if (!r.Flag())
            {
                p._columnWidths = new int[p._columns - 1];
                p._rowHeights = new int[p._rows - 1];
                for (var i = 0; i < p._columnWidths.Length; i++) p._columnWidths[i] = r.Unsigned(1023) + 1;
                for (var i = 0; i < p._rowHeights.Length; i++) p._rowHeights[i] = r.Unsigned(1023) + 1;
            }
            p.FilterAcrossTiles = r.Flag();
        }
        p.FilterAcrossSlices = r.Flag();
        if (r.Flag())
        {
            p.DeblockingOverride = r.Flag();
            p.DeblockingOff = r.Flag();
            if (!p.DeblockingOff)
            {
                p.BetaOffset = 2 * r.Signed(-6, 6);
                p.TcOffset = 2 * r.Signed(-6, 6);
            }
        }
        if (r.Flag()) throw new NotSupportedException("Scaling lists of a single picture.");
        r.Skip(1);
        r.Unsigned(4);
        p.SliceExtension = r.Flag();
        if (r.Flag() && r.Bits(8) != 0) throw new NotSupportedException("Extended profile.");
        return p;
    }

    /// <summary>First block column of each tile and the end of the last one.</summary>
    public int[] ColumnStarts(int width) => Starts(_columns, _columnWidths, width);
    public int[] RowStarts(int height) => Starts(_rows, _rowHeights, height);

    private static int[] Starts(int count, int[]? sizes, int total)
    {
        if (count > total) throw new InvalidDataException("Tiles.");
        var starts = new int[count + 1];
        for (var i = 1; i < count; i++) starts[i] = sizes is null ? i * total / count : starts[i - 1] + sizes[i - 1];
        starts[count] = total;
        return starts[count - 1] < total ? starts : throw new InvalidDataException("Tiles.");
    }
}

/// <summary>Quantisation matrices (H.265 clause 7.3.4), expanded for the block sizes 4 to 32. Only the ones for pictures without motion are kept.</summary>
internal sealed class ScalingLists
{
    private static readonly byte[] DefaultIntra =
    [
        16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 17, 16, 17, 16, 17, 18, 17, 18, 18, 17, 18, 21, 19, 20, 21, 20, 19, 21, 24, 22, 22, 24,
        24, 22, 22, 24, 25, 25, 27, 30, 27, 25, 25, 29, 31, 35, 35, 31, 29, 36, 41, 44, 41, 36, 47, 54, 54, 47, 65, 70, 65, 88, 88, 115,
    ];

    private static readonly byte[] DefaultInter =
    [
        16, 16, 16, 16, 16, 16, 16, 16, 16, 16, 17, 17, 17, 17, 17, 18, 18, 18, 18, 18, 18, 20, 20, 20, 20, 20, 20, 20, 24, 24, 24, 24,
        24, 24, 24, 24, 25, 25, 25, 25, 25, 25, 25, 28, 28, 28, 28, 28, 28, 33, 33, 33, 33, 33, 41, 41, 41, 41, 54, 54, 54, 71, 71, 91,
    ];

    private readonly byte[][][] _lists = new byte[4][][];
    private readonly byte[][] _dc = new byte[4][];
    private readonly byte[][][] _factors = new byte[4][][];

    public ScalingLists()
    {
        for (var size = 0; size < 4; size++)
        {
            _lists[size] = new byte[6][];
            _dc[size] = [16, 16, 16, 16, 16, 16];
            for (var matrix = 0; matrix < 6; matrix++) _lists[size][matrix] = Default(size, matrix);
        }
        Expand();
    }

    public ScalingLists(BitReader r) : this()
    {
        for (var size = 0; size < 4; size++)
            for (var matrix = 0; matrix < 6; matrix += size == 3 ? 3 : 1)
            {
                if (!r.Flag()) throw new NotSupportedException("Copied scaling list.");
                var list = new byte[size == 0 ? 16 : 64];
                var next = 8;
                if (size > 1)
                {
                    next = r.Signed(-7, 247) + 8;
                    _dc[size][matrix] = (byte)next;
                }
                for (var i = 0; i < list.Length; i++) list[i] = (byte)(next = (next + r.Signed(-128, 127) + 256) & 255);
                _lists[size][matrix] = list;
            }
        Expand();
    }

    /// <summary>Factors of a block in rows; <paramref name="component"/> 0 is luma.</summary>
    public byte[] For(int log2Size, int component) => _factors[log2Size - 2][component];

    private static byte[] Default(int size, int matrix)
    {
        if (size != 0) return matrix < 3 ? DefaultIntra : DefaultInter;
        var flat = new byte[16];
        Array.Fill(flat, (byte)16);
        return flat;
    }

    private void Expand()
    {
        for (var size = 0; size < 4; size++)
        {
            _factors[size] = new byte[3][];
            var n = 4 << size;
            var listLog2 = size == 0 ? 2 : 3;
            var scan = Scans.Diagonal(listLog2);
            for (var component = 0; component < 3; component++)
            {
                var list = _lists[size][component];
                var small = new byte[list.Length];
                for (var i = 0; i < list.Length; i++) small[(scan[i].Y << listLog2) + scan[i].X] = list[i];
                var block = new byte[n * n];
                var shift = size + 2 - listLog2;
                for (var y = 0; y < n; y++)
                    for (var x = 0; x < n; x++) block[y * n + x] = small[((y >> shift) << listLog2) + (x >> shift)];
                if (size > 1) block[0] = _dc[size][component];
                _factors[size][component] = block;
            }
        }
    }
}

/// <summary>The orders in which coefficients are stored (H.265 clause 6.5).</summary>
internal static class Scans
{
    private static readonly (byte X, byte Y)[][][] All =
    [
        [.. Enumerable.Range(0, 4).Select(Diagonal)],
        [.. Enumerable.Range(0, 4).Select(Horizontal)],
        [.. Enumerable.Range(0, 4).Select(l => Horizontal(l).Select(p => (p.Y, p.X)).ToArray())],
    ];

    /// <param name="kind">0 diagonal, 1 horizontal, 2 vertical.</param>
    public static (byte X, byte Y)[] Get(int kind, int log2Size) => All[kind][log2Size];

    public static (byte X, byte Y)[] Diagonal(int log2Size)
    {
        var n = 1 << log2Size;
        var order = new List<(byte, byte)>();
        for (var sum = 0; sum < 2 * n - 1; sum++)
            for (var x = Math.Max(0, sum - n + 1); x <= Math.Min(sum, n - 1); x++) order.Add(((byte)x, (byte)(sum - x)));
        return [.. order];
    }

    private static (byte X, byte Y)[] Horizontal(int log2Size)
    {
        var n = 1 << log2Size;
        return [.. Enumerable.Range(0, n * n).Select(i => ((byte)(i % n), (byte)(i / n)))];
    }
}
