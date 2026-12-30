using System.Globalization;

namespace ElevenCal.Core.Tests;

public class QuickAddTests
{
    /// <summary>A Wednesday.</summary>
    private static readonly DateTime Now = new(2026, 12, 30, 11, 0, 0);

    [Theory]
    [InlineData("Lunch with Anna Fri 12:30", "Lunch with Anna", "2027-01-01 12:30", "2027-01-01 13:30")]
    [InlineData("Lunch with Anna Fr 12:30", "Lunch with Anna", "2027-01-01 12:30", "2027-01-01 13:30")]
    [InlineData("Zahnarzt Dienstag 9:15-10:00", "Zahnarzt", "2027-01-05 09:15", "2027-01-05 10:00")]
    [InlineData("Dinner tomorrow at 7pm", "Dinner", "2026-12-31 19:00", "2026-12-31 20:00")]
    [InlineData("Party 31.12. 20:00 – 2:00", "Party", "2026-12-31 20:00", "2027-01-01 02:00")]
    [InlineData("Call Bob 14:00", "Call Bob", "2026-12-30 14:00", "2026-12-30 15:00")]
    [InlineData("Breakfast 8:00", "Breakfast", "2026-12-31 08:00", "2026-12-31 09:00")]
    [InlineData("Wed 9:00 Standup for 15 min", "Standup", "2027-01-06 09:00", "2027-01-06 09:15")]
    [InlineData("Workshop on 5 March from 9 to 17", "Workshop", "2027-03-05 09:00", "2027-03-05 17:00")]
    [InlineData("Workshop 5. März 9-11am", "Workshop", "2027-03-05 09:00", "2027-03-05 11:00")]
    [InlineData("Lunch 11-1pm", "Lunch", "2026-12-30 11:00", "2026-12-30 13:00")]
    [InlineData("Meeting Do 16 Uhr", "Meeting", "2026-12-31 16:00", "2026-12-31 17:00")]
    [InlineData("Do Zahnarzt 16:00", "Zahnarzt", "2026-12-31 16:00", "2026-12-31 17:00")]
    [InlineData("Do the dishes 18:00", "Do the dishes", "2026-12-30 18:00", "2026-12-30 19:00")]
    public void Understands_day_and_time(string text, string title, string start, string end)
    {
        var e = QuickAdd.Read(text, Now, CultureInfo.GetCultureInfo("de-AT"), TimeSpan.FromHours(1))!.Value;
        Assert.Equal((title, At(start), At(end), false), e);
    }

    [Theory]
    [InlineData("Holiday 2027-07-01", "Holiday", "2027-07-01")]
    [InlineData("Birthday of Max 24.12.", "Birthday of Max", "2027-12-24")]
    [InlineData("Water the plants", "Water the plants", "2026-12-30")]
    [InlineData("Buy 3 tickets tomorrow", "Buy 3 tickets", "2026-12-31")]
    [InlineData("Terminal 2 sunrise", "Terminal 2 sunrise", "2026-12-30")]
    [InlineData("Invoice 31.2. to Ann", "Invoice 31.2. to Ann", "2026-12-30")]
    public void Without_a_time_it_is_a_whole_day(string text, string title, string day) =>
        Assert.Equal(
            (title, At(day), At(day).AddDays(1), true),
            QuickAdd.Read(text, Now, CultureInfo.GetCultureInfo("de-AT"), TimeSpan.FromHours(1)));

    [Theory]
    [InlineData("Lunch 12:30", "2027-01-14 12:30")]
    [InlineData("Lunch tomorrow 12:30", "2026-12-31 12:30")]
    public void Without_a_day_it_is_the_one_that_is_shown(string text, string start) => Assert.Equal(
        At(start), QuickAdd.Read(text, Now, CultureInfo.GetCultureInfo("de-AT"), TimeSpan.Zero, new DateOnly(2027, 1, 14))!.Value.Start);

    [Theory]
    [InlineData("en-US", 5)]
    [InlineData("en-GB", 4)]
    public void Day_and_month_have_the_order_of_the_region(string culture, int month) =>
        Assert.Equal(month, QuickAdd.Read("X 5/4", Now, CultureInfo.GetCultureInfo(culture), TimeSpan.Zero)!.Value.Start.Month);

    [Theory]
    [InlineData("")]
    [InlineData("tomorrow 12:30")]
    public void Needs_a_title(string text) => Assert.Null(QuickAdd.Read(text, Now, CultureInfo.InvariantCulture, TimeSpan.Zero));

    [Theory]
    [InlineData("9", "09:00")]
    [InlineData("9:15", "09:15")]
    [InlineData("9.15", "09:15")]
    [InlineData("0915", "09:15")]
    [InlineData("930", "09:30")]
    [InlineData("9pm", "21:00")]
    [InlineData("12 am", "00:00")]
    [InlineData("9:15 PM", "21:15")]
    [InlineData("24:00", "00:00")]
    [InlineData("25", null)]
    [InlineData("9:75", null)]
    [InlineData("soon", null)]
    [InlineData("", null)]
    public void Reads_times_as_people_type_them(string text, string? expected)
    {
        TimeOnly? time = expected is null ? null : TimeOnly.Parse(expected, CultureInfo.InvariantCulture);
        Assert.Equal(time, QuickAdd.ReadTime(text, CultureInfo.GetCultureInfo("en-US")));
        Assert.Equal(time, QuickAdd.ReadTime(text, CultureInfo.GetCultureInfo("de-AT")));
    }

    private static DateTime At(string text) => DateTime.Parse(text, CultureInfo.InvariantCulture);
}
