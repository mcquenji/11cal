using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Ical.Net.CalendarComponents;
using Ical.Net.Serialization;

namespace ElevenCal.Core;

/// <summary>
/// Creates and changes events as iCalendar text. Only the lines that a change is about are touched, so everything else
/// that the calendar or another program put there stays.
/// </summary>
public static partial class EventEditor
{
    private const string Id = "RECURRENCE-ID";

    /// <summary>What makes an event a series, and which of its occurrences are left out or added.</summary>
    private static readonly string[] SeriesLines = ["RRULE", "RDATE", "EXDATE", "EXRULE"];

    public static string Create(EventDraft draft, string uid, TimeZoneInfo local, DateTimeOffset now)
    {
        var calendar = NewCalendar();
        var e = new IcsComponent("VEVENT");
        e.Lines.Add(IcsLine.OfText("UID", uid));
        e.Lines.Add(Stamp("CREATED", now));
        e.SetText("SUMMARY", draft.Title);
        e.SetText("LOCATION", draft.Location);
        e.SetText("DESCRIPTION", draft.Notes);
        SetReminders(e, draft.Reminders);
        SetTimes(e, StartOf(draft, FormOf(draft.Zone, local), local), draft.End - draft.Start);
        if (draft.Repeat is { } repeat)
            SetRepeat(e, repeat, local);
        Touch(e, now);
        calendar.Children.Add(e);
        AddZones(calendar);
        return calendar.ToString();
    }

    /// <summary>What to show for editing an event.</summary>
    public static EventDraft Read(string text, EventOccurrence e, EditScope scope, TimeZoneInfo local) =>
        Read(Load(text), e, scope, local);

    /// <summary>Makes two series out of one: what comes before an event, and the event with all that follow.</summary>
    /// <param name="uid">For the second one. Its events are otherwise the same as before.</param>
    /// <returns>Null when nothing comes before the event.</returns>
    public static (string Before, string After)? Split(string text, EventOccurrence e, string uid, TimeZoneInfo local, DateTimeOffset now)
    {
        var before = Load(text);
        if (e.RecurrenceId is not { } key || FindSeries(before, e) is not { } series || FirstOf(series).Key >= key)
            return null;

        var after = before.Clone();
        var slot = SlotOf(series, e);
        KeepExceptions(before, e, k => k < key);
        KeepExceptions(after, e, k => k >= key);

        var rest = FindSeries(after, e)!;
        SetTimes(rest, slot, DurationOf(series));
        if (series.Find("RRULE") is { } rule)
        {
            var passed = RepeatRule.HasCount(rule.Value) ? IcsReader.CountBefore(WithoutExceptions(text, e), key) : 0;
            rest.Set(rule with { Value = RepeatRule.WithoutFirst(rule.Value, passed) });
            series.Set(rule with { Value = RepeatRule.EndBefore(rule.Value, slot, local) });
        }

        Touch(series, now);
        return (before.ToString(), WithUid(after.ToString(), uid));
    }

    /// <param name="draft">What <see cref="Read(string, EventOccurrence, EditScope, TimeZoneInfo)"/> returned, with the changes in it.</param>
    public static string Change(string text, EventOccurrence e, EventDraft draft, EditScope scope, TimeZoneInfo local, DateTimeOffset now)
    {
        var calendar = Load(text);
        var before = Read(calendar, e, scope, local);
        if (scope == EditScope.One && e.RecurrenceId is not null)
            ChangeOne(calendar, e, before, draft, local, now);
        else
            ChangeAll(calendar, e, before, draft, local, now);
        AddZones(calendar);
        return calendar.ToString();
    }

    /// <summary>Takes out one occurrence of a series.</summary>
    /// <returns>Null when nothing is left, so the whole entry has to go.</returns>
    public static string? Delete(string text, EventOccurrence e, EditScope scope, DateTimeOffset now)
    {
        if (scope == EditScope.All || e.RecurrenceId is null)
            return null;
        var calendar = Load(text);
        if (FindException(calendar, e) is { } exception)
            calendar.Children.Remove(exception);
        if (FindSeries(calendar, e) is { } series)
        {
            series.Lines.Add(SlotOf(series, e).ToLine("EXDATE"));
            Touch(series, now);
        }

        return EventsOf(calendar, e).Count > 0 ? calendar.ToString() : null;
    }

