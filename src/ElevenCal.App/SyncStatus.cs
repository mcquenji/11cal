using ElevenCal.Core;

namespace ElevenCal;

/// <summary>Words the state of the sync for the line at the bottom of the flyout and the sidebar.</summary>
/// <param name="Details">What went wrong for each account, null when all is well.</param>
/// <param name="CanSync">Whether there is anything to sync, and no sync is running.</param>
internal sealed record SyncStatus(string Text, string? Details, bool CanSync)
{
    public static SyncStatus Of(CalendarService calendars)
    {
        var failed = calendars.Accounts.Where(a => calendars.ErrorOf(a) is not null).ToList();
        var hasSync = calendars.Accounts.Any(a => a.Kind != AccountKind.Local);
        var text = !hasSync ? ""
            : calendars.IsSyncing ? "Syncing…"
            : failed.Count > 0 ? $"Could not sync {string.Join(", ", failed.Select(a => a.Name))}"
            : calendars.LastSync is { } last ? $"Synced at {last:t}"
            : "";
        return new SyncStatus(text, failed.Count > 0 ? string.Join("\n", failed.Select(calendars.ErrorOf)) : null, hasSync && !calendars.IsSyncing);
    }
}
