using Photodock.Core;
using Photodock.Core.Agent;
using Photodock.Core.Import;
using Photodock.Device;

namespace Photodock.Agent;

/// <summary>Tray icon plus the phone watcher. Lives until the user picks Exit.</summary>
internal sealed class AgentContext : ApplicationContext
{
    // MTP needs a moment after arrival before it lists files.
    private static readonly TimeSpan SettleDelay = TimeSpan.FromSeconds(2);

    private readonly NotifyIcon _tray;
    private readonly IDisposable _phoneWatch;
    // A locked phone or one in charging mode lists nothing and sends no event when that changes: retry on a timer.
    private readonly System.Windows.Forms.Timer _retry = new() { Interval = 30_000 };
    private readonly SemaphoreSlim _gate = new(1, 1);
    private static readonly TimeSpan ScanLimit = TimeSpan.FromMinutes(15);
    private readonly PhoneSightings _sightings = new();
    private readonly ImportedRecord _record = new(AppPaths.RecordDatabase);
    private readonly EventWaitHandle _stop = new(false, EventResetMode.AutoReset, AppPaths.AgentStopEvent);
    private readonly RegisteredWaitHandle _stopWait;

    public AgentContext()
    {
        var menu = new ContextMenuStrip();
        menu.Items.Add(Strings.Get("OpenApp"), null, (_, _) => Toasts.LaunchApp());
        menu.Items.Add(Strings.Get("Exit"), null, (_, _) => Close());
        _tray = new NotifyIcon
        {
            Icon = new Icon(Path.Combine(AppContext.BaseDirectory, "Assets", "Photodock.ico"), SystemInformation.SmallIconSize),
            Text = Strings.Get("TrayTip"),
            ContextMenuStrip = menu,
            Visible = true,
        };
        _tray.DoubleClick += (_, _) => Toasts.LaunchApp();

        // The app sets the event when the user turns the agent off in its settings.
        var ui = SynchronizationContext.Current!;
        _stopWait = ThreadPool.RegisterWaitForSingleObject(_stop, (_, _) => ui.Post(_ => TurnOff(), null), null, Timeout.Infinite, executeOnlyOnce: true);
        _phoneWatch = PhoneImport.WatchPhones(() =>
        {
            _sightings.NoteChange();
            _ = CheckPhonesAsync();
        });
        _retry.Tick += (_, _) => _ = CheckPhonesAsync();
        _retry.Start();
        _ = CheckPhonesAsync();
    }

    private void Close()
    {
        if (AppPaths.PackageFamily is not null) SignInStart.NoteClosed();
        ExitThread();
    }

    private void TurnOff()
    {
        if (AppPaths.PackageFamily is not null) SignInStart.Unregister();
        ExitThread();
    }

    private static bool AppIsRunning => Mutex.TryOpenExisting(AppPaths.AppMutex, out var m) && Dispose(m);

    private static bool Dispose(IDisposable d)
    {
        d.Dispose();
        return true;
    }

    private async Task CheckPhonesAsync()
    {
        if (!await _gate.WaitAsync(0)) return;
        try
        {
            var changes = await _sightings.SettleAsync(SettleDelay);
            var phones = await PhoneImport.FindPhonesAsync();
            foreach (var id in _sightings.Update(phones.Select(p => p.Id)))
            {
                // No toast on top of the open app; the next check after it closed looks at the phone again.
                if (AppIsRunning)
                {
                    _sightings.Forget(id);
                    continue;
                }
                var phone = phones.First(p => p.Id == id);
                try
                {
                    using var patience = new CancellationTokenSource(ScanLimit);
                    using var scan = await PhoneImport.ScanAsync(phone, _record, ct: patience.Token);
                    // The timer looks again soon.
                    if (await _sightings.ForgetIfChangedAsync(changes, id, SettleDelay))
                    {
                        Log.Write($"scan not used, a phone was connected or removed meanwhile: {phone.DisplayName}, {scan.Items.Count} items");
                        continue;
                    }
                    if (scan.Items.Count == 0)
                    {
                        _sightings.Forget(id);
                        continue;
                    }
                    var fresh = scan.Items.Count(i => i.IsNew);
                    Log.Write($"scan: {phone.DisplayName}, {scan.Items.Count} items, {fresh} new");
                    if (fresh > 0) Toasts.ShowNewPhotos(phone, fresh);
                }
                catch (OperationCanceledException)
                {
                    // Not tried again until the phone is reconnected; the other phones must not wait for it.
                    await _sightings.ForgetIfChangedAsync(changes, id, TimeSpan.Zero);
                    Log.Write($"scan gave up: {phone.DisplayName}");
                }
                catch (Exception ex)
                {
                    _sightings.Forget(id);
                    Log.Write($"scan failed: {phone.DisplayName}: {ex.Message}");
                }
            }
        }
        catch (Exception ex)
        {
            Log.Write($"check failed: {ex.Message}");
        }
        finally
        {
            _gate.Release();
        }
    }

    protected override void ExitThreadCore()
    {
        _stopWait.Unregister(null);
        _stop.Dispose();
        _retry.Stop();
        _phoneWatch.Dispose();
        _tray.Visible = false;
        _tray.Dispose();
        _record.Dispose();
        Log.Write("agent stopped");
        base.ExitThreadCore();
    }
}
