using System.Numerics;
using SkiaSharp;

namespace BingDaily.Core.Matching;

/// <summary>
/// Recognises a picture that is a cut-out of another one, which a <see cref="Fingerprint"/> cannot: with a different
/// frame every cell shows something else. Works on small grey previews. Measured on 6,715 saved pictures: finds 18 of 19
/// known pairs, and wrongly suspects about 9 in the whole collection (Neptune and Uranus, say), so the user has to decide.
/// </summary>
public static class CropMatcher
{
    public const int Width = 128, Height = 72;

    /// <summary>From this score on two pictures may be the same.</summary>
    public const double Threshold = 0.55;

    /// <summary>
    /// Below this score of <see cref="CompareWhole"/>, pictures whose fingerprints are not clearly different are different after all.
    /// Measured: 137 of 139 such pairs of different pictures are below it (not Uranus with the moon or Neptune), while 414 copies
    /// that were cut a little, stretched or badly compressed all had 0.51 or more.
    /// </summary>
    public const double DifferentBelow = 0.4;

    /// <summary>
    /// From this score of <see cref="CompareWhole"/> on they are the same without asking. Measured: different pictures reach 0.73,
    /// the same one in another size has 0.95 or more.
    /// </summary>
    public const double SameFrom = 0.85;

    /// <summary>Of 256 bits; only a first, quick selection.</summary>
    private const int CandidateDistance = 65;

    private const int Columns = 17, Rows = 16;
    private const int DetailWidth = 64, DetailHeight = 36;

    private readonly record struct Frame(double X, double Y, double Size);

    /// <summary>Cut-outs from 96% down to 71% of the size, at all places.</summary>
    private static readonly Frame[] Frames = CreateFrames();

    /// <summary>What is compared first: the hash of the whole picture and those of its cut-outs, one after the other.</summary>
    public sealed record Hashes(Fingerprint Whole, Fingerprint[] Crops);

