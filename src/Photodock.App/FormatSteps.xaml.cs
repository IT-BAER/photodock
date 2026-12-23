using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Photodock.Device;

namespace Photodock.App;

/// <summary>Shows step by step where a phone is set to send or save JPEG photos and H.264 videos.</summary>
public sealed partial class FormatSteps : UserControl
{
    public FormatSteps(PhoneMaker maker)
    {
        InitializeComponent();
        switch (maker)
        {
            // The texts of the rows are the names on the phone (One UI 9 and iOS).
            case PhoneMaker.Samsung:
                AddStep("HintNotification", Row("PhoneUsb", "\uE88E"));
                AddStep("HintChoose", Row("PhoneTransfer", null, new RadioButton { IsChecked = true, MinWidth = 0 }));
                AddStep("HintTurnOn", Row("PhoneConvert", null, Switch(true)));
                AddNote(Strings.Format("HintRefresh", Strings.Get("Refresh")));
                AddNote(Strings.Format("HintNoSwitch", Strings.Get("PhoneHeif")));
                break;
            case PhoneMaker.Apple:
                AddStep("HintSettings", Row("PhoneCamera", "\uE722", Glyph("\uE76C")));
                AddStep("HintChoose", Row("PhoneFormats", null, Glyph("\uE76C")));
                AddStep("HintChoose", Row("PhoneCompatible", null, Glyph("\uE73E")));
                AddNote(Strings.Get("HintNewOnly"));
                break;
            default:
                AddStep("HintCameraSettings", Row("HintHeif", "\uE722", Switch(false)));
                AddNote(Strings.Get("HintNewOnly"));
                break;
        }
        Steps.RowDefinitions.Add(new RowDefinition { Height = new(9) });
        Grid.SetRowSpan(PhoneFrame, Steps.RowDefinitions.Count);
    }

    private void AddStep(string text, Grid row)
    {
        var index = Steps.RowDefinitions.Count;
        Steps.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var number = new Border
        {
            Style = (Style)Resources["Number"],
            Child = new TextBlock { Style = (Style)Resources["NumberText"], Text = (index + 1).ToString() },
        };
        var name = new TextBlock { Text = Strings.Get(text), TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, Margin = new(10, 5, 10, 5) };
        // Room for the round corners of the phone.
        if (index == 0) row.Margin = new(row.Margin.Left, 14, row.Margin.Right, row.Margin.Bottom);
        foreach (var (element, column) in new (FrameworkElement, int)[] { (number, 0), (name, 1), (row, 2) })
        {
            Grid.SetRow(element, index);
            Grid.SetColumn(element, column);
            Steps.Children.Add(element);
        }
    }

    private void AddNote(string text) => Notes.Children.Add(new TextBlock { Style = (Style)Resources["Note"], Text = text });

    private Grid Row(string text, string? glyph, FrameworkElement? end = null)
    {
        var row = new Grid
        {
            Style = (Style)Resources["PhoneRow"],
            ColumnDefinitions = { new() { Width = GridLength.Auto }, new(), new() { Width = GridLength.Auto } },
        };
        if (glyph is not null) row.Children.Add(Glyph(glyph));
        var name = new TextBlock { Text = Strings.Get(text), TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(name, 1);
        row.Children.Add(name);
        if (end is not null)
        {
            // Only a picture: a screen reader reads the name of the row and the text of the step.
            end.IsHitTestVisible = false;
            AutomationProperties.SetAccessibilityView(end, AccessibilityView.Raw);
            if (end is Control control) control.IsTabStop = false;
            Grid.SetColumn(end, 2);
            row.Children.Add(end);
        }
        return row;
    }

    private static FontIcon Glyph(string glyph) => new() { Glyph = glyph, FontSize = 16 };

    private static ToggleSwitch Switch(bool on) => new() { IsOn = on, OnContent = "", OffContent = "", MinWidth = 0 };
}
