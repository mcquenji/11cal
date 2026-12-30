using System.Globalization;

namespace ElevenCal.Core.Tests;

public class IcsReaderTests
{
    private static readonly TimeZoneInfo Vienna = TimeZoneInfo.FindSystemTimeZoneById("Europe/Vienna");

    private static List<EventOccurrence> Read(string events, string from = "2026-12-01", string to = "2026-12-31") =>
        IcsReader.Read([new EventResource(Document(events))], Guid.Empty, DateOnly.Parse(from), DateOnly.Parse(to), Vienna)
            .OrderBy(e => e.Start)
            .ToList();

    internal static string Document(string events) =>
        $"BEGIN:VCALENDAR\r\nVERSION:2.0\r\nPRODID:-//test//EN\r\n{events.ReplaceLineEndings("\r\n").Trim()}\r\nEND:VCALENDAR\r\n";

    private static DateTime At(string text) => DateTime.Parse(text, CultureInfo.InvariantCulture);

    [Theory]
    [InlineData("DTSTART:20261225T090000Z", "2026-12-25 10:00")]
    [InlineData("DTSTART:20261225T090000", "2026-12-25 09:00")]
    [InlineData("DTSTART;TZID=America/New_York:20261225T090000", "2026-12-25 15:00")]
    [InlineData("DTSTART;TZID=Eastern Standard Time:20261225T090000", "2026-12-25 15:00")]
    [InlineData("DTSTART;TZID=/freeassociation.sourceforge.net/America/New_York:20261225T090000", "2026-12-25 15:00")]
    public void Converts_start_to_local_time(string start, string expected)
    {
        var e = Assert.Single(Read($"BEGIN:VEVENT\nUID:a\n{start}\nDURATION:PT1H\nSUMMARY:X\nEND:VEVENT"));
        Assert.Equal(At(expected), e.Start);
        Assert.Equal(At(expected).AddHours(1), e.End);
        Assert.False(e.IsAllDay);
    }

    [Theory]
    [InlineData("", null)]
    [InlineData("RRULE:FREQ=DAILY", "Every day")]
    [InlineData("RRULE:FREQ=WEEKLY;INTERVAL=2", "Every 2 weeks")]
    [InlineData("RRULE:FREQ=YEARLY", "Every year")]
    [InlineData("RRULE:FREQ=HOURLY;INTERVAL=5", "Repeats")]
    public void Says_how_often_an_event_repeats(string rule, string? expected)
    {
        var events = Read($"BEGIN:VEVENT\nUID:a\nDTSTART:20261225T090000\nDURATION:PT1H\nSUMMARY:X\n{rule}\nEND:VEVENT".Replace("\n\n", "\n"));
        Assert.All(events, e => Assert.Equal(expected, e.Repeats));
        Assert.NotEmpty(events);
    }

    [Theory]
    [InlineData("LOCATION:Room 2", "Room 2")]
    [InlineData("LOCATION:https://zoom.us/j/123456789", null)]
    [InlineData("LOCATION:https://zoom.us/j/123456789 or room 2", "https://zoom.us/j/123456789 or room 2")]
    public void A_bare_link_is_no_place(string location, string? expected) =>
        Assert.Equal(expected, Assert.Single(Read($"BEGIN:VEVENT\nUID:a\nDTSTART:20261225T090000\nSUMMARY:X\n{location}\nEND:VEVENT")).Place);

    [Theory]
    [InlineData("EXDATE:20261209T080000Z")]
    [InlineData("EXDATE;TZID=America/New_York:20261209T030000")]
    [InlineData("EXDATE;TZID=Europe/Vienna:20261202T090000,20261209T090000")]
    [InlineData("EXDATE;VALUE=DATE:20261209")]
    public void Leaves_out_deleted_events_in_whatever_time_zone_they_are_marked(string line)
    {
        var events = Read($"BEGIN:VEVENT\nUID:a\nDTSTART;TZID=Europe/Vienna:20261202T090000\nRRULE:FREQ=WEEKLY;COUNT=3\n{line}\nSUMMARY:X\nEND:VEVENT");
        Assert.DoesNotContain(events, e => e.FirstDay == new DateOnly(2026, 12, 9));
        Assert.Contains(events, e => e.FirstDay == new DateOnly(2026, 12, 16));
    }

    [Fact]
    public void Weekly_series_keeps_its_wall_clock_time_across_a_clock_change()
    {
        var events = Read(
            "BEGIN:VEVENT\nUID:a\nDTSTART;TZID=Europe/Vienna:20261019T090000\nDTEND;TZID=Europe/Vienna:20261019T100000\nRRULE:FREQ=WEEKLY;COUNT=2\nSUMMARY:X\nEND:VEVENT",
            "2026-10-01", "2026-10-31");
        Assert.Equal([At("2026-10-19 09:00"), At("2026-10-26 09:00")], events.Select(e => e.Start));
    }

