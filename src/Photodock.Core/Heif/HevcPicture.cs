namespace Photodock.Core.Heif;

/// <summary>One colour plane. Samples have the bit depth of the stream.</summary>
internal sealed class Plane(int width, int height)
{
    public readonly int Width = width, Height = height;
    public readonly ushort[] Samples = new ushort[width * height];
}

/// <summary>Values of a slice that are needed after its blocks were read.</summary>
internal sealed class Slice
{
    public int Address, Qp, CbQpOffset, CrQpOffset, BetaOffset, TcOffset;
    public bool SaoLuma, SaoChroma, DeblockingOff, FilterAcross;
}

/// <summary>Sample adaptive offset of one block; index 0 is luma.</summary>
internal struct SaoParameters
{
    public byte Type, Class, Band;
    public short Offset1, Offset2, Offset3, Offset4;
}

/// <summary>
/// Decodes one still picture in HEVC (H.265), the format of HEIC photos: only blocks predicted from the same picture,
/// colour format 4:2:0 or grey. Throws <see cref="NotSupportedException"/> for everything that no test compares with another decoder, and <see cref="InvalidDataException"/>
/// for damaged data; it never returns a picture with missing blocks.
/// </summary>
internal sealed partial class HevcPicture
{
    private readonly SequenceParameters _sps;
    private readonly PictureParameters _pps;
    private readonly int _ctbLog2, _ctbSize, _widthInCtbs, _heightInCtbs, _unitStride, _unitRows;
    private readonly ScalingLists? _lists;

    // Block order: tiles one after the other, rows inside each tile.
    private readonly int[] _toRaster, _toTile, _tileOf;
    private readonly bool[] _tileColumnStart;

    // One entry for each block of 4 x 4 samples.
    private readonly ushort[] _region;
    private readonly byte[] _depth, _mode, _edges;
    private readonly sbyte[] _qp;
    private readonly bool[] _unfiltered;

    private readonly Slice?[] _sliceOf;
    private readonly SaoParameters[][] _sao;
    private int _decoded;

    public Plane[] Planes { get; }
    public SequenceParameters Sequence => _sps;

    private HevcPicture(SequenceParameters sps, PictureParameters pps)
    {
        _sps = sps;
        _pps = pps;
        _ctbLog2 = sps.CtbLog2;
        _ctbSize = 1 << _ctbLog2;
        _widthInCtbs = sps.WidthInCtbs;
        _heightInCtbs = sps.HeightInCtbs;
        _unitStride = _widthInCtbs << (_ctbLog2 - 2);
        _unitRows = _heightInCtbs << (_ctbLog2 - 2);
        _lists = sps.Lists;
        var units = _unitStride * _unitRows;
        _region = new ushort[units];
        _depth = new byte[units];
        _mode = new byte[units];
        _edges = new byte[units];
        _qp = new sbyte[units];
        _unfiltered = new bool[units];
        var ctbs = _widthInCtbs * _heightInCtbs;
        _sliceOf = new Slice?[ctbs];
        Planes = new Plane[sps.ChromaFormat == 0 ? 1 : 3];
        _sao = new SaoParameters[Planes.Length][];
        for (var c = 0; c < Planes.Length; c++)
        {
            Planes[c] = c == 0 ? new Plane(sps.Width, sps.Height) : new Plane(sps.Width / 2, sps.Height / 2);
            _sao[c] = new SaoParameters[ctbs];
        }

        _toRaster = new int[ctbs];
        _toTile = new int[ctbs];
        _tileOf = new int[ctbs];
        _tileColumnStart = new bool[_widthInCtbs];
        var columns = pps.ColumnStarts(_widthInCtbs);
        var rows = pps.RowStarts(_heightInCtbs);
        for (var i = 0; i < columns.Length - 1; i++) _tileColumnStart[columns[i]] = true;
        var next = 0;
        for (var row = 0; row < rows.Length - 1; row++)
            for (var column = 0; column < columns.Length - 1; column++)
                for (var y = rows[row]; y < rows[row + 1]; y++)
                    for (var x = columns[column]; x < columns[column + 1]; x++)
                    {
                        var raster = y * _widthInCtbs + x;
                        _toRaster[next] = raster;
                        _toTile[raster] = next++;
                        _tileOf[raster] = row * (columns.Length - 1) + column;
                    }
    }

