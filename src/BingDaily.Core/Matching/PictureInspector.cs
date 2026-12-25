using SkiaSharp;

namespace BingDaily.Core.Matching;

public sealed record PictureInfo(Fingerprint Fingerprint, int Width, int Height);

public static class PictureInspector
{
    /// <summary>Decodes the picture, at reduced size where the format allows it, and fingerprints it.</summary>
    /// <exception cref="InvalidDataException">It is not a complete, readable picture.</exception>
    public static PictureInfo Inspect(byte[] content)
    {
        // Several pixels per fingerprint cell are plenty, and JPEGs decode much faster at a fraction of their size.
        using var bitmap = DecodeSmall(content, 240, out var info);
        return new PictureInfo(Fingerprint.Compute(bitmap), info.Width, info.Height);
    }

    /// <param name="width">At least this wide, if the picture is.</param>
    internal static SKBitmap DecodeSmall(byte[] content, int width, out SKImageInfo original)
    {
        using var data = SKData.CreateCopy(content);
        using var codec = SKCodec.Create(data) ?? throw new InvalidDataException("Not a readable picture.");

        original = codec.Info;
        var scale = Math.Min(1f, (float)width / codec.Info.Width);
        var size = codec.GetScaledDimensions(scale);
        var bitmap = new SKBitmap(new SKImageInfo(size.Width, size.Height, SKColorType.Bgra8888, SKAlphaType.Premul));
        if (codec.GetPixels(bitmap.Info, bitmap.GetPixels()) == SKCodecResult.Success)
            return bitmap;
        bitmap.Dispose();
        throw new InvalidDataException("The picture is damaged or incomplete.");
    }
}
