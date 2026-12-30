using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.Windows.AppLifecycle;
using Velopack;
using Windows.ApplicationModel.Activation;
using Windows.Win32;
using Windows.Win32.System.Recovery;

namespace ElevenCal;

public static class Program
{
    /// <summary>Set when Windows starts the app at sign-in, so that no window opens.</summary>
    public const string BackgroundArgument = "--background";

    /// <summary>Set when a reminder was clicked, followed by the link of its event.</summary>
    public const string CalendarArgument = "--calendar";

    /// <summary>Followed by the path of a calendar file, which Windows sets when one is opened with this app.</summary>
    public const string OpenArgument = "--open";

    [STAThread]
    public static void Main(string[] args)
    {
        // Has to come first: during an install, update or uninstall this handles the step and exits.
        VelopackApp.Build().OnBeforeUninstallFastCallback(_ => Uninstall.RemoveUserData()).Run();
        WinRT.ComWrappersSupport.InitializeComWrappers();

        // A development build with its own data runs next to the installed app instead of handing over to it.
        var instance = AppInstance.FindOrRegisterForKey(App.HasOwnData ? "11cal development" : "11cal");
        if (!instance.IsCurrent)
        {
            // Starting the app again passes the reason on to the one that runs. The call must not block an STA thread.
            var activation = AppInstance.GetCurrent().GetActivatedEventArgs();
            Task.Run(() => instance.RedirectActivationToAsync(activation).AsTask()).Wait();
            return;
        }

        // After a crash Windows starts the app again, or the clock would open the Windows calendar from then on. It only
        // does so for an app that ran for a minute, so a crash at start does not repeat forever. A development build
        // is left out, because it would come back without its environment and use the real accounts.
        if (!App.HasOwnData)
        {
            PInvoke.RegisterApplicationRestart(BackgroundArgument,
                REGISTER_APPLICATION_RESTART_FLAGS.RESTART_NO_PATCH | REGISTER_APPLICATION_RESTART_FLAGS.RESTART_NO_REBOOT);
        }

        Application.Start(_ =>
        {
            var dispatcher = DispatcherQueue.GetForCurrentThread();
            SynchronizationContext.SetSynchronizationContext(new DispatcherQueueSynchronizationContext(dispatcher));
            var app = new App(Environment.CommandLine);
            instance.Activated += (_, e) =>
            {
                // Holds the whole command line, starting with the path of the program.
                var command = (e.Data as ILaunchActivatedEventArgs)?.Arguments ?? "";
                dispatcher.TryEnqueue(() => app.Open(command));
            };
        });
    }
}