    /// <param name="units">The network abstraction layer units of the picture, parameter sets first.</param>
    /// <param name="maxPixels">Larger pictures are refused before their memory is reserved.</param>
    public static HevcPicture Decode(IEnumerable<ReadOnlyMemory<byte>> units, long maxPixels = long.MaxValue)
    {
        var sequences = new Dictionary<int, SequenceParameters>();
        var pictures = new Dictionary<int, PictureParameters>();
        HevcPicture? picture = null;
        foreach (var raw in units)
        {
            if (raw.Length < 3) continue;
            var type = (raw.Span[0] >> 1) & 63;
            // Only the base layer; other layers hold for example a depth map.
            if (((raw.Span[0] & 1) << 5 | raw.Span[1] >> 3) != 0) continue;
            switch (type)
            {
                case 33:
                    var sps = SequenceParameters.Read(Unescape(raw.Span));
                    sequences[sps.Id] = sps;
                    break;
                case 34:
                    var pps = PictureParameters.Read(Unescape(raw.Span));
                    pictures[pps.Id] = pps;
                    break;
                case <= 21:
                    var data = Unescape(raw.Span);
                    var r = new BitReader(data);
                    r.Skip(16);
                    var first = r.Flag();
                    if (first && picture is not null) throw new NotSupportedException("More than one picture.");
                    if (type >= 16) r.Skip(1);
                    if (!pictures.TryGetValue(r.Unsigned(63), out var used) || !sequences.TryGetValue(used.SequenceId, out var sequence))
                        throw new InvalidDataException("Parameter set is missing.");
                    if ((long)sequence.Width * sequence.Height > maxPixels) throw new InvalidDataException("Picture size.");
                    if (first) picture = new HevcPicture(sequence, used);
                    if (picture is null || picture._pps != used) throw new InvalidDataException("Slice without start.");
                    picture.ReadSlice(r, data, type, first);
                    break;
            }
        }
        if (picture is null || picture._decoded != picture._toRaster.Length) throw new InvalidDataException("Picture is not complete.");
        picture.Deblock();
        picture.ApplySao();
        return picture;
    }

    private static byte[] Unescape(ReadOnlySpan<byte> unit)
    {
        var result = new byte[unit.Length];
        int length = 0, zeros = 0;
        foreach (var b in unit)
        {
            if (zeros >= 2 && b == 3)
            {
                zeros = 0;
                continue;
            }
            zeros = b == 0 ? zeros + 1 : 0;
            result[length++] = b;
        }
        Array.Resize(ref result, length);
        return result;
    }

    private Slice? _slice;
    private readonly byte[] _afterSecondBlock = new byte[Cabac.Count];

    private void ReadSlice(BitReader r, byte[] data, int type, bool first)
    {
        var address = 0;
        if (!first)
        {
            if (_pps.DependentSlices && r.Flag()) throw new NotSupportedException("Slice in parts.");
            address = (int)r.Bits(System.Numerics.BitOperations.Log2((uint)Math.Max(1, _toRaster.Length - 1)) + (_toRaster.Length > 1 ? 1 : 0));
        }
        if (address >= _toRaster.Length || _toTile[address] != _decoded) throw new InvalidDataException("Slice is missing.");
        _slice = ReadSliceHeader(r, type, address);
        if (_pps.Tiles || _pps.Wavefront)
        {
            // The start of each part follows from the end of the one before.
            var parts = r.Unsigned(_toRaster.Length);
            if (parts > 0)
            {
                var bits = r.Unsigned(31) + 1;
                for (var i = 0; i < parts; i++) r.Skip(bits);
            }
        }
        if (_pps.SliceExtension) r.Skip(8 * r.Unsigned(256));
        if (!r.Flag()) throw new InvalidDataException("Slice header.");
        ReadBlocks(data, r.BytePosition, address);
    }

    private Slice ReadSliceHeader(BitReader r, int type, int address)
    {
        r.Skip(_pps.ExtraSliceBits);
        if (r.Unsigned(2) != 2) throw new NotSupportedException("Picture with motion.");
        if (_pps.OutputFlag) r.Skip(1);
        if (type is not (19 or 20))
        {
            r.Skip(_sps.PocBits);
            var sets = _sps.RefSetSizes;
            if (!r.Flag()) SequenceParameters.SkipRefSet(r, sets.Length, sets, true);
            else if (sets.Length > 1) r.Skip(System.Numerics.BitOperations.Log2((uint)sets.Length - 1) + 1);
            if (_sps.LongTermRefs && ((_sps.LongTermCount > 0 && r.Unsigned() != 0) || r.Unsigned() != 0)) throw new NotSupportedException("Picture with motion.");
            if (_sps.TemporalMvp) r.Skip(1);
        }
        var s = new Slice { Address = address, BetaOffset = _pps.BetaOffset, TcOffset = _pps.TcOffset, DeblockingOff = _pps.DeblockingOff };
        if (_sps.Sao)
        {
            s.SaoLuma = r.Flag();
            if (_sps.ChromaFormat != 0) s.SaoChroma = r.Flag();
        }
        s.Qp = _pps.InitQp + r.Signed(-99, 99);
        if (s.Qp < -6 * (_sps.BitDepthLuma - 8) || s.Qp > 51) throw new InvalidDataException("Quality value.");
        if (_pps.SliceChromaQp)
        {
            s.CbQpOffset = r.Signed(-12, 12);
            s.CrQpOffset = r.Signed(-12, 12);
        }
        if (_pps.DeblockingOverride && r.Flag())
        {
            s.DeblockingOff = r.Flag();
            if (!s.DeblockingOff)
            {
                s.BetaOffset = 2 * r.Signed(-6, 6);
                s.TcOffset = 2 * r.Signed(-6, 6);
            }
        }
        s.FilterAcross = _pps.FilterAcrossSlices;
        if (s.FilterAcross && (s.SaoLuma || s.SaoChroma || !s.DeblockingOff)) s.FilterAcross = r.Flag();
        return s;
    }
}
