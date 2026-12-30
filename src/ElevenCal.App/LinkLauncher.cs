using ElevenCal.Core;
using Microsoft.Win32;
using Windows.System;

namespace ElevenCal;

/// <summary>Opens the link of an event. Meetings start in the app of their service when it is installed.</summary>
internal static class LinkLauncher
{
    public static async void Open(EventOccurrence e)
    {
        if (AddressOf(e) is { } address)
            await Launcher.LaunchUriAsync(address);
    }

    public static Uri? AddressOf(EventOccurrence e) =>
        e is { IsMeeting: true, Link: { } link } && MeetingLinks.ToAppLink(link) is { } app && IsInstalled(app.Scheme) ? app : e.Link;

    private static bool IsInstalled(string scheme)
    {
        using var command = Registry.ClassesRoot.OpenSubKey(scheme + @"\shell\open\command");
        return command?.GetValue("") is string { Length: > 0 };
    }
}
