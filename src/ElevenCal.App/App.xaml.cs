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

    private readonly string? _argument;
    private readonly DispatcherQueue _dispatcher = DispatcherQueue.GetForCurrentThread();
    private readonly CalendarStore _store;
    private readonly CalendarService _calendars;
    private readonly Updater _updater;
    private readonly ReminderSchedule _reminders;
    private DispatcherQueueTimer? _syncTimer;
    private DispatcherQueueTimer? _reminderTimer;
    private TaskbarClock? _clock;
    private FlyoutWindow? _flyout;
    private SettingsWindow? _settings;

    public App(string? argument)
    {
        InitializeComponent();
        DispatcherShutdownMode = DispatcherShutdownMode.OnExplicitShutdown;
        _argument = argument;

        _store = new CalendarStore(DataFolder);
        _calendars = new CalendarService(_store, new CredentialStore(), TimeProvider.System);
        _updater = new Updater(Quit);
        _reminders = new ReminderSchedule(_calendars, _store, TimeProvider.System);
        ReminderToasts.Register();
    }

    /// <summary>The override lets a development build run next to real accounts.</summary>
    public static string DataFolder => Environment.GetEnvironmentVariable("ELEVENCAL_DATA")
        ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "11cal");

    protected override async void OnLaunched(LaunchActivatedEventArgs args)
    {
        _flyout = new FlyoutWindow(_calendars, _store, ShowSettings);
        _clock = new TaskbarClock(taskbar => _dispatcher.TryEnqueue(() => ToggleFlyout(taskbar)));
        Open(_argument);

        _syncTimer = _dispatcher.CreateTimer();
        _syncTimer.Interval = SyncInterval;
        _syncTimer.Tick += (_, _) =>
        {
            _ = _calendars.SyncAsync();
            _ = UpdateAsync();
        };
        _syncTimer.Start();
        NetworkInformation.NetworkStatusChanged += _ => _dispatcher.TryEnqueue(RetryAfterFailure);

        await _calendars.LoadCacheAsync();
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
            ReminderToasts.Show(e, _calendars.Today);
        _reminderTimer!.Interval = _reminders.UntilNext();
        _reminderTimer.Start();
    }

    private void ShowCalendar()
    {
        if (!_flyout!.IsOpen)
            ToggleFlyout(PInvoke.FindWindow("Shell_TrayWnd", null));
    }

    /// <param name="argument">What the app was started with, or started again with while it runs.</param>
    public void Open(string? argument)
    {
        if (argument == Program.CalendarArgument)
            ShowCalendar();
        else if (argument != Program.BackgroundArgument)
            ShowSettings();
    }

    private void ShowSettings()
    {
        if (_settings is null)
        {
            _settings = new SettingsWindow(_calendars, _store, _updater, Quit);
            _settings.Closed += (_, _) => _settings = null;
        }

        _settings.BringToFront();
    }

    private void ToggleFlyout(HWND taskbar)
    {
        // The month view marks the day it was created on, so a new day needs a new window.
        if (_flyout!.CreatedOn != _calendars.Today && !_flyout.IsOpen)
        {
            _flyout.Close();
            _flyout = new FlyoutWindow(_calendars, _store, ShowSettings);
        }

        _flyout.Toggle(taskbar);
        if (_flyout.IsOpen && (_calendars.LastSync is not { } last || DateTimeOffset.Now - last > FreshEnough))
            _ = _calendars.SyncAsync();
    }

    /// <summary>A downloaded update waits until nobody is looking at the app, which is the case almost all the time.</summary>
    private async Task UpdateAsync()
    {
        await _updater.CheckAsync();
        if (_updater.IsReady && _settings is null && !_flyout!.IsOpen)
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
