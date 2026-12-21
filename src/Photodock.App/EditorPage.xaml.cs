using System.Globalization;
using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Navigation;
using Photodock.Core.Catalog;
using Photodock.Core.Editing;
using Photodock.Device;
using SkiaSharp;
using Windows.Foundation;
using Windows.UI;
using Shapes = Microsoft.UI.Xaml.Shapes;

namespace Photodock.App;

/// <summary>
/// Edits the photo the full view shows. Every change is an <see cref="EditState"/>; the preview renders it on a small copy
/// of the photo, saving renders the same state on the full photo.
/// </summary>
public sealed partial class EditorPage : Page
{
    private const int PreviewEdge = 2000;
    private const int CopyQuality = 95;
    private const double StageMargin = 40;

    private static readonly int[] ExportEdges = [3840, 2560, 1920, 1280, 800];

    private static readonly (string Key, Func<Adjustments, double> Get, Func<Adjustments, double, Adjustments> Set)[] Sliders =
    [
        ("Brightness", a => a.Brightness, (a, v) => a with { Brightness = v }),
        ("Exposure", a => a.Exposure, (a, v) => a with { Exposure = v }),
        ("Contrast", a => a.Contrast, (a, v) => a with { Contrast = v }),
        ("Highlights", a => a.Highlights, (a, v) => a with { Highlights = v }),
        ("Shadows", a => a.Shadows, (a, v) => a with { Shadows = v }),
        ("Saturation", a => a.Saturation, (a, v) => a with { Saturation = v }),
        ("Warmth", a => a.Warmth, (a, v) => a with { Warmth = v }),
        ("Tint", a => a.Tint, (a, v) => a with { Tint = v }),
        ("Vignette", a => a.Vignette, (a, v) => a with { Vignette = v }),
    ];

    private static readonly (string Key, SKColor Color)[] PenColors =
    [
        ("ColorRed", new(0xE8, 0x11, 0x23)), ("ColorOrange", new(0xFF, 0x8C, 0x00)), ("ColorYellow", new(0xFF, 0xE6, 0x00)), ("ColorGreen", new(0x16, 0xA3, 0x4A)),
        ("ColorBlue", new(0x00, 0x78, 0xD4)), ("ColorPurple", new(0x88, 0x17, 0x98)), ("ColorBlack", new(0, 0, 0)), ("ColorWhite", new(255, 255, 255)),
    ];

    // In percent of the photo width, one entry per tool: spot, red eye, pen, highlighter.
    private static readonly (double Min, double Max)[] BrushRange = [(0.3, 8), (0.3, 5), (0.1, 3), (0.5, 8)];
    private readonly double[] _brush = [2, 1.5, 0.6, 3];

    private readonly EditHistory _history = new();
    private readonly List<(Slider Slider, Func<EditState, double> Get)> _sliders = [];
    private readonly Slider _retouchSize;
    private readonly Slider _markupSize;
    private ViewerArgs _args = null!;
    private PhotoItem _item = null!;
    private LoadedPhoto? _photo;
    private SKBitmap? _preview;
    private WriteableBitmap? _surface;
    private EditState? _wanted;
    private EditState? _shown;
    private EditState _saved = EditState.None;
    private bool _rendering;
    private bool _closed;
    private bool _syncing;
    private double? _ratio;
    private int _step;
    private List<SKPoint>? _points;
    private uint _pointer;
    private Shapes.Polyline? _line;

