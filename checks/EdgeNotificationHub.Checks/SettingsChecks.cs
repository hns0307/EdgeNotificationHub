using System.Windows;
using System.Windows.Controls;
using EdgeNotificationHub;

internal static partial class Program
{
    private static void CheckSettings(HubWindow hub, BoardViewModel board)
    {
        var opener = (Button)hub.FindName("SettingsButton");
        var settings = (ScrollViewer)hub.FindName("SettingsScroll");
        var cards = (ScrollViewer)hub.FindName("BoardScroll");
        void Click(Button button)
        {
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            hub.UpdateLayout();
        }
        foreach (var (width, height) in new[] { (280, 285), (420, 220) })
        {
            hub.Width = width;
            hub.Height = height;
            hub.UpdateLayout();
            Require(opener.IsVisible && !settings.IsVisible && cards.IsVisible, "settings entry");
            Click(opener);
            Require(settings.IsVisible && !cards.IsVisible && settings.ViewportHeight > 30 &&
                settings.ScrollableHeight > 0 && settings.ExtentWidth <= settings.ViewportWidth + 1, "narrow settings viewport");
            foreach (var label in new[] { "主题与强调色", "固定、置顶与透明度", "恢复当前窗口尺寸", "保存快捷键",
                "＋ 新增分区", "通知与静音规则  ›", "Todoist  ›", "选择可信扩展" })
            {
                var button = Find<Button>(settings, b => b.Content as string == label);
                Require(button is { IsVisible: true } && button.ActualWidth <= settings.ViewportWidth, "accessible setting " + label);
            }
            settings.ScrollToBottom();
            hub.UpdateLayout();
            Require(settings.VerticalOffset > 0, "settings can scroll");
            Click(Find<Button>(hub, b => b.IsVisible && b.Content as string == "返回卡片")!);
            Require(!board.SettingsOpen && cards.IsVisible && opener.IsVisible, "return from settings");
        }
        Console.WriteLine("PASS WPF settings at 280x285 and 420x220, integrations, scroll and return");
    }
}
