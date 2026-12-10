using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Navigation;
using Photodock.Core.Catalog;
using Windows.Media.Core;

namespace Photodock.App;

/// <summary>The list the full view pages through, and where it starts.</summary>
public sealed record ViewerArgs(IReadOnlyList<PhotoItem> Items, int Index);

/// <summary>Full view: one photo fitted to the window (zoom with Ctrl+wheel, pinch or double-tap), videos play; filmstrip below.</summary>
public sealed partial class ViewerPage : Page
{
    private IReadOnlyList<PhotoItem> _items = [];
    private int _index = -1;

    public ViewerPage()
    {
        InitializeComponent();
        foreach (var (button, key) in new[] { (BackButton, "Back"), (PreviousButton, "Previous"), (NextButton, "Next") })
        {
            ToolTipService.SetToolTip(button, Strings.Get(key));
            AutomationProperties.SetName(button, Strings.Get(key));
        }
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        var args = (ViewerArgs)e.Parameter;
        _items = args.Items;
        Filmstrip.ItemsSource = _items;
        Show(args.Index);
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        StopVideo();
        Photo.Source = null;
    }

    private void Show(int index)
    {
        if (index < 0 || index >= _items.Count) return;
        _index = index;
        var item = _items[index];
        NameText.Text = item.Name;
        PositionText.Text = $"{index + 1} / {_items.Count}";
        PreviousButton.IsEnabled = index > 0;
        NextButton.IsEnabled = index < _items.Count - 1;
        CannotShow.Visibility = Visibility.Collapsed;
        StopVideo();
        Zoomer.ChangeView(0, 0, 1, disableAnimation: true);

        // Opening a cloud-only file here downloads it, as in Explorer; the grid never does.
        if (item.IsVideo)
        {
            Photo.Source = null;
            Zoomer.Visibility = Visibility.Collapsed;
            Video.Visibility = Visibility.Visible;
            Video.Source = MediaSource.CreateFromUri(new Uri(item.Path));
        }
        else
        {
            Video.Visibility = Visibility.Collapsed;
            Zoomer.Visibility = Visibility.Visible;
            Photo.Source = new BitmapImage(new Uri(item.Path));
        }

        if (Filmstrip.SelectedIndex != index) Filmstrip.SelectedIndex = index;
        Filmstrip.ScrollIntoView(item);
    }

    private void StopVideo()
    {
        Video.MediaPlayer?.Pause();
        Video.Source = null;
    }

    private void Photo_ImageOpened(object sender, RoutedEventArgs e) => CannotShow.Visibility = Visibility.Collapsed;

    private void Photo_ImageFailed(object sender, ExceptionRoutedEventArgs e) => CannotShow.Visibility = Visibility.Visible;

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

    private void Previous_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        Show(_index - 1);
    }

    private void Next_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        Show(_index + 1);
    }

    private void Back_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        GoBack();
    }

    private void GoBack()
    {
        if (Frame.CanGoBack) Frame.GoBack();
    }
}
