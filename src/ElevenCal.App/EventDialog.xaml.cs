using System.Globalization;
using ElevenCal.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;

namespace ElevenCal;

/// <summary>Everything about an event, to fill in or to change.</summary>
public sealed partial class EventDialog : ContentDialog
{
    private const int MaxReminders = 5;

    private static readonly CultureInfo Culture = CultureInfo.CurrentCulture;
    private static readonly string[] Repeats = ["Does not repeat", "Every day", "Every week", "Every month", "Every year"];

    private readonly CalendarService _calendars;
    private readonly EditScope _scope;
    private readonly Dictionary<WeekDays, ToggleButton> _days = [];
    private readonly List<TimeSpan> _reminders = [];
    private EventOccurrence? _event;
    private EventDraft _shown;

    /// <summary>The start as the dialog shows it, in <see cref="_zone"/>. It has a time for whole days too, in case that is turned off.</summary>
    private DateTime _start;
    private TimeSpan _length;

    /// <summary>How many days follow the first one of a whole-day event.</summary>
    private int _moreDays;
    private TimeZoneInfo _zone = TimeZoneInfo.Local;

    /// <summary>Set until the boxes have their values, because they report those like a choice.</summary>
    private bool _isFilling = true;

    private EventDialog(CalendarService calendars, EventOccurrence? e, EventDraft draft, EditScope scope)
    {
        (_calendars, _event, _shown, _scope) = (calendars, e, draft, scope);
        InitializeComponent();
        Title = e is null ? "New event"
            : e.RecurrenceId is null ? "Edit event"
            : scope == EditScope.One ? "Edit only this event"
            : scope == EditScope.Following ? "Edit this and all following events"
            : "Edit all events of the series";

        foreach (var picker in new[] { StartDay, EndDay, UntilDay })
        {
            picker.Language = Culture.Name;
            picker.FirstDayOfWeek = (Windows.Globalization.DayOfWeek)(int)Culture.DateTimeFormat.FirstDayOfWeek;
        }

        for (var i = 0; i < 7; i++)
        {
            var day = (DayOfWeek)(((int)Culture.DateTimeFormat.FirstDayOfWeek + i) % 7);
            var button = new ToggleButton { Content = Culture.DateTimeFormat.GetShortestDayName(day), Width = 44, Padding = new Thickness(0, 5, 0, 6) };
            AutomationProperties.SetName(button, Culture.DateTimeFormat.GetDayName(day));
            _days[Repeat.On(day)] = button;
            DaysPanel.Children.Add(button);
        }

        foreach (var text in new[] { "Never ends", "Ends on", "Ends after" })
            EndsBox.Items.Add(text);
        ZoneBox.ItemsSource = TimeZoneInfo.GetSystemTimeZones();
        StartTime.Changed += () => MoveStart(_start.Date + StartTime.Time.ToTimeSpan());
        EndTime.Changed += () =>
        {
            var end = (_start + _length).Date + EndTime.Time.ToTimeSpan();
            // Two in the morning after eleven at night is the next day.
            _length = end < _start ? end.AddDays(1) - _start : end - _start;
            ShowTimes();
        };

        // The series decides which calendar a single one of its events is in. Invited people would lose the event.
        Chooser.IsEnabled = e is null || (!e.HasGuests && (e.RecurrenceId is null || scope != EditScope.One));
        GuestsBar.Visibility = Show(e is { HasGuests: true });
        RepeatRow.Visibility = Show(e?.RecurrenceId is null || scope != EditScope.One);
        Fill(draft);
    }

    /// <summary>What was saved, to take it back.</summary>
    public EventChange? Change { get; private set; }

    /// <summary>The day and calendar of the saved event.</summary>
    public (DateOnly Day, Guid Calendar) Saved { get; private set; }

    internal static EventDialog New(CalendarService calendars, EventDraft draft) => new(calendars, null, draft, EditScope.All);

    internal static EventDialog Edit(CalendarService calendars, EventOccurrence e, EditScope scope) =>
        new(calendars, e, calendars.DraftOf(e, scope), scope);

    private bool IsAllDay => AllDayBox.IsChecked == true;

    private static bool IsLocal(TimeZoneInfo zone) => zone.Id == TimeZoneInfo.Local.Id || zone.HasSameRules(TimeZoneInfo.Local);

