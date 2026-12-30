using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.UI;
using Windows.UI.ViewManagement;

namespace ElevenCal;

/// <summary>
/// Keeps text in and on the Windows accent colour readable. With some accents WinUI's own pairs of fill and text have
/// too little contrast, so this moves the colour away from the text until it has enough.
/// </summary>
internal static class AccentColors
{
    private const double MinContrast = 4.5;

    private static readonly UISettings Settings = new();
    private static readonly Color Black = Color.FromArgb(255, 0, 0, 0);
    private static readonly Color White = Color.FromArgb(255, 255, 255, 255);

    // What the app draws accent text on, at its least favourable.
    private static readonly Color DarkPaper = Color.FromArgb(255, 44, 44, 44);
    private static readonly Color LightPaper = Color.FromArgb(255, 238, 238, 238);

    /// <summary>Has to run before the first window. Changes of the accent colour apply while the app runs.</summary>
    public static void Apply(ResourceDictionary resources, DispatcherQueue dispatcher)
    {
        var overrides = new ResourceDictionary();
        var dark = new Brushes(overrides.ThemeDictionaries, "Default");
        var light = new Brushes(overrides.ThemeDictionaries, "Light");
        Update();
        resources.MergedDictionaries.Add(overrides);
        Settings.ColorValuesChanged += (_, _) => dispatcher.TryEnqueue(Update);

        void Update()
        {
            dark.Set(
                Readable(Settings.GetColorValue(UIColorType.AccentLight2), Black, White), Black, White,
                Readable(Settings.GetColorValue(UIColorType.AccentLight3), DarkPaper, White));
            light.Set(
                Readable(Settings.GetColorValue(UIColorType.AccentDark1), White, Black), White, Black,
                Readable(Settings.GetColorValue(UIColorType.AccentDark2), LightPaper, Black));
        }
    }

    private static Color Readable(Color color, Color against, Color toward)
    {
        var result = color;
        for (var share = 0.05; Contrast(result, against) < MinContrast && share <= 1; share += 0.05)
            result = Mix(color, toward, share);
        return result;
    }

    private static Color Mix(Color a, Color b, double share)
    {
        byte Channel(byte x, byte y) => (byte)Math.Round(x + ((y - x) * share));
        return Color.FromArgb(255, Channel(a.R, b.R), Channel(a.G, b.G), Channel(a.B, b.B));
    }

    /// <summary>The contrast ratio of the accessibility guidelines (WCAG).</summary>
    private static double Contrast(Color a, Color b)
    {
        var (x, y) = (Luminance(a), Luminance(b));
        return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05);

        static double Luminance(Color c) => (0.2126 * Linear(c.R)) + (0.7152 * Linear(c.G)) + (0.0722 * Linear(c.B));
        static double Linear(byte channel)
        {
            var value = channel / 255.0;
            return value <= 0.04045 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4);
        }
    }

    /// <summary>The brushes of one theme that WinUI's controls and the styles of the app look up.</summary>
    private sealed class Brushes
    {
        private readonly SolidColorBrush _fill = new();
        private readonly SolidColorBrush _hover = new();
        private readonly SolidColorBrush _pressed = new();
        private readonly SolidColorBrush _on = new();
        private readonly SolidColorBrush _text = new();

        public Brushes(IDictionary<object, object> themes, string theme)
        {
            themes[theme] = new ResourceDictionary
            {
                ["AccentButtonBackground"] = _fill,
                ["AccentButtonBackgroundPointerOver"] = _hover,
                ["AccentButtonBackgroundPressed"] = _pressed,
                ["AccentButtonForeground"] = _on,
                ["AccentButtonForegroundPointerOver"] = _on,
                ["AccentButtonForegroundPressed"] = _on,
                ["AccentFillColorDefaultBrush"] = _fill,
                ["AccentTextFillColorPrimaryBrush"] = _text,
                ["HyperlinkForeground"] = _text,
                ["HyperlinkForegroundPointerOver"] = _text,
                ["HyperlinkForegroundPressed"] = _text,
                ["HyperlinkButtonForeground"] = _text,
                ["HyperlinkButtonForegroundPointerOver"] = _text,
                ["HyperlinkButtonForegroundPressed"] = _text,
                ["ProgressBarForeground"] = _fill,
                ["ProgressRingForegroundThemeBrush"] = _fill,
                ["SelectorBarItemPillFill"] = _fill,
                ["CheckBoxCheckBackgroundFillChecked"] = _fill,
                ["CheckBoxCheckBackgroundFillCheckedPointerOver"] = _hover,
                ["CheckBoxCheckBackgroundFillCheckedPressed"] = _pressed,
                ["CheckBoxCheckBackgroundStrokeChecked"] = _fill,
                ["CheckBoxCheckBackgroundStrokeCheckedPointerOver"] = _hover,
                ["CheckBoxCheckBackgroundStrokeCheckedPressed"] = _pressed,
                ["ListViewItemCheckBoxSelectedBrush"] = _fill,
                ["ListViewItemCheckBoxSelectedPointerOverBrush"] = _hover,
                ["ListViewItemCheckBoxSelectedPressedBrush"] = _pressed,
                ["RadioButtonOuterEllipseCheckedFill"] = _fill,
                ["RadioButtonOuterEllipseCheckedFillPointerOver"] = _hover,
                ["RadioButtonOuterEllipseCheckedFillPressed"] = _pressed,
                ["RadioButtonOuterEllipseCheckedStroke"] = _fill,
                ["RadioButtonOuterEllipseCheckedStrokePointerOver"] = _hover,
                ["RadioButtonOuterEllipseCheckedStrokePressed"] = _pressed,
                ["CheckBoxCheckBackgroundFillIndeterminate"] = _fill,
                ["CheckBoxCheckBackgroundFillIndeterminatePointerOver"] = _hover,
                ["CheckBoxCheckBackgroundFillIndeterminatePressed"] = _pressed,
                ["CheckBoxCheckBackgroundStrokeIndeterminate"] = _fill,
                ["CheckBoxCheckBackgroundStrokeIndeterminatePointerOver"] = _hover,
                ["CheckBoxCheckBackgroundStrokeIndeterminatePressed"] = _pressed,
                ["ToggleButtonBackgroundChecked"] = _fill,
                ["ToggleButtonBackgroundCheckedPointerOver"] = _hover,
                ["ToggleButtonBackgroundCheckedPressed"] = _pressed,
                ["ToggleButtonForegroundChecked"] = _on,
                ["ToggleButtonForegroundCheckedPointerOver"] = _on,
                ["ToggleButtonForegroundCheckedPressed"] = _on,
                ["ToggleSwitchFillOn"] = _fill,
                ["ToggleSwitchFillOnPointerOver"] = _hover,
                ["ToggleSwitchFillOnPressed"] = _pressed,
                ["CalendarViewTodayBackground"] = _fill,
                ["CalendarViewTodayForeground"] = _on,
            };
        }

        /// <param name="away">Hovering moves the fill further from its text, so that it only gets more readable.</param>
        public void Set(Color fill, Color on, Color away, Color text)
        {
            _fill.Color = fill;
            _hover.Color = Mix(fill, away, 0.1);
            _pressed.Color = Mix(fill, away, 0.2);
            _on.Color = on;
            _text.Color = text;
        }
    }
}
