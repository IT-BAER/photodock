using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Photodock.Core.Editing;
using Windows.Foundation;
using Windows.System;
using Windows.UI;
using Shapes = Microsoft.UI.Xaml.Shapes;

namespace Photodock.App;

/// <summary>The crop frame over a photo. Drag inside to move it, drag a grip to resize it; a focused grip moves 1 % per arrow key.</summary>
public sealed partial class CropOverlay : Canvas
{
    private const double GripSize = 32;

    private readonly RectangleGeometry _outside = new();
    private readonly RectangleGeometry _inside = new();
    private readonly Shapes.Rectangle _border = new() { Stroke = new SolidColorBrush(Microsoft.UI.Colors.White), StrokeThickness = 2, IsHitTestVisible = false };
    private readonly Shapes.Line[] _thirds = new Shapes.Line[4];
    private readonly Dictionary<CropHandle, CropGrip> _grips = [];
    private CropRect _crop = CropRect.Full;
    private (uint Pointer, Point From, CropRect Crop)? _drag;

    public CropOverlay()
    {
        Children.Add(new Shapes.Path
        {
            Fill = new SolidColorBrush(Color.FromArgb(160, 0, 0, 0)),
            Data = new GeometryGroup { FillRule = FillRule.EvenOdd, Children = { _outside, _inside } },
            IsHitTestVisible = false,
        });
        for (var i = 0; i < 4; i++)
        {
            _thirds[i] = new Shapes.Line { Stroke = new SolidColorBrush(Color.FromArgb(150, 255, 255, 255)), StrokeThickness = 1, IsHitTestVisible = false };
            Children.Add(_thirds[i]);
        }
        Children.Add(_border);
        // Move is the first value, so the resize grips lie above it.
        foreach (var handle in Enum.GetValues<CropHandle>())
        {
            var grip = new CropGrip(handle);
            grip.PointerPressed += (_, e) =>
            {
                if (_drag is not null || !grip.CapturePointer(e.Pointer)) return;
                _drag = (e.Pointer.PointerId, e.GetCurrentPoint(this).Position, _crop);
                grip.Focus(FocusState.Pointer);
                e.Handled = true;
            };
            grip.PointerMoved += (_, e) =>
            {
                if (_drag is not { } drag || drag.Pointer != e.Pointer.PointerId || ActualWidth <= 0 || ActualHeight <= 0) return;
                var at = e.GetCurrentPoint(this).Position;
                Change(drag.Crop.Drag(handle, (at.X - drag.From.X) / ActualWidth, (at.Y - drag.From.Y) / ActualHeight, Ratio));
                e.Handled = true;
            };
            // Touch and pen raise no PointerCaptureLost after PointerReleased.
            PointerEventHandler ended = (_, e) =>
            {
                if (_drag?.Pointer != e.Pointer.PointerId) return;
                EndDrag();
                grip.ReleasePointerCapture(e.Pointer);
            };
            grip.PointerReleased += ended;
            grip.PointerCanceled += ended;
            grip.PointerCaptureLost += ended;
            grip.KeyDown += (_, e) =>
            {
                var (dx, dy) = e.Key switch
                {
                    VirtualKey.Left => (-0.01, 0.0),
                    VirtualKey.Right => (0.01, 0.0),
                    VirtualKey.Up => (0.0, -0.01),
                    VirtualKey.Down => (0.0, 0.01),
                    _ => (0.0, 0.0),
                };
                if (dx == 0 && dy == 0) return;
                e.Handled = true;
                Change(_crop.Drag(handle, dx, dy, Ratio));
            };
            _grips[handle] = grip;
            Children.Add(grip);
        }
        SizeChanged += (_, _) => PlaceParts();
    }

    /// <summary>Width / height in fractions of the photo, see <see cref="CropRect.RelativeRatio"/>; null when free.</summary>
    internal double? Ratio { get; set; }

    internal event Action<CropRect>? Changed;

