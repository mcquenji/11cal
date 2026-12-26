using ElevenCal.Core;

namespace ElevenCal;

internal static class Uninstall
{
    /// <summary>Leaves no passwords, events or autostart entry behind. Runs without any window.</summary>
    public static void RemoveUserData()
    {
        StartupSetting.IsEnabled = false;
        ReminderToasts.Unregister();
        if (!Directory.Exists(App.DataFolder))
            return;

        var secrets = new CredentialStore();
        foreach (var account in new CalendarStore(App.DataFolder).Data.Accounts)
            secrets.Delete(account.Id);
        Directory.Delete(App.DataFolder, recursive: true);
    }
}
