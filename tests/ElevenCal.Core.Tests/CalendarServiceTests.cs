using System.Collections.Concurrent;
using System.Net;
using System.Text;

namespace ElevenCal.Core.Tests;

public sealed class CalendarServiceTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("11cal-test").FullName;
    private readonly MemorySecrets _secrets = new();
    private readonly FakeServer _server = new();

    public void Dispose()
    {
        _server.Dispose();
        Directory.Delete(_folder, recursive: true);
    }

    private CalendarService NewService() => new(new CalendarStore(_folder), _secrets, TimeProvider.System);

    private static DateOnly Today => DateOnly.FromDateTime(DateTime.Now);

    [Fact]
    public async Task Connects_from_the_bare_server_address_and_reads_events()
    {
        var service = NewService();
        var account = await service.AddCalDavAsync(AccountKind.CalDav, _server.Address, "ann", "secret");

        // The reminder list and the plain folder are not calendars with events.
        var calendar = Assert.Single(account.Calendars);
        Assert.Equal("Work & home", calendar.Name);
        Assert.Equal("#FF2968", calendar.Color);
        Assert.Null(service.ErrorOf(account));
        Assert.Equal("Standup", Assert.Single(service.EventsOn(Today)).Title);
    }

    [Fact]
    public async Task Rejects_a_wrong_password_without_keeping_the_account()
    {
        var service = NewService();
        var error = await Assert.ThrowsAsync<CalendarException>(
            () => service.AddCalDavAsync(AccountKind.CalDav, _server.Address, "ann", "wrong"));
        Assert.Contains("did not accept", error.Message);
        Assert.Empty(service.Accounts);
        Assert.Empty(_secrets.Values);
    }

    [Fact]
    public async Task Downloads_again_only_when_the_calendar_changed()
    {
        var service = NewService();
        await service.AddCalDavAsync(AccountKind.CalDav, _server.Address, "ann", "secret");
        await service.SyncAsync();
        Assert.Equal(1, _server.Reports);

        _server.Tag = "2";
        _server.Title = "Renamed";
        await service.SyncAsync();
        Assert.Equal(2, _server.Reports);
        Assert.Equal("Renamed", Assert.Single(service.EventsOn(Today)).Title);
    }

    [Fact]
    public async Task Shows_cached_events_while_the_server_is_down()
    {
        await NewService().AddCalDavAsync(AccountKind.CalDav, _server.Address, "ann", "secret");
        _server.Dispose();

        var restarted = NewService();
        await restarted.LoadCacheAsync();
        await restarted.SyncAsync();
        Assert.Contains("could not be reached", restarted.ErrorOf(restarted.Accounts[0]));
        Assert.Single(restarted.EventsOn(Today));
    }

    [Fact]
    public async Task Never_writes_secrets_to_the_data_folder()
    {
        var service = NewService();
        await service.AddCalDavAsync(AccountKind.CalDav, _server.Address, "ann", "secret");
        await service.AddIcsLinkAsync(_server.Address + "private-token/basic.ics");
        foreach (var file in Directory.GetFiles(_folder))
        {
            var text = await File.ReadAllTextAsync(file);
            Assert.DoesNotContain("secret", text);
            Assert.DoesNotContain("private-token", text);
        }
    }

    [Fact]
    public async Task Hiding_and_removing_take_events_away()
    {
        var service = NewService();
        var account = await service.AddIcsLinkAsync(_server.Address + "private-token/basic.ics");
        Assert.Equal("Feed", account.Name);
        Assert.Single(service.EventsOn(Today));

        service.SetVisible(account.Calendars[0], false);
        Assert.Empty(service.EventsOn(Today));

        service.Remove(account);
        Assert.Empty(service.Accounts);
        Assert.Empty(_secrets.Values);
        Assert.Empty(Directory.GetFiles(_folder, "events-*"));
    }

    [Fact]
    public async Task Rejects_a_link_that_is_not_a_calendar()
    {
        var error = await Assert.ThrowsAsync<CalendarException>(() => NewService().AddIcsLinkAsync(_server.Address + "page.html"));
        Assert.Contains("not a calendar", error.Message);
    }

    [Theory]
    [InlineData("https://caldav.icloud.com/", "https://p38-caldav.icloud.com/1/", true)]
    [InlineData("https://example.com/", "https://dav.example.com/", true)]
    [InlineData("https://example.com/", "https://evil.com/", false)]
    [InlineData("https://example.com/", "https://evilexample.com/", false)]
    [InlineData("https://example.com/", "http://example.com/", false)]
    public void Password_stays_with_its_server(string server, string target, bool allowed)
    {
        var credentials = new ScopedCredentials(new Uri(server), new NetworkCredential("a", "b"));
        Assert.Equal(allowed, credentials.GetCredential(new Uri(target), "Basic") is not null);
        Assert.Null(credentials.GetCredential(new Uri(server), "NTLM"));
    }

    private sealed class MemorySecrets : ISecretStore
    {
        public ConcurrentDictionary<Guid, string> Values { get; } = [];
        public string? Read(Guid accountId) => Values.GetValueOrDefault(accountId);
        public void Write(Guid accountId, string secret) => Values[accountId] = secret;
        public void Delete(Guid accountId) => Values.TryRemove(accountId, out _);
    }

    /// <summary>Answers like a typical CalDAV server: discovery through well-known, principal and home.</summary>
    private sealed class FakeServer : IDisposable
    {
        private readonly HttpListener _listener = new();

        public FakeServer()
        {
            using var probe = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            Address = $"http://localhost:{((IPEndPoint)probe.LocalEndpoint).Port}/";
            probe.Stop();
            _listener.Prefixes.Add(Address);
            _listener.AuthenticationSchemeSelectorDelegate = request =>
                request.HttpMethod == "GET" ? AuthenticationSchemes.Anonymous : AuthenticationSchemes.Basic;
            _listener.Start();
            _ = ServeAsync();
        }

        public string Address { get; }
        public string Tag { get; set; } = "1";
        public string Title { get; set; } = "Standup";
        public int Reports { get; private set; }

        public void Dispose() => _listener.Close();

        private async Task ServeAsync()
        {
            while (_listener.IsListening)
            {
                HttpListenerContext context;
                try
                {
                    context = await _listener.GetContextAsync();
                }
                catch (Exception e) when (e is HttpListenerException or ObjectDisposedException)
                {
                    return;
                }

                var signedIn = context.User?.Identity is HttpListenerBasicIdentity { Name: "ann", Password: "secret" };
                var (status, body) = Answer(context.Request, context.Response, signedIn);
                context.Response.StatusCode = status;
                await context.Response.OutputStream.WriteAsync(Encoding.UTF8.GetBytes(body));
                context.Response.Close();
            }
        }

        private (int, string) Answer(HttpListenerRequest request, HttpListenerResponse response, bool signedIn)
        {
            var today = DateTime.Now.ToString("yyyyMMdd");
            var ics = IcsReaderTests.Document(
                $"X-WR-CALNAME:Feed\nBEGIN:VEVENT\nUID:a\nDTSTART:{today}T090000\nDURATION:PT1H\nSUMMARY:{Title}\nEND:VEVENT");
            if (request.Url!.AbsolutePath == "/private-token/basic.ics")
                return (200, ics);
            if (request.Url.AbsolutePath == "/page.html")
                return (200, "<html></html>");

            if (!signedIn)
                return (401, "");

            switch (request.HttpMethod, request.Url.AbsolutePath)
            {
                case ("PROPFIND", "/.well-known/caldav"):
                    response.AddHeader("Location", "/dav/");
                    return (301, "");
                case ("PROPFIND", "/dav/"):
                    return Multi(Entry("/dav/", "<d:current-user-principal><d:href>/dav/ann/</d:href></d:current-user-principal>"));
                case ("PROPFIND", "/dav/ann/"):
                    return Multi(Entry("/dav/ann/", "<c:calendar-home-set><d:href>/dav/ann/cal/</d:href></c:calendar-home-set>"));
                case ("PROPFIND", "/dav/ann/cal/") when request.Headers["Depth"] == "1":
                    return Multi(
                        Entry("/dav/ann/cal/", "<d:resourcetype><d:collection/></d:resourcetype>")
                        + Entry("/dav/ann/cal/work/", $"""
                            <d:resourcetype><d:collection/><c:calendar/></d:resourcetype>
                            <d:displayname>Work &amp; home</d:displayname><cs:getctag>{Tag}</cs:getctag>
                            <a:calendar-color>#FF2968FF</a:calendar-color>
                            <c:supported-calendar-component-set><c:comp name="VEVENT"/></c:supported-calendar-component-set>
                            """)
                        + Entry("/dav/ann/cal/tasks/", """
                            <d:resourcetype><d:collection/><c:calendar/></d:resourcetype><d:displayname>Reminders</d:displayname>
                            <c:supported-calendar-component-set><c:comp name="VTODO"/></c:supported-calendar-component-set>
                            """));
                case ("REPORT", "/dav/ann/cal/work/"):
                    Reports++;
                    return Multi(Entry("/dav/ann/cal/work/a.ics", $"<c:calendar-data>{ics}</c:calendar-data>"));
                default:
                    return (404, "");
            }
        }

        private static string Entry(string href, string props) =>
            $"<d:response><d:href>{href}</d:href><d:propstat><d:prop>{props}</d:prop><d:status>HTTP/1.1 200 OK</d:status></d:propstat></d:response>";

        private static (int, string) Multi(string entries) => (207, $"""
            <?xml version="1.0"?><d:multistatus xmlns:d="DAV:" xmlns:c="urn:ietf:params:xml:ns:caldav"
            xmlns:cs="http://calendarserver.org/ns/" xmlns:a="http://apple.com/ns/ical/">{entries}</d:multistatus>
            """);
    }
}
