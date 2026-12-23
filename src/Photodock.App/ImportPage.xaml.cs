using System.Diagnostics;
using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using Photodock.Core.Catalog;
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
    private bool _hintClosed;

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
        FormatHint.IsOpen = false;
        _scan?.Dispose();
        _scan = null;
    }

    private async Task ScanAsync()
    {
        FormatHint.IsOpen = false;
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
        // The Galaxy A56 keeps the names .heif and .hif also when it converts; the import shows if it did.
        if (_tiles.Any(t => t.Item.IsNew && t.Item.Key.Name.EndsWith(".heic", StringComparison.OrdinalIgnoreCase))) ShowFormatHint();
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
        await ImportAsync(scan, selected, dialog.Destination, dialog.DeleteFromPhone);
    }

    private async Task ImportAsync(PhoneScan scan, IReadOnlyCollection<PhoneItem> selected, string destination, bool deleteFromPhone, bool acceptCut = false)
    {
        IsImporting = true;
        try
        {
            await CopyAsync(scan, selected, destination, deleteFromPhone, acceptCut);
        }
        finally
        {
            IsImporting = false;
            App.Window!.ImportEnded(this, scan.Phone.Id);
        }
    }

    /// <summary>Only the user can decide about files without their end: a photo that is damaged on the phone looks the same as one that the phone cut.</summary>
    private async Task ImportCutAsync(ImportOutcome outcome)
    {
        if (_busy || _cts.IsCancellationRequested) return;
        var scan = _scan;
        var items = scan?.Items.Where(i => outcome.Cut.Contains(i.Key)).ToList() ?? [];
        if (scan is null || items.Count == 0)
        {
            // The scan after the import failed or was stopped.
            await ScanAsync();
            return;
        }
        if (!await PhotoActions.ConfirmAsync(XamlRoot, Strings.Get("CopyCutTitle"), Strings.Format("CopyCutText", NamesOf(outcome.Cut)), Strings.Get("CopyCut"))) return;
        // The phone may have left while the question was open.
        if (ReferenceEquals(_scan, scan) && !_busy) await ImportAsync(scan, items, outcome.DestinationFolder, deleteFromPhone: false, acceptCut: true);
    }

    private static string NamesOf(IReadOnlyList<ImportItemKey> files) => string.Join(", ", files.Take(3).Select(f => f.Name)) + (files.Count > 3 ? ", …" : "");

    private async Task CopyAsync(PhoneScan scan, IReadOnlyCollection<PhoneItem> selected, string destination, bool deleteFromPhone, bool acceptCut)
    {
        _showsProblem = false;
        OfferPhone(null);
        FormatHint.IsOpen = false;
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
        var isUnusualFormat = false;
        _import = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
        ShowStopButton("StopImport");
        App.Window!.SetPaneVisible(false);
        try
        {
            outcome = await scan.ImportAsync(selected, destination, App.DateFolders, deleteFromPhone, App.ImportedRecord, progress, _import.Token, acceptCut);
            isUnusualFormat = await Task.Run(() => outcome.Copies.Any(c => IsHeif(c) || VideoFormat.IsHevc(c)));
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
        if (!_cts.IsCancellationRequested && outcome.OpenNotes.Count > 0) await PhotoActions.OfferUnfinishedAsync(XamlRoot, outcome.OpenNotes);
        await ScanAsync();
        if (_cts.IsCancellationRequested) return;
        ShowOutcome(outcome);
        // The message about cut files asks for the opposite.
        if (outcome.Cut.Count > 0) FormatHint.IsOpen = false;
        else if (isUnusualFormat) ShowFormatHint();
    }

    /// <summary>False for a JPEG picture with the name of a HEIF picture, which only a phone that converts sends.</summary>
    private static bool IsHeif(string path)
    {
        try
        {
            return MediaFiles.IsHeif(ConvertedCopy.FileName(path, path));
        }
        catch (Exception)
        {
            // Without the file there is nothing to explain.
            return false;
        }
    }

    /// <summary>Explains how the phone sends JPEG photos and H.264 videos, until the user closes it.</summary>
    private void ShowFormatHint()
    {
        if (_hintClosed || FormatHint.IsOpen || !IsHintOn()) return;
        FormatHint.Title = Strings.Get("HintTitle");
        FormatHint.Subtitle = Strings.Get(_phone!.Maker == PhoneMaker.Samsung ? "HintConverts" : "HintSaves");
        FormatHint.ActionButtonContent = Strings.Get("HintNever");
        FormatHint.Content = new FormatSteps(_phone.Maker);
        FormatHint.IsOpen = true;
    }

    /// <summary>A setting that cannot be read must not look like a failed scan or import.</summary>
    private static bool IsHintOn()
    {
        try
        {
            return App.ShowFormatHint;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private void FormatHint_CloseButtonClick(TeachingTip sender, object args) => _hintClosed = true;

    private void FormatHint_ActionButtonClick(TeachingTip sender, object args)
    {
        App.ShowFormatHint = false;
        sender.IsOpen = false;
    }

    private void ShowOutcome(ImportOutcome outcome)
    {
        var notes = new List<string>();
        if (outcome.Error is OperationCanceledException) notes.Add(Strings.Get("ImportStopped"));
        else if (outcome.Error is DriveNotFoundException) notes.Add(Strings.Get("ImportTargetGone"));
        else if (outcome.Error?.Message.Trim() is { Length: > 0 } reason) notes.Add(reason);
        // Windows often names no reason, for example when the phone was unplugged.
        else if (outcome.Imported + outcome.Cut.Count < outcome.Selected) notes.Add(Strings.Get("ImportIncomplete"));
        if (outcome.Cut.Count > 0) notes.Add(Strings.Format("ImportCut", NamesOf(outcome.Cut)));
        if (outcome.Imported < outcome.Selected) notes.Add(Strings.Get("ImportRest"));
        if (outcome.DeleteSkipped) notes.Add(Strings.Get("DeleteSkipped"));
        if (outcome.DeleteFailed) notes.Add(Strings.Get("DeleteFailed"));
        if (_scan is { Unreadable: > 0 } scan) notes.Add(Strings.Format("ScanUnreadable", scan.Unreadable));
        var complete = notes.Count == 0 && outcome.Error is null;
        _showsProblem = !complete;
        if (outcome.Deleted > 0) notes.Add(Strings.Format("ImportDeleted", outcome.Deleted));

        Status.Severity = complete ? InfoBarSeverity.Success : outcome.Imported > 0 ? InfoBarSeverity.Warning : InfoBarSeverity.Error;
        Status.Title = outcome.Imported < outcome.Selected
            ? Strings.Format("ImportPartly", outcome.Imported, outcome.Selected, outcome.DestinationFolder)
            : Strings.Format("ImportDone", outcome.Imported, outcome.DestinationFolder);
        Status.Message = string.Join(" ", notes);
        Status.ActionButton = outcome.Cut.Count > 0 ? ActionButton(Strings.Get("CopyCut"), () => _ = ImportCutAsync(outcome)) : ActionButton(Strings.Get("OpenFolder"),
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
