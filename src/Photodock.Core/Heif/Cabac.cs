using System.Numerics;
using System.Runtime.CompilerServices;

namespace Photodock.Core.Heif;

/// <summary>The arithmetic decoder of HEVC (H.265 clause 9.3) with its context variables.</summary>
internal sealed class Cabac(byte[] data)
{
    // Offsets into the context variables.
    public const int SaoMerge = 0, SaoType = 1, SplitCu = 2, TransquantBypass = 5, QpDelta = 6, PartMode = 8, PrevIntraLuma = 9, IntraChroma = 10,
        SplitTransform = 11, CbfLuma = 14, CbfChroma = 16, TransformSkip = 20, LastX = 22, LastY = 40, CodedSubBlock = 58, SigCoeff = 62,
        Greater1 = 104, Greater2 = 128, Count = 134;

    // Start values for pictures without motion (initType 0), in the order of the offsets above.
    private static ReadOnlySpan<byte> InitValues =>
    [
        153, 200, 139, 141, 157, 154, 154, 154, 184, 184, 63,
        153, 138, 138, 111, 141, 94, 138, 182, 154, 139, 139,
        110, 110, 124, 125, 140, 153, 125, 127, 140, 109, 111, 143, 127, 111, 79, 108, 123, 63,
        110, 110, 124, 125, 140, 153, 125, 127, 140, 109, 111, 143, 127, 111, 79, 108, 123, 63,
        91, 171, 134, 141,
        111, 111, 125, 110, 110, 94, 124, 108, 124, 107, 125, 141, 179, 153, 125, 107, 125, 141, 179, 153, 125,
        107, 125, 141, 179, 153, 125, 140, 139, 182, 182, 152, 136, 152, 136, 153, 136, 139, 111, 136, 139, 111,
        140, 92, 137, 138, 140, 152, 138, 139, 153, 74, 149, 92, 139, 107, 122, 152, 140, 179, 166, 182, 140, 227, 122, 197,
        138, 153, 136, 167, 152, 152,
    ];

    private static ReadOnlySpan<byte> LpsRange =>
    [
        128, 176, 208, 240, 128, 167, 197, 227, 128, 158, 187, 216, 123, 150, 178, 205, 116, 142, 169, 195, 111, 135, 160, 185,
        105, 128, 152, 175, 100, 122, 144, 166, 95, 116, 137, 158, 90, 110, 130, 150, 85, 104, 123, 142, 81, 99, 117, 135,
        77, 94, 111, 128, 73, 89, 105, 122, 69, 85, 100, 116, 66, 80, 95, 110, 62, 76, 90, 104, 59, 72, 86, 99,
        56, 69, 81, 94, 53, 65, 77, 89, 51, 62, 73, 85, 48, 59, 69, 80, 46, 56, 66, 76, 43, 53, 63, 72,
        41, 50, 59, 69, 39, 48, 56, 65, 37, 45, 54, 62, 35, 43, 51, 59, 33, 41, 48, 56, 32, 39, 46, 53,
        30, 37, 43, 50, 29, 35, 41, 48, 27, 33, 39, 45, 26, 31, 37, 43, 24, 30, 35, 41, 23, 28, 33, 39,
        22, 27, 32, 37, 21, 26, 30, 35, 20, 24, 29, 33, 19, 23, 27, 31, 18, 22, 26, 30, 17, 21, 25, 28,
        16, 20, 23, 27, 15, 19, 22, 25, 14, 18, 21, 24, 14, 17, 20, 23, 13, 16, 19, 22, 12, 15, 18, 21,
        12, 14, 17, 20, 11, 14, 16, 19, 11, 13, 15, 18, 10, 12, 15, 17, 10, 12, 14, 16, 9, 11, 13, 15,
        9, 11, 12, 14, 8, 10, 12, 14, 8, 9, 11, 13, 7, 9, 11, 12, 7, 9, 10, 12, 7, 8, 10, 11,
        6, 8, 9, 11, 6, 7, 9, 10, 6, 7, 8, 9, 2, 2, 2, 2,
    ];

