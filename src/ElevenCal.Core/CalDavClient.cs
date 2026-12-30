using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace ElevenCal.Core;

public sealed record RemoteCalendar(Uri Url, string Name, string? Color, string? ChangeTag, bool CanEdit);

/// <summary>CalDAV client (RFC 4791): finds a user's calendars, downloads their events and saves changed ones.</summary>
public sealed class CalDavClient : IDisposable
{
    private static readonly XNamespace Dav = "DAV:";
    private static readonly XNamespace Cal = "urn:ietf:params:xml:ns:caldav";
    private static readonly XNamespace CalendarServer = "http://calendarserver.org/ns/";
    private static readonly XNamespace Apple = "http://apple.com/ns/ical/";

    private readonly ScopedCredentials _credentials;
    private readonly HttpClient _http;

    public CalDavClient(Uri server, string userName, string password)
    {
        _credentials = new ScopedCredentials(server, new NetworkCredential(userName, password));
        _http = new HttpClient(new SocketsHttpHandler
        {
            // Answers servers that insist on Digest. Basic is sent right away, see FollowAsync.
            Credentials = _credentials,
            // .NET drops credentials when it follows a redirect itself, see FollowAsync.
            AllowAutoRedirect = false,
            AutomaticDecompression = DecompressionMethods.All,
        })
        {
            Timeout = TimeSpan.FromSeconds(60),
        };
        _http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("11cal", "0.1"));
    }

    public void Dispose() => _http.Dispose();

    /// <summary>Finds the collections that hold the user's calendars, starting from whatever address was typed in.</summary>
    public async Task<List<Uri>> FindCalendarHomesAsync(Uri server, CancellationToken cancel = default)
    {
        CalendarException? failure = null;
        foreach (var start in new[] { server, new Uri(server, "/.well-known/caldav") })
        {
            try
            {
                var found = await PropFindAsync(start, 0, cancel, Dav + "current-user-principal", Dav + "resourcetype", Cal + "calendar-home-set");
                if (found.Any(IsCalendar))
                    return [server];

                var homes = Hrefs(found, Cal + "calendar-home-set");
                if (homes.Count == 0 && Hrefs(found, Dav + "current-user-principal") is [var principal, ..])
                    homes = Hrefs(await PropFindAsync(principal, 0, cancel, Cal + "calendar-home-set"), Cal + "calendar-home-set");
                if (homes.Count > 0)
                    return homes;
            }
            catch (CalendarException e) when (e.InnerException is not HttpRequestException { StatusCode: null or HttpStatusCode.Unauthorized })
            {
                // This address is not a CalDAV resource, but the well-known one may be.
                failure ??= e;
            }
        }

        throw failure ?? new CalendarException("No calendars were found at this address. Check the server address.");
    }

    public async Task<List<RemoteCalendar>> ListCalendarsAsync(IEnumerable<Uri> homes, CancellationToken cancel = default)
    {
        var result = new List<RemoteCalendar>();
        foreach (var home in homes)
        {
            var resources = await PropFindAsync(home, 1, cancel,
                Dav + "resourcetype", Dav + "displayname", Dav + "sync-token", CalendarServer + "getctag",
                Apple + "calendar-color", Cal + "supported-calendar-component-set", Dav + "current-user-privilege-set");
            foreach (var resource in resources.Where(r => IsCalendar(r) && HoldsEvents(r)))
            {
                string? Text(XName name) => resource.Props.Element(name)?.Value.Trim() is { Length: > 0 } text ? text : null;
                result.Add(new RemoteCalendar(
                    resource.Url,
                    Text(Dav + "displayname") ?? Uri.UnescapeDataString(resource.Url.Segments[^1].Trim('/')),
                    IcsReader.NormalizeColor(Text(Apple + "calendar-color")),
                    Text(CalendarServer + "getctag") ?? Text(Dav + "sync-token"),
                    CanWrite(resource)));
            }
        }

        return result.DistinctBy(c => c.Url).ToList();
    }

    /// <summary>Downloads every event resource that touches the range. A recurring event comes as one resource.</summary>
    public async Task<List<EventResource>> FetchEventsAsync(Uri calendar, DateOnly from, DateOnly to, CancellationToken cancel = default)
    {
        static string Utc(DateOnly day) => day.ToString("yyyyMMdd", CultureInfo.InvariantCulture) + "T000000Z";
        var query = new XElement(Cal + "calendar-query",
            new XElement(Dav + "prop", new XElement(Dav + "getetag"), new XElement(Cal + "calendar-data")),
            new XElement(Cal + "filter",
                new XElement(Cal + "comp-filter", new XAttribute("name", "VCALENDAR"),
                    new XElement(Cal + "comp-filter", new XAttribute("name", "VEVENT"),
                        new XElement(Cal + "time-range", new XAttribute("start", Utc(from)), new XAttribute("end", Utc(to)))))));

        var resources = await SendAsync(new HttpMethod("REPORT"), calendar, 1, query, cancel);
        return resources
            .Select(r => new EventResource(
                r.Props.Element(Cal + "calendar-data")?.Value ?? "", r.Url, r.Props.Element(Dav + "getetag")?.Value.Trim()))
            .Where(r => !string.IsNullOrWhiteSpace(r.Text))
            .ToList();
    }

    /// <summary>Saves an event.</summary>
    /// <param name="before">The version that this one replaces, null for a new event.</param>
    /// <returns>The event as the server keeps it, which can differ from what it was given.</returns>
    /// <exception cref="ConflictException">The event is not what it was, or it exists already.</exception>
    public async Task<EventResource> SaveEventAsync(Uri url, string text, EventResource? before, CancellationToken cancel = default)
    {
        using var response = await WriteAsync(HttpMethod.Put, url, before, cancel, () => new StringContent(text, Encoding.UTF8, "text/calendar"));
        // Without a version the server changed something, so only it knows how the event looks now.
        return response.Headers.ETag is { IsWeak: false } tag
            ? new EventResource(text, url, tag.ToString())
            : await FetchEventAsync(url, cancel) ?? new EventResource(text, url);
    }

    /// <summary>Deletes an event. One that is gone already counts as deleted.</summary>
    /// <exception cref="ConflictException">The event was changed since.</exception>
    public async Task DeleteEventAsync(EventResource e, CancellationToken cancel = default)
    {
        try
        {
            (await WriteAsync(HttpMethod.Delete, e.Url!, e, cancel)).Dispose();
        }
        catch (CalendarException error) when (error.InnerException is HttpRequestException { StatusCode: HttpStatusCode.NotFound or HttpStatusCode.Gone })
        {
        }
    }

    private async Task<EventResource?> FetchEventAsync(Uri url, CancellationToken cancel)
    {
        try
        {
            using var response = await FollowAsync(HttpMethod.Get, url, cancel);
            return new EventResource(await response.Content.ReadAsStringAsync(cancel), url, response.Headers.ETag?.ToString());
        }
        catch (CalendarException)
        {
            // It was saved, which is what counts. The next sync brings the rest.
            return null;
        }
    }

    private async Task<HttpResponseMessage> WriteAsync(
        HttpMethod method, Uri url, EventResource? before, CancellationToken cancel, Func<HttpContent>? content = null)
    {
        try
        {
            return await FollowAsync(method, url, cancel, content, request =>
            {
                if (before is null)
                    request.Headers.Add("If-None-Match", "*");
                else if (before.ETag is { } tag)
                    // Some proxies mark the version as weak, and servers do not accept that back.
                    request.Headers.TryAddWithoutValidation("If-Match", tag.StartsWith("W/", StringComparison.Ordinal) ? tag[2..] : tag);
            });
        }
        catch (CalendarException e) when (e.InnerException is HttpRequestException { StatusCode: { } status })
        {
            throw status switch
            {
                HttpStatusCode.PreconditionFailed or HttpStatusCode.Conflict => new ConflictException(e),
                HttpStatusCode.NotFound or HttpStatusCode.Gone when method == HttpMethod.Put => new ConflictException(e),
                HttpStatusCode.Forbidden or HttpStatusCode.MethodNotAllowed =>
                    new CalendarException($"{url.Host} does not allow this change. The calendar or the event may belong to someone else.", e.InnerException),
                HttpStatusCode.InsufficientStorage => new CalendarException($"There is no space left on {url.Host}.", e.InnerException),
                _ => e,
            };
        }
    }

    private Task<List<Resource>> PropFindAsync(Uri url, int depth, CancellationToken cancel, params XName[] props) =>
        SendAsync(new HttpMethod("PROPFIND"), url, depth,
            new XElement(Dav + "propfind", new XElement(Dav + "prop", props.Select(p => new XElement(p)))), cancel);

    private async Task<List<Resource>> SendAsync(HttpMethod method, Uri url, int depth, XElement body, CancellationToken cancel)
    {
        body.Add(new XAttribute(XNamespace.Xmlns + "d", Dav.NamespaceName), new XAttribute(XNamespace.Xmlns + "c", Cal.NamespaceName));
        var text = body.ToString(SaveOptions.DisableFormatting);
        using var response = await FollowAsync(method, url, cancel,
            () => new StringContent(text, Encoding.UTF8, "application/xml"),
            request => request.Headers.Add("Depth", depth.ToString(CultureInfo.InvariantCulture)));
        // Relative links belong to where the answer came from.
        var origin = response.RequestMessage?.RequestUri ?? url;

        XDocument document;
        try
        {
            await using var stream = await response.Content.ReadAsStreamAsync(cancel);
            using var reader = XmlReader.Create(stream, new XmlReaderSettings { Async = true, DtdProcessing = DtdProcessing.Prohibit });
            document = await XDocument.LoadAsync(reader, LoadOptions.PreserveWhitespace, cancel);
        }
        catch (XmlException e)
        {
            throw new CalendarException($"{origin.Host} did not answer like a CalDAV server. Check the server address.", e);
        }

        return document.Descendants(Dav + "response")
            .Where(r => r.Element(Dav + "href") is not null)
            .Select(r => new Resource(
                new Uri(origin, r.Element(Dav + "href")!.Value.Trim()),
                new XElement("props", r.Elements(Dav + "propstat")
                    .Where(p => p.Element(Dav + "status")?.Value.Contains(" 200") ?? true)
                    .SelectMany(p => p.Elements(Dav + "prop").Elements())),
                origin))
            .ToList();
    }

    /// <summary>Follows redirects with the password, which <see cref="ScopedCredentials"/> still keeps from foreign servers.</summary>
    private async Task<HttpResponseMessage> FollowAsync(
        HttpMethod method, Uri url, CancellationToken cancel, Func<HttpContent>? content = null, Action<HttpRequestMessage>? prepare = null)
    {
        for (var hop = 0; hop < 5; hop++)
        {
            using var request = new HttpRequestMessage(method, url) { Content = content?.Invoke() };
            prepare?.Invoke(request);
            // Do not wait to be asked: some servers refuse an anonymous request by closing the connection on its body.
            if (_credentials.GetCredential(url, "Basic") is { } login)
            {
                var token = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{login.UserName}:{login.Password}"));
                request.Headers.Authorization = new AuthenticationHeaderValue("Basic", token);
            }

            var response = await HttpErrors.ExplainAsync(url, () => _http.SendAsync(request, cancel), cancel);
            if ((int)response.StatusCode is < 300 or >= 400 || response.Headers.Location is not { } target)
                return response;

            response.Dispose();
            var next = new Uri(url, target);
            if (url.Scheme == Uri.UriSchemeHttps && next.Scheme != Uri.UriSchemeHttps)
                throw new CalendarException($"{url.Host} redirects to an address that is not secure.");
            url = next;
        }

        throw new CalendarException($"{url.Host} redirects in circles. Check the server address.");
    }

    private static List<Uri> Hrefs(IEnumerable<Resource> resources, XName prop) => resources
        .SelectMany(r => r.Props.Elements(prop).Elements(Dav + "href").Select(h => new Uri(r.Origin, h.Value.Trim())))
        .Distinct()
        .ToList();

    private static bool IsCalendar(Resource r) => r.Props.Element(Dav + "resourcetype")?.Element(Cal + "calendar") is not null;

    /// <summary>iCloud lists reminder lists next to calendars. A server that does not say what it holds may hold events.</summary>
    private static bool HoldsEvents(Resource r) =>
        r.Props.Element(Cal + "supported-calendar-component-set")?.Elements(Cal + "comp").ToList() is not { Count: > 0 } comps
        || comps.Any(c => string.Equals(c.Attribute("name")?.Value, "VEVENT", StringComparison.OrdinalIgnoreCase));

    /// <summary>A server that does not say what is allowed gets to answer when something is changed.</summary>
    private static bool CanWrite(Resource r) =>
        r.Props.Element(Dav + "current-user-privilege-set")?.Elements(Dav + "privilege").Elements().Select(p => p.Name).ToList() is not { Count: > 0 } allowed
        || allowed.Any(p => p == Dav + "write" || p == Dav + "write-content" || p == Dav + "bind" || p == Dav + "all");

    private sealed record Resource(Uri Url, XElement Props, Uri Origin);
}