    /// <summary>The picture in grey, 128x72.</summary>
    /// <exception cref="InvalidDataException">It is not a complete, readable picture.</exception>
    public static byte[] CreatePreview(byte[] content)
    {
        using var decoded = PictureInspector.DecodeSmall(content, 240, out _);
        using var small = decoded.Resize(new SKImageInfo(Width, Height, SKColorType.Bgra8888, SKAlphaType.Premul),
            new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear)) ?? throw new InvalidDataException("The picture could not be scaled.");
        var pixels = small.GetPixelSpan();
        var preview = new byte[Width * Height];
        for (var y = 0; y < Height; y++)
        for (var x = 0; x < Width; x++)
        {
            var p = pixels.Slice(y * small.RowBytes + x * 4, 3); // BGR
            preview[y * Width + x] = (byte)(0.114 * p[0] + 0.587 * p[1] + 0.299 * p[2] + 0.5);
        }
        return preview;
    }

    public static Hashes CreateHashes(byte[] preview)
    {
        var sums = new double[(Width + 1) * (Height + 1)];
        for (var y = 0; y < Height; y++)
        {
            double row = 0;
            for (var x = 0; x < Width; x++)
            {
                row += preview[y * Width + x];
                sums[(y + 1) * (Width + 1) + x + 1] = sums[y * (Width + 1) + x + 1] + row;
            }
        }
        return new Hashes(Hash(sums, new Frame(0, 0, 1)), Array.ConvertAll(Frames, f => Hash(sums, f)));
    }

    /// <summary>The cut-out of <paramref name="wide"/> that looks most like <paramref name="tight"/>, or -1 when none is near.</summary>
    public static int FindFrame(Hashes wide, Hashes tight)
    {
        var (best, distance) = (-1, CandidateDistance + 1);
        for (var i = 0; i < wide.Crops.Length; i++)
        {
            var d = wide.Crops[i].DistanceTo(tight.Whole);
            if (d < distance)
                (best, distance) = (i, d);
        }
        return best;
    }

    /// <summary>How well the details agree when one is laid over the other, up to 1. Starts from the frame and looks around it.</summary>
    public static double Compare(byte[] wide, byte[] tight, int frame) => Compare(wide, tight, Frames[frame]);

    /// <summary>The same for two pictures with about the same frame.</summary>
    public static double CompareWhole(byte[] first, byte[] second) =>
        Math.Max(Compare(first, second, new Frame(0, 0, 1)), Compare(second, first, new Frame(0, 0, 1)));

    private static double Compare(byte[] wide, byte[] tight, Frame start)
    {
        var target = new float[DetailWidth * DetailHeight];
        CutOut(tight, new Frame(0, 0, 1), target);
        KeepDetails(target);

        var buffer = new float[target.Length];
        var best = start;
        var score = Score(best);
        for (var step = 0.03; step > 0.002; step /= 2)
        {
            for (var round = 0; round < 6; round++)
            {
                var from = best;
                foreach (var (dx, dy, ds) in (ReadOnlySpan<(double, double, double)>)[(1, 0, 0), (-1, 0, 0), (0, 1, 0), (0, -1, 0), (-0.5, -0.5, 1), (0.5, 0.5, -1)])
                {
                    var next = new Frame(from.X + dx * step, from.Y + dy * step, Math.Min(1, from.Size + ds * step));
                    if (next.X < -0.02 || next.Y < -0.02 || next.X + next.Size > 1.02 || next.Y + next.Size > 1.02)
                        continue;
                    var found = Score(next);
                    if (found > score)
                        (best, score) = (next, found);
                }
                if (best == from)
                    break;
            }
        }
        return score;

        double Score(Frame f)
        {
            CutOut(wide, f, buffer);
            KeepDetails(buffer);
            double ab = 0, aa = 0, bb = 0;
            for (var i = 0; i < buffer.Length; i++)
            {
                ab += buffer[i] * target[i];
                aa += buffer[i] * buffer[i];
                bb += target[i] * target[i];
            }
            return ab / Math.Sqrt(aa * bb + 1e-3);
        }
    }

    private static Frame[] CreateFrames()
    {
        const double Step = 0.05;
        var frames = new List<Frame>();
        for (var i = 0; i < 6; i++)
        {
            var size = 0.96 - i * Step;
            var places = (int)Math.Ceiling((1 - size) / Step) + 1;
            for (var x = 0; x < places; x++)
            for (var y = 0; y < places; y++)
                frames.Add(new Frame(x * (1 - size) / (places - 1), y * (1 - size) / (places - 1), size));
        }
        return frames.ToArray();
    }

    /// <summary>Like <see cref="Fingerprint"/>: whether each cell is brighter than its right neighbour. Works on running sums, as there are many.</summary>
    private static Fingerprint Hash(double[] sums, Frame frame)
    {
        Span<double> corners = stackalloc double[(Columns + 1) * (Rows + 1)];
        for (var row = 0; row <= Rows; row++)
        for (var column = 0; column <= Columns; column++)
        {
            var x = (frame.X + frame.Size * column / Columns) * Width;
            var y = (frame.Y + frame.Size * row / Rows) * Height;
            int left = Math.Min((int)x, Width - 1), top = Math.Min((int)y, Height - 1);
            double fx = x - left, fy = y - top;
            var at = top * (Width + 1) + left;
            corners[row * (Columns + 1) + column] = (sums[at] * (1 - fx) + sums[at + 1] * fx) * (1 - fy)
                + (sums[at + Width + 1] * (1 - fx) + sums[at + Width + 2] * fx) * fy;
        }

        Span<ulong> bits = stackalloc ulong[4];
        bits.Clear();
        for (var row = 0; row < Rows; row++)
        {
            double previous = 0;
            for (var column = 0; column < Columns; column++)
            {
                var at = row * (Columns + 1) + column;
                var cell = corners[at + Columns + 2] - corners[at + 1] - corners[at + Columns + 1] + corners[at];
                if (column > 0 && previous > cell)
                {
                    var index = row * (Columns - 1) + column - 1;
                    bits[index / 64] |= 1UL << (index % 64);
                }
                previous = cell;
            }
        }
        return new Fingerprint(bits[0], bits[1], bits[2], bits[3]);
    }

    private static void CutOut(byte[] preview, Frame frame, float[] result)
    {
        for (var y = 0; y < DetailHeight; y++)
        for (var x = 0; x < DetailWidth; x++)
        {
            var u = Math.Clamp((frame.X + frame.Size * (x + 0.5) / DetailWidth) * Width - 0.5, 0, Width - 1.001);
            var v = Math.Clamp((frame.Y + frame.Size * (y + 0.5) / DetailHeight) * Height - 0.5, 0, Height - 1.001);
            int left = (int)u, top = (int)v;
            float fx = (float)(u - left), fy = (float)(v - top);
            var at = top * Width + left;
            result[y * DetailWidth + x] = (preview[at] * (1 - fx) + preview[at + 1] * fx) * (1 - fy)
                + (preview[at + Width] * (1 - fx) + preview[at + Width + 1] * fx) * fy;
        }
    }

    /// <summary>Takes away the coarse shading, in which all sunsets are alike.</summary>
    private static void KeepDetails(float[] picture)
    {
        const int Radius = 3, Limit = 30;
        Span<float> sums = stackalloc float[(DetailWidth + 1) * (DetailHeight + 1)];
        sums.Clear();
        for (var y = 0; y < DetailHeight; y++)
        {
            float row = 0;
            for (var x = 0; x < DetailWidth; x++)
            {
                row += picture[y * DetailWidth + x];
                sums[(y + 1) * (DetailWidth + 1) + x + 1] = sums[y * (DetailWidth + 1) + x + 1] + row;
            }
        }
        for (var y = 0; y < DetailHeight; y++)
        for (var x = 0; x < DetailWidth; x++)
        {
            int left = Math.Max(0, x - Radius), right = Math.Min(DetailWidth, x + Radius + 1);
            int top = Math.Max(0, y - Radius) * (DetailWidth + 1), bottom = Math.Min(DetailHeight, y + Radius + 1) * (DetailWidth + 1);
            var count = (right - left) * (bottom - top) / (DetailWidth + 1);
            var mean = (sums[bottom + right] - sums[top + right] - sums[bottom + left] + sums[top + left]) / count;
            ref var pixel = ref picture[y * DetailWidth + x];
            pixel = Math.Clamp(pixel - mean, -Limit, Limit);
        }
    }
}
