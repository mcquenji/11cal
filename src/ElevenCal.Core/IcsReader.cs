using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using Ical.Net;
using Ical.Net.CalendarComponents;
using Ical.Net.DataTypes;
using NodaTime;
using Calendar = Ical.Net.Calendar;
using IcsEvent = Ical.Net.CalendarComponents.CalendarEvent;

namespace ElevenCal.Core;

/// <summary>Turns iCalendar text into concrete occurrences in local time.</summary>
public static partial class IcsReader
{
    static IcsReader()
    {
        var resolve = TimeZoneResolvers.Default;
        TimeZoneResolvers.TimeZoneResolver = id => ResolveZone(resolve, id);
    }

    public static IReadOnlyList<EventOccurrence> Read(
        IEnumerable<EventResource> resources, Guid calendarId, DateOnly from, DateOnly to, TimeZoneInfo local)
    {
        var result = new List<EventOccurrence>();
        foreach (var resource in resources)
        {
            CalendarCollection calendars;
            try
            {
                calendars = CalendarCollection.Load(resource.Text);
            }
            catch (Exception)
            {
                // One damaged CalDAV resource must not hide the rest of the calendar.
                continue;
            }

            // A series and its moved occurrences share a UID and have to be expanded together.
            var series = calendars.SelectMany(c => c.Events).ToList().GroupBy(e => e.Uid ?? Guid.NewGuid().ToString());
            foreach (var events in series)
            {
                try
                {
                    result.AddRange(Expand(events, calendarId, resource.Url, from, to, local));
                }
                catch (Exception)
                {
                    // Same for a single event with a rule that cannot be evaluated.
                }
            }
        }

        return result;
    }