    [Fact]
    public void Applies_moved_cancelled_and_excluded_occurrences()
    {
        var events = Read("""
            BEGIN:VEVENT
            UID:a
            DTSTART;TZID=Europe/Vienna:20261201T090000
            DTEND;TZID=Europe/Vienna:20261201T100000
            RRULE:FREQ=DAILY;COUNT=4
            EXDATE;TZID=Europe/Vienna:20261202T090000
            SUMMARY:Daily
            END:VEVENT
            BEGIN:VEVENT
            UID:a
            RECURRENCE-ID;TZID=Europe/Vienna:20261203T090000
            DTSTART;TZID=Europe/Vienna:20261203T140000
            DTEND;TZID=Europe/Vienna:20261203T150000
            SUMMARY:Moved
            END:VEVENT
            BEGIN:VEVENT
            UID:a
            RECURRENCE-ID;TZID=Europe/Vienna:20261204T090000
            DTSTART;TZID=Europe/Vienna:20261204T090000
            DTEND;TZID=Europe/Vienna:20261204T100000
            STATUS:CANCELLED
            SUMMARY:Off
            END:VEVENT
            """);
        Assert.Equal([("Daily", At("2026-12-01 09:00")), ("Moved", At("2026-12-03 14:00"))], events.Select(e => (e.Title, e.Start)));
    }

    [Fact]
    public void Endless_series_that_began_long_ago_reaches_into_the_range()
    {
        var events = Read("BEGIN:VEVENT\nUID:a\nDTSTART;VALUE=DATE:19801225\nRRULE:FREQ=YEARLY\nSUMMARY:Birthday\nEND:VEVENT");
        var e = Assert.Single(events);
        Assert.True(e.IsAllDay);
        Assert.Equal(new DateOnly(2026, 12, 25), e.FirstDay);
        Assert.Equal(new DateOnly(2026, 12, 25), e.LastDay);
    }

    [Fact]
    public void Long_event_that_started_before_the_range_is_included()
    {
        var e = Assert.Single(Read("BEGIN:VEVENT\nUID:a\nDTSTART;VALUE=DATE:20261110\nDTEND;VALUE=DATE:20261203\nSUMMARY:Trip\nEND:VEVENT"));
        Assert.True(e.OccursOn(new DateOnly(2026, 12, 2)));
        Assert.False(e.OccursOn(new DateOnly(2026, 12, 3)));
    }

    [Fact]
    public void Event_that_ends_at_midnight_stays_on_its_day()
    {
        var e = Assert.Single(Read("BEGIN:VEVENT\nUID:a\nDTSTART:20261224T200000\nDTEND:20261225T000000\nSUMMARY:X\nEND:VEVENT"));
        Assert.Equal(new DateOnly(2026, 12, 24), e.LastDay);
    }

    [Fact]
    public void Damaged_parts_do_not_hide_healthy_events()
    {
        var good = Document("BEGIN:VEVENT\nUID:b\nDTSTART:20261225T090000\nSUMMARY:Good\nEND:VEVENT");
        var bad = Document("BEGIN:VEVENT\nUID:c\nDTSTART:nonsense\nRRULE:FREQ=NEVER\nSUMMARY:Bad\nEND:VEVENT");
        var events = IcsReader.Read(new[] { "garbage", bad, good }.Select(d => new EventResource(d)), Guid.Empty, new(2026, 12, 1), new(2026, 12, 31), Vienna);
        Assert.Equal("Good", Assert.Single(events).Title);
    }

    [Theory]
    [InlineData("DESCRIPTION:Join https://us02web.zoom.us/j/123?pwd=a now\nURL:https://example.com/e", "https://us02web.zoom.us/j/123?pwd=a")]
    [InlineData("URL:https://example.com/e", "https://example.com/e")]
    [InlineData("URL:file:///C:/Windows/System32/calc.exe", null)]
    [InlineData("LOCATION:Room 5", null)]
    public void Finds_a_safe_link(string line, string? expected)
    {
        var e = Assert.Single(Read($"BEGIN:VEVENT\nUID:a\nDTSTART:20261225T090000\nSUMMARY:X\n{line}\nEND:VEVENT"));
        Assert.Equal(expected, e.Link?.AbsoluteUri);
    }

    [Theory]
    [InlineData("<p>Bring <b>skis</b> &amp; boots</p><a href=\"https://x.test\">Map</a>", "Bring skis & boots\nMap")]
    [InlineData("a < b and c > d", "a < b and c > d")]
    [InlineData("Mail <ann@example.com>", "Mail <ann@example.com>")]
    public void Shows_notes_as_plain_text(string description, string expected)
    {
        var e = Assert.Single(Read($"BEGIN:VEVENT\nUID:a\nDTSTART:20261225T090000\nDESCRIPTION:{description}\nEND:VEVENT"));
        Assert.Equal(expected, e.Notes);
    }

