using System.Net;

namespace ElevenCal.Core;

/// <summary>
/// Owns the accounts and their events. Call it from one thread (the UI thread): network and parsing run in the
/// background, but state only changes on the calling context.
/// </summary>
public sealed class CalendarService(CalendarStore store, ISecretStore secrets, TimeProvider time)
{
    private static readonly Uri ICloudServer = new("https://caldav.icloud.com/");
    private static readonly string[] Palette = ["#0078D4", "#C239B3", "#107C10", "#D83B01", "#8764B8", "#038387"];

    /// <summary>Unchanged calendars are still downloaded this often, because the synced range moves with today.</summary>
    private static readonly TimeSpan MaxCacheAge = TimeSpan.FromDays(7);

    private readonly Dictionary<Guid, IReadOnlyList<EventOccurrence>> _events = [];
    private readonly Dictionary<Guid, string> _errors = [];
    private Task? _sync;

    /// <summary>Raised when events, accounts or the sync state changed.</summary>
    public event Action? Changed;

    public IReadOnlyList<Account> Accounts => store.Data.Accounts;

    public bool IsSyncing => _sync is not null;

    public DateTimeOffset? LastSync { get; private set; }

    public DateOnly RangeStart => Today.AddYears(-1);

    public DateOnly RangeEnd => Today.AddYears(2);

    public DateOnly Today => DateOnly.FromDateTime(time.GetLocalNow().DateTime);

    public string? ErrorOf(Account account) => _errors.GetValueOrDefault(account.Id);

    /// <summary>All-day events first, then by time.</summary>
    public List<EventOccurrence> EventsOn(DateOnly day) => VisibleEvents
        .Where(e => e.OccursOn(day))
        .OrderBy(e => !e.IsAllDay)
        .ThenBy(e => e.Start)
        .ThenBy(e => e.Title, StringComparer.CurrentCulture)
        .ToList();

    internal IEnumerable<EventOccurrence> VisibleEvents => Accounts
        .SelectMany(a => a.Calendars)
        .Where(c => c.IsVisible)
        .SelectMany(c => _events.GetValueOrDefault(c.Id) ?? []);

    public CalendarSource? FindCalendar(Guid id) => Accounts.SelectMany(a => a.Calendars).FirstOrDefault(c => c.Id == id);

    /// <summary>Shows what was downloaded last time.</summary>
    public async Task LoadCacheAsync()
    {
        foreach (var calendar in Accounts.SelectMany(a => a.Calendars).ToList())
            _events[calendar.Id] = await Task.Run(() => Parse(calendar.Id, store.ReadEvents(calendar.Id)));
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
        try
        {
            var secret = secrets.Read(account.Id)
                ?? throw new CalendarException("The saved password is missing. Remove the account and add it again.");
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

    private async Task SyncIcsLinkAsync(Account account, Uri url)
    {
        using var client = new IcsLinkClient();
        foreach (var calendar in account.Calendars.Where(c => c.IsVisible))
        {
            if (await client.FetchAsync(url, IsStale(calendar) ? null : calendar.ChangeTag) is { } answer)
                await StoreAsync(account, calendar, [answer.Document], answer.ChangeTag);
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
            if (tag is not null && tag == calendar.ChangeTag && !IsStale(calendar))
                continue;
            await StoreAsync(account, calendar, await client.FetchEventsAsync(calendar.Url!, RangeStart, RangeEnd), tag);
        }
    }

    private async Task StoreAsync(Account account, CalendarSource calendar, List<string> documents, string? tag)
    {
        var events = await Task.Run(() => Parse(calendar.Id, documents));
        // The account may have been removed while its events were on the way.
        if (!store.Data.Accounts.Contains(account))
            return;

        store.WriteEvents(calendar.Id, documents);
        calendar.ChangeTag = tag;
        calendar.FetchedAt = time.GetUtcNow();
        _events[calendar.Id] = events;
        Changed?.Invoke();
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
            }
            else
            {
                var color = item.Color ?? NextColor(account.Calendars.Count);
                account.Calendars.Add(new CalendarSource { Url = item.Url, Name = item.Name, Color = color });
            }
        }
    }

    private void Forget(CalendarSource calendar)
    {
        _events.Remove(calendar.Id);
        store.DeleteEvents(calendar.Id);
    }

    private bool IsStale(CalendarSource calendar) =>
        calendar.FetchedAt is not { } fetched || time.GetUtcNow() - fetched > MaxCacheAge;

    private IReadOnlyList<EventOccurrence> Parse(Guid calendarId, List<string> documents) =>
        IcsReader.Read(documents, calendarId, RangeStart, RangeEnd, time.LocalTimeZone);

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
