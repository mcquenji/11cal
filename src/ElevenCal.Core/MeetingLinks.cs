using System.Net;
using System.Text.RegularExpressions;

namespace ElevenCal.Core;

/// <summary>A link that joins an online meeting, and the service it belongs to.</summary>
public sealed record MeetingLink(string Service, Uri Url);

/// <summary>Recognises the meeting links that calendars and people put into the place, the notes or special fields.</summary>
public static partial class MeetingLinks
{
    // Each pattern is specific enough that a link to the service's website or help pages does not count as a meeting.
    private static readonly (string Service, Regex Pattern)[] Services =
    [
        ("Zoom", Zoom()),
        ("Teams", Teams()),
        ("Google Meet", GoogleMeet()),
        ("Webex", Webex()),
        ("FaceTime", FaceTime()),
        ("Slack", Slack()),
        ("Discord", Discord()),
        ("Whereby", Whereby()),
        ("GoTo Meeting", GoTo()),
        ("Jitsi", Jitsi()),
        ("Nextcloud Talk", NextcloudTalk()),
        ("BigBlueButton", BigBlueButton()),
    ];

    /// <summary>The first meeting link in the text, which may be HTML.</summary>
    public static MeetingLink? Find(string text)
    {
        text = Wrapped().Replace(WebUtility.HtmlDecode(text), m => Uri.UnescapeDataString(m.Groups[1].Value));
        return Services
            .Select(s => (s.Service, Match: s.Pattern.Match(text)))
            .Where(s => s.Match.Success)
            .OrderBy(s => s.Match.Index)
            .Select(s => Uri.TryCreate(s.Match.Value.TrimEnd('.', ',', ';', ':', ')', ']', '\''), UriKind.Absolute, out var url)
                ? new MeetingLink(s.Service, url)
                : null)
            .FirstOrDefault(link => link is not null);
    }

    /// <summary>
    /// The address that opens the meeting in the service's own app without a stop in the browser, or null when there is
    /// no known one for this kind of link.
    /// </summary>
    public static Uri? ToAppLink(Uri url)
    {
        if (ZoomNumber().Match(url.AbsoluteUri) is { Success: true } zoom)
        {
            // Links with a personal registration only work through the website.
            if (QueryValue(url, "tk") is not null)
                return null;
            var password = QueryValue(url, "pwd") is { } pwd ? "&pwd=" + pwd : "";
            return new Uri($"zoommtg://{url.Host}/join?action=join&confno={zoom.Groups[1].Value}{password}");
        }

        return url.Host.Equals("teams.microsoft.com", StringComparison.OrdinalIgnoreCase)
            && url.AbsolutePath.StartsWith("/l/meetup-join/", StringComparison.OrdinalIgnoreCase)
            ? new Uri("msteams:" + url.PathAndQuery)
            : null;
    }

    private static string? QueryValue(Uri url, string name) => url.Query.TrimStart('?').Split('&')
        .Where(p => p.StartsWith(name + "=", StringComparison.Ordinal))
        .Select(p => p[(name.Length + 1)..])
        .FirstOrDefault(v => v.Length > 0);

    /// <summary>Outlook and Google wrap links in one of their own that checks or counts the click.</summary>
    [GeneratedRegex("""https://(?:[\w-]+\.safelinks\.protection\.outlook\.com/[^\s<>"]*?[?&]url=|www\.google\.com/url\?(?:[^\s<>"]*?&)?q=)([^&\s<>"]+)[^\s<>"]*""", RegexOptions.IgnoreCase)]
    private static partial Regex Wrapped();

    [GeneratedRegex("""^https://[^/]*\bzoom(?:gov)?\.(?:us|com)/(?:j|wc/join)/(\d{9,12})(?!\d)""", RegexOptions.IgnoreCase)]
    private static partial Regex ZoomNumber();

    [GeneratedRegex("""https://(?:[\w-]+\.)*(?:zoom\.us|zoomgov\.com)/(?:j|my|w|s|wc)/[^\s<>"]+""", RegexOptions.IgnoreCase)]
    private static partial Regex Zoom();

    [GeneratedRegex("""https://teams\.(?:microsoft|live)\.com/(?:l/meetup-join|l/meeting|meet)/[^\s<>"]+""", RegexOptions.IgnoreCase)]
    private static partial Regex Teams();

    [GeneratedRegex("""https://meet\.google\.com/[a-z][^\s<>"]+""", RegexOptions.IgnoreCase)]
    private static partial Regex GoogleMeet();

    [GeneratedRegex("""https://(?:[\w-]+\.)+webex\.com/(?:meet|join|[\w-]+/j\.php|wbxmjs|[^\s<>"]*(?:MTID=|/meet/))[^\s<>"]*""", RegexOptions.IgnoreCase)]
    private static partial Regex Webex();

    [GeneratedRegex("""https://facetime\.apple\.com/join[^\s<>"]+""", RegexOptions.IgnoreCase)]
    private static partial Regex FaceTime();

    [GeneratedRegex("""https://app\.slack\.com/huddle/[^\s<>"]+""", RegexOptions.IgnoreCase)]
    private static partial Regex Slack();

    [GeneratedRegex("""https://(?:discord\.gg/|(?:www\.)?discord\.com/(?:invite|channels|events)/)[^\s<>"]+""", RegexOptions.IgnoreCase)]
    private static partial Regex Discord();

    [GeneratedRegex("""https://(?:[\w-]+\.whereby\.com/[^\s<>"]+|whereby\.com/(?!information|blog|org|user)[^\s<>"/]+)""", RegexOptions.IgnoreCase)]
    private static partial Regex Whereby();

    [GeneratedRegex("""https://(?:meet\.goto\.com/|(?:global|www)\.gotomeeting\.com/join/|gotomeet\.me/)[^\s<>"]+""", RegexOptions.IgnoreCase)]
    private static partial Regex GoTo();

    [GeneratedRegex("""https://(?:meet\.jit\.si|8x8\.vc)/[^\s<>"]+""", RegexOptions.IgnoreCase)]
    private static partial Regex Jitsi();

    /// <summary>Runs on everybody's own server, so only the shape of the path gives it away.</summary>
    [GeneratedRegex("""https://[\w.:-]+(?:/[\w-]+)?(?:/index\.php)?/call/[a-z0-9]{8,32}(?![\w/-])[^\s<>"]*""", RegexOptions.IgnoreCase)]
    private static partial Regex NextcloudTalk();

    [GeneratedRegex("""https://[\w.:-]+(?:/[\w-]+)?/(?:b|rooms)/[a-z0-9]{3}-[a-z0-9]{3}-[a-z0-9]{3}(?:-[a-z0-9]{3})?(?![\w-])[^\s<>"]*""", RegexOptions.IgnoreCase)]
    private static partial Regex BigBlueButton();
}
