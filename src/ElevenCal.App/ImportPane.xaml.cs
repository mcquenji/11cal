using System.Globalization;
using ElevenCal.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Shapes;

namespace ElevenCal;

/// <summary>An event of a file in the list.</summary>
public sealed class ImportItem(FileEvent e)
{
    internal FileEvent Event { get; } = e;
    public string Title { get; } = e.First.Title;
    public string When { get; } = Describe(e.First);

    /// <summary>What a screen reader says.</summary>
    public override string ToString() => $"{Title}, {When}";

    private static string Describe(EventOccurrence e)
    {
        var culture = CultureInfo.CurrentCulture;
        var when = $"{e.FirstDay.ToString("ddd", culture)}, {e.FirstDay.ToString("d", culture)}, {AgendaText.When(e, e.FirstDay, culture)}";
        return e.Repeats is null ? when : $"{when}, {char.ToLowerInvariant(e.Repeats[0])}{e.Repeats[1..]}";
    }
}

/// <summary>Asks which events of a file to add, and to which calendar. The calendar next to it shows them meanwhile.</summary>
public sealed partial class ImportPane : UserControl
{
    private readonly CalendarService _calendars;
    private readonly List<ImportItem> _items;
    private CalendarChoice _choice;
    private HashSet<string> _selected = [];

    internal ImportPane(CalendarService calendars, string file, List<FileEvent> events)
    {
        _calendars = calendars;
        _items = events.Select(e => new ImportItem(e)).ToList();
        InitializeComponent();
        FileText.Text = System.IO.Path.GetFileName(file);
        ToolTipService.SetToolTip(FileText, file);

        var choices = CalendarChoice.All(calendars);
        _choice = choices.Find(c => c.Source is not null && c.Source == calendars.DefaultCalendar) ?? choices[0];
        foreach (var choice in choices)
            ChoicesPanel.Children.Add(RadioOf(choice));

        EventsList.ItemsSource = _items;
        EventsList.SelectAll();
        Refresh();
    }

    /// <summary>Raised when other events or another calendar are chosen.</summary>
    public event Action? Changed;

    /// <summary>Raised when it is over. Without a change it was cancelled.</summary>
    public event Action<EventChange?, CalendarSource?, int>? Finished;

    public DateOnly FirstDay => _items[0].Event.First.FirstDay;

    /// <summary>The colour that the events will have.</summary>
    public string Color => _choice.Color;

    /// <summary>Whether an event of the calendar gets updated by one of the file.</summary>
    public bool Replaces(EventOccurrence e) => e.CalendarId == _choice.Source?.Id && _selected.Contains(e.Uid);

    public bool IsBusy => !CancelButton.IsEnabled;

    /// <summary>The events that would be added.</summary>
    internal List<FileEvent> Selected => EventsList.SelectedItems.Cast<ImportItem>().Select(i => i.Event).ToList();

    /// <summary>All events of the file on some days, by their UID.</summary>
    internal ILookup<string, EventOccurrence> Preview(CalendarPeriod period) => IcsReader
        .Read(_items.Select(i => new EventResource(i.Event.Text)), EventVisuals.PreviewCalendar, period.From, period.To, TimeZoneInfo.Local)
        .ToLookup(e => e.Uid);

    public void Cancel()
    {
        if (!IsBusy)
            Finished?.Invoke(null, null, 0);
    }

    private RadioButton RadioOf(CalendarChoice choice)
    {
        var text = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis };
        text.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = choice.Name });
        var line = new Grid { ColumnSpacing = 8 };
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        line.ColumnDefinitions.Add(new ColumnDefinition());
        line.Children.Add(new Ellipse { Width = 10, Height = 10, Fill = choice.Brush });
        Grid.SetColumn(text, 1);
        line.Children.Add(text);
        var radio = new RadioButton { Content = line, GroupName = "Calendar", IsChecked = choice == _choice, MinWidth = 0 };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(radio, choice.ToString());
        ToolTipService.SetToolTip(radio, choice.ToString());
        radio.Checked += (_, _) =>
        {
            _choice = choice;
            Refresh();
            Changed?.Invoke();
        };
        return radio;
    }

    private void Refresh()
    {
        var selected = Selected;
        _selected = selected.Select(e => e.Uid).ToHashSet();
        AddButton.Content = selected.Count == 1 ? "Add 1 event" : $"Add {selected.Count} events";
        AddButton.IsEnabled = selected.Count > 0 && !IsBusy;
        AllBox.IsChecked = selected.Count == _items.Count ? true : selected.Count == 0 ? false : null;

        var known = _choice.Source is { } calendar ? _calendars.CountKnown(selected, calendar) : 0;
        KnownText.Visibility = known > 0 ? Visibility.Visible : Visibility.Collapsed;
        KnownText.Text = known == 1
            ? "1 of the events is in this calendar already. It gets updated."
            : $"{known} of the events are in this calendar already. They get updated.";
    }

    private void OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        Refresh();
        Changed?.Invoke();
    }

    private void OnAllClick(object sender, RoutedEventArgs e)
    {
        // The box goes from a dash to empty, but all is what one wants after leaving out some.
        if (EventsList.SelectedItems.Count < _items.Count)
            EventsList.SelectAll();
        else
            EventsList.SelectedItems.Clear();
        Refresh();
    }

    private async void OnAddClick(object sender, RoutedEventArgs e)
    {
        var events = Selected;
        ErrorBar.IsOpen = false;
        Progress.Maximum = events.Count;
        Progress.Value = 0;
        ProgressText.Text = $"Adding {events.Count} events…";
        SetBusy(true);
        try
        {
            var calendar = _choice.Take(_calendars);
            var change = await _calendars.ImportAsync(events, calendar, new Progress<int>(done =>
            {
                Progress.Value = done;
                ProgressText.Text = $"Added {done} of {events.Count} events";
            }));
            Finished?.Invoke(change, calendar, events.Count);
        }
        catch (Exception error)
        {
            ErrorBar.Message = error is CalendarException ? error.Message : "Something went wrong: " + error.Message;
            ErrorBar.IsOpen = true;
        }
        finally
        {
            SetBusy(false);
        }
    }

    private void OnCancelClick(object sender, RoutedEventArgs e) => Cancel();

    private void SetBusy(bool busy)
    {
        CancelButton.IsEnabled = EventsList.IsEnabled = !busy;
        ProgressPanel.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        Refresh();
    }
}
