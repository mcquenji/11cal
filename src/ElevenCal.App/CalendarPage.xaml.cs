using System.Globalization;
using ElevenCal.Core;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace ElevenCal;

/// <summary>The calendar in its window: the views, and a sidebar with the calendars and meetings to join.</summary>
public sealed partial class CalendarPage : UserControl
{
    /// <summary>Below this width the sidebar covers the calendar instead of standing next to it.</summary>
    private const double SidebarWidth = 800;

    /// <summary>Below this width the names of the views do not fit next to the title.</summary>
    private const double ModeBarWidth = 880;

    /// <summary>Below this width the title needs the place of the words "New event".</summary>
    private const double NewTextWidth = 620;

    private const int MaxResults = 100;

    private static readonly (CalendarMode Mode, string Name, string Page)[] Modes =
    [
        (CalendarMode.Day, "Day", "day"),
        (CalendarMode.WorkWeek, "Work week", "week"),
        (CalendarMode.Week, "Week", "week"),
        (CalendarMode.Month, "Month", "month"),
        (CalendarMode.Agenda, "Agenda", "30 days"),
    ];

    private readonly CalendarService _calendars;
    private readonly CalendarStore _store;
    private readonly Action _showSettings;
    private readonly DispatcherQueueTimer _clock;
    private readonly Stack<(CalendarMode Mode, DateOnly Day)> _back = [];
    private readonly Stack<(CalendarMode Mode, DateOnly Day)> _forward = [];
    private readonly Dictionary<CalendarSource, CheckBox> _boxes = [];

    private CalendarPeriod _period;
    private string _query = "";
    private List<object> _shown = [];
    private string _shownCalendars = "";
    private string _shownMeetings = "";
    private Flyout? _details;

    internal CalendarPage(CalendarService calendars, CalendarStore store, Action showSettings)
    {
        _calendars = calendars;
        _store = store;
        _showSettings = showSettings;
        _period = PeriodOf(store.Data.Mode, calendars.Today);
        InitializeComponent();

        foreach (var (mode, name, _) in Modes)
        {
            ModeBar.Items.Add(new SelectorBarItem { Text = name, Tag = mode });
            var item = new RadioMenuFlyoutItem { Text = name, Tag = mode, GroupName = "Mode" };
            item.Click += (_, _) => SetMode(mode);
            ModeMenu.Items.Add(item);
        }

        Mini.DayClicked += day => Navigate(_period.Mode, day);
        Hours.DayClicked += day => Navigate(CalendarMode.Day, day);
        MonthView.DayClicked += day => Navigate(CalendarMode.Day, day);
        MonthView.Scrolled += Step;
        Hours.EventClicked += ShowDetails;
        MonthView.EventClicked += ShowDetails;
        HandleEditing();
        SizeChanged += (_, _) => Fit();
        ActualThemeChanged += (_, _) =>
        {
            Fit();
            Refresh();
        };

        _calendars.Changed += Refresh;
        _clock = DispatcherQueue.CreateTimer();
        _clock.Interval = TimeSpan.FromSeconds(20);
        _clock.Tick += (_, _) =>
        {
            Hours.UpdateNow(DateTime.Now);
            Refresh();
        };
        _clock.Start();
        // The theme is only known once the page is part of the window.
        Loaded += (_, _) => Refresh();
        _ = _calendars.ExtendAsync(_period.From, _period.To);
    }

    /// <summary>Raised when the page leaves the search on its own.</summary>
    public event Action? SearchLeft;

    /// <summary>The page is gone for good after this.</summary>
    public void Close()
    {
        _clock.Stop();
        _noticeTimer!.Stop();
        _calendars.Changed -= Refresh;
    }

    public void Search(string text)
    {
        // Leaving the search empties the search field, which ends up here again.
        if (text.Trim() == _query)
            return;
        _query = text.Trim();
        _details?.Hide();
        Refresh();
    }

    public void SetMode(CalendarMode mode)
    {
        if (mode == _period.Mode && _query.Length == 0)
            return;
        // Coming from a page with today on it, today is what the next one should show.
        var hasToday = _calendars.Today >= _period.From && _calendars.Today <= _period.To
            && (_period.Mode != CalendarMode.Month || _calendars.Today.Month == _period.Day.Month);
        Navigate(mode, hasToday ? _calendars.Today : _period.Day);
    }

