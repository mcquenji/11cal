using System.Globalization;
using ElevenCal.Core;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.UI.ViewManagement;

namespace ElevenCal;

/// <summary>What a calendar grid shows: the days, their events, and how to draw them.</summary>
/// <param name="FindCalendar">Finds the calendar of an event for its colour and name.</param>
public sealed record CalendarContent(
    CalendarPeriod Period,
    IReadOnlyList<EventOccurrence> Events,
    Func<Guid, CalendarSource?> FindCalendar,
    DateTime Now,
    ElementTheme Theme)
{
    public DateOnly Today => DateOnly.FromDateTime(Now);

    /// <summary>Whether an event can be moved with the mouse.</summary>
    public Func<EventOccurrence, bool> CanEdit { get; init; } = _ => false;

    /// <summary>Whether a click on an empty place adds an event.</summary>
    public bool CanCreate { get; init; }

    /// <summary>The calendar of an event that is drawn with the mouse.</summary>
    public Guid NewEventsIn { get; init; }
}

/// <summary>Draws events as buttons in the colour of their calendar.</summary>
internal static class EventVisuals
{
    /// <summary>Height of a line of text in a block.</summary>
    private const double LineHeight = 16;

    /// <summary>At least the height of an event on a line of its own.</summary>
    private const double LongHeight = 24;

    private const string VideoGlyph = "";

    /// <summary>Stands for the calendar of events that are not added yet. They are striped and have a dashed outline.</summary>
    public static readonly Guid PreviewCalendar = Guid.Empty;

    private static readonly AccessibilitySettings Accessibility = new();

    public static Style Style(string key) => (Style)Application.Current.Resources[key];

    public static bool IsPast(EventOccurrence e, DateTime now) =>
        e.End <= now && !(e.IsAllDay && e.OccursOn(DateOnly.FromDateTime(now)));

    /// <summary>A timed event in the hours of a day.</summary>
    public static Button Block(EventBlock block, double height, CalendarContent content)
    {
        var e = block.Event;
        // Whole lines only, so nothing is cut in half at the lower edge.
        var lines = Math.Max(1, (int)((height - 5) / LineHeight));
        var text = new TextBlock
        {
            FontSize = 12,
            LineHeight = LineHeight,
            LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
            TextWrapping = lines == 1 ? TextWrapping.NoWrap : TextWrapping.WrapWholeWords,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxLines = lines,
        };
        if (e.IsMeeting)
            text.Inlines.Add(new Run { Text = VideoGlyph + " ", FontFamily = new FontFamily("Segoe Fluent Icons") });
        text.Inlines.Add(new Run { Text = e.Title, FontWeight = FontWeights.SemiBold });
        if (lines > 1 && !block.IsCovered)
        {
            text.Inlines.Add(new LineBreak());
            text.Inlines.Add(new Run { Text = AgendaText.When(e, e.FirstDay, CultureInfo.CurrentCulture) });
        }

        if (lines > 2 && e.Place is { } place)
        {
            text.Inlines.Add(new LineBreak());
            text.Inlines.Add(new Run { Text = place.ReplaceLineEndings(", ") });
        }

        return Finish(new Button
        {
            Style = Style("EventBlockStyle"),
            BorderBrush = new SolidColorBrush(ColorOf(e, content)),
            Background = Fill(e, content, 0.2),
            Content = text,
        }, height, e, content);
    }

