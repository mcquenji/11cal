using System.Globalization;

namespace ElevenCal.Core.Tests;

public class EventEditorTests
{
    private static readonly TimeZoneInfo Vienna = TimeZoneInfo.FindSystemTimeZoneById("Europe/Vienna");
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);

    /// <summary>Every Wednesday at nine, from 2 December on.</summary>
    private const string Weekly = """
        BEGIN:VEVENT
        UID:s
        DTSTART;TZID=Europe/Vienna:20261202T090000
        DTEND;TZID=Europe/Vienna:20261202T100000
        RRULE:FREQ=WEEKLY
        SUMMARY:Standup
        X-OTHER-APP;KEY="a:b;c":keep\, me
        END:VEVENT
        """;

    private static DateTime At(string text) => DateTime.Parse(text, CultureInfo.InvariantCulture);

    private static List<EventOccurrence> Read(string text, string from = "2026-12-01", string to = "2026-12-31") =>
        IcsReader.Read([new EventResource(text)], Guid.Empty, DateOnly.Parse(from), DateOnly.Parse(to), Vienna).OrderBy(e => e.Start).ToList();

    private static string Create(EventDraft draft) => EventEditor.Create(draft, "new", Vienna, Now);

    private static EventDraft Draft(string start, string end) => new() { CalendarId = Guid.Empty, Title = "X", Start = At(start), End = At(end) };

    private static string Change(string text, EventOccurrence e, EditScope scope, Func<EventDraft, EventDraft> change) =>
        EventEditor.Change(text, e, change(EventEditor.Read(text, e, scope, Vienna)), scope, Vienna, Now);

    private static string Move(string text, EventOccurrence e, EditScope scope, double hours) =>
        Change(text, e, scope, d => d with { Start = d.Start.AddHours(hours), End = d.End.AddHours(hours) });

    private static string[] Starts(string text, string to = "2026-12-31") =>
        Read(text, to: to).Select(e => e.Start.ToString("MM-dd HH:mm", CultureInfo.InvariantCulture)).ToArray();

    [Fact]
    public void Creates_an_event_that_reads_back_the_same()
    {
        var draft = Draft("2026-12-30 09:00", "2026-12-30 10:30") with
        {
            Title = "Lunch, with Ann; and \\ Bob",
            Location = "Café Zürich",
            Notes = "First line\nSecond line that is long enough to be folded in the file, äöü " + new string('x', 100),
            Reminders = [TimeSpan.FromMinutes(-15), TimeSpan.FromDays(-1)],
        };
        var text = Create(draft);
        var e = Assert.Single(Read(text));
        Assert.Equal((At("2026-12-30 09:00"), At("2026-12-30 10:30")), (e.Start, e.End));
        Assert.Equal([At("2026-12-29 09:00"), At("2026-12-30 08:45")], e.Reminders.Order());
        Assert.True(draft.IsSame(EventEditor.Read(text, e, EditScope.All, Vienna)));

        Assert.Contains("DTSTART;TZID=Europe/Vienna:20261230T090000\r\n", text);
        Assert.Contains("BEGIN:VTIMEZONE\r\nTZID:Europe/Vienna\r\n", text);
        Assert.All(text.Split("\r\n"), line => Assert.True(System.Text.Encoding.UTF8.GetByteCount(line) <= 75));
    }

    [Fact]
    public void Creates_whole_days()
    {
        var text = Create(Draft("2026-12-30", "2027-01-01") with { IsAllDay = true, Reminders = [TimeSpan.FromHours(9)] });
        var e = Assert.Single(Read(text));
        Assert.True(e.IsAllDay);
        Assert.Equal(new DateOnly(2026, 12, 31), e.LastDay);
        Assert.Equal([At("2026-12-30 09:00")], e.Reminders);
        Assert.Contains("DTSTART;VALUE=DATE:20261230\r\n", text);
        Assert.DoesNotContain("VTIMEZONE", text);
    }

    public static TheoryData<Repeat, string, string[]> Repeats => new()
    {
        { new(RepeatUnit.Day, 10), "FREQ=DAILY;INTERVAL=10", ["12-01 09:00", "12-11 09:00", "12-21 09:00", "12-31 09:00"] },
        { new(RepeatUnit.Week, 1, WeekDays.Tuesday, new DateOnly(2026, 12, 15)), "FREQ=WEEKLY;BYDAY=TU;UNTIL=20261215T225959Z", ["12-01 09:00", "12-08 09:00", "12-15 09:00"] },
        { new(RepeatUnit.Week, 2, WeekDays.Monday | WeekDays.Friday, Count: 3), "FREQ=WEEKLY;INTERVAL=2;BYDAY=MO,FR;COUNT=3", ["12-04 09:00", "12-14 09:00", "12-18 09:00"] },
        { new(RepeatUnit.Month), "FREQ=MONTHLY", ["12-01 09:00"] },
        { new(RepeatUnit.Year), "FREQ=YEARLY", ["12-01 09:00"] },
    };

    [Theory]
    [MemberData(nameof(Repeats))]
    public void Creates_series(Repeat repeat, string rule, string[] starts)
    {
        var text = Create(Draft("2026-12-01 09:00", "2026-12-01 10:00") with { Repeat = repeat });
        Assert.Contains($"RRULE:{rule}\r\n", text);
        Assert.Equal(starts, Starts(text));
        Assert.Equal(repeat, EventEditor.Read(text, Read(text)[0], EditScope.All, Vienna).Repeat);
    }

    [Theory]
    [InlineData("FREQ=DAILY;BYDAY=MO,TU,WE,TH,FR", RepeatUnit.Week, WeekDays.Monday | WeekDays.Tuesday | WeekDays.Wednesday | WeekDays.Thursday | WeekDays.Friday)]
    [InlineData("FREQ=WEEKLY;WKST=SU", RepeatUnit.Week, WeekDays.Wednesday)]
    [InlineData("FREQ=MONTHLY;BYMONTHDAY=2", RepeatUnit.Month, WeekDays.None)]
    [InlineData("FREQ=YEARLY;BYMONTH=12;BYMONTHDAY=2", RepeatUnit.Year, WeekDays.None)]
    [InlineData("FREQ=MONTHLY;BYDAY=1WE", null, WeekDays.None)]
    [InlineData("FREQ=MONTHLY;BYMONTHDAY=2,16", null, WeekDays.None)]
    [InlineData("FREQ=HOURLY;INTERVAL=5", null, WeekDays.None)]
    public void Understands_common_rules_and_keeps_the_others(string rule, RepeatUnit? unit, WeekDays days)
    {
        var text = IcsReaderTests.Document(Weekly.Replace("FREQ=WEEKLY", rule));
        var repeat = EventEditor.Read(text, Read(text)[0], EditScope.All, Vienna).Repeat!;
        Assert.Equal(unit is null ? rule : null, repeat.OtherRule);
        if (unit is not null)
            Assert.Equal((unit.Value, days), (repeat.Unit, repeat.Days));

        var changed = Change(text, Read(text)[0], EditScope.All, d => d with { Title = "Y" });
        Assert.Contains($"RRULE:{rule}\r\n", changed);
        Assert.Equal(Read(text).Count, Read(changed).Count);
    }

    [Fact]
    public void Changing_a_title_touches_nothing_else()
    {
        var text = IcsReaderTests.Document(Weekly);
        var changed = Change(text, Read(text)[2], EditScope.All, d => d with { Title = "Daily" });
        Assert.All(Read(changed), e => Assert.Equal("Daily", e.Title));
        var lines = changed.Split("\r\n");
        Assert.All(text.Split("\r\n").Where(l => !l.StartsWith("SUMMARY")), l => Assert.Contains(l, lines));
        Assert.Contains("X-OTHER-APP;KEY=\"a:b;c\":keep\\, me", lines);
    }

    [Fact]
    public void Changes_one_event_of_a_series()
    {
        var text = IcsReaderTests.Document(Weekly);
        var changed = Change(text, Read(text)[1], EditScope.One, d =>
        {
            Assert.Null(d.Repeat);
            return d with { Title = "Party", Start = d.Start.AddHours(26), End = d.End.AddHours(27) };
        });
        Assert.Equal(["12-02 09:00", "12-10 11:00", "12-16 09:00", "12-23 09:00", "12-30 09:00"], Starts(changed));
        var moved = Read(changed)[1];
        Assert.Equal(("Party", At("2026-12-10 13:00")), (moved.Title, moved.End));
        Assert.Contains("RECURRENCE-ID;TZID=Europe/Vienna:20261209T090000\r\n", changed);

        // The same one again.
        changed = Change(changed, moved, EditScope.One, d => d with { Start = d.Start.AddHours(-1) });
        Assert.Equal(["12-02 09:00", "12-10 10:00", "12-16 09:00", "12-23 09:00", "12-30 09:00"], Starts(changed));
        Assert.Equal(1, changed.Split("RECURRENCE-ID").Length - 1);
    }

    [Theory]
    [InlineData("20261209T080000Z")]
    [InlineData("20261209T030000", ";TZID=America/New_York")]
    public void Finds_a_changed_event_in_whatever_time_zone_it_is_marked(string id, string zone = "")
    {
        var text = IcsReaderTests.Document(Weekly
            + $"\nBEGIN:VEVENT\nUID:s\nRECURRENCE-ID{zone}:{id}\nDTSTART;TZID=Europe/Vienna:20261209T150000\nDURATION:PT1H\nSUMMARY:Late\nEND:VEVENT");
        Assert.Equal(5, Read(text).Count);
        var late = Read(text).Single(e => e.Title == "Late");
        var changed = Change(text, late, EditScope.One, d => d with { Title = "Later" });
        Assert.Equal(5, Read(changed).Count);
        Assert.Contains(Read(changed), e => e.Title == "Later");
        Assert.DoesNotContain(Read(changed), e => e.Title == "Late");

        // All start at 9:00, and get the new time with the one that had been moved to 15:00.
        changed = Move(text, late, EditScope.All, 1);
        Assert.Equal(["12-02 10:00", "12-09 10:00", "12-16 10:00", "12-23 10:00", "12-30 10:00"], Starts(changed));
    }

    [Fact]
    public void A_new_time_for_all_also_counts_for_the_moved_event_it_was_chosen_for()
    {
        var text = IcsReaderTests.Document(Weekly);
        EventDraft To(EventDraft d, string start) => d with { Start = At(start), End = At(start).AddHours(1) };
        var changed = Change(text, Read(text)[1], EditScope.One, d => To(d, "2026-12-10 11:00"));
        changed = Change(changed, Read(changed)[2], EditScope.One, d => To(d, "2026-12-17 20:00"));

        changed = Change(changed, Read(changed)[1], EditScope.All, d => To(d, "2026-12-11 14:00"));
        // The other one that was moved on its own stays.
        Assert.Equal(["12-04 14:00", "12-11 14:00", "12-17 20:00", "12-25 14:00"], Starts(changed));
    }

    [Fact]
    public void Deletes_one_event_of_a_series()
    {
        var text = IcsReaderTests.Document(Weekly);
        var changed = EventEditor.Delete(text, Read(text)[1], EditScope.One, Now)!;
        Assert.Equal(["12-02 09:00", "12-16 09:00", "12-23 09:00", "12-30 09:00"], Starts(changed));

        changed = Move(changed, Read(changed)[1], EditScope.One, 2);
        changed = EventEditor.Delete(changed, Read(changed)[1], EditScope.One, Now)!;
        Assert.Equal(["12-02 09:00", "12-23 09:00", "12-30 09:00"], Starts(changed));
        Assert.Null(EventEditor.Delete(changed, Read(changed)[0], EditScope.All, Now));
    }

    [Fact]
    public void Moves_a_series_with_its_exceptions()
    {
        var text = IcsReaderTests.Document(Weekly);
        text = EventEditor.Delete(text, Read(text)[1], EditScope.One, Now)!;
        text = Change(text, Read(text)[1], EditScope.One, d => d with { Title = "Renamed" });
        text = Move(text, Read(text)[2], EditScope.One, 5);
        Assert.Equal(["12-02 09:00", "12-16 09:00", "12-23 14:00", "12-30 09:00"], Starts(text));

        // One day and one hour later. The one that was moved on its own stays.
        var changed = Move(text, Read(text)[3], EditScope.All, 25);
        Assert.Equal(["12-03 10:00", "12-17 10:00", "12-23 14:00", "12-31 10:00"], Starts(changed));
        Assert.Equal("Renamed", Read(changed)[1].Title);
    }

    [Theory]
    [InlineData("FREQ=WEEKLY;BYDAY=WE", "FREQ=WEEKLY;BYDAY=TH", "12-03,12-10,12-17,12-24,12-31")]
    [InlineData("FREQ=WEEKLY;BYDAY=WE,FR", "FREQ=WEEKLY;BYDAY=TH,FR", "12-03,12-04,12-10,12-11,12-17,12-18,12-24,12-25,12-31")]
    [InlineData("FREQ=MONTHLY;BYDAY=1WE", "FREQ=MONTHLY;BYDAY=1TH", "12-03")]
    [InlineData("FREQ=MONTHLY;BYMONTHDAY=2", "FREQ=MONTHLY;BYMONTHDAY=3", "12-03")]
    [InlineData("FREQ=WEEKLY;UNTIL=20261216T080000Z", "FREQ=WEEKLY;UNTIL=20261217T225959Z", "12-03,12-10,12-17")]
    [InlineData("FREQ=WEEKLY;COUNT=2", "FREQ=WEEKLY;COUNT=2", "12-03,12-10")]
    public void Moves_a_series_to_another_day(string rule, string moved, string days)
    {
        var text = IcsReaderTests.Document(Weekly.Replace("FREQ=WEEKLY", rule));
        var changed = Move(text, Read(text)[0], EditScope.All, 24);
        Assert.Contains($"RRULE:{moved}\r\n", changed);
        Assert.Equal(days.Split(','), Starts(changed).Select(s => s[..5]));
    }

    [Fact]
    public void Refuses_to_guess_how_a_special_rule_moves()
    {
        var text = IcsReaderTests.Document(Weekly.Replace("FREQ=WEEKLY", "FREQ=MONTHLY;BYDAY=MO,TU,WE;BYSETPOS=1"));
        var e = Read(text, to: "2027-02-28").Last();
        Assert.Throws<CalendarException>(() => Move(text, e, EditScope.All, 24));
        // Another time on the same days is no problem.
        Assert.Contains("BYSETPOS=1", Move(text, e, EditScope.All, 1));
    }

    [Theory]
    [InlineData("FREQ=WEEKLY", "FREQ=WEEKLY;UNTIL=20261215T225959Z", "FREQ=WEEKLY")]
    [InlineData("FREQ=WEEKLY;COUNT=5", "FREQ=WEEKLY;UNTIL=20261215T225959Z", "FREQ=WEEKLY;COUNT=3")]
    public void Splits_a_series(string rule, string before, string after)
    {
        var text = IcsReaderTests.Document(Weekly.Replace("FREQ=WEEKLY", rule));
        text = EventEditor.Delete(text, Read(text)[1], EditScope.One, Now)!;
        text = Change(text, Read(text)[2], EditScope.One, d => d with { Title = "Special" });
        Assert.Null(EventEditor.Split(text, Read(text)[0], "new", Vienna, Now));

        var parts = EventEditor.Split(text, Read(text)[1], "new", Vienna, Now)!.Value;
        Assert.Equal(["12-02 09:00"], Starts(parts.Before));
        Assert.Contains($"RRULE:{before}\r\n", parts.Before);
        Assert.Contains("EXDATE", parts.Before);
        Assert.Equal(["12-16 09:00", "12-23 09:00", "12-30 09:00"], Starts(parts.After));
        Assert.Equal(["Standup", "Special", "Standup"], Read(parts.After).Select(e => e.Title));
        Assert.Contains($"RRULE:{after}\r\n", parts.After);
        Assert.DoesNotContain("EXDATE", parts.After);
        Assert.All(Read(parts.After), e => Assert.Equal("new", e.Uid));
    }

    [Fact]
    public void Puts_an_event_into_another_time_zone()
    {
        // Ten in New York is four in the afternoon here, except for some weeks in spring and autumn.
        var text = Create(Draft("2026-12-01 16:00", "2026-12-01 17:00") with { Zone = "America/New_York", Repeat = new Repeat(RepeatUnit.Day) });
        Assert.Contains("DTSTART;TZID=America/New_York:20261201T100000\r\n", text);
        Assert.Equal([16, 15], Read(text, "2027-03-13", "2027-03-14").Select(e => e.Start.Hour));
        Assert.Equal("America/New_York", EventEditor.Read(text, Read(text)[0], EditScope.All, Vienna).Zone);

        var changed = Change(text, Read(text)[3], EditScope.All, d => d with { Zone = null });
        Assert.Contains("DTSTART;TZID=Europe/Vienna:20261201T160000\r\n", changed);
        Assert.Equal([16, 16], Read(changed, "2027-03-13", "2027-03-14").Select(e => e.Start.Hour));
        Assert.Null(EventEditor.Read(changed, Read(changed)[0], EditScope.All, Vienna).Zone);
    }

    [Fact]
    public void Turns_a_series_into_whole_days()
    {
        var text = IcsReaderTests.Document(Weekly.Replace("FREQ=WEEKLY", "FREQ=WEEKLY;UNTIL=20261230T225959Z"));
        text = EventEditor.Delete(text, Read(text)[1], EditScope.One, Now)!;
        var changed = Change(text, Read(text)[0], EditScope.All, d => d with { IsAllDay = true, Start = d.Start.Date, End = d.Start.Date.AddDays(1) });
        Assert.Equal(["12-02 00:00", "12-16 00:00", "12-23 00:00", "12-30 00:00"], Starts(changed, "2027-01-31"));
        Assert.All(Read(changed), e => Assert.True(e.IsAllDay));

        changed = Change(changed, Read(changed)[1], EditScope.All, d => d with { IsAllDay = false, Start = At("2026-12-16 18:00"), End = At("2026-12-16 19:00") });
        Assert.Equal(["12-02 18:00", "12-16 18:00", "12-23 18:00", "12-30 18:00"], Starts(changed, "2027-01-31"));
    }

    [Fact]
    public void Changes_how_an_event_repeats()
    {
        var text = IcsReaderTests.Document(Weekly);
        text = EventEditor.Delete(text, Read(text)[1], EditScope.One, Now)!;

        // Another end keeps the exceptions.
        var changed = Change(text, Read(text)[0], EditScope.All, d => d with { Repeat = d.Repeat! with { Until = new DateOnly(2026, 12, 23) } });
        Assert.Equal(["12-02 09:00", "12-16 09:00", "12-23 09:00"], Starts(changed));

        // Other days do not.
        changed = Change(text, Read(text)[0], EditScope.All, d => d with { Repeat = new Repeat(RepeatUnit.Day, 7) });
        Assert.Equal(["12-02 09:00", "12-09 09:00", "12-16 09:00", "12-23 09:00", "12-30 09:00"], Starts(changed));

        // What is left is the event that was open.
        changed = Change(text, Read(text)[2], EditScope.All, d => d with { Repeat = null });
        Assert.Equal(["12-23 09:00"], Starts(changed));
        Assert.Null(Read(changed)[0].RecurrenceId);
    }

    [Fact]
    public void A_new_series_follows_the_clock_of_this_place()
    {
        var text = IcsReaderTests.Document("BEGIN:VEVENT\nUID:a\nDTSTART:20261202T080000Z\nDTEND:20261202T090000Z\nSUMMARY:X\nEND:VEVENT");
        var moved = Move(text, Read(text)[0], EditScope.All, 1);
        Assert.Contains("DTSTART:20261202T090000Z\r\n", moved);

        var changed = Change(moved, Read(moved)[0], EditScope.All, d => d with { Repeat = new Repeat(RepeatUnit.Month) });
        Assert.Contains("DTSTART;TZID=Europe/Vienna:20261202T100000\r\n", changed);
        Assert.All(Read(changed, to: "2027-12-01"), e => Assert.Equal(10, e.Start.Hour));
    }

    [Fact]
    public void Shows_and_writes_days_as_they_are_here()
    {
        // Tuesday evening in New York is Wednesday here.
        var text = IcsReaderTests.Document(
            "BEGIN:VEVENT\nUID:a\nDTSTART;TZID=America/New_York:20261201T200000\nDURATION:PT1H\nRRULE:FREQ=WEEKLY;BYDAY=TU\nSUMMARY:X\nEND:VEVENT");
        var draft = EventEditor.Read(text, Read(text)[0], EditScope.All, Vienna);
        Assert.Equal((At("2026-12-02 02:00"), WeekDays.Wednesday), (draft.Start, draft.Repeat!.Days));

        var changed = Change(text, Read(text)[0], EditScope.All, d => d with { Repeat = d.Repeat! with { Days = WeekDays.Wednesday | WeekDays.Thursday } });
        Assert.Contains("BYDAY=TU,WE\r\n", changed);
        Assert.Equal(["12-02 02:00", "12-03 02:00"], Starts(changed)[..2]);
    }

    [Fact]
    public void Changes_only_reminders_it_can_show()
    {
        var text = IcsReaderTests.Document("""
            BEGIN:VEVENT
            UID:a
            DTSTART:20261202T080000Z
            SUMMARY:X
            BEGIN:VALARM
            ACTION:EMAIL
            TRIGGER:-PT1H
            END:VALARM
            BEGIN:VALARM
            ACTION:DISPLAY
            TRIGGER:-PT15M
            X-KEEP:1
            END:VALARM
            BEGIN:VALARM
            ACTION:DISPLAY
            TRIGGER:-P1W
            END:VALARM
            END:VEVENT
            """);
        var changed = Change(text, Read(text)[0], EditScope.All, d =>
        {
            Assert.Equal([TimeSpan.FromMinutes(-15), TimeSpan.FromDays(-7)], d.Reminders);
            return d with { Reminders = [TimeSpan.FromMinutes(-15), TimeSpan.Zero, TimeSpan.FromHours(-26)] };
        });
        Assert.Contains("ACTION:EMAIL\r\n", changed);
        Assert.Contains("X-KEEP:1\r\n", changed);
        Assert.DoesNotContain("-P1W", changed);
        Assert.Contains("TRIGGER:PT0M\r\n", changed);
        Assert.Contains("TRIGGER:-P1DT2H\r\n", changed);
    }

    [Fact]
    public void Keeps_what_single_events_have_of_their_own()
    {
        var text = IcsReaderTests.Document(Weekly);
        text = Change(text, Read(text)[1], EditScope.One, d => d with { Title = "Special" });
        text = Change(text, Read(text)[2], EditScope.One, d => d with { Location = "Garden" });
        var changed = Change(text, Read(text)[0], EditScope.All, d => d with { Title = "Daily", Location = "Room 1" });
        Assert.Equal(["Daily", "Special", "Daily", "Daily", "Daily"], Read(changed).Select(e => e.Title));
        Assert.Equal(["Room 1", "Room 1", "Garden", "Room 1", "Room 1"], Read(changed).Select(e => e.Location));
    }

    [Fact]
    public void Formatted_notes_stay_until_they_are_changed()
    {
        var text = IcsReaderTests.Document(
            "BEGIN:VEVENT\nUID:a\nDTSTART:20261202T080000Z\nSUMMARY:X\nDESCRIPTION:<p>Hello <b>you</b></p>\nX-ALT-DESC:<p>Hello</p>\nEND:VEVENT");
        var changed = Move(text, Read(text)[0], EditScope.All, 1);
        Assert.Contains("<b>you</b>", changed);
        changed = Change(text, Read(text)[0], EditScope.All, d => d with { Notes = d.Notes + "!" });
        Assert.Equal("Hello you!", Read(changed)[0].Notes);
        Assert.DoesNotContain("X-ALT-DESC", changed);
    }

    [Fact]
    public void Reads_the_events_of_a_file()
    {
        var file = IcsReaderTests.Document(Weekly.Replace("UID:s", "UID:s\nORGANIZER:mailto:boss@example.com\nATTENDEE:mailto:ann@example.com") + """

            BEGIN:VEVENT
            UID:s
            RECURRENCE-ID;TZID=Europe/Vienna:20261209T090000
            DTSTART;TZID=Europe/Vienna:20261209T110000
            SUMMARY:Later
            END:VEVENT
            BEGIN:VEVENT
            DTSTART;VALUE=DATE:19991231
            SUMMARY:Old
            DESCRIPTION:One line
            and one that was broken by mistake
            END:VEVENT
            BEGIN:VEVENT
            UID:c
            DTSTART;VALUE=DATE:20261231
            STATUS:CANCELLED
            END:VEVENT
            """).Replace("PRODID", "METHOD:REQUEST\r\nPRODID");
        var events = IcsFile.Read(file, Vienna, Now);
        Assert.Equal(["Old", "Standup"], events.Select(e => e.First.Title));
        Assert.Equal(new DateOnly(1999, 12, 31), events[0].First.FirstDay);
        Assert.Contains("broken by mistake", events[0].First.Notes);
        Assert.Equal(["12-02 09:00", "12-09 11:00", "12-16 09:00", "12-23 09:00", "12-30 09:00"], Starts(events[1].Text));
        Assert.All(events, e => Assert.DoesNotMatch("METHOD|ATTENDEE|ORGANIZER", e.Text));
        Assert.All(events, e => Assert.Contains("DTSTAMP:", e.Text));
    }

    [Theory]
    [InlineData(-15, false, "15 minutes before")]
    [InlineData(0, false, "At the start")]
    [InlineData(-60, false, "1 hour before")]
    [InlineData(-2880, false, "2 days before")]
    [InlineData(-10080, false, "1 week before")]
    [InlineData(30, false, "30 minutes after the start")]
    [InlineData(540, true, "On the day at 09:00")]
    [InlineData(-360, true, "1 day before at 18:00")]
    [InlineData(-900, true, "1 day before at 09:00")]
    [InlineData(-2340, true, "2 days before at 09:00")]
    public void Words_reminders(int minutes, bool isAllDay, string expected) =>
        Assert.Equal(expected, AgendaText.Reminder(TimeSpan.FromMinutes(minutes), isAllDay, CultureInfo.GetCultureInfo("de-AT")));

    [Theory]
    [InlineData("")]
    [InlineData("<html></html>")]
    [InlineData("BEGIN:VCALENDAR\nBEGIN:VEVENT\nUID:a")]
    [InlineData("BEGIN:VCALENDAR\nVERSION:2.0\nEND:VCALENDAR")]
    public void Says_so_when_a_file_has_no_events(string text) =>
        Assert.Throws<CalendarException>(() => IcsFile.Read(text, Vienna, Now));
}
