using System.IO;
using EdgeNotificationHub;
using Microsoft.Data.Sqlite;

internal static partial class Program
{
    private static async Task CheckSourceBatches()
    {
        var folder = Directory.CreateTempSubdirectory("SourceBatch-");
        try
        {
            var store = new LayoutStore(Path.Combine(folder.FullName, "layout.db"));
            var doc = store.Read();
            doc.Sections[0].Vertical.Reverse();
            doc.Mode = LayoutMode.Horizontal;
            doc.Updates.Automatic = false;
            doc.ResumeNotifications = true;
            var clock = new TestClock();
            var sources = Enumerable.Range(1, 640).Select(i =>
                new ToastItem($"fixture.{i}", "Same label", (uint)i, clock.Now.AddSeconds(i), $"message {i}")).ToArray();
            var duplicate = new ToastItem("github", "GitHub", 700, clock.Now, "team/main#3");
            var reader = new TestReader { Items = [.. sources.Take(512), duplicate] };
            var board = new BoardViewModel(doc, store, DemoCards.All, reader, clock);
            var center = board.Notifications;
            center.SetGitHubThreads([new("test", "team/main", 3, false, "synthetic", clock.Now)]);
            await center.ResumeAsync();
            var home = board.Sections[0];
            var target = board.Sections[1];
            var ids = center.Rows.Select(r => r.Key).ToArray();
            Require(ids.Length == 512 && center.UnreadCount == 512 && board.GitHubUnreadCount == 1,
                "initial batch omits the merged GitHub message");
            foreach (var order in new[] { home.Model.Horizontal, home.Model.Vertical })
                Require(order.Take(order.IndexOf("notifications")).TakeLast(ids.Length).SequenceEqual(ids),
                    "snapshot order at both anchors");
            var stable = home.Cards.Single(c => c.Id == ids[0]);
            var moved = home.Cards.Single(c => c.Id == ids[^1]);
            board.MoveCard(home, target, moved, 0);
            doc.VerticalCards[moved.Id] = new(205, 98);
            board.CardsLocked = true;
            reader.Items = [.. sources.Skip(256), duplicate];
            await center.TickAsync();
            var incoming = center.Rows.Take(128).Select(r => r.Key).ToArray();
            Require(center.UnreadCount == 384 && !target.Cards.Any(c => c.Id == moved.Id) &&
                ReferenceEquals(stable, home.Cards.Single(c => c.Id == stable.Id)), "stable sibling while sources change");
            foreach (var order in new[] { home.Model.Horizontal, home.Model.Vertical })
                Require(order.Take(order.IndexOf("notifications")).TakeLast(128).SequenceEqual(incoming),
                    "new sources append to the anchor without consuming hidden slots");
            reader.Items = [.. sources.Reverse(), duplicate];
            await center.TickAsync();
            board.LayoutIndex = (int)LayoutMode.Vertical;
            var saved = store.Read();
            foreach (bool horizontal in new[] { true, false })
            {
                var all = saved.Sections.SelectMany(s => s.Order(horizontal)).ToArray();
                Require(all.Distinct().Count() == all.Length && saved.Sections[1].Order(horizontal).Contains(moved.Id) &&
                    center.Rows.All(row => all.Contains(row.Key)), "returning sources reuse original slots across both layouts");
            }
            Require(target.Cards.Single(c => c.Id == moved.Id).Summary == moved.Summary && saved.CardsLocked &&
                saved.VerticalCards[moved.Id].Width == 205 && center.UnreadCount == 640 &&
                reader.Requests == 0 && reader.RemovalAttempts == 0, "restored source, stored size and locked layout");
            Console.WriteLine("PASS #29 batched 640 sources, GitHub dedup, stable siblings, hidden slots and both saved orders");
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            folder.Delete(true);
        }
    }
}
