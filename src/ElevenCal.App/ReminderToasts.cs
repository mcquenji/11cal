using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using ElevenCal.Core;
using Microsoft.Win32;
using Windows.Data.Xml.Dom;
using Windows.UI.Notifications;

namespace ElevenCal;

/// <summary>
/// Shows reminders as Windows notifications. Uses the API built into Windows, because the one of the Windows App SDK
/// depends on a package that this app does not install.
/// </summary>
internal static partial class ReminderToasts
{
    private const string AppId = "McQuenji.11cal";
    private const string AppPath = @"Software\Classes\AppUserModelId\" + AppId;
    private const string Protocol = "elevencal";
    private const string ProtocolPath = @"Software\Classes\" + Protocol;

    /// <summary>Points a click on the notification to its event. The same text comes back through the command line.</summary>
    private static string LinkTo(EventOccurrence e) =>
        $"{Protocol}:event/{e.CalendarId:N}/{e.Start:yyyyMMdd'T'HHmmss}/{Fingerprint(e)}";

    /// <summary>Finds the event of a link. The link could come from any website, so nothing but its exact form counts.</summary>
    public static EventOccurrence? Find(string link, CalendarService calendars)
    {
        if (EventLink().Match(link) is not { Success: true } match
            || !DateTime.TryParseExact(match.Groups[2].Value, "yyyyMMdd'T'HHmmss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var start))
            return null;
        var calendar = Guid.ParseExact(match.Groups[1].Value, "N");
        return calendars.EventsOn(DateOnly.FromDateTime(start))
            .FirstOrDefault(e => e.CalendarId == calendar && e.Start == start && Fingerprint(e) == match.Groups[3].Value);
    }

    private static string Fingerprint(EventOccurrence e) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(e.Uid + e.Title)))[..16];

    [GeneratedRegex("elevencal:event/([0-9a-f]{32})/([0-9]{8}T[0-9]{6})/([0-9a-f]{16})(?![0-9a-f])")]
    private static partial Regex EventLink();

    public static void Register()
    {
        // Gives the notifications their name and icon, and the app its entry in the notification settings.
        using (var key = Registry.CurrentUser.CreateSubKey(AppPath))
        {
            key.SetValue("DisplayName", "11cal");
            key.SetValue("IconUri", Path.Combine(AppContext.BaseDirectory, "Assets", "App.png"));
        }

        // A click goes through a link, because Windows does not report clicks on a snoozed notification, or on one from
        // before a restart, to the running app. See Find for what the app does with the link.
        using (var key = Registry.CurrentUser.CreateSubKey(ProtocolPath))
        {
            key.SetValue("", "11cal");
            key.SetValue("URL Protocol", "");
            using var command = key.CreateSubKey(@"shell\open\command");
            command.SetValue("", $"\"{Environment.ProcessPath}\" {Program.CalendarArgument} \"%1\"");
        }
    }

    public static void Unregister()
    {
        try
        {
            ToastNotificationManager.History.Clear(AppId);
        }
        catch (COMException)
        {
            // Windows does not know the app, because it never showed a notification.
        }

        Registry.CurrentUser.DeleteSubKeyTree(AppPath, throwOnMissingSubKey: false);
        Registry.CurrentUser.DeleteSubKeyTree(ProtocolPath, throwOnMissingSubKey: false);
    }

    public static void Show(EventOccurrence e, DateOnly today)
    {
        var content = new XmlDocument();
        content.LoadXml(Content(e, today).ToString(SaveOptions.DisableFormatting));
        // Once the event is over, the notification centre has no use for it.
        var end = new DateTimeOffset(e.End);
        var soonest = DateTimeOffset.Now.AddHours(1);
        var toast = new ToastNotification(content) { ExpirationTime = end > soonest ? end : soonest };
        try
        {
            ToastNotificationManager.CreateToastNotifier(AppId).Show(toast);
        }
        catch (COMException)
        {
            // The notification service of Windows is turned off. The calendar has to keep working.
        }
    }

    private static XElement Content(EventOccurrence e, DateOnly today)
    {
        var culture = CultureInfo.CurrentCulture;
        var when = $"{AgendaText.Heading(e.FirstDay, today, culture)}, {AgendaText.When(e, e.FirstDay, culture)}";

        // Windows words and carries out the buttons without content.
        var actions = new XElement("actions",
            new XElement("input", new XAttribute("id", "snooze"), new XAttribute("type", "selection"), new XAttribute("defaultInput", "5"),
                Snooze(5, "5 minutes"), Snooze(10, "10 minutes"), Snooze(15, "15 minutes"), Snooze(60, "1 hour"), Snooze(1440, "1 day")),
            new XElement("action", new XAttribute("activationType", "system"), new XAttribute("arguments", "snooze"),
                new XAttribute("hint-inputId", "snooze"), new XAttribute("content", "")),
            new XElement("action", new XAttribute("activationType", "system"), new XAttribute("arguments", "dismiss"),
                new XAttribute("content", "")));
        if (e.IsMeeting)
        {
            actions.Add(new XElement("action", new XAttribute("activationType", "protocol"),
                new XAttribute("arguments", LinkLauncher.AddressOf(e)!.OriginalString), new XAttribute("content", "Join")));
        }

        return new XElement("toast", new XAttribute("scenario", "reminder"), 
            new XAttribute("activationType", "protocol"), new XAttribute("launch", LinkTo(e)),
            new XElement("visual", new XElement("binding", new XAttribute("template", "ToastGeneric"),
                new XElement("text", e.Title), new XElement("text", when),
                e.Place is { } place ? new XElement("text", place) : null)),
            actions,
            new XElement("audio", new XAttribute("src", "ms-winsoundevent:Notification.Reminder")));

        static XElement Snooze(int minutes, string text) =>
            new("selection", new XAttribute("id", minutes), new XAttribute("content", text));
    }
}