    /// <summary>Makes a copy that can live next to the original.</summary>
    public static string WithUid(string text, string uid)
    {
        var calendar = Load(text);
        foreach (var e in calendar.Children.Where(c => c.Name == "VEVENT"))
            e.Set(IcsLine.OfText("UID", uid));
        return calendar.ToString();
    }

    internal static IcsComponent NewCalendar()
    {
        var calendar = new IcsComponent("VCALENDAR");
        calendar.Lines.Add(new IcsLine("VERSION", "", "2.0"));
        calendar.Lines.Add(new IcsLine("PRODID", "", "-//McQuenji//11cal//EN"));
        return calendar;
    }

    internal static IcsLine Stamp(string name, DateTimeOffset now) => new IcsTime(now.UtcDateTime.WithoutKind(), IcsTimeForm.Utc).ToLine(name);

    /// <summary>The names of all time zones that are mentioned.</summary>
    internal static IEnumerable<string> ZonesOf(IcsComponent component) => component.Lines
        .Select(l => l.Parameter("TZID"))
        .OfType<string>()
        .Concat(component.Children.SelectMany(ZonesOf))
        .Distinct();

    private static IcsComponent Load(string text)
    {
        try
        {
            return IcsComponent.Parse(text)[0];
        }
        catch (FormatException e)
        {
            throw new CalendarException("This event is stored in a way that 11cal cannot change.", e);
        }
    }

    private static List<IcsComponent> EventsOf(IcsComponent calendar, EventOccurrence e) =>
        calendar.Children.Where(c => c.Name == "VEVENT" && (c.Find("UID")?.Text ?? "") == e.Uid).ToList();

    /// <summary>The event itself, or the one that describes the whole series.</summary>
    private static IcsComponent? FindSeries(IcsComponent calendar, EventOccurrence e) =>
        EventsOf(calendar, e).FirstOrDefault(c => c.Find(Id) is null);

    /// <summary>The changed version of a single occurrence, if there is one.</summary>
    private static IcsComponent? FindException(IcsComponent calendar, EventOccurrence e) => e.RecurrenceId is not { } id
        ? null
        : EventsOf(calendar, e).FirstOrDefault(c => IcsTime.Parse(c.Find(Id))?.Key == id);

    /// <summary>Drops what is said about single events of a series, except for those at certain times.</summary>
    /// <param name="keep">Gets the <see cref="IcsTime.Key"/>.</param>
    private static void KeepExceptions(IcsComponent calendar, EventOccurrence e, Func<DateTime, bool> keep)
    {
        calendar.Children.RemoveAll(c => c.Name == "VEVENT" && IcsTime.Parse(c.Find(Id)) is { } slot && !keep(slot.Key));
        var series = FindSeries(calendar, e)!;
        for (var i = series.Lines.Count - 1; i >= 0; i--)
        {
            var line = series.Lines[i];
            if (line.Name is not ("EXDATE" or "RDATE") || line.Parameter("VALUE") == "PERIOD")
                continue;
            var times = line.Value.Split(',').Where(t => IcsTime.Parse(t.Trim(), line.Parameter("TZID")) is not { } time || keep(time.Key)).ToList();
            if (times.Count > 0)
                series.Lines[i] = line with { Value = string.Join(',', times) };
            else
                series.Lines.RemoveAt(i);
        }
    }

    private static string WithoutExceptions(string text, EventOccurrence e)
    {
        var calendar = Load(text);
        KeepExceptions(calendar, e, _ => false);
        return calendar.ToString();
    }

    /// <summary>When the series puts this occurrence, in the form of the series.</summary>
    private static IcsTime SlotOf(IcsComponent series, EventOccurrence e)
    {
        var first = FirstOf(series);
        return first.Form is IcsTimeForm.Date or IcsTimeForm.Floating
            ? first with { Value = e.RecurrenceId!.Value }
            : new IcsTime(e.RecurrenceId!.Value, IcsTimeForm.Utc).To(first);
    }

