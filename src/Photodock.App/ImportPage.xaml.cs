using System.Diagnostics;
using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using Photodock.Core.Import;
using Photodock.Device;

namespace Photodock.App;

/// <summary>Import gallery for one phone: scan, select all/new, import.</summary>
public sealed partial class ImportPage : Page
{
    private readonly SemaphoreSlim _thumbnailGate = new(1, 1);
    private Phone? _phone;
    private string? _nextPhoneId;
    private PhoneScan? _scan;
    private List<ImportTile> _tiles = [];
    private CancellationTokenSource _cts = new();
    private bool _busy;

    private ImportDialog? _dialog;
    private CancellationTokenSource? _import;
    private CancellationTokenSource? _longScan;
    private static readonly TimeSpan ScanPatience = TimeSpan.FromSeconds(20);

    /// <summary>True until the result of an import is on screen; the window does not leave the page meanwhile.</summary>
    public bool IsImporting { get; private set; }

    private bool _showsProblem;

    public string? PhoneId => _phone?.Id;

    /// <summary>The page shows why an import is incomplete, or offers another phone. That stays readable when the phone goes away.</summary>
    public bool StaysOpen => _showsProblem || NextPhone.IsOpen;

    /// <summary>Copying can be stopped. Closing the window asks first.</summary>
    public bool IsCopying => _import is not null;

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
        _dialog?.Hide();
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
        var ct = _cts.Token;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var patience = new DispatcherTimer { Interval = ScanPatience };
        patience.Tick += (_, _) =>
        {
            patience.Stop();
            _longScan = stop;
            ShowStopButton("StopScan");
        };
        var progress = new Progress<uint>(n => ProgressText.Text = Strings.Format("Scanning", n));
        patience.Start();
        try
        {
            // A replugged phone gets a new import source; a stale one fails to open a session.
            _phone = (await PhoneImport.FindPhonesAsync()).FirstOrDefault(p => p.Id == _phone!.Id) ?? _phone!;
            var scan = await PhoneImport.ScanAsync(_phone, App.ImportedRecord, progress, stop.Token);
            if (ct.IsCancellationRequested) { scan.Dispose(); return; }
            _scan = scan;
        }
        catch (OperationCanceledException)
        {
            if (ct.IsCancellationRequested) return;
            SetBusy(false);
            Status.Severity = InfoBarSeverity.Informational;
            Status.Title = Strings.Get("ScanStopped");
            Status.Message = "";
            Status.ActionButton = ActionButton(Strings.Get("Retry"), () => _ = ScanAsync());
            Status.IsOpen = true;
            return;
        }
        catch (Exception ex)
        {
            SetBusy(false);
            ShowError(Strings.Get("ScanFailed"), ex, retry: true);
            return;
        }
        finally
        {
            patience.Stop();
            _longScan = null;
            StopButton.Visibility = Visibility.Collapsed;
        }

