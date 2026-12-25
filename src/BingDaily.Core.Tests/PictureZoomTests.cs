using BingDaily.App.ViewModels;

namespace BingDaily.Core.Tests;

public class PictureZoomTests
{
    private readonly PictureZoom _zoom = new();

    public PictureZoomTests()
    {
        _zoom.SetSizes(1200, 540, 1920, 1080); // the picture fits at 960 x 540, with 120 free on both sides
        _zoom.SetPicture(3840, 2160);
    }

    [Fact]
    public void Fits_in_the_middle_and_cannot_be_moved()
    {
        _zoom.MoveBy(500, -500);
        Assert.Equal((0.5, 120, 0), (_zoom.Scale, _zoom.X, _zoom.Y));
        Assert.False(_zoom.IsZoomed);
    }

    [Fact]
    public void The_point_under_the_pointer_stays()
    {
        _zoom.ZoomTo(2, 600, 270);
        var (x, y) = ((700 - _zoom.X) / _zoom.Scale, (200 - _zoom.Y) / _zoom.Scale);
        _zoom.ZoomTo(3, 700, 200);
        Assert.Equal(700, x * _zoom.Scale + _zoom.X, 6);
        Assert.Equal(200, y * _zoom.Scale + _zoom.Y, 6);
    }

    [Fact]
    public void Moves_up_to_the_edges_only()
    {
        _zoom.ZoomTo(2, 600, 270); // 1920 x 1080
        _zoom.MoveBy(5000, 5000);
        Assert.Equal((0, 0), (_zoom.X, _zoom.Y));
        _zoom.MoveBy(-5000, -5000);
        Assert.Equal((1200 - 1920, 540 - 1080), (_zoom.X, _zoom.Y));
        _zoom.ZoomTo(0.3, 0, 0);
        Assert.Equal((1, 120, 0), (_zoom.Zoom, _zoom.X, _zoom.Y));
    }

    [Fact]
    public void Edges_are_those_of_the_picture_when_it_has_other_proportions()
    {
        _zoom.SetPicture(1000, 1000);
        _zoom.ZoomTo(4, 600, 270); // 2160 x 2160
        _zoom.MoveBy(5000, 0);
        Assert.Equal(0, _zoom.X + (3840 - 2160) / 2, 6);
    }

    [Fact]
    public void Actual_size_depends_on_the_pixels_of_picture_and_display()
    {
        Assert.Equal(4, _zoom.ActualSize(3840, 1), 6);
        Assert.Equal(2, _zoom.ActualSize(3840, 2), 6);
        _zoom.ZoomTo(100, 0, 0);
        Assert.Equal(PictureZoom.Max, _zoom.Zoom);
    }
}
