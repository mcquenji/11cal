using System.Globalization;
using System.Text.RegularExpressions;

namespace ElevenCal.Core;

/// <summary>Understands an event in one line of text, for example "Lunch with Anna Fri 12:30".</summary>
public static partial class QuickAdd
{
    /// <param name="culture">Gives names of days and months next to the English ones, and the order of day and month.</param>
    /// <param name="shown">The day for a text that names none, null for the next possible one.</param>
    /// <param name="length">How long an event takes when the text does not say so.</param>
    /// <returns>Title and time. Without a time in the text it is a whole day. Null when there is no title.</returns>
    public static (string Title, DateTime Start, DateTime End, bool IsAllDay)? Read(
        string text, DateTime now, CultureInfo culture, TimeSpan length, DateOnly? shown = null)
    {
        var range = TakeTime(ref text);
        if (Length().Match(text) is { Success: true } match)
        {
            var number = double.Parse(match.Groups[1].Value.Replace(',', '.'), CultureInfo.InvariantCulture);
            length = char.ToLowerInvariant(match.Groups[2].Value[0]) == 'h' ? TimeSpan.FromHours(number) : TimeSpan.FromMinutes(number);
            text = Cut(text, match);
        }

        var day = TakeDay(ref text, DateOnly.FromDateTime(now), range?.From, now, culture) ?? shown ?? DefaultDay(now, range?.From);
        var title = Spaces().Replace(text, " ").Trim(' ', ',', ';', '-', '–');
        if (title.Length == 0)
            return null;
        if (range is not { } time)
            return (title, day.ToDateTime(TimeOnly.MinValue), day.AddDays(1).ToDateTime(TimeOnly.MinValue), true);

        var start = day.ToDateTime(time.From);
        var end = time.To is { } to ? day.ToDateTime(to) : start + length;
        return (title, start, end <= start ? end.AddDays(1) : end, false);
    }

    /// <summary>Reads a time as people type it: 9, 9:15, 9.15, 915, 9am or 21 Uhr. Null when it is none.</summary>
    public static TimeOnly? ReadTime(string text, CultureInfo culture)
    {
        text = text.Trim();
        if (TimeOnly.TryParse(text, culture, out var time) && text.Contains(':'))
            return time;
        var match = TypedTime().Match(text);
        return match.Success ? ToTime(match.Groups[1].Value, match.Groups[2].Value, match.Groups[3].Value) : null;
    }

    private static (TimeOnly From, TimeOnly? To)? TakeTime(ref string text)
    {
        foreach (Match match in Range().Matches(text))
        {
            var (half, endHalf) = (match.Groups["h1"].Value, match.Groups["h2"].Value);
            var isClear = match.Groups["m1"].Success || match.Groups["m2"].Success || half.Length > 0 || endHalf.Length > 0 || match.Groups["word"].Success;
            // In "9-10am" both are in the morning, but in "11-1pm" only the second one is in the afternoon.
            var to = ToTime(match.Groups["t2"].Value, match.Groups["m2"].Value, endHalf);
            var from = ToTime(match.Groups["t1"].Value, match.Groups["m1"].Value, half.Length > 0 ? half : endHalf);
            if (half.Length == 0 && endHalf.Length > 0 && from > to)
                from = ToTime(match.Groups["t1"].Value, match.Groups["m1"].Value, "");
            if (!isClear || from is null || to is null)
                continue;
            text = Cut(text, match);
            return (from.Value, to);
        }

        foreach (Match match in Single().Matches(text))
        {
            var isClear = match.Groups["m1"].Success || match.Groups["h1"].Length > 0 || match.Groups["word"].Success;
            if (!isClear || ToTime(match.Groups["t1"].Value, match.Groups["m1"].Value, match.Groups["h1"].Value) is not { } from)
                continue;
            text = Cut(text, match);
            return (from, null);
        }

        return null;
    }

    private static TimeOnly? ToTime(string hour, string minute, string half)
    {
        var h = int.Parse(hour, CultureInfo.InvariantCulture);
        var m = minute.Length > 0 ? int.Parse(minute, CultureInfo.InvariantCulture) : 0;
        if (half.StartsWith('p') || half.StartsWith('P') || half.StartsWith('a') || half.StartsWith('A'))
        {
            if (h is 0 or > 12)
                return null;
            h = (h % 12) + (char.ToLowerInvariant(half[0]) == 'p' ? 12 : 0);
        }

        return h == 24 && m == 0 ? TimeOnly.MinValue : h < 24 && m < 60 ? new TimeOnly(h, m) : null;
    }

    /// <summary>Today, or tomorrow when that time is over.</summary>
    private static DateOnly DefaultDay(DateTime now, TimeOnly? time)
    {
        var today = DateOnly.FromDateTime(now);
        return time is { } t && today.ToDateTime(t) < now ? today.AddDays(1) : today;
    }