    public EditorPage()
    {
        InitializeComponent();
        foreach (var (element, key) in new (FrameworkElement, string)[] { (BackButton, "Back"), (UndoButton, "Undo"), (RedoButton, "Redo"), (ExportButton, "Export"),
            (CropTab, "CropTab"), (AdjustTab, "AdjustTab"), (FilterTab, "FilterTab"), (RetouchTab, "RetouchTab"), (MarkupTab, "MarkupTab"),
            (RotateLeftButton, "RotateLeft"), (RotateRightButton, "RotateRight"), (FlipHorizontalButton, "FlipHorizontal"), (FlipVerticalButton, "FlipVertical"), (ColorGrid, "Color") })
            Label(element, key);
        SaveButton.Content = Strings.Get("SaveCopy");
        AutomationProperties.SetName(SaveButton, Strings.Get("SaveCopy"));
        AutomationProperties.SetName(FilterPanel, Strings.Get("FilterTab"));
        OverwriteItem.Text = Strings.Get("Overwrite");

        RatioBox.Header = Strings.Get("Ratio");
        foreach (var text in new[] { Strings.Get("RatioFree"), Strings.Get("RatioOriginal"), "1:1", "4:3", "16:9" }) RatioBox.Items.Add(text);
        RatioBox.SelectedIndex = 0;
        EditSlider(CropPanel, "Straighten", 45, 0.1, s => s.Straighten, (s, v) => s with { Straighten = v });
        CropPanel.Children.Add(ResetButton(() =>
        {
            RatioBox.SelectedIndex = 0;
            Push(Current with { Mirrored = false, QuarterTurns = 0, Straighten = 0, Crop = CropRect.Full });
        }));
        CropLayer.Changed += crop => Push(Current with { Crop = crop }, "Crop");
        CropLayer.Finished += () => _step++;

        foreach (var (key, get, set) in Sliders)
            EditSlider(AdjustPanel, key, 100, 1, s => get(s.Adjustments), (s, v) => s with { Adjustments = set(s.Adjustments, v) });
        AdjustPanel.Children.Add(ResetButton(() => Push(Current with { Adjustments = new() })));

        foreach (var filter in Enum.GetValues<PhotoFilter>())
        {
            var name = Strings.Get("Filter" + filter);
            var item = new GridViewItem
            {
                Content = new StackPanel
                {
                    Width = 124,
                    Spacing = 4,
                    Padding = new Thickness(0, 0, 0, 4),
                    Children = { new Border { Height = 88 }, new TextBlock { Text = name, HorizontalAlignment = HorizontalAlignment.Center } },
                },
            };
            AutomationProperties.SetName(item, name);
            FilterPanel.Items.Add(item);
        }

        _retouchSize = BrushSlider(RetouchPanel);
        RetouchTool.Items.Add(Strings.Get("Spot"));
        RetouchTool.Items.Add(Strings.Get("RedEye"));
        RetouchTool.SelectedIndex = 0;
        _markupSize = BrushSlider(MarkupPanel);
        MarkupTool.Items.Add(Strings.Get("Pen"));
        MarkupTool.Items.Add(Strings.Get("Highlighter"));
        MarkupTool.SelectedIndex = 0;
        ShowTool(0);
        ShowTool(2);
        foreach (var (key, color) in PenColors)
        {
            var item = new GridViewItem
            {
                Content = new Shapes.Ellipse
                {
                    Width = 28,
                    Height = 28,
                    Margin = new Thickness(6),
                    Fill = new SolidColorBrush(ToXaml(color)),
                    Stroke = (Brush)Application.Current.Resources["ControlStrongStrokeColorDefaultBrush"],
                },
            };
            Label(item, key);
            ColorGrid.Items.Add(item);
        }
        ColorGrid.SelectedIndex = 0;

        Tabs.SelectedItem = CropTab;
        SetReady(false);
    }

    private EditState Current => _history.Current;

    /// <summary>A file is being written; leaving now could lose the result.</summary>
    public bool IsWriting { get; private set; }

