using System.Globalization;
using ElevenCal.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace ElevenCal;

/// <summary>The month view: a row for each week, with as many events per day as fit.</summary>
public sealed partial class MonthGrid : UserControl
{
    private const double HeadHeight = 30;
    private const double NumberHeight = 30;
    private const double LineHeight = 20;
    private const double LineGap = 2;

    /// <summary>Narrower days have no room for the time next to the title.</summary>
    private const double TimeWidth = 116;

    private readonly Grid _root = new();
    private readonly List<Button> _buttons = [];
    private CalendarContent? _content;
    private (int Lanes, bool ShowTime) _fit;
    private int _wheel;

    public MonthGrid()
    {
        Content = _root;
        SizeChanged += (_, _) =>
        {
            if (_content is not null && Measure(_content) != _fit)
                Build(_content);
        };
        PointerWheelChanged += OnWheel;
        HandleDragging();
    }

    public event Action<EventOccurrence, FrameworkElement>? EventClicked;

    public event Action<DateOnly>? DayClicked;

    /// <summary>Raised with the number of months to go forward, or back if negative.</summary>
    public event Action<int>? Scrolled;

    public void Show(CalendarContent content)
    {
        _content = content;
        Build(content);
    }

    /// <summary>The button of an event, or null when there was no room for it.</summary>
    public FrameworkElement? Reveal(EventOccurrence e) => _buttons.FirstOrDefault(b => ((EventOccurrence)b.Tag).IsSame(e));

    private (int Lanes, bool ShowTime) Measure(CalendarContent content)
    {
        var weeks = content.Period.Days / 7;
        var height = ((ActualHeight - HeadHeight) / weeks) - NumberHeight;
        return (Math.Max(1, (int)(height / (LineHeight + LineGap))), ActualWidth / 7 >= TimeWidth);
    }

    private void Build(CalendarContent content)
    {
        EndDrag();
        _fit = Measure(content);
        _buttons.Clear();
        _root.Children.Clear();
        _root.RowDefinitions.Clear();
        _root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(HeadHeight) });

        var names = NewRow();
        for (var i = 0; i < 7; i++)
        {
            var name = new TextBlock
            {
                Style = EventVisuals.Style("QuietTextStyle"),
                Text = content.Period.From.AddDays(i).ToString("ddd", CultureInfo.CurrentCulture),
                Margin = new Thickness(10, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
            };
            Grid.SetColumn(name, i);
            names.Children.Add(name);
        }

        _root.Children.Add(names);
        for (var week = 0; week < content.Period.Days / 7; week++)
        {
            _root.RowDefinitions.Add(new RowDefinition());
            var row = BuildWeek(content, content.Period.From.AddDays(week * 7));
            Grid.SetRow(row, week + 1);
            _root.Children.Add(row);
        }
    }

    private Grid BuildWeek(CalendarContent content, DateOnly from)
    {
        var row = NewRow();
        row.RowSpacing = LineGap;
        row.RowDefinitions.Add(new RowDefinition { Height = new GridLength(NumberHeight - LineGap) });
        for (var lane = 0; lane < _fit.Lanes; lane++)
            row.RowDefinitions.Add(new RowDefinition { Height = new GridLength(LineHeight) });
        row.RowDefinitions.Add(new RowDefinition());

        var (shown, hidden) = CalendarLayout.Fit(CalendarLayout.Row(content.Events, from, 7), 7, _fit.Lanes);
        // The cells come first, because bars reach over several of them.
        for (var i = 0; i < 7; i++)
        {
            var isWeekend = from.AddDays(i).DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday;
            var cell = new Border
            {
                Style = EventVisuals.Style(isWeekend ? "WeekendStyle" : "GridLineStyle"),
                BorderThickness = new Thickness(i == 0 ? 0 : 1, 1, 0, 0),
            };
            Grid.SetRowSpan(cell, row.RowDefinitions.Count);
            Place(cell, 0, i);
        }

        for (var i = 0; i < 7; i++)
        {
            var day = from.AddDays(i);
            Place(DayNumber(content, day), 0, i);
            foreach (var bar in shown.Where(b => b.First == i).OrderBy(b => b.Lane))
            {
                var button = EventVisuals.Line(bar, _fit.ShowTime, content);
                button.Click += (_, _) => EventClicked?.Invoke(bar.Event, button);
                _buttons.Add(button);
                Grid.SetColumnSpan(button, bar.Last - bar.First + 1);
                Place(button, bar.Lane + 1, i);
            }

            if (hidden[i] > 0)
                Place(MoreButton(day, hidden[i]), _fit.Lanes, i);
        }

        return row;

        void Place(FrameworkElement element, int line, int column)
        {
            Grid.SetRow(element, line);
            Grid.SetColumn(element, column);
            row.Children.Add(element);
        }
    }

    private Button DayNumber(CalendarContent content, DateOnly day)
    {
        var culture = CultureInfo.CurrentCulture;
        var isToday = day == content.Today;
        // The first of a month says which month begins.
        var isFirst = day.Day == 1 && !isToday;
        var number = new Button
        {
            Style = EventVisuals.Style(isToday ? "TodayStyle" : day.Month == content.Period.Day.Month ? "DayButtonStyle" : "OtherMonthDayStyle"),
            Content = isFirst
                ? day.ToString(culture.DateTimeFormat.MonthDayPattern.Replace("MMMM", "MMM"), culture)
                : day.Day.ToString(culture),
            MinWidth = 24,
            Height = 24,
            Padding = isFirst ? new Thickness(6, 0, 6, 0) : default,
            Margin = new Thickness(4, 4, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
        };
        AutomationProperties.SetName(number, AgendaText.LongDay(day, culture));
        number.Click += (_, _) => DayClicked?.Invoke(day);
        return number;
    }

    private Button MoreButton(DateOnly day, int count)
    {
        var more = new Button { Style = EventVisuals.Style("MoreStyle"), Content = $"+{count} more", Margin = new Thickness(3, 0, 3, 0) };
        AutomationProperties.SetName(more, $"{count} more on {AgendaText.LongDay(day, CultureInfo.CurrentCulture)}");
        more.Click += (_, _) => DayClicked?.Invoke(day);
        return more;
    }

    private static Grid NewRow()
    {
        var row = new Grid();
        for (var i = 0; i < 7; i++)
            row.ColumnDefinitions.Add(new ColumnDefinition());
        return row;
    }

    private void OnWheel(object sender, PointerRoutedEventArgs e)
    {
        // Touchpads send many small steps, so wait until they add up to a notch of a wheel.
        _wheel += e.GetCurrentPoint(this).Properties.MouseWheelDelta;
        var months = _wheel / 120;
        _wheel %= 120;
        e.Handled = true;
        if (months != 0 && !IsDragging)
            Scrolled?.Invoke(-months);
    }
}
