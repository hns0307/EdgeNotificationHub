using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace EdgeNotificationHub;

internal sealed record WindowLook(bool Topmost = false, int OpacityPercent = 100)
{
    internal const int Minimum = 55, Maximum = 100;
    internal int ClampedOpacity => Math.Clamp(OpacityPercent, Minimum, Maximum);
    internal double EffectiveOpacity(double animationProgress) => Math.Clamp(animationProgress, 0, 1) * ClampedOpacity / 100.0;
}

internal sealed class WindowLookDialog : Window
{
    private readonly CheckBox pin = new() { Content = "固定展开", Margin = new(0, 9, 0, 5) };
    private readonly CheckBox topmost = new() { Content = "置顶于普通窗口", Margin = new(0, 12, 0, 5) };
    private readonly Slider opacity = new()
    {
        Minimum = WindowLook.Minimum, Maximum = WindowLook.Maximum, TickFrequency = 5,
        SmallChange = 1, LargeChange = 5, Margin = new(0, 5, 0, 4)
    };

    internal bool Pinned => pin.IsChecked == true;
    internal WindowLook Selection => new(topmost.IsChecked == true, (int)Math.Round(opacity.Value));

    internal WindowLookDialog(WindowLook original, bool docked, bool pinned, Action<int> preview)
    {
        Title = "Hub 显示设置";
        Width = 370;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        SetResourceReference(BackgroundProperty, "Panel");
        SetResourceReference(ForegroundProperty, "Ink");
        SetResourceReference(FontFamilyProperty, "UiFont");

        var stack = new StackPanel { Margin = new(22, 17, 22, 19) };
        Content = stack;
        stack.Children.Add(new TextBlock { Text = "显示", FontSize = 21, FontWeight = FontWeights.SemiBold });
        void AddHint(string text)
        {
            var hint = new TextBlock { Text = text };
            hint.SetResourceReference(StyleProperty, "StatusText");
            stack.Children.Add(hint);
        }
        pin.IsEnabled = docked;
        pin.IsChecked = pinned;
        topmost.IsChecked = original.Topmost;
        pin.SetResourceReference(ForegroundProperty, "Ink");
        topmost.SetResourceReference(ForegroundProperty, "Ink");
        stack.Children.Add(pin);
        AddHint(docked ? "固定时，移开鼠标也不会收起。" : "贴边后才能选择是否固定展开。");
        stack.Children.Add(topmost);
        AddHint("仅改变窗口层级，不影响自动收起。");

        opacity.Value = original.ClampedOpacity;
        AutomationProperties.SetName(opacity, "窗口不透明度");
        var opacityTitle = new TextBlock { Margin = new(0, 15, 0, 0), FontWeight = FontWeights.SemiBold };
        void DescribeOpacity() => opacityTitle.Text = $"不透明度：{(int)Math.Round(opacity.Value)}%";
        DescribeOpacity();
        opacity.ValueChanged += (_, _) => { DescribeOpacity(); preview((int)Math.Round(opacity.Value)); };
        stack.Children.Add(opacityTitle);
        stack.Children.Add(opacity);
        AddHint("调整时可即时预览，设置窗口始终保持清晰。");

        var footer = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, Margin = new(0, 15, 0, 0) };
        stack.Children.Add(footer);
        var reset = new Button { Content = "恢复默认", Margin = new(0, 0, 8, 0) };
        reset.Click += (_, _) => { if (docked) pin.IsChecked = false; topmost.IsChecked = false; opacity.Value = WindowLook.Maximum; };
        footer.Children.Add(reset);
        footer.Children.Add(new Button { Content = "取消", IsCancel = true, Margin = new(0, 0, 8, 0) });
        var save = new Button { Content = "保存", IsDefault = true, MinWidth = 72 };
        save.Click += (_, _) => DialogResult = true;
        save.SetResourceReference(StyleProperty, "PrimaryButton");
        footer.Children.Add(save);
    }
}