    private static IcsTime FirstOf(IcsComponent e) =>
        IcsTime.Parse(e.Find("DTSTART")) ?? throw new CalendarException("This event has no start that 11cal can read.");

    private static TimeSpan DurationOf(IcsComponent e)
    {
        var start = FirstOf(e);
        if (IcsTime.Parse(e.Find("DTEND")) is { } end)
            return end.To(start).Value - start.Value;
        return ReadDuration(e.Find("DURATION")?.Value) ?? (start.Form == IcsTimeForm.Date ? TimeSpan.FromDays(1) : TimeSpan.Zero);
    }

    private static EventDraft Read(IcsComponent calendar, EventOccurrence e, EditScope scope, TimeZoneInfo local)
    {
        var series = FindSeries(calendar, e);
        var exception = FindException(calendar, e);
        var source = (scope == EditScope.One ? exception ?? series : series ?? exception)
            ?? throw new CalendarException("This event is no longer in the calendar.");
        var draft = new EventDraft
        {
            CalendarId = e.CalendarId,
            Title = source.Find("SUMMARY")?.Text.Trim() ?? "",
            Start = e.Start,
            End = e.End,
            IsAllDay = e.IsAllDay,
            Zone = FirstOf(source) is { Form: IcsTimeForm.Zoned, Zone: var zone } && zone != NameOf(local) ? zone : null,
            Location = source.Find("LOCATION")?.Text.Trim() ?? "",
            Notes = IcsReader.PlainText(source.Find("DESCRIPTION")?.Text) ?? "",
            Repeat = source.Find("RRULE") is { } rule && (scope != EditScope.One || e.RecurrenceId is null)
                ? RepeatRule.Read(rule.Value, FirstOf(source), local)
                : null,
            Reminders = RemindersOf(source),
        };
        if (source != series || exception is null)
            return draft;

        // All events of a series move from where this one belongs, not from where it was moved to.
        var slot = SlotOf(series, e);
        var start = slot.ToLocal(local);
        return draft with { Start = start, End = start + DurationOf(series), IsAllDay = slot.Form == IcsTimeForm.Date };
    }

    private static void ChangeOne(
        IcsComponent calendar, EventOccurrence e, EventDraft before, EventDraft after, TimeZoneInfo local, DateTimeOffset now)
    {
        var target = FindException(calendar, e);
        if (target is null)
        {
            var series = FindSeries(calendar, e)!;
            var slot = SlotOf(series, e);
            var duration = DurationOf(series);
            target = series.Clone();
            target.Remove(SeriesLines);
            target.Set(slot.ToLine(Id));
            SetTimes(target, slot, duration);
            calendar.Children.Add(target);
        }

        SetTexts(target, before, after);
        if (!before.Reminders.SequenceEqual(after.Reminders))
            SetReminders(target, after.Reminders);
        if (HasNewTime(before, after))
            SetTimes(target, StartOf(before, after, FirstOf(target), local), after.End - after.Start);
        Touch(target, now);
    }

    private static void ChangeAll(
        IcsComponent calendar, EventOccurrence e, EventDraft before, EventDraft after, TimeZoneInfo local, DateTimeOffset now)
    {
        var series = FindSeries(calendar, e) ?? FindException(calendar, e)!;
        var exceptions = EventsOf(calendar, e).Where(c => c != series).ToList();
        foreach (var exception in exceptions)
        {
            // Occurrences that were given something of their own keep it.
            bool IsLikeAll(string name) => exception.Find(name)?.Text == series.Find(name)?.Text;
            SetTexts(exception, before, after with
            {
                Title = IsLikeAll("SUMMARY") ? after.Title : before.Title,
                Location = IsLikeAll("LOCATION") ? after.Location : before.Location,
                Notes = IsLikeAll("DESCRIPTION") ? after.Notes : before.Notes,
            });
            if (!before.Reminders.SequenceEqual(after.Reminders) && RemindersOf(exception).SequenceEqual(before.Reminders))
                SetReminders(exception, after.Reminders);
        }

        SetTexts(series, before, after);
        if (!before.Reminders.SequenceEqual(after.Reminders))
            SetReminders(series, after.Reminders);
        ChangeTimes(calendar, series, exceptions, e.RecurrenceId, before, after, local);
        Touch(series, now);
    }

