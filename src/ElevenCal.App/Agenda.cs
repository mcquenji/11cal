using System.ComponentModel;
using System.Globalization;
using ElevenCal.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;

namespace ElevenCal;

/// <summary>One heading of the agenda with the events below it.</summary>
public sealed partial class AgendaDay(string heading, string note, IEnumerable<AgendaItem> items) : List<AgendaItem>(items)
{
    public string Heading { get; } = heading;

    /// <summary>Stands in for the events when there are none.</summary>
    public string Note { get; } = note;

    public Visibility NoteVisibility => Note.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>What a screen reader says.</summary>
    public override string ToString() => Note.Length > 0 ? $"{Heading}, {Note}" : Heading;

    /// <summary>The first day, also when it is empty, and every day with events after it.</summary>
    public static List<AgendaDay> Build(CalendarService calendars, DateOnly from, int days, DateTime now)
    {
        var culture = CultureInfo.CurrentCulture;
        var result = new List<AgendaDay>();
        for (var offset = 0; offset < days; offset++)
        {
            var day = from.AddDays(offset);
            // A running event is listed on the first day and on the day it starts, not on every day in between.
            var events = calendars.EventsOn(day).Where(e => offset == 0 || e.FirstDay == day).ToList();
            if (offset > 0 && events.Count == 0)
                continue;

            var note = events.Count > 0 ? ""
                : calendars.IsLoaded(day, day) ? "No events"
                : calendars.IsSyncing ? "Loading events…"
                : "The events of this day could not be loaded.";
            result.Add(new AgendaDay(
                AgendaText.Heading(day, calendars.Today, culture), note,
                events.Select(e => new AgendaItem(e, day, calendars.FindCalendar(e.CalendarId), now))));
        }

        return result;
    }

    /// <summary>Everything that is visible, to tell whether a list has to be replaced.</summary>
    public static List<object> KeysOf(IEnumerable<AgendaDay> days) =>
        days.SelectMany(d => d.Select(i => i.Key).Prepend(d.Heading + d.Note)).ToList();
}

/// <summary>An event as shown on one day of the agenda.</summary>
public sealed partial class AgendaItem : INotifyPropertyChanged
{
    /// <summary>A meeting this close gets the coloured button.</summary>
    private static readonly TimeSpan Soon = TimeSpan.FromMinutes(10);

    private bool _isExpanded;

    /// <param name="date">The date in words, for a list that is not grouped by day.</param>
    public AgendaItem(EventOccurrence e, DateOnly day, CalendarSource? calendar, DateTime now, string? date = null)
    {
        var isPast = EventVisuals.IsPast(e, now);
        var isNow = !e.IsAllDay && e.Start <= now && now < e.End;
        var canJoin = e.IsMeeting && !isPast;
        var joinsNow = canJoin && !e.IsAllDay && e.Start - Soon <= now;

        Event = e;
        Title = e.Title;
        var when = AgendaText.When(e, day, CultureInfo.CurrentCulture);
        When = date is null ? when : $"{date}, {when}";
        Location = e.Place ?? "";
        Notes = e.Notes ?? "";
        CalendarName = calendar?.Name ?? "";
        Color = calendar?.Color ?? "#808080";
        JoinText = "Join " + e.MeetingService;
        JoinStyle = EventVisuals.Style(joinsNow ? "AccentButtonStyle" : "DefaultButtonStyle");
        Opacity = isPast ? 0.55 : 1;
        NowVisibility = Show(isNow);
        JoinVisibility = Show(canJoin);
        // Everything that is visible, so a refresh can tell whether it would change anything.
        // Reminders are not, and a list would never equal its re-read copy.
        Key = (e with { Reminders = [] }, day, Color, CalendarName, isPast, isNow, joinsNow);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public object Key { get; }
    public EventOccurrence Event { get; }
    public string Title { get; }
    public string When { get; }
    public string Location { get; }
    public string Notes { get; }
    public string CalendarName { get; }
    public string Color { get; }

    /// <summary>For the tooltip and screen readers. The button itself only says "Join".</summary>
    public string JoinText { get; }
    public Style JoinStyle { get; }
    public double Opacity { get; }
    public Visibility NowVisibility { get; }
    public Visibility JoinVisibility { get; }

    public SolidColorBrush Brush => new(Colors.Parse(Color));
    public Visibility LocationVisibility => Show(Location.Length > 0);
    public Visibility NotesVisibility => Show(Notes.Length > 0);
    public Visibility LinkVisibility => Show(Event.Link is not null && !Event.IsMeeting);
    public Visibility DetailsVisibility => Show(_isExpanded);

    /// <summary>One line while closed, everything while open.</summary>
    public int MaxLines => _isExpanded ? 0 : 1;

    /// <summary>What a screen reader says.</summary>
    public override string ToString() => string.Join(", ", new[] { Title, When, Location, CalendarName }.Where(s => s.Length > 0));

    public void ToggleDetails()
    {
        _isExpanded = !_isExpanded;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(DetailsVisibility)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(MaxLines)));
    }

    private static Visibility Show(bool visible) => visible ? Visibility.Visible : Visibility.Collapsed;
}

internal static class Colors
{
    /// <summary>Reads #RRGGBB.</summary>
    public static Windows.UI.Color Parse(string hex)
    {
        var value = Convert.ToUInt32(hex[1..], 16);
        return Windows.UI.Color.FromArgb(255, (byte)(value >> 16), (byte)(value >> 8), (byte)value);
    }
}
