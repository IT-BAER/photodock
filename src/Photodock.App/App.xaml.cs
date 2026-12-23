using System.Diagnostics;
using Microsoft.Data.Sqlite;
using Microsoft.UI.Xaml;
using Microsoft.Windows.AppLifecycle;
using Photodock.Core;
using Photodock.Core.Catalog;
using Photodock.Core.Import;
using Photodock.Device;
using Windows.ApplicationModel.Activation;

namespace Photodock.App;

public partial class App : Application
{
    // Tells the agent that the app is open, so it shows no toasts on top of the gallery.
    private static readonly Mutex RunningMutex = new(false, AppPaths.AppMutex);

    public static ImportedRecord ImportedRecord { get; } = new(AppPaths.RecordDatabase);

    public static PhotoCatalog Catalog { get; } = new(AppPaths.CatalogDatabase);

    public static CatalogWatcher CatalogWatcher { get; } =
        new(Catalog, new CatalogIndexer(Catalog, new ShellMetadataReader()), m => Debug.WriteLine(m));

    /// <summary>Import root; default is the Pictures folder, like Windows Photos. PHOTODOCK_IMPORT_ROOT overrides it for development test runs.</summary>
    public static string ImportRoot { get; private set; } =
        Environment.GetEnvironmentVariable("PHOTODOCK_IMPORT_ROOT") is { Length: > 0 } dev
            ? dev
            : Catalog.GetSetting("import_root") ?? Environment.GetFolderPath(Environment.SpecialFolder.MyPictures, Environment.SpecialFolderOption.DoNotVerify);

    /// <summary>Date subfolders inside each import folder.</summary>
    public static DateFolders DateFolders
    {
        get => Enum.TryParse<DateFolders>(Catalog.GetSetting("date_folders"), out var value) ? value : DateFolders.None;
        set => Save(() => Catalog.SetSetting("date_folders", value.ToString()));
    }

    /// <summary>Explain on the import page how a phone sends JPEG instead of HEIC.</summary>
    public static bool ShowFormatHint
    {
        get => Catalog.GetSetting("format_hint") != "off";
        set => Save(() => Catalog.SetSetting("format_hint", value ? "on" : "off"));
    }

    public static MainWindow? Window { get; private set; }

    public App()
    {
        InitializeComponent();
        UnhandledException += (_, e) => CrashLog.Write(e.Exception);
    }

    /// <summary>Runs a catalog change and shows a message when it cannot be saved, usually because the drive is full.</summary>
    public static void Save(Action change)
    {
        try
        {
            change();
        }
        catch (SqliteException e)
        {
            Window?.DispatcherQueue.TryEnqueue(() => _ = PhotoActions.ShowNotSavedAsync(Window.Content.XamlRoot, e));
        }
    }

    /// <summary>Remembers the folder and indexes it, so imported photos show up in the catalog.</summary>
    public static void SetImportRoot(string folder)
    {
        if (folder == ImportRoot) return;
        ImportRoot = folder;
        Save(() =>
        {
            Catalog.SetSetting("import_root", folder);
            if (!Catalog.AddRoot(folder)) return;
            CatalogWatcher.Sync();
            Window?.RefreshFolders();
        });
    }

    protected override void OnLaunched(Microsoft.UI.Xaml.LaunchActivatedEventArgs args)
    {
        GC.KeepAlive(RunningMutex);
        // First start indexes the import root (Pictures by default, which also holds the import folders).
        Save(() => Catalog.EnsureDefaultRoots([ImportRoot]));
        CatalogWatcher.Sync();
        Window = new MainWindow();
        Window.Activate();
        if (ImportLaunch.PhoneId(Environment.CommandLine) is { } phoneId) Window.RequestPhone(phoneId);
        _ = AgentControl.StartIfEnabledAsync();
    }

    /// <summary>A second start was redirected here; raised on a background thread.</summary>
    public static void OnRedirected(AppActivationArguments args)
    {
        var phoneId = args.Data is ILaunchActivatedEventArgs launch ? ImportLaunch.PhoneId(launch.Arguments) : null;
        Window?.DispatcherQueue.TryEnqueue(() =>
        {
            Window.BringToFront();
            if (phoneId is not null) Window.RequestPhone(phoneId);
        });
    }
}
