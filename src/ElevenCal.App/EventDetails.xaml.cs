using System.Globalization;
using System.Text.RegularExpressions;
using ElevenCal.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;

namespace ElevenCal;

/// <summary>What the buttons of an event do. The element is there to place a menu next to it.</summary>
internal sealed record EventActions(Action<FrameworkElement> Edit, Action Duplicate, Action<FrameworkElement> Delete);

/// <summary>Everything about one event, shown in a popup next to it.</summary>
public sealed partial class EventDetails : UserControl
{
    private readonly EventOccurrence _event;
    private readonly EventActions _actions;
    private readonly Action? _showInCalendar;

    /// <param name="showInCalendar">Goes to the day of the event. Null where that day is visible already.</param>
    internal EventDetails(EventOccurrence e, CalendarService calendars, EventActions actions, Action? showInCalendar)
    {
        _event = e;
        _actions = actions;
        _showInCalendar = showInCalendar;
        InitializeComponent();

        var culture = CultureInfo.CurrentCulture;
        var calendar = calendars.FindCalendar(e.CalendarId);
        var account = calendars.Accounts.FirstOrDefault(a => a.Calendars.Any(c => c.Id == e.CalendarId));
        Strip.Fill = new SolidColorBrush(Colors.Parse(calendar?.Color ?? "#808080"));
        TitleText.Text = e.Title;
        WhenText.Text = AgendaText.FullWhen(e, calendars.Today, culture);
        Fill(RepeatLine, RepeatText, e.Repeats);
        Fill(LocationLine, LocationText, e.Location);
        Fill(ReminderLine, ReminderText, string.Join("\n", e.Reminders.Order().Select(r => AgendaText.Reminder(e, r, culture)).Distinct()));
        Fill(NotesLine, NotesText, e.Notes);
        CalendarText.Text = account is null || account.Name == calendar?.Name ? calendar?.Name ?? "" : $"{calendar?.Name} ({account.Name})";

        LinkButton.Visibility = e.Link is null ? Visibility.Collapsed : Visibility.Visible;
        LinkText.Text = e.IsMeeting ? $"Join {e.MeetingService}" : "Open link";
        AutomationProperties.SetName(LinkButton, LinkText.Text);
        LinkIcon.Glyph = e.IsMeeting ? "" : "";
        ToolTipService.SetToolTip(LinkButton, e.Link?.Host);
        if (e.IsMeeting && !EventVisuals.IsPast(e, DateTime.Now))
            LinkButton.Style = EventVisuals.Style("AccentButtonStyle");
        ShowButton.Visibility = showInCalendar is null ? Visibility.Collapsed : Visibility.Visible;
        if (e.Link is null && showInCalendar is null)
            Actions.Visibility = Visibility.Collapsed;

        var canEdit = calendars.CanEdit(e);
        EditPanel.Visibility = canEdit ? Visibility.Visible : Visibility.Collapsed;
        LockLine.Visibility = canEdit ? Visibility.Collapsed : Visibility.Visible;
        LockText.Text = account?.Kind == AccountKind.IcsLink
            ? "Read-only, because it comes from a calendar link."
            : "Read-only, because the calendar does not allow changes.";
    }

    private static void Fill(FrameworkElement line, TextBlock block, string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            line.Visibility = Visibility.Collapsed;
            return;
        }

        // Addresses inside the text can be clicked.
        var position = 0;
        foreach (Match match in Address().Matches(text))
        {
            if (!Uri.TryCreate(match.Value, UriKind.Absolute, out var address))
                continue;
            block.Inlines.Add(new Run { Text = text[position..match.Index] });
            var link = new Hyperlink { NavigateUri = address };
            link.Inlines.Add(new Run { Text = match.Value });
            block.Inlines.Add(link);
            position = match.Index + match.Length;
        }

        block.Inlines.Add(new Run { Text = text[position..] });
    }

    private void OnLinkClick(object sender, RoutedEventArgs e) => LinkLauncher.Open(_event);

    private void OnEditClick(object sender, RoutedEventArgs e) => _actions.Edit(EditButton);

    private void OnDuplicateClick(object sender, RoutedEventArgs e) => _actions.Duplicate();

    private void OnDeleteClick(object sender, RoutedEventArgs e) => _actions.Delete(DeleteButton);

    private void OnShowClick(object sender, RoutedEventArgs e) => _showInCalendar?.Invoke();

    [GeneratedRegex("""https?://[^\s<>"]*[^\s<>".,;:!?)\]']""", RegexOptions.IgnoreCase)]
    private static partial Regex Address();
}
