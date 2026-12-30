using ElevenCal.Core;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace ElevenCal;

/// <summary>A calendar that can get events. Without a <see cref="Source"/> it is created when it is chosen.</summary>
public sealed class CalendarChoice
{
    private CalendarChoice(CalendarSource? source, string name, string account)
    {
        Source = source;
        Name = name;
        Account = account.Length > 0 && account != name ? $"  {account}" : "";
        Color = source?.Color ?? CalendarService.Colors[0];
    }

    public CalendarSource? Source { get; }
    public string Name { get; }
    public string Account { get; }
    public string Color { get; }
    public SolidColorBrush Brush => new(Colors.Parse(Color));

    /// <summary>What a screen reader says.</summary>
    public override string ToString() => Name + Account.Replace("  ", ", ");

    /// <summary>All calendars that can be edited, and a new one on this PC when there is none yet.</summary>
    internal static List<CalendarChoice> All(CalendarService calendars)
    {
        var result = calendars.EditableCalendars.Select(c => new CalendarChoice(c, c.Name, calendars.AccountOf(c)!.Name)).ToList();
        if (calendars.Accounts.All(a => a.Kind != AccountKind.Local))
            result.Add(new CalendarChoice(null, "New calendar on this PC", ""));
        return result;
    }

    /// <summary>The calendar itself, created if necessary.</summary>
    internal CalendarSource Take(CalendarService calendars) =>
        Source ?? calendars.Accounts.FirstOrDefault(a => a.Kind == AccountKind.Local)?.Calendars[0] ?? calendars.AddLocalCalendar();
}

/// <summary>A box to choose the calendar of an event.</summary>
public sealed partial class CalendarChooser : UserControl
{
    public CalendarChooser() => InitializeComponent();

    public event Action? Changed;

    public CalendarChoice? Selected => (CalendarChoice?)Box.SelectedItem;

    /// <param name="selected">The calendar to select, null for the one of new events.</param>
    internal void Fill(CalendarService calendars, Guid? selected = null)
    {
        var choices = CalendarChoice.All(calendars);
        var id = selected ?? calendars.DefaultCalendar?.Id;
        Box.ItemsSource = choices;
        Box.SelectedItem = choices.Find(c => c.Source?.Id == id) ?? choices[0];
    }

    private void OnSelectionChanged(object sender, SelectionChangedEventArgs e) => Changed?.Invoke();
}
