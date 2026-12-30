using ElevenCal.Core;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.Foundation;

namespace ElevenCal;

/// <summary>What the mouse does with events and with empty time: add, move, and make longer or shorter.</summary>
public sealed partial class TimeGrid
{
    /// <summary>How close to its upper or lower edge an event is resized instead of moved.</summary>
    private const double EdgeHeight = 6;

    /// <summary>This close to the upper or lower end of the visible hours, dragging scrolls.</summary>
    private const double ScrollZone = 28;

    /// <summary>Minutes that times snap to.</summary>
    private const int Snap = 15;

    private static readonly TimeSpan Shortest = TimeSpan.FromMinutes(Snap);

    /// <summary>What takes a whole day moves to the row above the hours, and out of reach of the mouse.</summary>
    private static readonly TimeSpan Longest = TimeSpan.FromDays(1) - Shortest;

    private readonly List<(Panel Parent, FrameworkElement Element)> _ghosts = [];
    private readonly DispatcherQueueTimer _scrollTimer = DispatcherQueue.GetForCurrentThread().CreateTimer();
    private CalendarContent? _content;
    private Drag? _drag;
    private bool _ignoresTap;
    private InputSystemCursorShape _cursor = InputSystemCursorShape.Arrow;

    private enum DragKind
    {
        New,
        Move,
        Start,
        End,
    }

    /// <summary>Raised when empty time was clicked, or selected by dragging, which also gives an end.</summary>
    public event Action<DateTime, DateTime?, bool>? TimeSelected;

    /// <summary>Raised when an event was dropped at another time. It stays there until <see cref="EndDrag"/>.</summary>
    public event Action<EventOccurrence, DateTime, DateTime>? EventMoved;

    /// <summary>Raised when what was dragged is gone from the grid.</summary>
    public event Action? DragEnded;

    /// <summary>While this is set, new content would tear the event out of the person's hand.</summary>
    public bool IsDragging => _drag is { IsMoving: true };

    /// <summary>What is dragged or was dropped, to place a menu next to it.</summary>
    public FrameworkElement? Ghost => _ghosts.Count == 0 ? null
        : _ghosts[^1].Element is DayPanel { Children: [FrameworkElement block, ..] } ? block : _ghosts[^1].Element;

    public void EndDrag()
    {
        if (_drag is not { } drag)
            return;
        _drag = null;
        _scrollTimer.Stop();
        foreach (var (parent, element) in _ghosts)
            parent.Children.Remove(element);
        _ghosts.Clear();
        Dim(drag.Event, false);
        SetCursor(InputSystemCursorShape.Arrow);
        if (!drag.IsMoving)
            return;
        drag.Area.ReleasePointerCaptures();
        DragEnded?.Invoke();
    }

    /// <summary>Puts back what is being dragged.</summary>
    public bool CancelDrag()
    {
        if (_drag is not { IsMoving: true, IsDone: false })
            return false;
        EndDrag();
        return true;
    }

