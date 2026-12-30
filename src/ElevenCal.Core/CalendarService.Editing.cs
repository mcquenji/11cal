namespace ElevenCal.Core;

/// <summary>A change that was made, to take it back.</summary>
public sealed class EventChange
{
    internal EventChange(params IReadOnlyList<Step> steps) => Steps = steps;

    /// <summary>Whether everything was as wanted before.</summary>
    public bool IsEmpty => Steps.Count == 0;

    internal IReadOnlyList<Step> Steps { get; }

    /// <param name="Before">The text of the entry before, null if there was none.</param>
    internal sealed record Step(Guid CalendarId, Uri Url, string? Before);
}

/// <summary>
/// Changes show at once and are taken back if they cannot be saved. Every method here throws a
/// <see cref="CalendarException"/> in that case.
/// </summary>
public sealed partial class CalendarService
{
    /// <summary>Changes run one after another, because each one builds on the version that the last one left.</summary>
    private readonly SemaphoreSlim _writing = new(1, 1);

    /// <summary>Goes up when a change begins and when it ends.</summary>
    private int _edits;

    /// <summary>The colours to choose from for a calendar on this PC.</summary>
    public static IReadOnlyList<string> Colors => Palette;

    public IReadOnlyList<CalendarSource> EditableCalendars => Accounts.SelectMany(a => a.Calendars).Where(c => c.CanEdit).ToList();

    /// <summary>Where new events go: the calendar used last, or the first one that is shown.</summary>
    public CalendarSource? DefaultCalendar
    {
        get
        {
            var calendars = EditableCalendars;
            return calendars.FirstOrDefault(c => c.Id == store.Data.DefaultCalendar)
                ?? calendars.FirstOrDefault(c => c.Id == store.Data.LastCalendar)
                ?? calendars.FirstOrDefault(c => c.IsVisible)
                ?? calendars.FirstOrDefault();
        }
    }

    public Account? AccountOf(CalendarSource calendar) => Accounts.FirstOrDefault(a => a.Calendars.Contains(calendar));

    public bool CanEdit(EventOccurrence e) => e.Resource is not null && FindCalendar(e.CalendarId) is { CanEdit: true };

    /// <summary>What to show for editing an event.</summary>
    public EventDraft DraftOf(EventOccurrence e, EditScope scope) =>
        scope == EditScope.Following && EventEditor.Split(TextOf(e), e, e.Uid, time.LocalTimeZone, time.GetUtcNow()) is { } parts
            ? EventEditor.Read(parts.After, e, EditScope.All, time.LocalTimeZone)
            : EventEditor.Read(TextOf(e), e, scope, time.LocalTimeZone);

    /// <summary>The event as it is now, null when it was deleted or moved.</summary>
    public EventOccurrence? FindAgain(EventOccurrence e)
    {
        var same = (_events.GetValueOrDefault(e.CalendarId) ?? []).Where(o => o.Resource == e.Resource && o.Uid == e.Uid).ToList();
        return same.FirstOrDefault(o => o.RecurrenceId == e.RecurrenceId) ?? (same.Count == 1 ? same[0] : null);
    }

    public async Task<EventChange> AddEventAsync(EventDraft draft)
    {
        var calendar = FindEditable(draft.CalendarId);
        var change = await EditAsync(async () =>
        {
            var uid = Guid.NewGuid().ToString();
            return new EventChange(await WriteAsync(calendar, NewUrl(calendar, uid), EventEditor.Create(draft, uid, time.LocalTimeZone, time.GetUtcNow())));
        });
        RememberCalendar(calendar);
        return change;
    }

    /// <param name="shown">What <see cref="DraftOf"/> returned when the editing began.</param>
    /// <param name="draft">The same with the changes in it.</param>
    /// <exception cref="ConflictException">The event is not the one that was shown any more.</exception>
    public Task<EventChange> ChangeEventAsync(EventOccurrence e, EventDraft shown, EventDraft draft, EditScope scope) => EditAsync(async () =>
    {
        if (draft.IsSame(shown))
            return new EventChange();
        if (!IsCurrent(e) || !shown.IsSame(DraftOf(e, scope)))
            throw new ConflictException();

        var (local, now, uid) = (time.LocalTimeZone, time.GetUtcNow(), Guid.NewGuid().ToString());
        var source = FindEditable(e.CalendarId);
        var target = FindEditable(draft.CalendarId);
        var text = TextOf(e);
        string? rest = null;
        string changed;
        if (scope == EditScope.Following && EventEditor.Split(text, e, uid, local, now) is { } parts)
        {
            rest = parts.Before;
            changed = EventEditor.Change(parts.After, e with { Uid = uid }, draft, EditScope.All, local, now);
        }
        else
        {
            changed = EventEditor.Change(text, e, draft, scope == EditScope.One ? EditScope.One : EditScope.All, local, now);
            if (target == source)
                return new EventChange(await WriteAsync(source, e.Resource!, changed));
            // Servers do not agree on how to move an event, so it becomes a new one in the other calendar.
            changed = EventEditor.WithUid(changed, uid);
        }

        var added = await WriteAsync(target, NewUrl(target, uid), changed);
        try
        {
            return new EventChange(added, await WriteAsync(source, e.Resource!, rest));
        }
        catch (CalendarException)
        {
            // Better the old event than both.
            await WriteAsync(target, added.Url, null);
            throw;
        }
    });

