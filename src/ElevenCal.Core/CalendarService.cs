using System.Globalization;
using System.Net;

namespace ElevenCal.Core;

/// <summary>
/// Owns the accounts and their events. Call it from one thread (the UI thread): network and parsing run in the
/// background, but state only changes on the calling context.
/// </summary>
public sealed partial class CalendarService(CalendarStore store, ISecretStore secrets, TimeProvider time)
{
    private static readonly Uri ICloudServer = new("https://caldav.icloud.com/");
    private static readonly string[] Palette = ["#0078D4", "#C239B3", "#107C10", "#D83B01", "#8764B8", "#038387"];

    /// <summary>Unchanged calendars are still downloaded this often, because the synced range moves with today.</summary>
    private static readonly TimeSpan MaxCacheAge = TimeSpan.FromDays(7);

    /// <summary>How long before its start a meeting is offered to join.</summary>
    private static readonly TimeSpan JoinAhead = TimeSpan.FromMinutes(10);

    private readonly Dictionary<Guid, IReadOnlyList<EventOccurrence>> _events = [];
    private readonly Dictionary<Guid, string> _errors = [];
    private Task? _sync;
    private DateOnly? _extendedFrom;
    private DateOnly? _extendedTo;

    /// <summary>Raised when events, accounts or the sync state changed.</summary>
    public event Action? Changed;

    public IReadOnlyList<Account> Accounts => store.Data.Accounts;

    public bool IsSyncing => _sync is not null;

    public DateTimeOffset? LastSync { get; private set; }

    /// <summary>The first day events are kept for. <see cref="ExtendAsync"/> moves it.</summary>
    public DateOnly RangeStart => _extendedFrom is { } from && from < Today.AddYears(-1) ? from : Today.AddYears(-1);

    public DateOnly RangeEnd => _extendedTo is { } to && to > Today.AddYears(2) ? to : Today.AddYears(2);

    public DateOnly Today => DateOnly.FromDateTime(time.GetLocalNow().DateTime);

    public string? ErrorOf(Account account) => _errors.GetValueOrDefault(account.Id);

    /// <summary>All-day events first, then by time.</summary>
    public List<EventOccurrence> EventsOn(DateOnly day) => VisibleEvents
        .Where(e => e.OccursOn(day))
        .OrderBy(e => !e.IsAllDay)
        .ThenBy(e => e.Start)
        .ThenBy(e => e.Title, StringComparer.CurrentCulture)
        .ToList();

    public List<EventOccurrence> EventsBetween(DateOnly from, DateOnly to) =>
        VisibleEvents.Where(e => e.FirstDay <= to && e.LastDay >= from).ToList();

    /// <summary>Finds events that contain every word. Of a series only the next and the latest one count.</summary>
    /// <returns>Events that are not over, soonest first, and past ones, latest first.</returns>
    public (List<EventOccurrence> Upcoming, List<EventOccurrence> Past) Search(string text)
    {
        var words = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0)
            return ([], []);

        var now = time.GetLocalNow().DateTime;
        var compare = CultureInfo.CurrentCulture.CompareInfo;
        bool Contains(string? field, string word) => field is not null
            && compare.IndexOf(field, word, CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace) >= 0;
        static object Series(EventOccurrence e) => e.Uid.Length > 0 ? (e.CalendarId, e.Uid) : e;

