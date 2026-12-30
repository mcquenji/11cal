namespace ElevenCal.Core;

/// <summary>Where a timed event goes in the column of a day. Left and width are fractions of the column.</summary>
/// <param name="IsCovered">Whether a later event lies on top of its lower part.</param>
public sealed record EventBlock(EventOccurrence Event, double StartHour, double EndHour, double Left, double Width, bool IsCovered);

/// <summary>Where an event goes in a row of days: from one column to another, in one of the lanes below each other.</summary>
public sealed record EventBar(EventOccurrence Event, int First, int Last, int Lane)
{
    /// <summary>Whether the event goes on before or after the row.</summary>
    public required bool StartsBefore { get; init; }
    public required bool EndsAfter { get; init; }
}

/// <summary>Arranges events so that none of them hides another.</summary>
public static class CalendarLayout
{
    /// <summary>Shorter events are drawn as if they took this long, so their title fits.</summary>
    public const double MinHours = 0.45;

    /// <summary>An event that starts this much later leaves the title of the one below it readable.</summary>
    private const double CascadeHours = 0.75;

    /// <summary>Events that belong above the hours: whole days, and anything that lasts a day or longer.</summary>
    public static bool IsBar(EventOccurrence e) => e.IsAllDay || e.End - e.Start >= TimeSpan.FromDays(1);

    /// <summary>
    /// Arranges the timed events of a day. Overlapping ones overlay each other a little when both titles stay readable,
    /// and stand side by side otherwise.
    /// </summary>
    public static List<EventBlock> Day(IEnumerable<EventOccurrence> events, DateOnly day)
    {
        var midnight = day.ToDateTime(TimeOnly.MinValue);
        var slots = events
            .Where(e => !IsBar(e) && e.OccursOn(day))
            .Select(e =>
            {
                var start = Math.Min(Math.Max(0, (e.Start - midnight).TotalHours), 24 - MinHours);
                return new Slot(e, start, Math.Min(24, Math.Max((e.End - midnight).TotalHours, start + MinHours)));
            })
            .OrderBy(s => s.Start)
            .ThenByDescending(s => s.End)
            .ThenBy(s => s.Event.Title, StringComparer.CurrentCulture)
            .ToList();

        var result = new List<EventBlock>();
        for (var i = 0; i < slots.Count;)
        {
            // Everything that overlaps directly or through others is arranged together.
            var end = slots[i].End;
            var group = new List<Slot>();
            for (; i < slots.Count && (group.Count == 0 || slots[i].Start < end); i++)
            {
                group.Add(slots[i]);
                end = Math.Max(end, slots[i].End);
            }

            result.AddRange(Arrange(group));
        }

        return result;
    }

    /// <summary>
    /// Arranges events in a row of days. Bars come first and keep their lane on all of their days. A timed event takes
    /// the first free lane of the day it starts on.
    /// </summary>
    public static List<EventBar> Row(IEnumerable<EventOccurrence> events, DateOnly from, int days)
    {
        var used = Enumerable.Range(0, days).Select(_ => new HashSet<int>()).ToList();
        var result = new List<EventBar>();
        foreach (var e in events
            .OrderByDescending(IsBar)
            .ThenBy(e => IsBar(e) ? e.FirstDay.ToDateTime(TimeOnly.MinValue) : e.Start)
            .ThenByDescending(e => e.End)
            .ThenBy(e => e.Title, StringComparer.CurrentCulture))
        {
            var first = e.FirstDay.DayNumber - from.DayNumber;
            var last = IsBar(e) ? e.LastDay.DayNumber - from.DayNumber : first;
            if (last < 0 || first >= days)
                continue;

            var (left, right) = (Math.Max(0, first), Math.Min(days - 1, last));
            var lane = 0;
            while (used[left..(right + 1)].Any(u => u.Contains(lane)))
                lane++;
            foreach (var lanes in used[left..(right + 1)])
                lanes.Add(lane);
            result.Add(new EventBar(e, left, right, lane) { StartsBefore = first < 0, EndsAfter = last >= days });
        }

        return result;
    }

    /// <summary>
    /// Leaves out what does not fit into the given number of lanes. Days with something left out also give up their
    /// last lane, where the note about it goes.
    /// </summary>
    /// <returns>What to show, and how many events are left out on each day.</returns>
    public static (List<EventBar> Shown, int[] Hidden) Fit(List<EventBar> bars, int days, int lanes)
    {
        var shown = bars;
        var hidden = new int[days];
        while (true)
        {
            var left = bars.Where(b => b.Lane >= lanes
                || (b.Lane == lanes - 1 && hidden[b.First..(b.Last + 1)].Any(h => h > 0))).ToList();
            var next = new int[days];
            foreach (var bar in left)
            {
                for (var day = bar.First; day <= bar.Last; day++)
                    next[day]++;
            }

            // A bar that is left out makes room for a note on all of its days, which can push out others.
            if (next.SequenceEqual(hidden))
                return (shown, hidden);
            shown = bars.Except(left).ToList();
            hidden = next;
        }
    }

    private static IEnumerable<EventBlock> Arrange(List<Slot> group)
    {
        var lanes = new List<double>();
        foreach (var slot in group)
        {
            var lane = lanes.FindIndex(end => end <= slot.Start);
            if (lane < 0)
            {
                lane = lanes.Count;
                lanes.Add(0);
            }

            lanes[lane] = slot.End;
            slot.Lane = lane;
        }

        var cascades = group.All(a => group.All(b => a == b || !a.Overlaps(b) || Math.Abs(a.Start - b.Start) >= CascadeHours));
        foreach (var slot in group)
        {
            if (cascades)
            {
                var left = slot.Lane * Math.Min(0.28, 0.6 / lanes.Count);
                var covered = group.Any(o => o.Lane > slot.Lane && o.Overlaps(slot) && o.Start > slot.Start);
                yield return new EventBlock(slot.Event, slot.Start, slot.End, left, 1 - left, covered);
            }
            else
            {
                // Take the free space to the right as well.
                var next = group.Where(o => o.Lane > slot.Lane && o.Overlaps(slot)).Select(o => o.Lane).DefaultIfEmpty(lanes.Count).Min();
                yield return new EventBlock(
                    slot.Event, slot.Start, slot.End, (double)slot.Lane / lanes.Count, (double)(next - slot.Lane) / lanes.Count, false);
            }
        }
    }

    private sealed class Slot(EventOccurrence e, double start, double end)
    {
        public EventOccurrence Event { get; } = e;
        public double Start { get; } = start;
        public double End { get; } = end;
        public int Lane { get; set; }

        public bool Overlaps(Slot other) => Start < other.End && other.Start < End;
    }
}
