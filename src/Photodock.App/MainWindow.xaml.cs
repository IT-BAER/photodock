using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Photodock.Device;

namespace Photodock.App;

public sealed partial class MainWindow : Window
{
    private readonly IDisposable _phoneWatch;
    private readonly SemaphoreSlim _refreshGate = new(1, 1);
    private string? _requestedPhoneId;

    public MainWindow()
    {
        InitializeComponent();
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "Photodock.ico"));

        _phoneWatch = PhoneImport.WatchPhones(() => DispatcherQueue.TryEnqueue(() => _ = RefreshPhonesAsync()));
        Closed += (_, _) => _phoneWatch.Dispose();
        RefreshFolders();
        ShowCatalog();
        _ = RefreshPhonesAsync();
    }

    private IEnumerable<NavigationViewItem> FolderItems => Nav.MenuItems.OfType<NavigationViewItem>().Where(i => i.Tag is CatalogFolder);

    /// <summary>One entry per indexed root, above "Ordner hinzufügen"; right-click removes it from the catalog.</summary>
    private void RefreshFolders()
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

    private async Task AddFolderAsync()
    {
        var picker = new Microsoft.Windows.Storage.Pickers.FolderPicker(AppWindow.Id);
        if (await picker.PickSingleFolderAsync() is not { } result) return;
        if (App.Catalog.AddRoot(result.Path))
        {
            App.CatalogWatcher.Sync();
            RefreshFolders();
        }
        // Already indexed (itself or a parent): show that entry instead.
        var path = Path.TrimEndingDirectorySeparator(result.Path);
        Nav.SelectedItem = FolderItems.FirstOrDefault(i => ((CatalogFolder)i.Tag).Path is var p
            && (path.Equals(p, StringComparison.OrdinalIgnoreCase) || path.StartsWith(p.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase)))
            ?? Nav.SelectedItem;
    }

    private void RemoveFolder(string root)
    {
        var wasSelected = (Nav.SelectedItem as NavigationViewItem)?.Tag is CatalogFolder f && f.Path == root;
        App.Catalog.RemoveRoot(root);
        App.CatalogWatcher.Sync();
        RefreshFolders();
        if (wasSelected) ShowCatalog();
    }

    private void Nav_ItemInvoked(NavigationView sender, NavigationViewItemInvokedEventArgs args)
    {
        if (ReferenceEquals(args.InvokedItemContainer, AddFolderItem)) _ = AddFolderAsync();
        // A click on the entry that is already selected leaves the full view.
        else if (ContentFrame.Content is ViewerPage && ContentFrame.CanGoBack
            && ReferenceEquals(args.InvokedItemContainer, Nav.SelectedItem)) ContentFrame.GoBack();
    }

    private IEnumerable<NavigationViewItem> PhoneItems => Nav.MenuItems.OfType<NavigationViewItem>().Where(i => i.Tag is Phone);

    private async Task RefreshPhonesAsync()
    {
        // Device events arrive in bursts; one refresh at a time keeps the list free of duplicates.
        await _refreshGate.WaitAsync();
        try
        {
            var phones = await PhoneImport.FindPhonesAsync();
            var selectedId = (Nav.SelectedItem as NavigationViewItem)?.Tag is Phone sel ? sel.Id : null;

            foreach (var gone in PhoneItems.Where(i => phones.All(p => p.Id != ((Phone)i.Tag).Id)).ToList())
                Nav.MenuItems.Remove(gone);
            foreach (var phone in phones.Where(p => PhoneItems.All(i => ((Phone)i.Tag).Id != p.Id)))
                Nav.MenuItems.Add(new NavigationViewItem { Content = phone.DisplayName, Icon = new FontIcon { Glyph = "" }, Tag = phone });

            if (selectedId is not null && PhoneItems.All(i => ((Phone)i.Tag).Id != selectedId)) ShowCatalog();
            // A toast asked for this phone; it may show up here a moment after the agent saw it.
            if (_requestedPhoneId is not null && PhoneItems.FirstOrDefault(i => ((Phone)i.Tag).Id == _requestedPhoneId) is { } requested)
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
        switch ((args.SelectedItem as NavigationViewItem)?.Tag)
        {
            case Phone phone: Navigate(phone); break;
            case CatalogFolder folder: ContentFrame.Navigate(typeof(CatalogPage), folder); break;
            case "catalog": ContentFrame.Navigate(typeof(CatalogPage), null); break;
        }
    }

    private void Navigate(Phone phone) => ContentFrame.Navigate(typeof(ImportPage), phone);

    /// <summary>Opens the import gallery of <paramref name="phoneId"/> (fresh scan, new photos preselected).</summary>
    public void RequestPhone(string phoneId)
    {
        _requestedPhoneId = phoneId;
        _ = RefreshPhonesAsync();
    }

    public void BringToFront()
    {
        if (AppWindow.Presenter is Microsoft.UI.Windowing.OverlappedPresenter { State: Microsoft.UI.Windowing.OverlappedPresenterState.Minimized } presenter)
            presenter.Restore();
        Activate();
    }

    private void ShowCatalog() => Nav.SelectedItem = CatalogItem;
}
