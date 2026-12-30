using ElevenCal.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.Windows.Storage.Pickers;
using Windows.System;
using DispatcherQueueTimer = Microsoft.UI.Dispatching.DispatcherQueueTimer;

namespace ElevenCal;

/// <summary>Adding, changing and deleting events, and adding those of a file.</summary>
public sealed partial class CalendarPage
{
    /// <summary>Calendars are text. Anything larger is something else with the wrong name.</summary>
    private const long MaxFileSize = 30_000_000;

    private const double ImportWidth = 320;

    private static readonly TimeSpan NoticeTime = TimeSpan.FromSeconds(8);

    private DispatcherQueueTimer? _noticeTimer;
    private EventChange? _lastChange;
    private ImportPane? _import;
    private CalendarPeriod? _previewed;
    private ILookup<string, EventOccurrence>? _previews;

    public bool IsDragging => Hours.IsDragging || MonthView.IsDragging;

    /// <summary>Opens the dialog for a new event on the visible day, today if it is visible.</summary>
    public void NewEvent()
    {
        var today = _calendars.Today;
        var isToday = _query.Length > 0 || (today >= _period.From && today <= _period.To);
        _ = NewEventAsync((isToday ? today : _period.Day).ToDateTime(TimeOnly.MinValue), null, isAllDay: false, hasTime: false);
    }

    /// <summary>Takes back the last change.</summary>
    public async void Undo()
    {
        if (_lastChange is not { } change)
            return;
        _lastChange = null;
        HideNotice();
        await TryAsync(() => _calendars.UndoAsync(change), "Not undone. ");
    }

    /// <summary>Stops what is going on, one thing at a time.</summary>
    /// <returns>Whether there was anything to stop.</returns>
    public bool Escape()
    {
        if (Hours.CancelDrag() || MonthView.CancelDrag())
            return true;
        if (_import is null)
            return false;
        _import.Cancel();
        return true;
    }

    /// <summary>Shows the events of a file next to the calendar, to add them.</summary>
    public async Task OpenFileAsync(string path)
    {
        if (_import is { IsBusy: true })
        {
            Notify("11cal is still adding the events of another file.", isError: true);
            return;
        }

        await TryAsync(async () =>
        {
            List<FileEvent> events;
            try
            {
                if (new FileInfo(path).Length > MaxFileSize)
                    throw new CalendarException("This file is too large to be a calendar file.");
                var text = await File.ReadAllTextAsync(path);
                events = await Task.Run(() => IcsFile.Read(text, TimeZoneInfo.Local, DateTimeOffset.Now));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                throw new CalendarException($"{Path.GetFileName(path)} could not be opened: {e.Message}", e);
            }

            await CloseDetailsAsync();
            HideNotice();
            _import = new ImportPane(_calendars, path, events);
            _import.Changed += Refresh;
            _import.Finished += OnImportFinished;
            _previews = null;
            ImportHost.Child = _import;
            Fit();
            Navigate(CalendarMode.Week, _import.FirstDay);
        });
    }

    private void HandleEditing()
    {
        Hours.TimeSelected += (start, end, isAllDay) => _ = NewEventAsync(start, end, isAllDay, hasTime: true);
        MonthView.TimeSelected += (start, end, isAllDay) => _ = NewEventAsync(start, end, isAllDay, hasTime: isAllDay);
        Hours.EventMoved += (e, start, end) => _ = MoveAsync(e, start, end, Hours.Ghost, Hours.EndDrag);
        MonthView.EventMoved += (e, start, end) => _ = MoveAsync(e, start, end, MonthView.Ghost, MonthView.EndDrag);
        Hours.DragEnded += Refresh;
        MonthView.DragEnded += Refresh;
        Views.KeyDown += OnViewsKeyDown;
        _noticeTimer = DispatcherQueue.CreateTimer();
        _noticeTimer.Interval = NoticeTime;
        _noticeTimer.IsRepeating = false;
        _noticeTimer.Tick += (_, _) => HideNotice();
    }

    /// <param name="hasTime">Whether the start is more than a day.</param>
    private async Task NewEventAsync(DateTime start, DateTime? end, bool isAllDay, bool hasTime)
    {
        if (!hasTime)
        {
            // The next full hour today, the morning on any other day.
            var next = DateTime.Now.AddHours(1);
            start = start.Date.AddHours(start.Date == next.Date ? next.Hour : 9);
        }

        await TryAsync(() => EditAsync(EventDialog.New(_calendars, NewDraft(start, end, isAllDay)), "Event added"));
        Hours.EndDrag();
        MonthView.EndDrag();
    }