    public void Step(int pages)
    {
        // Turning pages is not worth a step back each.
        if (_query.Length == 0)
            Show(_period.Mode, _period.Step(pages));
    }

    public void GoTo(DateOnly day) => Navigate(_period.Mode, day);

    public void GoToToday() => GoTo(_calendars.Today);

    public void Sync() => _ = _calendars.SyncAsync();

    public bool GoBack() => Return(_back, _forward);

    public bool GoForward() => Return(_forward, _back);

    /// <summary>Goes to an event and opens its details.</summary>
    public void ShowEvent(EventOccurrence e)
    {
        var open = _details;
        Navigate(_period.Mode == CalendarMode.Day ? CalendarMode.Day : CalendarMode.Week, e.FirstDay);
        // A popup that is still closing would take the new one with it.
        if (open is null)
            Reveal();
        else
            open.Closed += (_, _) => Reveal();

        // The popup needs the final position of the event.
        void Reveal() => DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () => ShowDetails(e, Hours.Reveal(e) ?? Views));
    }

    public void TogglePane()
    {
        Split.IsPaneOpen = !Split.IsPaneOpen;
        if (Split.DisplayMode != SplitViewDisplayMode.Inline)
            return;
        _store.Data.IsSidebarHidden = !Split.IsPaneOpen;
        _store.Save();
    }

    private static CalendarPeriod PeriodOf(CalendarMode mode, DateOnly day) =>
        CalendarPeriod.Of(mode, day, CultureInfo.CurrentCulture.DateTimeFormat.FirstDayOfWeek);

    private void Navigate(CalendarMode mode, DateOnly day)
    {
        var place = (_period.Mode, _period.Day);
        if (place != (mode, day))
        {
            _back.Push(place);
            _forward.Clear();
        }

        Show(mode, day);
    }

    private bool Return(Stack<(CalendarMode Mode, DateOnly Day)> from, Stack<(CalendarMode Mode, DateOnly Day)> to)
    {
        if (!from.TryPop(out var place))
            return false;
        to.Push((_period.Mode, _period.Day));
        Show(place.Mode, place.Day);
        return true;
    }

    private void Show(CalendarMode mode, DateOnly day)
    {
        _details?.Hide();
        if (Split.DisplayMode == SplitViewDisplayMode.Overlay)
            Split.IsPaneOpen = false;
        if (_query.Length > 0)
        {
            _query = "";
            SearchLeft?.Invoke();
        }

        _period = PeriodOf(mode, day);
        if (_store.Data.Mode != mode)
        {
            _store.Data.Mode = mode;
            _store.Save();
        }

        Refresh();
        _ = _calendars.ExtendAsync(_period.From, _period.To);
    }

    private void Refresh()
    {
        if (!IsLoaded)
            return;
        RefreshToolbar();
        RefreshCalendars();
        RefreshMeetings();
        var status = SyncStatus.Of(_calendars);
        StatusText.Text = status.Text;
        ToolTipService.SetToolTip(StatusText, status.Details);
        SyncButton.IsEnabled = status.CanSync;
        Mini.Show(_period, _calendars.Today);

        var isMissing = _query.Length == 0 && !_calendars.IsLoaded(_period.From, _period.To);
        LoadProgress.Visibility = Show(isMissing && _calendars.IsSyncing);
        LoadBar.Visibility = Show(isMissing && !_calendars.IsSyncing);

        // Replacing the events would pull the details off the one they belong to. They are refreshed after it closes.
        if (_details is null && !IsDragging)
            RefreshEvents();
    }

    private void RefreshEvents()
    {
        var now = DateTime.Now;
        var hasAccounts = _calendars.Accounts.Count > 0 || _import is not null;
        var isList = hasAccounts && (_query.Length > 0 || _period.Mode == CalendarMode.Agenda);
        var isMonth = hasAccounts && !isList && _period.Mode == CalendarMode.Month;
        var isHours = hasAccounts && !isList && !isMonth;
        WelcomePanel.Visibility = Show(!hasAccounts);
        NewButton.Visibility = Show(hasAccounts);
        Hours.Visibility = Show(isHours);
        MonthView.Visibility = Show(isMonth);

        if (isList)
        {
            var days = _query.Length > 0 ? FindEvents(now) : AgendaDay.Build(_calendars, _period.From, _period.Days, now);
            AgendaList.Visibility = Show(days.Count > 0);
            EmptyPanel.Visibility = Show(days.Count == 0);
            // The same list would only lose its scroll position.
            if (!IsNew([(_query, _period), .. AgendaDay.KeysOf(days)]))
                return;
            AgendaSource.Source = days;
            if (days.Count > 0 && days[0].Count > 0)
                AgendaList.ScrollIntoView(days[0][0]);
            return;
        }

        AgendaList.Visibility = EmptyPanel.Visibility = Visibility.Collapsed;
        if (!hasAccounts)
        {
            _shown = [];
            return;
        }

        var events = _calendars.EventsBetween(_period.From, _period.To).Where(e => _import?.Replaces(e) != true).Concat(Previews()).ToList();
        var keys = events.Select(e => (object)(
            e with { Reminders = [] }, FindCalendar(e.CalendarId)?.Color, _calendars.CanEdit(e), EventVisuals.IsPast(e, now)));
        var newEventsIn = _calendars.DefaultCalendar?.Id ?? EventVisuals.PreviewCalendar;
        if (!IsNew([(_period, _calendars.Today, ActualTheme, newEventsIn, _import is null), .. keys]))
            return;
        var content = new CalendarContent(_period, events, FindCalendar, now, ActualTheme)
        {
            CanEdit = _calendars.CanEdit,
            CanCreate = _import is null,
            NewEventsIn = newEventsIn,
        };
        if (isMonth)
            MonthView.Show(content);
        else
            Hours.Show(content);
    }

    private bool IsNew(List<object> keys)
    {
        if (keys.SequenceEqual(_shown))
            return false;
        _shown = keys;
        return true;
    }

    private List<AgendaDay> FindEvents(DateTime now)
    {
        var culture = CultureInfo.CurrentCulture;
        var (upcoming, past) = _calendars.Search(_query);
        return new[] { ("Upcoming", upcoming), ("Earlier", past) }
            .Where(g => g.Item2.Count > 0)
            .Select(g => new AgendaDay(g.Item1, "", g.Item2.Take(MaxResults).Select(e => new AgendaItem(
                e, e.FirstDay, _calendars.FindCalendar(e.CalendarId), now, e.FirstDay.ToString("D", culture)))))
            .ToList();
    }

    private void RefreshToolbar()
    {
        TitleText.Text = _query.Length > 0 ? "Search results" : _period.Title(CultureInfo.CurrentCulture);
        var (_, name, page) = Modes.First(m => m.Mode == _period.Mode);
        ModeButton.Content = name;
        ModeBar.SelectedItem = ModeBar.Items.First(i => (CalendarMode)i.Tag == _period.Mode);
        foreach (var item in ModeMenu.Items.OfType<RadioMenuFlyoutItem>())
            item.IsChecked = (CalendarMode)item.Tag == _period.Mode;
        Label(BackButton, $"Previous {page} (Ctrl+Left)");
        Label(ForwardButton, $"Next {page} (Ctrl+Right)");
        BackButton.IsEnabled = ForwardButton.IsEnabled = _query.Length == 0;

        static void Label(Button button, string text)
        {
            AutomationProperties.SetName(button, text[..text.IndexOf(" (", StringComparison.Ordinal)]);
            ToolTipService.SetToolTip(button, text);
        }
    }

    private void RefreshCalendars()
    {
        // Rebuilding would drop the keyboard focus, so only do it when the list looks different.
        var state = string.Join('|', _calendars.Accounts.Select(a =>
            $"{a.Name}{_calendars.ErrorOf(a)}{string.Join(',', a.Calendars.Select(c => $"{c.Id}{c.Name}{c.Color}{c.CanEdit}"))}"));
        if (state != _shownCalendars)
        {
            _shownCalendars = state;
            _boxes.Clear();
            CalendarsPanel.Children.Clear();
            // A link is an account with a single calendar of the same name, so all links share a heading.
            foreach (var group in _calendars.Accounts.GroupBy(a => a.Kind == AccountKind.IcsLink ? "Calendar links" : a.Id.ToString()))
            {
                var isLinks = group.First().Kind == AccountKind.IcsLink;
                AddHeading(isLinks ? group.Key : group.First().Name, string.Join("\n", group.Select(_calendars.ErrorOf).OfType<string>()));
                foreach (var calendar in group.SelectMany(a => a.Calendars))
                    AddCalendar(calendar);
            }
        }

        foreach (var (calendar, box) in _boxes)
            box.IsChecked = calendar.IsVisible;
    }

    private void AddHeading(string name, string error)
    {
        var heading = new Grid { Margin = new Thickness(0, 10, 0, 2), ColumnSpacing = 6 };
        heading.ColumnDefinitions.Add(new ColumnDefinition());
        heading.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        heading.Children.Add(new TextBlock { Style = EventVisuals.Style("QuietTextStyle"), Text = name, TextTrimming = TextTrimming.CharacterEllipsis });
        if (error.Length > 0)
        {
            var warning = new FontIcon { Glyph = "", FontSize = 14, Margin = new Thickness(0, 0, 8, 0) };
            AutomationProperties.SetName(warning, error);
            ToolTipService.SetToolTip(warning, error);
            Grid.SetColumn(warning, 1);
            heading.Children.Add(warning);
        }

        CalendarsPanel.Children.Add(heading);
    }

    private void AddCalendar(CalendarSource calendar)
    {
        var line = new Grid { ColumnSpacing = 6 };
        line.ColumnDefinitions.Add(new ColumnDefinition());
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        line.Children.Add(new TextBlock { Text = calendar.Name, TextTrimming = TextTrimming.CharacterEllipsis });
        var box = new CheckBox
        {
            Content = line,
            MinWidth = 0,
            MinHeight = 32,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
        };
        AutomationProperties.SetName(box, calendar.Name);
        ToolTipService.SetToolTip(box, calendar.Name);
        if (!calendar.CanEdit)
        {
            var isLocked = new FontIcon { Glyph = "\uE72E", FontSize = 12, Opacity = 0.6, Margin = new Thickness(0, 0, 10, 0) };
            Grid.SetColumn(isLocked, 1);
            line.Children.Add(isLocked);
            AutomationProperties.SetName(box, calendar.Name + ", read-only");
            ToolTipService.SetToolTip(box, calendar.Name + " (read-only)");
        }

        var color = Colors.Parse(calendar.Color);
        var isBright = ((0.299 * color.R) + (0.587 * color.G) + (0.114 * color.B)) > 170;
        foreach (var state in new[] { "", "PointerOver", "Pressed" })
        {
            var fill = new SolidColorBrush(color) { Opacity = state switch { "" => 1, "PointerOver" => 0.9, _ => 0.8 } };
            box.Resources["CheckBoxCheckBackgroundFillChecked" + state] = fill;
            box.Resources["CheckBoxCheckBackgroundStrokeChecked" + state] = fill;
            box.Resources["CheckBoxCheckBackgroundStrokeUnchecked" + state] = fill;
            box.Resources["CheckBoxCheckGlyphForegroundChecked" + state] =
                new SolidColorBrush(isBright ? Microsoft.UI.Colors.Black : Microsoft.UI.Colors.White);
        }

        box.Click += (_, _) => _calendars.SetVisible(calendar, box.IsChecked == true);
        _boxes[calendar] = box;
        CalendarsPanel.Children.Add(box);
    }

    private void RefreshMeetings()
    {
        var now = DateTime.Now;
        var meetings = _calendars.MeetingsToJoin().TakeLast(2).Select(e => (Event: e, When: Describe(e))).ToList();
        var state = string.Join('|', meetings.Select(m => $"{m.Event.CalendarId}{m.Event.Title}{m.Event.Link}{m.When}"));
        if (state == _shownMeetings)
            return;
        _shownMeetings = state;
        MeetingsPanel.Children.Clear();
        foreach (var (e, when) in meetings)
        {
            var icon = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            icon.Children.Add(new FontIcon { Glyph = "", FontSize = 14 });
            icon.Children.Add(new TextBlock { Text = "Join " + e.MeetingService });
            var join = new Button
            {
                Style = EventVisuals.Style("AccentButtonStyle"),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Margin = new Thickness(0, 8, 0, 0),
                Content = icon,
            };
            AutomationProperties.SetName(join, $"Join {e.Title} on {e.MeetingService}");
            join.Click += (_, _) => LinkLauncher.Open(e);

            var card = new StackPanel();
            card.Children.Add(new TextBlock { Style = EventVisuals.Style("QuietTextStyle"), Text = when });
            card.Children.Add(new TextBlock { Style = EventVisuals.Style("BodyStrongTextBlockStyle"), Text = e.Title, TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap });
            card.Children.Add(join);
            MeetingsPanel.Children.Add(new Border { Style = EventVisuals.Style("CardStyle"), Child = card });
        }

        string Describe(EventOccurrence e)
        {
            var minutes = (int)Math.Ceiling((e.Start - now).TotalMinutes);
            return minutes <= 0 ? $"Now, until {e.End:t}" : minutes == 1 ? "In 1 minute" : $"In {minutes} minutes";
        }
    }

    private void ShowDetails(EventOccurrence e, FrameworkElement anchor)
    {
        Action? show = _query.Length > 0 ? () => ShowEvent(e) : null;
        var actions = new EventActions(
            place => _ = ChangeAsync(e, place), () => _ = DuplicateAsync(e), place => _ = DeleteAsync(e, place));
        var details = new Flyout
        {
            Content = new EventDetails(e, _calendars, actions, show),
            FlyoutPresenterStyle = EventVisuals.Style("PopupStyle"),
            ShouldConstrainToRootBounds = true,
            Placement = anchor == Views
                ? Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.Full
                : Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.RightEdgeAlignedTop,
        };
        details.Closed += (_, _) =>
        {
            if (_details != details)
                return;
            _details = null;
            Refresh();
        };
        _details = details;
        details.ShowAt(anchor);
    }

    private void Fit()
    {
        // The events of a file need the place more than the sidebar.
        var isWide = ActualWidth >= SidebarWidth + (_import is null ? 0 : ImportWidth);
        var mode = isWide ? SplitViewDisplayMode.Inline : SplitViewDisplayMode.Overlay;
        if (Split.DisplayMode != mode || !IsLoaded)
        {
            Split.DisplayMode = mode;
            Split.IsPaneOpen = isWide && !_store.Data.IsSidebarHidden;
        }

        Split.PaneBackground = isWide
            ? new SolidColorBrush(Microsoft.UI.Colors.Transparent)
            : (Brush)Application.Current.Resources["AcrylicInAppFillColorDefaultBrush"];
        ModeBar.Visibility = Show(ActualWidth >= ModeBarWidth);
        ModeButton.Visibility = Show(ActualWidth < ModeBarWidth);
        // Without room for its name the button is only a plus.
        NewText.Visibility = Show(ActualWidth >= NewTextWidth);

        // Next to the calendar, or instead of it where there is no room for both.
        ImportHost.Visibility = Show(_import is not null);
        var isAlone = _import is not null && ActualWidth < ImportWidth * 2;
        ViewsColumn.Width = isAlone ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
        ImportColumn.Width = isAlone ? new GridLength(1, GridUnitType.Star) : GridLength.Auto;
        ImportHost.Width = isAlone ? double.NaN : ImportWidth;
    }

    private static Visibility Show(bool visible) => visible ? Visibility.Visible : Visibility.Collapsed;

    private void OnModeSelected(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        if (sender.SelectedItem?.Tag is CalendarMode mode && mode != _period.Mode)
            SetMode(mode);
    }

    private void OnTodayClick(object sender, RoutedEventArgs e) => GoToToday();

    private void OnPreviousClick(object sender, RoutedEventArgs e) => Step(-1);

    private void OnNextClick(object sender, RoutedEventArgs e) => Step(1);

    private void OnAgendaClick(object sender, ItemClickEventArgs e)
    {
        var item = (AgendaItem)e.ClickedItem;
        ShowDetails(item.Event, AgendaList.ContainerFromItem(item) as FrameworkElement ?? Views);
    }

    private void OnJoinClick(object sender, RoutedEventArgs e) => LinkLauncher.Open((EventOccurrence)((Button)sender).Tag);

    private void OnSyncClick(object sender, RoutedEventArgs e) => Sync();

    private void OnSettingsClick(object sender, RoutedEventArgs e) => _showSettings();

    private async void OnAddAccountClick(object sender, RoutedEventArgs e) =>
        await Dialogs.ShowAsync(new AddAccountDialog(_calendars), this);
}
