using System.Collections.Concurrent;
using System.Net;
using System.Text;

namespace ElevenCal.Core.Tests;

internal sealed class MemorySecrets : ISecretStore
{
    public ConcurrentDictionary<Guid, string> Values { get; } = [];
    public string? Read(Guid accountId) => Values.GetValueOrDefault(accountId);
    public void Write(Guid accountId, string secret) => Values[accountId] = secret;
    public void Delete(Guid accountId) => Values.TryRemove(accountId, out _);
}

/// <summary>Answers like a typical CalDAV server: discovery through well-known, principal and home.</summary>
internal sealed class FakeServer : IDisposable
{
    private readonly HttpListener _listener = new();
    private bool _isFirstGone;

    public FakeServer()
    {
        using var probe = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        Address = $"http://localhost:{((IPEndPoint)probe.LocalEndpoint).Port}/";
        probe.Stop();
        _listener.Prefixes.Add(Address);
        _listener.AuthenticationSchemeSelectorDelegate = request =>
            request.HttpMethod == "GET" && !request.Url!.AbsolutePath.StartsWith("/dav/") ? AuthenticationSchemes.Anonymous : AuthenticationSchemes.Basic;
        _listener.Start();
        _ = ServeAsync();
    }

    public string Address { get; }
    public string Tag { get; set; } = "1";
    public string Title { get; set; } = "Standup";
    public string? Day { get; set; }
    public int Reports { get; private set; }

    /// <summary>The events of the calendar by the name of their file. A version number belongs to each text.</summary>
    public Dictionary<string, (string Text, int Version)> Files { get; } = [];

    /// <summary>Lets this server keep events in its own way, without telling the version, as some do.</summary>
    public bool RewritesEvents { get; set; }
    public bool IsReadOnly { get; set; }

    /// <summary>The server answers once this is done.</summary>
    public Task Gate { get; set; } = Task.CompletedTask;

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
            await Gate;
            var (status, body) = Answer(context.Request, context.Response, signedIn);
            context.Response.StatusCode = status;
            await context.Response.OutputStream.WriteAsync(Encoding.UTF8.GetBytes(body));
            context.Response.Close();
        }
    }

    private (int, string) Answer(HttpListenerRequest request, HttpListenerResponse response, bool signedIn)
    {
        var today = Day ?? DateTime.Now.ToString("yyyyMMdd");
        var ics = IcsReaderTests.Document(
            $"X-WR-CALNAME:Feed\nBEGIN:VEVENT\nUID:a\nDTSTART:{today}T090000\nDURATION:PT1H\nSUMMARY:{Title}\nLOCATION:https://zoom.us/j/123456789\nEND:VEVENT");
        var feed = IcsReaderTests.Document(
            "X-WR-CALNAME:Feed\nBEGIN:VEVENT\nUID:b\nDTSTART;VALUE=DATE:20200101\nRRULE:FREQ=YEARLY\nSUMMARY:Birthday\nLOCATION:München\nEND:VEVENT"
            + ics[ics.IndexOf("\r\nBEGIN:VEVENT", StringComparison.Ordinal)..ics.LastIndexOf("\r\nEND:VCALENDAR", StringComparison.Ordinal)]);
        if (request.Url!.AbsolutePath == "/private-token/basic.ics")
            return (200, feed);
        if (request.Url.AbsolutePath == "/page.html")
            return (200, "<html></html>");

        if (!signedIn)
            return (401, "");

        if (!Files.ContainsKey("a.ics") && !_isFirstGone)
            Files["a.ics"] = (ics, 1);
        const string folder = "/dav/ann/cal/work/";
        if (request.Url.AbsolutePath is var path && path.StartsWith(folder, StringComparison.Ordinal) && path.EndsWith(".ics", StringComparison.Ordinal))
            return AnswerFile(request, response, path[folder.Length..]);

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
                        <d:current-user-privilege-set><d:privilege><d:read/></d:privilege>{(IsReadOnly ? "" : "<d:privilege><d:write/></d:privilege>")}</d:current-user-privilege-set>
                        """)
                    + Entry("/dav/ann/cal/tasks/", """
                        <d:resourcetype><d:collection/><c:calendar/></d:resourcetype><d:displayname>Reminders</d:displayname>
                        <c:supported-calendar-component-set><c:comp name="VTODO"/></c:supported-calendar-component-set>
                        """));
            case ("REPORT", "/dav/ann/cal/work/"):
                Reports++;
                if (Files["a.ics"].Version == 1)
                    Files["a.ics"] = (ics, 1);
                return Multi(string.Concat(Files.Select(f => Entry(folder + f.Key,
                    $"<d:getetag>\"v{f.Value.Version}\"</d:getetag><c:calendar-data>{WebUtility.HtmlEncode(f.Value.Text)}</c:calendar-data>"))));
            default:
                return (404, "");
        }
    }

    private (int, string) AnswerFile(HttpListenerRequest request, HttpListenerResponse response, string name)
    {
        var exists = Files.TryGetValue(name, out var file);
        if (request.HttpMethod == "GET")
        {
            response.AddHeader("ETag", $"\"v{file.Version}\"");
            return exists ? (200, file.Text) : (404, "");
        }

        if (IsReadOnly)
            return (403, "");
        if ((exists && request.Headers["If-None-Match"] == "*") || (request.Headers["If-Match"] is { } tag && tag != $"\"v{file.Version}\""))
            return (exists ? 412 : 404, "");
        if (request.HttpMethod == "DELETE")
        {
            _isFirstGone |= name == "a.ics";
            Files.Remove(name);
            Tag += "+";
            return (exists ? 204 : 404, "");
        }

        using var reader = new StreamReader(request.InputStream, Encoding.UTF8);
        var text = reader.ReadToEnd();
        if (RewritesEvents)
            text = text.Replace("END:VEVENT", "X-SERVER:1\r\nEND:VEVENT");
        else
            response.AddHeader("ETag", $"\"v{file.Version + 1}\"");
        Files[name] = (text, file.Version + 1);
        Tag += "+";
        return (exists ? 204 : 201, "");
    }

    private static string Entry(string href, string props) =>
        $"<d:response><d:href>{href}</d:href><d:propstat><d:prop>{props}</d:prop><d:status>HTTP/1.1 200 OK</d:status></d:propstat></d:response>";

    private static (int, string) Multi(string entries) => (207, $"""
        <?xml version="1.0"?><d:multistatus xmlns:d="DAV:" xmlns:c="urn:ietf:params:xml:ns:caldav"
        xmlns:cs="http://calendarserver.org/ns/" xmlns:a="http://apple.com/ns/ical/">{entries}</d:multistatus>
        """);
}
