using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using EdgeNotificationHub;
using Microsoft.Data.Sqlite;

internal static partial class Program
{
    private static void CheckSnapshotRead()
    {
        var folder = Directory.CreateTempSubdirectory("ReadMenu-");
        var store = new LayoutStore(Path.Combine(folder.FullName, "layout.db"));
        var doc = store.Read();
        doc.Updates.Automatic = false;
        doc.ResumeNotifications = doc.RemoveOnRead = true;
        doc.HideToastPreviews = true;
        doc.Mode = LayoutMode.Vertical;
        var clock = new TestClock();
        var original = new ToastItem("one", "同名", 1, clock.Now, "first");
        var changed = original with { Id = 2, Preview = "before" };
        var other = original with { AppId = "two" };
        var reader = new TestReader { Items = [original, changed, other] };
        var board = new BoardViewModel(doc, store, DemoCards.All, reader, clock);
        var center = board.Notifications;
        center.ResumeAsync().GetAwaiter().GetResult();
        var key = center.Rows.Single(r => r.Messages.Any(m => m.Key == original.Key)).Key;
        var hub = new HubWindow(board) { Width = 280, Height = 360, ShowInTaskbar = false, Left = -30000, Top = -30000 };
        void Pump()
        {
            hub.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            hub.UpdateLayout();
        }
        MenuItem ReadAction()
        {
            var tile = Find<ListBoxItem>(hub, i => i.Content is HubCard c && c.Id == key)!;
            hub.ShowCardMenu((HubCard)tile.Content, tile);
            Pump();
            return hub.ActiveActionMenu!.Items.OfType<MenuItem>().Single(i => i.Header as string == NotificationCenter.ReadAllLabel);
        }
        void Click(MenuItem action)
        {
            action.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            if (hub.ActiveActionMenu is { } menu) menu.IsOpen = false;
            Pump();
        }
        try
        {
            hub.Show();
            Pump();
            var oldMenu = ReadAction();
            var replacement = changed with { Preview = "after" };
            var later = original with { Id = 3, Created = clock.Now.AddSeconds(1), Preview = "new" };
            reader.Items = [later, original, replacement, other];
            center.TickAsync().GetAwaiter().GetResult();
            Pump();
            Require(center.UnreadCount == 4 && center.RemoveOnRead, "new snapshot arrived before menu command");
            Click(oldMenu);
            var remaining = center.Rows.SelectMany(r => r.Messages).Where(m => m.Unread).Select(m => m.Item).ToHashSet();
            Require(remaining.SetEquals([replacement, later, other]) && center.UnreadCount == 3,
                "old menu must leave new, changed and same-name sibling notifications unread");
            Require(board.Sections.SelectMany(s => s.Cards).Single(c => c.Id == key).UnreadCount == 2,
                "home badge only drops by the unchanged original");
            Click(ReadAction());
            Require(center.UnreadCount == 1 && center.Rows.Single(r => r.Key != key).HasUnread &&
                reader.Requests == 0 && reader.RemovalAttempts == 0, "fresh bulk action remains local");
            Console.WriteLine("PASS #116 WPF snapshot-scoped bulk read, replacements, same-name sources and zero removals");
        }
        finally
        {
            hub.Close();
            SqliteConnection.ClearAllPools();
            folder.Delete(true);
        }
    }
}