    private static DateOnly? TakeDay(ref string text, DateOnly today, TimeOnly? time, DateTime now, CultureInfo culture)
    {
        var isOver = time is { } t && today.ToDateTime(t) < now;
        if (Relative().Match(text) is { Success: true } relative)
        {
            text = Cut(text, relative);
            return relative.Groups[1].Value.ToLowerInvariant() switch { "today" or "tonight" => today, "tomorrow" => today.AddDays(1), _ => today.AddDays(2) };
        }

        var english = CultureInfo.GetCultureInfo("en-GB").DateTimeFormat;
        var months = Names(english.MonthGenitiveNames, english.AbbreviatedMonthGenitiveNames, culture.DateTimeFormat.MonthGenitiveNames, culture.DateTimeFormat.AbbreviatedMonthGenitiveNames, 12);
        var month = string.Join('|', months.Keys.OrderByDescending(n => n.Length).Select(Regex.Escape));
        foreach (var pattern in new[]
        {
            @"(?<y>\d{4})-(?<m>\d{1,2})-(?<d>\d{1,2})",
            @"(?<d>\d{1,2})\.\s?(?<m>\d{1,2})\.(?:\s?(?<y>\d{4}|\d{2}))?(?!\d)",
            IsMonthFirst(culture) ? @"(?<m>\d{1,2})/(?<d>\d{1,2})(?:/(?<y>\d{4}|\d{2}))?" : @"(?<d>\d{1,2})/(?<m>\d{1,2})(?:/(?<y>\d{4}|\d{2}))?",
            $@"(?<d>\d{{1,2}})(?:\.|st|nd|rd|th)?\s(?:of\s)?(?<n>{month})\b\.?(?:\s(?<y>\d{{4}}))?",
            $@"(?<n>{month})\b\.?\s(?<d>\d{{1,2}})(?:st|nd|rd|th)?\b(?:,?\s(?<y>\d{{4}}))?",
        })
        {
            var match = Regex.Match(text, $@"(?<![\w.])(?:on\s)?{pattern}(?!\w)", RegexOptions.IgnoreCase);
            if (!match.Success)
                continue;
            var number = match.Groups["n"].Success ? months[match.Groups["n"].Value] + 1 : int.Parse(match.Groups["m"].Value, CultureInfo.InvariantCulture);
            var year = match.Groups["y"].Success ? int.Parse(match.Groups["y"].Value, CultureInfo.InvariantCulture) : today.Year;
            if (year < 100)
                year += 2000;
            if (!DateOnly.TryParseExact($"{year:0000}-{number:00}-{match.Groups["d"].Value.PadLeft(2, '0')}", "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
                continue;
            text = Cut(text, match);
            // A day that is over means the one next year.
            return !match.Groups["y"].Success && date < today ? date.AddYears(1) : date;
        }

        var days = Names(english.DayNames, english.AbbreviatedDayNames, culture.DateTimeFormat.DayNames, culture.DateTimeFormat.AbbreviatedDayNames, 7);
        var name = string.Join('|', days.Keys.OrderByDescending(n => n.Length).Select(Regex.Escape));
        // Names of two letters, such as the German "Do", can be other words: "Do the dishes" is not about a Thursday.
        var found = Regex.Matches(text, $@"(?<!\w)(?:on\s)?(?<next>next\s)?(?<n>{name})(?!\w)\.?(?<word>\s\w)?", RegexOptions.IgnoreCase)
            .LastOrDefault(m => m.Groups["n"].Length > 2 || (char.IsUpper(m.Groups["n"].Value[0]) && !char.IsLower(m.Groups["word"].Value.LastOrDefault())));
        if (found is null)
            return null;

        text = text.Remove(found.Index, found.Length - found.Groups["word"].Length);
        var ahead = (days[found.Groups["n"].Value] - (int)today.DayOfWeek + 7) % 7;
        return today.AddDays(ahead == 0 && (isOver || found.Groups["next"].Success) ? 7 : ahead);
    }

    private static Dictionary<string, int> Names(string[] names, string[] shortNames, string[] localNames, string[] localShortNames, int count)
    {
        var result = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var list in new[] { names, shortNames, localNames, localShortNames })
        {
            for (var i = 0; i < count; i++)
                result.TryAdd(list[i].TrimEnd('.'), i);
        }

        return result;
    }

    private static bool IsMonthFirst(CultureInfo culture)
    {
        var pattern = culture.DateTimeFormat.ShortDatePattern;
        return pattern.IndexOf('M') < pattern.IndexOf('d');
    }

    private static string Cut(string text, Match match) => text.Remove(match.Index, match.Length).Insert(match.Index, " ");

    [GeneratedRegex(@"(?<![\w.:/-])(?:(?<word>at|from|@)\s?)?(?<t1>\d{1,2})(?:[:.](?<m1>\d{2}))?\s?(?<h1>am|pm|a\.m\.|p\.m\.|uhr|h)?\s?(?:-|–|to|until|bis)\s?(?<t2>\d{1,2})(?:[:.](?<m2>\d{2}))?(?:\s?(?<h2>am|pm|a\.m\.|p\.m\.|uhr|h))?(?![\w:/-]|\.\d)", RegexOptions.IgnoreCase)]
    private static partial Regex Range();

    [GeneratedRegex(@"(?<![\w.:/-])(?:(?<word>at|from|@)\s?)?(?<t1>\d{1,2})(?::(?<m1>\d{2}))?(?:\s?(?<h1>am|pm|a\.m\.|p\.m\.|uhr|h))?(?![\w:/-]|\.\d|\.\s?\d)", RegexOptions.IgnoreCase)]
    private static partial Regex Single();

    [GeneratedRegex(@"^(\d{1,2})(?:[:.]?(\d{2}))?\s?(am|pm|a|p|a\.m\.|p\.m\.|uhr|h)?$", RegexOptions.IgnoreCase)]
    private static partial Regex TypedTime();

    [GeneratedRegex(@"(?<!\w)for\s(\d+(?:[.,]\d+)?)\s?(hours|hour|hrs|hr|h|minutes|minute|mins|min|m)(?!\w)", RegexOptions.IgnoreCase)]
    private static partial Regex Length();

    [GeneratedRegex(@"(?<!\w)(today|tonight|the day after tomorrow|tomorrow)(?!\w)", RegexOptions.IgnoreCase)]
    private static partial Regex Relative();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();
}
