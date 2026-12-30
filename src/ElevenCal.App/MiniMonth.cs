using System.Globalization;
using ElevenCal.Core;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace ElevenCal;

/// <summary>The small month of the sidebar. It can be turned without moving the calendar next to it.</summary>
public sealed partial class MiniMonth : UserControl
{
    private const double DayHeight = 24;

    private readonly TextBlock _title = new()
    {
        FontWeight = FontWeights.SemiBold,
        VerticalAlignment = VerticalAlignment.Center,
        Margin = new Thickness(8, 0, 0, 0),
    };

    private readonly Button[] _days = new Button[42];
    private readonly DayOfWeek _firstDayOfWeek = CultureInfo.CurrentCulture.DateTimeFormat.FirstDayOfWeek;
    private DateOnly _month;
    private DateOnly _today;
    private CalendarPeriod? _period;

    public MiniMonth()
    {
        var head = new Grid { Height = 32 };
        head.ColumnDefinitions.Add(new ColumnDefinition());
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.Children.Add(_title);
        head.Children.Add(Arrow("", "Previous month", 1, -1));
        head.Children.Add(Arrow("", "Next month", 2, 1));

        // One stop for the Tab key. The arrow keys move between the days.
        var grid = new Grid { TabFocusNavigation = KeyboardNavigationMode.Once, XYFocusKeyboardNavigation = XYFocusKeyboardNavigationMode.Enabled };
        for (var i = 0; i < 7; i++)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(DayHeight) });
            var name = new TextBlock
            {
                Style = EventVisuals.Style("QuietTextStyle"),
                Text = CultureInfo.CurrentCulture.DateTimeFormat.ShortestDayNames[((int)_firstDayOfWeek + i) % 7],
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
            Grid.SetColumn(name, i);
            grid.Children.Add(name);
        }

        for (var i = 0; i < _days.Length; i++)
        {
            var index = i;
            var day = _days[i] = new Button { Height = DayHeight, HorizontalAlignment = HorizontalAlignment.Stretch };
            day.Click += (_, _) => DayClicked?.Invoke(First.AddDays(index));
            Grid.SetColumn(day, i % 7);
            Grid.SetRow(day, (i / 7) + 1);
            grid.Children.Add(day);
        }

        Content = new StackPanel { Children = { head, grid } };
    }

    public event Action<DateOnly>? DayClicked;

    private DateOnly First => CalendarPeriod.StartOfWeek(_month, _firstDayOfWeek);

    public void Show(CalendarPeriod period, DateOnly today)
    {
        if (_period == period && _today == today)
            return;
        (_period, _today) = (period, today);
        _month = new DateOnly(period.Day.Year, period.Day.Month, 1);
        Fill();
    }

    private Button Arrow(string glyph, string name, int column, int months)
    {
        var button = new Button
        {
            Style = EventVisuals.Style("IconButtonStyle"),
            Width = 28,
            Height = 28,
            Content = new FontIcon { Glyph = glyph, FontSize = 10 },
        };
        AutomationProperties.SetName(button, name);
        ToolTipService.SetToolTip(button, name);
        button.Click += (_, _) =>
        {
            // The period keeps it inside the years the calendar knows.
            _month = CalendarPeriod.Of(CalendarMode.Month, _month.AddMonths(months), _firstDayOfWeek).Day;
            Fill();
        };
        Grid.SetColumn(button, column);
        return button;
    }

    private void Fill()
    {
        var culture = CultureInfo.CurrentCulture;
        _title.Text = _month.ToString(culture.DateTimeFormat.YearMonthPattern, culture);
        // The month and agenda views would mark almost everything.
        var marked = _period!.Mode is CalendarMode.Month or CalendarMode.Agenda ? null : _period;
        for (var i = 0; i < _days.Length; i++)
        {
            var day = First.AddDays(i);
            _days[i].Content = day.Day.ToString(culture);
            _days[i].Style = EventVisuals.Style(
                day == _today ? "TodayStyle"
                : marked is not null && day >= marked.From && day <= marked.To ? "ShownDayStyle"
                : day.Month != _month.Month ? "OtherMonthDayStyle"
                : "DayButtonStyle");
            AutomationProperties.SetName(_days[i], AgendaText.LongDay(day, culture));
        }
    }
}
