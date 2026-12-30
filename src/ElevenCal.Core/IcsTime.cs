using System.Globalization;
using NodaTime;

namespace ElevenCal.Core;

internal enum IcsTimeForm
{
    /// <summary>A whole day.</summary>
    Date,

    /// <summary>The time on the clock wherever one is.</summary>
    Floating,
    Utc,

    /// <summary>The time on the clock in a certain time zone.</summary>
    Zoned,
}

/// <summary>A point in time as iCalendar writes it. An event keeps its form when it is changed, so that a series follows the clock of the place it was made for.</summary>
/// <param name="Value">Date and time in the time zone itself.</param>
/// <param name="Zone">The name of the time zone, only for <see cref="IcsTimeForm.Zoned"/>.</param>
internal readonly record struct IcsTime(DateTime Value, IcsTimeForm Form, string? Zone = null)
{
    private const string DateFormat = "yyyyMMdd";
    private const string TimeFormat = "yyyyMMdd'T'HHmmss";

    /// <summary>The same for the same moment, whatever form it has. Matches <see cref="EventOccurrence.RecurrenceId"/>.</summary>
    public DateTime Key => Form == IcsTimeForm.Zoned ? Instant().ToDateTimeUtc().WithoutKind() : Value;

    public static IcsTime? Parse(IcsLine? line) => line is null ? null : Parse(line.Value.Trim(), line.Parameter("TZID"));

    public static IcsTime? Parse(string value, string? zone)
    {
        var isUtc = value.EndsWith('Z');
        return !DateTime.TryParseExact(isUtc ? value[..^1] : value, [TimeFormat, DateFormat],
            CultureInfo.InvariantCulture, DateTimeStyles.None, out var time) ? null
            : value.Length == DateFormat.Length ? new IcsTime(time, IcsTimeForm.Date)
            : isUtc ? new IcsTime(time, IcsTimeForm.Utc)
            : zone is null ? new IcsTime(time, IcsTimeForm.Floating)
            : new IcsTime(time, IcsTimeForm.Zoned, zone);
    }

    /// <param name="like">Gives the form of the result.</param>
    public static IcsTime FromLocal(DateTime time, TimeZoneInfo local, IcsTime like)
    {
        if (like.Form is IcsTimeForm.Date)
            return like with { Value = time.Date };
        if (like.Form is IcsTimeForm.Floating)
            return like with { Value = time };
        // An hour that the clock skips in spring is taken as the one after it.
        while (local.IsInvalidTime(time))
            time = time.AddMinutes(30);
        return new IcsTime(TimeZoneInfo.ConvertTimeToUtc(time.WithoutKind(), local).WithoutKind(), IcsTimeForm.Utc).To(like);
    }

    /// <summary>The same moment in the form of another time. Whole days have no moment and stay as they are.</summary>
    public IcsTime To(IcsTime like)
    {
        if (Form == like.Form && Zone == like.Zone)
            return this;
        if (like.Form == IcsTimeForm.Date)
            return like with { Value = Value.Date };
        if (Form is IcsTimeForm.Date or IcsTimeForm.Floating || like.Form is IcsTimeForm.Floating)
            return this;
        return like.Form == IcsTimeForm.Utc
            ? like with { Value = Key }
            : like with { Value = Instant().InZone(IcsReader.Zone(like.Zone!)).ToDateTimeUnspecified() };
    }

    public DateTime ToLocal(TimeZoneInfo local) => Form is IcsTimeForm.Date or IcsTimeForm.Floating
        ? Value
        : TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(Key, DateTimeKind.Utc), local).WithoutKind();

    public string ToText() => Form switch
    {
        IcsTimeForm.Date => Value.ToString(DateFormat, CultureInfo.InvariantCulture),
        IcsTimeForm.Utc => Value.ToString(TimeFormat, CultureInfo.InvariantCulture) + "Z",
        _ => Value.ToString(TimeFormat, CultureInfo.InvariantCulture),
    };

    public IcsLine ToLine(string name) => new(name, Form switch
    {
        IcsTimeForm.Date => ";VALUE=DATE",
        IcsTimeForm.Zoned => $";TZID={(Zone!.IndexOfAny([':', ';', ',']) >= 0 ? $"\"{Zone}\"" : Zone)}",
        _ => "",
    }, ToText());

    private Instant Instant() => Form == IcsTimeForm.Utc
        ? NodaTime.Instant.FromDateTimeUtc(DateTime.SpecifyKind(Value, DateTimeKind.Utc))
        : LocalDateTime.FromDateTime(Value).InZoneLeniently(IcsReader.Zone(Zone!)).ToInstant();
}

internal static class DateTimeKinds
{
    /// <summary>Times are compared and written without a kind, which would only get in the way.</summary>
    public static DateTime WithoutKind(this DateTime time) => DateTime.SpecifyKind(time, DateTimeKind.Unspecified);
}
