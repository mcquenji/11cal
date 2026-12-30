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

    /// <summary>The calendar chosen for new events, null for the one used last.</summary>
    public Guid? DefaultCalendar { get; set; }

    /// <summary>The calendar that got the last new event.</summary>
    public Guid? LastCalendar { get; set; }

    /// <summary>How long a new event takes.</summary>
    public int DefaultMinutes { get; set; } = 60;

    /// <summary>How many minutes before a new event a reminder comes, null for none.</summary>
    public int? DefaultReminder { get; set; } = 15;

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

    /// <summary>
    /// Deletes everything that can be downloaded again. The calendars that exist only on this PC stay, for the case that
    /// the app is installed again.
    /// </summary>
    public void DeleteDownloads()
    {
        Data.Accounts.RemoveAll(a => a.Kind != AccountKind.Local);
        if (Data.Accounts.Count == 0)
        {
            Directory.Delete(_folder, recursive: true);
            return;
        }

        Save();
        var kept = Data.Accounts.SelectMany(a => a.Calendars).Select(c => EventsPath(c.Id)).Append(DataPath).ToHashSet();
        foreach (var file in Directory.GetFiles(_folder).Where(f => !kept.Contains(f)))
            File.Delete(file);
    }

    private string EventsPath(Guid calendarId) => Path.Combine(_folder, $"events-{calendarId:N}.json");

    private static T? ReadFile<T>(string path) where T : class
    {
        if (!File.Exists(path))
            return null;
        try
        {
            // Does not stand in the way of a change that replaces the file at the same time.
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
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
