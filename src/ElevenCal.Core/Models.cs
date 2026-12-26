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
}

/// <summary>One occurrence of an event, in local time. <see cref="End"/> is exclusive.</summary>
public sealed record EventOccurrence
{
    public required Guid CalendarId { get; init; }
    public required string Title { get; init; }
    public required DateTime Start { get; init; }
    public required DateTime End { get; init; }
    public required bool IsAllDay { get; init; }
    public string? Location { get; init; }
    public string? Notes { get; init; }
    public Uri? Link { get; init; }

    /// <summary>Whether <see cref="Link"/> joins an online meeting.</summary>
    public bool IsMeeting { get; init; }

    /// <summary>When the calendar asks to be reminded of this occurrence, in local time.</summary>
    public IReadOnlyList<DateTime> Reminders { get; init; } = [];

    public DateOnly FirstDay => DateOnly.FromDateTime(Start);

    /// <summary>An event that ends at midnight does not touch the day that begins there.</summary>
    public DateOnly LastDay => DateOnly.FromDateTime(End > Start ? End.AddTicks(-1) : Start);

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
