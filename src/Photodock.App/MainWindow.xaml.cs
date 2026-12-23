using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Photodock.Core.Catalog;
using Photodock.Device;

namespace Photodock.App;

public sealed partial class MainWindow : Window
{
    private readonly IDisposable _phoneWatch;
    private readonly SemaphoreSlim _refreshGate = new(1, 1);
    private static readonly TimeSpan RequestTime = TimeSpan.FromSeconds(30);
    private string? _requestedPhoneId;
    private string? _offeredPhoneId;
    private DateTime _requestedAt;
    private bool _requestWaits;
    private static readonly TimeSpan StopTime = TimeSpan.FromSeconds(10);
    private DateTime? _stoppingSince;
    private bool _closed;
    private AppWindowPresenter? _windowed;

    public nint Handle => WinRT.Interop.WindowNative.GetWindowHandle(this);

    public MainWindow()
    {
        InitializeComponent();
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "Photodock.ico"));

        _phoneWatch = PhoneImport.WatchPhones(id => DispatcherQueue.TryEnqueue(() => _ = RefreshPhonesAsync()));
        Closed += (_, _) =>
        {
            _closed = true;
            _phoneWatch.Dispose();
        };
        AppWindow.Closing += AppWindow_Closing;
        ContentFrame.Navigated += (_, _) =>
        {
            _offeredPhoneId = null;
            // The editor is left only through its own buttons, so unsaved changes cannot get lost by a click in the pane.
            Nav.IsPaneVisible = ContentFrame.Content is not EditorPage;
            if (_requestedPhoneId is null) return;
            // The request waited for the page before, so its time starts now.
            if (_requestWaits && ContentFrame.Content is not EditorPage) _requestedAt = DateTime.UtcNow;
            _ = RefreshPhonesAsync();
        };
        FavoritesItem.Tag = new FavoritesView();
        NewAlbumItem.Content = Strings.Get("NewAlbum");
        App.Catalog.Edited += () => DispatcherQueue.TryEnqueue(RefreshAlbums);
        RefreshAlbums();
        RefreshFolders();
        ShowCatalog();
        _ = RefreshPhonesAsync();
        // A dialog needs the loaded window.
        Nav.Loaded += (_, _) => _ = PhotoActions.OfferUnfinishedAsync(Nav.XamlRoot);
    }

    private IEnumerable<NavigationViewItem> FolderItems => Nav.MenuItems.OfType<NavigationViewItem>().Where(i => i.Tag is CatalogFolder);

    /// <summary>One entry per indexed root, above "Ordner hinzufügen"; right-click removes it from the catalog.</summary>
    public void RefreshFolders()
    {
        foreach (var old in FolderItems.ToList()) Nav.MenuItems.Remove(old);
        var at = Nav.MenuItems.IndexOf(AddFolderItem);
        foreach (var root in App.Catalog.Roots)
        {
            var item = new NavigationViewItem { Content = CatalogPage.FolderLabel(root), Icon = new FontIcon { Glyph = "" }, Tag = new CatalogFolder(root) };
            ToolTipService.SetToolTip(item, root);
            var remove = new MenuFlyoutItem { Text = Strings.Get("RemoveFolder"), Icon = new FontIcon { Glyph = "" } };
            remove.Click += (_, _) => RemoveFolder(root);
            item.ContextFlyout = new MenuFlyout { Items = { remove } };
            Nav.MenuItems.Insert(at++, item);
        }
    }

    /// <summary>One entry per album under "Alben"; right-click renames or deletes it. Kept entries stay selected.</summary>
    private void RefreshAlbums()
    {
        var albums = App.Catalog.Albums;
        var entries = AlbumsItem.MenuItems.OfType<NavigationViewItem>().Where(i => i.Tag is AlbumView).ToDictionary(i => ((AlbumView)i.Tag).Id);
        if ((Nav.SelectedItem as NavigationViewItem)?.Tag is AlbumView shown && albums.All(a => a.Id != shown.Id)) ShowCatalog();
        foreach (var (id, entry) in entries)
            if (albums.All(a => a.Id != id)) AlbumsItem.MenuItems.Remove(entry);
        for (var i = 0; i < albums.Count; i++)
        {
            var entry = entries.GetValueOrDefault(albums[i].Id) ?? AlbumEntry(albums[i]);
            entry.Content = albums[i].Name;
            if (AlbumsItem.MenuItems.IndexOf(entry) == i) continue;
            // New, or sorted elsewhere after a rename; removing an entry also deselects it.
            var selected = ReferenceEquals(Nav.SelectedItem, entry);
            AlbumsItem.MenuItems.Remove(entry);
            AlbumsItem.MenuItems.Insert(i, entry);
            if (selected) Nav.SelectedItem = entry;
        }
    }

    private NavigationViewItem AlbumEntry(Album album)
    {
        var rename = new MenuFlyoutItem { Text = Strings.Get("Rename"), Icon = new FontIcon { Glyph = "\uE8AC" } };
        var delete = new MenuFlyoutItem { Text = Strings.Get("DeleteAlbum"), Icon = new FontIcon { Glyph = "\uE74D" } };
        // Looked up on click: name and count may have changed since the entry was made.
        Album? Current() => App.Catalog.Albums.FirstOrDefault(a => a.Id == album.Id);
        rename.Click += (_, _) => { if (Current() is { } a) _ = PhotoActions.RenameAlbumAsync(a, Content.XamlRoot); };
        delete.Click += (_, _) => { if (Current() is { } a) _ = PhotoActions.DeleteAlbumAsync(a, Content.XamlRoot); };
        return new NavigationViewItem
        {
            Content = album.Name,
            Icon = new FontIcon { Glyph = "\uE7AA" },
            Tag = new AlbumView(album.Id),
            ContextFlyout = new MenuFlyout { Items = { rename, delete } },
        };
    }

    private async Task NewAlbumAsync()
    {
        if (await PhotoActions.CreateAlbumAsync(Content.XamlRoot) is not { } album) return;
        RefreshAlbums();
        Nav.SelectedItem = AlbumsItem.MenuItems.OfType<NavigationViewItem>().FirstOrDefault(i => i.Tag is AlbumView v && v.Id == album.Id);
    }

    private async Task AddFolderAsync()
    {
        var picker = new Microsoft.Windows.Storage.Pickers.FolderPicker(AppWindow.Id);
        if (await picker.PickSingleFolderAsync() is not { } result) return;
        App.Save(() =>
        {
            if (!App.Catalog.AddRoot(result.Path)) return;
            App.CatalogWatcher.Sync();
            RefreshFolders();
        });
        // Already indexed (itself or a parent): show that entry instead.
        var path = Path.TrimEndingDirectorySeparator(result.Path);
        Nav.SelectedItem = FolderItems.FirstOrDefault(i => ((CatalogFolder)i.Tag).Path is var p
            && (path.Equals(p, StringComparison.OrdinalIgnoreCase) || path.StartsWith(p.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase)))
            ?? Nav.SelectedItem;
    }

    private void RemoveFolder(string root)
    {
        var wasSelected = (Nav.SelectedItem as NavigationViewItem)?.Tag is CatalogFolder f && f.Path == root;
        App.Save(() => App.Catalog.RemoveRoot(root));
        App.CatalogWatcher.Sync();
        RefreshFolders();
        if (wasSelected) ShowCatalog();
    }

    private void Nav_ItemInvoked(NavigationView sender, NavigationViewItemInvokedEventArgs args)
    {
        if (ReferenceEquals(args.InvokedItemContainer, AddFolderItem)) _ = AddFolderAsync();
        else if (ReferenceEquals(args.InvokedItemContainer, NewAlbumItem)) _ = NewAlbumAsync();
        // A click on the entry that is already selected leaves the full view.
        else if (ContentFrame.Content is ViewerPage && ContentFrame.CanGoBack
            && ReferenceEquals(args.InvokedItemContainer, Nav.SelectedItem)) ContentFrame.GoBack();
    }

    private IEnumerable<NavigationViewItem> PhoneItems => Nav.MenuItems.OfType<NavigationViewItem>().Where(i => i.Tag is Phone);

    public async Task RefreshPhonesAsync()
    {
        // Device events arrive in bursts; one refresh at a time keeps the list free of duplicates.
        await _refreshGate.WaitAsync();
        try
        {
            var phones = await PhoneImport.FindPhonesAsync();

            foreach (var gone in PhoneItems.Where(i => phones.All(p => p.Id != ((Phone)i.Tag).Id)).ToList())
                Nav.MenuItems.Remove(gone);
            foreach (var phone in phones.Where(p => PhoneItems.All(i => ((Phone)i.Tag).Id != p.Id)))
                Nav.MenuItems.Add(new NavigationViewItem { Content = phone.DisplayName, Icon = new FontIcon { Glyph = "" }, Tag = phone });

            // A running import ends by itself without the phone and shows on its page what was copied.
            var importing = ContentFrame.Content is ImportPage { IsImporting: true };
            (ContentFrame.Content as ImportPage)?.OfferPhone(importing ? null : phones.FirstOrDefault(p => p.Id == _offeredPhoneId));
            // Not by the selected entry: that is gone when the page stayed open for a message before.
            if (!importing && ContentFrame.Content is ImportPage { StaysOpen: false } page && phones.All(p => p.Id != page.PhoneId)) ShowCatalog();
            // A toast asked for this phone; it may show up here a moment after the agent saw it.
            // During an import or while a photo is being edited the request waits. An old one must not move the user away when the phone comes back later.
            _requestWaits = _requestedPhoneId is not null && (importing || ContentFrame.Content is EditorPage);
            if (!_requestWaits && DateTime.UtcNow - _requestedAt > RequestTime) _requestedPhoneId = null;
            if (_requestedPhoneId is not null && !_requestWaits && PhoneItems.FirstOrDefault(i => ((Phone)i.Tag).Id == _requestedPhoneId) is { } requested)
            {
                _requestedPhoneId = null;
                if (ReferenceEquals(Nav.SelectedItem, requested)) Navigate((Phone)requested.Tag);
                else Nav.SelectedItem = requested;
            }
        }
        finally
        {
            _refreshGate.Release();
        }
    }

    private void Nav_SelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (args.IsSettingsSelected)
        {
            ContentFrame.Navigate(typeof(SettingsPage));
            return;
        }
        switch ((args.SelectedItem as NavigationViewItem)?.Tag)
        {
            case Phone phone: Navigate(phone); break;
            case CatalogFolder or FavoritesView or AlbumView:
                ContentFrame.Navigate(typeof(CatalogPage), ((NavigationViewItem)args.SelectedItem).Tag);
                break;
            case "catalog": ContentFrame.Navigate(typeof(CatalogPage), null); break;
            case "computer": ContentFrame.Navigate(typeof(ComputerPage)); break;
        }
    }

    private void Navigate(Phone phone) => ContentFrame.Navigate(typeof(ImportPage), phone);

    /// <summary>Opens the import gallery of <paramref name="phoneId"/> (fresh scan, new photos preselected).</summary>
    public void RequestPhone(string phoneId)
    {
        _requestedPhoneId = phoneId;
        _requestedAt = DateTime.UtcNow;
        _ = RefreshPhonesAsync();
    }

    /// <summary>A phone request that waited for the import becomes an offer on its page, so the result stays readable.</summary>
    public void ImportEnded(ImportPage page, string phoneId)
    {
        if (_requestedPhoneId == phoneId) _requestedPhoneId = null;
        _requestedAt = DateTime.UtcNow;
        if (_requestedPhoneId is not null && ReferenceEquals(ContentFrame.Content, page)) (_offeredPhoneId, _requestedPhoneId) = (_requestedPhoneId, null);
        if ((_requestedPhoneId ?? _offeredPhoneId) is null) return;
        _ = RefreshPhonesAsync();
    }

    public void ForgetOffer()
    {
        _offeredPhoneId = null;
        _ = RefreshPhonesAsync();
    }

    private async void AppWindow_Closing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (ContentFrame.Content is ImportPage { IsCopying: true } import)
        {
            // Windows may need long to stop at a large file, so closing again after a while does not wait for the record.
            args.Cancel = _stoppingSince is not { } since || DateTime.UtcNow - since < StopTime;
            if (_stoppingSince is not null) return;
            if (PhotoActions.IsDialogOpen || !await import.ConfirmStopAsync()) return;
            _stoppingSince = DateTime.UtcNow;
            await import.StopAsync();
            if (_closed) return;
            AppWindow.Closing -= AppWindow_Closing;
            Close();
            return;
        }
        if (ContentFrame.Content is not EditorPage editor || !(editor.IsWriting || editor.HasUnsavedChanges)) return;
        args.Cancel = true;
        if (editor.IsWriting || PhotoActions.IsDialogOpen || !await editor.ConfirmDiscardAsync()) return;
        AppWindow.Closing -= AppWindow_Closing;
        Close();
    }

    /// <summary>Full screen without title bar and navigation pane, for the slideshow.</summary>
    public void SetFullScreen(bool on)
    {
        if (on)
        {
            _windowed = AppWindow.Presenter;
            AppWindow.SetPresenter(AppWindowPresenterKind.FullScreen);
        }
        else if (_windowed is not null)
        {
            AppWindow.SetPresenter(_windowed);
            _windowed = null;
        }
        AppTitleBar.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
        Nav.IsPaneVisible = !on;
    }

    public void SetPaneVisible(bool visible) => Nav.IsPaneVisible = visible;

    public void BringToFront()
    {
        if (AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized } presenter)
            presenter.Restore();
        Activate();
    }

    private void ShowCatalog() => Nav.SelectedItem = CatalogItem;
}
