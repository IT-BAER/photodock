namespace Photodock.Core.Heif;

// Reads the coding tree of each block and rebuilds its samples.
internal sealed partial class HevcPicture
{
    private const byte LeftEdge = 1, TopEdge = 2;
    private const int PlanarMode = 0, DcMode = 1, HorizontalMode = 10, VerticalMode = 26;

    private Cabac _cabac = null!;

    // Blocks with the same number may use each other for prediction: same slice and same tile.
    private int _currentRegion;

    private int _qpY, _lastQpY, _groupQpY, _qpDelta;
    private bool _qpDeltaRead, _bypassTransform;
    private int _chromaMode;

    private bool IsAvailable(int x, int y) =>
        x >= 0 && y >= 0 && x < _sps.Width && y < _sps.Height && _region[(y >> 2) * _unitStride + (x >> 2)] == _currentRegion;

    private void ReadBlocks(byte[] data, int position, int address)
    {
        _cabac = new Cabac(data);
        _cabac.Start(position);
        for (var index = _toTile[address]; ; index++)
        {
            if (index >= _toRaster.Length) throw new InvalidDataException("Too many blocks.");
            var raster = _toRaster[index];
            int column = raster % _widthInCtbs, row = raster / _widthInCtbs;
            var start = raster == address;
            var tileStart = index == 0 || _tileOf[raster] != _tileOf[_toRaster[index - 1]];
            var rowStart = _pps.Wavefront && _tileColumnStart[column];
            if (tileStart || start)
            {
                if (++_currentRegion > ushort.MaxValue) throw new NotSupportedException("Too many slices.");
            }
            if (start || tileStart || rowStart)
            {
                if (tileStart) _cabac.InitContexts(_slice!.Qp);
                else if (rowStart)
                {
                    if (IsAvailable((column + 1) << _ctbLog2, (row - 1) << _ctbLog2)) _cabac.LoadContexts(_afterSecondBlock);
                    else _cabac.InitContexts(_slice!.Qp);
                }
                else _cabac.InitContexts(_slice!.Qp);
                _lastQpY = _slice!.Qp;
            }
            _sliceOf[raster] = _slice;
            if (_slice!.SaoLuma || _slice.SaoChroma) ReadSao(raster, column, row);
            ReadCodingTree(column << _ctbLog2, row << _ctbLog2, _ctbLog2, 0);
            if (_cabac.Overrun) throw new InvalidDataException("Data ends early.");
            _decoded++;

            var end = _cabac.Terminate();
            // Second block of a row, where the row below starts.
            if (_pps.Wavefront && (_tileColumnStart[column] ? column + 1 == _widthInCtbs || _tileColumnStart[column + 1] : _tileColumnStart[column - 1]))
                _cabac.SaveContexts(_afterSecondBlock);
            if (end) return;
            if (index + 1 >= _toRaster.Length) continue;
            var following = _toRaster[index + 1];
            if ((_pps.Tiles && _tileOf[following] != _tileOf[raster]) || (_pps.Wavefront && _tileColumnStart[following % _widthInCtbs]))
            {
                if (!_cabac.Terminate()) throw new InvalidDataException("Part does not end.");
                _cabac.Start(_cabac.EndPosition);
            }
        }
    }

