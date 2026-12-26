using System.Drawing;
using System.Globalization;
using System.Runtime.InteropServices;
using ElevenCal.Core;
using DispatcherQueueTimer = Microsoft.UI.Dispatching.DispatcherQueueTimer;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.Win32;
using Windows.System;
using Windows.UI.ViewManagement;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Graphics.Gdi;
using Windows.Win32.UI.HiDpi;
using Windows.Win32.UI.Input.KeyboardAndMouse;
using Windows.Win32.UI.Shell;
using Windows.Win32.UI.WindowsAndMessaging;

namespace ElevenCal;

/// <summary>The panel that opens above the taskbar clock: month on top, agenda below.</summary>
public sealed partial class FlyoutWindow : Window
{
    // Sizes of the Windows calendar flyout, in effective pixels.
    private const int PanelWidth = 336;
    private const int ScreenMargin = 12;
    private const int AgendaHeight = 380;

    /// <summary>How many days the agenda looks ahead from the selected one.</summary>
    private const int DaysAhead = 30;

    private static readonly TimeSpan OpenTime = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan CloseTime = TimeSpan.FromMilliseconds(150);

    private readonly CalendarService _calendars;
    private readonly CalendarStore _store;
    private readonly Action _showSettings;
    private readonly HWND _window;
    private readonly SUBCLASSPROC _windowProc;
    private readonly FlyoutBackdrop _backdrop = new();
    private readonly UISettings _uiSettings = new();
    private readonly DispatcherQueueTimer _minuteTimer;
    private readonly Dictionary<CalendarViewDayItem, DateOnly> _dayItems = [];

    private HWND _taskbar;
    private Slide? _slide;
    private DateOnly _selected;
    private List<object> _shown = [];

    internal FlyoutWindow(CalendarService calendars, CalendarStore store, Action showSettings)
    {
        _calendars = calendars;
        _store = store;
        _showSettings = showSettings;
        CreatedOn = _selected = calendars.Today;
        InitializeComponent();

        _window = new HWND(WinRT.Interop.WindowNative.GetWindowHandle(this));
        _windowProc = OnWindowMessage;
        PInvoke.SetWindowSubclass(_window, _windowProc, 0, 0);

        var presenter = OverlappedPresenter.Create();
        presenter.IsResizable = false;
        presenter.IsMinimizable = false;
        presenter.IsMaximizable = false;
        presenter.IsAlwaysOnTop = true;
        presenter.SetBorderAndTitleBar(true, false);
        AppWindow.SetPresenter(presenter);
        AppWindow.IsShownInSwitchers = false;
        SystemBackdrop = _backdrop;

        var culture = CultureInfo.CurrentCulture;
        Month.Language = culture.Name;
        Month.FirstDayOfWeek = (Windows.Globalization.DayOfWeek)(int)culture.DateTimeFormat.FirstDayOfWeek;
        TodayButton.Content = AgendaText.LongDay(CreatedOn, culture);

        Activated += (_, e) =>
        {
            if (e.WindowActivationState == WindowActivationState.Deactivated)
                Hide();
        };
        var escape = new KeyboardAccelerator { Key = VirtualKey.Escape };
        escape.Invoked += (_, e) =>
        {
            e.Handled = true;
            Hide();
        };
        Root.KeyboardAccelerators.Add(escape);
        Root.KeyboardAcceleratorPlacementMode = KeyboardAcceleratorPlacementMode.Hidden;

        _minuteTimer = DispatcherQueue.CreateTimer();
        _minuteTimer.Interval = TimeSpan.FromSeconds(20);
        _minuteTimer.Tick += (_, _) => Refresh();
        _calendars.Changed += Refresh;
        Closed += (_, _) => _calendars.Changed -= Refresh;

        ApplyCollapsed();
        Refresh();
    }

    public DateOnly CreatedOn { get; }

    public bool IsOpen { get; private set; }

    internal void Toggle(HWND taskbar)
    {
        if (IsOpen)
            Hide();
        else
            Show(taskbar);
    }