    private static void ChangeTimes(
        IcsComponent calendar, IcsComponent series, List<IcsComponent> exceptions, DateTime? id, EventDraft before, EventDraft after, TimeZoneInfo local)
    {
        if (before.Repeat is not null && after.Repeat is null)
        {
            RemoveExceptions();
            series.Remove(SeriesLines);
            SetTimes(series, StartOf(before, after, FirstOf(series), local), after.End - after.Start);
            return;
        }

        var repeat = after.Repeat == before.Repeat ? null : after.Repeat;
        if (HasNewTime(before, after))
        {
            if (id is not null)
                Move(series, exceptions, id, before, after, local);
            else
                SetTimes(series, StartOf(before, after, FirstOf(series), local), after.End - after.Start);
        }

        if (repeat is null)
            return;
        if (before.Repeat is null)
        {
            // A series has to follow the clock of a place, also when the clock changes twice a year.
            var start = FirstOf(series);
            if (start.Form == IcsTimeForm.Utc)
                SetTimes(series, IcsTime.FromLocal(start.ToLocal(local), local, FormOf(null, local)), DurationOf(series));
        }
        else
        {
            var moved = RepeatRule.Read(series.Find("RRULE")!.Value, FirstOf(series), local);
            if (repeat == moved)
                return;
            // With just another end the days stay the same. Otherwise the exceptions belong to days that are gone.
            if (repeat.OtherRule is not null || repeat with { Until = null, Count = null } != moved with { Until = null, Count = null })
                RemoveExceptions();
            else if (repeat.Until is { } until)
                calendar.Children.RemoveAll(c => exceptions.Contains(c) && IcsTime.Parse(c.Find(Id))?.ToLocal(local).Date > until.ToDateTime(TimeOnly.MinValue));
        }

        SetRepeat(series, repeat, local);

        void RemoveExceptions()
        {
            calendar.Children.RemoveAll(exceptions.Contains);
            series.Remove("RDATE", "EXDATE", "EXRULE");
        }
    }

    /// <summary>Moves a series, along with what its exceptions refer to.</summary>
    /// <param name="id">The occurrence that the new time was chosen for.</param>
    private static void Move(IcsComponent series, List<IcsComponent> exceptions, DateTime? id, EventDraft before, EventDraft after, TimeZoneInfo local)
    {
        var first = FirstOf(series);
        var (oldDuration, newDuration) = (DurationOf(series), after.End - after.Start);
        var hasNewForm = before.IsAllDay != after.IsAllDay || before.Zone != after.Zone;
        var form = !hasNewForm ? first : after.IsAllDay ? new IcsTime(default, IcsTimeForm.Date) : FormOf(after.Zone, local);

        var from = IcsTime.FromLocal(before.Start, local, first).Value;
        var to = hasNewForm ? IcsTime.FromLocal(after.Start, local, form).Value : from + (after.Start - before.Start);
        var days = (to.Date - from.Date).Days;
        var onlyThatDay = false;
        if (series.Find("RRULE") is { } rule)
            series.Set(rule with { Value = RepeatRule.Move(rule.Value, from, to, form, local, out onlyThatDay) });

        foreach (var exception in exceptions)
        {
            if (IcsTime.Parse(exception.Find(Id)) is not { } slot)
                continue;
            var start = FirstOf(exception);
            var duration = DurationOf(exception);
            // One that was moved on its own stays there, unless it is the one that gets the new time.
            if (slot.Key == id)
                SetTimes(exception, Shift(slot), newDuration);
            else if (start.Key == slot.Key)
                SetTimes(exception, Shift(start), duration == oldDuration ? newDuration : duration);
            exception.Set(Shift(slot).ToLine(Id));
        }

        foreach (var name in new[] { "EXDATE", "RDATE" })
        {
            var lines = series.Lines.Where(l => l.Name == name && l.Parameter("VALUE") != "PERIOD").ToList();
            var times = lines
                .SelectMany(l => l.Value.Split(',').Select(v => IcsTime.Parse(v.Trim(), l.Parameter("TZID"))))
                .OfType<IcsTime>()
                .Select(t => Shift(t).ToText())
                .ToList();
            series.Lines.RemoveAll(lines.Contains);
            if (times.Count > 0)
                series.Lines.Add(form.ToLine(name) with { Value = string.Join(',', times) });
        }

        SetTimes(series, Shift(first), newDuration);

        IcsTime Shift(IcsTime time)
        {
            var value = time.To(first).Value;
            var day = value.Date.AddDays(onlyThatDay && value.DayOfWeek != from.DayOfWeek ? 0 : days);
            return form with { Value = day + (hasNewForm ? to.TimeOfDay : value.TimeOfDay + (to.TimeOfDay - from.TimeOfDay)) };
        }
    }

