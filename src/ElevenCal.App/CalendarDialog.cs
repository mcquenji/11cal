using ElevenCal.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;

namespace ElevenCal;

/// <summary>Asks for the name and colour of a calendar on this PC.</summary>
internal static class CalendarDialog
{
    /// <summary>In the order of <see cref="CalendarService.Colors"/>.</summary>
    private static readonly string[] ColorNames = ["Blue", "Pink", "Green", "Orange", "Purple", "Teal"];

    /// <param name="calendar">The one to change, null to add one.</param>
    public static async Task ShowAsync(CalendarService calendars, CalendarSource? calendar, FrameworkElement owner)
    {
        var name = new TextBox { Header = "Name", Text = calendar?.Name ?? "", PlaceholderText = "My calendar" };
        // A list with one selection already has the keys and the looks of a choice.
        var colors = new GridView { SelectionMode = ListViewSelectionMode.Single, Margin = new Thickness(-4, 0, 0, 0) };
        AutomationProperties.SetName(colors, "Colour");
        foreach (var (color, colorName) in CalendarService.Colors.Zip(ColorNames))
        {
            var item = new GridViewItem
            {
                Tag = color,
                MinWidth = 0,
                MinHeight = 0,
                Padding = new Thickness(8),
                Content = new Ellipse { Width = 24, Height = 24, Fill = new SolidColorBrush(Colors.Parse(color)) },
            };
            AutomationProperties.SetName(item, colorName);
            ToolTipService.SetToolTip(item, colorName);
            colors.Items.Add(item);
            if (color == calendar?.Color)
                colors.SelectedItem = item;
        }

        var form = new StackPanel { Width = 320, Spacing = 8 };
        form.Children.Add(name);
        form.Children.Add(new TextBlock { Text = "Colour", Margin = new Thickness(0, 4, 0, -4) });
        form.Children.Add(colors);
        var result = await Dialogs.ShowAsync(new ContentDialog
        {
            Title = calendar is null ? "Add calendar" : "Edit calendar",
            Content = form,
            PrimaryButtonText = calendar is null ? "Add" : "Save",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
        }, owner);
        if (result != ContentDialogResult.Primary)
            return;
        calendar ??= calendars.AddLocalCalendar(name.Text);
        calendars.ChangeLocalCalendar(calendar, name.Text, (colors.SelectedItem as GridViewItem)?.Tag as string ?? calendar.Color);
    }
}