        var groups = _scan.Items.Select(i => new ImportTile(i, _thumbnailGate))
            // Windows adds today's UTC offset to the phone's local time, also for a photo from the other half of the year.
            .GroupBy(t => t.Item.Key.Date.ToOffset(DateTimeOffset.Now.Offset).Date)
            .OrderByDescending(g => g.Key)
            .Select(g => new TileGroup(g.Key.ToString("D", CultureInfo.CurrentCulture), g))
            .ToList();
        _tiles = groups.SelectMany(g => g).ToList();
        Groups.Source = groups;
        Gallery.ItemsSource = Groups.View;
        SetBusy(false);
        SelectNew();
        if (_scan.Unreadable == 0) return;
        Status.Severity = InfoBarSeverity.Warning;
        Status.Title = Strings.Format("ScanUnreadable", _scan.Unreadable);
        Status.Message = "";
        Status.ActionButton = ActionButton(Strings.Get("Retry"), () => _ = ScanAsync());
        Status.IsOpen = true;
    }

    /// <summary>Offers a phone whose toast was clicked during this import; null takes the offer away.</summary>
    public void OfferPhone(Phone? phone)
    {
        if (phone?.Id == _nextPhoneId) return;
        _nextPhoneId = phone?.Id;
        NextPhone.IsOpen = phone is not null;
        if (phone is null) return;
        NextPhone.Title = Strings.Format("NextPhone", phone.DisplayName);
        NextPhone.ActionButton = ActionButton(Strings.Get("ShowPhotos"), () => App.Window!.RequestPhone(phone.Id));
    }

    private void Status_CloseButtonClick(InfoBar sender, object args)
    {
        _showsProblem = false;
        _ = App.Window!.RefreshPhonesAsync();
    }

    private void NextPhone_CloseButtonClick(InfoBar sender, object args) => App.Window!.ForgetOffer();

    private void SelectNew()
    {
        Gallery.SelectedItems.Clear();
        Gallery.SelectWhere(_tiles, t => t.Item.IsNew);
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

    private void ShowStopButton(string textKey)
    {
        StopButton.Content = Strings.Get(textKey);
        StopButton.IsEnabled = true;
        StopButton.Visibility = Visibility.Visible;
    }

    private static Button ActionButton(string text, Action onClick)
    {
        var button = new Button { Content = text };
        button.Click += (_, _) => onClick();
        return button;
    }

    private async void Import_Click(object sender, RoutedEventArgs e)
    {
        if (_scan is not { } scan || _phone is null) return;
        var selected = Gallery.SelectedItems.OfType<ImportTile>().Select(t => t.Item).ToList();
        var dialog = _dialog = new ImportDialog(_phone.DisplayName, selected.Count, App.ImportRoot) { XamlRoot = XamlRoot };
        var answer = await PhotoActions.ShowAsync(dialog);
        _dialog = null;
        // The phone may have left while the dialog was open.
        if (answer != ContentDialogResult.Primary || !ReferenceEquals(_scan, scan)) return;
        App.SetImportRoot(dialog.Root);

        IsImporting = true;
        try
        {
            await ImportAsync(scan, selected, dialog);
        }
        finally
        {
            IsImporting = false;
            App.Window!.ImportEnded(this, scan.Phone.Id);
        }
    }

    private async Task ImportAsync(PhoneScan scan, IReadOnlyCollection<PhoneItem> selected, ImportDialog dialog)
    {
        _showsProblem = false;
        OfferPhone(null);
        SetBusy(true);
        Progress.IsIndeterminate = false;
        Progress.Value = 0;
        ProgressText.Text = Strings.Format("Importing", 0);
        var progress = new Progress<double>(p =>
        {
            if (_import is not { IsCancellationRequested: false }) return;
            Progress.Value = p * 100;
            ProgressText.Text = Strings.Format("Importing", (int)(p * 100));
        });

        ImportOutcome outcome;
        var keptHeic = 0;
        _import = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
        ShowStopButton("StopImport");
        App.Window!.SetPaneVisible(false);
        try
        {
            outcome = await scan.ImportAsync(selected, dialog.Destination, App.DateFolders, dialog.DeleteFromPhone, App.ImportedRecord, progress, _import.Token);
            keptHeic = await ConvertAsync(outcome, _import.Token);
        }
        catch (Exception ex)
        {
            SetBusy(false);
            ShowError(Strings.Get("ImportFailed"), ex, retry: false);
            _showsProblem = true;
            return;
        }
        finally
        {
            _import.Dispose();
            _import = null;
            StopButton.Visibility = Visibility.Collapsed;
            App.Window!.SetPaneVisible(true);
        }

        // Before the scan, so that no other import can start meanwhile.
        if (!_cts.IsCancellationRequested && outcome.OpenNote is { } note) await PhotoActions.OfferUnfinishedAsync(XamlRoot, note);
        await ScanAsync();
        if (_cts.IsCancellationRequested) return;
        ShowOutcome(outcome, keptHeic);
    }

    /// <returns>Number of photos that stay HEIC although they should be converted.</returns>
    private async Task<int> ConvertAsync(ImportOutcome outcome, CancellationToken ct)
    {
        if (!IsConversionOn()) return 0;
        var photos = HeicImport.WithoutJpeg(outcome.Copies);
        var kept = outcome.Copies.Count(HeicImport.IsHeic) - photos.Count;
        if (photos.Count == 0) return kept;
        void Show(int done)
        {
            if (ct.IsCancellationRequested) return;
            Progress.Value = 100.0 * done / photos.Count;
            ProgressText.Text = Strings.Format("Converting", Math.Min(done + 1, photos.Count), photos.Count);
        }
        Show(0);
        var progress = new Progress<int>(Show);
        return kept + await Task.Run(() => HeicImport.Replace(photos, outcome.DestinationFolder, App.ImportedRecord, progress, ct));
    }

    /// <summary>The photos are already copied: a setting that cannot be read must not look like a failed import.</summary>
    private static bool IsConversionOn()
    {
        try
        {
            return App.ConvertHeic;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private void ShowOutcome(ImportOutcome outcome, int keptHeic)
    {
        var notes = new List<string>();
        if (outcome.Error is OperationCanceledException) notes.Add(Strings.Get("ImportStopped"));
        else if (outcome.Error is DriveNotFoundException) notes.Add(Strings.Get("ImportTargetGone"));
        else if (outcome.Error?.Message.Trim() is { Length: > 0 } reason) notes.Add(reason);
        // Windows often names no reason, for example when the phone was unplugged.
        else if (outcome.Imported < outcome.Selected) notes.Add(Strings.Get("ImportIncomplete"));
        if (outcome.Imported < outcome.Selected) notes.Add(Strings.Get("ImportRest"));
        if (outcome.DeleteSkipped) notes.Add(Strings.Get("DeleteSkipped"));
        if (outcome.DeleteFailed) notes.Add(Strings.Get("DeleteFailed"));
        if (_scan is { Unreadable: > 0 } scan) notes.Add(Strings.Format("ScanUnreadable", scan.Unreadable));
        if (keptHeic > 0) notes.Add(Strings.Format("HeicKept", keptHeic));
        var complete = notes.Count == 0 && outcome.Error is null;
        _showsProblem = !complete;
        if (outcome.Deleted > 0) notes.Add(Strings.Format("ImportDeleted", outcome.Deleted));

        Status.Severity = complete ? InfoBarSeverity.Success : outcome.Imported > 0 ? InfoBarSeverity.Warning : InfoBarSeverity.Error;
        Status.Title = outcome.Imported < outcome.Selected
            ? Strings.Format("ImportPartly", outcome.Imported, outcome.Selected, outcome.DestinationFolder)
            : Strings.Format("ImportDone", outcome.Imported, outcome.DestinationFolder);
        Status.Message = string.Join(" ", notes);
        Status.ActionButton = ActionButton(Strings.Get("OpenFolder"),
            () => Process.Start(new ProcessStartInfo("explorer.exe", $"\"{outcome.DestinationFolder}\"") { UseShellExecute = true }));
        Status.IsOpen = true;
    }

    private void Stop_Click(object sender, RoutedEventArgs e)
    {
        if (_longScan is { } scan) scan.Cancel();
        else Stop();
    }

    private void Stop()
    {
        StopButton.IsEnabled = false;
        Progress.IsIndeterminate = true;
        ProgressText.Text = Strings.Get("StoppingImport");
        _import?.Cancel();
    }

    public Task<bool> ConfirmStopAsync() =>
        PhotoActions.ConfirmAsync(XamlRoot, Strings.Get("StopImportTitle"), Strings.Get("StopImportText"), Strings.Get("StopImport"));

    /// <summary>Stops a running import and waits until its complete copies are recorded.</summary>
    public async Task StopAsync()
    {
        if (IsCopying) Stop();
        while (IsCopying) await Task.Delay(50);
    }

    private void SelectAll_Click(object sender, RoutedEventArgs e) => Gallery.SelectAll();

    private void SelectNew_Click(object sender, RoutedEventArgs e) => SelectNew();

    private void Refresh_Click(object sender, RoutedEventArgs e)
    {
        _showsProblem = false;
        _ = ScanAsync();
    }

    private void Gallery_SelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateCounts();

    private void Gallery_ContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (args.Item is not ImportTile tile) return;
        if (!args.InRecycleQueue)
        {
            _ = tile.ShowThumbnailAsync();
            return;
        }
        // The recycled container may no longer listen to its tile.
        if (args.ItemContainer.ContentTemplateRoot is Grid { Children: [Image image, ..] }) image.Source = null;
        tile.HideThumbnail();
    }
}