    public Task<EventChange> DeleteEventAsync(EventOccurrence e, EditScope scope) => EditAsync(async () =>
    {
        if (!IsCurrent(e))
            throw new ConflictException();
        var rest = scope == EditScope.Following
            ? EventEditor.Split(TextOf(e), e, e.Uid, time.LocalTimeZone, time.GetUtcNow())?.Before
            : EventEditor.Delete(TextOf(e), e, scope, time.GetUtcNow());
        return new EventChange(await WriteAsync(FindEditable(e.CalendarId), e.Resource!, rest));
    });

    public Task UndoAsync(EventChange change) => EditAsync(async () =>
    {
        foreach (var step in change.Steps.Reverse())
            await WriteAsync(FindEditable(step.CalendarId), step.Url, step.Before);
        return change;
    });

    /// <summary>How many of the events the calendar has already. Adding them again brings them up to date.</summary>
    public int CountKnown(IEnumerable<FileEvent> events, CalendarSource calendar)
    {
        var known = (_events.GetValueOrDefault(calendar.Id) ?? []).Select(e => e.Uid).ToHashSet();
        return events.Count(e => known.Contains(e.Uid));
    }

    /// <summary>Adds the events of a file to a calendar.</summary>
    /// <param name="progress">Told how many are done.</param>
    public async Task<EventChange> ImportAsync(IReadOnlyList<FileEvent> events, CalendarSource calendar, IProgress<int>? progress = null)
    {
        var change = await EditAsync(async () =>
        {
            var account = AccountOf(calendar)!;
            var resources = store.ReadEvents(calendar.Id);
            var known = await Task.Run(() => resources.Where(r => r.Url is not null).DistinctBy(UidOf).ToDictionary(UidOf));
            using var client = account.Kind == AccountKind.Local ? null : Connect(account);
            var steps = new List<EventChange.Step>();
            _edits++;
            try
            {
                foreach (var e in events)
                {
                    var before = known.GetValueOrDefault(e.Uid);
                    var after = client is null
                        ? new EventResource(e.Text, before?.Url ?? NewUrl(calendar, Guid.NewGuid().ToString()))
                        : await SaveAsync(client, e, before);
                    resources.RemoveAll(r => r.Url == after.Url);
                    resources.Add(after);
                    steps.Add(new EventChange.Step(calendar.Id, after.Url!, before?.Text));
                    progress?.Report(steps.Count);
                }
            }
            catch (CalendarException error) when (steps.Count > 0)
            {
                throw new CalendarException($"{steps.Count} of {events.Count} events were added. {error.Message}", error);
            }
            finally
            {
                if (steps.Count > 0 && Accounts.Contains(account))
                {
                    store.WriteEvents(calendar.Id, resources);
                    _events[calendar.Id] = await Task.Run(() => Parse(calendar.Id, resources));
                }

                _edits++;
                Changed?.Invoke();
            }

            return new EventChange(steps);
        });
        RememberCalendar(calendar);
        return change;

        async Task<EventResource> SaveAsync(CalDavClient client, FileEvent e, EventResource? before)
        {
            try
            {
                return await client.SaveEventAsync(before?.Url ?? NewUrl(calendar, Guid.NewGuid().ToString()), e.Text, before);
            }
            catch (ConflictException) when (before is null)
            {
                // The server has an event with this name that is too far away to be known here.
                var uid = Guid.NewGuid().ToString();
                return await client.SaveEventAsync(NewUrl(calendar, uid), EventEditor.WithUid(e.Text, uid), null);
            }
        }
    }

    /// <summary>Creates a calendar that exists only on this PC.</summary>
    public CalendarSource AddLocalCalendar(string? name = null)
    {
        var account = Accounts.FirstOrDefault(a => a.Kind == AccountKind.Local);
        if (account is null)
        {
            account = new Account { Kind = AccountKind.Local, Name = "On this PC" };
            store.Data.Accounts.Add(account);
        }

        var calendar = new CalendarSource { Name = !string.IsNullOrWhiteSpace(name) ? name.Trim() : "My calendar", Color = NextColor(), CanEdit = true };
        account.Calendars.Add(calendar);
        store.Save();
        Changed?.Invoke();
        return calendar;
    }