/// <summary>Hands the password only to the server it was entered for, also when that server redirects or links elsewhere.</summary>
public sealed class ScopedCredentials(Uri server, NetworkCredential credential) : ICredentials
{
    public NetworkCredential? GetCredential(Uri uri, string authType) =>
        authType.ToLowerInvariant() is "basic" or "digest" && IsTrusted(uri) ? credential : null;

    private bool IsTrusted(Uri uri)
    {
        if (server.Scheme == Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttps)
            return false;

        return string.Equals(uri.Host, server.Host, StringComparison.OrdinalIgnoreCase)
            || uri.Host.EndsWith("." + server.Host, StringComparison.OrdinalIgnoreCase)
            // iCloud sends every user on to a numbered sibling host such as p38-caldav.icloud.com.
            || (IsICloud(uri) && IsICloud(server));

        static bool IsICloud(Uri uri) => uri.Host.EndsWith(".icloud.com", StringComparison.OrdinalIgnoreCase);
    }
}

internal static class HttpErrors
{
    /// <summary>Runs a request and turns every way it can fail into a message a person can act on.</summary>
    public static async Task<HttpResponseMessage> ExplainAsync(Uri url, Func<Task<HttpResponseMessage>> send, CancellationToken cancel)
    {
        HttpResponseMessage response;
        try
        {
            response = await send();
        }
        catch (HttpRequestException e)
        {
            var reason = e.HttpRequestError switch
            {
                HttpRequestError.NameResolutionError => $"{url.Host} could not be found. Check the address and your internet connection.",
                HttpRequestError.SecureConnectionError => $"No secure connection to {url.Host} was possible. Its certificate may not be trusted.",
                _ => $"{url.Host} could not be reached.",
            };
            throw new CalendarException(reason, e);
        }
        catch (TaskCanceledException e) when (!cancel.IsCancellationRequested)
        {
            throw new CalendarException($"{url.Host} took too long to answer.", new HttpRequestException(null, e));
        }

        if ((int)response.StatusCode < 400)
            return response;

        using (response)
        {
            var host = response.RequestMessage?.RequestUri?.Host ?? url.Host;
            throw new CalendarException(
                response.StatusCode switch
                {
                    HttpStatusCode.Unauthorized => $"{host} did not accept the user name or password.",
                    HttpStatusCode.Forbidden => $"{host} denied access.",
                    HttpStatusCode.NotFound => $"Nothing was found at this address on {host}.",
                    var status => $"{host} answered with error {(int)status}.",
                },
                new HttpRequestException(null, null, response.StatusCode));
        }
    }
}
