using System.Globalization;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Navigation;
using Photodock.Core.Catalog;

namespace Photodock.App;

/// <summary>An indexed root folder in the navigation pane.</summary>
public sealed record CatalogFolder(string Path);

/// <summary>The favorites entry in the navigation pane.</summary>
public sealed record FavoritesView;

/// <summary>An album in the navigation pane.</summary>
public sealed record AlbumView(long Id);

/// <summary>Photos of one month, under a "Dezember 2026" header.</summary>
public sealed class PhotoGroup(string header, string shortLabel, IEnumerable<PhotoItem> items) : List<PhotoItem>(items)
{
    public string Header { get; } = header;
    public string Short { get; } = shortLabel;

    public override string ToString() => Header;

    public static List<PhotoGroup> ByMonth(IEnumerable<PhotoItem> newestFirst, CultureInfo culture) =>
        newestFirst.GroupBy(i => new DateTime(i.Taken.Year, i.Taken.Month, 1))
            .Select(g => new PhotoGroup(g.Key.ToString("MMMM yyyy", culture), g.Key.ToString("MMM yyyy", culture), g))
            .ToList();
}

public sealed partial class CatalogPage : Page
{
    private readonly DispatcherQueueTimer _searchDelay;
    /// <summary>What the grid shows: a CatalogFolder, a FavoritesView, an AlbumView, or null for the whole catalog.</summary>
    private object? _view;
    private string? _position;
    private int _shownRevision = -1;
    private IReadOnlyList<PhotoItem> _items = [];
    private int _version;

    public CatalogPage()
    {
        InitializeComponent();
        _searchDelay = DispatcherQueue.CreateTimer();
        _searchDelay.Interval = TimeSpan.FromMilliseconds(300);
        _searchDelay.IsRepeating = false;
        _searchDelay.Tick += (_, _) => _ = ReloadAsync();
        SelectToggle.Content = Strings.Get("Select");
        Loaded += (_, _) =>
        {
            App.CatalogWatcher.Changed += OnCatalogChanged;
            App.Catalog.Edited += OnCatalogChanged;
            App.CatalogWatcher.Indexing += OnIndexing;
            OnIndexing(App.CatalogWatcher.IsIndexing);
            // Changes made while the page was not subscribed: during the first load, or in the full view.
            if (_shownRevision != App.Catalog.Revision) _ = ReloadAsync(keepPosition: true);
        };
        Unloaded += (_, _) =>
        {
            App.CatalogWatcher.Changed -= OnCatalogChanged;
            App.Catalog.Edited -= OnCatalogChanged;
            App.CatalogWatcher.Indexing -= OnIndexing;
        };
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        // Back from the full view: keep the list and the scroll position.
        if (e.NavigationMode == NavigationMode.Back) return;
        _view = e.Parameter;
        SearchBox.Text = "";
        SelectToggle.IsChecked = false;
        ApplySelectionMode();
        _ = ReloadAsync();
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e) => _position = ScrollPosition();

    private Album? CurrentAlbum => _view is AlbumView view ? App.Catalog.Albums.FirstOrDefault(a => a.Id == view.Id) : null;

    public static string FolderLabel(string path) => Path.GetFileName(path) is { Length: > 0 } name ? name : path;

    /// <summary>The top photo and its pixel offset; null at the very top, where new photos should stay in view.</summary>
    private string? ScrollPosition() => Gallery.ItemsPanelRoot is ItemsWrapGrid { FirstVisibleIndex: > 0 }
        ? ListViewPersistenceHelper.GetRelativeScrollPosition(Gallery, i => (i as PhotoItem)?.Path ?? "")
        : null;

    /// <summary>The photo at <paramref name="path"/>, or the one that took its place when it is gone.</summary>
    private static PhotoItem Successor(string path, IReadOnlyList<PhotoItem> before, IReadOnlyList<PhotoItem> now) =>
        now.FirstOrDefault(i => i.Path == path)
        ?? now[Math.Clamp(before.TakeWhile(i => i.Path != path).Count(), 0, now.Count - 1)];