    /// <summary>An event on a line of its own. Long ones are a bar, others get a dot and their time.</summary>
    public static Button Line(EventBar bar, bool showTime, CalendarContent content)
    {
        var e = bar.Event;
        var title = new TextBlock { FontSize = 12, Text = e.Title, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        if (CalendarLayout.IsBar(e))
        {
            var (left, right) = (bar.StartsBefore ? 0 : 4, bar.EndsAfter ? 0 : 4);
            return Finish(new Button
            {
                Style = Style("EventLineStyle"),
                Background = Fill(e, content, 0.32),
                Content = title,
                Margin = new Thickness(bar.StartsBefore ? 0 : 3, 0, bar.EndsAfter ? 0 : 3, 0),
                CornerRadius = new CornerRadius(left, right, right, left),
            }, LongHeight, e, content);
        }

        var line = new Grid { ColumnSpacing = 6, VerticalAlignment = VerticalAlignment.Center };
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        line.ColumnDefinitions.Add(new ColumnDefinition());
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        line.Children.Add(new Ellipse { Width = 6, Height = 6, Fill = new SolidColorBrush(ColorOf(e, content)) });
        Grid.SetColumn(title, 1);
        line.Children.Add(title);
        if (showTime)
        {
            var time = new TextBlock { Style = Style("QuietTextStyle"), Text = e.Start.ToString("t", CultureInfo.CurrentCulture) };
            Grid.SetColumn(time, 2);
            line.Children.Add(time);
        }

        return Finish(new Button { Style = Style("EventLineStyle"), Content = line, Margin = new Thickness(3, 0, 3, 0) }, LongHeight, e, content);
    }

    private static Button Finish(Button button, double height, EventOccurrence e, CalendarContent content)
    {
        var when = AgendaText.When(e, e.FirstDay, CultureInfo.CurrentCulture);
        button.Tag = e;
        if (e.CalendarId == PreviewCalendar)
        {
            button.Style = Style("PreviewStyle");
            button.BorderBrush = new SolidColorBrush(ColorOf(e, content));
            button.Background = Fill(e, content, 0.12);
            var stripes = Stripes(height, button.BorderBrush);
            var text = (FrameworkElement)button.Content;
            button.Content = null;
            text.Margin = new Thickness(8, text.VerticalAlignment == VerticalAlignment.Center ? 0 : 2, 3, 0);
            button.Content = new Grid { Children = { stripes, text } };
            button.IsHitTestVisible = button.IsTabStop = false;
        }

        button.Opacity = IsPast(e, content.Now) ? 0.6 : 1;
        AutomationProperties.SetName(button, string.Join(", ", new[]
        {
            e.Title, when, e.Place, content.FindCalendar(e.CalendarId)?.Name,
        }.Where(s => !string.IsNullOrEmpty(s))));
        ToolTipService.SetToolTip(button, $"{e.Title}\n{when}");
        return button;
    }

    private static Windows.UI.Color ColorOf(EventOccurrence e, CalendarContent content) =>
        Colors.Parse(content.FindCalendar(e.CalendarId)?.Color ?? "#808080");

    /// <summary>
    /// Slanted lines over a whole button. They are a line that goes back and forth and turns outside of the visible part,
    /// because a gradient that repeats makes everything around it pale.
    /// </summary>
    private static Canvas Stripes(double height, Brush brush)
    {
        const double distance = 9;
        const double widest = 1600;
        var (top, bottom) = (-distance, height + distance);
        var points = new PointCollection();
        for (var x = 0.0; x < widest + bottom; x += 2 * distance)
        {
            points.Add(new(x - top, top));
            points.Add(new(x - bottom, bottom));
            points.Add(new(x - bottom + distance, bottom));
            points.Add(new(x - top + distance, top));
        }

        var stripes = new Canvas { IsHitTestVisible = false };
        stripes.Children.Add(new Polyline { Points = points, Stroke = brush, StrokeThickness = 2.5, Opacity = 0.28 });
        return stripes;
    }

    /// <summary>A tint of the calendar's colour. It is opaque, because events can lie on top of each other.</summary>
    private static SolidColorBrush Fill(EventOccurrence e, CalendarContent content, double strength)
    {
        if (Accessibility.HighContrast)
            return (SolidColorBrush)Application.Current.Resources["SystemColorWindowColorBrush"];

        var color = ColorOf(e, content);
        var isLight = content.Theme == ElementTheme.Light;
        var paper = isLight ? 255 : 44;
        // Dark paper swallows more of the colour.
        var share = isLight ? strength : strength + 0.1;
        byte Mix(byte channel) => (byte)Math.Round((channel * share) + (paper * (1 - share)));
        return new SolidColorBrush(Windows.UI.Color.FromArgb(255, Mix(color.R), Mix(color.G), Mix(color.B)));
    }
}
