using System.Globalization;

namespace ElevenCal.Core;

/// <summary>Reads and writes the rules of repeating events, for example FREQ=WEEKLY;BYDAY=MO,WE.</summary>
internal static class RepeatRule
{
    private const string CannotMove =
        "The rule of this repeating event is too special to move all of it to another day. Move only this event, or choose again how it repeats.";

    private static readonly string[] Units = ["DAILY", "WEEKLY", "MONTHLY", "YEARLY"];
    private static readonly string[] Days = ["SU", "MO", "TU", "WE", "TH", "FR", "SA"];
    private static readonly string[] Known = ["FREQ", "INTERVAL", "BYDAY", "BYMONTHDAY", "BYMONTH", "UNTIL", "COUNT", "WKST"];

    /// <param name="first">The start of the series, which gives a rule the days that it does not name.</param>
    public static Repeat Read(string rule, IcsTime first, TimeZoneInfo local)
    {
        var parts = Parts(rule);
        var other = new Repeat(RepeatUnit.Day) { OtherRule = rule };
        var unit = Array.IndexOf(Units, parts.GetValueOrDefault("FREQ")?.ToUpperInvariant());
        if (unit < 0 || parts.Keys.Except(Known).Any())
            return other;

        var result = new Repeat((RepeatUnit)unit, Number("INTERVAL") ?? 1, Count: Number("COUNT"));
        if (parts.TryGetValue("UNTIL", out var text) && IcsTime.Parse(text, null) is { } until)
            result = result with { Until = DateOnly.FromDateTime(until.ToLocal(local)) };

        var hasDays = parts.TryGetValue("BYDAY", out var names);
        // The rule means the days where the event was made, which can be others here.
        var days = hasDays ? ReadDays(names!, DaysAhead(first, local)) : Repeat.On(first.ToLocal(local).DayOfWeek);
        // Every day from Monday to Friday is the same as every week on those days.
        if (result is { Unit: RepeatUnit.Day, Interval: 1 } && hasDays)
            result = result with { Unit = RepeatUnit.Week };

        var hasDates = parts.ContainsKey("BYMONTHDAY") || parts.ContainsKey("BYMONTH");
        return result.Unit switch
        {
            RepeatUnit.Week when days is not null && !hasDates => result with { Days = days.Value },
            RepeatUnit.Day when !hasDays && !hasDates => result,
            RepeatUnit.Month when !hasDays && !parts.ContainsKey("BYMONTH") && IsOrMissing("BYMONTHDAY", first.Value.Day) => result,
            RepeatUnit.Year when !hasDays && IsOrMissing("BYMONTH", first.Value.Month) && IsOrMissing("BYMONTHDAY", first.Value.Day) => result,
            _ => other,
        };

        int? Number(string name) => parts.TryGetValue(name, out var value) && int.TryParse(value, out var number) && number > 0 ? number : null;

        bool IsOrMissing(string name, int value) => !parts.TryGetValue(name, out var found) || found == Text(value);
    }

    public static string Write(Repeat repeat, IcsTime first, TimeZoneInfo local)
    {
        if (repeat.OtherRule is { } rule)
            return rule;
        var parts = new List<string> { "FREQ=" + Units[(int)repeat.Unit] };
        if (repeat.Interval > 1)
            parts.Add($"INTERVAL={repeat.Interval}");
        if (repeat is { Unit: RepeatUnit.Week, Days: not WeekDays.None })
            parts.Add("BYDAY=" + WriteDays(repeat.Days, -DaysAhead(first, local)));
        if (repeat.Until is { } until)
            parts.Add("UNTIL=" + WriteUntil(until, first, local));
        else if (repeat.Count is { } count)
            parts.Add($"COUNT={count}");
        return string.Join(';', parts);
    }

    /// <summary>The first day on or after a day that the rule allows.</summary>
    public static DateTime Align(Repeat repeat, DateTime start)
    {
        while (repeat is { OtherRule: null, Unit: RepeatUnit.Week, Days: not WeekDays.None } && !repeat.Days.HasFlag(Repeat.On(start.DayOfWeek)))
            start = start.AddDays(1);
        return start;
    }

    /// <summary>Changes a rule so that an occurrence falls on another day, and the series ends as much later.</summary>
    /// <param name="first">The start of the series after the move. Only its form counts.</param>
    /// <param name="onlyThatDay">Whether just the one day of the week moved, of a series that has several.</param>
    /// <exception cref="CalendarException">The rule has no simple equal for the other day.</exception>
    public static string Move(string rule, DateTime from, DateTime to, IcsTime first, TimeZoneInfo local, out bool onlyThatDay)
    {
        onlyThatDay = false;
        var parts = Parts(rule);
        var days = (to.Date - from.Date).Days;
        if (days != 0)
        {
            if (parts.Keys.Except(Known).Any())
                throw new CalendarException(CannotMove);
            if (parts.TryGetValue("BYMONTHDAY", out var day))
                parts["BYMONTHDAY"] = day == Text(from.Day) ? Text(to.Day) : throw new CalendarException(CannotMove);
            if (parts.TryGetValue("BYMONTH", out var month))
                parts["BYMONTH"] = month == Text(from.Month) ? Text(to.Month) : throw new CalendarException(CannotMove);
            if (parts.TryGetValue("BYDAY", out var names))
                parts["BYDAY"] = MoveDays(names, from, to, out onlyThatDay);
        }

        if (parts.TryGetValue("UNTIL", out var text) && IcsTime.Parse(text, null) is { } until)
            parts["UNTIL"] = WriteUntil(DateOnly.FromDateTime(until.ToLocal(local)).AddDays(days), first, local);
        return Join(parts);
    }

