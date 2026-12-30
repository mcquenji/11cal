using System.Globalization;

namespace ElevenCal.Core.Tests;

public class CalendarPeriodTests
{
    private static readonly DateOnly Wednesday = new(2026, 12, 30);

    [Theory]
    [InlineData(CalendarMode.Day, DayOfWeek.Monday, "2026-12-30", "2026-12-30")]
    [InlineData(CalendarMode.Week, DayOfWeek.Monday, "2026-12-28", "2027-01-03")]
    [InlineData(CalendarMode.Week, DayOfWeek.Sunday, "2026-12-27", "2027-01-02")]
    [InlineData(CalendarMode.WorkWeek, DayOfWeek.Monday, "2026-12-28", "2027-01-01")]
    [InlineData(CalendarMode.WorkWeek, DayOfWeek.Sunday, "2026-12-28", "2027-01-01")]
    [InlineData(CalendarMode.WorkWeek, DayOfWeek.Saturday, "2026-12-28", "2027-01-01")]
    [InlineData(CalendarMode.Month, DayOfWeek.Monday, "2026-11-30", "2027-01-03")]
    [InlineData(CalendarMode.Month, DayOfWeek.Sunday, "2026-11-29", "2027-01-02")]
    public void Covers_whole_weeks(CalendarMode mode, DayOfWeek first, string from, string to)
    {
        var period = CalendarPeriod.Of(mode, Wednesday, first);
        Assert.Equal((DateOnly.Parse(from), DateOnly.Parse(to)), (period.From, period.To));
    }

    [Fact]
    public void A_month_of_exactly_four_weeks_needs_no_more() =>
        Assert.Equal(28, CalendarPeriod.Of(CalendarMode.Month, new DateOnly(2027, 2, 10), DayOfWeek.Monday).Days);

    [Fact]
    public void Steps_by_its_own_length()
    {
        DateOnly Step(CalendarMode mode, int pages) => CalendarPeriod.Of(mode, Wednesday, DayOfWeek.Monday).Step(pages);
        Assert.Equal(new DateOnly(2026, 12, 29), Step(CalendarMode.Day, -1));
        Assert.Equal(new DateOnly(2027, 1, 6), Step(CalendarMode.Week, 1));
        Assert.Equal(new DateOnly(2027, 2, 28), Step(CalendarMode.Month, 2));
    }

    [Fact]
    public void Stops_at_the_ends_of_the_calendar()
    {
        var period = CalendarPeriod.Of(CalendarMode.Day, DateOnly.MaxValue, DayOfWeek.Monday);
        Assert.Equal(period.Day, CalendarPeriod.Of(CalendarMode.Day, period.Step(1), DayOfWeek.Monday).Day);
    }

    [Theory]
    [InlineData("de-DE", CalendarMode.Week, "28. Dez. 2026 – 3. Jan. 2027")]
    [InlineData("en-US", CalendarMode.Week, "Dec 28, 2026 – Jan 3, 2027")]
    [InlineData("de-DE", CalendarMode.Month, "Dezember 2026")]
    [InlineData("en-US", CalendarMode.Day, "December 30, 2026")]
    public void Titles_follow_the_region(string culture, CalendarMode mode, string title) =>
        Assert.Equal(title, CalendarPeriod.Of(mode, Wednesday, DayOfWeek.Monday).Title(CultureInfo.GetCultureInfo(culture)).Replace('\u00a0', ' '));

    [Theory]
    [InlineData(false, "2026-12-30 09:00", "2026-12-30 08:45", "15 minutes before")]
    [InlineData(false, "2026-12-30 09:00", "2026-12-30 08:00", "1 hour before")]
    [InlineData(false, "2026-12-30 09:00", "2026-12-30 07:30", "90 minutes before")]
    [InlineData(false, "2026-12-30 09:00", "2026-12-30 09:00", "At the start")]
    [InlineData(false, "2026-12-30 09:00", "2026-12-29 09:00", "1 day before")]
    [InlineData(false, "2026-12-30 09:00", "2026-12-28 09:00", "2 days before, 09:00")]
    [InlineData(true, "2026-12-30 00:00", "2026-12-29 18:00", "1 day before, 18:00")]
    [InlineData(true, "2026-12-30 00:00", "2026-12-30 09:00", "At 09:00")]
    public void Words_reminders(bool allDay, string start, string due, string text)
    {
        var e = new EventOccurrence
        {
            CalendarId = Guid.Empty,
            Title = "X",
            Start = DateTime.Parse(start, CultureInfo.InvariantCulture),
            End = DateTime.Parse(start, CultureInfo.InvariantCulture).AddDays(1),
            IsAllDay = allDay,
        };
        Assert.Equal(text, AgendaText.Reminder(e, DateTime.Parse(due, CultureInfo.InvariantCulture), CultureInfo.GetCultureInfo("de-DE")));
    }
}
