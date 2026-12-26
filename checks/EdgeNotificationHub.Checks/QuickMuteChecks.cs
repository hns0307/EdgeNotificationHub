using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using EdgeNotificationHub;
using Microsoft.Data.Sqlite;

internal static partial class Program
{
    private static void CheckQuickMute()
    {
        var dir = Directory.CreateTempSubdirectory("HubQuickMute-");
        var store = new LayoutStore(Path.Combine(dir.FullName, "layout.db"));
        var clock = new TestClock();
        var first = new ToastItem("one", "同名", 11, clock.Now, "A");
        var second = first with { AppId = "two", Id = 12, Preview = "B" };
        var reader = new TestReader { Items = [first, second] };
        var doc = store.Read();
        doc.ResumeNotifications = doc.RemoveOnRead = true;
        doc.Updates.Automatic = false;
        doc.Mode = LayoutMode.Vertical;
        var board = new BoardViewModel(doc, store, DemoCards.All, reader, clock);
        var center = board.Notifications;
        center.ResumeAsync().GetAwaiter().GetResult();
        var key = center.Rows.Single(r => r.Messages.Single().Key == first.Key).Key;
        var hub = new HubWindow(board, _ => Task.FromResult(LoginStartup.Unverified))
            { Width = 280, Height = 330, ShowInTaskbar = false, Left = -30000, Top = -30000 };
        void Pump()
        {
            hub.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            hub.UpdateLayout();
        }
        void Click(Button b)
        {
            b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Pump();
        }
        void Back() => Click(Find<Button>(hub, b => b.IsVisible && b.Content as string == "返回")!);
        void Choose(int index)
        {
            Click((Button)hub.FindName("SettingsButton"));
            var picker = (ComboBox)hub.FindName("QuickMutePicker");
            var settings = (ScrollViewer)hub.FindName("SettingsScroll");
            picker.BringIntoView();
            Pump();
            Require(picker.IsVisible && picker.Items.Count == 4 && settings.ScrollableWidth < 1, "narrow settings mute presets");
            picker.SelectedIndex = index;
            Pump();
            Back();
        }
        try
        {
            hub.Show();
            Pump();
            Require(center.QuickMute.Minutes == 60 && center.QuickMute.ActionLabel == "Hub 内静音 1 小时",
                "default one hour");
            Choose(1);
            Require(center.QuickMute.ActionLabel == "Hub 内静音 30 分钟" && store.Read().QuickMuteMinutes == 30 &&
                store.Read().NotificationRules.Count == 0 && center.UnreadCount == 2, "changing the preset alone mutes nothing");
            Choose(0);
            var item = Find<ListBoxItem>(hub, i => i.Content is HubCard c && c.Id == key)!;
            hub.ShowCardMenu((HubCard)item.Content, item);
            var mute = hub.ActiveActionMenu!.Items.OfType<MenuItem>().Single(m => m.Header as string == "Hub 内静音 15 分钟");
            hub.ActiveActionMenu!.IsOpen = false;
            mute.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Pump();
            var until = clock.Now.AddMinutes(15);
            Require(store.Read().NotificationRules[key].Until == until && center.UnreadCount == 1 &&
                center.Rows.Single(r => r.Visible).Messages.Single().Key == second.Key, "only selected app muted");
            Choose(3);
            var saved = store.Read();
            var restart = new BoardViewModel(saved, store, DemoCards.All, new TestReader(), clock);
            Require(restart.Notifications.QuickMute.Minutes == 240 && saved.NotificationRules[key].Until == until,
                "preset persists without rescheduling existing rules");
            clock.Now = until.AddSeconds(-1);
            center.TickAsync().GetAwaiter().GetResult();
            Require(center.UnreadCount == 1, "mute remains until deadline");
            clock.Now = until;
            center.TickAsync().GetAwaiter().GetResult();
            Pump();
            Require(center.UnreadCount == 2 && store.Read().NotificationRules.Count == 0, "exact expiry");
            Click((Button)hub.FindName("SettingsButton"));
            Click(Find<Button>(hub, b => b.IsVisible && b.Content as string == "通知与静音规则  ›")!);
            Button ActionFor(string tag) => Find<Button>(hub, b => b.IsVisible && b.Tag as string == tag &&
                b.DataContext is AppRow row && row.Key == key)!;
            Require(ActionFor("mute").Content as string == "Hub 内静音 4 小时", "list uses saved label");
            Click(ActionFor("mute"));
            Require(store.Read().NotificationRules[key].Until == clock.Now.AddHours(4), "list applies saved duration");
            Click(ActionFor("restore"));
            Require(center.UnreadCount == 2 && reader.Requests == 0 && reader.RemovalAttempts == 0 &&
                store.Read().NotificationRules.Count == 0, "restore is local and preserves unread messages");
            Console.WriteLine("PASS #92 WPF quick mute, same-name apps, exact expiry, restart, no reschedule or removal");
        }
        finally
        {
            hub.Close();
            SqliteConnection.ClearAllPools();
            dir.Delete(true);
        }
    }
}
