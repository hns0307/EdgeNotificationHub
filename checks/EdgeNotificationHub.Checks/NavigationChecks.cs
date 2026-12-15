using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using EdgeNotificationHub;

internal static partial class Program
{
    private static void CheckNotificationNavigation(HubWindow hub, BoardViewModel board)
    {
        void Pump()
        {
            hub.UpdateLayout();
            hub.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            hub.UpdateLayout();
        }
        Button ButtonWith(string text) => Find<Button>(hub, b => b.IsVisible && b.Content as string == text)
            ?? throw new InvalidOperationException("Missing " + text);
        void Click(Button b)
        {
            b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump();
        }
        void Right()
        {
            foreach (var ev in new[] { UIElement.PreviewMouseRightButtonDownEvent, UIElement.MouseRightButtonUpEvent })
                hub.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Right)
                    { RoutedEvent = ev });
            Pump();
        }
        var center = board.Notifications;
        foreach (var (width, height) in new[] { (285, 330), (665, 235) })
        {
            hub.Width = width;
            hub.Height = height;
            Pump();
            Click((Button)hub.FindName("SettingsButton"));
            Require(!hub.CanGoBack((TextBox)hub.FindName("HotkeyInput")) &&
                !hub.CanGoBack(new Button { DataContext = new GitHubThread("1", "test/app", 1, false, "test", default) }) &&
                !hub.CanGoBack(new Button { DataContext = new DeskApp("app", "test", []) }) &&
                !hub.CanGoBack(new PasswordBox()) && !hub.CanGoBack(new Button { ContextMenu = new ContextMenu() }),
                "right click respects editing and context menus");
            Click(ButtonWith("通知与静音规则  ›"));
            Require(center.Open && !((Expander)hub.FindName("NotificationDiagnostics")).IsVisible,
                "routine inbox hides diagnostics");
            if (center.ShowGuide) Click(ButtonWith("知道了"));
            var key = center.Rows.Single(r => r.Messages.Count == 2).Messages[1].Key;
            var row = Find<Button>(hub, b => b.Tag is ToastKey id && id == key)!;
            row.BringIntoView();
            Pump();
            var scroll = (ScrollViewer)hub.FindName("NotificationScroll");
            double offset = scroll.VerticalOffset;
            Click(row);
            Require(center.CurrentMessage is { Unread: false } message && message.Key == key &&
                ((Border)hub.FindName("ToastDetail")).IsVisible, "open the exact second toast");
            Click(ButtonWith("GitHub"));
            Require(board.GitHub.Open, "open GitHub from message");
            Right();
            Require(center.CurrentMessage?.Key == key, "return to selected message");
            Right();
            Require(center.InList && center.Open && Math.Abs(scroll.VerticalOffset - offset) < 1,
                "right click restores list position");
            Click(ButtonWith("通知设置 ›"));
            Require(board.SettingsOpen && ((Expander)hub.FindName("NotificationOptions")).IsExpanded,
                "notification settings entry");
            Click(ButtonWith("返回"));
            Require(center.Open, "return from notification settings");
            Right();
            Require(board.SettingsOpen, "back to original settings");
            Right();
            Require(!board.SettingsOpen && !center.Open, "back to dashboard");
            Right();
            Require(hub.IsVisible && !hub.CanGoBack(hub), "dashboard is stable");
        }
        Console.WriteLine("PASS #43 #44 WPF guide, exact toast, history, narrow and wide, right-click exclusions");
    }
}
