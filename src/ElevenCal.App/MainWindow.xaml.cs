using System.Runtime.InteropServices;
using ElevenCal.Core;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics;
using Windows.Storage;
using Windows.System;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.WindowsAndMessaging;

namespace ElevenCal;

/// <summary>The window with the full calendar, and the settings on a page of their own.</summary>
public sealed partial class MainWindow : Window
{
    private const int DefaultWidth = 1180;
    private const int DefaultHeight = 780;
    private const int MinWidth = 460;
    private const int MinHeight = 480;

    private readonly CalendarStore _store;
    private readonly CalendarPage _calendar;
    private readonly SettingsPage _settings;

    internal MainWindow(CalendarService calendars, CalendarStore store, Updater updater, Action quit)
    {
        _store = store;
        InitializeComponent();
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        AppWindow.SetIcon("Assets/App.ico");
        AppWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Tall;
        AppWindow.TitleBar.PreferredTheme = TitleBarTheme.UseDefaultAppMode;

        _calendar = new CalendarPage(calendars, store, ShowSettings);
        _calendar.SearchLeft += () => SearchBox.Text = "";
        _settings = new SettingsPage(calendars, store, updater, quit) { Visibility = Visibility.Collapsed };
        Pages.Children.Add(_calendar);
        Pages.Children.Add(_settings);

        AddShortcuts();
        AcceptFiles();
        Place();
        Root.SizeChanged += (_, e) => SearchBox.Width = Math.Clamp(e.NewSize.Width * 0.34, 160, 420);
        AppWindow.Closing += (_, _) => RememberPlace();
        Closed += (_, _) =>
        {
            _calendar.Close();
            _settings.Close();
        };
    }

    private HWND Handle => new(WinRT.Interop.WindowNative.GetWindowHandle(this));

