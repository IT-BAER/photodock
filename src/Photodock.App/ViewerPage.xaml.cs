using System.Collections.ObjectModel;
using System.Globalization;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Navigation;
using Photodock.Core.Catalog;
using Photodock.Device;
using Windows.Media.Core;

namespace Photodock.App;

/// <summary>
/// The list the full view pages through, the shown position, and the album it belongs to, if any. Coming back from the
/// editor builds the page again from this object, so it always holds the current state.
/// </summary>
public sealed class ViewerArgs(IReadOnlyList<PhotoItem> items, int index, Album? album)
{
    public ObservableCollection<PhotoItem> Items { get; } = new(items);
    public int Index { get; set; } = index;
    public Album? Album { get; } = album;
}

/// <summary>
/// Full view: one photo fitted to the window (zoom with Ctrl+wheel, pinch or double-tap), videos play; filmstrip below.
/// The slideshow is the same page in full screen without its controls.
/// </summary>
public sealed partial class ViewerPage : Page
{
    private static readonly TimeSpan SlideTime = TimeSpan.FromSeconds(5);
    private static bool _showInfo;

    private readonly DispatcherQueueTimer _slideTimer;
    private ViewerArgs _args = null!;
    private ObservableCollection<PhotoItem> _items = [];
    private bool _deleting;
    private Album? _album;
    private int _index = -1;
    private bool _slideshow;
    private bool _videoEvents;

    public ViewerPage()
    {
        InitializeComponent();
        foreach (var (button, key) in new[] { (BackButton, "Back"), (EditButton, "Edit"), (PreviousButton, "Previous"), (NextButton, "Next"),
            (SlideshowButton, "Slideshow"), (DeleteButton, "Delete"), (MoreButton, "More") })
            Label(button, key);
        Label(InfoButton, "Info");
        _slideTimer = DispatcherQueue.CreateTimer();
        _slideTimer.Interval = SlideTime;
        _slideTimer.IsRepeating = false;
        _slideTimer.Tick += (_, _) => NextSlide();
    }

    private static void Label(FrameworkElement button, string key)
    {
        ToolTipService.SetToolTip(button, Strings.Get(key));
        AutomationProperties.SetName(button, Strings.Get(key));
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        _args = (ViewerArgs)e.Parameter;
        _items = _args.Items;
        _album = _args.Album;
        Filmstrip.ItemsSource = _items;
        InfoButton.IsChecked = _showInfo;
        InfoPanel.Visibility = _showInfo ? Visibility.Visible : Visibility.Collapsed;
        Show(_args.Index);
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        StopSlideshow();
        CloseFile();
    }

    private void Show(int index)
    {
        if (index < 0 || index >= _items.Count) return;
        _index = _args.Index = index;
        var item = _items[index];
        NameText.Text = item.Name;
        PositionText.Text = $"{index + 1} / {_items.Count}";
        EditButton.Visibility = item.IsVideo ? Visibility.Collapsed : Visibility.Visible;
        FavoriteButton.Visibility = App.Catalog.Covers(item.Path) ? Visibility.Visible : Visibility.Collapsed;
        PreviousButton.IsEnabled = index > 0;
        NextButton.IsEnabled = index < _items.Count - 1;
        CannotShow.Visibility = Visibility.Collapsed;
        ShowFavorite();
        if (_showInfo) _ = ShowInfoAsync(item);
        _slideTimer.Stop();
        StopVideo();
        Zoomer.ChangeView(0, 0, 1, disableAnimation: true);

        // Opening a cloud-only file here downloads it, as in Explorer; the grid never does.
        if (item.IsVideo)
        {
            Photo.Source = null;
            Zoomer.Visibility = Visibility.Collapsed;
            Video.Visibility = Visibility.Visible;
            Video.Source = MediaSource.CreateFromUri(new Uri(item.Path));
            WatchVideoEnd();
        }
        else
        {
            Video.Visibility = Visibility.Collapsed;
            Zoomer.Visibility = Visibility.Visible;
            // The image cache goes by path and would show the old photo after the editor replaced it.
            Photo.Source = new BitmapImage { CreateOptions = BitmapCreateOptions.IgnoreImageCache, UriSource = new Uri(item.Path) };
        }

        if (Filmstrip.SelectedIndex != index) Filmstrip.SelectedIndex = index;
        Filmstrip.ScrollIntoView(item);
    }

    private void StopVideo()
    {
        Video.MediaPlayer?.Pause();
        Video.Source = null;
    }

    /// <summary>Lets go of the shown file, so Windows can move or delete it.</summary>
    private void CloseFile()
    {
        StopVideo();
        Photo.Source = null;
    }

    private void Photo_ImageOpened(object sender, RoutedEventArgs e)
    {
        CannotShow.Visibility = Visibility.Collapsed;
        if (_slideshow) _slideTimer.Start();
    }

    private void Photo_ImageFailed(object sender, ExceptionRoutedEventArgs e)
    {
        CannotShow.Visibility = Visibility.Visible;
        if (_slideshow) _slideTimer.Start();
    }

