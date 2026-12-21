using System.Diagnostics;
using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using Photodock.Device;

namespace Photodock.App;

/// <summary>Import gallery for one phone: scan, select all/new, import.</summary>
public sealed partial class ImportPage : Page
{
    private readonly SemaphoreSlim _thumbnailGate = new(1, 1);
    private Phone? _phone;
    private PhoneScan? _scan;
    private List<ImportTile> _tiles = [];
    private CancellationTokenSource _cts = new();
    private bool _busy;

    public ImportPage()
    {
        InitializeComponent();
        RefreshText.Text = Strings.Get("Refresh");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(RefreshButton, RefreshText.Text);
        // MainWindow clears the frame without navigating when the phone goes away.
        Unloaded += (_, _) => Close();
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        _phone = (Phone)e.Parameter;
        DeviceName.Text = _phone.DisplayName;
        _ = ScanAsync();
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e) => Close();

    private void Close()
    {
        _cts.Cancel();
        _scan?.Dispose();
        _scan = null;
    }

    private async Task ScanAsync()
    {
        SetBusy(true);
        _scan?.Dispose();
        _scan = null;
        _tiles = [];
        Groups.Source = null;
        Gallery.ItemsSource = null;
        UpdateCounts();
        Progress.IsIndeterminate = true;
        ProgressText.Text = Strings.Format("Scanning", 0);
        var progress = new Progress<uint>(n => ProgressText.Text = Strings.Format("Scanning", n));
        var ct = _cts.Token;
        try
        {
            // A replugged phone gets a new import source; a stale one fails to open a session.
            _phone = (await PhoneImport.FindPhonesAsync()).FirstOrDefault(p => p.Id == _phone!.Id) ?? _phone!;
            var scan = await PhoneImport.ScanAsync(_phone, App.ImportedRecord, progress, ct);
            if (ct.IsCancellationRequested) { scan.Dispose(); return; }
            _scan = scan;
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex)
        {
            SetBusy(false);
            ShowError(Strings.Get("ScanFailed"), ex, retry: true);
            return;
        }

        _tiles = _scan.Items.Select(i => new ImportTile(i, _thumbnailGate)).ToList();
        Groups.Source = _tiles
            .GroupBy(t => t.Item.Key.Date.LocalDateTime.Date)
            .OrderByDescending(g => g.Key)
            .Select(g => new TileGroup(g.Key.ToString("D", CultureInfo.CurrentCulture), g))
            .ToList();
        Gallery.ItemsSource = Groups.View;
        SetBusy(false);
        SelectNew();
    }

    private void SelectNew()
    {
        Gallery.SelectedItems.Clear();
        foreach (var tile in _tiles.Where(t => t.Item.IsNew)) Gallery.SelectedItems.Add(tile);
        UpdateCounts();
    }

    private void UpdateCounts()
    {
        var fresh = _tiles.Count(t => t.Item.IsNew);
        var selected = Gallery.SelectedItems.Count;
        TotalText.Text = Strings.Format("Total", _tiles.Count);
        SelectAllButton.Content = Strings.Format("SelectAll", _tiles.Count);
        SelectNewButton.Content = Strings.Format("SelectNew", fresh);
        SelectNewButton.Visibility = fresh > 0 ? Visibility.Visible : Visibility.Collapsed;
        // A phone in charging mode still shows up but lists nothing: point at file transfer instead of "no new photos".
        NoNewText.Text = Strings.Get(_tiles.Count == 0 ? "NoItems" : "NoNew");
        NoNewText.Visibility = fresh == 0 && _scan is not null ? Visibility.Visible : Visibility.Collapsed;
        ImportButton.Content = Strings.Format("ImportButton", selected);
        ImportButton.IsEnabled = selected > 0 && !_busy;
        SelectAllButton.IsEnabled = _tiles.Count > 0 && !_busy;
        SelectNewButton.IsEnabled = !_busy;
    }

    private void SetBusy(bool busy)
    {
        _busy = busy;
        ProgressPanel.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        RefreshButton.IsEnabled = !busy;
        Gallery.IsEnabled = !busy;
        if (busy) Status.IsOpen = false;
        UpdateCounts();
    }

    private void ShowError(string message, Exception ex, bool retry)
    {
        Status.Severity = InfoBarSeverity.Error;
        Status.Title = message;
        Status.Message = ex.Message;
        Status.ActionButton = retry ? ActionButton(Strings.Get("Retry"), () => _ = ScanAsync()) : null;
        Status.IsOpen = true;
    }

    private static Button ActionButton(string text, Action onClick)
    {
        var button = new Button { Content = text };
        button.Click += (_, _) => onClick();
        return button;
    }

    private async void Import_Click(object sender, RoutedEventArgs e)
    {
        if (_scan is null || _phone is null) return;
        var selected = Gallery.SelectedItems.OfType<ImportTile>().Select(t => t.Item).ToList();
        var dialog = new ImportDialog(_phone.DisplayName, selected.Count, App.ImportRoot) { XamlRoot = XamlRoot };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
        App.SetImportRoot(dialog.Root);

        SetBusy(true);
        Progress.IsIndeterminate = false;
        Progress.Value = 0;
        ProgressText.Text = Strings.Format("Importing", 0);
        var progress = new Progress<double>(p =>
        {
            Progress.Value = p * 100;
            ProgressText.Text = Strings.Format("Importing", (int)(p * 100));
        });

        ImportOutcome outcome;
        try
        {
            outcome = await _scan.ImportAsync(selected, dialog.Destination, App.DateFolders, dialog.DeleteFromPhone, App.ImportedRecord, progress, _cts.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex)
        {
            SetBusy(false);
            ShowError(Strings.Get("ImportFailed"), ex, retry: false);
            return;
        }

        await ScanAsync();
        Status.Severity = outcome.DeleteSkipped ? InfoBarSeverity.Warning : InfoBarSeverity.Success;
        Status.Title = Strings.Format("ImportDone", outcome.Imported, outcome.DestinationFolder);
        Status.Message = outcome.DeleteSkipped ? Strings.Get("DeleteSkipped")
            : outcome.Deleted > 0 ? Strings.Format("ImportDeleted", outcome.Deleted) : "";
        Status.ActionButton = ActionButton(Strings.Get("OpenFolder"),
            () => Process.Start(new ProcessStartInfo("explorer.exe", $"\"{outcome.DestinationFolder}\"") { UseShellExecute = true }));
        Status.IsOpen = true;
    }

    private void SelectAll_Click(object sender, RoutedEventArgs e) => Gallery.SelectAll();

    private void SelectNew_Click(object sender, RoutedEventArgs e) => SelectNew();

    private void Refresh_Click(object sender, RoutedEventArgs e) => _ = ScanAsync();

    private void Gallery_SelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateCounts();

    private void Gallery_ContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (!args.InRecycleQueue && args.Item is ImportTile tile) _ = tile.LoadThumbnailAsync();
    }
}
