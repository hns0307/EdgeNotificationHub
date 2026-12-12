using System.Globalization;
using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;

namespace EdgeNotificationHub;

internal enum HubThemeMode { System, Light, Dark }
internal sealed record ThemePreferences(HubThemeMode Mode = HubThemeMode.System, string? Accent = null);

internal static class HubTheme
{
    internal static bool TryAccent(string? text, out Color color)
    {
        color = default;
        if (text is null || text.Length != 7 || text[0] != '#' ||
            !uint.TryParse(text.AsSpan(1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out uint rgb))
            return false;
        color = Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
        return true;
    }

    internal static IReadOnlyDictionary<string, Color> Palette(ThemePreferences preferences, bool systemLight)
    {
        bool light = preferences.Mode switch { HubThemeMode.Light => true, HubThemeMode.Dark => false, _ => systemLight };
        string[] values = light
            ? ["#17212F", "#465467", "#1D50A0", "#EEF1F6", "#F8FAFE", "#FFFFFF", "#A4ADBA", "#962F17"]
            : ["#F2F5FA", "#ADB9CC", "#A9C8FF", "#131820", "#1B2330", "#232D3C", "#637187", "#FFC1AC"];
        string[] keys = ["Ink", "Muted", "Accent", "Panel", "Surface", "Card", "Line", "Warning"];
        var result = keys.Zip(values).ToDictionary(pair => pair.First, pair => (Color)ColorConverter.ConvertFromString(pair.Second));
        if (TryAccent(preferences.Accent, out var chosen))
        {
            // Accents are also used as text; tint toward the contrasting end until readable on all host surfaces.
            Color end = light ? Colors.Black : Colors.White;
            var surfaces = new[] { result["Panel"], result["Card"], result["Surface"] };
            for (int i = 0; i <= 100; i++)
            {
                double blend = i / 100.0;
                byte Mix(byte original, byte target) => (byte)Math.Round(original * (1 - blend) + target * blend);
                var candidate = Color.FromRgb(Mix(chosen.R, end.R), Mix(chosen.G, end.G), Mix(chosen.B, end.B));
                if (surfaces.All(surface => Contrast(candidate, surface) >= 4.5))
                {
                    result["Accent"] = candidate;
                    break;
                }
            }
        }
        return result;
    }

    internal static double Contrast(Color a, Color b)
    {
        double Channel(byte x)
        {
            double n = x / 255.0;
            return n <= 0.04045 ? n / 12.92 : Math.Pow((n + 0.055) / 1.055, 2.4);
        }
        double Lum(Color c) => 0.2126 * Channel(c.R) + 0.7152 * Channel(c.G) + 0.0722 * Channel(c.B);
        double l1 = Lum(a), l2 = Lum(b);
        return (Math.Max(l1, l2) + 0.05) / (Math.Min(l1, l2) + 0.05);
    }

    internal static bool ReadSystemLight()
    {
        try
        {
            return Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                "AppsUseLightTheme", 0) is int value && value != 0;
        }
        catch (Exception error) when (error is UnauthorizedAccessException or System.Security.SecurityException)
        {
            return false;
        }
    }

    internal static void Apply(ResourceDictionary resources, ThemePreferences preferences)
    {
        IReadOnlyDictionary<string, Color> colors = SystemParameters.HighContrast
            ? new Dictionary<string, Color>
            {
                ["Ink"] = SystemColors.WindowTextColor, ["Muted"] = SystemColors.WindowTextColor,
                ["Accent"] = SystemColors.HotTrackColor, ["Panel"] = SystemColors.WindowColor,
                ["Surface"] = SystemColors.WindowColor, ["Card"] = SystemColors.WindowColor,
                ["Line"] = SystemColors.WindowTextColor, ["Warning"] = SystemColors.WindowTextColor
            }
            : Palette(preferences, ReadSystemLight());
        foreach (var (key, color) in colors)
        {
            if (resources[key] is SolidColorBrush old && old.Color == color) continue;
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            resources[key] = brush;
        }
    }
}