    private void ReadSao(int raster, int column, int row)
    {
        bool MayMerge(int other) => _sliceOf[other] == _slice && _tileOf[other] == _tileOf[raster];
        var source = -1;
        if (column > 0 && MayMerge(raster - 1) && _cabac.Bin(Cabac.SaoMerge) != 0) source = raster - 1;
        else if (row > 0 && MayMerge(raster - _widthInCtbs) && _cabac.Bin(Cabac.SaoMerge) != 0) source = raster - _widthInCtbs;
        Span<int> offsets = stackalloc int[4];
        for (var c = 0; c < Planes.Length; c++)
        {
            if (!(c == 0 ? _slice!.SaoLuma : _slice!.SaoChroma)) continue;
            ref var sao = ref _sao[c][raster];
            if (source >= 0)
            {
                sao = _sao[c][source];
                continue;
            }
            if (c == 2) (sao.Type, sao.Class) = (_sao[1][raster].Type, _sao[1][raster].Class);
            else sao.Type = (byte)(_cabac.Bin(Cabac.SaoType) == 0 ? 0 : 1 + _cabac.Bypass());
            if (sao.Type == 0) continue;
            var depth = c == 0 ? _sps.BitDepthLuma : _sps.BitDepthChroma;
            var max = (1 << (Math.Min(depth, 10) - 5)) - 1;
            offsets.Clear();
            foreach (ref var offset in offsets)
                while (offset < max && _cabac.Bypass() != 0) offset++;
            if (sao.Type == 1)
            {
                foreach (ref var offset in offsets)
                    if (offset != 0 && _cabac.Bypass() != 0) offset = -offset;
                sao.Band = (byte)_cabac.Bypass(5);
            }
            else
            {
                offsets[2] = -offsets[2];
                offsets[3] = -offsets[3];
                if (c < 2) sao.Class = (byte)_cabac.Bypass(2);
            }
            (sao.Offset1, sao.Offset2, sao.Offset3, sao.Offset4) = ((short)offsets[0], (short)offsets[1], (short)offsets[2], (short)offsets[3]);
        }
    }

    private void ReadCodingTree(int x, int y, int log2Size, int depth)
    {
        var size = 1 << log2Size;
        bool split;
        if (x + size <= _sps.Width && y + size <= _sps.Height && log2Size > _sps.MinCbLog2)
        {
            var context = Cabac.SplitCu;
            if (IsAvailable(x - 1, y) && _depth[(y >> 2) * _unitStride + ((x - 1) >> 2)] > depth) context++;
            if (IsAvailable(x, y - 1) && _depth[((y - 1) >> 2) * _unitStride + (x >> 2)] > depth) context++;
            split = _cabac.Bin(context) != 0;
        }
        else split = log2Size > _sps.MinCbLog2;

        if (_pps.QpDelta && log2Size >= _ctbLog2 - _pps.QpDeltaDepth)
        {
            _qpDeltaRead = false;
            _qpDelta = 0;
        }
        if (log2Size >= _ctbLog2 - _pps.QpDeltaDepth) _groupQpY = PredictQp(x, y);

        if (!split)
        {
            ReadCodingUnit(x, y, log2Size, depth);
            return;
        }
        var half = size >> 1;
        ReadCodingTree(x, y, log2Size - 1, depth + 1);
        if (x + half < _sps.Width) ReadCodingTree(x + half, y, log2Size - 1, depth + 1);
        if (y + half < _sps.Height) ReadCodingTree(x, y + half, log2Size - 1, depth + 1);
        if (x + half < _sps.Width && y + half < _sps.Height) ReadCodingTree(x + half, y + half, log2Size - 1, depth + 1);
    }

    /// <summary>Quality value expected for a quantisation group, from its neighbours in the same block.</summary>
    private int PredictQp(int x, int y)
    {
        var inBlock = _ctbSize - 1;
        var left = (x & inBlock) != 0 && IsAvailable(x - 1, y) ? _qp[(y >> 2) * _unitStride + ((x - 1) >> 2)] : _lastQpY;
        var above = (y & inBlock) != 0 && IsAvailable(x, y - 1) ? _qp[((y - 1) >> 2) * _unitStride + (x >> 2)] : _lastQpY;
        return (left + above + 1) >> 1;
    }

    private void UpdateQp()
    {
        var offset = 6 * (_sps.BitDepthLuma - 8);
        _qpY = (_groupQpY + _qpDelta + 52 + 2 * offset) % (52 + offset) - offset;
    }

    private void Fill<T>(T[] map, int x, int y, int size, T value)
    {
        var units = Math.Max(1, size >> 2);
        for (var row = y >> 2; row < (y >> 2) + units; row++) map.AsSpan(row * _unitStride + (x >> 2), units).Fill(value);
    }

