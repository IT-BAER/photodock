using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Windows.Storage.Pickers;
using Photodock.Core.Import;

namespace Photodock.App;

/// <summary>Confirms an import: destination folder and the optional delete from the device.</summary>
public sealed partial class ImportDialog : ContentDialog
{
    public ImportDialog(string deviceName, int count, string root)
    {
        InitializeComponent();
        Title = Strings.Format("ImportButton", count);
        DeleteCheck.Content = Strings.Format("DeleteAfter", deviceName);
        SetRoot(root);
    }

    public string Root { get; private set; } = "";

    /// <summary>Next free "YYYY-MM-DD NNN" folder under <see cref="Root"/>; created by the import, not here.</summary>
    public string Destination { get; private set; } = "";

    public bool DeleteFromPhone => DeleteCheck.IsChecked == true;

    private void SetRoot(string root)
    {
        Root = root;
        try
        {
            Destination = ImportFolderNamer.Next(root, DateOnly.FromDateTime(DateTime.Now));
            DestinationText.Text = Destination;
            IsPrimaryButtonEnabled = true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            DestinationText.Text = e.Message;
            IsPrimaryButtonEnabled = false;
        }
    }

    private async void Change_Click(object sender, RoutedEventArgs e)
    {
        var picker = new FolderPicker(App.Window!.AppWindow.Id);
        if (await picker.PickSingleFolderAsync() is { } result) SetRoot(result.Path);
    }

    private void Delete_Changed(object sender, RoutedEventArgs e) => DeleteWarning.IsOpen = DeleteFromPhone;
}