    private void Fill(EventDraft draft)
    {
        _isFilling = true;
        TitleBox.Text = draft.Title;
        Chooser.Fill(_calendars, draft.CalendarId);
        PlaceBox.Text = draft.Location;
        NotesBox.Text = draft.Notes;

        // A name that Windows does not know is as good as the time zone of this PC, which is what the calendar shows too.
        _zone = draft.Zone is { } id && TimeZoneInfo.TryFindSystemTimeZoneById(id, out var zone) && !IsLocal(zone) ? zone : TimeZoneInfo.Local;
        ZoneBox.SelectedItem = ZoneBox.Items.Cast<TimeZoneInfo>().FirstOrDefault(z => z.Id == WindowsId(_zone));

        AllDayBox.IsChecked = draft.IsAllDay;
        if (draft.IsAllDay)
        {
            _start = draft.Start.Date + TimeSpan.FromHours(9);
            _length = TimeSpan.FromHours(1);
            _moreDays = Math.Max(0, (draft.End.Date - draft.Start.Date).Days - 1);
        }
        else
        {
            _start = TimeZoneInfo.ConvertTime(draft.Start, TimeZoneInfo.Local, _zone);
            _length = draft.End - draft.Start;
            _moreDays = 0;
        }

        _reminders.Clear();
        _reminders.AddRange(draft.Reminders);
        ShowReminders();
        FillRepeat(draft.Repeat);
        _isFilling = false;
        ShowTimes();
        ShowRepeat();
    }

    private void FillRepeat(Repeat? repeat)
    {
        RepeatBox.Items.Clear();
        foreach (var text in Repeats)
            RepeatBox.Items.Add(text);
        // Rules that this dialog cannot show stay as they are.
        if (repeat?.OtherRule is not null)
            RepeatBox.Items.Add($"{_event?.Repeats ?? "Repeats"} (special rule)");
        RepeatBox.SelectedIndex = repeat is null ? 0 : repeat.OtherRule is not null ? Repeats.Length : 1 + (int)repeat.Unit;

        IntervalBox.Value = repeat?.Interval ?? 1;
        var days = repeat is { Unit: RepeatUnit.Week, OtherRule: null } ? repeat.Days : Repeat.On(_start.DayOfWeek);
        foreach (var (day, button) in _days)
            button.IsChecked = days.HasFlag(day);
        EndsBox.SelectedIndex = repeat?.Until is not null ? 1 : repeat?.Count is not null ? 2 : 0;
        SetDay(UntilDay, repeat?.Until?.ToDateTime(TimeOnly.MinValue) ?? _start.AddMonths(3));
        CountBox.Value = repeat?.Count ?? 10;
    }

    private EventDraft Build()
    {
        var start = IsAllDay ? _start.Date : ToLocal(_start);
        // Without a change the event keeps the name of its time zone, also one that is unknown here.
        var isSameZone = _shown.Zone is not null && _shown.IsAllDay == IsAllDay && WindowsId(_zone) == WindowsId(ZoneOf(_shown));
        return new EventDraft
        {
            CalendarId = Chooser.Selected!.Take(_calendars).Id,
            Title = TitleBox.Text.Trim(),
            Start = start,
            End = IsAllDay ? start.AddDays(_moreDays + 1) : start + _length,
            IsAllDay = IsAllDay,
            Zone = isSameZone ? _shown.Zone : IsAllDay || IsLocal(_zone) ? null : EventEditor.NameOf(_zone),
            Repeat = BuildRepeat(),
            Reminders = _reminders.ToHashSet().SetEquals(_shown.Reminders) ? _shown.Reminders : _reminders.Distinct().OrderDescending().ToList(),
            Location = Keep(_shown.Location, PlaceBox.Text),
            Notes = Keep(_shown.Notes, NotesBox.Text),
        };

        // The boxes change line breaks, which is no change of the event.
        static string Keep(string old, string text) => Clean(old) == Clean(text) ? old : Clean(text);
        static string Clean(string text) => text.Trim().ReplaceLineEndings("\n");
    }

    private static TimeZoneInfo ZoneOf(EventDraft draft) =>
        draft.Zone is { } id && TimeZoneInfo.TryFindSystemTimeZoneById(id, out var zone) && !IsLocal(zone) ? zone : TimeZoneInfo.Local;

    private Repeat? BuildRepeat()
    {
        if (RepeatRow.Visibility == Visibility.Collapsed || RepeatBox.SelectedIndex <= 0)
            return null;
        if (RepeatBox.SelectedIndex > Repeats.Length - 1)
            return _shown.Repeat;
        var unit = (RepeatUnit)(RepeatBox.SelectedIndex - 1);
        var days = _days.Where(d => d.Value.IsChecked == true).Aggregate(WeekDays.None, (all, d) => all | d.Key);
        return new Repeat(
            unit,
            double.IsNaN(IntervalBox.Value) ? 1 : (int)IntervalBox.Value,
            unit != RepeatUnit.Week ? WeekDays.None : days == WeekDays.None ? Repeat.On(_start.DayOfWeek) : days,
            EndsBox.SelectedIndex == 1 ? DayOf(UntilDay) is { } until && until > _start ? DateOnly.FromDateTime(until) : DateOnly.FromDateTime(_start) : null,
            EndsBox.SelectedIndex == 2 ? double.IsNaN(CountBox.Value) ? 1 : (int)CountBox.Value : null);
    }