    private static bool HasNewTime(EventDraft before, EventDraft after) =>
        (before.Start, before.End, before.IsAllDay, before.Zone) != (after.Start, after.End, after.IsAllDay, after.Zone);

    private static void SetTexts(IcsComponent e, EventDraft before, EventDraft after)
    {
        if (after.Title.Trim() != before.Title)
            e.SetText("SUMMARY", after.Title);
        if (after.Location.Trim() != before.Location)
        {
            e.SetText("LOCATION", after.Location);
            // Both still point to the old place.
            e.Remove("GEO", "X-APPLE-STRUCTURED-LOCATION");
        }

        if (after.Notes.Trim().ReplaceLineEndings("\n") != before.Notes.ReplaceLineEndings("\n"))
        {
            e.SetText("DESCRIPTION", after.Notes);
            // The same notes with formatting.
            e.Remove("X-ALT-DESC");
        }
    }

    private static void SetRepeat(IcsComponent e, Repeat repeat, TimeZoneInfo local)
    {
        var start = FirstOf(e);
        var here = start.ToLocal(local);
        var aligned = start with { Value = start.Value + (RepeatRule.Align(repeat, here) - here) };
        SetTimes(e, aligned, DurationOf(e));
        e.Set(new IcsLine("RRULE", "", RepeatRule.Write(repeat, aligned, local)));
    }

    /// <summary>Keeps the form of the old time unless it is what was changed.</summary>
    private static IcsTime StartOf(EventDraft before, EventDraft after, IcsTime old, TimeZoneInfo local) =>
        StartOf(after, old.Form == IcsTimeForm.Date || before.Zone != after.Zone ? FormOf(after.Zone, local) : old, local);

    private static IcsTime StartOf(EventDraft draft, IcsTime form, TimeZoneInfo local) =>
        IcsTime.FromLocal(draft.Start, local, draft.IsAllDay ? new IcsTime(default, IcsTimeForm.Date) : form);

    private static void SetTimes(IcsComponent e, IcsTime start, TimeSpan duration)
    {
        e.Set(start.ToLine("DTSTART"));
        // The second one says again whether these are whole days, and could contradict the new times.
        e.Remove("DURATION", "X-MICROSOFT-CDO-ALLDAYEVENT");
        if (duration > TimeSpan.Zero)
            e.Set((start with { Value = start.Value + duration }).ToLine("DTEND"));
        else
            e.Remove("DTEND");
    }

    /// <summary>The name that calendars use for a time zone of Windows. Null for UTC, which needs none.</summary>
    public static string? NameOf(TimeZoneInfo zone) => zone.Id == TimeZoneInfo.Utc.Id ? null
        : zone.HasIanaId ? zone.Id
        : TimeZoneInfo.TryConvertWindowsIdToIanaId(zone.Id, RegionInfo.CurrentRegion.TwoLetterISORegionName, out var named) ? named
        : TimeZoneInfo.TryConvertWindowsIdToIanaId(zone.Id, out named) ? named
        : null;

    /// <param name="zone">Null for the one of this PC.</param>
    private static IcsTime FormOf(string? zone, TimeZoneInfo local) => (zone ?? NameOf(local)) is { } name
        ? new IcsTime(default, IcsTimeForm.Zoned, name)
        : new IcsTime(default, IcsTimeForm.Utc);

