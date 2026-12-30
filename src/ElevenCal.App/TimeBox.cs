using System.Globalization;
using ElevenCal.Core;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace ElevenCal;

/// <summary>A box for a time of day, to choose from a list or to type.</summary>
public sealed partial class TimeBox : UserControl
{
    private readonly ComboBox _box = new() { IsEditable = true, HorizontalAlignment = Microsoft.UI.Xaml.HorizontalAlignment.Stretch, MaxDropDownHeight = 320 };
    private TimeOnly _time;
    private bool _isFilling;

    public TimeBox()
    {
        for (var half = 0; half < 48; half++)
            _box.Items.Add(Text(TimeOnly.MinValue.AddMinutes(half * 30)));
        _box.SelectionChanged += (_, _) =>
        {
            if (!_isFilling && _box.SelectedItem is string text)
                Read(text);
        };
        _box.TextSubmitted += (_, e) =>
        {
            e.Handled = true;
            Read(e.Text);
        };
        _box.LostFocus += (_, _) => Read(_box.Text);
        Content = _box;
        Show();
    }

    /// <summary>Raised when the person chose another time.</summary>
    public event Action? Changed;

    public TimeOnly Time
    {
        get => _time;
        set
        {
            _time = value;
            Show();
        }
    }

    /// <summary>What a screen reader says.</summary>
    public string Label
    {
        get => AutomationProperties.GetName(_box);
        set => AutomationProperties.SetName(_box, value);
    }

    /// <summary>Takes over what is typed but not confirmed yet.</summary>
    public void Commit() => Read(_box.Text);

    private void Read(string text)
    {
        // Something that is no time is replaced by the last one.
        var time = QuickAdd.ReadTime(text, CultureInfo.CurrentCulture) ?? _time;
        var isNew = time != _time;
        Time = time;
        if (isNew)
            Changed?.Invoke();
    }

    private void Show()
    {
        _isFilling = true;
        var text = Text(_time);
        _box.SelectedIndex = _time is { Second: 0 } && _time.Minute % 30 == 0 ? (_time.Hour * 2) + (_time.Minute / 30) : -1;
        _box.Text = text;
        _isFilling = false;
    }

    private static string Text(TimeOnly time) => time.ToString("t", CultureInfo.CurrentCulture);
}