    private void MoveStart(DateTime start)
    {
        // The day of a weekly event follows, as long as it is the only one.
        var (old, now) = (Repeat.On(_start.DayOfWeek), Repeat.On(start.DayOfWeek));
        if (old != now && _days.Count(d => d.Value.IsChecked == true) == 1 && _days[old].IsChecked == true)
        {
            _days[old].IsChecked = false;
            _days[now].IsChecked = true;
        }

        _start = start;
        ShowTimes();
    }

    private void ShowTimes()
    {
        _isFilling = true;
        SetDay(StartDay, _start);
        SetDay(EndDay, IsAllDay ? _start.AddDays(_moreDays) : _start + _length);
        StartTime.Time = TimeOnly.FromDateTime(_start);
        EndTime.Time = TimeOnly.FromDateTime(_start + _length);
        StartTime.Visibility = EndTime.Visibility = Show(!IsAllDay);
        ZoneLink.Visibility = Show(!IsAllDay && ZonePanel.Visibility == Visibility.Collapsed && IsLocal(_zone));
        ZonePanel.Visibility = Show(!IsAllDay && ZoneLink.Visibility == Visibility.Collapsed);
        ZoneText.Visibility = Show(!IsLocal(_zone));
        if (!IsLocal(_zone))
        {
            var start = ToLocal(_start);
            ZoneText.Text = $"On this PC: {start.ToString("ddd", Culture)}, {start.ToString("t", Culture)} – {(start + _length).ToString("t", Culture)}";
        }

        _isFilling = false;
    }

    private void ShowRepeat()
    {
        var unit = RepeatBox.SelectedIndex;
        RepeatPanel.Visibility = Show(unit > 0 && unit < Repeats.Length);
        DaysPanel.Visibility = Show(unit == 1 + (int)RepeatUnit.Week);
        UnitText.Text = unit switch { 1 => "day", 2 => "week", 3 => "month", _ => "year" } + (IntervalBox.Value is 1 or double.NaN ? "" : "s");
        UntilDay.Visibility = Show(EndsBox.SelectedIndex == 1);
        CountBox.Visibility = TimesText.Visibility = Show(EndsBox.SelectedIndex == 2);
    }

    /// <summary>A box for each reminder, and one more to add another.</summary>
    private void ShowReminders()
    {
        RemindersPanel.Children.Clear();
        for (var i = 0; i <= _reminders.Count && i < MaxReminders; i++)
        {
            var index = i;
            var own = i < _reminders.Count ? _reminders[i] : (TimeSpan?)null;
            var choices = ReminderChoice.All(IsAllDay, own);
            if (own is null && i > 0)
                choices[0] = choices[0] with { Text = "Add another reminder" };
            var box = new ComboBox { ItemsSource = choices, HorizontalAlignment = HorizontalAlignment.Stretch, SelectedItem = choices.First(c => c.Offset == own) };
            AutomationProperties.SetName(box, i == 0 ? "Reminder" : $"Reminder {i + 1}");
            box.SelectionChanged += (_, _) =>
            {
                if (box.SelectedItem is not ReminderChoice choice)
                    return;
                if (index < _reminders.Count)
                    _reminders.RemoveAt(index);
                if (choice.Offset is { } offset)
                    _reminders.Insert(index, offset);
                // The box is still busy with the choice.
                DispatcherQueue.TryEnqueue(ShowReminders);
            };
            RemindersPanel.Children.Add(box);
        }
    }

    private DateTime ToLocal(DateTime time)
    {
        // An hour that the clock skips in spring is taken as the one after it.
        while (_zone.IsInvalidTime(time))
            time = time.AddMinutes(30);
        return DateTime.SpecifyKind(TimeZoneInfo.ConvertTime(DateTime.SpecifyKind(time, DateTimeKind.Unspecified), _zone, TimeZoneInfo.Local), DateTimeKind.Unspecified);
    }

    private static string WindowsId(TimeZoneInfo zone) =>
        zone.HasIanaId && TimeZoneInfo.TryConvertIanaIdToWindowsId(zone.Id, out var id) ? id : zone.Id;

    private static void SetDay(CalendarDatePicker picker, DateTime day)
    {
        if (DayOf(picker) != day.Date)
            picker.Date = new DateTimeOffset(day.Date.AddHours(12));
    }

    private static DateTime? DayOf(CalendarDatePicker picker) => picker.Date?.LocalDateTime.Date;

    private static Visibility Show(bool visible) => visible ? Visibility.Visible : Visibility.Collapsed;

