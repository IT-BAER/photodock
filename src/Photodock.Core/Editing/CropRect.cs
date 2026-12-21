namespace Photodock.Core.Editing;

public enum CropHandle { Move, Left, Top, Right, Bottom, TopLeft, TopRight, BottomLeft, BottomRight }

/// <summary>A crop frame in fractions of the photo's width and height.</summary>
public readonly record struct CropRect(double X, double Y, double Width, double Height)
{
    public const double MinSize = 0.05;

    public static CropRect Full { get; } = new(0, 0, 1, 1);

    /// <summary>The largest centred crop with <paramref name="ratio"/> (width / height in pixels).</summary>
    public static CropRect Fit(double ratio, double frameWidth, double frameHeight)
    {
        var r = RelativeRatio(ratio, frameWidth, frameHeight);
        var width = Math.Min(1, r);
        var height = width / r;
        return new CropRect((1 - width) / 2, (1 - height) / 2, width, height);
    }

    /// <summary>A pixel ratio as width / height in fractions, the unit <see cref="Drag"/> works in.</summary>
    public static double RelativeRatio(double ratio, double frameWidth, double frameHeight) => ratio * frameHeight / frameWidth;

    /// <summary>Moves one handle by a fraction of the photo; the frame stays inside the photo and keeps <paramref name="ratio"/> if given.</summary>
    public CropRect Drag(CropHandle handle, double dx, double dy, double? ratio)
    {
        if (handle == CropHandle.Move)
            return this with { X = Math.Clamp(X + dx, 0, 1 - Width), Y = Math.Clamp(Y + dy, 0, 1 - Height) };

        var left = handle is CropHandle.Left or CropHandle.TopLeft or CropHandle.BottomLeft;
        var right = handle is CropHandle.Right or CropHandle.TopRight or CropHandle.BottomRight;
        var top = handle is CropHandle.Top or CropHandle.TopLeft or CropHandle.TopRight;
        var bottom = handle is CropHandle.Bottom or CropHandle.BottomLeft or CropHandle.BottomRight;
        double x2 = X + Width, y2 = Y + Height;

        if (ratio is not { } r)
        {
            var nx = left ? Math.Clamp(X + dx, 0, x2 - MinSize) : X;
            var ny = top ? Math.Clamp(Y + dy, 0, y2 - MinSize) : Y;
            var nx2 = right ? Math.Clamp(x2 + dx, X + MinSize, 1) : x2;
            var ny2 = bottom ? Math.Clamp(y2 + dy, Y + MinSize, 1) : y2;
            return new CropRect(nx, ny, nx2 - nx, ny2 - ny);
        }

        // The side or corner opposite the handle stays; an edge handle grows the other direction around the centre.
        double cx = X + Width / 2, cy = Y + Height / 2;
        var roomX = left ? x2 : right ? 1 - X : 2 * Math.Min(cx, 1 - cx);
        var roomY = top ? y2 : bottom ? 1 - Y : 2 * Math.Min(cy, 1 - cy);
        var wantX = Width + (left ? -dx : right ? dx : 0);
        var wantY = Height + (top ? -dy : bottom ? dy : 0);
        var want = !(left || right) ? wantY * r : !(top || bottom) ? wantX : Math.Max(wantX, wantY * r);
        var most = Math.Min(roomX, roomY * r);
        var width = Math.Clamp(want, Math.Min(most, Math.Max(MinSize, MinSize * r)), most);
        var height = width / r;
        return new CropRect(
            left ? x2 - width : right ? X : cx - width / 2,
            top ? y2 - height : bottom ? Y : cy - height / 2,
            width, height);
    }
}
