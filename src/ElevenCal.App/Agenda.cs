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
}

/// <summary>An event as shown on one day of the agenda.</summary>
public sealed partial class AgendaItem : INotifyPropertyChanged
{
    private bool _isExpanded;

    public AgendaItem(EventOccurrence e, DateOnly day, CalendarSource? calendar, DateTime now)
    {
        var isPast = e.End <= now && !(e.IsAllDay && e.OccursOn(DateOnly.FromDateTime(now)));
        var isNow = !e.IsAllDay && e.Start <= now && now < e.End;

        Title = e.Title;
        When = AgendaText.When(e, day, CultureInfo.CurrentCulture);
        Location = e.Location ?? "";
        Notes = e.Notes ?? "";
        CalendarName = calendar?.Name ?? "";
        Color = calendar?.Color ?? "#808080";
        Link = e.Link;
        Opacity = isPast ? 0.55 : 1;
        NowVisibility = Show(isNow);
        // Everything that is visible, so a refresh can tell whether it would change anything.
        // Reminders are not, and a list would never equal its re-read copy.
        Key = (e with { Reminders = [] }, day, Color, CalendarName, isPast, isNow);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public object Key { get; }
    public string Title { get; }
    public string When { get; }
    public string Location { get; }
    public string Notes { get; }
    public string CalendarName { get; }
    public string Color { get; }
    public Uri? Link { get; }
    public double Opacity { get; }
    public Visibility NowVisibility { get; }

    public SolidColorBrush Brush => new(Colors.Parse(Color));
    public Visibility LocationVisibility => Show(Location.Length > 0);
    public Visibility NotesVisibility => Show(Notes.Length > 0);
    public Visibility LinkVisibility => Show(Link is not null);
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
