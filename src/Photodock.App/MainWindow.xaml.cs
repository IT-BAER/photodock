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
        ShowEmpty();
        _ = RefreshPhonesAsync();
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

            if (selectedId is not null && PhoneItems.All(i => ((Phone)i.Tag).Id != selectedId)) ShowEmpty();
            // A toast asked for this phone; it may show up here a moment after the agent saw it.
            if (_requestedPhoneId is not null && PhoneItems.FirstOrDefault(i => ((Phone)i.Tag).Id == _requestedPhoneId) is { } requested)
            {
                _requestedPhoneId = null;
                if (ReferenceEquals(Nav.SelectedItem, requested)) Navigate((Phone)requested.Tag);
                else Nav.SelectedItem = requested;
            }
            if (Nav.SelectedItem is null && PhoneItems.FirstOrDefault() is { } first) Nav.SelectedItem = first;
        }
        finally
        {
            _refreshGate.Release();
        }
    }

    private void Nav_SelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (args.SelectedItem is NavigationViewItem { Tag: Phone phone }) Navigate(phone);
    }

    private void Navigate(Phone phone)
    {
        EmptyState.Visibility = Visibility.Collapsed;
        ContentFrame.Navigate(typeof(ImportPage), phone);
    }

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

    private void ShowEmpty()
    {
        Nav.SelectedItem = null;
        ContentFrame.Content = null;
        EmptyText.Text = Strings.Get("EmptyText");
        EmptyState.Visibility = Visibility.Visible;
    }
}