    private void ShowFavorite()
    {
        var on = App.Catalog.IsFavorite(_items[_index].Path);
        FavoriteIcon.Glyph = on ? "\uEB52" : "\uEB51";
        Label(FavoriteButton, on ? "RemoveFavorite" : "AddFavorite");
    }

    private void Favorite_Click(object sender, RoutedEventArgs e)
    {
        var path = _items[_index].Path;
        App.Save(() => App.Catalog.SetFavorite([path], !App.Catalog.IsFavorite(path)));
        ShowFavorite();
    }

    private void Info_Click(object sender, RoutedEventArgs e)
    {
        _showInfo = InfoButton.IsChecked == true;
        InfoPanel.Visibility = _showInfo ? Visibility.Visible : Visibility.Collapsed;
        if (_showInfo) _ = ShowInfoAsync(_items[_index]);
    }

    private async Task ShowInfoAsync(PhotoItem item)
    {
        PhotoDetails? d = null;
        try
        {
            d = await ShellFiles.ReadDetailsAsync(item.Path);
        }
        catch (Exception)
        {
            // Deleted or unreadable file: the catalog data is still shown.
        }
        if (_index < 0 || !ReferenceEquals(_items[_index], item)) return;

        var culture = CultureInfo.CurrentCulture;
        InfoRows.Children.Clear();
        void Row(string key, string? value)
        {
            if (string.IsNullOrEmpty(value)) return;
            InfoRows.Children.Add(new StackPanel
            {
                Children =
                {
                    new TextBlock { Text = Strings.Get(key), Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"], Opacity = 0.7 },
                    new TextBlock { Text = value, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true },
                },
            });
        }
        Row("Name", item.Name);
        Row("InfoDate", item.Taken.ToString("f", culture));
        Row("InfoCamera", d?.Camera ?? item.Camera);
        Row("InfoExposure", ExposureText(d, culture));
        Row("InfoDimensions", d is { Width: { } w, Height: { } h } ? $"{w} × {h}" : null);
        Row("InfoDuration", d?.Duration is { } t ? t.ToString(t.TotalHours >= 1 ? @"h\:mm\:ss" : @"m\:ss", culture) : null);
        Row("InfoSize", item.Size >= 1024 * 1024 ? string.Format(culture, "{0:N1} MB", item.Size / 1048576.0) : string.Format(culture, "{0:N0} KB", Math.Ceiling(item.Size / 1024.0)));
        Row("InfoPosition", d is { Latitude: { } lat, Longitude: { } lon } ? PhotoFile.PositionText(lat, lon, CultureInfo.CurrentUICulture) : null);
        Row("InfoFolder", item.Folder);
    }

    /// <summary>"f/1,8 · 1/120 s · ISO 200 · 6 mm", without the parts the file does not have.</summary>
    private static string ExposureText(PhotoDetails? d, CultureInfo culture)
    {
        var parts = new List<string>();
        if (d?.FNumber is { } f) parts.Add(string.Format(culture, "f/{0:0.#}", f));
        if (d?.ExposureSeconds is > 0 and var s) parts.Add(s < 0.5 ? $"1/{Math.Round(1 / s)} s" : string.Format(culture, "{0:0.#} s", s));
        if (d?.Iso is { } iso) parts.Add($"ISO {iso}");
        if (d?.FocalLength is { } mm) parts.Add(string.Format(culture, "{0:0.#} mm", mm));
        return string.Join(" · ", parts);
    }

    private void More_Click(object sender, RoutedEventArgs e) =>
        PhotoActions.Menu([_items[_index]], XamlRoot, _album, favorite: false, () => _ = RenameAsync(), () => _ = DeleteAsync()).ShowAt(MoreButton);

    private void Delete_Click(object sender, RoutedEventArgs e) => _ = DeleteAsync();

    private async Task DeleteAsync()
    {
        if (_deleting) return;
        _deleting = true;
        try
        {
            var item = _items[_index];
            var gone = await PhotoActions.DeleteAsync([item], XamlRoot, CloseFile);
            // The user may have moved on to another photo or page meanwhile.
            var shown = _items[_index];
            if (gone.Count > 0)
            {
                var at = _items.IndexOf(item);
                _index = -1;
                _items.RemoveAt(at);
                if (!IsLoaded) return;
                if (_items.Count == 0) GoBack();
                else Show(ReferenceEquals(shown, item) ? Math.Min(at, _items.Count - 1) : _items.IndexOf(shown));
            }
            else if (IsLoaded && Photo.Source is null && Video.Source is null) Show(_index);
        }
        finally
        {
            _deleting = false;
        }
    }

    private async Task RenameAsync()
    {
        if (_deleting) return;
        var at = _index;
        var item = _items[at];
        var path = await PhotoActions.RenameAsync(item, XamlRoot, CloseFile);
        if (path is not null)
        {
            _index = -1;
            _items[at] = item with { Path = path, Name = Path.GetFileName(path) };
        }
        if (path is not null || (Photo.Source is null && Video.Source is null)) Show(at);
    }

    private void Edit_Click(object sender, RoutedEventArgs e) => Edit();

    private void Edit()
    {
        if (!_deleting && !_items[_index].IsVideo) Frame.Navigate(typeof(EditorPage), _args);
    }

    private void Slideshow_Click(object sender, RoutedEventArgs e) => StartSlideshow();

    private void StartSlideshow()
    {
        if (_slideshow) return;
        _slideshow = true;
        // The focused button is about to disappear; without a focused element no shortcut (Esc) would arrive.
        IsTabStop = true;
        Focus(FocusState.Programmatic);
        SetChrome(Visibility.Collapsed);
        App.Window?.SetFullScreen(true);
        Show(_index);
    }

    private void StopSlideshow()
    {
        if (!_slideshow) return;
        _slideshow = false;
        _slideTimer.Stop();
        App.Window?.SetFullScreen(false);
        SetChrome(Visibility.Visible);
        IsTabStop = false;
        SlideshowButton.Focus(FocusState.Programmatic);
    }

    private void SetChrome(Visibility visibility)
    {
        var on = visibility == Visibility.Visible;
        Header.Visibility = Filmstrip.Visibility = PreviousButton.Visibility = NextButton.Visibility = visibility;
        InfoPanel.Visibility = on && _showInfo ? Visibility.Visible : Visibility.Collapsed;
        Layout.Padding = on ? new Thickness(12, 8, 12, 12) : new Thickness(0);
        Layout.RowSpacing = on ? 8 : 0;
        Layout.Background = on ? null : new SolidColorBrush(Colors.Black);
        Video.AreTransportControlsEnabled = on;
    }

    /// <summary>The next photo; after the last one the slideshow starts again.</summary>
    private void NextSlide()
    {
        if (_slideshow && _items.Count > 1) Show((_index + 1) % _items.Count);
    }

    /// <summary>In a slideshow a video plays to its end; the player exists only after the first video was opened.</summary>
    private void WatchVideoEnd()
    {
        if (_videoEvents || Video.MediaPlayer is not { } player) return;
        _videoEvents = true;
        player.MediaEnded += (_, _) => DispatcherQueue.TryEnqueue(NextSlide);
        player.MediaFailed += (_, _) => DispatcherQueue.TryEnqueue(() =>
        {
            CannotShow.Visibility = Visibility.Visible;
            if (_slideshow) _slideTimer.Start();
        });
    }

    private void Stage_Tapped(object sender, TappedRoutedEventArgs e) => StopSlideshow();

    /// <summary>Zoom factor 1 is "fit to window"; small photos stay at their own size.</summary>
    private void Zoomer_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        Photo.MaxWidth = e.NewSize.Width;
        Photo.MaxHeight = e.NewSize.Height;
    }

