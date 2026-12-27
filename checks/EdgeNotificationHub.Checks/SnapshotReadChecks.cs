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
            var tile = Find<ListBoxItem>(hub, i => i.Content is HubCard c && c.Id == key)
                ?? throw new InvalidOperationException("missing notification card for the bulk-read menu");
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
            string prefix = new('x', 320);
            ToastItem Long(string tail) => ToastItem.FromText("one", "同名", 4, clock.Now, prefix + tail);
            var before = Long("before");
            var after = Long("after");
            Require(before.Preview == prefix + "…" && before.Preview == after.Preview,
                "the preview intentionally omits the changed text");
            reader.Items = [before, other];
            center.TickAsync().GetAwaiter().GetResult();
            Pump();
            var longMenu = ReadAction();
            reader.Items = [after, other];
            center.TickAsync().GetAwaiter().GetResult();
            Pump();
            Click(longMenu);
            Require(center.UnreadCount == 2 && center.Rows.Single(r => r.Key == key).HasUnread,
                "edits beyond the preview must invalidate a pending bulk read");
            Click(ReadAction());
            Require(center.UnreadCount == 1 && reader.RemovalAttempts == 0,
                "an up-to-date menu still marks only the chosen group locally");
            Console.WriteLine("PASS #116 WPF stale menu ignores edits beyond the 320-character preview");

            var merged = original with { Id = 5, GitHubKey = "team/main#7" };
            var gone = original with { Id = 6 };
            var visible = original with { Id = 7 };
            reader.Items = [merged, gone, visible, other];
            center.TickAsync().GetAwaiter().GetResult();
            Pump();
            var partial = ReadAction();
            center.SetGitHubThreads([new("issue", "team/main", 7, false, "sample", clock.Now)]);
            reader.Items = [merged, visible, other];
            center.TickAsync().GetAwaiter().GetResult();
            Pump();
            Click(partial);
            Require(center.UnreadCount == 1 && center.Rows.Single(r => r.Key == key).Messages.Single().Item == visible,
                "only the remaining visible message is read");
            center.SetGitHubThreads([]);
            reader.Items = [merged, gone, visible, other];
            center.TickAsync().GetAwaiter().GetResult();
            Pump();
            var muted = ReadAction();
            var source = center.Rows.Single(r => r.Key == key);
            center.SetRule(source, TimeSpan.FromMinutes(15));
            Click(muted);
            center.Restore(source);
            remaining = center.Rows.SelectMany(r => r.Messages).Where(m => m.Unread).Select(m => m.Item).ToHashSet();
            Require(remaining.SetEquals([merged, gone, other]) && center.UnreadCount == 3 &&
                reader.Requests == 0 && reader.RemovalAttempts == 0,
                "merged, absent and muted messages keep their unread state after becoming visible again");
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
