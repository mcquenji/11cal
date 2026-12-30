using System.Text.Json;
using System.Text.Json.Serialization;

namespace ElevenCal.Core;

public sealed class AppData
{
    public List<Account> Accounts { get; init; } = [];
    public bool IsMonthCollapsed { get; set; }
    public CalendarMode Mode { get; set; } = CalendarMode.Week;
    public bool IsSidebarHidden { get; set; }
    public WindowPlacement? Window { get; set; }
    public bool ShowReminders { get; set; } = true;

    /// <summary>Reminders due before this were shown, or came too late. See <see cref="ReminderSchedule"/>.</summary>
    public DateTimeOffset? RemindersSince { get; set; }

    /// <summary>Reminders shown after <see cref="RemindersSince"/>, with the local time they were due.</summary>
    public Dictionary<string, DateTime> ShownReminders { get; init; } = [];
}

/// <summary>Where the calendar window was when it was closed, in pixels. Maximized windows keep their normal size.</summary>
public sealed record WindowPlacement(int X, int Y, int Width, int Height, bool IsMaximized);

/// <summary>Keeps accounts and the last downloaded events on disk, so the agenda is there at once and offline.</summary>
public sealed class CalendarStore
{
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly string _folder;

    public CalendarStore(string folder)
    {
        _folder = folder;
        Directory.CreateDirectory(folder);
        Data = ReadFile<AppData>(DataPath) ?? new AppData();
    }

    public AppData Data { get; }

    private string DataPath => Path.Combine(_folder, "accounts.json");

    public void Save() => WriteFile(DataPath, Data);

    public List<EventResource> ReadEvents(Guid calendarId) => (ReadFile<List<JsonElement>>(EventsPath(calendarId)) ?? [])
        // Up to version 0.1 only the text was kept.
        .Select(e => e.ValueKind == JsonValueKind.String ? new EventResource(e.GetString()!) : e.Deserialize<EventResource>(Json)!)
        .ToList();

    public void WriteEvents(Guid calendarId, List<EventResource> events) => WriteFile(EventsPath(calendarId), events);

    public void DeleteEvents(Guid calendarId) => File.Delete(EventsPath(calendarId));

    private string EventsPath(Guid calendarId) => Path.Combine(_folder, $"events-{calendarId:N}.json");

    private static T? ReadFile<T>(string path) where T : class
    {
        if (!File.Exists(path))
            return null;
        try
        {
            using var stream = File.OpenRead(path);
            return JsonSerializer.Deserialize<T>(stream, Json);
        }
        catch (JsonException)
        {
            // Keep the unreadable file for inspection instead of overwriting it on the next save.
            File.Move(path, path + ".damaged", overwrite: true);
            return null;
        }
    }

    private static void WriteFile<T>(string path, T value)
    {
        var temporary = path + ".tmp";
        using (var stream = File.Create(temporary))
            JsonSerializer.Serialize(stream, value, Json);
        File.Move(temporary, path, overwrite: true);
    }
}
