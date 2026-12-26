namespace ElevenCal.Core;

/// <summary>
/// Decides which reminders to show, each one once. A reminder that came due while the PC was off, or that reaches
/// this PC late because of the sync, still counts as long as its event is not over.
/// </summary>
public sealed class ReminderSchedule(CalendarService calendars, CalendarStore store, TimeProvider time)
{
    /// <summary>The longest wait between two checks. It catches wake-ups, clock changes and new events.</summary>
    private static readonly TimeSpan MaxWait = TimeSpan.FromMinutes(1);

    /// <summary>An event without a length is over the moment it starts, so its reminder needs a little leeway.</summary>
    private static readonly TimeSpan Leeway = TimeSpan.FromMinutes(5);

    /// <summary>An account that keeps failing must not make this look back forever.</summary>
    private static readonly TimeSpan MaxLookBack = TimeSpan.FromDays(7);

    private AppData Data => store.Data;

    /// <summary>Returns the events to remind of now and remembers them as shown.</summary>
    public List<EventOccurrence> TakeDue()
    {
        var now = time.GetLocalNow();
        var since = Data.RemindersSince is { } saved && saved <= now ? saved : now;
        if (now - since > MaxLookBack)
            since = now - MaxLookBack;

        var result = Data.ShowReminders ? Find(Local(since), now.DateTime) : [];

        // Before a sync has succeeded, a reminder from the time since the last one can still turn up.
        if (calendars.LastSync is { } sync && calendars.Accounts.All(a => calendars.ErrorOf(a) is null) && sync - Leeway > since)
            since = sync - Leeway;
        var isFirst = Data.RemindersSince is null;
        Data.RemindersSince = since;
        foreach (var (key, _) in Data.ShownReminders.Where(r => r.Value <= Local(since)).ToList())
            Data.ShownReminders.Remove(key);
        if (result.Count > 0 || isFirst)
            store.Save();
        return result;
    }

    /// <summary>How long to wait until the next check.</summary>
    public TimeSpan UntilNext()
    {
        var now = time.GetLocalNow().DateTime;
        var next = calendars.VisibleEvents.SelectMany(e => e.Reminders).Where(r => r > now).DefaultIfEmpty(DateTime.MaxValue).Min();
        return next - now < MaxWait ? next - now : MaxWait;
    }

    private List<EventOccurrence> Find(DateTime since, DateTime now)
    {
        var result = new List<EventOccurrence>();
        foreach (var e in calendars.VisibleEvents.Where(e => e.Reminders.Count > 0))
        {
            // Of several missed reminders for one event, the last one is enough.
            var due = e.Reminders.Where(r => r > since && r <= now).DefaultIfEmpty().Max();
            if (due == default || (e.End <= now && now - due > Leeway))
                continue;
            if (Data.ShownReminders.TryAdd($"{e.CalendarId:N} {e.Start:s} {due:s} {e.Title}", due))
                result.Add(e);
        }

        return result.OrderBy(e => e.Start).ToList();
    }

    private DateTime Local(DateTimeOffset value) => TimeZoneInfo.ConvertTime(value, time.LocalTimeZone).DateTime;
}
