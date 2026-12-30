using System.Globalization;

namespace ElevenCal.Core.Tests;

public class CalendarLayoutTests
{
    private static readonly DateOnly Monday = new(2026, 12, 28);

    private static EventOccurrence Event(string title, string start, string end, bool allDay = false) => new()
    {
        CalendarId = Guid.Empty,
        Title = title,
        Start = DateTime.Parse(start, CultureInfo.InvariantCulture),
        End = DateTime.Parse(end, CultureInfo.InvariantCulture),
        IsAllDay = allDay,
    };

    private static EventOccurrence At(string title, string start, string end) =>
        Event(title, $"2026-12-28 {start}", $"2026-12-28 {end}");

    private static EventOccurrence Days(string title, int first, int count) =>
        Event(title, $"{Monday.AddDays(first):yyyy-MM-dd}", $"{Monday.AddDays(first + count):yyyy-MM-dd}", allDay: true);

    [Fact]
    public void Events_that_only_touch_use_the_whole_width()
    {
        var blocks = CalendarLayout.Day([At("A", "09:00", "10:00"), At("B", "10:00", "11:00")], Monday);
        Assert.All(blocks, b => Assert.Equal((0, 1), (b.Left, b.Width)));
    }

    [Fact]
    public void Events_with_close_starts_stand_side_by_side()
    {
        var blocks = CalendarLayout.Day([At("A", "09:00", "10:00"), At("B", "09:15", "10:00"), At("C", "09:15", "09:45")], Monday);
        Assert.Equal([0, 1 / 3.0, 2 / 3.0], blocks.Select(b => b.Left));
        Assert.All(blocks, b => Assert.False(b.IsCovered));
    }

    [Fact]
    public void Free_space_beside_an_event_is_used()
    {
        // C only overlaps A, so it reaches over the lane of the ended B.
        var blocks = CalendarLayout.Day(
            [At("A", "09:00", "12:00"), At("B", "09:00", "10:00"), At("X", "09:00", "10:00"), At("C", "11:00", "12:00")], Monday);
        var c = blocks.Single(b => b.Event.Title == "C");
        Assert.Equal((1 / 3.0, 2 / 3.0), (c.Left, c.Width));
    }

    [Fact]
    public void A_clearly_later_event_lies_on_top()
    {
        var blocks = CalendarLayout.Day([At("A", "10:30", "12:00"), At("B", "11:30", "12:15")], Monday);
        Assert.Equal((0, 1, true), (blocks[0].Left, blocks[0].Width, blocks[0].IsCovered));
        Assert.True(blocks[1].Left > 0);
        Assert.Equal(1, blocks[1].Left + blocks[1].Width, 6);
    }

    [Fact]
    public void Events_across_midnight_are_cut_and_short_ones_stay_visible()
    {
        var party = Event("Party", "2026-12-28 20:00", "2026-12-29 01:00");
        Assert.Equal((20, 24), Hours(CalendarLayout.Day([party], Monday)));
        Assert.Equal((0, 1), Hours(CalendarLayout.Day([party], Monday.AddDays(1))));

        var last = CalendarLayout.Day([At("Now", "23:59", "23:59")], Monday)[0];
        Assert.Equal((24 - CalendarLayout.MinHours, 24), (last.StartHour, last.EndHour));

        static (double, double) Hours(List<EventBlock> blocks) => (Assert.Single(blocks).StartHour, blocks[0].EndHour);
    }

    [Fact]
    public void Long_events_belong_above_the_hours()
    {
        var trip = Event("Trip", "2026-12-28 10:00", "2026-12-30 09:00");
        Assert.Empty(CalendarLayout.Day([trip], Monday));
        var bar = Assert.Single(CalendarLayout.Row([trip], Monday, 7));
        Assert.Equal((0, 2), (bar.First, bar.Last));
    }

    [Fact]
    public void Bars_share_lanes_without_overlapping()
    {
        var bars = CalendarLayout.Row([Days("Long", -2, 5), Days("Later", 3, 9), Days("Second", 1, 1), At("Timed", "09:00", "10:00")], Monday, 7);
        Assert.Equal(["Long", "Second", "Later", "Timed"], bars.Select(b => b.Event.Title));
        Assert.Equal([(0, 2, 0), (1, 1, 1), (3, 6, 0), (0, 0, 1)], bars.Select(b => (b.First, b.Last, b.Lane)));
        Assert.Equal([(true, false), (false, false), (false, true), (false, false)], bars.Select(b => (b.StartsBefore, b.EndsAfter)));
    }

    [Fact]
    public void What_does_not_fit_is_counted_on_each_day()
    {
        var bars = CalendarLayout.Row(
            [Days("A", 0, 1), Days("B", 0, 1), Days("C", 0, 1), Days("Long", 0, 3)], Monday, 7);
        // Everything fits.
        Assert.Equal(4, CalendarLayout.Fit(bars, 7, 4).Shown.Count);

        var (shown, hidden) = CalendarLayout.Fit(bars, 7, 3);
        Assert.Equal(2, shown.Count);
        Assert.Equal([2, 0, 0, 0, 0, 0, 0], hidden);

        // A long bar that is left out leaves a note on all of its days, which never shares its lane with an event.
        bars = CalendarLayout.Row([Days("A", 0, 1), Days("B", 0, 2), Days("C", 0, 3), Days("D", 1, 1), Days("E", 2, 1)], Monday, 7);
        for (var lanes = 1; lanes < 5; lanes++)
        {
            (shown, hidden) = CalendarLayout.Fit(bars, 7, lanes);
            for (var day = 0; day < 7; day++)
            {
                Assert.Equal(bars.Count(b => b.First <= day && day <= b.Last) - shown.Count(b => b.First <= day && day <= b.Last), hidden[day]);
                Assert.DoesNotContain(shown, b => hidden[day] > 0 && b.First <= day && day <= b.Last && b.Lane == lanes - 1);
            }
        }
    }
}
