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

    // Only the last normal palette is retained. Do not cache system high-contrast
    // colors: those can change without a change in the high-contrast flag.
    private sealed record PaletteEntry(bool Light, string? Accent, IReadOnlyDictionary<string, Color> Colors);
    private static volatile PaletteEntry? lastPalette;

    internal static IReadOnlyDictionary<string, Color> Palette(ThemePreferences preferences, bool systemLight)
    {
        bool light = preferences.Mode switch { HubThemeMode.Light => true, HubThemeMode.Dark => false, _ => systemLight };
        if (lastPalette is { } entry && entry.Light == light && entry.Accent == preferences.Accent)
            return entry.Colors;
        Color Pick(string day, string night) => (Color)ColorConverter.ConvertFromString(light ? day : night);
        var result = new Dictionary<string, Color>
        {
            ["Ink"] = Pick("#1A1A1A", "#FFFFFF"),
            ["Muted"] = Pick("#5E5E5E", "#C2C2C2"),
            ["Panel"] = Pick("#F3F3F3", "#202020"),
            ["Surface"] = Pick("#E8E8E8", "#3B3B3B"),
            ["Card"] = Pick("#FBFBFB", "#2B2B2B"),
            ["Line"] = Pick("#E4E4E4", "#393939"),
            ["Outline"] = Pick("#828282", "#8C8C8C"),
            ["Warning"] = Pick("#B12B43", "#FFB6BA"),
            ["Coral"] = Pick("#D64F3E", "#FF927F"),
            ["Teal"] = Pick("#00836F", "#4AD6B2"),
            ["Violet"] = Pick("#8251CF", "#BB9AF8")
        };

        var accent = TryAccent(preferences.Accent, out var chosen) ? chosen : Pick("#0067C0", "#60CDFF");
        var end = light ? Colors.Black : Colors.White;
        var surfaces = new[] { result["Panel"], result["Card"], result["Surface"] };
        // Check the tinted button background too, including when the user chooses a custom color.
        for (int step = 0; step <= 100; step++)
        {
            var candidate = Mix(accent, end, step / 100.0);
            var tint = Mix(result["Card"], candidate, light ? 0.08 : 0.12);
            if (Contrast(candidate, tint) < 4.5 || surfaces.Any(bg => Contrast(candidate, bg) < 4.5)) continue;
            result["Accent"] = candidate;
            result["AccentTint"] = tint;
            result["OnAccent"] = light ? Colors.White : result["Panel"];
            break;
        }
        var colors = new System.Collections.ObjectModel.ReadOnlyDictionary<string, Color>(result);
        lastPalette = new(light, preferences.Accent, colors);
        return colors;
    }

    private static Color Mix(Color a, Color b, double ratio)
    {
        byte Channel(byte x, byte y) => (byte)Math.Round(x + (y - x) * ratio);
        return Color.FromRgb(Channel(a.R, b.R), Channel(a.G, b.G), Channel(a.B, b.B));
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

    internal static bool ResolveLight(ThemePreferences preferences, Func<bool>? read = null)
    {
        if (preferences.Mode != HubThemeMode.System) return preferences.Mode == HubThemeMode.Light;
        try
        {
            if (read is not null) return read();
            return Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                "AppsUseLightTheme", 0) is int value && value != 0;
        }
        catch (Exception error) when (error is UnauthorizedAccessException or System.Security.SecurityException or System.IO.IOException)
        {
            return false;
        }
    }

    internal static void Apply(ResourceDictionary resources, ThemePreferences preferences) =>
        Apply(resources, preferences, ResolveLight(preferences), SystemParameters.HighContrast);

    internal static void Apply(ResourceDictionary resources, ThemePreferences preferences, bool systemLight, bool highContrast)
    {
        // Load WPF's Fluent controls without changing the chrome of our borderless docked windows.
        const string root = "pack://application:,,,/PresentationFramework.Fluent;component/Themes/Fluent.";
        bool light = preferences.Mode == HubThemeMode.Light || preferences.Mode == HubThemeMode.System && systemLight;
        string variant = highContrast ? "HC" : light ? "Light" : "Dark";
        var source = new Uri($"{root}{variant}.xaml");
        var merged = resources.MergedDictionaries;
        if (merged.Count == 0 || merged[0].Source?.OriginalString.StartsWith(root, StringComparison.Ordinal) != true)
            merged.Insert(0, new ResourceDictionary { Source = source });
        else if (merged[0].Source != source)
            merged[0] = new ResourceDictionary { Source = source };

        IReadOnlyDictionary<string, Color> colors = highContrast
            ? new Dictionary<string, Color>
            {
                ["Ink"] = SystemColors.WindowTextColor, ["Muted"] = SystemColors.WindowTextColor,
                ["Accent"] = Contrast(SystemColors.HotTrackColor, SystemColors.WindowColor) >= 4.5
                    ? SystemColors.HotTrackColor : SystemColors.WindowTextColor,
                ["OnAccent"] = SystemColors.WindowColor,
                ["AccentTint"] = SystemColors.WindowColor, ["Panel"] = SystemColors.WindowColor,
                ["Outline"] = SystemColors.WindowTextColor, ["Teal"] = SystemColors.WindowTextColor,
                ["Violet"] = SystemColors.WindowTextColor,
                ["Coral"] = SystemColors.WindowTextColor,
                ["Surface"] = SystemColors.WindowColor, ["Card"] = SystemColors.WindowColor,
                ["Line"] = SystemColors.WindowTextColor, ["Warning"] = SystemColors.WindowTextColor
            }
            : Palette(preferences, systemLight);
        foreach (var (key, color) in colors)
        {
            if (resources[key] is SolidColorBrush old && old.Color == color) continue;
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            resources[key] = brush;
        }
    }
}
