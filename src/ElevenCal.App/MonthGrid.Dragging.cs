using ElevenCal.Core;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.Foundation;

namespace ElevenCal;

/// <summary>What the mouse does with events and empty days: add over several days, and move to another day.</summary>
public sealed partial class MonthGrid
{
    private readonly List<Grid> _marks = [];
    private Drag? _drag;
    private bool _ignoresTap;

    /// <summary>Raised when an empty day was clicked, or several ones were selected by dragging, which also gives an end.</summary>
    public event Action<DateTime, DateTime?, bool>? TimeSelected;

    /// <summary>Raised when an event was dropped on another day. That day stays marked until <see cref="EndDrag"/>.</summary>
    public event Action<EventOccurrence, DateTime, DateTime>? EventMoved;

    /// <summary>Raised when nothing is marked any more.</summary>
    public event Action? DragEnded;

    /// <summary>While this is set, new content would tear the event out of the person's hand.</summary>
    public bool IsDragging => _drag is { IsMoving: true };

    /// <summary>The marked days, to place a menu next to them.</summary>
    public FrameworkElement? Ghost => _marks.Count > 0 ? (FrameworkElement)_marks[0].Children[0] : null;

    public void EndDrag()
    {
        if (_drag is not { } drag)
            return;
        _drag = null;
        ClearMarks();
        Dim(drag.Event, false);
        if (!drag.IsMoving)
            return;
        _root.ReleasePointerCaptures();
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
        // Without a background, empty places do not get any input.
        _root.Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent);
        // The buttons of the events keep these to themselves otherwise.
        _root.AddHandler(PointerPressedEvent, new PointerEventHandler(OnPressed), handledEventsToo: true);
        _root.AddHandler(PointerMovedEvent, new PointerEventHandler(OnMoved), handledEventsToo: true);
        _root.AddHandler(PointerReleasedEvent, new PointerEventHandler(OnReleased), handledEventsToo: true);
        _root.PointerCaptureLost += (_, e) =>
        {
            if (ReferenceEquals(e.OriginalSource, _root))
                CancelDrag();
        };
        _root.Tapped += (_, e) =>
        {
            var point = e.GetPosition(_root);
            if (!_ignoresTap && _content is { CanCreate: true } && point.Y >= HeadHeight && Dragging.FindButton(e.OriginalSource, _root) is null)
                TimeSelected?.Invoke(DayAt(point).ToDateTime(TimeOnly.MinValue), null, false);
        };
    }

    private void OnPressed(object sender, PointerRoutedEventArgs e)
    {
        _ignoresTap = false;
        var point = e.GetCurrentPoint(_root);
        if (_content is null || IsDragging || !point.Properties.IsLeftButtonPressed
            || point.PointerDeviceType == PointerDeviceType.Touch
            || point.Position.Y < HeadHeight)
            return;
        var button = Dragging.FindButton(e.OriginalSource, _root);
        var dragged = button?.Tag as EventOccurrence;
        if (button is null ? _content.CanCreate : dragged is not null && _content.CanEdit(dragged))
            _drag = new Drag(button, dragged, point.Position);
    }

    private void OnMoved(object sender, PointerRoutedEventArgs e)
    {
        if (_drag is not { IsDone: false } drag)
            return;
        var point = e.GetCurrentPoint(_root);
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
            if (!_root.CapturePointer(e.Pointer))
            {
                _drag = null;
                return;
            }

            drag.IsMoving = _ignoresTap = true;
            Dim(drag.Event, true);
        }

        var (from, to) = (DayAt(drag.From), DayAt(point.Position));
        var (first, last) = drag.Event is { } dragged
            ? (dragged.FirstDay.AddDays(to.DayNumber - from.DayNumber), dragged.LastDay.AddDays(to.DayNumber - from.DayNumber))
            : from < to ? (from, to) : (to, from);
        if ((first, last) == (drag.First, drag.Last))
            return;
        (drag.First, drag.Last) = (first, last);
        Mark(first, last);
    }

    private void OnReleased(object sender, PointerRoutedEventArgs e)
    {
        if (_drag is not { IsDone: false } drag)
            return;
        if (!drag.IsMoving)
        {
            _drag = null;
            return;
        }

        drag.IsDone = true;
        _root.ReleasePointerCaptures();
        if (drag.Event is not { } dragged)
        {
            // Within a single day it is no more than an unsteady click.
            var isDay = drag.First == drag.Last;
            TimeSelected?.Invoke(
                drag.First.ToDateTime(TimeOnly.MinValue), isDay ? null : drag.Last.AddDays(1).ToDateTime(TimeOnly.MinValue), !isDay);
        }
        else if (drag.First != dragged.FirstDay)
        {
            var days = drag.First.DayNumber - dragged.FirstDay.DayNumber;
            EventMoved?.Invoke(dragged, dragged.Start.AddDays(days), dragged.End.AddDays(days));
        }
        else
        {
            EndDrag();
        }
    }

    private DateOnly DayAt(Point point)
    {
        var weeks = _content!.Period.Days / 7;
        var column = Math.Clamp((int)(point.X / (_root.ActualWidth / 7)), 0, 6);
        var row = Math.Clamp((int)((point.Y - HeadHeight) / ((_root.ActualHeight - HeadHeight) / weeks)), 0, weeks - 1);
        return _content.Period.From.AddDays((row * 7) + column);
    }

    private void Mark(DateOnly first, DateOnly last)
    {
        ClearMarks();
        for (var week = 0; week < _content!.Period.Days / 7; week++)
        {
            var from = _content.Period.From.AddDays(week * 7);
            var (left, right) = (Math.Max(0, first.DayNumber - from.DayNumber), Math.Min(6, last.DayNumber - from.DayNumber));
            if (left > right)
                continue;
            var row = NewRow();
            row.IsHitTestVisible = false;
            var mark = new Border { Style = EventVisuals.Style("DropStyle") };
            Grid.SetColumn(mark, left);
            Grid.SetColumnSpan(mark, right - left + 1);
            row.Children.Add(mark);
            Grid.SetRow(row, week + 1);
            _root.Children.Add(row);
            _marks.Add(row);
        }
    }

    private void ClearMarks()
    {
        foreach (var mark in _marks)
            _root.Children.Remove(mark);
        _marks.Clear();
    }

    /// <summary>Makes an event pale while it is somewhere else.</summary>
    private void Dim(EventOccurrence? e, bool dim)
    {
        foreach (var button in _buttons.Where(b => e is not null && ((EventOccurrence)b.Tag).IsSame(e)))
            button.Opacity = dim ? 0.35 : EventVisuals.IsPast(e!, _content!.Now) ? 0.6 : 1;
    }

    private sealed record Drag(Button? Button, EventOccurrence? Event, Point From)
    {
        public bool IsMoving { get; set; }
        public bool IsDone { get; set; }
        public DateOnly First { get; set; }
        public DateOnly Last { get; set; }
    }
}