    private void Show(HWND taskbar)
    {
        IsOpen = true;
        _taskbar = taskbar;
        ApplySystemTheme();
        ShowToday();
        _minuteTimer.Start();

        var (target, hiddenY) = Place();
        var from = _slide?.CurrentY ?? hiddenY;
        MoveTo(target, from);
        AppWindow.Show(activateWindow: false);
        // Crossing to a screen with another scale makes WinUI resize the window, so set the size once more.
        MoveTo(target, from);
        TakeFocus();
        StartSlide(from, target.Y, OpenTime, t => 1 - Math.Pow(1 - t, 5), null);
    }

    private void Hide()
    {
        if (!IsOpen)
            return;
        IsOpen = false;
        _minuteTimer.Stop();
        var (target, hiddenY) = Place();
        StartSlide(_slide?.CurrentY ?? target.Y, hiddenY, CloseTime, t => t * t, AppWindow.Hide);
    }

    /// <summary>Where the open flyout belongs, and how far down it has to go to be out of sight.</summary>
    private (Rectangle Target, int HiddenY) Place()
    {
        var monitor = PInvoke.MonitorFromWindow(_taskbar, MONITOR_FROM_FLAGS.MONITOR_DEFAULTTONEAREST);
        var info = new MONITORINFO { cbSize = (uint)Marshal.SizeOf<MONITORINFO>() };
        PInvoke.GetMonitorInfo(monitor, ref info);
        PInvoke.GetDpiForMonitor(monitor, MONITOR_DPI_TYPE.MDT_EFFECTIVE_DPI, out var dpi, out _);
        PInvoke.GetWindowRect(_taskbar, out var taskbar);
        int Scale(double value) => (int)Math.Round(value * dpi / 96);

        // An auto-hiding taskbar is not taken out of the work area.
        var bottom = Math.Min(info.rcWork.bottom, Math.Max(taskbar.top, info.rcMonitor.top + Scale(400))) - Scale(ScreenMargin);
        var top = info.rcWork.top + Scale(ScreenMargin);
        var month = _store.Data.IsMonthCollapsed ? 0 : MonthPanel.Height;
        var height = Math.Min(Scale(49 + month + AgendaHeight + 49), bottom - top);
        var target = new Rectangle(info.rcWork.right - Scale(ScreenMargin + PanelWidth), bottom - height, Scale(PanelWidth), height);

        var below = new Point(target.X + (target.Width / 2), info.rcMonitor.bottom + 1);
        var screenBelow = PInvoke.MonitorFromPoint(below, MONITOR_FROM_FLAGS.MONITOR_DEFAULTTONULL) != default;
        // Sliding out of the bottom edge would cross the screen below, so just appear there.
        var hiddenY = screenBelow || !_uiSettings.AnimationsEnabled ? target.Y : info.rcMonitor.bottom;
        return (target, hiddenY);
    }

    private void MoveTo(Rectangle target, int y) => PInvoke.SetWindowPos(
        _window, _taskbar, target.X, y, target.Width, target.Height, SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE);

    private void StartSlide(int from, int to, TimeSpan duration, Func<double, double> ease, Action? done)
    {
        _slide?.Stop();
        if (from == to)
        {
            _slide = null;
            done?.Invoke();
            return;
        }

        _slide = new Slide(from, to, duration, ease,
            y => PInvoke.SetWindowPos(_window, default, AppWindow.Position.X, y, 0, 0,
                SET_WINDOW_POS_FLAGS.SWP_NOSIZE | SET_WINDOW_POS_FLAGS.SWP_NOZORDER | SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE),
            () =>
            {
                _slide = null;
                done?.Invoke();
            });
    }

    private void TakeFocus()
    {
        // Windows only lets the process that received the last input take the focus. The click on the clock went to
        // the taskbar's process, so send an empty mouse input of our own first.
        PInvoke.SendInput([new INPUT { type = INPUT_TYPE.INPUT_MOUSE }], Marshal.SizeOf<INPUT>());
        PInvoke.SetForegroundWindow(_window);
        Month.Focus(FocusState.Programmatic);
    }