    /// <summary>Every time zone that is mentioned has to be described in the same text.</summary>
    private static void AddZones(IcsComponent calendar)
    {
        var known = calendar.Children.Where(c => c.Name == "VTIMEZONE").Select(c => c.Find("TZID")?.Value).ToHashSet();
        foreach (var zone in ZonesOf(calendar).Where(z => !known.Contains(z)).ToList())
        {
            string text;
            try
            {
                text = new ComponentSerializer().SerializeToString(VTimeZone.FromDateTimeZone(zone, new DateTime(2020, 1, 1), false))!;
            }
            catch (Exception)
            {
                // A name that only the program knows that wrote it. The event had no description of it before either.
                continue;
            }

            calendar.Children.Insert(0, IcsComponent.Parse($"BEGIN:VCALENDAR\r\n{text.Trim()}\r\nEND:VCALENDAR")[0].Children[0]);
        }
    }

    /// <summary>Tells other programs that this version is newer.</summary>
    private static void Touch(IcsComponent e, DateTimeOffset now)
    {
        e.Set(Stamp("DTSTAMP", now));
        e.Set(Stamp("LAST-MODIFIED", now));
        var version = int.TryParse(e.Find("SEQUENCE")?.Value, out var number) ? number + 1 : 0;
        e.Set(new IcsLine("SEQUENCE", "", version.ToString(CultureInfo.InvariantCulture)));
    }

    private static List<TimeSpan> RemindersOf(IcsComponent e) =>
        e.Children.Select(ReminderOf).OfType<TimeSpan>().Distinct().OrderDescending().ToList();

    /// <summary>
    /// The offset of a reminder that can be edited. Null for others, such as emails or the arrival at a place, which stay
    /// as they are.
    /// </summary>
    private static TimeSpan? ReminderOf(IcsComponent alarm) =>
        alarm.Name == "VALARM"
        && alarm.Find("ACTION")?.Value.Trim().ToUpperInvariant() is "DISPLAY" or "AUDIO"
        && alarm.Find("X-APPLE-PROXIMITY") is null
        && alarm.Find("TRIGGER") is { } trigger
        && !string.Equals(trigger.Parameter("RELATED"), "END", StringComparison.OrdinalIgnoreCase)
            ? ReadDuration(trigger.Value)
            : null;

    private static void SetReminders(IcsComponent e, IReadOnlyList<TimeSpan> offsets)
    {
        e.Children.RemoveAll(c => ReminderOf(c) is { } offset && !offsets.Contains(offset));
        foreach (var offset in offsets.Except(RemindersOf(e)).ToList())
        {
            var alarm = new IcsComponent("VALARM");
            alarm.Lines.Add(new IcsLine("ACTION", "", "DISPLAY"));
            alarm.Lines.Add(new IcsLine("DESCRIPTION", "", "Reminder"));
            alarm.Lines.Add(new IcsLine("TRIGGER", "", WriteDuration(offset)));
            e.Children.Add(alarm);
        }
    }

    private static TimeSpan? ReadDuration(string? text)
    {
        var match = Duration().Match(text?.Trim() ?? "");
        if (!match.Success)
            return null;
        int Part(int group) => match.Groups[group].Success ? int.Parse(match.Groups[group].Value, CultureInfo.InvariantCulture) : 0;
        var result = new TimeSpan((Part(2) * 7) + Part(3), Part(4), Part(5), Part(6));
        return match.Groups[1].Value == "-" ? -result : result;
    }

    private static string WriteDuration(TimeSpan offset)
    {
        var text = new StringBuilder(offset < TimeSpan.Zero ? "-P" : "P");
        offset = offset.Duration();
        if (offset.Days > 0)
            text.Append(offset.Days).Append('D');
        if (offset.Days == 0 || offset.Hours > 0 || offset.Minutes > 0)
            text.Append('T');
        if (offset.Hours > 0)
            text.Append(offset.Hours).Append('H');
        if (offset.Minutes > 0 || offset < TimeSpan.FromMinutes(1))
            text.Append(offset.Minutes).Append('M');
        return text.ToString();
    }

    [GeneratedRegex(@"^([+-])?P(?:(\d{1,4})W)?(?:(\d{1,5})D)?(?:T(?:(\d{1,6})H)?(?:(\d{1,6})M)?(?:(\d{1,8})S)?)?$", RegexOptions.IgnoreCase)]
    private static partial Regex Duration();
}