    [Theory]
    [InlineData("ACTION:DISPLAY\nTRIGGER:-PT15M", "2026-12-25 09:45")]
    [InlineData("ACTION:AUDIO\nTRIGGER;RELATED=END:-PT5M", "2026-12-25 10:55")]
    [InlineData("ACTION:DISPLAY\nTRIGGER;VALUE=DATE-TIME:20261224T170000Z", "2026-12-24 18:00")]
    [InlineData("ACTION:DISPLAY\nTRIGGER:-PT15M\nACKNOWLEDGED:20261225T084000Z", "2026-12-25 09:45")]
    [InlineData("ACTION:DISPLAY\nTRIGGER:-PT15M\nACKNOWLEDGED:20261225T084500Z", null)]
    [InlineData("ACTION:EMAIL\nTRIGGER:-PT15M", null)]
    [InlineData("ACTION:NONE\nTRIGGER;VALUE=DATE-TIME:19760401T005545Z", null)]
    [InlineData("ACTION:DISPLAY\nTRIGGER;VALUE=DATE-TIME:19760401T005545Z\nX-APPLE-PROXIMITY:DEPART", null)]
    [InlineData("ACTION:DISPLAY", null)]
    public void Finds_the_reminder(string alarm, string? expected)
    {
        var e = Assert.Single(Read(
            $"BEGIN:VEVENT\nUID:a\nDTSTART:20261225T090000Z\nDURATION:PT1H\nSUMMARY:X\nBEGIN:VALARM\n{alarm}\nEND:VALARM\nEND:VEVENT"));
        Assert.Equal(expected is null ? [] : [At(expected)], e.Reminders);
    }

    [Fact]
    public void Reminds_of_each_occurrence_but_only_once_at_a_fixed_time()
    {
        var events = Read("""
            BEGIN:VEVENT
            UID:a
            DTSTART;VALUE=DATE:20261201
            RRULE:FREQ=DAILY;COUNT=3
            SUMMARY:X
            BEGIN:VALARM
            ACTION:DISPLAY
            TRIGGER:-PT15H
            END:VALARM
            BEGIN:VALARM
            ACTION:DISPLAY
            TRIGGER;VALUE=DATE-TIME:20261202T110000Z
            END:VALARM
            END:VEVENT
            """);
        Assert.Equal(
            [[At("2026-11-30 09:00")], [At("2026-12-01 09:00"), At("2026-12-02 12:00")], [At("2026-12-02 09:00")]],
            events.Select(e => e.Reminders));
    }

    [Theory]
    [InlineData("#ff2968ff", "#FF2968")]
    [InlineData("#1BADF8", "#1BADF8")]
    [InlineData("red", null)]
    [InlineData(null, null)]
    public void Normalizes_colors(string? value, string? expected) => Assert.Equal(expected, IcsReader.NormalizeColor(value));
}

public class AgendaTextTests
{
    private static readonly CultureInfo German = CultureInfo.GetCultureInfo("de-DE");
    private static readonly DateOnly Day = new(2026, 12, 25);

    [Theory]
    [InlineData("2026-12-25 09:00", "2026-12-25 10:30", false, "09:00 – 10:30")]
    [InlineData("2026-12-25 09:00", "2026-12-25 09:00", false, "09:00")]
    [InlineData("2026-12-25 22:00", "2026-12-26 02:00", false, "22:00 – Sa 26. Dezember, 02:00")]
    [InlineData("2026-12-24 22:00", "2026-12-25 02:00", false, "Until 02:00")]
    [InlineData("2026-12-25 00:00", "2026-12-26 00:00", true, "All day")]
    [InlineData("2026-12-25 00:00", "2026-12-28 00:00", true, "All day, until So 27. Dezember")]
    public void Words_the_time(string start, string end, bool allDay, string expected)
    {
        var e = new EventOccurrence
        {
            CalendarId = Guid.Empty,
            Title = "X",
            Start = DateTime.Parse(start, CultureInfo.InvariantCulture),
            End = DateTime.Parse(end, CultureInfo.InvariantCulture),
            IsAllDay = allDay,
        };
        Assert.Equal(expected, AgendaText.When(e, Day, German));
    }

    [Fact]
    public void Words_the_heading()
    {
        Assert.Equal("Today", AgendaText.Heading(Day, Day, German));
        Assert.Equal("Tomorrow", AgendaText.Heading(Day.AddDays(1), Day, German));
        Assert.Equal("Sonntag, 27. Dezember", AgendaText.Heading(Day.AddDays(2), Day, German));
    }
}
