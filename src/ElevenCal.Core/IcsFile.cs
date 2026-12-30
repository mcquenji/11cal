namespace ElevenCal.Core;

/// <summary>An event from a file, with everything that belongs to its series.</summary>
/// <param name="First">Where it starts, to show what the file holds.</param>
public sealed record FileEvent(string Uid, string Text, EventOccurrence First);

/// <summary>Reads .ics files, to add their events to a calendar.</summary>
public static class IcsFile
{
    /// <exception cref="CalendarException">There is nothing to add.</exception>
    public static List<FileEvent> Read(string text, TimeZoneInfo local, DateTimeOffset now)
    {
        List<IcsComponent> calendars;
        try
        {
            calendars = IcsComponent.Parse(text);
        }
        catch (FormatException e)
        {
            throw new CalendarException("This is not a calendar file, or it is damaged.", e);
        }

        var result = new List<FileEvent>();
        foreach (var calendar in calendars)
        {
            var series = calendar.Children
                .Where(c => c.Name == "VEVENT")
                .GroupBy(c => c.Find("UID")?.Text.Trim() is { Length: > 0 } uid ? uid : Guid.NewGuid().ToString());
            foreach (var group in series)
            {
                var events = group.Select(e => Clean(e, group.Key, now)).ToList();
                // An invitation to a single event of a series comes without the others.
                if (events is [var only])
                    only.Remove("RECURRENCE-ID");
                var zones = events.SelectMany(EventEditor.ZonesOf).ToHashSet();
                var file = EventEditor.NewCalendar();
                file.Children.AddRange(calendar.Children.Where(c => c.Name == "VTIMEZONE" && zones.Contains(c.Find("TZID")?.Value ?? "")));
                file.Children.AddRange(events);
                var content = file.ToString();
                // Cancelled and unreadable events have no first one.
                if (IcsReader.First(content, local) is { } first)
                    result.Add(new FileEvent(group.Key, content, first));
            }
        }

        return result.Count > 0
            ? result.DistinctBy(e => e.Uid).OrderBy(e => e.First.Start).ToList()
            : throw new CalendarException("This file has no events to add.");
    }

    private static IcsComponent Clean(IcsComponent source, string uid, DateTimeOffset now)
    {
        var e = source.Clone();
        e.Set(IcsLine.OfText("UID", uid));
        // With the guests in it, the server of the calendar could send all of them an invitation.
        e.Remove("ORGANIZER", "ATTENDEE");
        if (e.Find("DTSTAMP") is null)
            e.Lines.Add(EventEditor.Stamp("DTSTAMP", now));
        return e;
    }
}
