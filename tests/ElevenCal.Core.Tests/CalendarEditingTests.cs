namespace ElevenCal.Core.Tests;

public sealed class CalendarEditingTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("11cal-test").FullName;
    private readonly MemorySecrets _secrets = new();
    private readonly FakeServer _server = new();

    public void Dispose()
    {
        _server.Dispose();
        Directory.Delete(_folder, recursive: true);
    }

    private static DateOnly Today => DateOnly.FromDateTime(DateTime.Now);

    private static DateTime Noon => Today.ToDateTime(new TimeOnly(12, 0));

    private CalendarService NewService() => new(new CalendarStore(_folder), _secrets, TimeProvider.System);

    private async Task<(CalendarService Service, CalendarSource Calendar)> ConnectAsync()
    {
        var service = NewService();
        var account = await service.AddCalDavAsync(AccountKind.CalDav, _server.Address, "ann", "secret");
        return (service, account.Calendars[0]);
    }

    private static EventDraft Draft(CalendarSource calendar, string title = "Lunch") =>
        new() { CalendarId = calendar.Id, Title = title, Start = Noon, End = Noon.AddHours(1) };

    private static Task<EventChange> Change(CalendarService service, EventOccurrence e, Func<EventDraft, EventDraft> change, EditScope scope = EditScope.All)
    {
        var shown = service.DraftOf(e, scope);
        return service.ChangeEventAsync(e, shown, change(shown), scope);
    }

    private static EventOccurrence Find(CalendarService service, string title) => Assert.Single(service.EventsOn(Today), e => e.Title == title);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Adds_changes_and_deletes_events_on_the_server(bool rewrites)
    {
        _server.RewritesEvents = rewrites;
        var (service, calendar) = await ConnectAsync();
        Assert.Equal([calendar], service.EditableCalendars);

        await service.AddEventAsync(Draft(calendar));
        var file = Assert.Single(_server.Files, f => f.Key != "a.ics");
        Assert.Contains("SUMMARY:Lunch", file.Value.Text);

        var lunch = Find(service, "Lunch");
        Assert.True(service.CanEdit(lunch));
        await Change(service, lunch, d => d with { Title = "Dinner" });
        Assert.Contains("SUMMARY:Dinner", _server.Files[file.Key].Text);
        Assert.Equal(rewrites, new CalendarStore(_folder).ReadEvents(calendar.Id).Any(r => r.Text.Contains("X-SERVER")));

        await service.DeleteEventAsync(Find(service, "Dinner"), EditScope.All);
        Assert.Equal("Standup", Assert.Single(service.EventsOn(Today)).Title);
        Assert.False(_server.Files.ContainsKey(file.Key));

        // What was saved is what the next start and the next sync show.
        var restarted = NewService();
        await restarted.LoadCacheAsync();
        Assert.Single(restarted.EventsOn(Today));
        await restarted.SyncAsync();
        Assert.Single(restarted.EventsOn(Today));
    }

    [Fact]
    public async Task Takes_changes_back()
    {
        var (service, calendar) = await ConnectAsync();
        var standup = Find(service, "Standup");
        var moved = await Change(service, standup, d => d with { Start = d.Start.AddHours(3), End = d.End.AddHours(3) });
        Assert.Equal(12, Find(service, "Standup").Start.Hour);
        await service.UndoAsync(moved);
        Assert.Equal(9, Find(service, "Standup").Start.Hour);

        var deleted = await service.DeleteEventAsync(Find(service, "Standup"), EditScope.All);
        Assert.Empty(_server.Files);
        await service.UndoAsync(deleted);
        Assert.Contains("a.ics", _server.Files);
        Find(service, "Standup");

        var added = await service.AddEventAsync(Draft(calendar));
        await service.UndoAsync(added);
        Assert.Single(_server.Files);
        Assert.Single(service.EventsOn(Today));
    }

    [Fact]
    public async Task Does_not_overwrite_what_another_device_changed()
    {
        var (service, _) = await ConnectAsync();
        var standup = Find(service, "Standup");
        _server.Files["a.ics"] = (_server.Files["a.ics"].Text.Replace("Standup", "Changed elsewhere"), 2);
        _server.Tag = "2";

        await Assert.ThrowsAsync<ConflictException>(
            () => Change(service, standup, d => d with { Title = "Mine" }));
        await service.SyncAsync();
        Assert.Equal("Changed elsewhere", Assert.Single(service.EventsOn(Today)).Title);
        Assert.DoesNotContain("Mine", _server.Files["a.ics"].Text);
    }

    [Fact]
    public async Task Shows_the_old_event_again_when_saving_fails()
    {
        var (service, calendar) = await ConnectAsync();
        var gate = new TaskCompletionSource();
        _server.Gate = gate.Task;
        var standup = Find(service, "Standup");
        var change = Change(service, standup, d => d with { Title = "Mine" });
        Find(service, "Mine");
        _server.Dispose();
        gate.SetResult();
        var error = await Assert.ThrowsAsync<CalendarException>(() => change);
        Assert.Contains("could not be reached", error.Message);
        Find(service, "Standup");

        await Assert.ThrowsAsync<CalendarException>(() => service.AddEventAsync(Draft(calendar)));
        Assert.Single(service.EventsOn(Today));
    }

    [Fact]
    public async Task A_sync_that_began_earlier_does_not_undo_a_change()
    {
        var (service, calendar) = await ConnectAsync();
        _server.Tag = "2";
        var gate = new TaskCompletionSource();
        _server.Gate = gate.Task;
        var sync = service.SyncAsync();
        await Task.Delay(50, TestContext.Current.CancellationToken);
        var add = service.AddEventAsync(Draft(calendar));
        gate.SetResult();
        await Task.WhenAll(sync, add);
        Find(service, "Lunch");
        Assert.Equal(2, new CalendarStore(_folder).ReadEvents(calendar.Id).Count);
    }

    [Fact]
    public async Task Leaves_calendars_alone_that_are_read_only()
    {
        _server.IsReadOnly = true;
        var (service, calendar) = await ConnectAsync();
        var link = await service.AddIcsLinkAsync(_server.Address + "private-token/basic.ics");
        Assert.Empty(service.EditableCalendars);
        Assert.All(service.EventsOn(Today), e => Assert.False(service.CanEdit(e)));
        await Assert.ThrowsAsync<CalendarException>(() => service.AddEventAsync(Draft(calendar)));
        await Assert.ThrowsAsync<CalendarException>(() => service.AddEventAsync(Draft(link.Calendars[0])));

        // The owner shares it for writing now.
        _server.IsReadOnly = false;
        await service.SyncAsync();
        Assert.Equal([calendar], service.EditableCalendars);
    }

    [Fact]
    public async Task Keeps_a_calendar_on_this_pc()
    {
        var service = NewService();
        var calendar = service.AddLocalCalendar();
        Assert.Equal("On this PC", Assert.Single(service.Accounts).Name);
        Assert.Same(calendar, service.DefaultCalendar);
        var draft = Draft(calendar) with { Repeat = new Repeat(RepeatUnit.Day) };
        await service.AddEventAsync(draft);
        await service.DeleteEventAsync(Find(service, "Lunch"), EditScope.One);
        Assert.Empty(service.EventsOn(Today));
        Assert.True(service.IsLoaded(Today.AddYears(5), Today.AddYears(5)));

        var restarted = NewService();
        await restarted.LoadCacheAsync();
        await restarted.SyncAsync();
        Assert.Null(restarted.ErrorOf(restarted.Accounts[0]));
        Assert.Single(restarted.EventsOn(Today.AddDays(1)));
        Assert.Empty(restarted.EventsOn(Today));

        var second = restarted.AddLocalCalendar("Second");
        restarted.RemoveLocalCalendar(restarted.Accounts[0].Calendars[0]);
        Assert.Equal([second], Assert.Single(restarted.Accounts).Calendars);
        Assert.Empty(restarted.EventsOn(Today.AddDays(1)));
        restarted.RemoveLocalCalendar(second);
        Assert.Empty(restarted.Accounts);
    }

    [Fact]
    public async Task Moves_events_between_calendars()
    {
        var (service, work) = await ConnectAsync();
        var local = service.AddLocalCalendar();
        var standup = Find(service, "Standup");
        var change = await Change(service, standup, d => d with { CalendarId = local.Id });
        Assert.Equal(local.Id, Find(service, "Standup").CalendarId);
        Assert.Empty(_server.Files);

        await service.UndoAsync(change);
        Assert.Equal(work.Id, Find(service, "Standup").CalendarId);
        Assert.Single(_server.Files);

        // The event may not get lost or doubled when the server does not take part.
        _server.IsReadOnly = true;
        standup = Find(service, "Standup");
        await Assert.ThrowsAsync<CalendarException>(
            () => Change(service, standup, d => d with { CalendarId = local.Id }));
        Assert.Equal(work.Id, Find(service, "Standup").CalendarId);
        Assert.Equal(0, service.CountEvents(local));
    }

    [Fact]
    public async Task Imports_a_file_and_brings_it_up_to_date_later()
    {
        var (service, work) = await ConnectAsync();
        var local = service.AddLocalCalendar();
        foreach (var calendar in new[] { work, local })
        {
            var before = service.EventsOn(Today).Count;
            var events = File("Flight", "Hotel");
            Assert.Equal(0, service.CountKnown(events, calendar));
            await service.ImportAsync(events, calendar);
            Assert.Equal(before + 2, service.EventsOn(Today).Count);

            events = File("Later flight", "Hotel");
            Assert.Equal(2, service.CountKnown(events, calendar));
            await service.ImportAsync(events, calendar);
            Assert.Equal(before + 2, service.EventsOn(Today).Count);
            Assert.Single(service.EventsOn(Today), e => e.Title == "Later flight" && e.CalendarId == calendar.Id);
            Assert.Same(calendar, service.DefaultCalendar);

            var change = await service.ImportAsync(File("Flight", "Hotel", "Dinner"), calendar);
            Assert.Equal(before + 3, service.EventsOn(Today).Count);
            await service.UndoAsync(change);
            Assert.Equal(before + 2, service.EventsOn(Today).Count);
            Assert.Single(service.EventsOn(Today), e => e.Title == "Later flight" && e.CalendarId == calendar.Id);
        }

        Assert.Equal(3, _server.Files.Count);

        static List<FileEvent> File(params string[] titles) => IcsFile.Read(
            IcsReaderTests.Document(string.Join('\n', titles.Select((t, i) => $"BEGIN:VEVENT\nUID:{i}\nDTSTART;VALUE=DATE:{Today:yyyyMMdd}\nSUMMARY:{t}\nEND:VEVENT"))),
            TimeZoneInfo.Local, DateTimeOffset.Now);
    }

    [Fact]
    public async Task An_event_that_did_not_change_is_not_saved()
    {
        var (service, _) = await ConnectAsync();
        var standup = Find(service, "Standup");
        await Change(service, standup, d => d with { Reminders = [] });
        Assert.Equal(1, _server.Files["a.ics"].Version);
    }

    [Fact]
    public async Task Notices_that_an_event_changed_while_it_was_edited()
    {
        var (service, _) = await ConnectAsync();
        var standup = Find(service, "Standup");
        var shown = service.DraftOf(standup, EditScope.All);
        _server.Files["a.ics"] = (_server.Files["a.ics"].Text.Replace("Standup", "Changed elsewhere"), 2);
        _server.Tag = "2";
        await service.SyncAsync();
        // This time the version is the latest one, but it is not what the person saw.
        await Assert.ThrowsAsync<ConflictException>(() => service.ChangeEventAsync(standup, shown, shown with { Location = "Room 1" }, EditScope.All));
        Assert.Equal("Changed elsewhere", service.FindAgain(standup)!.Title);
    }

    [Fact]
    public async Task Changes_and_deletes_an_event_and_all_after_it()
    {
        var (service, calendar) = await ConnectAsync();
        await service.AddEventAsync(Draft(calendar) with { Repeat = new Repeat(RepeatUnit.Day, Count: 5) });
        var third = Assert.Single(service.EventsOn(Today.AddDays(2)));
        Assert.Equal(3, service.DraftOf(third, EditScope.Following).Repeat!.Count);
        var change = await Change(service, third, d => d with { Title = "Later", Start = d.Start.AddHours(1), End = d.End.AddHours(1) }, EditScope.Following);
        Assert.Equal(["Lunch", "Lunch", "Later", "Later", "Later"], Titles());
        Assert.Equal(3, _server.Files.Count);

        await service.DeleteEventAsync(Assert.Single(service.EventsOn(Today.AddDays(3))), EditScope.Following);
        Assert.Equal(["Lunch", "Lunch", "Later"], Titles());

        // From the first one on, it is the whole series.
        await service.DeleteEventAsync(Assert.Single(service.EventsOn(Today.AddDays(2))), EditScope.Following);
        Assert.Equal(["Lunch", "Lunch"], Titles());
        Assert.Equal(2, _server.Files.Count);

        await service.UndoAsync(change);
        Assert.Equal(["Lunch", "Lunch", "Lunch", "Lunch", "Lunch"], Titles());

        IEnumerable<string> Titles() => service.EventsBetween(Today, Today.AddDays(9)).Where(e => e.Title != "Standup").OrderBy(e => e.Start).Select(e => e.Title);
    }

    [Fact]
    public void Uninstalling_keeps_only_calendars_that_are_nowhere_else()
    {
        var store = new CalendarStore(_folder);
        var (local, server) = (new CalendarSource { Name = "Mine", Color = "#000000" }, new CalendarSource { Name = "Work", Color = "#000000" });
        store.Data.Accounts.Add(new Account { Kind = AccountKind.Local, Name = "On this PC", Calendars = { local } });
        store.Data.Accounts.Add(new Account { Kind = AccountKind.CalDav, Name = "Server", Calendars = { server } });
        store.WriteEvents(local.Id, [new EventResource("a")]);
        store.WriteEvents(server.Id, [new EventResource("b")]);
        store.DeleteDownloads();

        var again = new CalendarStore(_folder);
        Assert.Equal("On this PC", Assert.Single(again.Data.Accounts).Name);
        Assert.Single(again.ReadEvents(local.Id));
        Assert.Equal(2, Directory.GetFiles(_folder).Length);

        again.Data.Accounts.Clear();
        again.DeleteDownloads();
        Assert.False(Directory.Exists(_folder));
        Directory.CreateDirectory(_folder);
    }
}
