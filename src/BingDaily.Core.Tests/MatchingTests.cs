using BingDaily.Core.Matching;

namespace BingDaily.Core.Tests;

public class MatchingTests
{
    private static Fingerprint Of(byte[] picture) => PictureInspector.Inspect(picture).Fingerprint;

    [Theory]
    [InlineData(3840, 2160, 95)]
    [InlineData(1366, 768, 80)]
    [InlineData(640, 360, 70)]
    public void Size_and_quality_do_not_matter(int width, int height, int quality)
    {
        var distance = Of(TestPictures.Create(1)).DistanceTo(Of(TestPictures.Create(1, width, height, quality)));
        Assert.InRange(distance, 0, Fingerprint.SameLimit);
    }

    [Fact]
    public void Different_pictures_are_far_apart()
    {
        var prints = Enumerable.Range(1, 12).Select(seed => Of(TestPictures.Create(seed, 640, 360))).ToList();
        for (var i = 0; i < prints.Count; i++)
        for (var j = i + 1; j < prints.Count; j++)
            Assert.True(prints[i].DistanceTo(prints[j]) > Fingerprint.UnsureLimit);
    }

    [Fact]
    public void Reports_the_original_size()
    {
        var info = PictureInspector.Inspect(TestPictures.Create(1, 3840, 2160));
        Assert.Equal((3840, 2160), (info.Width, info.Height));
    }

    [Fact]
    public void Survives_being_stored()
    {
        var print = Of(TestPictures.Create(3, 640, 360));
        Assert.Equal(print, Fingerprint.FromBytes(print.ToBytes()));
    }

    [Fact]
    public void Rejects_what_is_not_a_complete_picture()
    {
        Assert.Throws<InvalidDataException>(() => PictureInspector.Inspect([1, 2, 3]));
        Assert.Throws<InvalidDataException>(() => PictureInspector.Inspect([]));
        Assert.Throws<InvalidDataException>(() => PictureInspector.Inspect(TestPictures.Create(1)[..20_000]));
    }
}
