using System.IO;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using EdgeNotificationHub;

internal static partial class Program
{
    private static void CheckUpdateEntry()
    {
        var path = Path.Combine(Path.GetTempPath(), $"hub-update-ui-{Guid.NewGuid():N}.db");
        var store = new LayoutStore(path);
        var board = new BoardViewModel(store.Read(), store, DemoCards.All);
        var hub = new HubWindow(board) { ShowInTaskbar = false, Left = -30000, Top = -30000, Width = 285, Height = 330 };
        using var client = new HttpClient(new MockReleases { Body = NewRelease });
        try
        {
            hub.Show();
            hub.UpdateLayout();
            // Run on the dispatcher just like the real check, without starting any background services.
            var frame = new DispatcherFrame();
            var check = hub.Dispatcher.InvokeAsync(async () =>
            {
                try { await board.Updates.CheckAsync(false, default, client); }
                finally { frame.Continue = false; }
            });
            Dispatcher.PushFrame(frame);
            check.Task.Unwrap().GetAwaiter().GetResult();
            hub.UpdateLayout();
            var banner = (Border)hub.FindName("UpdateNotice");
            Require(banner.IsVisible && !board.SettingsOpen && !hub.IsActive, "inline notice without activation");
            Find<Button>(banner, b => b.Content is "查看")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            hub.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            hub.UpdateLayout();
            var group = (GroupBox)hub.FindName("UpdateOptions");
            Require(board.SettingsOpen && !banner.IsVisible && group.IsVisible &&
                ((ScrollViewer)hub.FindName("SettingsScroll")).VerticalOffset > 0 &&
                Find<Button>(group, b => b.Content is "检查更新")!.IsVisible &&
                Find<Button>(group, b => b.Content is "发布说明 ↗")!.IsVisible &&
                !Find<Button>(group, b => b.Content is "下载 ↗")!.IsVisible,
                "review opens update settings with notes only when package is missing");
            Require(store.Read().Updates.ShownVersion == "99.1.0", "isolated layout records the reviewed version");
        }
        finally { hub.Close(); File.Delete(path); }
        Console.WriteLine("PASS #46 isolated WPF update entry and review");
    }
}
