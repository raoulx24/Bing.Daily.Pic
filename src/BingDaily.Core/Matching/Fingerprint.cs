using System.Buffers.Binary;
using System.Numerics;
using SkiaSharp;

namespace BingDaily.Core.Matching;

/// <summary>
/// How a picture looks, as 256 bits: the picture is reduced to 17x16 grey cells, and each bit says whether a cell is
/// brighter than its right neighbour. Size and compression barely change it, so it recognises a picture
/// whatever its name, date, country or resolution. Stored in the database: changing the algorithm means recomputing all.
/// </summary>
public readonly record struct Fingerprint(ulong A, ulong B, ulong C, ulong D)
{
    private const int Columns = 17, Rows = 16;

    /// <summary>Up to this many differing bits it is the same picture (measured on 1,071 saved pictures: 0-9).</summary>
    public const int SameLimit = 20;

    /// <summary>Above this it is a different one (measured: 43 at the closest, nearly always above 60). In between, ask.</summary>
    public const int UnsureLimit = 45;

    public int DistanceTo(Fingerprint other) =>
        BitOperations.PopCount(A ^ other.A) + BitOperations.PopCount(B ^ other.B)
        + BitOperations.PopCount(C ^ other.C) + BitOperations.PopCount(D ^ other.D);

    public byte[] ToBytes()
    {
        var bytes = new byte[32];
        BinaryPrimitives.WriteUInt64LittleEndian(bytes, A);
        BinaryPrimitives.WriteUInt64LittleEndian(bytes.AsSpan(8), B);
        BinaryPrimitives.WriteUInt64LittleEndian(bytes.AsSpan(16), C);
        BinaryPrimitives.WriteUInt64LittleEndian(bytes.AsSpan(24), D);
        return bytes;
    }

    public static Fingerprint FromBytes(ReadOnlySpan<byte> bytes) => new(
        BinaryPrimitives.ReadUInt64LittleEndian(bytes),
        BinaryPrimitives.ReadUInt64LittleEndian(bytes[8..]),
        BinaryPrimitives.ReadUInt64LittleEndian(bytes[16..]),
        BinaryPrimitives.ReadUInt64LittleEndian(bytes[24..]));

    internal static unsafe Fingerprint Compute(SKBitmap bitmap)
    {
        Span<double> cells = stackalloc double[Columns * Rows];
        var pixels = (byte*)bitmap.GetPixels();
        double cellWidth = (double)bitmap.Width / Columns, cellHeight = (double)bitmap.Height / Rows;

        for (var row = 0; row < Rows; row++)
        for (var column = 0; column < Columns; column++)
        {
            // Exact area average, so that the result does not depend on the source resolution.
            double left = column * cellWidth, right = left + cellWidth, top = row * cellHeight, bottom = top + cellHeight;
            double sum = 0, area = 0;
            for (var y = (int)top; y < Math.Min(bitmap.Height, Math.Ceiling(bottom)); y++)
            {
                var height = Math.Min(y + 1, bottom) - Math.Max(y, top);
                for (var x = (int)left; x < Math.Min(bitmap.Width, Math.Ceiling(right)); x++)
                {
                    var weight = height * (Math.Min(x + 1, right) - Math.Max(x, left));
                    var p = pixels + (long)y * bitmap.RowBytes + x * 4; // BGRA
                    sum += weight * (0.114 * p[0] + 0.587 * p[1] + 0.299 * p[2]);
                    area += weight;
                }
            }
            cells[row * Columns + column] = sum / area;
        }

        Span<ulong> bits = stackalloc ulong[4];
        bits.Clear();
        for (var row = 0; row < Rows; row++)
        for (var column = 0; column < Columns - 1; column++)
        {
            if (cells[row * Columns + column] <= cells[row * Columns + column + 1])
                continue;
            var index = row * (Columns - 1) + column;
            bits[index / 64] |= 1UL << (index % 64);
        }
        return new Fingerprint(bits[0], bits[1], bits[2], bits[3]);
    }
}
