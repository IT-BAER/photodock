using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Navigation;
using Photodock.Core.Catalog;

namespace Photodock.App;

/// <summary>"Dieser PC": drives and folders straight from disk, without adding them to the catalog.</summary>
public sealed partial class ComputerPage : Page
{
    /// <summary>The shown folder; null shows the drives.</summary>
    private string? _path;
    private IReadOnlyList<PhotoItem> _items = [];
    private int _version;

    public ComputerPage() => InitializeComponent();

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        // Back from the full view: same folder, but photos may have been edited, renamed or deleted there.
        if (e.NavigationMode != NavigationMode.Back) _path = null;
        _ = LoadAsync();
    }

    private async Task LoadAsync()
    {
        var version = ++_version;
        var path = _path;
        Busy.IsActive = true;
        FolderContent content;
        string? error = null;
        try
        {
            content = await Task.Run(() => path is null ? new FolderContent(FolderBrowser.Drives(), []) : FolderBrowser.List(path));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            content = new FolderContent([], []);
            error = $"{Strings.Get("FolderFailed")}\n{e.Message}";
        }
        if (version != _version) return;

        Busy.IsActive = false;
        var crumbs = new List<FolderEntry> { new("", Strings.Get("ThisPc")) };
        if (path is not null) crumbs.AddRange(FolderBrowser.Parents(path).Select(p => new FolderEntry(p, CatalogPage.FolderLabel(p))));
        Crumbs.ItemsSource = crumbs.Select(c => new Crumb(c)).ToList();
        CountText.Text = path is null || error is not null ? "" : Strings.Format("FolderCount", content.Folders.Count, content.Items.Count);

        // An unchanged list keeps its scroll position.
        var shown = content.Folders.Cast<object>().Concat(content.Items).ToList();
        if (Gallery.ItemsSource is not List<object> old || !old.SequenceEqual(shown))
        {
            _items = content.Items;
            Gallery.ItemsSource = shown;
        }
        Message.Text = error ?? Strings.Get("FolderEmpty");
        Message.Visibility = shown.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Open(string? path)
    {
        _path = path;
        _ = LoadAsync();
    }

    private void Crumbs_ItemClicked(BreadcrumbBar sender, BreadcrumbBarItemClickedEventArgs args) =>
        Open(((Crumb)args.Item).Entry.Path is { Length: > 0 } path ? path : null);

    private void Gallery_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is FolderEntry folder) Open(folder.Path);
        else if (e.ClickedItem is PhotoItem photo)
            Frame.Navigate(typeof(ViewerPage), new ViewerArgs(_items, _items.TakeWhile(i => !ReferenceEquals(i, photo)).Count(), null));
    }

    private void Gallery_ContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        var tile = (Grid)args.ItemContainer.ContentTemplateRoot;
        var image = (Image)tile.Children[0];
        Thumbnails.Clear(image);
        if (args.InRecycleQueue) return;
        var folder = args.Item as FolderEntry;
        var photo = args.Item as PhotoItem;
        var name = folder?.Name ?? photo!.Name;
        AutomationProperties.SetName(args.ItemContainer, name);
        ToolTipService.SetToolTip(tile, name);
        tile.Children[1].Visibility = photo is { IsVideo: true } ? Visibility.Visible : Visibility.Collapsed;
        var label = (StackPanel)tile.Children[2];
        label.Visibility = folder is not null ? Visibility.Visible : Visibility.Collapsed;
        ((TextBlock)label.Children[1]).Text = folder?.Name ?? "";
        if (photo is not null) _ = Thumbnails.LoadAsync(image, photo.Path, 256);
    }

    private void Gallery_ContextRequested(UIElement sender, ContextRequestedEventArgs args)
    {
        // A right-click lands on the tile, the menu key on its container.
        var item = args.OriginalSource is GridViewItem container ? Gallery.ItemFromContainer(container) as PhotoItem
            : (args.OriginalSource as FrameworkElement)?.DataContext as PhotoItem;
        if (item is null) return;
        args.Handled = true;
        var menu = PhotoActions.Menu([item], XamlRoot, null, favorite: true,
            () => _ = ThenReloadAsync(PhotoActions.RenameAsync(item, XamlRoot)), () => _ = ThenReloadAsync(PhotoActions.DeleteAsync([item], XamlRoot)));
        if (args.TryGetPosition(Gallery, out var point)) menu.ShowAt(Gallery, point);
        else menu.ShowAt((FrameworkElement)args.OriginalSource);
    }

    private async Task ThenReloadAsync(Task action)
    {
        await action;
        await LoadAsync();
    }

    private void Up_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        if (_path is not null && !PhotoActions.IsDialogOpen) Open(Path.GetDirectoryName(_path));
    }

    private void Refresh_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        if (!PhotoActions.IsDialogOpen) _ = LoadAsync();
    }

    /// <summary>The breadcrumb bar shows <see cref="ToString"/>.</summary>
    private sealed class Crumb(FolderEntry entry)
    {
        public FolderEntry Entry { get; } = entry;
        public override string ToString() => Entry.Name;
    }
}
