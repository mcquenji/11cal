using System.Globalization;
using System.Text.RegularExpressions;

namespace ElevenCal.Core;

/// <summary>The ways the calendar window can show events.</summary>
public enum CalendarMode
{
    Day,
    WorkWeek,
    Week,
    Month,
    Agenda,
}

/// <summary>The days one page of the calendar window shows.</summary>
public sealed partial record CalendarPeriod(CalendarMode Mode, DateOnly Day, DateOnly From, int Days)
{
    // Nobody plans outside of these years, and repeating events cannot be followed forever.
    private static readonly DateOnly Earliest = new(1950, 1, 1);
    private static readonly DateOnly Latest = new(2099, 12, 31);

    public DateOnly To => From.AddDays(Days - 1);

    /// <summary>The page that shows a certain day.</summary>
    public static CalendarPeriod Of(CalendarMode mode, DateOnly day, DayOfWeek firstDayOfWeek)
    {
        day = day < Earliest ? Earliest : day > Latest ? Latest : day;
        switch (mode)
        {
            case CalendarMode.WorkWeek:
                // The Monday inside the week that the week view would show.
                return new(mode, day, StartOfWeek(day, firstDayOfWeek).AddDays(((int)DayOfWeek.Monday - (int)firstDayOfWeek + 7) % 7), 5);
            case CalendarMode.Week:
                return new(mode, day, StartOfWeek(day, firstDayOfWeek), 7);
            case CalendarMode.Month:
                var first = new DateOnly(day.Year, day.Month, 1);
                var from = StartOfWeek(first, firstDayOfWeek);
                var weeks = (first.AddMonths(1).DayNumber - from.DayNumber + 6) / 7;
                return new(mode, day, from, weeks * 7);
            case CalendarMode.Agenda:
                return new(mode, day, day, 90);
            default:
                return new(mode, day, day, 1);
        }
    }

    public static DateOnly StartOfWeek(DateOnly day, DayOfWeek firstDayOfWeek) =>
        day.AddDays(-(((int)day.DayOfWeek - (int)firstDayOfWeek + 7) % 7));

    /// <summary>The day to show when going a number of pages forward or, with a negative number, back.</summary>
    public DateOnly Step(int pages) => Mode switch
    {
        CalendarMode.Day => Day.AddDays(pages),
        CalendarMode.Month => Day.AddMonths(pages),
        CalendarMode.Agenda => Day.AddDays(30 * pages),
        _ => Day.AddDays(7 * pages),
    };

    /// <summary>The heading of the page, in the regional format.</summary>
    public string Title(CultureInfo culture)
    {
        var format = culture.DateTimeFormat;
        if (Mode == CalendarMode.Month)
            return Day.ToString(format.YearMonthPattern, culture);

        var date = WeekdayName().Replace(format.LongDatePattern, "").Trim(' ', ',');
        if (Mode == CalendarMode.Day)
            return Day.ToString(date, culture);

        var sameYear = From.Year == To.Year;
        var end = date.Replace("MMMM", "MMM");
        var start = sameYear ? format.MonthDayPattern.Replace("MMMM", "MMM") : end;
        return $"{From.ToString(start, culture)} – {To.ToString(end, culture)}";
    }

    [GeneratedRegex("d{3,4}")]
    private static partial Regex WeekdayName();
}