    private LRESULT OnWindowMessage(HWND window, uint message, WPARAM wParam, LPARAM lParam, nuint id, nuint data)
    {
        // Always stay right behind the taskbar, so the flyout slides out from under it like the Windows ones.
        if (message == PInvoke.WM_WINDOWPOSCHANGING && !_taskbar.IsNull)
        {
            unsafe
            {
                ((WINDOWPOS*)lParam.Value)->hwndInsertAfter = _taskbar;
            }
        }

        return PInvoke.DefSubclassProc(window, message, wParam, lParam);
    }

    /// <summary>The taskbar and its flyouts follow the Windows mode, which can differ from the app mode.</summary>
    private void ApplySystemTheme()
    {
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
        Root.RequestedTheme = key?.GetValue("SystemUsesLightTheme") is 1 ? ElementTheme.Light : ElementTheme.Dark;
        _backdrop.Theme = Root.RequestedTheme;
    }

    private void Refresh()
    {
        RefreshStatus();
        foreach (var (item, day) in _dayItems)
            MarkDay(item, day);

        var hasAccounts = _calendars.Accounts.Count > 0;
        WelcomePanel.Visibility = hasAccounts ? Visibility.Collapsed : Visibility.Visible;
        AgendaList.Visibility = hasAccounts ? Visibility.Visible : Visibility.Collapsed;

        var days = BuildAgenda();
        // Replacing the list loses the scroll position and open details, so only do it for a visible change.
        var keys = days.SelectMany(d => d.Select(i => i.Key).Prepend(d.Heading + d.Note)).ToList();
        if (keys.SequenceEqual(_shown))
            return;
        _shown = keys;
        AgendaSource.Source = days;
    }

    private List<AgendaDay> BuildAgenda()
    {
        var culture = CultureInfo.CurrentCulture;
        var today = _calendars.Today;
        var now = DateTime.Now;
        var days = new List<AgendaDay>();
        for (var offset = 0; offset <= DaysAhead; offset++)
        {
            var day = _selected.AddDays(offset);
            // A running event is listed on the selected day and on the day it starts, not on every day in between.
            var events = _calendars.EventsOn(day).Where(e => offset == 0 || e.FirstDay == day).ToList();
            if (offset > 0 && events.Count == 0)
                continue;

            var note = events.Count > 0 ? ""
                : day < _calendars.RangeStart || day > _calendars.RangeEnd ? $"Only events from {_calendars.RangeStart:d} to {_calendars.RangeEnd:d} are synced."
                : "No events";
            days.Add(new AgendaDay(
                AgendaText.Heading(day, today, culture), note,
                events.Select(e => new AgendaItem(e, day, _calendars.FindCalendar(e.CalendarId), now))));
        }

        return days;
    }

    private void RefreshStatus()
    {
        var failed = _calendars.Accounts.Where(a => _calendars.ErrorOf(a) is not null).ToList();
        StatusText.Text = _calendars.Accounts.Count == 0 ? ""
            : _calendars.IsSyncing ? "Syncing…"
            : failed.Count > 0 ? $"Could not sync {string.Join(", ", failed.Select(a => a.Name))}"
            : _calendars.LastSync is { } last ? $"Synced at {last:t}"
            : "";
        ToolTipService.SetToolTip(StatusText, failed.Count > 0 ? string.Join("\n", failed.Select(_calendars.ErrorOf)) : null);
        SyncButton.IsEnabled = !_calendars.IsSyncing && _calendars.Accounts.Count > 0;
    }

    private void OnDayItemChanging(CalendarView sender, CalendarViewDayItemChangingEventArgs args)
    {
        if (args.InRecycleQueue)
        {
            _dayItems.Remove(args.Item);
            return;
        }

        var day = DateOnly.FromDateTime(args.Item.Date.LocalDateTime);
        _dayItems[args.Item] = day;
        MarkDay(args.Item, day);
    }