    /// <summary>The pointer let go: the next change is a new undo step.</summary>
    internal event Action? Finished;

    internal void EndDrag()
    {
        if (_drag is null) return;
        _drag = null;
        Finished?.Invoke();
    }

    internal void Show(CropRect crop)
    {
        _crop = crop;
        PlaceParts();
    }

    private void Change(CropRect crop)
    {
        if (crop == _crop) return;
        Show(crop);
        Changed?.Invoke(crop);
    }

    private void PlaceParts()
    {
        double w = ActualWidth, h = ActualHeight;
        if (w <= 0 || h <= 0) return;
        double x = _crop.X * w, y = _crop.Y * h, cw = _crop.Width * w, ch = _crop.Height * h;
        _outside.Rect = new Rect(0, 0, w, h);
        _inside.Rect = new Rect(x, y, cw, ch);
        Place(_border, x, y, cw, ch);
        for (var i = 0; i < 2; i++)
        {
            var (v, t) = (_thirds[i], _thirds[i + 2]);
            v.X1 = v.X2 = x + cw * (i + 1) / 3;
            (v.Y1, v.Y2) = (y, y + ch);
            t.Y1 = t.Y2 = y + ch * (i + 1) / 3;
            (t.X1, t.X2) = (x, x + cw);
        }
        foreach (var (handle, grip) in _grips)
        {
            if (handle == CropHandle.Move)
            {
                Place(grip, x, y, cw, ch);
                continue;
            }
            var gx = handle is CropHandle.Left or CropHandle.TopLeft or CropHandle.BottomLeft ? x
                : handle is CropHandle.Right or CropHandle.TopRight or CropHandle.BottomRight ? x + cw : x + cw / 2;
            var gy = handle is CropHandle.Top or CropHandle.TopLeft or CropHandle.TopRight ? y
                : handle is CropHandle.Bottom or CropHandle.BottomLeft or CropHandle.BottomRight ? y + ch : y + ch / 2;
            Place(grip, gx - GripSize / 2, gy - GripSize / 2, GripSize, GripSize);
        }
    }

    private static void Place(FrameworkElement element, double x, double y, double width, double height)
    {
        SetLeft(element, x);
        SetTop(element, y);
        element.Width = width;
        element.Height = height;
    }

    /// <summary>One draggable, focusable part of the frame.</summary>
    private sealed partial class CropGrip : ContentControl
    {
        public CropGrip(CropHandle handle)
        {
            IsTabStop = true;
            UseSystemFocusVisuals = true;
            // Touch drags the grip instead of scrolling the photo.
            ManipulationMode = ManipulationModes.None;
            HorizontalContentAlignment = HorizontalAlignment.Stretch;
            VerticalContentAlignment = VerticalAlignment.Stretch;
            var area = new Grid { Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent) };
            if (handle != CropHandle.Move)
                area.Children.Add(new Shapes.Rectangle
                {
                    Width = 12,
                    Height = 12,
                    RadiusX = 2,
                    RadiusY = 2,
                    Fill = new SolidColorBrush(Microsoft.UI.Colors.White),
                    Stroke = new SolidColorBrush(Color.FromArgb(160, 0, 0, 0)),
                });
            Content = area;
            AutomationProperties.SetName(this, Strings.Get("Crop" + handle));
            ProtectedCursor = InputSystemCursor.Create(handle switch
            {
                CropHandle.Left or CropHandle.Right => InputSystemCursorShape.SizeWestEast,
                CropHandle.Top or CropHandle.Bottom => InputSystemCursorShape.SizeNorthSouth,
                CropHandle.TopLeft or CropHandle.BottomRight => InputSystemCursorShape.SizeNorthwestSoutheast,
                CropHandle.TopRight or CropHandle.BottomLeft => InputSystemCursorShape.SizeNortheastSouthwest,
                _ => InputSystemCursorShape.SizeAll,
            });
        }

        protected override AutomationPeer OnCreateAutomationPeer() => new FrameworkElementAutomationPeer(this);
    }
}