    public void BringToFront()
    {
        if (App.IsBackgroundTest)
        {
            AppWindow.Show(activateWindow: false);
            PInvoke.SetWindowPos(Handle, App.Bottom, 0, 0, 0, 0,
                SET_WINDOW_POS_FLAGS.SWP_NOMOVE | SET_WINDOW_POS_FLAGS.SWP_NOSIZE | SET_WINDOW_POS_FLAGS.SWP_NOACTIVATE);
            return;
        }

        if (AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized } presenter)
            presenter.Restore();
        Activate();
        PInvoke.SetForegroundWindow(Handle);
    }

    public void ShowCalendar() => ShowPage(settings: false);

    public void ShowCalendar(DateOnly day)
    {
        ShowPage(settings: false);
        _calendar.GoTo(day);
    }

    public void ShowCalendar(EventOccurrence e)
    {
        ShowPage(settings: false);
        _calendar.ShowEvent(e);
    }

    public void ShowSettings() => ShowPage(settings: true);

    /// <summary>Asks which events of a file to add.</summary>
    public void OpenFile(string path)
    {
        ShowPage(settings: false);
        _ = _calendar.OpenFileAsync(path);
    }

    private void ShowPage(bool settings)
    {
        _settings.Visibility = settings ? Visibility.Visible : Visibility.Collapsed;
        _calendar.Visibility = settings ? Visibility.Collapsed : Visibility.Visible;
        SearchBox.Visibility = _calendar.Visibility;
        AppTitleBar.IsBackButtonVisible = settings;
        AppTitleBar.IsPaneToggleButtonVisible = !settings;
        // Otherwise the focus stays on the page that is gone, and shortcuts go nowhere.
        FocusPage();
    }

    private void FocusPage() => (_settings.Visibility == Visibility.Visible ? (Control)_settings : _calendar).Focus(FocusState.Programmatic);

    private bool GoBack()
    {
        if (_settings.Visibility == Visibility.Collapsed)
            return _calendar.GoBack();
        ShowPage(settings: false);
        return true;
    }

    private void AddShortcuts()
    {
        var isCalendar = () => _calendar.Visibility == Visibility.Visible;
        // In the search field these keys move the cursor.
        var isTurning = () => isCalendar() && FocusManager.GetFocusedElement(Root.XamlRoot) is not TextBox;

        Add(VirtualKey.Left, VirtualKeyModifiers.Menu, GoBack);
        Add(VirtualKey.GoBack, VirtualKeyModifiers.None, GoBack);
        Add(VirtualKey.Right, VirtualKeyModifiers.Menu, () => isCalendar() && _calendar.GoForward());
        Add(VirtualKey.GoForward, VirtualKeyModifiers.None, () => isCalendar() && _calendar.GoForward());
        Add(VirtualKey.Left, VirtualKeyModifiers.Control, () => isTurning() && Do(() => _calendar.Step(-1)));
        Add(VirtualKey.Right, VirtualKeyModifiers.Control, () => isTurning() && Do(() => _calendar.Step(1)));
        Add(VirtualKey.T, VirtualKeyModifiers.Control, () => isCalendar() && Do(_calendar.GoToToday));
        Add(VirtualKey.N, VirtualKeyModifiers.Control, () => isCalendar() && Do(_calendar.NewEvent));
        Add(VirtualKey.Z, VirtualKeyModifiers.Control, () => isTurning() && Do(_calendar.Undo));
        Add(VirtualKey.F, VirtualKeyModifiers.Control, () => isCalendar() && SearchBox.Focus(FocusState.Keyboard));
        Add(VirtualKey.E, VirtualKeyModifiers.Control, () => isCalendar() && SearchBox.Focus(FocusState.Keyboard));
        Add(VirtualKey.F5, VirtualKeyModifiers.None, () => Do(_calendar.Sync));
        // The comma key, which has no name of its own.
        Add((VirtualKey)188, VirtualKeyModifiers.Control, () => Do(ShowSettings));
        Add(VirtualKey.Escape, VirtualKeyModifiers.None, () =>
        {
            if (!isCalendar())
                return GoBack();
            if (SearchBox.Text.Length == 0 || _calendar.IsDragging)
                return _calendar.Escape();
            SearchBox.Text = "";
            FocusPage();
            return true;
        });
        for (var i = 0; i < 5; i++)
        {
            var mode = (CalendarMode)i;
            Add(VirtualKey.Number1 + i, VirtualKeyModifiers.Control, () => isCalendar() && Do(() => _calendar.SetMode(mode)));
        }

        Root.KeyboardAcceleratorPlacementMode = KeyboardAcceleratorPlacementMode.Hidden;
        Root.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, e) =>
        {
            var buttons = e.GetCurrentPoint(Root).Properties;
            if (buttons.IsXButton1Pressed)
                e.Handled = GoBack();
            else if (buttons.IsXButton2Pressed && isCalendar())
                e.Handled = _calendar.GoForward();
        }), handledEventsToo: true);

        void Add(VirtualKey key, VirtualKeyModifiers modifiers, Func<bool> action)
        {
            var accelerator = new KeyboardAccelerator { Key = key, Modifiers = modifiers };
            accelerator.Invoked += (_, e) => e.Handled = action();
            Root.KeyboardAccelerators.Add(accelerator);
        }

        static bool Do(Action action)
        {
            action();
            return true;
        }
    }

    /// <summary>Calendar files can be dropped on the window.</summary>
    private void AcceptFiles()
    {
        Root.AllowDrop = true;
        Root.DragOver += (_, e) =>
        {
            if (!e.DataView.Contains(StandardDataFormats.StorageItems))
                return;
            e.AcceptedOperation = DataPackageOperation.Copy;
            e.DragUIOverride.Caption = "Add events";
        };
        Root.Drop += async (_, e) =>
        {
            if (!e.DataView.Contains(StandardDataFormats.StorageItems))
                return;
            var items = await e.DataView.GetStorageItemsAsync();
            if (items.OfType<StorageFile>().FirstOrDefault() is { } file)
                OpenFile(file.Path);
        };
    }

    /// <summary>Opens where the window was closed, or in the middle of the screen when that place is gone.</summary>
    private void Place()
    {
        var scale = PInvoke.GetDpiForWindow(Handle) / 96.0;
        var presenter = (OverlappedPresenter)AppWindow.Presenter;
        presenter.PreferredMinimumWidth = (int)(MinWidth * scale);
        presenter.PreferredMinimumHeight = (int)(MinHeight * scale);

        if (_store.Data.Window is { } saved)
        {
            var area = new RectInt32(saved.X, saved.Y, saved.Width, saved.Height);
            // The title bar has to be reachable.
            var screen = DisplayArea.GetFromPoint(new PointInt32(saved.X + (saved.Width / 2), saved.Y + 20), DisplayAreaFallback.None);
            if (screen is not null)
            {
                AppWindow.MoveAndResize(area);
                if (saved.IsMaximized)
                    presenter.Maximize();
                return;
            }
        }

        var work = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
        var width = Math.Min((int)(DefaultWidth * scale), work.Width);
        var height = Math.Min((int)(DefaultHeight * scale), work.Height);
        AppWindow.MoveAndResize(new RectInt32(work.X + ((work.Width - width) / 2), work.Y + ((work.Height - height) / 2), width, height));
    }

    private void RememberPlace()
    {
        // Unlike the position of the window, this one also tells the normal size of a maximized or minimized window.
        var placement = new WINDOWPLACEMENT { length = (uint)Marshal.SizeOf<WINDOWPLACEMENT>() };
        if (!PInvoke.GetWindowPlacement(Handle, ref placement))
            return;
        var area = placement.rcNormalPosition;
        var isMaximized = AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Maximized };
        _store.Data.Window = new WindowPlacement(area.X, area.Y, area.Width, area.Height, isMaximized);
        _store.Save();
    }

    private void OnBackRequested(TitleBar sender, object args) => GoBack();

    private void OnPaneToggleRequested(TitleBar sender, object args) => _calendar.TogglePane();

    private void OnSearchChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        if (args.Reason != AutoSuggestionBoxTextChangeReason.ProgrammaticChange || sender.Text.Length == 0)
            _calendar.Search(sender.Text);
    }
}
