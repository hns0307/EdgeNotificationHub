using System.IO;
using System.Net.Http;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;
using EdgeNotificationHub;

internal static partial class Program
{
    private static void CheckGitHubEntry()
    {
        var path = Path.Combine(Path.GetTempPath(), $"hub-github-ui-{Guid.NewGuid():N}.db");
        var store = new LayoutStore(path);
        var doc = store.Read();
        doc.ResumeNotifications = true;
        var clock = new TestClock();
        var win = new TestReader { Items = [
            new("mail", "Outlook", 1, clock.Now, "[team/main] Update (#3)"),
            new("mail", "Outlook", 2, clock.Now, "[Calendar] Review · https://github.com/team/main/issues/3")
        ] };
        var board = new BoardViewModel(doc, store, DemoCards.All, win, clock);
        var hub = new HubWindow(board) { ShowInTaskbar = false, Left = -30000, Top = -30000, Width = 285, Height = 330 };
        string value = "ghp_" + Guid.NewGuid().ToString("N");
        using var client = new HttpClient(new MockNotifications(value));
        void Click(Func<Button, bool> match)
        {
            var button = Find<Button>(hub, b => b.IsVisible && b.IsEnabled && match(b))
                ?? throw new InvalidOperationException("Missing GitHub navigation button");
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            hub.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            hub.UpdateLayout();
        }
        bool HasToast(int index) => Find<Button>(hub, b => b.IsVisible && b.Tag is ToastKey key &&
            key == win.Items[index].Key) is not null;
        try
        {
            // No HubWindow.Start, real profile, CLI, browser or system notification listener.
            // Page navigation normally focuses the return button. Keep this off-screen test out of the foreground.
            hub.PreviewGotKeyboardFocus += (_, e) => e.Handled = true;
            hub.Show();
            var frame = new DispatcherFrame();
            var connect = hub.Dispatcher.InvokeAsync(async () =>
            {
                try
                {
                    await board.Notifications.ResumeAsync();
                    await board.GitHub.ConnectAsync(value, default, client);
                }
                finally { frame.Continue = false; }
            });
            Dispatcher.PushFrame(frame);
            connect.Task.Unwrap().GetAwaiter().GetResult();
            hub.UpdateLayout();
            Click(b => AutomationProperties.GetName(b) == "通知 1");
            Require(!HasToast(0) && HasToast(1), "ordinary calendar mail remains in Windows list");
            Click(b => b.Content is "GitHub");
            Require(Find<Button>(hub, b => b.IsVisible && b.DataContext is GitHubThread { Key: "team/main#3" }) is not null,
                "GitHub tab shows the matching issue");
            Click(b => b.Content is "停止");
            Click(b => b.Content is "返回");
            Require(HasToast(0) && HasToast(1) && board.Notifications.Badge == "通知 2", "stop restores both Windows rows");
            Require(win.Requests == 0 && win.Removes == 0, "no system actions");
            Require(!hub.IsActive, "off-screen fixture stays inactive");
        }
        finally { hub.Close(); File.Delete(path); }
        Console.WriteLine("PASS #13 WPF notification badge, mail rows, GitHub issue and stop/return");
    }
}
