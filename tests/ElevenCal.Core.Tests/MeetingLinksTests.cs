namespace ElevenCal.Core.Tests;

public class MeetingLinksTests
{
    [Theory]
    [InlineData("Zoom", "https://tuwien.zoom.us/j/12345678901?pwd=aBc.1")]
    [InlineData("Zoom", "https://zoom.us/my/ann")]
    [InlineData("Teams", "https://teams.microsoft.com/l/meetup-join/19%3ameeting_x%40thread.v2/0?context=%7b%22Tid%22%3a%221%22%7d")]
    [InlineData("Teams", "https://teams.microsoft.com/meet/2345678901234?p=abc")]
    [InlineData("Teams", "https://teams.live.com/meet/9412345678901?p=abc")]
    [InlineData("Google Meet", "https://meet.google.com/abc-defg-hij")]
    [InlineData("Webex", "https://acme.webex.com/meet/ann")]
    [InlineData("Webex", "https://acme.webex.com/acme/j.php?MTID=m123")]
    [InlineData("FaceTime", "https://facetime.apple.com/join#v=1&p=abc")]
    [InlineData("Slack", "https://app.slack.com/huddle/T123/C456")]
    [InlineData("Discord", "https://discord.gg/abc123")]
    [InlineData("Whereby", "https://whereby.com/ann-room")]
    [InlineData("GoTo Meeting", "https://meet.goto.com/123456789")]
    [InlineData("Jitsi", "https://meet.jit.si/AnnsRoom")]
    [InlineData("Nextcloud Talk", "https://cloud.example.com/call/ab3dcf7h")]
    [InlineData("Nextcloud Talk", "https://example.com/nextcloud/index.php/call/ab3dcf7h")]
    [InlineData("BigBlueButton", "https://bbb.example.edu/rooms/abc-def-ghi-jkl/join")]
    public void Recognises_meetings(string service, string link)
    {
        var found = MeetingLinks.Find($"Join here: {link}, or by phone.");
        Assert.Equal(service, found?.Service);
        Assert.Equal(new Uri(link), found?.Url);
    }

    [Theory]
    [InlineData("https://zoom.us/download")]
    [InlineData("https://teams.microsoft.com/meetingOptions/?organizerId=1")]
    [InlineData("https://support.zoom.us/hc/en-us/articles/1")]
    [InlineData("https://support.google.com/a/users/answer/9282720")]
    [InlineData("https://help.webex.com/article/1")]
    [InlineData("https://example.com/call/us")]
    [InlineData("https://example.com/call/customer-service")]
    [InlineData("https://example.com/b/one-two")]
    [InlineData("http://zoom.us.example.com/j/123456789")]
    [InlineData("Room 2")]
    public void Ignores_other_links(string text) => Assert.Null(MeetingLinks.Find(text));

    [Fact]
    public void Reads_links_in_html() => Assert.Equal(
        "https://zoom.us/j/123456789?pwd=a&from=x",
        MeetingLinks.Find("""<a href="https://zoom.us/j/123456789?pwd=a&amp;from=x">Join</a>""")?.Url.AbsoluteUri);

    [Theory]
    [InlineData("https://eur01.safelinks.protection.outlook.com/?url=https%3A%2F%2Fzoom.us%2Fj%2F123456789%3Fpwd%3Da&data=05%7C&reserved=0")]
    [InlineData("https://www.google.com/url?q=https://zoom.us/j/123456789%3Fpwd%3Da&sa=D&source=calendar")]
    public void Unwraps_links(string link) =>
        Assert.Equal("https://zoom.us/j/123456789?pwd=a", MeetingLinks.Find(link)?.Url.AbsoluteUri);

    [Theory]
    [InlineData("https://tuwien.zoom.us/j/12345678901?pwd=aBc.1&x=1", "zoommtg://tuwien.zoom.us/join?action=join&confno=12345678901&pwd=aBc.1")]
    [InlineData("https://zoom.us/j/123456789", "zoommtg://zoom.us/join?action=join&confno=123456789")]
    [InlineData("https://teams.microsoft.com/l/meetup-join/19%3ax/0?context=%7b%7d", "msteams:/l/meetup-join/19%3ax/0?context=%7b%7d")]
    [InlineData("https://zoom.us/w/123456789?tk=abc", null)]
    [InlineData("https://zoom.us/j/123456789?tk=abc", null)]
    [InlineData("https://zoom.us/my/ann", null)]
    [InlineData("https://evil.example/zoom.us/j/123456789", null)]
    [InlineData("https://notzoom.us/j/123456789", null)]
    [InlineData("https://teams.microsoft.com/meet/123?p=a", null)]
    [InlineData("https://meet.google.com/abc-defg-hij", null)]
    public void Opens_known_links_in_their_app(string link, string? app) =>
        Assert.Equal(app, MeetingLinks.ToAppLink(new Uri(link))?.OriginalString);
}
