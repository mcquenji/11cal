using System.Globalization;

namespace ElevenCal.Core;

/// <summary>Words dates and times for the agenda. Dates follow the regional format, like the Windows calendar does.</summary>
public static class AgendaText
{
    public static string Heading(DateOnly day, DateOnly today, CultureInfo culture) => (day.DayNumber - today.DayNumber) switch
    {
        0 => "Today",
        1 => "Tomorrow",
        -1 => "Yesterday",
        _ => LongDay(day, culture),
    };

    /// <summary>The long date without its year, for example "Freitag, 25. Dezember".</summary>
    public static string LongDay(DateOnly day, CultureInfo culture) =>
        $"{day.ToString("dddd", culture)}, {day.ToString(culture.DateTimeFormat.MonthDayPattern, culture)}";

    /// <summary>When the event takes place, seen from one of the days it touches.</summary>
    public static string When(EventOccurrence e, DateOnly day, CultureInfo culture)
    {
        string Time(DateTime t) => t.ToString("t", culture);
        string Short(DateOnly d) => d.ToString("ddd", culture) + " " + d.ToString("M", culture);

        var lastsLonger = e.LastDay > day;
        if (e.IsAllDay)
            return lastsLonger ? $"All day, until {Short(e.LastDay)}" : "All day";
        if (e.FirstDay == day && !lastsLonger)
            return e.End == e.Start ? Time(e.Start) : $"{Time(e.Start)} – {Time(e.End)}";
        if (e.FirstDay == day)
            return $"{Time(e.Start)} – {Short(DateOnly.FromDateTime(e.End))}, {Time(e.End)}";
        return lastsLonger ? $"All day, until {Short(DateOnly.FromDateTime(e.End))}, {Time(e.End)}" : $"Until {Time(e.End)}";
    }
}