    /// <summary>Loads the list again; <paramref name="keepPosition"/> scrolls back to where the grid was.</summary>
    private async Task ReloadAsync(bool keepPosition = false)
    {
        var version = ++_version;
        _shownRevision = App.Catalog.Revision;
        TitleText.Text = _view switch
        {
            CatalogFolder f => FolderLabel(f.Path),
            FavoritesView => Strings.Get("Favorites"),
            AlbumView => CurrentAlbum?.Name ?? "",
            _ => Strings.Get("Catalog"),
        };
        var culture = CultureInfo.CurrentUICulture;
        var query = SearchParser.Parse(SearchBox.Text, culture);
        var folder = (_view as CatalogFolder)?.Path;
        var favorites = _view is FavoritesView;
        var album = (_view as AlbumView)?.Id;
        var (items, groups) = await Task.Run(() =>
        {
            var items = App.Catalog.Query(query, folder, favorites, album);
            return (items, PhotoGroup.ByMonth(items, culture));
        });
        if (version != _version) return;

        var position = keepPosition ? _position ?? ScrollPosition() : null;
        var before = _items;
        _position = null;
        _items = items;
        Groups.Source = groups;
        Gallery.ItemsSource = Groups.View;
        Timeline.ItemsSource = groups;
        Timeline.Visibility = groups.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        CountText.Text = Strings.Format("ItemCount", items.Count);
        EmptyPanel.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        ShowSelection();
        if (position is null || items.Count == 0) return;
        Gallery.UpdateLayout();
        await ListViewPersistenceHelper.SetRelativeScrollPositionAsync(Gallery, position,
            path => Task.FromResult<object>(Successor(path, before, items)).AsAsyncOperation());
    }

    private void OnCatalogChanged() => DispatcherQueue.TryEnqueue(() => _ = ReloadAsync(keepPosition: true));

    private void OnIndexing(bool running) => DispatcherQueue.TryEnqueue(() =>
        IndexingPanel.Visibility = running ? Visibility.Visible : Visibility.Collapsed);

    private void SearchBox_TextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        if (args.Reason != AutoSuggestionBoxTextChangeReason.UserInput) return;
        _searchDelay.Stop();
        _searchDelay.Start();
    }

    private void SearchBox_QuerySubmitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args)
    {
        _searchDelay.Stop();
        _ = ReloadAsync();
    }

    private void Gallery_ContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        var tile = (Grid)args.ItemContainer.ContentTemplateRoot;
        var image = (Image)tile.Children[0];
        if (args.InRecycleQueue)
        {
            Thumbnails.Clear(image);
            return;
        }
        var item = (PhotoItem)args.Item;
        AutomationProperties.SetName(args.ItemContainer, item.Name);
        tile.Children[1].Visibility = item.IsVideo ? Visibility.Visible : Visibility.Collapsed;
        tile.Children[2].Visibility = item.IsFavorite ? Visibility.Visible : Visibility.Collapsed;
        _ = Thumbnails.LoadAsync(image, item.Path, 256);
    }

    private void Gallery_ItemClick(object sender, ItemClickEventArgs e)
    {
        var item = (PhotoItem)e.ClickedItem;
        Frame.Navigate(typeof(ViewerPage), new ViewerArgs(_items, Math.Max(0, IndexOf(item)), CurrentAlbum));
    }

    private List<PhotoItem> Selected => Gallery.SelectedItems.OfType<PhotoItem>().ToList();

    private void SelectToggle_Click(object sender, RoutedEventArgs e) => ApplySelectionMode();

    private void ApplySelectionMode()
    {
        var on = SelectToggle.IsChecked == true;
        Gallery.SelectionMode = on ? ListViewSelectionMode.Multiple : ListViewSelectionMode.None;
        Gallery.IsItemClickEnabled = !on;
        SelectionButton.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        ShowSelection();
    }

    private void Gallery_SelectionChanged(object sender, SelectionChangedEventArgs e) => ShowSelection();

    private void ShowSelection()
    {
        SelectionButton.Content = Strings.Format("SelectedCount", Gallery.SelectedItems.Count);
        SelectionButton.IsEnabled = Gallery.SelectedItems.Count > 0;
    }

    private void SelectionButton_Click(object sender, RoutedEventArgs e) => Menu(Selected).ShowAt(SelectionButton);

    private void Gallery_ContextRequested(UIElement sender, ContextRequestedEventArgs args)
    {
        // A right-click lands on the tile, the menu key on its container.
        var item = args.OriginalSource is GridViewItem container ? Gallery.ItemFromContainer(container) as PhotoItem
            : (args.OriginalSource as FrameworkElement)?.DataContext as PhotoItem;
        if (item is null) return;
        args.Handled = true;
        var selected = Selected;
        var menu = Menu(selected.Contains(item) ? selected : [item]);
        if (args.TryGetPosition(Gallery, out var point)) menu.ShowAt(Gallery, point);
        else menu.ShowAt((FrameworkElement)args.OriginalSource);
    }

    private MenuFlyout Menu(IReadOnlyList<PhotoItem> items) => PhotoActions.Menu(items, XamlRoot, CurrentAlbum, favorite: true,
        () => _ = PhotoActions.RenameAsync(items[0], XamlRoot), () => _ = PhotoActions.DeleteAsync(items, XamlRoot));

    private int IndexOf(PhotoItem item)
    {
        for (var i = 0; i < _items.Count; i++)
            if (ReferenceEquals(_items[i], item)) return i;
        return -1;
    }

    private void Timeline_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is PhotoGroup { Count: > 0 } group)
            Gallery.ScrollIntoView(group[0], ScrollIntoViewAlignment.Leading);
    }
}