    private EventDraft NewDraft(DateTime start, DateTime? end, bool isAllDay) => new()
    {
        CalendarId = _calendars.DefaultCalendar?.Id ?? Guid.Empty,
        Start = start,
        End = end ?? (isAllDay ? start.AddDays(1) : start.AddMinutes(_store.Data.DefaultMinutes)),
        IsAllDay = isAllDay,
        Reminders = ReminderChoice.Default(_store.Data, isAllDay),
    };

    private async Task ChangeAsync(EventOccurrence e, FrameworkElement anchor)
    {
        if (await AskScopeAsync(e, anchor) is not { } scope)
            return;
        await CloseDetailsAsync();
        await TryAsync(() => EditAsync(EventDialog.Edit(_calendars, _calendars.FindAgain(e) ?? e, scope), "Event saved"));
    }

    private async Task DuplicateAsync(EventOccurrence e)
    {
        await CloseDetailsAsync();
        // Of a series, only this one is copied.
        await TryAsync(() => EditAsync(EventDialog.New(_calendars, _calendars.DraftOf(e, EditScope.One) with { Repeat = null }), "Event added"));
    }

    private async Task DeleteAsync(EventOccurrence e, FrameworkElement anchor)
    {
        if (await AskScopeAsync(e, anchor) is not { } scope)
            return;
        await CloseDetailsAsync();
        if (e.HasGuests && !await Dialogs.ConfirmAsync(this, $"Delete {e.Title}?",
            "Other people are invited to this event. They can get a message that it is cancelled.", "Delete"))
            return;
        await TryAsync(async () =>
        {
            var change = await _calendars.DeleteEventAsync(_calendars.FindAgain(e) ?? e, scope);
            Notify(scope == EditScope.One || e.RecurrenceId is null ? "Event deleted" : "Events deleted", change);
        }, "Not deleted. ");
    }

    /// <param name="done">Takes the event out of the hand of the person.</param>
    private async Task MoveAsync(EventOccurrence e, DateTime start, DateTime end, FrameworkElement? anchor, Action done)
    {
        try
        {
            if (await AskScopeAsync(e, anchor ?? Views) is not { } scope)
                return;
            if (e.HasGuests && !await Dialogs.ConfirmAsync(this, $"Change the time of {e.Title}?",
                "Other people are invited to this event. They can get a message about the new time.", "Change"))
                return;
            await TryAsync(async () =>
            {
                var shown = _calendars.DraftOf(e, scope);
                // Other events of a series follow, also when this one was somewhere else than they are.
                var draft = shown with { Start = start, End = end, IsAllDay = e.IsAllDay };
                var saving = _calendars.ChangeEventAsync(e, shown, draft, scope);
                // The event is at its new place already, while it is being saved.
                done();
                Notify(end - start == e.End - e.Start ? "Event moved" : "Event changed", await saving);
            }, "Not changed. ");
        }
        finally
        {
            done();
        }
    }

    /// <summary>Shows the dialog of an event. When it was saved, the calendar goes there.</summary>
    private async Task EditAsync(EventDialog dialog, string notice)
    {
        await Dialogs.ShowAsync(dialog, this);
        if (dialog.Change is not { IsEmpty: false } change)
            return;
        MakeVisible(_calendars.FindCalendar(dialog.Saved.Calendar));
        if (dialog.Saved.Day < _period.From || dialog.Saved.Day > _period.To)
            Navigate(_period.Mode, dialog.Saved.Day);
        Notify(notice, change);
    }

    /// <summary>An event that lands in a hidden calendar would seem lost.</summary>
    private void MakeVisible(CalendarSource? calendar)
    {
        if (calendar is not null)
            _calendars.SetVisible(calendar, true);
    }

    /// <returns>Null when the person changed their mind.</returns>
    private static async Task<EditScope?> AskScopeAsync(EventOccurrence e, FrameworkElement anchor)
    {
        if (e.RecurrenceId is null)
            return EditScope.All;

        EditScope? chosen = null;
        var closed = new TaskCompletionSource();
        var menu = new MenuFlyout
        {
            MenuFlyoutPresenterStyle = EventVisuals.Style("MenuStyle"),
            ShouldConstrainToRootBounds = true,
            Placement = FlyoutPlacementMode.Bottom,
        };
        foreach (var (scope, text) in new[]
        {
            (EditScope.One, "Only this event"), (EditScope.Following, "This and all following events"), (EditScope.All, "All events"),
        })
        {
            var item = new MenuFlyoutItem { Text = text };
            item.Click += (_, _) => chosen = scope;
            menu.Items.Add(item);
        }

        menu.Closed += (_, _) => closed.SetResult();
        menu.ShowAt(anchor);
        await closed.Task;
        return chosen;
    }

