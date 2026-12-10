using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Photodock.Device;

namespace Photodock.App;

public sealed partial class MainWindow : Window
{
    private readonly IDisposable _phoneWatch;
    private readonly SemaphoreSlim _refreshGate = new(1, 1);

    public MainWindow()
    {
        InitializeComponent();
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);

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
            if (Nav.SelectedItem is null && PhoneItems.FirstOrDefault() is { } first) Nav.SelectedItem = first;
        }
        finally
        {
            _refreshGate.Release();
        }
    }

    private void Nav_SelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (args.SelectedItem is NavigationViewItem { Tag: Phone phone })
        {
            EmptyState.Visibility = Visibility.Collapsed;
            ContentFrame.Navigate(typeof(ImportPage), phone);
        }
    }

    private void ShowEmpty()
    {
        Nav.SelectedItem = null;
        ContentFrame.Content = null;
        EmptyText.Text = Strings.Get("EmptyText");
        EmptyState.Visibility = Visibility.Visible;
    }
}
