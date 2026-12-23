using System.Diagnostics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using Microsoft.Windows.Storage.Pickers;
using Photodock.Core;
using Photodock.Device;

namespace Photodock.App;

/// <summary>Import folder and structure, the background agent, version and links.</summary>
public sealed partial class SettingsPage : Page
{
    // Set while code fills the controls, so their change events do not save anything.
    private bool _loading = true;

    public SettingsPage()
    {
        InitializeComponent();
        foreach (var value in Enum.GetValues<DateFolders>()) DateFoldersBox.Items.Add(Strings.Get("DateFolders" + value));
        AutomationProperties.SetName(DateFoldersBox, Strings.Get("SettingsDateFolders/Text"));
        AutomationProperties.SetName(FormatHintSwitch, Strings.Get("SettingsFormatHint/Text"));
        AutomationProperties.SetName(AgentSwitch, Strings.Get("SettingsAgent/Text"));
        VersionText.Text = $"Photodock {typeof(App).Assembly.GetName().Version?.ToString(3)}";
    }

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        ImportFolderText.Text = App.ImportRoot;
        DateFoldersBox.SelectedIndex = (int)App.DateFolders;
        FormatHintSwitch.IsOn = App.ShowFormatHint;
        await PhotoActions.TryAsync(App.Window!.Content.XamlRoot, async () => ShowAgent(await AgentControl.StateAsync()));
        _loading = false;
    }

    private void ShowAgent(AgentState state)
    {
        _loading = true;
        AgentSwitch.IsOn = state == AgentState.On;
        AgentSwitch.IsEnabled = state != AgentState.BlockedByWindows;
        AgentBlocked.IsOpen = state == AgentState.BlockedByWindows;
        _loading = false;
    }

    private async void Change_Click(object sender, RoutedEventArgs e)
    {
        var picker = new FolderPicker(App.Window!.AppWindow.Id);
        if (await picker.PickSingleFolderAsync() is not { } result) return;
        App.SetImportRoot(result.Path);
        ImportFolderText.Text = App.ImportRoot;
    }

    private void DateFolders_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_loading && DateFoldersBox.SelectedIndex >= 0) App.DateFolders = (DateFolders)DateFoldersBox.SelectedIndex;
    }

    private void FormatHint_Toggled(object sender, RoutedEventArgs e)
    {
        if (!_loading) App.ShowFormatHint = FormatHintSwitch.IsOn;
    }

    private async void Agent_Toggled(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        await PhotoActions.TryAsync(XamlRoot, async () => ShowAgent(await AgentControl.SetAsync(AgentSwitch.IsOn)));
    }

    private void Logs_Click(object sender, RoutedEventArgs e) => Open(AppPaths.DataFolder);

    private void Licenses_Click(object sender, RoutedEventArgs e) => Open(Path.Combine(AppContext.BaseDirectory, "THIRD-PARTY-NOTICES.txt"));

    private void Open(string path) => _ = PhotoActions.TryAsync(XamlRoot, () =>
    {
        Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        return Task.CompletedTask;
    });
}