    /// <summary>Changes that are in no file yet.</summary>
    public bool HasUnsavedChanges => _history.HasChanges && Current != _saved;

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        _args = (ViewerArgs)e.Parameter;
        _item = _args.Items[_args.Index];
        NameText.Text = _item.Name;
        try
        {
            var photo = await PhotoStore.LoadAsync(_item.Path);
            var preview = await Task.Run(() => PhotoRenderer.Shrink(photo.Pixels, PreviewEdge));
            (_photo, _preview) = (photo, preview);
        }
        catch (Exception)
        {
            Busy.IsActive = false;
            CannotShow.Visibility = Visibility.Visible;
            return;
        }
        if (_closed)
        {
            Release();
            return;
        }
        OverwriteItem.IsEnabled = PhotoStore.FormatOf(_item.Path) is not null && !_photo.Animated;
        SetReady(true);
        Refresh();
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        _closed = true;
        if (!_rendering) Release();
    }

    private void Release()
    {
        _preview?.Dispose();
        _photo?.Dispose();
        (_preview, _photo) = (null, null);
    }

    private static void Label(FrameworkElement element, string key)
    {
        ToolTipService.SetToolTip(element, Strings.Get(key));
        AutomationProperties.SetName(element, Strings.Get(key));
    }

    private void SetReady(bool ready)
    {
        Busy.IsActive = !ready;
        Tools.IsEnabled = PhotoFrame.IsHitTestVisible = ExportButton.IsEnabled = ready;
        if (!ready) CropLayer.EndDrag();
        UpdateButtons(ready);
    }

    private void UpdateButtons(bool ready)
    {
        UndoButton.IsEnabled = ready && _history.CanUndo;
        RedoButton.IsEnabled = ready && _history.CanRedo;
        SaveButton.IsEnabled = ready && _history.HasChanges;
    }

    // ---- Changing and showing the photo

    /// <param name="key">Changes with the same key are one undo step until the pointer lets go.</param>
    private void Push(EditState state, string? key = null)
    {
        if (state == Current) return;
        _history.Push(state, key is null ? null : key + _step);
        Refresh();
    }

    private void Refresh()
    {
        UpdateButtons(true);
        _syncing = true;
        foreach (var (slider, get) in _sliders) slider.Value = get(Current);
        FilterPanel.SelectedIndex = (int)Current.Filter;
        _syncing = false;
        // The crop tab shows the whole photo, so the frame can grow again.
        _wanted = Tabs.SelectedItem == CropTab ? Current with { Crop = CropRect.Full } : Current;
        if (!_rendering) _ = RenderAsync();
    }

    /// <summary>Renders until the newest wanted state is on screen; states in between are skipped.</summary>
    private async Task RenderAsync()
    {
        _rendering = true;
        try
        {
            while (!_closed && _wanted is { } state && _preview is { } preview)
            {
                _wanted = null;
                if (state != _shown)
                {
                    using var photo = await Task.Run(() => PhotoRenderer.Render(preview, state));
                    if (_closed) break;
                    if (_surface is null || _surface.PixelWidth != photo.Width || _surface.PixelHeight != photo.Height)
                        Surface.Source = _surface = new WriteableBitmap(photo.Width, photo.Height);
                    CopyPixels(photo, _surface);
                    _shown = state;
                    LayoutPhoto();
                    // The rendered stroke replaces the one drawn while the pointer was down.
                    if (_points is null) RemoveLine();
                }
                var (width, height) = TurnedSize;
                CropLayer.Ratio = _ratio is { } r ? CropRect.RelativeRatio(r, width, height) : null;
                CropLayer.Show(Current.Crop);
            }
        }
        finally
        {
            _rendering = false;
            if (_closed) Release();
        }
    }

    private static void CopyPixels(SKBitmap from, WriteableBitmap to)
    {
        using (var pixels = to.PixelBuffer.AsStream()) pixels.Write(from.GetPixelSpan());
        to.Invalidate();
    }

    /// <summary>Size of the turned and straightened preview before the crop.</summary>
    private (int Width, int Height) TurnedSize => PhotoRenderer.FrameSize(Current, _preview!.Width, _preview.Height);

    private void Stage_SizeChanged(object sender, SizeChangedEventArgs e) => LayoutPhoto();

    private void LayoutPhoto()
    {
        if (_surface is null) return;
        // The margin leaves room for the crop grips at the photo's edge.
        var scale = Math.Min((Stage.ActualWidth - StageMargin) / _surface.PixelWidth, (Stage.ActualHeight - StageMargin) / _surface.PixelHeight);
        if (scale <= 0) return;
        PhotoFrame.Width = _surface.PixelWidth * scale;
        PhotoFrame.Height = _surface.PixelHeight * scale;
    }

    private void Tabs_SelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        foreach (var (tab, panel) in new (SelectorBarItem, FrameworkElement)[] { (CropTab, CropPanel), (AdjustTab, AdjustPanel), (FilterTab, FilterPanel), (RetouchTab, RetouchPanel), (MarkupTab, MarkupPanel) })
            panel.Visibility = Tabs.SelectedItem == tab ? Visibility.Visible : Visibility.Collapsed;
        CropLayer.Visibility = Tabs.SelectedItem == CropTab ? Visibility.Visible : Visibility.Collapsed;
        DrawLayer.Visibility = Tabs.SelectedItem == RetouchTab || Tabs.SelectedItem == MarkupTab ? Visibility.Visible : Visibility.Collapsed;
        // A hidden layer gets no end event for a stroke or crop drag that is still going on.
        if (_points is not null)
        {
            _points = null;
            RemoveLine();
        }
        CropLayer.EndDrag();
        if (_preview is null) return;
        if (Tabs.SelectedItem == FilterTab) ShowFilters();
        Refresh();
    }

    private static Slider AddSlider(Panel panel, string key, double min, double max, double step, string format)
    {
        var value = new TextBlock { HorizontalAlignment = HorizontalAlignment.Right, Opacity = 0.7 };
        var slider = new Slider { Minimum = min, Maximum = max, StepFrequency = step, SmallChange = step, LargeChange = step * 10, IsThumbToolTipEnabled = false };
        slider.ValueChanged += (_, e) => value.Text = e.NewValue.ToString(format, CultureInfo.CurrentCulture);
        AutomationProperties.SetName(slider, Strings.Get(key));
        panel.Children.Add(new StackPanel { Children = { new Grid { Children = { new TextBlock { Text = Strings.Get(key) }, value } }, slider } });
        slider.Value = Math.Max(0, min);
        value.Text = slider.Value.ToString(format, CultureInfo.CurrentCulture);
        return slider;
    }

    private void EditSlider(Panel panel, string key, double range, double step, Func<EditState, double> get, Func<EditState, double, EditState> set)
    {
        var slider = AddSlider(panel, key, -range, range, step, step < 1 ? "0.0°" : "0");
        slider.ValueChanged += (_, e) =>
        {
            if (!_syncing) Push(set(Current, Math.Round(e.NewValue, 1)), key);
        };
        // Touch and pen raise no PointerCaptureLost at the end of a drag.
        slider.AddHandler(PointerCaptureLostEvent, new PointerEventHandler((_, _) => _step++), handledEventsToo: true);
        slider.AddHandler(PointerReleasedEvent, new PointerEventHandler((_, _) => _step++), handledEventsToo: true);
        _sliders.Add((slider, get));
    }

    private static Button ResetButton(Action reset)
    {
        var button = new Button { Content = Strings.Get("Reset"), HorizontalAlignment = HorizontalAlignment.Stretch };
        button.Click += (_, _) => reset();
        return button;
    }

    private void Undo_Click(object sender, RoutedEventArgs e) => Step(_history.Undo);
    private void Redo_Click(object sender, RoutedEventArgs e) => Step(_history.Redo);

    private void Step(Func<EditState> go)
    {
        go();
        // The restored frame may have another shape than the chosen ratio.
        RatioBox.SelectedIndex = 0;
        Refresh();
    }

    // ---- Crop

    private void RotateLeft_Click(object sender, RoutedEventArgs e) => Turn(Current.RotateLeft());
    private void RotateRight_Click(object sender, RoutedEventArgs e) => Turn(Current.RotateRight());
    private void FlipHorizontal_Click(object sender, RoutedEventArgs e) => Push(Current.FlipHorizontal());
    private void FlipVertical_Click(object sender, RoutedEventArgs e) => Push(Current.FlipVertical());

    private void Turn(EditState turned)
    {
        if (_ratio is { } r) _ratio = 1 / r;
        Push(turned);
    }

    private void Ratio_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_preview is null) return;
        var (width, height) = TurnedSize;
        _ratio = RatioBox.SelectedIndex switch
        {
            1 => (double)width / height,
            2 => 1,
            3 => width >= height ? 4.0 / 3 : 3.0 / 4,
            4 => width >= height ? 16.0 / 9 : 9.0 / 16,
            _ => null,
        };
        if (_ratio is { } r) Push(Current with { Crop = CropRect.Fit(r, width, height) });
        Refresh();
    }

    // ---- Filters

    private async void ShowFilters()
    {
        var state = Current with { Strokes = [] };
        using var small = PhotoRenderer.Shrink(_preview!, 256);
        var thumbs = await Task.Run(() => Enum.GetValues<PhotoFilter>().Select(f => PhotoRenderer.Render(small, state with { Filter = f })).ToList());
        for (var i = 0; i < thumbs.Count; i++)
        {
            using var thumb = thumbs[i];
            var bitmap = new WriteableBitmap(thumb.Width, thumb.Height);
            CopyPixels(thumb, bitmap);
            ((Border)((StackPanel)((GridViewItem)FilterPanel.Items[i]).Content).Children[0]).Background = new ImageBrush { ImageSource = bitmap, Stretch = Stretch.UniformToFill };
        }
    }

    private void Filter_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_syncing && _preview is not null && FilterPanel.SelectedIndex >= 0) Push(Current with { Filter = (PhotoFilter)FilterPanel.SelectedIndex });
    }

    // ---- Retouch and markup

    /// <summary>0 spot, 1 red eye, 2 pen, 3 highlighter.</summary>
    private int Tool => Tabs.SelectedItem == MarkupTab ? 2 + Math.Max(0, MarkupTool.SelectedIndex) : Math.Max(0, RetouchTool.SelectedIndex);

    /// <summary>As a fraction of the photo width.</summary>
    private double BrushWidth => _brush[Tool] / 100;

    private double BrushOnScreen => BrushWidth * _preview!.Width * PhotoFrame.Width / _surface!.PixelWidth;

    private Slider BrushSlider(Panel panel)
    {
        var slider = AddSlider(panel, "BrushSize", 0.1, 8, 0.1, "0.0");
        slider.ValueChanged += (_, e) =>
        {
            if (!_syncing) _brush[Tool] = e.NewValue;
        };
        return slider;
    }

    private void Tool_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        // RadioButtons can report -1 while it moves from one entry to the next.
        if (((RadioButtons)sender).SelectedIndex is >= 0 and var index) ShowTool(ReferenceEquals(sender, MarkupTool) ? 2 + index : index);
    }

    private void ShowTool(int tool)
    {
        var slider = tool < 2 ? _retouchSize : _markupSize;
        _syncing = true;
        slider.Minimum = BrushRange[tool].Min;
        slider.Maximum = BrushRange[tool].Max;
        slider.Value = _brush[tool];
        _syncing = false;
        if (tool < 2) RetouchHint.Text = Strings.Get(tool == 0 ? "SpotHint" : "RedEyeHint");
    }

    private void Draw_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        var point = e.GetCurrentPoint(DrawLayer);
        if (_points is not null || _shown is null || !point.Properties.IsLeftButtonPressed || !DrawLayer.CapturePointer(e.Pointer)) return;
        e.Handled = true;
        RemoveLine();
        _points = [];
        _pointer = e.Pointer.PointerId;
        var retouch = Tool < 2;
        _line = new Shapes.Polyline
        {
            Stroke = new SolidColorBrush(retouch ? Microsoft.UI.Colors.White : ToXaml(PenColor)),
            Opacity = retouch ? 0.5 : Tool == 3 ? 0.6 : 1,
            StrokeThickness = Math.Max(1, BrushOnScreen),
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            StrokeLineJoin = PenLineJoin.Round,
            IsHitTestVisible = false,
        };
        DrawLayer.Children.Add(_line);
        AddPoint(point.Position);
    }

    private void Draw_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (_shown is null) return;
        var at = e.GetCurrentPoint(DrawLayer).Position;
        var size = Math.Max(4, BrushOnScreen);
        Ring.Width = Ring.Height = size;
        Canvas.SetLeft(Ring, at.X - size / 2);
        Canvas.SetTop(Ring, at.Y - size / 2);
        Ring.Visibility = Visibility.Visible;
        if (_points is null || e.Pointer.PointerId != _pointer) return;
        e.Handled = true;
        // Windows reports the newest point first.
        foreach (var point in e.GetIntermediatePoints(DrawLayer).Reverse()) AddPoint(point.Position);
    }

    private void Draw_PointerExited(object sender, PointerRoutedEventArgs e) => Ring.Visibility = Visibility.Collapsed;

    // Touch and pen raise no PointerCaptureLost after PointerReleased, so the first of the end events finishes the stroke.
    private void Draw_PointerEnded(object sender, PointerRoutedEventArgs e)
    {
        if (_points is not { } points || e.Pointer.PointerId != _pointer) return;
        _points = null;
        DrawLayer.ReleasePointerCapture(e.Pointer);
        var width = (float)BrushWidth;
        Push(Tool < 2
            ? Current with { Retouches = [.. Current.Retouches, new Retouch(Tool == 0 ? RetouchKind.Spot : RetouchKind.RedEye, points, width / 2)] }
            : Current with { Strokes = [.. Current.Strokes, new Stroke(points, width, PenColor, Tool == 3)] });
    }

    private void AddPoint(Point at)
    {
        var drawn = _line!.Points;
        if (drawn.Count > 0 && Math.Abs(drawn[^1].X - at.X) + Math.Abs(drawn[^1].Y - at.Y) < 1.5) return;
        drawn.Add(at);
        // A line of one point draws nothing.
        if (drawn.Count == 1) drawn.Add(new Point(at.X + 0.1, at.Y));
        var toOutput = _surface!.PixelWidth / PhotoFrame.Width;
        var source = PhotoRenderer.OutputToSource(_shown!, _preview!.Width, _preview.Height).MapPoint((float)(at.X * toOutput), (float)(at.Y * toOutput));
        _points!.Add(new SKPoint(source.X / _preview.Width, source.Y / _preview.Height));
    }

    private void RemoveLine()
    {
        if (_line is null) return;
        DrawLayer.Children.Remove(_line);
        _line = null;
    }

    private SKColor PenColor => PenColors[Math.Max(0, ColorGrid.SelectedIndex)].Color;

    private static Color ToXaml(SKColor c) => Color.FromArgb(c.Alpha, c.Red, c.Green, c.Blue);

    // ---- Saving

    private void Save_Click(SplitButton sender, SplitButtonClickEventArgs args) => _ = SaveCopyAsync();

    private async Task SaveCopyAsync()
    {
        var format = PhotoStore.FormatOf(_item.Path) ?? PhotoFormat.Jpeg;
        var path = "";
        if (!await WriteAsync(async photo =>
            {
                var content = await EncodeAsync(photo, format, CopyQuality, null);
                path = CopyName.For(_item.Path, Strings.Get("EditedSuffix"), PhotoStore.ExtensionOf(format), File.Exists);
                await PhotoStore.SaveNewAsync(path, content, photo, _item.Taken);
                return true;
            })) return;
        _args.Items.Insert(++_args.Index, _item with { Path = path, Name = Path.GetFileName(path), Size = new FileInfo(path).Length, IsFavorite = false });
        Frame.GoBack();
    }

    private async void Overwrite_Click(object sender, RoutedEventArgs e)
    {
        if (!await PhotoActions.ConfirmAsync(XamlRoot, Strings.Get("OverwriteTitle"), Strings.Format("OverwriteText", _item.Name), Strings.Get("Overwrite"))) return;
        if (!await WriteAsync(async photo => await PhotoStore.ReplaceAsync(_item.Path,
                await EncodeAsync(photo, PhotoStore.FormatOf(_item.Path)!.Value, CopyQuality, null), photo, _item.Taken, App.Window!.Handle))) return;
        _args.Items[_args.Index] = _item with { Size = new FileInfo(_item.Path).Length };
        Frame.GoBack();
    }

    private async void Export_Click(object sender, RoutedEventArgs e)
    {
        var (frameWidth, frameHeight) = PhotoRenderer.FrameSize(Current, _photo!.Pixels.Width, _photo.Pixels.Height);
        var width = Math.Max(1, (int)Math.Round(frameWidth * Current.Crop.Width));
        var height = Math.Max(1, (int)Math.Round(frameHeight * Current.Crop.Height));
        var edges = ExportEdges.Where(x => x < Math.Max(width, height)).ToList();

        var formatBox = new ComboBox { Header = Strings.Get("Format"), HorizontalAlignment = HorizontalAlignment.Stretch, ItemsSource = new[] { "JPEG", "PNG", "WebP" }, SelectedIndex = 0 };
        var sizeBox = new ComboBox { Header = Strings.Get("InfoDimensions"), HorizontalAlignment = HorizontalAlignment.Stretch };
        sizeBox.Items.Add(Strings.Format("SizeOriginal", width, height));
        foreach (var edge in edges)
        {
            var scale = (double)edge / Math.Max(width, height);
            sizeBox.Items.Add($"{Math.Max(1, (int)Math.Round(width * scale))} × {Math.Max(1, (int)Math.Round(height * scale))}");
        }
        sizeBox.SelectedIndex = 0;
        var content = new StackPanel { Width = 320, Spacing = 16, Children = { formatBox } };
        var quality = AddSlider(content, "Quality", 1, 100, 1, "0");
        quality.Value = 90;
        content.Children.Add(sizeBox);
        // PNG is lossless.
        formatBox.SelectionChanged += (_, _) => quality.IsEnabled = formatBox.SelectedIndex != (int)PhotoFormat.Png;
        if (await PhotoActions.ShowAsync(PhotoActions.Dialog(XamlRoot, Strings.Get("Export"), content, Strings.Get("Export"))) != ContentDialogResult.Primary) return;

        var format = (PhotoFormat)formatBox.SelectedIndex;
        var extension = PhotoStore.ExtensionOf(format);
        string? target = null;
        await PhotoActions.TryAsync(XamlRoot, async () =>
        {
            var picker = new Microsoft.Windows.Storage.Pickers.FileSavePicker(App.Window!.AppWindow.Id)
            {
                SuggestedFileName = Path.GetFileNameWithoutExtension(CopyName.For(_item.Path, Strings.Get("EditedSuffix"), extension, File.Exists)),
                SuggestedFolder = Path.GetDirectoryName(_item.Path),
                DefaultFileExtension = extension,
            };
            picker.FileTypeChoices.Add((string)formatBox.SelectedItem, [extension]);
            target = (await picker.PickSaveFileAsync())?.Path;
        });
        if (target is null || _closed) return;

        int? longEdge = sizeBox.SelectedIndex == 0 ? null : edges[sizeBox.SelectedIndex - 1];
        var state = Current;
        if (!await WriteAsync(async photo =>
            {
                var bytes = await EncodeAsync(photo, format, (int)quality.Value, longEdge);
                // Picking the original itself: it goes to the recycle bin here too.
                if (target.Equals(_item.Path, StringComparison.OrdinalIgnoreCase))
                    return await PhotoStore.ReplaceAsync(_item.Path, bytes, photo, _item.Taken, App.Window!.Handle);
                await PhotoStore.ExportAsync(target, bytes, photo, _item.Taken);
                return true;
            })) return;
        _saved = state;
        var show = new HyperlinkButton { Content = Strings.Get("ShowInExplorer") };
        show.Click += (_, _) => ShellFiles.ShowInExplorer(target);
        ExportedBar.Message = Strings.Format("Exported", Path.GetFileName(target));
        ExportedBar.ActionButton = show;
        ExportedBar.IsOpen = true;
    }

    private async Task<byte[]> EncodeAsync(LoadedPhoto photo, PhotoFormat format, int quality, int? longEdge)
    {
        var state = Current;
        using var result = await Task.Run(() =>
        {
            var full = PhotoRenderer.Render(photo.Pixels, state);
            if (longEdge is not { } edge) return full;
            using (full) return PhotoRenderer.Shrink(full, edge);
        });
        if (format == PhotoFormat.WebP && Math.Max(result.Width, result.Height) > PhotoRenderer.WebPMaxEdge)
            throw new InvalidOperationException(Strings.Format("WebPTooLarge", PhotoRenderer.WebPMaxEdge));
        return await PhotoStore.EncodeAsync(result, format, quality, photo);
    }

    /// <summary>Runs <paramref name="write"/> with the page locked; false when nothing was written.</summary>
    private async Task<bool> WriteAsync(Func<LoadedPhoto, Task<bool>> write)
    {
        var written = false;
        IsWriting = true;
        SetReady(false);
        await PhotoActions.TryAsync(XamlRoot, async () => written = await write(_photo!));
        IsWriting = false;
        SetReady(true);
        return written;
    }

    // ---- Leaving

    private void Back_Click(object sender, RoutedEventArgs e) => _ = LeaveAsync();

    private async Task LeaveAsync()
    {
        if (!IsWriting && await ConfirmDiscardAsync() && !_closed) Frame.GoBack();
    }

    /// <summary>True when nothing would be lost, or the user agreed to lose it.</summary>
    public async Task<bool> ConfirmDiscardAsync() => !HasUnsavedChanges
        || await PhotoActions.ConfirmAsync(XamlRoot, Strings.Get("DiscardTitle"), Strings.Format("DiscardText", _item.Name), Strings.Get("Discard"));

    private void Undo_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args) => Shortcut(args, UndoButton.IsEnabled, () => Step(_history.Undo));
    private void Redo_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args) => Shortcut(args, RedoButton.IsEnabled, () => Step(_history.Redo));
    private void Save_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args) => Shortcut(args, SaveButton.IsEnabled, () => _ = SaveCopyAsync());
    private void Back_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args) => Shortcut(args, !IsWriting, () => _ = LeaveAsync());

    private void Shortcut(KeyboardAcceleratorInvokedEventArgs args, bool enabled, Action action)
    {
        if (PhotoActions.IsDialogOpen) return;
        args.Handled = true;
        if (enabled && _points is null) action();
    }
}
