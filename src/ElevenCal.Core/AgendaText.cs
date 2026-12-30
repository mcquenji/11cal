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

    /// <summary>When the event takes place, with its day, for a place that does not show the day already.</summary>
    public static string FullWhen(EventOccurrence e, DateOnly today, CultureInfo culture)
    {
        var day = e.FirstDay.Year == today.Year || Math.Abs(e.FirstDay.DayNumber - today.DayNumber) < 180
            ? LongDay(e.FirstDay, culture)
            : e.FirstDay.ToString("D", culture);
        return $"{day}\n{When(e, e.FirstDay, culture)}";
    }

    /// <summary>When a reminder comes, for example "15 minutes before" or "1 day before, 18:00".</summary>
    public static string Reminder(EventOccurrence e, DateTime due, CultureInfo culture)
    {
        static string Count(int number, string unit) => $"{number} {unit}{(number == 1 ? "" : "s")} before";

        var before = e.Start - due;
        if (e.IsAllDay || before.TotalDays >= 2)
        {
            var days = e.FirstDay.DayNumber - DateOnly.FromDateTime(due).DayNumber;
            return days > 0 ? $"{Count(days, "day")}, {due.ToString("t", culture)}" : $"At {due.ToString("t", culture)}";
        }

        return before == TimeSpan.Zero ? "At the start"
            : before < TimeSpan.Zero || before.TotalMinutes % 1 != 0 ? $"At {due.ToString("t", culture)}"
            : before.TotalDays == 1 ? Count(1, "day")
            : before.TotalMinutes % 60 == 0 ? Count((int)before.TotalHours, "hour")
            : Count((int)before.TotalMinutes, "minute");
    }

    /// <summary>A choice of when to be reminded, for example "15 minutes before" or "1 day before at 18:00".</summary>
    /// <param name="offset">Seen from the start. Negative is before it.</param>
    public static string Reminder(TimeSpan offset, bool isAllDay, CultureInfo culture)
    {
        if (isAllDay)
        {
            var days = (int)Math.Floor(offset.TotalDays);
            var time = TimeOnly.FromTimeSpan(offset - TimeSpan.FromDays(days)).ToString("t", culture);
            return days == 0 ? $"On the day at {time}" : $"{Count(Math.Abs(days), "day")} at {time}";
        }

        var minutes = (int)Math.Abs(offset.TotalMinutes);
        return minutes == 0 ? "At the start"
            : minutes % 10080 == 0 ? Count(minutes / 10080, "week")
            : minutes % 1440 == 0 ? Count(minutes / 1440, "day")
            : minutes % 60 == 0 ? Count(minutes / 60, "hour")
            : Count(minutes, "minute");

        string Count(int number, string unit) =>
            $"{number} {unit}{(number == 1 ? "" : "s")} {(offset < TimeSpan.Zero ? "before" : "after the start")}";
    }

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
