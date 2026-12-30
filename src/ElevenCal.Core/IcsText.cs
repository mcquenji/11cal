using System.Text;
using System.Text.RegularExpressions;

namespace ElevenCal.Core;

/// <summary>One line of iCalendar text, for example DTSTART;TZID=Europe/Vienna:20261230T090000.</summary>
/// <param name="Parameters">Everything between the name and the colon, starting with a semicolon, or empty.</param>
/// <param name="Value">As it is in the file. See <see cref="Text"/> for the plain text.</param>
internal sealed record IcsLine(string Name, string Parameters, string Value)
{
    /// <summary>The value without the escapes of the format.</summary>
    public string Text
    {
        get
        {
            var text = new StringBuilder(Value.Length);
            for (var i = 0; i < Value.Length; i++)
            {
                if (Value[i] != '\\' || i + 1 == Value.Length)
                    text.Append(Value[i]);
                else
                    text.Append(Value[++i] is 'n' or 'N' ? '\n' : Value[i]);
            }

            return text.ToString();
        }
    }

    public static IcsLine OfText(string name, string text) => new(name, "", text.Trim().ReplaceLineEndings("\n")
        .Replace("\\", "\\\\").Replace(";", "\\;").Replace(",", "\\,").Replace("\n", "\\n"));

    public string? Parameter(string name)
    {
        foreach (var part in Split(Parameters, ';'))
        {
            if (part.StartsWith(name + "=", StringComparison.OrdinalIgnoreCase))
                return part[(name.Length + 1)..].Trim('"');
        }

        return null;
    }

    public static IcsLine Parse(string line)
    {
        var name = line.IndexOfAny([';', ':']);
        var colon = name <= 0 ? -1 : Find(line, ':', name) is var found and >= 0 ? found : line.IndexOf(':');
        return colon < 0
            ? throw new FormatException($"Not a line of a calendar: {line}")
            : new IcsLine(line[..name].ToUpperInvariant(), line[name..colon], line[(colon + 1)..]);
    }

    public override string ToString() => $"{Name}{Parameters}:{Value}";

    private static IEnumerable<string> Split(string text, char separator)
    {
        var from = 0;
        while (Find(text, separator, from) is var to and >= 0)
        {
            yield return text[from..to];
            from = to + 1;
        }

        yield return text[from..];
    }

    /// <summary>Finds a character that is not between quotes.</summary>
    private static int Find(string text, char character, int from)
    {
        var isQuoted = false;
        for (var i = from; i < text.Length; i++)
        {
            if (text[i] == '"')
                isQuoted = !isQuoted;
            else if (text[i] == character && !isQuoted)
                return i;
        }

        return -1;
    }
}

/// <summary>
/// A part of iCalendar text, such as a calendar, an event or a reminder. It keeps every line as it is, so that changing
/// one of them loses nothing that other programs wrote, also when this app does not know what it means.
/// </summary>
internal sealed partial class IcsComponent(string name)
{
    public string Name { get; } = name;
    public List<IcsLine> Lines { get; } = [];
    public List<IcsComponent> Children { get; } = [];

    /// <summary>Reads all calendars of a text. Files can hold several behind each other.</summary>
    /// <exception cref="FormatException">The text is not a calendar.</exception>
    public static List<IcsComponent> Parse(string text)
    {
        var result = new List<IcsComponent>();
        var open = new Stack<IcsComponent>();
        foreach (var line in Unfold(text).Select(IcsLine.Parse))
        {
            if (line.Name == "BEGIN")
            {
                var component = new IcsComponent(line.Value.Trim().ToUpperInvariant());
                (open.TryPeek(out var parent) ? parent.Children : result).Add(component);
                open.Push(component);
            }
            else if (open.Count == 0)
            {
                throw new FormatException("Text outside of a calendar.");
            }
            else if (line.Name == "END")
            {
                if (open.Pop().Name != line.Value.Trim().ToUpperInvariant())
                    throw new FormatException("A part of the calendar does not end.");
            }
            else
            {
                open.Peek().Lines.Add(line);
            }
        }

        return open.Count == 0 && result.Count > 0 && result.All(c => c.Name == "VCALENDAR")
            ? result
            : throw new FormatException("The calendar is not complete.");
    }

    public IcsLine? Find(string name) => Lines.FirstOrDefault(l => l.Name == name);

    /// <summary>Replaces the line with the same name where it stands, or adds it.</summary>
    public void Set(IcsLine line)
    {
        var index = Lines.FindIndex(l => l.Name == line.Name);
        Remove(line.Name);
        Lines.Insert(index < 0 ? Lines.Count : index, line);
    }

    /// <summary>Like <see cref="Set"/>, but an empty text removes the line.</summary>
    public void SetText(string name, string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            Remove(name);
        else
            Set(IcsLine.OfText(name, text));
    }

    public void Remove(params string[] names) => Lines.RemoveAll(l => names.Contains(l.Name));

    public IcsComponent Clone()
    {
        var clone = new IcsComponent(Name);
        clone.Lines.AddRange(Lines);
        clone.Children.AddRange(Children.Select(c => c.Clone()));
        return clone;
    }

    public override string ToString()
    {
        var text = new StringBuilder();
        Write(text);
        return text.ToString();
    }

    private void Write(StringBuilder text)
    {
        Fold(text, "BEGIN:" + Name);
        foreach (var line in Lines)
            Fold(text, line.ToString());
        foreach (var child in Children)
            child.Write(text);
        Fold(text, "END:" + Name);
    }

    /// <summary>Lines are at most 75 bytes long and go on after a line break and a space.</summary>
    private static void Fold(StringBuilder text, string line)
    {
        var length = 0;
        foreach (var rune in line.EnumerateRunes())
        {
            if (length + rune.Utf8SequenceLength > 75)
            {
                text.Append("\r\n ");
                length = 1;
            }

            text.Append(rune.ToString());
            length += rune.Utf8SequenceLength;
        }

        text.Append("\r\n");
    }

    private static List<string> Unfold(string text)
    {
        var lines = new List<string>();
        foreach (var line in text.TrimStart('\uFEFF').ReplaceLineEndings("\n").Split('\n'))
        {
            if (line.Length > 0 && line[0] is ' ' or '\t' && lines.Count > 0)
                lines[^1] += line[1..];
            else if (LineStart().IsMatch(line))
                lines.Add(line);
            else if (!string.IsNullOrWhiteSpace(line) && lines.Count > 0)
                // Some programs write line breaks into a text without marking them.
                lines[^1] += "\\n" + line;
        }

        return lines;
    }

    [GeneratedRegex("^[A-Za-z0-9-]+[;:]")]
    private static partial Regex LineStart();
}
