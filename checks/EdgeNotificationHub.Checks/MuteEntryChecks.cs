using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using EdgeNotificationHub;

internal static partial class Program
{
    private static void CheckMuteEntry()
    {
        CheckQuickMute();
        CheckSnapshotRead();
        var folder = Directory.CreateTempSubdirectory("HubMute-");
        var store = new LayoutStore(Path.Combine(folder.FullName, "layout.db"));
        var clock = new TestClock();
        var a = new ToastItem("test.a", "同名应用", 1, clock.Now, "first");
        var b = a with { AppId = "test.b", Id = 2, Preview = "second" };
        var reader = new TestReader { Items = [a, b] };
        var doc = store.Read();
        doc.ResumeNotifications = doc.RemoveOnRead = true;
        doc.NotificationGuideDismissed = true;
        var board = new BoardViewModel(doc, store, DemoCards.All, reader, clock);
        var center = board.Notifications;
        var launches = new List<ProcessStartInfo>();
        var hub = new HubWindow(board)
        {
            ShowInTaskbar = false, Left = -30000, Top = -30000, Width = 280, Height = 330,
            StartNotificationSettings = info =>
            {
                launches.Add(info);
                if (launches.Count == 2) throw new InvalidOperationException("synthetic launch failure");
            }
        };
        try
        {
            center.ResumeAsync().GetAwaiter().GetResult();
            center.AllowRemoval = true;
            center.Open = true;
            hub.Show();
            hub.UpdateLayout();
            string key = center.Rows.Single(r => r.Messages.Single().Key == a.Key).Key;
            Button ActionFor(string tag) => Find<Button>(hub, button => button.IsVisible && button.Tag as string == tag &&
                button.DataContext is AppRow row && row.Key == key) ?? throw new InvalidOperationException("missing " + tag);
            void Click(string tag)
            {
                ActionFor(tag).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                hub.UpdateLayout();
            }
            Require(!center.ShowGuide && center.RemoveOnRead && center.AllowRemoval, "test both removal opt-ins with guide dismissed");
            foreach (string tag in new[] { "read", "mute", "disable" })
                Require(ActionFor(tag).Content is string text && text.Contains("Hub"), "scope visible before " + tag);
            var help = (TextBlock)hub.FindName("MuteHelp");
            Require(!help.IsVisible, "no repeated help before muting");
            Click("mute");
            Require(help.IsVisible && launches.Count == 0 && center.UnreadCount == 1 &&
                center.Rows.Single(r => r.Visible).Messages.Single().Key == b.Key, "only A muted, Windows settings remain closed");
            var scroll = (ScrollViewer)hub.FindName("NotificationScroll");
            Require(help.ActualWidth <= scroll.ViewportWidth && scroll.ExtentWidth <= scroll.ViewportWidth + 1 &&
                help.Text.Contains("横幅") && help.Text.Contains("提示音") && help.Text.Contains("通知中心") &&
                help.Text.Contains("不会随 Hub 静音到期而恢复"),
                "narrow inline help covers the three separate Windows settings");
            var link = (Hyperlink)hub.FindName("MuteSettingsLink");
            link.RaiseEvent(new RoutedEventArgs(Hyperlink.ClickEvent));
            Require(launches is [{ FileName: "ms-settings:notifications", UseShellExecute: true, Arguments: "" }],
                "explicit click opens only the general notification settings URI");

            var later = a with { Id = 3, Preview = "while muted" };
            reader.Items = [later, b];
            center.TickAsync().GetAwaiter().GetResult();
            hub.UpdateLayout();
            Click("restore");
            Require(!help.IsVisible && center.UnreadCount == 2 &&
                center.Rows.Single(r => r.Key == key).Messages.Single().Key == later.Key,
                "early restore shows only the current snapshot without reading or deleting it");
            Click("mute");
            clock.Now = clock.Now.AddHours(1);
            center.TickAsync().GetAwaiter().GetResult();
            hub.UpdateLayout();
            Require(!help.IsVisible && center.UnreadCount == 2 && launches.Count == 1, "expiry restores A without system action");
            Click("disable");
            clock.Now = clock.Now.AddDays(1);
            center.TickAsync().GetAwaiter().GetResult();
            hub.UpdateLayout();
            Require(help.IsVisible && center.UnreadCount == 1 && store.Read().NotificationRules[key].Until is null,
                "permanent hide keeps the same scope");
            link.RaiseEvent(new RoutedEventArgs(Hyperlink.ClickEvent));
            Require(center.Status.Contains("系统 → 通知") && help.IsVisible, "settings launch failure gives a manual path");
            Click("restore");
            Require(!help.IsVisible && store.Read().NotificationRules.Count == 0 && reader.Requests == 0 &&
                reader.Removes == 0 && reader.Items.SequenceEqual([later, b]) && launches.Count == 2 &&
                center.RemoveOnRead && center.AllowRemoval && center.UnreadCount == 2,
                "mute, expiry checks and restore never change Windows settings, read status or removal preferences");
            Click("read");
            Require(reader.Removes == 0 && center.UnreadCount == 1 && center.Rows.Single(row => row.Key != key).HasUnread,
                "bulk read remains local to A even when single-read removal is on");
            Click("mute");
            var other = center.Rows.Single(row => row.Visible);
            center.SetRule(other, null);
            var deadline = store.Read().NotificationRules[key].Until!.Value;
            // No ticks during downtime. Only the current system snapshot can become visible again.
            clock.Now = deadline.AddSeconds(1);
            var replacement = later with { Id = 4, Created = clock.Now, Preview = "after restart" };
            reader.Items = [replacement];
            var reopened = new BoardViewModel(store.Read(), store, DemoCards.All, reader, clock).Notifications;
            reopened.ResumeAsync().GetAwaiter().GetResult();
            Require(reopened.UnreadCount == 1 && reopened.Rows.Single(r => r.Visible).Messages.Single().Key == replacement.Key &&
                store.Read().NotificationRules.Keys.SequenceEqual([other.Key]), "expire only the elapsed mute after restart");
            reopened.Restore(reopened.Rows.Single(r => !r.Visible));
            Require(reopened.Rows.Count == 1 && store.Read().NotificationRules.Count == 0 &&
                reader.Requests == 0 && reader.RemovalAttempts == 0 && launches.Count == 2,
                "restoring a hidden source cannot resurrect a missing message or change Windows settings");
            Console.WriteLine("PASS #42 expiry while stopped, independent persistent mute and latest snapshot on restart");
            var demo = new BoardViewModel(store.Read(), store, DemoCards.All).Notifications;
            demo.SetRule(demo.Rows.First(), null);
            Require(!demo.ShowMuteHelp, "demo sources cannot prompt a real settings change from the list");
        }
        finally { hub.Close(); folder.Delete(recursive: true); }
        Console.WriteLine("PASS #42 WPF local mute scope, same-name apps, explicit settings link and no removals");
    }
}
