using ElevenCal.Core;

namespace ElevenCal;

internal static class Uninstall
{
    /// <summary>
    /// Leaves no passwords, downloaded events or entries in Windows behind. Calendars that exist only on this PC stay.
    /// Runs without any window.
    /// </summary>
    public static void RemoveUserData()
    {
        StartupSetting.IsEnabled = false;
        ReminderToasts.Unregister();
        FileAssociation.Unregister();
        if (!Directory.Exists(App.DataFolder))
            return;

        var secrets = new CredentialStore();
        var store = new CalendarStore(App.DataFolder);
        foreach (var account in store.Data.Accounts)
            secrets.Delete(account.Id);
        store.DeleteDownloads();
    }
}
