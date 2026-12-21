using SkiaSharp;

namespace Photodock.Core.Editing;

/// <summary>Slider values from -100 to 100; 0 changes nothing.</summary>
public sealed record Adjustments
{
    public double Brightness { get; init; }
    public double Exposure { get; init; }
    public double Contrast { get; init; }
    public double Highlights { get; init; }
    public double Shadows { get; init; }
    public double Saturation { get; init; }
    public double Warmth { get; init; }
    public double Tint { get; init; }
    public double Vignette { get; init; }
}

public enum PhotoFilter { None, Vivid, Warm, Cool, Faded, BlackWhite, Noir, Sepia }

public enum RetouchKind { Spot, RedEye }

/// <summary>A brush path on the original. Points are fractions of its width and height, the radius is a fraction of its width.</summary>
public sealed record Retouch(RetouchKind Kind, IReadOnlyList<SKPoint> Points, float Radius);

/// <summary>A pen or highlighter line on the original, in the same units as <see cref="Retouch"/>.</summary>
public sealed record Stroke(IReadOnlyList<SKPoint> Points, float Width, SKColor Color, bool Highlighter);

/// <summary>
/// Everything the user changed on one photo. Rendering applies it in a fixed order: retouch, flip, quarter turns,
/// straighten, crop, light and colour, strokes. Retouches and strokes are stored on the original, so they follow later turns and crops.
/// </summary>
public sealed record EditState
{
    public static EditState None { get; } = new();

    /// <summary>Mirrors the original left to right, before the quarter turns.</summary>
    public bool Mirrored { get; init; }

    /// <summary>Clockwise, 0 to 3.</summary>
    public int QuarterTurns { get; init; }

    /// <summary>Clockwise degrees, -45 to 45. The photo is cropped just enough to leave no empty corners.</summary>
    public double Straighten { get; init; }

    /// <summary>A part of the turned and straightened photo.</summary>
    public CropRect Crop { get; init; } = CropRect.Full;

    public Adjustments Adjustments { get; init; } = new();
    public PhotoFilter Filter { get; init; }
    public IReadOnlyList<Retouch> Retouches { get; init; } = [];
    public IReadOnlyList<Stroke> Strokes { get; init; } = [];

    public EditState RotateRight() => this with
    {
        QuarterTurns = (QuarterTurns + 1) % 4,
        Crop = new CropRect(1 - Crop.Y - Crop.Height, Crop.X, Crop.Height, Crop.Width),
    };

    public EditState RotateLeft() => this with
    {
        QuarterTurns = (QuarterTurns + 3) % 4,
        Crop = new CropRect(Crop.Y, 1 - Crop.X - Crop.Width, Crop.Height, Crop.Width),
    };

    // A mirror after q turns equals the mirror first and q turns the other way.
    public EditState FlipHorizontal() => this with
    {
        Mirrored = !Mirrored,
        QuarterTurns = (4 - QuarterTurns) % 4,
        Straighten = 0 - Straighten,
        Crop = Crop with { X = 1 - Crop.X - Crop.Width },
    };

    public EditState FlipVertical() => this with
    {
        Mirrored = !Mirrored,
        QuarterTurns = (6 - QuarterTurns) % 4,
        Straighten = 0 - Straighten,
        Crop = Crop with { Y = 1 - Crop.Y - Crop.Height },
    };
}

/// <summary>Undo and redo. Pushes with the same key in a row (one slider being dragged) are one step.</summary>
public sealed class EditHistory
{
    private readonly List<EditState> _states = [EditState.None];
    private int _at;
    private string? _lastKey;

    public EditState Current => _states[_at];
    public bool CanUndo => _at > 0;
    public bool CanRedo => _at < _states.Count - 1;
    public bool HasChanges => Current != EditState.None;

    public void Push(EditState state, string? key = null)
    {
        _states.RemoveRange(_at + 1, _states.Count - _at - 1);
        if (key is not null && key == _lastKey) _states[_at] = state;
        else
        {
            _states.Add(state);
            _at++;
        }
        _lastKey = key;
    }

    public EditState Undo() => Go(-1);
    public EditState Redo() => Go(1);

    private EditState Go(int step)
    {
        _at = Math.Clamp(_at + step, 0, _states.Count - 1);
        _lastKey = null;
        return Current;
    }
}
