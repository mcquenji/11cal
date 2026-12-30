namespace ElevenCal.Core;

/// <summary>Which occurrences of a repeating event a change is for.</summary>
public enum EditScope
{
    One,

    /// <summary>This one and all after it.</summary>
    Following,
    All,
}

public enum RepeatUnit
{
    Day,
    Week,
    Month,
    Year,
}

[Flags]
public enum WeekDays
{
    None = 0,
    Sunday = 1,
    Monday = 2,
    Tuesday = 4,
    Wednesday = 8,
    Thursday = 16,
    Friday = 32,
    Saturday = 64,
}

/// <summary>How an event repeats, as far as this app can edit it.</summary>
/// <param name="Days">On which days of the week, only for weeks.</param>
/// <param name="Until">The last day on which the event can start. At most one of this and <paramref name="Count"/> is set.</param>
/// <param name="Count">How many times the event takes place.</param>
public sealed record Repeat(RepeatUnit Unit, int Interval = 1, WeekDays Days = WeekDays.None, DateOnly? Until = null, int? Count = null)
{
    /// <summary>
    /// A rule from another program that has no equal here, such as "the second Tuesday of a month". It stays as long as
    /// it is not replaced. The other values mean nothing then.
    /// </summary>
    public string? OtherRule { get; init; }

    public static WeekDays On(DayOfWeek day) => (WeekDays)(1 << (int)day);
}

/// <summary>What a person can fill in for an event. Times are local and the end is exclusive, also for whole days.</summary>
public sealed record EventDraft
{
    public required Guid CalendarId { get; init; }
    public string Title { get; init; } = "";
    public required DateTime Start { get; init; }
    public required DateTime End { get; init; }
    public bool IsAllDay { get; init; }

    /// <summary>
    /// The time zone that the event follows when clocks change, null for the one of this PC. The times here are local
    /// all the same.
    /// </summary>
    public string? Zone { get; init; }
    public string Location { get; init; } = "";
    public string Notes { get; init; } = "";

    /// <summary>Null when the event does not repeat, or when only one of its occurrences is edited.</summary>
    public Repeat? Repeat { get; init; }

    /// <summary>When to remind, seen from the start. Negative is before it.</summary>
    public IReadOnlyList<TimeSpan> Reminders { get; init; } = [];

    public bool IsSame(EventDraft other) => Reminders.SequenceEqual(other.Reminders) && this with { Reminders = other.Reminders } == other;
}
