using System.Diagnostics;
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
    public static string ImportRoot { get; set; } =
        Environment.GetEnvironmentVariable("PHOTODOCK_IMPORT_ROOT") is { Length: > 0 } dev
            ? dev
            : Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);

    public static MainWindow? Window { get; private set; }

    public App() => InitializeComponent();

    protected override void OnLaunched(Microsoft.UI.Xaml.LaunchActivatedEventArgs args)
    {
        GC.KeepAlive(RunningMutex);
        // First start indexes the import root (Pictures by default, which also holds the import folders).
        Catalog.EnsureDefaultRoots([ImportRoot]);
        CatalogWatcher.Sync();
        Window = new MainWindow();
        Window.Activate();
        if (ImportLaunch.PhoneId(Environment.CommandLine) is { } phoneId) Window.RequestPhone(phoneId);
        StartAgent();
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

    /// <summary>The agent watches for phones while the app is closed. The MSIX startup task starts it at sign-in; until then the app does.</summary>
    private static void StartAgent()
    {
        if (Mutex.TryOpenExisting(AppPaths.AgentMutex, out var running))
        {
            running.Dispose();
            return;
        }
        var exe = Path.Combine(AppContext.BaseDirectory, AppPaths.AgentExe);
        if (File.Exists(exe)) Process.Start(new ProcessStartInfo(exe) { UseShellExecute = false });
    }
}