    /// <summary>Lets a series end before one of its events.</summary>
    public static string EndBefore(string rule, IcsTime slot, TimeZoneInfo local)
    {
        var parts = Parts(rule);
        parts.Remove("COUNT");
        var isWithinDay = parts.GetValueOrDefault("FREQ")?.ToUpperInvariant() is "HOURLY" or "MINUTELY" or "SECONDLY";
        parts["UNTIL"] = isWithinDay
            ? new IcsTime(slot.Key.AddSeconds(-1), slot.Form == IcsTimeForm.Zoned ? IcsTimeForm.Utc : slot.Form).ToText()
            : WriteUntil(DateOnly.FromDateTime(slot.ToLocal(local)).AddDays(-1), slot, local);
        return Join(parts);
    }

    /// <summary>The same rule for a series that begins later.</summary>
    /// <param name="passed">How many times the event took place before.</param>
    public static string WithoutFirst(string rule, int passed)
    {
        var parts = Parts(rule);
        if (parts.TryGetValue("COUNT", out var text) && int.TryParse(text, out var count))
            parts["COUNT"] = Text(Math.Max(1, count - passed));
        return Join(parts);
    }

    public static bool HasCount(string rule) => Parts(rule).ContainsKey("COUNT");

    private static string MoveDays(string names, DateTime from, DateTime to, out bool onlyThatDay)
    {
        var days = (to.Date - from.Date).Days;
        onlyThatDay = names.Contains(',') && Math.Abs(days) < 7;
        if (ReadDays(names, 0) is { } set)
        {
            // Moving the Wednesday of a series on Monday and Wednesday leaves the Monday alone.
            return onlyThatDay
                ? WriteDays((set & ~Repeat.On(from.DayOfWeek)) | Repeat.On(to.DayOfWeek), 0)
                : WriteDays(set, days);
        }

        // The second Tuesday of a month becomes the third Friday, for example.
        var isLast = names.StartsWith('-');
        if (names.TrimStart('+', '-') is not { Length: 3 } name || !char.IsDigit(name[0]))
            throw new CalendarException(CannotMove);
        var place = (isLast ? DateTime.DaysInMonth(to.Year, to.Month) - to.Day : to.Day - 1) / 7;
        return $"{(isLast ? "-" : "")}{place + 1}{Days[(int)to.DayOfWeek]}";
    }

    private static string Join(OrderedDictionary<string, string> parts) => string.Join(';', parts.Select(p => $"{p.Key}={p.Value}"));

    private static OrderedDictionary<string, string> Parts(string rule)
    {
        var result = new OrderedDictionary<string, string>();
        foreach (var part in rule.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (part.IndexOf('=') is var equals and > 0)
                result[part[..equals].ToUpperInvariant()] = part[(equals + 1)..];
        }

        return result;
    }

    /// <summary>The end has the form of the start: a day for whole days, otherwise the end of that day.</summary>
    private static string WriteUntil(DateOnly until, IcsTime first, TimeZoneInfo local)
    {
        var form = first.Form == IcsTimeForm.Zoned ? new IcsTime(default, IcsTimeForm.Utc) : first;
        return IcsTime.FromLocal(until.ToDateTime(new TimeOnly(23, 59, 59)), local, form).ToText();
    }

    /// <summary>How many days later it is here when the series starts where it was made: 0, 1 or -1.</summary>
    private static int DaysAhead(IcsTime first, TimeZoneInfo local) => (first.ToLocal(local).Date - first.Value.Date).Days;

    /// <summary>Null when a day has a number, such as 2TU for the second Tuesday.</summary>
    private static WeekDays? ReadDays(string names, int shift)
    {
        var result = WeekDays.None;
        foreach (var name in names.Split(','))
        {
            var day = Array.IndexOf(Days, name.Trim().ToUpperInvariant());
            if (day < 0)
                return null;
            result |= (WeekDays)(1 << Turn(day + shift));
        }

        return result;
    }

    private static string WriteDays(WeekDays days, int shift) => string.Join(',', Enumerable.Range(1, 7)
        .Select(i => i % 7)
        .Where(i => days.HasFlag((WeekDays)(1 << Turn(i - shift))))
        .Select(i => Days[i]));

    private static int Turn(int day) => ((day % 7) + 7) % 7;

    private static string Text(int number) => number.ToString(CultureInfo.InvariantCulture);
}