    private static ReadOnlySpan<byte> NextAfterLps =>
    [
        0, 0, 1, 2, 2, 4, 4, 5, 6, 7, 8, 9, 9, 11, 11, 12, 13, 13, 15, 15, 16, 16, 18, 18, 19, 19, 21, 21, 22, 22, 23, 24,
        24, 25, 26, 26, 27, 27, 28, 29, 29, 30, 30, 30, 31, 32, 32, 33, 33, 33, 34, 34, 35, 35, 35, 36, 36, 36, 37, 37, 37, 38, 38, 63,
    ];

    /// <summary>State in the upper bits, most probable symbol in bit 0.</summary>
    private readonly byte[] _contexts = new byte[Count];

    private int _next;
    private uint _range;

    // The 9 bit offset of the specification, followed by _ahead bits that were read in advance.
    private ulong _value;
    private int _ahead;

    /// <summary>Starts at a byte position, after a header or raw samples.</summary>
    public void Start(int position)
    {
        _next = position;
        _range = 510;
        _value = 0;
        _ahead = -9;
        Refill();
    }

    /// <summary>First whole byte after the bits that were used. Valid after <see cref="Terminate"/> returned true.</summary>
    public int EndPosition => ((_next << 3) - _ahead + 7) >> 3;

    /// <summary>More bits were used than the data has, so the picture is damaged.</summary>
    public bool Overrun => EndPosition > data.Length;

    public void InitContexts(int qp)
    {
        qp = Math.Clamp(qp, 0, 51);
        for (var i = 0; i < Count; i++)
        {
            var init = InitValues[i];
            var slope = (init >> 4) * 5 - 45;
            var offset = ((init & 15) << 3) - 16;
            var state = Math.Clamp(((slope * qp) >> 4) + offset, 1, 126);
            _contexts[i] = (byte)(state <= 63 ? (63 - state) << 1 : ((state - 64) << 1) | 1);
        }
    }

    public void SaveContexts(byte[] target) => _contexts.CopyTo(target, 0);
    public void LoadContexts(byte[] source) => source.CopyTo(_contexts, 0);

    private void Refill()
    {
        while (_ahead < 40)
        {
            _value = (_value << 8) | (_next < data.Length ? data[_next] : 0u);
            _next++;
            _ahead += 8;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int Bin(int context)
    {
        if (_ahead < 8) Refill();
        ref var variable = ref _contexts[context];
        var state = variable >> 1;
        var symbol = variable & 1;
        uint lps = LpsRange[(state << 2) + (int)((_range >> 6) & 3)];
        _range -= lps;
        var scaled = (ulong)_range << _ahead;
        if (_value < scaled)
        {
            if (state < 62) variable += 2;
            if (_range < 256)
            {
                _range <<= 1;
                _ahead--;
            }
            return symbol;
        }
        _value -= scaled;
        var shift = BitOperations.LeadingZeroCount(lps) - 23;
        _range = lps << shift;
        _ahead -= shift;
        variable = (byte)((NextAfterLps[state] << 1) | (state == 0 ? 1 - symbol : symbol));
        return 1 - symbol;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int Bypass()
    {
        if (_ahead < 8) Refill();
        _ahead--;
        var scaled = (ulong)_range << _ahead;
        if (_value < scaled) return 0;
        _value -= scaled;
        return 1;
    }

    public int Bypass(int count)
    {
        var value = 0;
        while (count-- > 0) value = (value << 1) | Bypass();
        return value;
    }

    public bool Terminate()
    {
        if (_ahead < 8) Refill();
        _range -= 2;
        var scaled = (ulong)_range << _ahead;
        if (_value >= scaled) return true;
        if (_range < 256)
        {
            _range <<= 1;
            _ahead--;
        }
        return false;
    }
}
