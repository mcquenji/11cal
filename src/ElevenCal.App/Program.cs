using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.Windows.AppLifecycle;
using Velopack;
using Windows.ApplicationModel.Activation;

namespace ElevenCal;

public static class Program
{
    /// <summary>Set when Windows starts the app at sign-in, so that no window opens.</summary>
    public const string BackgroundArgument = "--background";

    /// <summary>Set when a reminder was clicked.</summary>
    public const string CalendarArgument = "--calendar";

    [STAThread]
    public static void Main(string[] args)
    {
        // Has to come first: during an install, update or uninstall this handles the step and exits.
        VelopackApp.Build().OnBeforeUninstallFastCallback(_ => Uninstall.RemoveUserData()).Run();
        WinRT.ComWrappersSupport.InitializeComWrappers();

        var instance = AppInstance.FindOrRegisterForKey("11cal");
        if (!instance.IsCurrent)
        {
            // Starting the app again passes the reason on to the one that runs. The call must not block an STA thread.
            var activation = AppInstance.GetCurrent().GetActivatedEventArgs();
            Task.Run(() => instance.RedirectActivationToAsync(activation).AsTask()).Wait();
            return;
        }

        Application.Start(_ =>
        {
            var dispatcher = DispatcherQueue.GetForCurrentThread();
            SynchronizationContext.SetSynchronizationContext(new DispatcherQueueSynchronizationContext(dispatcher));
            var app = new App(args.FirstOrDefault());
            instance.Activated += (_, e) =>
            {
                // Holds the whole command line, starting with the path of the program.
                var command = (e.Data as ILaunchActivatedEventArgs)?.Arguments ?? "";
                var argument = new[] { CalendarArgument, BackgroundArgument }.FirstOrDefault(command.TrimEnd().EndsWith);
                dispatcher.TryEnqueue(() => app.Open(argument));
            };
        });
    }
}