        var found = VisibleEvents
            .Where(e => words.All(w => Contains(e.Title, w) || Contains(e.Location, w) || Contains(e.Notes, w)))
            .ToLookup(e => e.End > now);
        return (
            found[true].OrderBy(e => e.Start).DistinctBy(Series).ToList(),
            found[false].OrderByDescending(e => e.Start).DistinctBy(Series).ToList());
    }

    /// <summary>Online meetings that are running or about to start, the ones to join now.</summary>
    public List<EventOccurrence> MeetingsToJoin()
    {
        var now = time.GetLocalNow().DateTime;
        return VisibleEvents
            .Where(e => e.IsMeeting && !e.IsAllDay && e.Start - JoinAhead <= now && now < e.End)
            .OrderBy(e => e.Start)
            .ToList();
    }

    /// <summary>Whether the events of these days have been downloaded. Hidden calendars do not count.</summary>
    public bool IsLoaded(DateOnly from, DateOnly to) => Accounts
        .Where(a => a.Kind is not (AccountKind.IcsLink or AccountKind.Local))
        .SelectMany(a => a.Calendars)
        .Where(c => c.IsVisible)
        .All(c => Covers(c, from, to));

    /// <summary>Makes sure that the events of these days are there, however far away they are.</summary>
    public async Task ExtendAsync(DateOnly from, DateOnly to)
    {
        if (from >= RangeStart && to <= RangeEnd)
            return;

        // Whole years ahead, so that turning the page does not download again every time.
        if (from < RangeStart)
            _extendedFrom = new DateOnly(from.Year - 1, 1, 1);
        if (to > RangeEnd)
            _extendedTo = new DateOnly(to.Year + 1, 12, 31);

        // What is running started with the old range.
        if (_sync is { } running)
            await running;
        // Links and repeating events are complete already, they only have to be read further.
        await LoadCacheAsync();
        await SyncAsync();
    }

    internal IEnumerable<EventOccurrence> VisibleEvents => Accounts
        .SelectMany(a => a.Calendars)
        .Where(c => c.IsVisible)
        .SelectMany(c => _events.GetValueOrDefault(c.Id) ?? []);

    public CalendarSource? FindCalendar(Guid id) => Accounts.SelectMany(a => a.Calendars).FirstOrDefault(c => c.Id == id);

    /// <summary>Shows what was downloaded last time.</summary>
    public async Task LoadCacheAsync()
    {
        foreach (var calendar in Accounts.SelectMany(a => a.Calendars).ToList())
        {
            // The account may be removed in the meantime.
            while (FindCalendar(calendar.Id) is not null)
            {
                var before = _events.GetValueOrDefault(calendar.Id);
                var events = await Task.Run(() => Parse(calendar.Id, store.ReadEvents(calendar.Id)));
                // A sync or a change may have brought something newer. Then read that.
                if (!ReferenceEquals(before, _events.GetValueOrDefault(calendar.Id)))
                    continue;
                if (FindCalendar(calendar.Id) is not null)
                    _events[calendar.Id] = events;
                break;
            }
        }

        Changed?.Invoke();
    }

    /// <summary>Connects to a CalDAV server and keeps the account only when its calendars could be read.</summary>
    public async Task<Account> AddCalDavAsync(AccountKind kind, string server, string userName, string password, string? name = null)
    {
        var address = kind == AccountKind.ICloud ? ICloudServer : ParseServer(server);
        using var client = new CalDavClient(address, userName, password);
        List<Uri> homes;
        try
        {
            homes = await client.FindCalendarHomesAsync(address);
        }
        catch (CalendarException e) when (kind == AccountKind.ICloud
            && e.InnerException is HttpRequestException { StatusCode: HttpStatusCode.Unauthorized })
        {
            throw new CalendarException("iCloud did not accept this. Use an app-specific password, not the password of your Apple Account.", e);
        }

        var account = new Account
        {
            Kind = kind,
            Name = !string.IsNullOrWhiteSpace(name) ? name.Trim() : kind == AccountKind.ICloud ? "iCloud" : address.Host,
            UserName = userName,
            CalendarHomes = homes,
        };
        Merge(account, await client.ListCalendarsAsync(homes));
        if (account.Calendars.Count == 0)
            throw new CalendarException("The account has no calendars.");

        await AddAsync(account, password);
        return account;
    }

    public async Task<Account> AddIcsLinkAsync(string address, string? name = null)
    {
        var url = IcsLinkClient.ParseAddress(address);
        using var client = new IcsLinkClient();
        var document = (await client.FetchAsync(url, null))!.Value.Document;
        var header = await Task.Run(() => IcsReader.ReadHeader(document));
        var title = !string.IsNullOrWhiteSpace(name) ? name.Trim() : header.Name ?? url.Host;

        var account = new Account { Kind = AccountKind.IcsLink, Name = title };
        account.Calendars.Add(new CalendarSource { Name = title, Color = header.Color ?? NextColor() });
        await AddAsync(account, url.AbsoluteUri);
        return account;
    }

    public void Remove(Account account)
    {
        store.Data.Accounts.Remove(account);
        store.Save();
        secrets.Delete(account.Id);
        _errors.Remove(account.Id);
        foreach (var calendar in account.Calendars)
            Forget(calendar);
        Changed?.Invoke();
    }

    public void SetVisible(CalendarSource calendar, bool visible)
    {
        if (calendar.IsVisible == visible)
            return;
        calendar.IsVisible = visible;
        store.Save();
        Changed?.Invoke();
        // A hidden calendar is not kept up to date, so catch up when it comes back.
        if (visible)
            _ = SyncAsync();
    }

    /// <summary>Downloads what changed. Failures do not throw but are kept per account in <see cref="ErrorOf"/>.</summary>
    public Task SyncAsync()
    {
        return _sync ??= RunAsync();

        async Task RunAsync()
        {
            // Return to the caller first, so that _sync is set before anything below can finish.
            await Task.Yield();
            Changed?.Invoke();
            try
            {
                foreach (var account in Accounts.ToList())
                    await SyncAccountAsync(account);
                LastSync = time.GetLocalNow();
                store.Save();
            }
            finally
            {
                _sync = null;
                Changed?.Invoke();
            }
        }
    }

    private async Task AddAsync(Account account, string secret)
    {
        secrets.Write(account.Id, secret);
        store.Data.Accounts.Add(account);
        store.Save();
        Changed?.Invoke();
        // A sync that is already running started without this account.
        if (_sync is { } running)
            await running;
        await SyncAsync();
    }

    private async Task SyncAccountAsync(Account account)
    {
        if (account.Kind == AccountKind.Local)
            return;
        try
        {
            var secret = SecretOf(account);
            if (account.Kind == AccountKind.IcsLink)
                await SyncIcsLinkAsync(account, new Uri(secret));
            else
                await SyncCalDavAsync(account, secret);
            _errors.Remove(account.Id);
        }
        catch (CalendarException e)
        {
            _errors[account.Id] = e.Message;
        }
        catch (Exception e) when (e is IOException or HttpRequestException or UriFormatException or UnauthorizedAccessException)
        {
            _errors[account.Id] = "Sync failed: " + e.Message;
        }
    }

    private string SecretOf(Account account) => secrets.Read(account.Id)
        ?? throw new CalendarException("The saved password is missing. Remove the account and add it again.");

    private async Task SyncIcsLinkAsync(Account account, Uri url)
    {
        using var client = new IcsLinkClient();
        foreach (var calendar in account.Calendars.Where(c => c.IsVisible))
        {
            if (await client.FetchAsync(url, IsStale(calendar) ? null : calendar.ChangeTag) is { } answer)
                await StoreAsync(account, calendar, [new EventResource(answer.Document)], answer.ChangeTag, null, null);
        }
    }

    private async Task SyncCalDavAsync(Account account, string password)
    {
        using var client = new CalDavClient(account.CalendarHomes[0], account.UserName, password);
        var remote = await client.ListCalendarsAsync(account.CalendarHomes);
        Merge(account, remote);

        foreach (var calendar in account.Calendars.Where(c => c.IsVisible).ToList())
        {
            var tag = remote.First(r => r.Url == calendar.Url).ChangeTag;
            var (from, to) = (RangeStart, RangeEnd);
            var isComplete = Covers(calendar, _extendedFrom ?? DateOnly.MaxValue, _extendedTo ?? DateOnly.MinValue);
            if (tag is not null && tag == calendar.ChangeTag && isComplete && !IsStale(calendar))
                continue;

            // An event that is changed here in the meantime can be missing in the answer, so ask again.
            int edits;
            do
            {
                await EditsAsync();
                edits = _edits;
            }
            while (!await StoreAsync(account, calendar, await client.FetchEventsAsync(calendar.Url!, from, to), tag, from, to, edits));
        }
    }

    /// <param name="edits">The number of <see cref="_edits"/> before the download began, null where nothing can be edited.</param>
    /// <returns>False if the events were edited since, so that what was downloaded is outdated.</returns>
    private async Task<bool> StoreAsync(
        Account account, CalendarSource calendar, List<EventResource> resources, string? tag, DateOnly? from, DateOnly? to, int? edits = null)
    {
        var events = await Task.Run(() => Parse(calendar.Id, resources));
        // The account may have been removed while its events were on the way.
        if (!store.Data.Accounts.Contains(account))
            return true;
        if (edits is { } number && number != _edits)
            return false;

        store.WriteEvents(calendar.Id, resources);
        calendar.ChangeTag = tag;
        calendar.FetchedFrom = from;
        calendar.FetchedTo = to;
        calendar.FetchedAt = time.GetUtcNow();
        _events[calendar.Id] = events;
        Changed?.Invoke();
        return true;
    }

    /// <summary>Takes over calendars that were added, renamed, recoloured or deleted on the server.</summary>
    private void Merge(Account account, List<RemoteCalendar> remote)
    {
        foreach (var gone in account.Calendars.Where(c => remote.All(r => r.Url != c.Url)).ToList())
        {
            account.Calendars.Remove(gone);
            Forget(gone);
        }

        foreach (var item in remote)
        {
            if (account.Calendars.FirstOrDefault(c => c.Url == item.Url) is { } known)
            {
                known.Name = item.Name;
                known.Color = item.Color ?? known.Color;
                known.CanEdit = item.CanEdit;
            }
            else
            {
                var color = item.Color ?? NextColor(account.Calendars.Count);
                account.Calendars.Add(new CalendarSource { Url = item.Url, Name = item.Name, Color = color, CanEdit = item.CanEdit });
            }
        }
    }

    private void Forget(CalendarSource calendar)
    {
        _events.Remove(calendar.Id);
        store.DeleteEvents(calendar.Id);
    }

    /// <summary>False as well for events from before version 0.2, which did not keep where on the server they are.</summary>
    private static bool Covers(CalendarSource calendar, DateOnly from, DateOnly to) =>
        calendar.FetchedFrom <= from && calendar.FetchedTo >= to;

    private bool IsStale(CalendarSource calendar) =>
        calendar.FetchedAt is not { } fetched || time.GetUtcNow() - fetched > MaxCacheAge;

    private IReadOnlyList<EventOccurrence> Parse(Guid calendarId, IEnumerable<EventResource> resources) =>
        IcsReader.Read(resources, calendarId, RangeStart, RangeEnd, time.LocalTimeZone);

    private string NextColor(int offset = 0) => Palette[(Accounts.Sum(a => a.Calendars.Count) + offset) % Palette.Length];

    private static Uri ParseServer(string server)
    {
        server = server.Trim();
        if (!server.Contains("://"))
            server = "https://" + server;
        return Uri.TryCreate(server, UriKind.Absolute, out var uri) && uri.Scheme is "https" or "http"
            ? uri
            : throw new CalendarException("Enter the address of the server, for example https://cloud.example.com.");
    }
}
