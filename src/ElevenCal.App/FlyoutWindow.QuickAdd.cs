using System.Globalization;
using ElevenCal.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace ElevenCal;

/// <summary>The box that adds an event from one line of text.</summary>
public sealed partial class FlyoutWindow
{
    /// <summary>What was added last, as long as it can be taken back here.</summary>
    private EventChange? _added;
    private bool _isAdding;

    /// <summary>The event that is typed, once it has a title.</summary>
    private EventDraft? ReadQuickAdd(Guid calendar)
    {
        var shown = _selected == _calendars.Today ? (DateOnly?)null : _selected;
        var length = TimeSpan.FromMinutes(_store.Data.DefaultMinutes);
        if (QuickAdd.Read(QuickBox.Text, DateTime.Now, CultureInfo.CurrentCulture, length, shown) is not { } e)
            return null;
        return new EventDraft
        {
            CalendarId = calendar,
            Title = e.Title,
            Start = e.Start,
            End = e.End,
            IsAllDay = e.IsAllDay,
            Reminders = ReminderChoice.Default(_store.Data, e.IsAllDay),
        };
    }

    /// <summary>Says how the text was understood, before it is added.</summary>
    private void ShowQuickAdd()
    {
        if (ReadQuickAdd(Guid.Empty) is not { } draft)
        {
            QuickLine.Visibility = _added is null ? Visibility.Collapsed : Visibility.Visible;
            return;
        }

        var preview = new EventOccurrence { CalendarId = Guid.Empty, Title = draft.Title, Start = draft.Start, End = draft.End, IsAllDay = draft.IsAllDay };
        var when = AgendaText.FullWhen(preview, _calendars.Today, CultureInfo.CurrentCulture);
        ShowQuickLine($"{when}\n{_calendars.DefaultCalendar?.Name ?? "New calendar on this PC"}", "Add");
    }

    private void ShowQuickLine(string text, string button)
    {
        QuickText.Text = text;
        QuickButton.Content = button;
        QuickLine.Visibility = Visibility.Visible;
    }

    private async Task AddOrUndoAsync()
    {
        if (_isAdding)
            return;
        _isAdding = true;
        QuickButton.IsEnabled = false;
        try
        {
            if (_added is { } added)
            {
                await _calendars.UndoAsync(added);
                _added = null;
                ShowQuickAdd();
                return;
            }

            if (ReadQuickAdd(Guid.Empty) is not { } draft)
                return;
            var calendar = _calendars.DefaultCalendar ?? _calendars.AddLocalCalendar();
            var text = QuickBox.Text;
            var change = await _calendars.AddEventAsync(draft with { CalendarId = calendar.Id });
            _calendars.SetVisible(calendar, true);
            // Something else can be typed by now.
            if (QuickBox.Text != text)
                return;
            _added = change;
            QuickBox.Text = "";
            ShowQuickLine($"{draft.Title} was added to {calendar.Name}", "Undo");
        }
        catch (Exception e)
        {
            // The text stays, to try again.
            ShowQuickLine(e is CalendarException ? e.Message : "Something went wrong: " + e.Message, _added is null ? "Try again" : "Undo");
        }
        finally
        {
            _isAdding = false;
            QuickButton.IsEnabled = true;
        }
    }

    private void OnQuickChanged(object sender, TextChangedEventArgs e)
    {
        // Typing goes on with the next event.
        if (QuickBox.Text.Length > 0)
            _added = null;
        ShowQuickAdd();
    }

    private void OnQuickKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != VirtualKey.Enter)
            return;
        e.Handled = true;
        // With an empty box this would take back what was just added.
        if (QuickBox.Text.Length > 0)
            _ = AddOrUndoAsync();
    }

    private void OnQuickClick(object sender, RoutedEventArgs e) => _ = AddOrUndoAsync();
}