    public void ChangeLocalCalendar(CalendarSource calendar, string name, string color)
    {
        calendar.Name = !string.IsNullOrWhiteSpace(name) ? name.Trim() : calendar.Name;
        calendar.Color = color;
        store.Save();
        Changed?.Invoke();
    }

    /// <summary>Deletes a calendar on this PC with all of its events.</summary>
    public void RemoveLocalCalendar(CalendarSource calendar)
    {
        var account = AccountOf(calendar)!;
        if (account.Calendars.Count == 1)
        {
            Remove(account);
            return;
        }

        account.Calendars.Remove(calendar);
        store.Save();
        Forget(calendar);
        Changed?.Invoke();
    }

    /// <summary>How many events are kept for a calendar. A series counts as one.</summary>
    public int CountEvents(CalendarSource calendar) => store.ReadEvents(calendar.Id).Count;

    private async Task<EventChange> EditAsync(Func<Task<EventChange>> edit)
    {
        await _writing.WaitAsync();
        try
        {
            return await edit();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new CalendarException("The change could not be saved on this PC: " + e.Message, e);
        }
        finally
        {
            _writing.Release();
        }
    }

    /// <summary>Waits until no change is on its way.</summary>
    private async Task EditsAsync()
    {
        await _writing.WaitAsync();
        _writing.Release();
    }

    /// <param name="text">Null deletes the entry.</param>
    private async Task<EventChange.Step> WriteAsync(CalendarSource calendar, Uri url, string? text)
    {
        var account = AccountOf(calendar)!;
        var before = store.ReadEvents(calendar.Id).FirstOrDefault(r => r.Url == url);
        _edits++;
        Show(calendar, url, text);
        try
        {
            var after = text is null ? null : new EventResource(text, url);
            if (account.Kind != AccountKind.Local)
            {
                using var client = Connect(account);
                if (text is not null)
                    after = await client.SaveEventAsync(url, text, before);
                else if (before is not null)
                    await client.DeleteEventAsync(before);
            }

            // Read again, because a sync can have brought something else in the meantime.
            var resources = store.ReadEvents(calendar.Id);
            resources.RemoveAll(r => r.Url == url);
            if (after is not null)
                resources.Add(after);
            // The account may have been removed since.
            if (Accounts.Contains(account))
                store.WriteEvents(calendar.Id, resources);
            if (after?.Text != text)
                Show(calendar, url, after?.Text);
            return new EventChange.Step(calendar.Id, url, before?.Text);
        }
        catch (Exception e)
        {
            Show(calendar, url, before?.Text);
            if (e is ConflictException)
            {
                calendar.ChangeTag = null;
                _ = SyncAsync();
            }

            throw;
        }
        finally
        {
            _edits++;
        }
    }

    /// <summary>Replaces the occurrences of one entry.</summary>
    private void Show(CalendarSource calendar, Uri url, string? text)
    {
        if (FindCalendar(calendar.Id) is null)
            return;
        var others = (_events.GetValueOrDefault(calendar.Id) ?? []).Where(e => e.Resource != url);
        _events[calendar.Id] = [.. others, .. text is null ? [] : Parse(calendar.Id, [new EventResource(text, url)])];
        Changed?.Invoke();
    }

    /// <summary>Whether an event is still where it was when the person saw it.</summary>
    private bool IsCurrent(EventOccurrence e) => (_events.GetValueOrDefault(e.CalendarId) ?? [])
        .Any(o => (o.Resource, o.Uid, o.RecurrenceId, o.Start, o.End) == (e.Resource, e.Uid, e.RecurrenceId, e.Start, e.End));

    private string TextOf(EventOccurrence e) =>
        store.ReadEvents(e.CalendarId).FirstOrDefault(r => r.Url == e.Resource)?.Text ?? throw new ConflictException();

    private CalendarSource FindEditable(Guid id) => FindCalendar(id) is { CanEdit: true } calendar
        ? calendar
        : throw new CalendarException("This calendar cannot be changed.");

    private void RememberCalendar(CalendarSource calendar)
    {
        store.Data.LastCalendar = calendar.Id;
        store.Save();
    }

    private CalDavClient Connect(Account account) => new(account.CalendarHomes[0], account.UserName, SecretOf(account));

    private static Uri NewUrl(CalendarSource calendar, string uid) => calendar.Url is { } folder
        ? new Uri(folder.AbsoluteUri.TrimEnd('/') + $"/{uid}.ics")
        : new Uri("local:" + uid);

    private static string UidOf(EventResource resource)
    {
        try
        {
            return IcsComponent.Parse(resource.Text)[0].Children.Find(c => c.Name == "VEVENT")?.Find("UID")?.Text ?? resource.Url!.AbsoluteUri;
        }
        catch (FormatException)
        {
            return resource.Url!.AbsoluteUri;
        }
    }
}