    private void ReadCodingUnit(int x, int y, int log2Size, int depth)
    {
        var size = 1 << log2Size;
        _bypassTransform = _pps.TransquantBypass && _cabac.Bin(Cabac.TransquantBypass) != 0;
        UpdateQp();
        var inFour = log2Size == _sps.MinCbLog2 && _cabac.Bin(Cabac.PartMode) == 0;
        if (!inFour && _sps.Pcm && log2Size >= _sps.PcmMinLog2 && log2Size <= _sps.PcmMaxLog2 && _cabac.Terminate())
            throw new NotSupportedException("Raw block.");
        var parts = inFour ? 4 : 1;
        var partSize = inFour ? size >> 1 : size;
        Span<bool> expected = stackalloc bool[parts];
        foreach (ref var e in expected) e = _cabac.Bin(Cabac.PrevIntraLuma) != 0;
        var firstMode = 0;
        for (var i = 0; i < parts; i++)
        {
            int px = x + (i & 1) * partSize, py = y + (i >> 1) * partSize;
            var mode = ReadLumaMode(px, py, x, y, expected[i]);
            Fill(_mode, px, py, partSize, (byte)mode);
            if (i == 0) firstMode = mode;
        }
        if (Planes.Length > 1)
        {
            var chroma = _cabac.Bin(Cabac.IntraChroma) == 0 ? 4 : _cabac.Bypass(2);
            _chromaMode = chroma switch { 0 => PlanarMode, 1 => VerticalMode, 2 => HorizontalMode, 3 => DcMode, _ => firstMode };
            if (chroma < 4 && _chromaMode == firstMode) _chromaMode = 34;
        }
        ReadTransformTree(x, y, x, y, log2Size, 0, _sps.MaxTransformDepth + (inFour ? 1 : 0), inFour, false, false);
        if (_bypassTransform) Fill(_unfiltered, x, y, size, true);
        Fill(_depth, x, y, size, (byte)depth);
        Fill(_qp, x, y, size, (sbyte)_qpY);
        _lastQpY = _qpY;
    }

    /// <summary>The samples of this area are complete, and it has a filter edge at its left and at its top.</summary>
    private void Finish(int x, int y, int size)
    {
        Fill(_region, x, y, size, (ushort)_currentRegion);
        int left = x >> 2, top = y >> 2, units = size >> 2;
        for (var i = 0; i < units; i++)
        {
            _edges[(top + i) * _unitStride + left] |= LeftEdge;
            _edges[top * _unitStride + left + i] |= TopEdge;
        }
    }

    private int ReadLumaMode(int x, int y, int unitX, int unitY, bool expected)
    {
        // The other quarters of the same unit are not marked as available yet, but their mode is known.
        int Neighbour(int nx, int ny, bool inUnit) => inUnit || IsAvailable(nx, ny) ? _mode[(ny >> 2) * _unitStride + (nx >> 2)] : DcMode;
        var a = Neighbour(x - 1, y, x > unitX);
        var b = y > unitY || (y & (_ctbSize - 1)) != 0 ? Neighbour(x, y - 1, y > unitY) : DcMode;
        int c0, c1, c2;
        if (a != b)
        {
            (c0, c1) = (a, b);
            c2 = a != PlanarMode && b != PlanarMode ? PlanarMode : a != DcMode && b != DcMode ? DcMode : VerticalMode;
        }
        else if (a < 2) (c0, c1, c2) = (PlanarMode, DcMode, VerticalMode);
        else (c0, c1, c2) = (a, 2 + (a + 29) % 32, 2 + (a - 2 + 1) % 32);

        if (expected) return _cabac.Bypass() == 0 ? c0 : _cabac.Bypass() == 0 ? c1 : c2;
        var mode = _cabac.Bypass(5);
        if (c0 > c1) (c0, c1) = (c1, c0);
        if (c0 > c2) (c0, c2) = (c2, c0);
        if (c1 > c2) (c1, c2) = (c2, c1);
        if (mode >= c0) mode++;
        if (mode >= c1) mode++;
        if (mode >= c2) mode++;
        return mode;
    }

