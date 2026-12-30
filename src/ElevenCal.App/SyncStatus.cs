using ElevenCal.Core;

namespace ElevenCal;

/// <summary>Words the state of the sync for the line at the bottom of the flyout and the sidebar.</summary>
/// <param name="Details">What went wrong for each account, null when all is well.</param>
internal sealed record SyncStatus(string Text, string? Details)
{
    public static SyncStatus Of(CalendarService calendars)
    {
        var failed = calendars.Accounts.Where(a => calendars.ErrorOf(a) is not null).ToList();
        var text = calendars.Accounts.Count == 0 ? ""
            : calendars.IsSyncing ? "Syncing…"
            : failed.Count > 0 ? $"Could not sync {string.Join(", ", failed.Select(a => a.Name))}"
            : calendars.LastSync is { } last ? $"Synced at {last:t}"
            : "";
        return new SyncStatus(text, failed.Count > 0 ? string.Join("\n", failed.Select(calendars.ErrorOf)) : null);
    }
}
