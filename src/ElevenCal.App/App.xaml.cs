using System.Text.RegularExpressions;
using ElevenCal.Core;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Windows.Networking.Connectivity;
using Windows.Win32;
using Windows.Win32.Foundation;

namespace ElevenCal;

public partial class App : Application
{
    private static readonly TimeSpan SyncInterval = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan FreshEnough = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan FirstReminderWait = TimeSpan.FromSeconds(30);

    private readonly string _arguments;
    private readonly DispatcherQueue _dispatcher = DispatcherQueue.GetForCurrentThread();
    private readonly CalendarStore _store;
    private readonly CalendarService _calendars;
    private readonly Updater _updater;
    private readonly ReminderSchedule _reminders;
    private DispatcherQueueTimer? _syncTimer;
    private DispatcherQueueTimer? _reminderTimer;
    private TaskbarClock? _clock;
    private FlyoutWindow? _flyout;
    private MainWindow? _window;
    private Task? _cacheLoaded;

    public App(string arguments)
    {
        InitializeComponent();
        if (Enum.TryParse<ApplicationTheme>(BackgroundTest, ignoreCase: true, out var theme) && !char.IsDigit(BackgroundTest![0]))
            RequestedTheme = theme;
        DispatcherShutdownMode = DispatcherShutdownMode.OnExplicitShutdown;
        _arguments = arguments;

        _store = new CalendarStore(DataFolder);
        _calendars = new CalendarService(_store, new CredentialStore(), TimeProvider.System);
        _updater = new Updater(Quit);
        _reminders = new ReminderSchedule(_calendars, _store, TimeProvider.System);
        if (IsBackgroundTest)
            return;
        ReminderToasts.Register();
        // Files would open with a development build from then on, or with none once it is deleted.
        if (!HasOwnData)
            FileAssociation.Register();
    }

    /// <summary>Set for automated tests on a PC in use: windows stay behind the others, and clock and notifications are left alone.</summary>
    public static bool IsBackgroundTest => BackgroundTest is { Length: > 0 };

    /// <summary>"light" or "dark" shows that theme, anything else the one of Windows.</summary>
    private static string? BackgroundTest { get; } = Environment.GetEnvironmentVariable("ELEVENCAL_BACKGROUND_TEST");

    /// <summary>Puts a window behind all others.</summary>
    internal static HWND Bottom => new(1);

    /// <summary>The override lets a development build run next to real accounts.</summary>
    public static bool HasOwnData => Environment.GetEnvironmentVariable("ELEVENCAL_DATA") is { Length: > 0 };

    public static string DataFolder => HasOwnData
        ? Environment.GetEnvironmentVariable("ELEVENCAL_DATA")!
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "11cal");

    protected override async void OnLaunched(LaunchActivatedEventArgs args)
    {
        AccentColors.Apply(Resources, _dispatcher);
        _cacheLoaded = _calendars.LoadCacheAsync();
        _flyout = NewFlyout();
        if (!IsBackgroundTest)
            _clock = new TaskbarClock(taskbar => _dispatcher.TryEnqueue(() => ToggleFlyout(taskbar)));
        Open(_arguments);

        _syncTimer = _dispatcher.CreateTimer();
        _syncTimer.Interval = SyncInterval;
        _syncTimer.Tick += (_, _) =>
        {
            _ = _calendars.SyncAsync();
            _ = UpdateAsync();
        };
        _syncTimer.Start();
        NetworkInformation.NetworkStatusChanged += _ => _dispatcher.TryEnqueue(RetryAfterFailure);

        await _cacheLoaded;
        var sync = _calendars.SyncAsync();
        // The cache may hold reminders that were dismissed elsewhere since, so prefer fresh data if it comes soon.
        await Task.WhenAny(sync, Task.Delay(FirstReminderWait));
        _reminderTimer = _dispatcher.CreateTimer();
        _reminderTimer.IsRepeating = false;
        _reminderTimer.Tick += (_, _) => ShowReminders();
        _calendars.Changed += ShowReminders;
        ShowReminders();
        await sync;
        await UpdateAsync();
    }

    private void ShowReminders()
    {
        foreach (var e in _reminders.TakeDue())
        {
            if (!IsBackgroundTest)
                ReminderToasts.Show(e, _calendars.Today);
        }

        _reminderTimer!.Interval = _reminders.UntilNext();
        _reminderTimer.Start();
    }

    private FlyoutWindow NewFlyout() => new(_calendars, _store, day => Window().ShowCalendar(day), () => Window().ShowSettings());

    /// <param name="arguments">The command line that the app was started with, or started again with while it runs.</param>
    public async void Open(string arguments)
    {
        // Only the first one counts, because what follows can be the name of a file or a link from anywhere.
        var option = Option().Match(arguments);
        if (option.Value == Program.OpenArgument)
        {
            var path = arguments[(option.Index + option.Length)..].Trim().Trim('"');
            // Whether an event is known already can only be told once the events are there.
            await _cacheLoaded!;
            Window().OpenFile(path);
        }
        else if (option.Value == Program.CalendarArgument)
        {
            // The event of a reminder can only be found once the events are there.
            await _cacheLoaded!;
            if (ReminderToasts.Find(arguments, _calendars) is { } e)
                Window().ShowCalendar(e);
            else if (!_flyout!.IsOpen)
                ToggleFlyout(PInvoke.FindWindow("Shell_TrayWnd", null));
        }
        else if (option.Value != Program.BackgroundArgument)
        {
            Window().ShowCalendar();
        }
    }

    [GeneratedRegex(@"(?<=\s)--(open|calendar|background)(?!\S)")]
    private static partial Regex Option();

    /// <summary>The calendar window, in front of the others.</summary>
    private MainWindow Window()
    {
        if (_window is null)
        {
            _window = new MainWindow(_calendars, _store, _updater, Quit);
            _window.Closed += (_, _) => _window = null;
        }

        _window.BringToFront();
        return _window;
    }

    private void ToggleFlyout(HWND taskbar)
    {
        // The month view marks the day it was created on, so a new day needs a new window.
        if (_flyout!.CreatedOn != _calendars.Today && !_flyout.IsOpen)
        {
            _flyout.Close();
            _flyout = NewFlyout();
        }

        _flyout.Toggle(taskbar);
        if (_flyout.IsOpen && (_calendars.LastSync is not { } last || DateTimeOffset.Now - last > FreshEnough))
            _ = _calendars.SyncAsync();
    }

    /// <summary>A downloaded update waits until nobody is looking at the app, which is the case almost all the time.</summary>
    private async Task UpdateAsync()
    {
        await _updater.CheckAsync();
        if (_updater.IsReady && _window is null && !_flyout!.IsOpen)
            _updater.Restart();
    }

    private void RetryAfterFailure()
    {
        var online = NetworkInformation.GetInternetConnectionProfile() is not null;
        if (online && _calendars.Accounts.Any(a => _calendars.ErrorOf(a) is not null))
            _ = _calendars.SyncAsync();
    }

    private void Quit()
    {
        _clock?.Dispose();
        Exit();
    }
}