    private void ReadTransformTree(int x, int y, int baseX, int baseY, int log2Size, int depth, int maxDepth, bool inFour, bool parentCb, bool parentCr)
    {
        var split = log2Size <= _sps.MaxTbLog2 && log2Size > _sps.MinTbLog2 && depth < maxDepth && !(inFour && depth == 0)
            ? _cabac.Bin(Cabac.SplitTransform + 5 - log2Size) != 0
            : log2Size > _sps.MaxTbLog2 || (inFour && depth == 0);
        bool cb = false, cr = false;
        if (Planes.Length > 1)
        {
            if (log2Size > 2)
            {
                cb = (depth == 0 || parentCb) && _cabac.Bin(Cabac.CbfChroma + depth) != 0;
                cr = (depth == 0 || parentCr) && _cabac.Bin(Cabac.CbfChroma + depth) != 0;
            }
            else (cb, cr) = (parentCb, parentCr);
        }
        if (split)
        {
            var half = 1 << (log2Size - 1);
            for (var i = 0; i < 4; i++)
                ReadTransformTree(x + (i & 1) * half, y + (i >> 1) * half, x, y, log2Size - 1, depth + 1, maxDepth, inFour, cb, cr);
            return;
        }
        var luma = _cabac.Bin(Cabac.CbfLuma + (depth == 0 ? 1 : 0)) != 0;
        if ((luma || cb || cr) && _pps.QpDelta && !_qpDeltaRead) ReadQpDelta();

        Rebuild(0, x, y, log2Size, _mode[(y >> 2) * _unitStride + (x >> 2)], luma);
        Finish(x, y, 1 << log2Size);
        if (Planes.Length == 1) return;
        if (log2Size > 2)
        {
            Rebuild(1, x >> 1, y >> 1, log2Size - 1, _chromaMode, cb);
            Rebuild(2, x >> 1, y >> 1, log2Size - 1, _chromaMode, cr);
        }
        else if (x != baseX && y != baseY)
        {
            // Four luma blocks of 4 x 4 share one chroma block, which comes after the last of them.
            Rebuild(1, baseX >> 1, baseY >> 1, 2, _chromaMode, cb);
            Rebuild(2, baseX >> 1, baseY >> 1, 2, _chromaMode, cr);
        }
    }

    private void ReadQpDelta()
    {
        var value = 0;
        while (value < 5 && _cabac.Bin(Cabac.QpDelta + (value == 0 ? 0 : 1)) != 0) value++;
        if (value == 5)
        {
            var bits = 0;
            while (_cabac.Bypass() != 0)
            {
                value += 1 << bits;
                if (++bits > 7) throw new InvalidDataException("Quality value.");
            }
            value += _cabac.Bypass(bits);
        }
        if (value != 0 && _cabac.Bypass() != 0) value = -value;
        var half = 3 * (_sps.BitDepthLuma - 8);
        if (value < -(26 + half) || value > 25 + half) throw new InvalidDataException("Quality value.");
        _qpDelta = value;
        _qpDeltaRead = true;
        UpdateQp();
    }

    private void Rebuild(int component, int x, int y, int log2Size, int mode, bool coded)
    {
        Predict(component, x, y, log2Size, mode);
        if (!coded) return;
        ReadCoefficients(component, log2Size, mode);
        var plane = Planes[component];
        var max = (1 << (component == 0 ? _sps.BitDepthLuma : _sps.BitDepthChroma)) - 1;
        var n = 1 << log2Size;
        for (var row = 0; row < n; row++)
        {
            var target = plane.Samples.AsSpan((y + row) * plane.Width + x, n);
            var difference = _block.AsSpan(row << log2Size, n);
            for (var i = 0; i < target.Length; i++) target[i] = (ushort)Math.Clamp(target[i] + difference[i], 0, max);
        }
    }
}