    /// <summary>Marks a day with the colours of the calendars that have something on it.</summary>
    private void MarkDay(CalendarViewDayItem item, DateOnly day)
    {
        var colors = _calendars.EventsOn(day)
            .Select(e => _calendars.FindCalendar(e.CalendarId)?.Color)
            .OfType<string>()
            .Distinct()
            .Take(3)
            .ToList();
        if (item.DataContext is List<SolidColorBrush> shown && shown.Select(b => b.Color).SequenceEqual(colors.Select(Colors.Parse)))
            return;
        item.DataContext = colors.Select(c => new SolidColorBrush(Colors.Parse(c))).ToList();
    }

    /// <summary>Today is highlighted anyway, so it needs no selection ring on top.</summary>
    private void ShowToday()
    {
        _selected = _calendars.Today;
        Month.SelectedDates.Clear();
        Month.DisplayMode = CalendarViewDisplayMode.Month;
        Month.SetDisplayDate(new DateTimeOffset(_selected.ToDateTime(new TimeOnly(12, 0))));
        Refresh();
        if (AgendaList.Items.Count > 0)
            AgendaList.ScrollIntoView(AgendaList.Items[0]);
    }

    private void OnSelectedDatesChanged(CalendarView sender, CalendarViewSelectedDatesChangedEventArgs args)
    {
        // Clicking the selected day again would clear the selection. The agenda then stays where it is.
        if (args.AddedDates.Count == 0)
            return;
        _selected = DateOnly.FromDateTime(args.AddedDates[0].LocalDateTime);
        Refresh();
    }

    private void OnTodayClick(object sender, RoutedEventArgs e) => ShowToday();

    private void OnCollapseClick(object sender, RoutedEventArgs e)
    {
        _store.Data.IsMonthCollapsed = !_store.Data.IsMonthCollapsed;
        _store.Save();
        ApplyCollapsed();
        var (target, _) = Place();
        MoveTo(target, target.Y);
    }

    private void ApplyCollapsed()
    {
        var collapsed = _store.Data.IsMonthCollapsed;
        MonthPanel.Visibility = collapsed ? Visibility.Collapsed : Visibility.Visible;
        CollapseIcon.Glyph = collapsed ? "" : "";
        var label = collapsed ? "Show month" : "Hide month";
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(CollapseButton, label);
        ToolTipService.SetToolTip(CollapseButton, label);
    }

    private void OnEventClick(object sender, ItemClickEventArgs e) => ((AgendaItem)e.ClickedItem).ToggleDetails();

    private async void OnOpenLink(object sender, RoutedEventArgs e)
    {
        if (((Button)sender).Tag is Uri link)
            await Launcher.LaunchUriAsync(link);
    }

    private void OnSyncClick(object sender, RoutedEventArgs e) => _ = _calendars.SyncAsync();

    private void OnSettingsClick(object sender, RoutedEventArgs e)
    {
        Hide();
        _showSettings();
    }

    /// <summary>Moves the window a little with every frame. Acrylic belongs to the window, so XAML cannot animate it.</summary>
    private sealed class Slide
    {
        private readonly int _from;
        private readonly int _to;
        private readonly TimeSpan _duration;
        private readonly Func<double, double> _ease;
        private readonly Action<int> _move;
        private readonly Action _done;
        private long? _start;

        public Slide(int from, int to, TimeSpan duration, Func<double, double> ease, Action<int> move, Action done)
        {
            (_from, _to, _duration, _ease, _move, _done) = (from, to, duration, ease, move, done);
            CurrentY = from;
            CompositionTarget.Rendering += OnFrame;
        }

        public int CurrentY { get; private set; }

        public void Stop() => CompositionTarget.Rendering -= OnFrame;

        private void OnFrame(object? sender, object e)
        {
            // Count from the first frame, because the very first one can take a while.
            _start ??= Environment.TickCount64;
            var progress = Math.Min(1, (Environment.TickCount64 - _start.Value) / _duration.TotalMilliseconds);
            CurrentY = _from + (int)Math.Round((_to - _from) * _ease(progress));
            _move(CurrentY);
            if (progress < 1)
                return;
            Stop();
            _done();
        }
    }
}
