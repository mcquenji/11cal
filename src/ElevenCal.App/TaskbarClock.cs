using System.Drawing;
using System.Runtime.InteropServices;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.Accessibility;
using Windows.Win32.UI.WindowsAndMessaging;

namespace ElevenCal;

/// <summary>
/// Takes over left clicks on the taskbar clock. Windows has no supported way to replace its calendar, so a mouse hook
/// catches the click before the taskbar sees it. Everything else on the taskbar keeps working, and once the hook is
/// gone the clock opens the Windows calendar again.
/// </summary>
internal sealed unsafe class TaskbarClock : IDisposable
{
    /// <summary>Windows silently drops a hook that once answered too slowly, for example after sleep.</summary>
    private const uint RenewHookEveryMs = 60_000;

    private const long HoverRefreshMs = 500;

    private readonly Action<HWND> _clicked;
    private readonly HOOKPROC _hookProc;
    private readonly Thread _thread;
    private readonly ManualResetEventSlim _started = new();
    private uint _threadId;

    private volatile Clock[] _clocks = [];
    private Clock? _pressed;
    private long _lastRefresh;
    private int _refreshing;

    /// <param name="clicked">Called on a background thread with the taskbar whose clock was clicked.</param>
    public TaskbarClock(Action<HWND> clicked)
    {
        _clicked = clicked;
        _hookProc = OnMouse;
        // A thread of its own, because a busy UI thread would make the whole mouse pointer stutter.
        _thread = new Thread(Run) { IsBackground = true, Name = "Taskbar clock", Priority = ThreadPriority.AboveNormal };
        _thread.Start();
        _started.Wait();
    }

    public void Dispose()
    {
        PInvoke.PostThreadMessage(_threadId, PInvoke.WM_QUIT, 0, 0);
        _thread.Join();
    }

    private void Run()
    {
        _threadId = PInvoke.GetCurrentThreadId();
        var hook = Hook();
        PInvoke.SetTimer(default, 0, RenewHookEveryMs, null);
        _started.Set();
        RefreshSoon();

        while (PInvoke.GetMessage(out var message, default, 0, 0).Value > 0)
        {
            if (message.message == PInvoke.WM_TIMER)
            {
                PInvoke.UnhookWindowsHookEx(hook);
                hook = Hook();
                RefreshSoon();
            }

            PInvoke.DispatchMessage(message);
        }

        PInvoke.UnhookWindowsHookEx(hook);

        HHOOK Hook() => PInvoke.SetWindowsHookEx(WINDOWS_HOOK_ID.WH_MOUSE_LL, _hookProc, default, 0);
    }

    private LRESULT OnMouse(int code, WPARAM message, LPARAM data)
    {
        if (code >= 0)
        {
            var point = ((MSLLHOOKSTRUCT*)data.Value)->pt;
            switch ((uint)message.Value)
            {
                case PInvoke.WM_MOUSEMOVE:
                    // The clock moves when its text changes width, so look again while the pointer is near it.
                    if (Environment.TickCount64 - _lastRefresh > HoverRefreshMs && _clocks.Any(c => Contains(c.TaskbarArea, point)))
                        RefreshSoon();
                    break;

                case PInvoke.WM_LBUTTONDOWN when ClockAt(point) is { } clock:
                    _pressed = clock;
                    return new LRESULT(1);

                case PInvoke.WM_LBUTTONUP when _pressed is { } pressed:
                    _pressed = null;
                    if (ClockAt(point)?.Taskbar == pressed.Taskbar)
                        _clicked(pressed.Taskbar);
                    return new LRESULT(1);
            }
        }

        return PInvoke.CallNextHookEx(default, code, message, data);
    }

    private Clock? ClockAt(Point point)
    {
        foreach (var clock in _clocks)
        {
            // Something else, such as a full-screen window, may lie on top of the taskbar.
            if (Contains(clock.Area, point)
                && PInvoke.GetAncestor(PInvoke.WindowFromPoint(point), GET_ANCESTOR_FLAGS.GA_ROOT) == clock.Taskbar)
                return clock;
        }

        return null;
    }

    private void RefreshSoon()
    {
        _lastRefresh = Environment.TickCount64;
        if (Interlocked.Exchange(ref _refreshing, 1) == 1)
            return;
        Task.Run(() =>
        {
            try
            {
                _clocks = FindClocks();
            }
            catch (COMException)
            {
                // Explorer is restarting. The next refresh finds the new taskbar.
            }
            finally
            {
                Volatile.Write(ref _refreshing, 0);
            }
        });
    }

    private static Clock[] FindClocks()
    {
        var taskbars = new List<HWND>();
        if (PInvoke.FindWindow("Shell_TrayWnd", null) is { IsNull: false } main)
            taskbars.Add(main);
        for (var next = default(HWND); (next = PInvoke.FindWindowEx(default, next, "Shell_SecondaryTrayWnd", null)) != default;)
            taskbars.Add(next);

        var automation = (IUIAutomation)new CUIAutomation();
        var isClockText = automation.CreateOrCondition(HasId("TimeInnerTextBlock"), HasId("DateInnerTextBlock"));
        // The clock's text is only part of the raw tree, not of the default one.
        var rawTree = automation.CreateCacheRequest();
        rawTree.TreeFilter = automation.RawViewCondition;

        var clocks = new List<Clock>();
        foreach (var taskbar in taskbars)
        {
            var text = automation.ElementFromHandle(taskbar)?.FindFirstBuildCache(TreeScope.TreeScope_Descendants, isClockText, rawTree);
            if (text is null || automation.RawViewWalker.GetParentElement(text) is not { } button)
                continue;
            PInvoke.GetWindowRect(taskbar, out var bounds);
            var area = button.CurrentBoundingRectangle;
            clocks.Add(new Clock(taskbar, new Point(area.left - bounds.left, area.top - bounds.top), area.Size));
        }

        return [.. clocks];

        IUIAutomationCondition HasId(string id) =>
            automation.CreatePropertyCondition(UIA_PROPERTY_ID.UIA_AutomationIdPropertyId, id);
    }

    private static bool Contains(RECT area, Point point) =>
        point.X >= area.left && point.X < area.right && point.Y >= area.top && point.Y < area.bottom;

    /// <summary>Stored relative to the taskbar, so it stays right while an auto-hiding taskbar slides in.</summary>
    private sealed record Clock(HWND Taskbar, Point Offset, Size Size)
    {
        public RECT TaskbarArea => PInvoke.GetWindowRect(Taskbar, out var area) ? area : default;

        public RECT Area
        {
            get
            {
                var taskbar = TaskbarArea;
                return new RECT(new Point(taskbar.left + Offset.X, taskbar.top + Offset.Y), Size);
            }
        }
    }
}
