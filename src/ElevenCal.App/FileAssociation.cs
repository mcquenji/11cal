using Microsoft.Win32;
using Windows.Win32;
using Windows.Win32.UI.Shell;

namespace ElevenCal;

/// <summary>Offers this app for .ics files. Which app opens them is up to the person, Windows lets no app decide that.</summary>
internal static class FileAssociation
{
    /// <summary>The settings page of Windows where it can be chosen.</summary>
    public static readonly Uri Settings = new("ms-settings:defaultapps?registeredAppUser=11cal");

    private const string Extension = ".ics";
    private const string TypeId = "McQuenji.11cal.ics";
    private const string TypePath = @"Software\Classes\" + TypeId;
    private const string OpenWithPath = @"Software\Classes\" + Extension + @"\OpenWithProgids";
    private const string AppPath = @"Software\McQuenji\11cal";
    private const string CapabilitiesPath = AppPath + @"\Capabilities";
    private const string AppsPath = @"Software\RegisteredApplications";

    public static void Register()
    {
        var command = $"\"{Environment.ProcessPath}\" {Program.OpenArgument} \"%1\"";
        using var type = Registry.CurrentUser.CreateSubKey(TypePath);
        using var open = type.CreateSubKey(@"shell\open\command");
        if (open.GetValue("") as string == command)
            return;

        type.SetValue("", "Calendar file");
        using (var icon = type.CreateSubKey("DefaultIcon"))
            icon.SetValue("", $"\"{Environment.ProcessPath}\",0");
        using (var openWith = Registry.CurrentUser.CreateSubKey(OpenWithPath))
            openWith.SetValue(TypeId, "");
        using (var capabilities = Registry.CurrentUser.CreateSubKey(CapabilitiesPath))
        {
            capabilities.SetValue("ApplicationName", "11cal");
            capabilities.SetValue("ApplicationDescription", "Calendar for the taskbar");
            using var types = capabilities.CreateSubKey("FileAssociations");
            types.SetValue(Extension, TypeId);
        }

        using (var apps = Registry.CurrentUser.CreateSubKey(AppsPath))
            apps.SetValue("11cal", CapabilitiesPath);
        // Comes last, because it tells the next start that everything is there.
        open.SetValue("", command);
        TellWindows();
    }

    public static void Unregister()
    {
        using (var apps = Registry.CurrentUser.OpenSubKey(AppsPath, writable: true))
            apps?.DeleteValue("11cal", throwOnMissingValue: false);
        using (var openWith = Registry.CurrentUser.OpenSubKey(OpenWithPath, writable: true))
            openWith?.DeleteValue(TypeId, throwOnMissingValue: false);
        Registry.CurrentUser.DeleteSubKeyTree(TypePath, throwOnMissingSubKey: false);
        Registry.CurrentUser.DeleteSubKeyTree(AppPath, throwOnMissingSubKey: false);
        TellWindows();
    }

    private static unsafe void TellWindows() => PInvoke.SHChangeNotify(SHCNE_ID.SHCNE_ASSOCCHANGED, SHCNF_FLAGS.SHCNF_IDLIST, null, null);
}
