using System.Globalization;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using Photodock.Core.Catalog;

namespace Photodock.App;

/// <summary>An indexed root folder in the navigation pane.</summary>
public sealed record CatalogFolder(string Path);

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
    private CatalogFolder? _folder;
    private IReadOnlyList<PhotoItem> _items = [];
    private int _version;

    public CatalogPage()
    {
        InitializeComponent();
        _searchDelay = DispatcherQueue.CreateTimer();
        _searchDelay.Interval = TimeSpan.FromMilliseconds(300);
        _searchDelay.IsRepeating = false;
        _searchDelay.Tick += (_, _) => _ = ReloadAsync();
        Loaded += (_, _) =>
        {
            App.CatalogWatcher.Changed += OnCatalogChanged;
            App.CatalogWatcher.Indexing += OnIndexing;
            OnIndexing(App.CatalogWatcher.IsIndexing);
        };
        Unloaded += (_, _) =>
        {
            App.CatalogWatcher.Changed -= OnCatalogChanged;
            App.CatalogWatcher.Indexing -= OnIndexing;
        };
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        // Back from the full view: keep the list and the scroll position.
        if (e.NavigationMode == NavigationMode.Back) return;
        _folder = e.Parameter as CatalogFolder;
        TitleText.Text = _folder is null ? Strings.Get("Catalog") : FolderLabel(_folder.Path);
        SearchBox.Text = "";
        _ = ReloadAsync();
    }

    public static string FolderLabel(string path) => Path.GetFileName(path) is { Length: > 0 } name ? name : path;

    private async Task ReloadAsync()
    {
        var version = ++_version;
        var culture = CultureInfo.CurrentUICulture;
        var query = SearchParser.Parse(SearchBox.Text, culture);
        var folder = _folder?.Path;
        var (items, groups) = await Task.Run(() =>
        {
            var items = App.Catalog.Query(query, folder);
            return (items, PhotoGroup.ByMonth(items, culture));
        });
        if (version != _version) return;

        _items = items;
        Groups.Source = groups;
        Gallery.ItemsSource = Groups.View;
        Timeline.ItemsSource = groups;
        Timeline.Visibility = groups.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        CountText.Text = Strings.Format("ItemCount", items.Count);
        EmptyPanel.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnCatalogChanged() => DispatcherQueue.TryEnqueue(() => _ = ReloadAsync());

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
        _ = Thumbnails.LoadAsync(image, item.Path, 256);
    }

    private void Gallery_ItemClick(object sender, ItemClickEventArgs e)
    {
        var item = (PhotoItem)e.ClickedItem;
        Frame.Navigate(typeof(ViewerPage), new ViewerArgs(_items, Math.Max(0, IndexOf(item))));
    }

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