    private void Zoomer_DoubleTapped(object sender, DoubleTappedRoutedEventArgs e) =>
        Zoomer.ChangeView(null, null, Zoomer.ZoomFactor > 1.01f ? 1f : 2f);

    private void Filmstrip_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (Filmstrip.SelectedIndex >= 0 && Filmstrip.SelectedIndex != _index) Show(Filmstrip.SelectedIndex);
    }

    private void Filmstrip_ContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        var image = (Image)((Grid)args.ItemContainer.ContentTemplateRoot).Children[0];
        if (args.InRecycleQueue)
        {
            Thumbnails.Clear(image);
            return;
        }
        var item = (PhotoItem)args.Item;
        AutomationProperties.SetName(args.ItemContainer, item.Name);
        _ = Thumbnails.LoadAsync(image, item.Path, 96);
    }

    private void Previous_Click(object sender, RoutedEventArgs e) => Show(_index - 1);
    private void Next_Click(object sender, RoutedEventArgs e) => Show(_index + 1);
    private void Back_Click(object sender, RoutedEventArgs e) => GoBack();

    private void Delete_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args) => Shortcut(args, () => _ = DeleteAsync());
    private void Rename_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args) => Shortcut(args, () => _ = RenameAsync());
    private void Slideshow_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args) => Shortcut(args, StartSlideshow);
    private void Edit_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args) => Shortcut(args, Edit);
    private void Copy_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args) =>
        Shortcut(args, () => _ = PhotoActions.CopyAsync([_items[_index]], XamlRoot));

    /// <summary>File shortcuts do nothing during the slideshow; an open dialog keeps its keys.</summary>
    private void Shortcut(KeyboardAcceleratorInvokedEventArgs args, Action action)
    {
        if (PhotoActions.IsDialogOpen || _slideshow) return;
        args.Handled = true;
        action();
    }

    private void Previous_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (PhotoActions.IsDialogOpen) return;
        args.Handled = true;
        Show(_index - 1);
    }

    private void Next_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (PhotoActions.IsDialogOpen) return;
        args.Handled = true;
        Show(_index + 1);
    }

    private void Back_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (PhotoActions.IsDialogOpen) return;
        args.Handled = true;
        if (_slideshow) StopSlideshow();
        else GoBack();
    }

    private void GoBack()
    {
        if (Frame.CanGoBack) Frame.GoBack();
    }
}