    /// <summary>The first occurrence of the only event or series in a text. Null when it is cancelled or cannot be read.</summary>
    internal static EventOccurrence? First(string document, TimeZoneInfo local)
    {
        try
        {
            var start = CalendarCollection.Load(document).SelectMany(c => c.Events).Min(e => e.DtStart?.Value);
            // The first ones of a series can be left out.
            return start is { } time && DateOnly.FromDateTime(time) is var day
                ? Read([new EventResource(document)], Guid.Empty, day.AddDays(-1), day.AddYears(1), local).MinBy(e => e.Start)
                : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>How many times a series took place before one of its events. Deleted ones count as well.</summary>
    /// <param name="key">Matches <see cref="EventOccurrence.RecurrenceId"/>.</param>
    internal static int CountBefore(string document, DateTime key)
    {
        var series = CalendarCollection.Load(document).SelectMany(c => c.Events).First(e => e.RecurrenceIdentifier is null);
        return series.GetOccurrences(series.DtStart!.AddDays(-1)).TakeWhile(o => KeyOf(o.Period.StartTime) < key).Count();
    }

    /// <summary>Knows the names of Windows and of the most common programs too. Falls back to the time zone of this PC.</summary>
    internal static DateTimeZone Zone(string id) => ResolveZone(TimeZoneResolvers.Default, id);

    /// <summary>The name and colour a feed gives itself, if any.</summary>
    public static (string? Name, string? Color) ReadHeader(string document)
    {
        Calendar? calendar;
        try
        {
            calendar = CalendarCollection.Load(document).FirstOrDefault();
        }
        catch (Exception e)
        {
            throw new CalendarException("The calendar file is damaged and cannot be read.", e);
        }

        string? Property(string name) => calendar?.Properties.FirstOrDefault(p => p.Name == name)?.Value as string;
        return (NullIfBlank(Property("X-WR-CALNAME")), NormalizeColor(Property("X-APPLE-CALENDAR-COLOR")));
    }

    /// <summary>Accepts hex colours with or without alpha and returns #RRGGBB.</summary>
    public static string? NormalizeColor(string? value)
    {
        var match = HexColor().Match(value?.Trim() ?? "");
        return match.Success ? "#" + match.Groups[1].Value.ToUpperInvariant() : null;
    }

    private static List<EventOccurrence> Expand(
        IEnumerable<IcsEvent> events, Guid calendarId, Uri? resource, DateOnly from, DateOnly to, TimeZoneInfo local)
    {
        var calendar = new Calendar();
        // The longest event tells how far before the range an occurrence can start and still reach into it.
        var reach = TimeSpan.FromDays(1);
        string? repeats = null;
        var isSeries = false;
        foreach (var e in events)
        {
            if (e.DtStart is null)
                continue;
            calendar.Events.Add(e);
            repeats ??= Repeats(e);
            isSeries |= e.Properties.Any(p => p.Name is "RRULE" or "RDATE");
            var span = e.EffectiveDuration.ToTimeSpanUnspecified();
            if (span > reach)
                reach = span;
        }

        // The library only matches a changed occurrence to its place in the series when both name the same time zone.
        if (calendar.Events.FirstOrDefault(e => e.RecurrenceIdentifier is null)?.DtStart is { HasTime: true, IsFloating: false } first)
        {
            foreach (var e in calendar.Events)
            {
                if (e.RecurrenceIdentifier is { StartTime: { HasTime: true, IsFloating: false } slot } id && slot.TzId != first.TzId)
                    e.RecurrenceIdentifier = new RecurrenceIdentifier(slot.ToTimeZone(first.TzId!), id.Range);
            }
        }

        var searchStart = DateOnly.FromDateTime(from.ToDateTime(TimeOnly.MinValue) - reach).AddDays(-1);
        var pastEnd = to.AddDays(2).ToDateTime(TimeOnly.MinValue);

        var result = new List<EventOccurrence>();
        var usedAlarms = new HashSet<Alarm>(ReferenceEqualityComparer.Instance);
        foreach (var occurrence in calendar.GetOccurrences<IcsEvent>(new CalDateTime(searchStart)))
        {
            if (occurrence.Period.StartTime.Value > pastEnd)
                break;

            var source = (IcsEvent)occurrence.Source;
            if (string.Equals(source.Status, "CANCELLED", StringComparison.OrdinalIgnoreCase))
                continue;

            var allDay = !occurrence.Period.StartTime.HasTime;
            var start = ToLocal(occurrence.Period.StartTime, local);
            var end = occurrence.Period.EffectiveEndTime is { } endTime ? ToLocal(endTime, local) : start;
            if (allDay && end <= start)
                end = start.AddDays(1);
            if (end < start)
                end = start;

            var (link, service) = FindLink(source);
            var item = new EventOccurrence
            {
                CalendarId = calendarId,
                Uid = source.Uid ?? "",
                Resource = resource,
                RecurrenceId = source.RecurrenceIdentifier is { } id ? KeyOf(id.StartTime) : isSeries ? KeyOf(occurrence.Period.StartTime) : null,
                HasGuests = source.Attendees.Count > 0,
                Title = NullIfBlank(source.Summary) ?? "(No title)",
                Start = start,
                End = end,
                IsAllDay = allDay,
                Location = NullIfBlank(source.Location),
                Notes = PlainText(source.Description),
                Link = link,
                MeetingService = service,
                Repeats = repeats,
                Reminders = FindReminders(source, start, end, local, usedAlarms),
            };
            if (item.LastDay >= from && item.FirstDay <= to)
                result.Add(item);
        }

        return result;
    }

    /// <summary>Matches <see cref="IcsTime.Key"/>.</summary>
    private static DateTime KeyOf(CalDateTime value) => (value.HasTime && !value.IsFloating ? value.AsUtc : value.Value).WithoutKind();

    private static DateTime ToLocal(CalDateTime value, TimeZoneInfo local) =>
        !value.HasTime ? value.Date.ToDateTime(TimeOnly.MinValue)
        : value.IsFloating ? DateTime.SpecifyKind(value.Value, DateTimeKind.Unspecified)
        : DateTime.SpecifyKind(TimeZoneInfo.ConvertTimeFromUtc(value.AsUtc, local), DateTimeKind.Unspecified);

    /// <summary>A meeting link wins over the event's own page, because joining is what people click for.</summary>
    private static (Uri? Link, string? Service) FindLink(IcsEvent e)
    {
        var special = e.Properties
            .Where(p => p.Name.ToUpperInvariant() is "CONFERENCE" or "X-GOOGLE-CONFERENCE" or "X-MICROSOFT-SKYPETEAMSMEETINGURL")
            .Select(p => p.Value);
        if (MeetingLinks.Find(string.Join(' ', [.. special, e.Location, e.Url?.OriginalString, e.Description])) is { } meeting)
            return (meeting.Url, meeting.Service);

        return Uri.TryCreate(e.Url?.OriginalString ?? e.Location, UriKind.Absolute, out var uri) && uri.Scheme is "https" or "http"
            ? (uri, null)
            : (null, null);
    }

    /// <summary>Says how often a series repeats. The days it falls on are visible in the calendar anyway.</summary>
    private static string? Repeats(IcsEvent e)
    {
        if (e.RecurrenceRule is not { } rule)
            return null;
        var unit = rule.Frequency switch
        {
            FrequencyType.Daily => "day",
            FrequencyType.Weekly => "week",
            FrequencyType.Monthly => "month",
            FrequencyType.Yearly => "year",
            _ => null,
        };
        return unit is null ? "Repeats" : rule.Interval > 1 ? $"Every {rule.Interval} {unit}s" : $"Every {unit}";
    }

    /// <param name="usedAlarms">Alarms with a fixed time that an earlier occurrence of the series already has.</param>
    private static List<DateTime> FindReminders(
        IcsEvent e, DateTime start, DateTime end, TimeZoneInfo local, HashSet<Alarm> usedAlarms)
    {
        var result = new List<DateTime>();
        foreach (var alarm in e.Alarms)
        {
            // The server sends email reminders itself. Apple uses NONE for "no reminder" and marks those for a place.
            if (alarm.Action?.ToUpperInvariant() is not ("DISPLAY" or "AUDIO") || alarm.Properties.Any(p => p.Name == "X-APPLE-PROXIMITY"))
                continue;

            DateTime due;
            if (alarm.Trigger?.Duration is { } offset)
            {
                due = (string.Equals(alarm.Trigger.Related, "END", StringComparison.OrdinalIgnoreCase) ? end : start)
                    + offset.ToTimeSpanUnspecified();
            }
            else if (alarm.Trigger?.DateTime is { } time)
            {
                // A fixed time belongs to one occurrence, not to every one of a series.
                due = ToLocal(time, local);
                if (due > end || !usedAlarms.Add(alarm))
                    continue;
            }
            else
            {
                continue;
            }

            // Set when the reminder was dismissed on another device.
            if (alarm.Properties.FirstOrDefault(p => p.Name == "ACKNOWLEDGED")?.Value?.ToString() is { } text
                && DateTime.TryParseExact(text, "yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var acknowledged)
                && due <= TimeZoneInfo.ConvertTimeFromUtc(acknowledged, local))
                continue;

            result.Add(due);
        }

        return result;
    }

    private static DateTimeZone ResolveZone(Func<string, DateTimeZone> resolve, string id)
    {
        try
        {
            if (resolve(id) is { } known)
                return known;
        }
        catch (Exception)
        {
            // Not an ID the library knows. Fall through to the guesses below.
        }

        // Some exporters prefix the IANA name, for example /freeassociation.sourceforge.net/Europe/Vienna.
        var parts = id.Split('/', StringSplitOptions.RemoveEmptyEntries);
        for (var i = 1; i < parts.Length; i++)
        {
            if (DateTimeZoneProviders.Tzdb.GetZoneOrNull(string.Join('/', parts[i..])) is { } zone)
                return zone;
        }

        return DateTimeZoneProviders.Tzdb.GetSystemDefault();
    }

    /// <summary>Google and Outlook write notes as HTML.</summary>
    internal static string? PlainText(string? notes)
    {
        if (notes is not null && HtmlTag().IsMatch(notes))
            notes = WebUtility.HtmlDecode(HtmlTag().Replace(HtmlLineBreak().Replace(notes, "\n"), ""));
        return NullIfBlank(notes);
    }

    private static string? NullIfBlank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    [GeneratedRegex("^#?([0-9a-fA-F]{6})(?:[0-9a-fA-F]{2})?$")]
    private static partial Regex HexColor();

    [GeneratedRegex("</?(?:a|b|br|div|em|h[1-6]|html|body|i|li|ol|p|span|strong|table|tbody|td|tr|u|ul)(?:\\s[^>]*)?/?>", RegexOptions.IgnoreCase)]
    private static partial Regex HtmlTag();

    [GeneratedRegex("<br\\s*/?>|</(?:p|div|li|tr|h[1-6])>", RegexOptions.IgnoreCase)]
    private static partial Regex HtmlLineBreak();
}
