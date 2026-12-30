namespace ElevenCal.Core;

public enum AccountKind
{
    ICloud,
    CalDav,
    IcsLink,
}

/// <summary>A connected account. The password, or the address of an ICS link, lives in the <see cref="ISecretStore"/>.</summary>
public sealed class Account
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public required AccountKind Kind { get; init; }
    public required string Name { get; set; }

    /// <summary>User name for CalDAV accounts, empty for ICS links.</summary>
    public string UserName { get; init; } = "";

    /// <summary>The CalDAV collections that hold this account's calendars. Empty for ICS links.</summary>
    public List<Uri> CalendarHomes { get; init; } = [];

    public List<CalendarSource> Calendars { get; init; } = [];
}

public sealed class CalendarSource
{
    /// <summary>Key of the cached data on disk.</summary>
    public Guid Id { get; init; } = Guid.NewGuid();

    /// <summary>Collection address for CalDAV, null for ICS links, whose address is a secret.</summary>
    public Uri? Url { get; init; }

    public required string Name { get; set; }

    /// <summary>#RRGGBB</summary>
    public required string Color { get; set; }

    public bool IsVisible { get; set; } = true;

    /// <summary>Server-side version of the cached data, so an unchanged calendar is not downloaded again.</summary>
    public string? ChangeTag { get; set; }

    public DateTimeOffset? FetchedAt { get; set; }

    /// <summary>The days the downloaded events cover. Null for ICS links, which always hold everything.</summary>
    public DateOnly? FetchedFrom { get; set; }

    public DateOnly? FetchedTo { get; set; }
}

/// <summary>A piece of iCalendar text as it was downloaded: one entry of a CalDAV server, or a whole ICS link.</summary>
/// <param name="Url">Address of the entry on the server, null for ICS links.</param>
/// <param name="ETag">Version of the entry on the server.</param>
public sealed record EventResource(string Text, Uri? Url = null, string? ETag = null);

/// <summary>One occurrence of an event, in local time. <see cref="End"/> is exclusive.</summary>
public sealed record EventOccurrence
{
    public required Guid CalendarId { get; init; }

    /// <summary>The same for all occurrences of a series.</summary>
    public string Uid { get; init; } = "";

    public required string Title { get; init; }
    public required DateTime Start { get; init; }
    public required DateTime End { get; init; }
    public required bool IsAllDay { get; init; }
    public string? Location { get; init; }

    /// <summary>The location for a short overview. A bare link says nothing there, and has its own button.</summary>
    public string? Place => Location is { } l && l.StartsWith("http", StringComparison.OrdinalIgnoreCase) && !l.Any(char.IsWhiteSpace) ? null : Location;
    public string? Notes { get; init; }
    public Uri? Link { get; init; }

    /// <summary>The service whose online meeting <see cref="Link"/> joins, null for any other link.</summary>
    public string? MeetingService { get; init; }

    public bool IsMeeting => MeetingService is not null;

    /// <summary>How often the event repeats, for example "Every 2 weeks". Null when it does not.</summary>
    public string? Repeats { get; init; }

    /// <summary>When the calendar asks to be reminded of this occurrence, in local time.</summary>
    public IReadOnlyList<DateTime> Reminders { get; init; } = [];

    public DateOnly FirstDay => DateOnly.FromDateTime(Start);

    /// <summary>An event that ends at midnight does not touch the day that begins there.</summary>
    public DateOnly LastDay => DateOnly.FromDateTime(End > Start ? End.AddTicks(-1) : Start);

    /// <summary>Whether both are the same occurrence, also when one of them was read again since.</summary>
    public bool IsSame(EventOccurrence other) =>
        CalendarId == other.CalendarId && Uid == other.Uid && Start == other.Start && Title == other.Title;

    public bool OccursOn(DateOnly day) => FirstDay <= day && day <= LastDay;
}

public interface ISecretStore
{
    string? Read(Guid accountId);
    void Write(Guid accountId, string secret);
    void Delete(Guid accountId);
}

/// <summary>A failure whose message is written for the person using the app.</summary>
public sealed class CalendarException(string message, Exception? inner = null) : Exception(message, inner);