    /// <summary>Waits as well, because a popup that is still closing would take the next one with it.</summary>
    private async Task CloseDetailsAsync()
    {
        if (_details is not { } details)
            return;
        var closed = new TaskCompletionSource();
        details.Closed += (_, _) => closed.TrySetResult();
        details.Hide();
        await closed.Task;
    }

    /// <param name="failed">What that means for the person, to say before the reason.</param>
    private async Task TryAsync(Func<Task> action, string failed = "")
    {
        try
        {
            await action();
        }
        catch (Exception e)
        {
            Notify(failed + (e is CalendarException ? e.Message : "Something went wrong: " + e.Message), isError: true);
        }
    }

    private void Notify(string text, EventChange? change = null, bool isError = false)
    {
        // Nothing was changed, so there is nothing to say.
        if (change is { IsEmpty: true })
            return;
        if (!isError)
            _lastChange = change;
        NoticeText.Text = text;
        NoticeIcon.Visibility = Show(isError);
        UndoButton.Visibility = Show(change is not null);
        NoticeBar.Visibility = Visibility.Visible;
        _noticeTimer!.Stop();
        // What went wrong stays until it was read.
        if (!isError)
            _noticeTimer.Start();
        AutomationProperties.SetName(NoticeText, text);
        FrameworkElementAutomationPeer.FromElement(NoticeText)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    private void HideNotice()
    {
        _noticeTimer!.Stop();
        NoticeBar.Visibility = Visibility.Collapsed;
    }

    private void OnViewsKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != VirtualKey.Delete || e.OriginalSource is not FrameworkElement focused)
            return;
        var selected = focused.Tag as EventOccurrence ?? ((focused as ContentControl)?.Content as AgendaItem)?.Event;
        if (selected is null || !_calendars.CanEdit(selected))
            return;
        e.Handled = true;
        _ = DeleteAsync(selected, focused);
    }

    /// <summary>The events of the file that would be in the visible days.</summary>
    private IEnumerable<EventOccurrence> Previews()
    {
        if (_import is not { } import)
            return [];
        if (_previews is null || _previewed != _period)
        {
            _ = LoadAsync(_period);
            return [];
        }

        return import.Selected.SelectMany(e => _previews[e.Uid]);

        async Task LoadAsync(CalendarPeriod period)
        {
            var previews = await Task.Run(() => import.Preview(period));
            if (_import != import || _period != period)
                return;
            (_previews, _previewed) = (previews, period);
            Refresh();
        }
    }

    private CalendarSource? FindCalendar(Guid id) => id != EventVisuals.PreviewCalendar
        ? _calendars.FindCalendar(id)
        : new CalendarSource { Name = "Not added yet", Color = _import?.Color ?? CalendarService.Colors[0] };

    private void OnImportFinished(EventChange? change, CalendarSource? calendar, int count)
    {
        _import = null;
        _previews = null;
        ImportHost.Child = null;
        Fit();
        Refresh();
        Focus(FocusState.Programmatic);
        if (change is null || calendar is null)
            return;
        MakeVisible(calendar);
        Notify($"{(count == 1 ? "1 event" : $"{count} events")} added to {calendar.Name}", change);
    }

    private void OnNewClick(object sender, RoutedEventArgs e) => NewEvent();

    private void OnUndoClick(object sender, RoutedEventArgs e) => Undo();

    private void OnNoticeCloseClick(object sender, RoutedEventArgs e) => HideNotice();

    private async void OnFileClick(object sender, RoutedEventArgs e)
    {
        var picker = new FileOpenPicker(XamlRoot.ContentIslandEnvironment.AppWindowId) { FileTypeFilter = { ".ics" }, CommitButtonText = "Open" };
        if (await picker.PickSingleFileAsync() is { } file)
            await OpenFileAsync(file.Path);
    }

    private void OnLocalClick(object sender, RoutedEventArgs e) => _calendars.AddLocalCalendar();
}
