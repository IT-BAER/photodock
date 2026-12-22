namespace Photodock.Core.Heif;

/// <summary>Inverse transforms (H.265 clause 8.6.4).</summary>
internal static class Transform
{
    private static readonly int[][] Matrices = [.. Enumerable.Range(2, 4).Select(BuildMatrix)];

    // 64 * sqrt(2) * cos(i * pi / 64), rounded as the standard does it.
    private static ReadOnlySpan<sbyte> Cosine =>
        [64, 90, 90, 90, 89, 88, 87, 85, 83, 82, 80, 78, 75, 73, 70, 67, 64, 61, 57, 54, 50, 46, 43, 38, 36, 31, 25, 22, 18, 13, 9, 4, 0];

    private static readonly int[] Sine = [29, 55, 74, 84, 74, 74, 0, -74, 84, -29, -74, 55, 55, -84, 74, -29];

    private static int[] BuildMatrix(int log2Size)
    {
        var n = 1 << log2Size;
        var matrix = new int[n * n];
        for (var k = 0; k < n; k++)
            for (var i = 0; i < n; i++)
            {
                var angle = (2 * i + 1) * k * (32 >> log2Size) & 127;
                if (angle > 64) angle = 128 - angle;
                matrix[k * n + i] = angle > 32 ? -Cosine[64 - angle] : Cosine[angle];
            }
        return matrix;
    }

    /// <summary>Turns coefficients into differences, in place.</summary>
    /// <param name="columns">Number of columns, from the left, that hold coefficients.</param>
    /// <param name="rows">Number of rows, from the top, that hold coefficients.</param>
    public static void Inverse(int[] block, int log2Size, bool sine, int bitDepth, int columns, int rows)
    {
        var n = 1 << log2Size;
        var matrix = sine ? Sine : Matrices[log2Size - 2];
        Span<int> line = stackalloc int[n];
        for (var x = 0; x < columns; x++)
        {
            line.Clear();
            for (var k = 0; k < rows; k++)
            {
                var c = block[k * n + x];
                if (c == 0) continue;
                var row = matrix.AsSpan(k * n, n);
                for (var i = 0; i < line.Length; i++) line[i] += row[i] * c;
            }
            for (var i = 0; i < n; i++) block[i * n + x] = Math.Clamp((line[i] + 64) >> 7, short.MinValue, short.MaxValue);
        }
        var shift = 20 - bitDepth;
        var round = 1 << (shift - 1);
        for (var y = 0; y < n; y++)
        {
            line.Clear();
            var values = block.AsSpan(y * n, n);
            for (var k = 0; k < columns; k++)
            {
                var c = values[k];
                if (c == 0) continue;
                var row = matrix.AsSpan(k * n, n);
                for (var i = 0; i < line.Length; i++) line[i] += row[i] * c;
            }
            for (var i = 0; i < n; i++) values[i] = (line[i] + round) >> shift;
        }
    }

    /// <summary>The block was stored without a transform.</summary>
    public static void Skip(int[] block, int log2Size, int bitDepth)
    {
        var shift = 20 - bitDepth;
        for (var i = 0; i < 1 << (2 * log2Size); i++) block[i] = ((block[i] << 7) + (1 << (shift - 1))) >> shift;
    }
}
