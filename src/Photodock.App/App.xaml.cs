using Microsoft.UI.Xaml;
using Photodock.Core.Import;

namespace Photodock.App;

public partial class App : Application
{
    /// <summary>App data (record DB). PHOTODOCK_DATA overrides it for development test runs.</summary>
    public static string DataFolder { get; } = Directory.CreateDirectory(
        Environment.GetEnvironmentVariable("PHOTODOCK_DATA") is { Length: > 0 } dev
            ? dev
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Photodock")).FullName;

    public static ImportedRecord ImportedRecord { get; } = new(Path.Combine(DataFolder, "photodock.db"));

    /// <summary>Import root; default is the Pictures folder, like Windows Photos. PHOTODOCK_IMPORT_ROOT overrides it for development test runs.</summary>
    public static string ImportRoot { get; set; } =
        Environment.GetEnvironmentVariable("PHOTODOCK_IMPORT_ROOT") is { Length: > 0 } dev
            ? dev
            : Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);

    public static MainWindow? Window { get; private set; }

    public App() => InitializeComponent();

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        Window = new MainWindow();
        Window.Activate();
    }
}
