using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Shapes;

namespace EdgeNotificationHub;

internal sealed class ThemeDialog : Window
{
    private readonly RadioButton system = new() { Content = "跟随系统", GroupName = "HubThemeMode" };
    private readonly RadioButton light = new() { Content = "浅色", GroupName = "HubThemeMode" };
    private readonly RadioButton dark = new() { Content = "深色", GroupName = "HubThemeMode" };
    private readonly TextBox accent = new() { MaxLength = 7, Width = 112, ToolTip = "输入 #RRGGBB；留空使用默认色" };
    private readonly TextBlock feedback = new() { Name = "AccentFeedback", TextWrapping = TextWrapping.Wrap, FontSize = 12, MinHeight = 20, Margin = new(0, 7, 0, 0) };
    private readonly Button save = new() { Content = "保存", IsDefault = true, MinWidth = 72 };
    internal ThemePreferences Selection { get; private set; }

    internal ThemeDialog(ThemePreferences original)
    {
        Selection = original;
        Title = "Hub 配色";
        Width = 400;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        SetResourceReference(BackgroundProperty, "Panel");
        SetResourceReference(ForegroundProperty, "Ink");
        SetResourceReference(FontFamilyProperty, "UiFont");

        var stack = new StackPanel { Margin = new(22, 17, 22, 19) };
        Content = stack;
        stack.Children.Add(new TextBlock { Text = "外观", FontSize = 21, FontWeight = FontWeights.SemiBold });
        var description = new TextBlock { Text = "更改会即时预览，保存后在下次启动恢复。", Margin = new(0, 4, 0, 15) };
        description.SetResourceReference(StyleProperty, "StatusText");
        stack.Children.Add(description);
        var modes = new UniformGrid { Rows = 1 };
        stack.Children.Add(modes);
        foreach (var radio in new[] { system, light, dark })
        {
            radio.Margin = new(0, 0, 6, 0);
            radio.SetResourceReference(ForegroundProperty, "Ink");
            modes.Children.Add(radio);
        }
        (original.Mode switch { HubThemeMode.Light => light, HubThemeMode.Dark => dark, _ => system }).IsChecked = true;

        stack.Children.Add(new TextBlock { Text = "强调色", Margin = new(0, 17, 0, 5), FontWeight = FontWeights.SemiBold });
        AutomationProperties.SetName(accent, "自定义强调色");
        accent.HorizontalAlignment = HorizontalAlignment.Left;
        accent.Text = original.Accent ?? "";
        stack.Children.Add(accent);
        var presets = new WrapPanel { Margin = new(0, 8, 0, 0) };
        stack.Children.Add(presets);
        foreach (var (label, color) in new[] { ("蓝", "#4776C8"), ("紫", "#8C56C9"), ("金", "#E69F3B"), ("玫瑰", "#CA5F79") })
        {
            var swatch = new StackPanel { Orientation = Orientation.Horizontal };
            swatch.Children.Add(new Ellipse
            {
                Width = 14, Height = 14, Margin = new(0, 0, 6, 0),
                Fill = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color))
            });
            swatch.Children.Add(new TextBlock { Text = label });
            var button = new Button { Content = swatch, ToolTip = color, Margin = new(0, 0, 6, 0) };
            AutomationProperties.SetName(button, label + "色");
            button.Click += (_, _) => accent.Text = color;
            presets.Children.Add(button);
        }
        var preview = new Border { Padding = new(10, 6, 10, 6), Margin = new(0, 12, 0, 0), CornerRadius = new(6) };
        preview.SetResourceReference(Border.BackgroundProperty, "AccentTint");
        var sample = new TextBlock { Text = "强调色预览", FontWeight = FontWeights.SemiBold };
        sample.SetResourceReference(TextBlock.ForegroundProperty, "Accent");
        preview.Child = sample;
        stack.Children.Add(preview);
        stack.Children.Add(feedback);
        var footer = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, Margin = new(0, 14, 0, 0) };
        stack.Children.Add(footer);
        var reset = new Button { Content = "恢复默认", Margin = new(0, 0, 8, 0) };
        reset.Click += (_, _) => { system.IsChecked = true; accent.Clear(); Preview(); };
        footer.Children.Add(reset);
        footer.Children.Add(new Button { Content = "取消", IsCancel = true, Margin = new(0, 0, 8, 0) });
        save.SetResourceReference(StyleProperty, "PrimaryButton");
        footer.Children.Add(save);
        save.Click += (_, _) => { if (Preview()) DialogResult = true; };
        foreach (var radio in new[] { system, light, dark })
            radio.Checked += (_, _) => Preview();
        accent.TextChanged += (_, _) => Preview();
        Preview();
    }

    private bool Preview()
    {
        string text = accent.Text.Trim();
        if (text.Length != 0 && !HubTheme.TryAccent(text, out _))
        {
            feedback.SetResourceReference(TextBlock.ForegroundProperty, "Warning");
            feedback.Text = "输入 #RRGGBB（例如 #4776C8），或留空。";
            save.IsEnabled = false;
            return false;
        }
        save.IsEnabled = true;
        feedback.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        Selection = new(light.IsChecked == true ? HubThemeMode.Light : dark.IsChecked == true ? HubThemeMode.Dark : HubThemeMode.System,
            text.Length == 0 ? null : text.ToUpperInvariant());
        RefreshPreview();
        return true;
    }

    internal void RefreshPreview() => RefreshPreview(HubTheme.ResolveLight(Selection), SystemParameters.HighContrast);

    internal void RefreshPreview(bool systemLight, bool highContrast)
    {
        // Invalid input leaves the last valid selection in effect. A system change
        // must still update the palette without replacing the validation message.
        var resources = Application.Current.Resources;
        HubTheme.Apply(resources, Selection, systemLight, highContrast);
        if (!save.IsEnabled) return;
        var color = ((SolidColorBrush)resources["Accent"]).Color;
        string hex = $"#{color.R:X2}{color.G:X2}{color.B:X2}";
        bool lightMode = Selection.Mode == HubThemeMode.Light ||
            (Selection.Mode == HubThemeMode.System && systemLight);
        string mode = lightMode ? "浅色" : "深色";
        string adjustment = Selection.Accent is not null && Selection.Accent != hex
            ? " · 已为对比度调整，保存时保留原色" : "";
        feedback.Text = highContrast ? $"Windows 高对比度 · 系统强调色 {hex}" :
            $"{mode} · 实际强调色 {hex}{adjustment}";
    }
}