    private void OnStartDayChanged(CalendarDatePicker sender, CalendarDatePickerDateChangedEventArgs args)
    {
        if (!_isFilling)
            MoveStart((DayOf(StartDay) ?? _start.Date) + _start.TimeOfDay);
    }

    private void OnEndDayChanged(CalendarDatePicker sender, CalendarDatePickerDateChangedEventArgs args)
    {
        if (_isFilling)
            return;
        var day = DayOf(EndDay) ?? _start.Date;
        var end = day + (_start + _length).TimeOfDay;
        // A last day before the first one moves the whole event there.
        if (IsAllDay && day < _start.Date)
            MoveStart(day.AddDays(-_moreDays) + _start.TimeOfDay);
        else if (IsAllDay)
            _moreDays = (day - _start.Date).Days;
        else if (end < _start)
            MoveStart(end - _length);
        else
            _length = end - _start;
        ShowTimes();
    }

    private void OnAllDayClick(object sender, RoutedEventArgs e)
    {
        if (IsAllDay)
            _moreDays = _length > TimeSpan.Zero ? ((_start + _length).AddTicks(-1).Date - _start.Date).Days : 0;
        else
            _length = _length.TotalDays >= 1 || _moreDays == 0 ? _length : TimeSpan.FromDays(_moreDays) + _length;

        // "15 minutes before" means nothing for a whole day.
        if (_reminders.Count > 0)
        {
            _reminders.Clear();
            _reminders.Add(IsAllDay ? TimeSpan.FromHours(9) : TimeSpan.FromMinutes(-15));
        }

        ShowReminders();
        ShowTimes();
    }

    private void OnZoneLinkClick(object sender, RoutedEventArgs e)
    {
        ZonePanel.Visibility = Visibility.Visible;
        ShowTimes();
        ZoneBox.Focus(FocusState.Programmatic);
    }

    private void OnZoneChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isFilling || ZoneBox.SelectedItem is not TimeZoneInfo zone)
            return;
        // Nine o'clock stays nine o'clock, but there instead of here.
        _zone = zone;
        ShowTimes();
    }

    private void OnRepeatChanged(object sender, SelectionChangedEventArgs e) => ShowRepeatIfReady();

    private void OnEndsChanged(object sender, SelectionChangedEventArgs e) => ShowRepeatIfReady();

    private void OnIntervalChanged(NumberBox sender, NumberBoxValueChangedEventArgs args) => ShowRepeatIfReady();

    private void ShowRepeatIfReady()
    {
        if (!_isFilling)
            ShowRepeat();
    }

    private async void OnSaveClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        var deferral = args.GetDeferral();
        ErrorBar.Visibility = Visibility.Collapsed;
        try
        {
            StartTime.Commit();
            EndTime.Commit();
            var draft = Build();
            SetBusy(true);
            Change = _event is null
                ? await _calendars.AddEventAsync(draft)
                : await _calendars.ChangeEventAsync(_event, _shown, draft, _scope);
            Saved = (DateOnly.FromDateTime(draft.Start), draft.CalendarId);
        }
        catch (Exception e)
        {
            // Keep the dialog open with what was typed.
            args.Cancel = true;
            ShowError(e);
        }
        finally
        {
            SetBusy(false);
            // What is in the form belongs to a version that is gone.
            IsPrimaryButtonEnabled = ErrorBar.Visibility == Visibility.Collapsed || ReloadButton.Visibility == Visibility.Collapsed;
            deferral.Complete();
        }
    }

    private async void OnReloadClick(object sender, RoutedEventArgs e)
    {
        SetBusy(true);
        try
        {
            await _calendars.SyncAsync();
            _event = _calendars.FindAgain(_event!) ?? throw new CalendarException("This event was deleted on another device.");
            _shown = _calendars.DraftOf(_event, _scope);
            Fill(_shown);
            ErrorBar.Visibility = Visibility.Collapsed;
        }
        catch (Exception error)
        {
            ShowError(error);
        }
        finally
        {
            SetBusy(false);
            IsPrimaryButtonEnabled = ErrorBar.Visibility == Visibility.Collapsed;
        }
    }

    private void ShowError(Exception e)
    {
        ReloadButton.Visibility = Show(e is ConflictException);
        ErrorBar.Message = e is CalendarException ? e.Message : "Something went wrong: " + e.Message;
        ErrorBar.Visibility = Visibility.Visible;
        // The dialog scrolls when it is taller than the window.
        ErrorBar.StartBringIntoView();
    }

    private void SetBusy(bool busy)
    {
        Progress.Visibility = Show(busy);
        IsPrimaryButtonEnabled = !busy;
        IsEnabled = !busy;
    }
}
