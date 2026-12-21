using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Data;
using Microsoft.UI.Xaml.Media;
using Photodock.Core.Catalog;

namespace Photodock.App;

/// <summary>
/// Date scrollbar for a grid sorted newest first: year labels at the side, the month at the thumb. It replaces the grid's
/// own scrollbar. A position is the index of the photo at the top of the grid.
/// </summary>
public sealed partial class TimelineBar : UserControl
{
    private const double ThumbSize = 20;
    private const double LabelHeight = 16;
    // The grid reports its position for a moment after the user moved the thumb; that must not move the thumb back.
    private static readonly TimeSpan Settle = TimeSpan.FromMilliseconds(500);

    private GridView? _grid;
    private ScrollViewer? _scroller;
    private IReadOnlyList<PhotoItem> _items = [];
    private bool _following;
    private DateTime _movedAt;

    public TimelineBar()
    {
        InitializeComponent();
        AutomationProperties.SetName(Bar, Strings.Get("Timeline"));
        Bar.ThumbToolTipValueConverter = new MonthLabel(this);
    }

    /// <summary>Call after the grid got <paramref name="items"/>. A list within one month needs no timeline.</summary>
    public void Attach(GridView grid, IReadOnlyList<PhotoItem> items)
    {
        _items = items;
        var show = items.Count > 0 && (items[0].Taken.Year, items[0].Taken.Month) != (items[^1].Taken.Year, items[^1].Taken.Month);
        Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        ScrollViewer.SetVerticalScrollBarVisibility(grid, show ? ScrollBarVisibility.Hidden : ScrollBarVisibility.Auto);
        // The first list can arrive before the grid has its scroll viewer.
        if (_grid is null) grid.Loaded += (_, _) => WatchScrolling(grid);
        WatchScrolling(grid);
        _following = true;
        Bar.Maximum = Math.Max(1, items.Count - 1);
        _following = false;
        Follow();
        PlaceYears();
    }

    private void WatchScrolling(GridView grid)
    {
        _grid = grid;
        if (_scroller is not null || Find(grid) is not { } scroller) return;
        _scroller = scroller;
        scroller.ViewChanged += (_, _) => Follow();
        Follow();
    }

    private static ScrollViewer? Find(DependencyObject parent)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if ((child as ScrollViewer ?? Find(child)) is { } found) return found;
        }
        return null;
    }

    /// <summary>Moves the thumb to the photo at the top. Right after a long jump the grid has no visible photos yet; then it asks again.</summary>
    private async void Follow()
    {
        for (var tries = 0; tries < 10 && _items.Count > 0 && _grid?.ItemsPanelRoot is ItemsWrapGrid { FirstVisibleIndex: < 0 }; tries++) await Task.Delay(50);
        if (_grid?.ItemsPanelRoot is not ItemsWrapGrid { FirstVisibleIndex: >= 0 } panel || DateTime.UtcNow - _movedAt < Settle) return;
        _following = true;
        // At the end of the list the thumb is at the end too, although a whole page is visible.
        var atEnd = _scroller is { ScrollableHeight: > 0 } s && s.VerticalOffset >= s.ScrollableHeight - 1;
        Bar.Value = atEnd ? Bar.Maximum : panel.FirstVisibleIndex;
        _following = false;
    }

    private void Bar_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        if (_following || _grid is null || At(e.NewValue) is not { } item) return;
        _movedAt = DateTime.UtcNow;
        _grid.ScrollIntoView(item, ScrollIntoViewAlignment.Leading);
    }

    private PhotoItem? At(double value) => _items.Count == 0 ? null : _items[Math.Clamp((int)value, 0, _items.Count - 1)];

    private void Root_SizeChanged(object sender, SizeChangedEventArgs e) => PlaceYears();

    /// <summary>One label per year at the position of its newest photo; labels that would overlap are left out.</summary>
    private void PlaceYears()
    {
        Years.Children.Clear();
        var travel = ActualHeight - ThumbSize;
        if (Visibility == Visibility.Collapsed || travel <= 0) return;
        var free = double.MinValue;
        for (var i = 0; i < _items.Count; i++)
        {
            if (i > 0 && _items[i].Taken.Year == _items[i - 1].Taken.Year) continue;
            var top = i / Bar.Maximum * travel + (ThumbSize - LabelHeight) / 2;
            if (top < free) continue;
            free = top + LabelHeight + 4;
            var label = new TextBlock
            {
                Text = _items[i].Taken.Year.ToString(CultureInfo.InvariantCulture),
                Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
                Opacity = 0.7,
            };
            Canvas.SetTop(label, top);
            Canvas.SetLeft(label, 8);
            Years.Children.Add(label);
        }
    }

    private sealed partial class MonthLabel(TimelineBar bar) : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, string language) =>
            bar.At((double)value)?.Taken.ToString("MMMM yyyy", CultureInfo.CurrentUICulture) ?? "";

        public object ConvertBack(object value, Type targetType, object parameter, string language) => throw new NotSupportedException();
    }
}
