using System.Globalization;
using ElevenCal.Core;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace ElevenCal;

/// <summary>The day and week views: a column with hours for each day, and a row for all-day events above.</summary>
public sealed partial class TimeGrid : UserControl
{
    private const double HourHeight = 48;
    private const double LabelWidth = 54;
    private const double BarHeight = 20;

    /// <summary>Where the hours start when the current time does not decide it.</summary>
    private const double MorningHour = 7.6;

    private readonly Grid _heads = new();
    private readonly Grid _bars = new() { Padding = new Thickness(0, 0, 0, 5), RowSpacing = 2 };
    private readonly Grid _hours = new() { Height = 24 * HourHeight };
    private readonly ScrollViewer _barScroller;
    private readonly ScrollViewer _hourScroller;
    private readonly List<Button> _buttons = [];
    private FrameworkElement? _nowLine;
    private bool _hasScrolled;

    public TimeGrid()
    {
        _barScroller = new ScrollViewer { Content = _bars, MaxHeight = 5.5 * (BarHeight + 2) };
        _hourScroller = new ScrollViewer { Content = _hours };
        var line = new Border { Style = EventVisuals.Style("GridLineStyle"), BorderThickness = new Thickness(0, 0, 0, 1) };
        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition());
        Grid.SetRow(_barScroller, 1);
        Grid.SetRow(line, 1);
        Grid.SetRow(_hourScroller, 2);
        root.Children.Add(_heads);
        root.Children.Add(_barScroller);
        root.Children.Add(line);
        root.Children.Add(_hourScroller);
        Content = root;
        AutomationProperties.SetName(_hourScroller, "Hours");
        _hourScroller.SizeChanged += (_, _) => ScrollToStart();
        HandleDragging();
    }

    public event Action<EventOccurrence, FrameworkElement>? EventClicked;

    public event Action<DateOnly>? DayClicked;

    public void Show(CalendarContent content)
    {
        var period = content.Period;
        EndDrag();
        _content = content;
        _buttons.Clear();
        foreach (var grid in new[] { _heads, _bars, _hours })
        {
            grid.Children.Clear();
            grid.ColumnDefinitions.Clear();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(LabelWidth) });
            for (var i = 0; i < period.Days; i++)
                grid.ColumnDefinitions.Add(new ColumnDefinition());
        }

        AddHeads(content);
        AddBars(content);
        AddLines(period.Days);
        _nowLine = null;
        for (var i = 0; i < period.Days; i++)
            AddDay(content, period.From.AddDays(i), i + 1);
        UpdateNow(content.Now);
        ScrollToStart();
    }

    /// <summary>Moves the line that marks the current time.</summary>
    public void UpdateNow(DateTime now)
    {
        if (_nowLine is not null)
            _nowLine.Margin = new Thickness(0, Math.Max(0, (now.TimeOfDay.TotalHours * HourHeight) - 4), 0, 0);
    }

    /// <summary>The button of an event, scrolled into view.</summary>
    public FrameworkElement? Reveal(EventOccurrence e)
    {
        if (_buttons.FirstOrDefault(b => ((EventOccurrence)b.Tag).IsSame(e)) is not { } button)
            return null;
        UpdateLayout();
        if (!CalendarLayout.IsBar(e))
        {
            var top = Math.Max(0, (e.Start.TimeOfDay.TotalHours - 1) * HourHeight);
            _hasScrolled = _hourScroller.ChangeView(null, top, null, disableAnimation: true);
            UpdateLayout();
        }

        return button;
    }

    /// <summary>Shows the morning, or the current time if that is not visible then, once. After that the place the user scrolled to stays.</summary>
    private void ScrollToStart()
    {
        if (_hasScrolled || _hourScroller.ActualHeight == 0)
            return;
        var hour = MorningHour;
        if (_nowLine is not null)
        {
            var now = DateTime.Now.TimeOfDay.TotalHours;
            hour = Math.Min(Math.Max(hour, now + 2 - (_hourScroller.ActualHeight / HourHeight)), Math.Max(0, now - 1));
        }

        _hourScroller.UpdateLayout();
        _hasScrolled = _hourScroller.ChangeView(null, hour * HourHeight, null, disableAnimation: true);
    }

    private void AddHeads(CalendarContent content)
    {
        var culture = CultureInfo.CurrentCulture;
        for (var i = 0; i < content.Period.Days; i++)
        {
            var day = content.Period.From.AddDays(i);
            var isToday = day == content.Today;
            var number = new TextBlock
            {
                Text = day.Day.ToString(culture),
                FontSize = 20,
                LineHeight = 28,
                FontWeight = FontWeights.SemiBold,
            };
            if (isToday)
                number.Style = EventVisuals.Style("TodayTextStyle");
            var text = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            text.Children.Add(number);
            text.Children.Add(new TextBlock
            {
                Style = EventVisuals.Style(isToday ? "TodayTextStyle" : "QuietTextStyle"),
                Text = day.ToString(content.Period.Days == 1 ? "dddd" : "ddd", culture),
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(0, 0, 0, 4),
            });

            var isLink = content.Period.Days > 1;
            var head = new Button { Style = EventVisuals.Style("DayHeadStyle"), Content = text, IsHitTestVisible = isLink, IsTabStop = isLink };
            AutomationProperties.SetName(head, AgendaText.LongDay(day, culture));
            head.Click += (_, _) => DayClicked?.Invoke(day);
            Grid.SetColumn(head, i + 1);
            _heads.Children.Add(head);
            if (!isToday)
                continue;
            var mark = new Border { Style = EventVisuals.Style("TodayLineStyle") };
            Grid.SetColumn(mark, i + 1);
            _heads.Children.Add(mark);
        }
    }

    private void AddBars(CalendarContent content)
    {
        var bars = CalendarLayout.Row(content.Events.Where(CalendarLayout.IsBar), content.Period.From, content.Period.Days);
        _bars.RowDefinitions.Clear();
        for (var lane = 0; lane <= bars.Select(b => b.Lane).DefaultIfEmpty(0).Max(); lane++)
            _bars.RowDefinitions.Add(new RowDefinition { Height = new GridLength(BarHeight) });
        _bars.Children.Add(new TextBlock
        {
            Style = EventVisuals.Style("QuietTextStyle"),
            Text = "All day",
            FontSize = 11,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 8, 0),
        });
        foreach (var bar in bars)
        {
            var button = Add(EventVisuals.Line(bar, showTime: false, content));
            Grid.SetRow(button, bar.Lane);
            Grid.SetColumn(button, bar.First + 1);
            Grid.SetColumnSpan(button, bar.Last - bar.First + 1);
            _bars.Children.Add(button);
        }
    }

    private void AddLines(int days)
    {
        var culture = CultureInfo.CurrentCulture;
        // "8 AM" is enough where the clock has twelve hours.
        var format = culture.DateTimeFormat.ShortTimePattern.Contains('t') ? "h tt" : "t";
        for (var half = 1; half < 48; half++)
        {
            var isHour = half % 2 == 0;
            var top = half * HourHeight / 2;
            var line = new Border
            {
                Style = EventVisuals.Style(isHour ? "GridLineStyle" : "HalfHourLineStyle"),
                BorderThickness = new Thickness(0, 1, 0, 0),
                Height = 1,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, top, 0, 0),
            };
            Grid.SetColumn(line, 1);
            Grid.SetColumnSpan(line, days);
            _hours.Children.Add(line);
            if (!isHour)
                continue;
            _hours.Children.Add(new TextBlock
            {
                Style = EventVisuals.Style("QuietTextStyle"),
                Text = new TimeOnly(half / 2, 0).ToString(format, culture),
                FontSize = 11,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, top - 8, 8, 0),
            });
        }
    }

    private void AddDay(CalendarContent content, DateOnly day, int column)
    {
        var isWeekend = day.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday;
        var background = new Border
        {
            Style = EventVisuals.Style(isWeekend ? "WeekendStyle" : "GridLineStyle"),
            BorderThickness = new Thickness(1, 0, 0, 0),
        };
        Grid.SetColumn(background, column);
        _hours.Children.Add(background);

        var panel = new DayPanel { Margin = new Thickness(2, 0, 4, 0) };
        foreach (var block in CalendarLayout.Day(content.Events, day))
            panel.Add(Add(EventVisuals.Block(block, (block.EndHour - block.StartHour) * HourHeight, content)), block);
        Grid.SetColumn(panel, column);
        _hours.Children.Add(panel);
        if (day != content.Today)
            return;

        var now = new Grid { Height = 8, VerticalAlignment = VerticalAlignment.Top, IsHitTestVisible = false };
        now.Children.Add(new Border { Style = EventVisuals.Style("NowLineStyle"), Height = 2, Margin = new Thickness(0, 3, 0, 0) });
        now.Children.Add(new Border
        {
            Style = EventVisuals.Style("NowLineStyle"),
            Width = 8,
            Height = 8,
            CornerRadius = new CornerRadius(4),
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(-4, 0, 0, 0),
        });
        Grid.SetColumn(now, column);
        Canvas.SetZIndex(now, 1);
        _hours.Children.Add(now);
        _nowLine = now;
    }

    private Button Add(Button button)
    {
        _buttons.Add(button);
        button.Click += (_, _) => EventClicked?.Invoke((EventOccurrence)button.Tag, button);
        return button;
    }

    /// <summary>Places the events of one day by their time, and next to each other by fractions of the width.</summary>
    private sealed partial class DayPanel : Panel
    {
        private readonly List<EventBlock> _blocks = [];

        public void Add(UIElement element, EventBlock block)
        {
            _blocks.Add(block);
            Children.Add(element);
        }

        protected override Size MeasureOverride(Size availableSize)
        {
            for (var i = 0; i < Children.Count; i++)
            {
                var area = Area(_blocks[i], availableSize.Width);
                Children[i].Measure(new Size(area.Width, area.Height));
            }

            return new Size(0, 24 * HourHeight);
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            for (var i = 0; i < Children.Count; i++)
                Children[i].Arrange(Area(_blocks[i], finalSize.Width));
            return finalSize;
        }

        private static Rect Area(EventBlock block, double width) => new(
            block.Left * width, block.StartHour * HourHeight, block.Width * width, (block.EndHour - block.StartHour) * HourHeight);
    }
}
