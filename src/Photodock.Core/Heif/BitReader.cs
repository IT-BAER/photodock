namespace Photodock.Core.Heif;

/// <summary>Reads header fields of a video unit from which the escape bytes were already removed.</summary>
internal sealed class BitReader(byte[] data)
{
    private int _bit;

    public int BytePosition => (_bit + 7) >> 3;

    public int Bit()
    {
        if (_bit >> 3 >= data.Length) throw new InvalidDataException("Header ends early.");
        var value = (data[_bit >> 3] >> (7 - (_bit & 7))) & 1;
        _bit++;
        return value;
    }

    public bool Flag() => Bit() != 0;

    public uint Bits(int count)
    {
        uint value = 0;
        while (count-- > 0) value = (value << 1) | (uint)Bit();
        return value;
    }

    public void Skip(int count)
    {
        while (count-- > 0) Bit();
    }

    /// <summary>Unsigned Exp-Golomb number, ue(v).</summary>
    public int Unsigned(int max = int.MaxValue)
    {
        var zeros = 0;
        while (Bit() == 0)
            if (++zeros > 31) throw new InvalidDataException("Number too long.");
        var value = (1L << zeros) - 1 + Bits(zeros);
        return value <= max ? (int)value : throw new InvalidDataException("Number out of range.");
    }

    /// <summary>Signed Exp-Golomb number, se(v).</summary>
    public int Signed(int min, int max)
    {
        var code = (long)Unsigned();
        var value = (code & 1) != 0 ? (code + 1) >> 1 : -(code >> 1);
        return value >= min && value <= max ? (int)value : throw new InvalidDataException("Number out of range.");
    }
}
