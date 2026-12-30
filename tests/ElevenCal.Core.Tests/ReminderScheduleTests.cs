using System.Globalization;

namespace ElevenCal.Core.Tests;

public sealed class ReminderScheduleTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("11cal-test").FullName;
    private readonly Clock _clock = new();
    private CalendarStore _store;
    private CalendarService _service;
    private ReminderSchedule _reminders;

    public ReminderScheduleTests() => (_store, _service, _reminders) = Start();

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    /// <summary>What starting the app does, with everything read from disk again.</summary>
    private (CalendarStore, CalendarService, ReminderSchedule) Start()
    {
        var store = new CalendarStore(_folder);
        var service = new CalendarService(store, new NoSecrets(), _clock);
        return (store, service, new ReminderSchedule(service, store, _clock));
    }

    private async Task RestartAsync()
    {
        (_store, _service, _reminders) = Start();
        await _service.LoadCacheAsync();
    }

    /// <summary>An hour-long event that reminds the given minutes ahead.</summary>
    private async Task<CalendarSource> AddEventAsync(string start, params int[] minutesAhead)
    {
        var calendar = new CalendarSource { Name = "Work", Color = "#000000" };
        var account = new Account { Kind = AccountKind.IcsLink, Name = "Work" };
        account.Calendars.Add(calendar);
        var time = DateTime.Parse(start, CultureInfo.InvariantCulture);
        var alarms = string.Concat(minutesAhead.Select(m => $"BEGIN:VALARM\nACTION:DISPLAY\nTRIGGER:-PT{m}M\nEND:VALARM\n"));
        _store.WriteEvents(calendar.Id, [new EventResource(IcsReaderTests.Document(
            $"BEGIN:VEVENT\nUID:a\nDTSTART:{time:yyyyMMdd'T'HHmmss}\nDURATION:PT1H\nSUMMARY:Standup\n{alarms}END:VEVENT"))]);
        _store.Data.Accounts.Add(account);
        _store.Save();
        await _service.LoadCacheAsync();
        return calendar;
    }

    private int DueAt(string time)
    {
        _clock.Set(time);
        return _reminders.TakeDue().Count;
    }

    [Fact]
    public async Task Shows_a_reminder_once_when_it_is_due()
    {
        await AddEventAsync("2026-12-25 10:00", 15);
        Assert.Equal(0, DueAt("2026-12-25 09:44:30"));
        Assert.Equal(TimeSpan.FromSeconds(30), _reminders.UntilNext());
        Assert.Equal(1, DueAt("2026-12-25 09:45"));
        Assert.Equal(0, DueAt("2026-12-25 09:45:10"));
        Assert.Equal(TimeSpan.FromMinutes(1), _reminders.UntilNext());

        await RestartAsync();
        Assert.Equal(0, DueAt("2026-12-25 09:46"));
    }

    [Fact]
    public async Task Catches_up_after_the_pc_was_off_but_not_on_events_that_are_over()
    {
        await AddEventAsync("2026-12-25 10:00", 15, 30);
        await AddEventAsync("2026-12-25 08:00", 15);
        Assert.Equal(0, DueAt("2026-12-24 20:00"));

        await RestartAsync();
        // Both reminders of the running event were missed. One is enough.
        Assert.Equal(1, DueAt("2026-12-25 10:20"));
        Assert.Equal(0, DueAt("2026-12-25 10:21"));
    }

    [Fact]
    public async Task Shows_a_reminder_that_was_due_before_the_event_was_synced()
    {
        _clock.Set("2026-12-25 09:30");
        await _service.SyncAsync();
        Assert.Equal(0, DueAt("2026-12-25 09:30"));

        _clock.Set("2026-12-25 09:50");
        await AddEventAsync("2026-12-25 10:00", 15);
        Assert.Equal(1, DueAt("2026-12-25 09:50"));
    }

    [Fact]
    public async Task A_new_account_does_not_bring_up_old_reminders()
    {
        Assert.Equal(0, DueAt("2026-12-20 09:00"));
        _clock.Set("2026-12-25 09:00");
        await _service.SyncAsync();
        Assert.Equal(0, DueAt("2026-12-25 09:00"));
        await AddEventAsync("2026-12-26 10:00", 60 * 24 * 2);
        Assert.Equal(0, DueAt("2026-12-25 09:01"));
    }

    [Fact]
    public async Task Stays_quiet_for_hidden_calendars_and_when_turned_off()
    {
        var calendar = await AddEventAsync("2026-12-25 10:00", 15, 5);
        Assert.Equal(0, DueAt("2026-12-25 09:00"));
        _store.Data.ShowReminders = false;
        Assert.Equal(0, DueAt("2026-12-25 09:45"));
        _store.Data.ShowReminders = true;
        calendar.IsVisible = false;
        Assert.Equal(0, DueAt("2026-12-25 09:46"));
        calendar.IsVisible = true;
        Assert.Equal(1, DueAt("2026-12-25 09:55"));
    }

    private sealed class Clock : TimeProvider
    {
        private DateTimeOffset _now = DateTimeOffset.Parse("2026-12-20T08:00:00Z", CultureInfo.InvariantCulture);

        public override TimeZoneInfo LocalTimeZone { get; } = TimeZoneInfo.FindSystemTimeZoneById("Europe/Vienna");

        public void Set(string local) => _now = new DateTimeOffset(
            TimeZoneInfo.ConvertTimeToUtc(DateTime.Parse(local, CultureInfo.InvariantCulture), LocalTimeZone));

        public override DateTimeOffset GetUtcNow() => _now;
    }

    private sealed class NoSecrets : ISecretStore
    {
        public string? Read(Guid accountId) => null;
        public void Write(Guid accountId, string secret) { }
        public void Delete(Guid accountId) { }
    }
}
