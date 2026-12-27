using System.IO;
using EdgeNotificationHub;
using Microsoft.Data.Sqlite;

internal static partial class Program
{
    private static async Task CheckReadHistoryBoundary()
    {
        var folder = Directory.CreateTempSubdirectory("HubReadBoundary-");
        try
        {
            var store = new LayoutStore(Path.Combine(folder.FullName, "layout.db"));
            var doc = store.Read();
            doc.ResumeNotifications = doc.RemoveOnRead = true;
            var clock = new TestClock();
            var batch = Enumerable.Range(1, 4096).Select(i =>
                new ToastItem("mail", "Test", (uint)i, clock.Now, $"fixture {i}")).ToArray();
            var reader = new TestReader { Items = batch };
            var center = new BoardViewModel(doc, store, DemoCards.All, reader, clock).Notifications;
            await center.ResumeAsync();
            center.MarkRead(center.Rows.Single());
            Require(center.UnreadCount == 0 && reader.RemovalAttempts == 0, "bulk read stays local at 4096");

            // The last read is absent just as the next action crosses the old
            // pruning threshold. The oldest entry remains live throughout.
            var omitted = batch[^1];
            var extra = omitted with { AppId = "other" };
            reader.Items = [.. batch[..^1], extra];
            await center.TickAsync();
            center.MarkRead(center.Rows.Single(r => r.HasUnread));
            reader.Items = [.. batch, extra];
            await center.TickAsync();
            Require(center.UnreadCount == 0, "a transient gap cannot turn a bulk read back into an unread action");
            await center.ReadOneAsync(omitted);
            await center.ReadOneAsync(batch[0]);
            Require(reader.RemovalAttempts == 0, "neither the returned message nor the oldest live row authorizes removal");

            // Churn through more than one window of identities, with repeated
            // short enumeration gaps and same-ID, new-occurrence replacements.
            for (int i = 1; i <= 64; i++)
            {
                var next = batch.Skip(1).Take(96).Select(t => t with { Created = clock.Now.AddMinutes(i) }).ToArray();
                reader.Items = [batch[0], .. next];
                await center.TickAsync();
                Require(center.UnreadCount == next.Length, "only new occurrences count as unread");
                center.MarkRead(center.Rows.Single());
                reader.Items = [batch[0]];
                await center.TickAsync();
                reader.Items = [batch[0], .. next];
                await center.TickAsync();
                await center.ReadOneAsync(next[^1]);
                Require(center.UnreadCount == 0 && reader.RemovalAttempts == 0, "no replay across repeated snapshot gaps");
            }
            Require(reader.Requests == 0, "synthetic resume uses no permission request");
            Console.WriteLine("PASS #41 10241 synthetic occurrences, bulk read boundary, 64 snapshot gaps and zero removals");
        }
        finally { SqliteConnection.ClearAllPools(); folder.Delete(true); }
    }

    private static async Task CheckSourceBatches()
    {
        await CheckReadHistoryBoundary();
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
