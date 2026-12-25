namespace BingDaily.App.ViewModels;

/// <summary>
/// Where a picture is drawn while zooming and moving. The picture lies in the middle of a box, which is drawn at
/// (<see cref="X"/>, <see cref="Y"/>), enlarged by <see cref="Scale"/>. Zoom 1 fits the box in the view.
/// </summary>
public sealed class PictureZoom
{
    public const double Max = 8;

    private double _viewWidth = 1, _viewHeight = 1, _boxWidth = 1, _boxHeight = 1, _pictureWidth = 1, _pictureHeight = 1;

    public double Zoom { get; private set; } = 1;
    public double X { get; private set; }
    public double Y { get; private set; }
    public double Scale => Fit * Zoom;
    public bool IsZoomed => Zoom > 1;

    private double Fit => Math.Min(_viewWidth / _boxWidth, _viewHeight / _boxHeight);

    public void SetSizes(double viewWidth, double viewHeight, double boxWidth, double boxHeight)
    {
        (_viewWidth, _viewHeight, _boxWidth, _boxHeight) = (Math.Max(1, viewWidth), Math.Max(1, viewHeight), boxWidth, boxHeight);
        SetPicture(_pictureWidth, _pictureHeight);
    }

    /// <summary>Only the proportions matter; the picture is as large as the box allows.</summary>
    public void SetPicture(double width, double height)
    {
        var scale = Math.Min(_boxWidth / width, _boxHeight / height);
        (_pictureWidth, _pictureHeight) = (width * scale, height * scale);
        MoveBy(0, 0);
    }

    /// <summary>The zoom at which a picture of this many pixels is shown pixel for pixel.</summary>
    public double ActualSize(double pixelWidth, double pixelsPerUnit) => pixelWidth / pixelsPerUnit / (_pictureWidth * Fit);

    public void Reset() => ZoomTo(1, 0, 0);

    /// <summary>Zooms while what is at this point of the view stays there.</summary>
    public void ZoomTo(double zoom, double atX, double atY)
    {
        var before = Zoom;
        Zoom = zoom < 1.01 ? 1 : Math.Min(zoom, Max);
        X = atX - (atX - X) * Zoom / before;
        Y = atY - (atY - Y) * Zoom / before;
        MoveBy(0, 0);
    }

    /// <summary>Moves the picture, but never so far that its edge comes inside the view.</summary>
    public void MoveBy(double x, double y)
    {
        X = Limit(X + x, _viewWidth, _boxWidth * Scale, _pictureWidth * Scale);
        Y = Limit(Y + y, _viewHeight, _boxHeight * Scale, _pictureHeight * Scale);
    }

    private static double Limit(double position, double view, double box, double picture)
    {
        var centre = (view - box) / 2;
        var room = Math.Max(0, (picture - view) / 2);
        return Math.Clamp(position, centre - room, centre + room);
    }
}
