using System.Globalization;
using ElevenCal.Core;

namespace ElevenCal;

/// <summary>A choice of when to be reminded. Without an offset it is none.</summary>
public sealed record ReminderChoice(TimeSpan? Offset, string Text)
{
    private static readonly int[] Minutes = [0, 5, 10, 15, 30, 60, 120, 1440, 2880, 10080];

    /// <summary>For whole days, in hours from midnight: at nine on the day, the evening before, and so on.</summary>
    private static readonly int[] Hours = [9, -6, -15, -39, -159];

    public override string ToString() => Text;

    /// <summary>The reminders of a new event.</summary>
    public static List<TimeSpan> Default(AppData data, bool isAllDay) =>
        data.DefaultReminder is not { } minutes ? [] : [isAllDay ? TimeSpan.FromHours(Hours[0]) : -TimeSpan.FromMinutes(minutes)];

    /// <param name="own">One that has to be among them.</param>
    public static List<ReminderChoice> All(bool isAllDay, TimeSpan? own = null)
    {
        var offsets = isAllDay ? Hours.Select(h => TimeSpan.FromHours(h)) : Minutes.Select(m => -TimeSpan.FromMinutes(m));
        if (own is { } offset)
            offsets = offsets.Append(offset).Distinct().OrderDescending();
        return [new ReminderChoice(null, "No reminder"), .. offsets.Select(o => new ReminderChoice(o, AgendaText.Reminder(o, isAllDay, CultureInfo.CurrentCulture)))];
    }
}