    private void HandleDragging()
    {
        _scrollTimer.Interval = TimeSpan.FromMilliseconds(16);
        _scrollTimer.Tick += (_, _) => ScrollAlong();
        foreach (var area in new[] { _hours, _bars })
        {
            // Without a background, empty places do not get any input.
            area.Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent);
            // The buttons of the events keep these to themselves otherwise.
            area.AddHandler(PointerPressedEvent, new PointerEventHandler((_, e) => OnPressed(area, e)), handledEventsToo: true);
            area.AddHandler(PointerMovedEvent, new PointerEventHandler((_, e) => OnMoved(area, e)), handledEventsToo: true);
            area.AddHandler(PointerReleasedEvent, new PointerEventHandler((_, _) => OnReleased()), handledEventsToo: true);
            area.PointerCaptureLost += (_, e) =>
            {
                if (ReferenceEquals(e.OriginalSource, area))
                    CancelDrag();
            };
            area.PointerExited += (_, _) =>
            {
                if (!IsDragging)
                    SetCursor(InputSystemCursorShape.Arrow);
            };
            area.Tapped += (_, e) => OnTapped(area, e);
        }
    }

    private void OnPressed(Grid area, PointerRoutedEventArgs e)
    {
        _ignoresTap = false;
        var point = e.GetCurrentPoint(area);
        if (_content is null || IsDragging || !point.Properties.IsLeftButtonPressed
            // A finger scrolls.
            || point.PointerDeviceType == PointerDeviceType.Touch
            || point.Position.X < LabelWidth)
            return;

        var button = Dragging.FindButton(e.OriginalSource, area);
        var dragged = button?.Tag as EventOccurrence;
        if (button is null ? !_content.CanCreate : dragged is null || !_content.CanEdit(dragged))
            return;
        var kind = dragged is null ? DragKind.New : KindAt(button!, e);
        _drag = new Drag(area, button, dragged, kind, point.Position) { Last = PlaceOf(area, e) };
    }

    private void OnMoved(Grid area, PointerRoutedEventArgs e)
    {
        if (_drag is not { } drag)
        {
            var button = Dragging.FindButton(e.OriginalSource, area);
            var canResize = button?.Tag is EventOccurrence found && _content!.CanEdit(found) && KindAt(button, e) != DragKind.Move
                && e.Pointer.PointerDeviceType != PointerDeviceType.Touch;
            SetCursor(canResize ? InputSystemCursorShape.SizeNorthSouth : InputSystemCursorShape.Arrow);
            return;
        }

        if (drag.IsDone || drag.Area != area)
            return;
        var point = e.GetCurrentPoint(area);
        if (!drag.IsMoving)
        {
            if (!point.Properties.IsLeftButtonPressed)
            {
                // It was released somewhere else.
                _drag = null;
                return;
            }

            if (!Dragging.IsFar(drag.From, point.Position))
                return;
            // Taken away from the button, so that letting go is no click.
            drag.Button?.ReleasePointerCapture(e.Pointer);
            if (!area.CapturePointer(e.Pointer))
            {
                _drag = null;
                return;
            }

            drag.IsMoving = _ignoresTap = true;
            Dim(drag.Event, true);
            SetCursor(drag.Kind switch
            {
                DragKind.Move => InputSystemCursorShape.SizeAll,
                DragKind.New => InputSystemCursorShape.Arrow,
                _ => InputSystemCursorShape.SizeNorthSouth,
            });
            if (area == _hours)
                _scrollTimer.Start();
        }

        drag.Last = PlaceOf(area, e);
        Update(drag);
    }

    private void OnReleased()
    {
        if (_drag is not { IsDone: false } drag)
            return;
        if (!drag.IsMoving)
        {
            _drag = null;
            return;
        }

        drag.IsDone = true;
        _scrollTimer.Stop();
        drag.Area.ReleasePointerCaptures();
        SetCursor(InputSystemCursorShape.Arrow);
        if (drag.Event is null)
            TimeSelected?.Invoke(drag.Start, drag.End, drag.Area == _bars);
        else if ((drag.Start, drag.End) != (drag.Event.Start, drag.Event.End))
            EventMoved?.Invoke(drag.Event, drag.Start, drag.End);
        else
            EndDrag();
    }

    private void OnTapped(Grid area, TappedRoutedEventArgs e)
    {
        var point = e.GetPosition(area);
        if (_ignoresTap || _content is not { CanCreate: true } || point.X < LabelWidth || Dragging.FindButton(e.OriginalSource, area) is not null)
            return;
        var day = _content.Period.From.AddDays(ColumnAt(point.X)).ToDateTime(TimeOnly.MinValue);
        if (area == _bars)
            TimeSelected?.Invoke(day, null, true);
        else
            TimeSelected?.Invoke(day.AddMinutes(Math.Min(47, Math.Floor(point.Y / HourHeight * 2)) * 30), null, false);
    }

    /// <summary>Whether a press at this place moves the event, or one of its ends.</summary>
    private DragKind KindAt(Button button, PointerRoutedEventArgs e)
    {
        var dragged = (EventOccurrence)button.Tag;
        if (CalendarLayout.IsBar(dragged))
            return DragKind.Move;
        var y = e.GetCurrentPoint(button).Position.Y;
        var edge = Math.Min(EdgeHeight, button.ActualHeight / 4);
        var day = DayOf(button);
        // An event that goes on past midnight has only one of its ends in each of the two columns.
        if (y >= button.ActualHeight - edge && dragged.End <= day.AddDays(1))
            return DragKind.End;
        return y <= edge && dragged.Start >= day ? DragKind.Start : DragKind.Move;
    }

    private DateTime DayOf(Button button) =>
        _content!.Period.From.AddDays(Math.Max(0, Grid.GetColumn((FrameworkElement)button.Parent) - 1)).ToDateTime(TimeOnly.MinValue);

    private int ColumnAt(double x)
    {
        var days = _content!.Period.Days;
        return Math.Clamp((int)((x - LabelWidth) / ((_hours.ActualWidth - LabelWidth) / days)), 0, days - 1);
    }

    /// <summary>Where the mouse is in the visible part, which stays the same while the hours scroll below it.</summary>
    private Point PlaceOf(Grid area, PointerRoutedEventArgs e) => e.GetCurrentPoint(area == _hours ? _hourScroller : area).Position;

    private void ScrollAlong()
    {
        if (_drag is not { IsMoving: true, IsDone: false } drag)
            return;
        var y = drag.Last.Y;
        var bottom = _hourScroller.ActualHeight - ScrollZone;
        var distance = y < ScrollZone ? y - ScrollZone : y > bottom ? y - bottom : 0;
        if (distance == 0)
            return;
        _hourScroller.ChangeView(null, _hourScroller.VerticalOffset + Math.Clamp(distance / 3, -14, 14), null, disableAnimation: true);
        Update(drag);
    }

    private void Update(Drag drag)
    {
        var (start, end) = drag.Area == _bars ? DaysOf(drag) : TimesOf(drag);
        if ((start, end) == (drag.Start, drag.End))
            return;
        (drag.Start, drag.End) = (start, end);
        ShowGhost(drag);
    }

    private (DateTime Start, DateTime End) DaysOf(Drag drag)
    {
        var (from, to) = (ColumnAt(drag.From.X), ColumnAt(drag.Last.X));
        if (drag.Event is { } moved)
            return (moved.Start.AddDays(to - from), moved.End.AddDays(to - from));
        var first = _content!.Period.From.ToDateTime(TimeOnly.MinValue);
        return (first.AddDays(Math.Min(from, to)), first.AddDays(Math.Max(from, to) + 1));
    }

    private (DateTime Start, DateTime End) TimesOf(Drag drag)
    {
        var y = Math.Clamp(drag.Last.Y + _hourScroller.VerticalOffset, 0, 24 * HourHeight);
        var first = _content!.Period.From.ToDateTime(TimeOnly.MinValue);
        var column = ColumnAt(drag.From.X);
        var day = first.AddDays(column);
        var time = RoundTime(day.AddHours(y / HourHeight));
        switch (drag.Kind)
        {
            case DragKind.New:
                var minutes = Math.Min(24 * 60 / Snap - 1, Math.Floor(drag.From.Y / HourHeight * 60 / Snap)) * Snap;
                var anchor = day.AddMinutes(minutes);
                return time <= anchor ? (time, anchor + Shortest) : (anchor, time);
            case DragKind.End:
                return (drag.Event!.Start, Limit(time, drag.Event.Start + Shortest, drag.Event.Start + Longest));
            case DragKind.Start:
                return (Limit(time, drag.Event!.End - Longest, drag.Event.End - Shortest), drag.Event.End);
            default:
                var start = drag.Event!.Start;
                var moved = start.AddMinutes((y - drag.From.Y) / HourHeight * 60);
                // To another day at the same time also keeps a time such as 10:05.
                moved = Math.Abs((moved - start).TotalMinutes) < Snap / 2.0 ? start : RoundTime(moved);
                // It is easy to pull an event over the upper end, but rarely what is meant.
                moved = moved < start.Date && y > 0 ? start.Date : moved;
                moved = moved.AddDays(ColumnAt(drag.Last.X) - column);
                return (moved, moved + (drag.Event.End - start));
        }

        static DateTime Limit(DateTime value, DateTime min, DateTime max) => value < min ? min : value > max ? max : value;
    }

    private static DateTime RoundTime(DateTime time) => time.Date.AddMinutes(Math.Round(time.TimeOfDay.TotalMinutes / Snap) * Snap);

    private void ShowGhost(Drag drag)
    {
        foreach (var (parent, element) in _ghosts)
            parent.Children.Remove(element);
        _ghosts.Clear();

        var content = _content!;
        var ghost = drag.Event is { } dragged ? dragged with { Start = drag.Start, End = drag.End } : new EventOccurrence
        {
            CalendarId = content.NewEventsIn,
            Title = "New event",
            Start = drag.Start,
            End = drag.End,
            IsAllDay = drag.Area == _bars,
        };
        if (drag.Area == _bars)
        {
            foreach (var bar in CalendarLayout.Row([ghost], content.Period.From, content.Period.Days))
            {
                var line = EventVisuals.Line(bar, showTime: false, content);
                Grid.SetRow(line, drag.Button is { } button ? Grid.GetRow(button) : _bars.RowDefinitions.Count - 1);
                Grid.SetColumn(line, bar.First + 1);
                Grid.SetColumnSpan(line, bar.Last - bar.First + 1);
                Add(_bars, line);
            }

            return;
        }

        for (var i = 0; i < content.Period.Days; i++)
        {
            foreach (var block in CalendarLayout.Day([ghost], content.Period.From.AddDays(i)))
            {
                var panel = new DayPanel { Margin = new Thickness(2, 0, 4, 0), IsHitTestVisible = false };
                panel.Add(EventVisuals.Block(block, (block.EndHour - block.StartHour) * HourHeight, content), block);
                Grid.SetColumn(panel, i + 1);
                Add(_hours, panel);
            }
        }

        void Add(Grid parent, FrameworkElement element)
        {
            element.IsHitTestVisible = false;
            Canvas.SetZIndex(element, 2);
            parent.Children.Add(element);
            _ghosts.Add((parent, element));
        }
    }

    /// <summary>Makes an event pale while it is somewhere else.</summary>
    private void Dim(EventOccurrence? e, bool dim)
    {
        foreach (var button in _buttons.Where(b => e is not null && b.Tag is EventOccurrence other && other.IsSame(e)))
            button.Opacity = dim ? 0.35 : EventVisuals.IsPast(e!, _content!.Now) ? 0.6 : 1;
    }

    private void SetCursor(InputSystemCursorShape shape)
    {
        if (_cursor == shape)
            return;
        _cursor = shape;
        ProtectedCursor = InputSystemCursor.Create(shape);
    }

    /// <param name="From">Where the button of the mouse was pressed.</param>
    private sealed record Drag(Grid Area, Button? Button, EventOccurrence? Event, DragKind Kind, Point From)
    {
        /// <summary>See <see cref="PlaceOf"/>.</summary>
        public Point Last { get; set; }
        public bool IsMoving { get; set; }
        public bool IsDone { get; set; }
        public DateTime Start { get; set; }
        public DateTime End { get; set; }
    }
}

/// <summary>What the calendar grids have in common for the mouse.</summary>
internal static class Dragging
{
    /// <summary>A hand is never completely still, so a click can move this far.</summary>
    private const double ClickDistance = 5;

    public static bool IsFar(Point from, Point to) => Math.Abs(from.X - to.X) > ClickDistance || Math.Abs(from.Y - to.Y) > ClickDistance;

    /// <summary>The button that something is part of.</summary>
    public static Button? FindButton(object? source, UIElement area)
    {
        for (var element = source as DependencyObject; element is not null && element != area; element = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(element))
        {
            if (element is Button button)
                return button;
        }

        return null;
    }
}
