using System.IO;
using System.Text;
using EdgeNotificationHub;
using Microsoft.Data.Sqlite;
using System.Net;
using System.Net.Http;

internal static partial class Program
{
    private sealed class TestClock : TimeProvider
    {
        internal DateTimeOffset Now = new(2026, 12, 12, 12, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class TestReader : IToastReader
    {
        public bool Supported { get; set; } = true;
        internal ListenerAccess Access = ListenerAccess.Allowed;
        internal int Requests, Reads, Checks, RemovalAttempts, Removes;
        internal bool Reject, Ignore, RevokeOnRemove, RejectAccessCheck;
        public bool IsAbsent(uint id) => !Items.Any(item => item.Id == id);
        public bool TryRemove(ToastItem expected)
        {
            RemovalAttempts++;
            // Like GetNotification(id), resolve the current occupant before comparing the full record.
            if (!expected.MatchesForRemoval(Items.FirstOrDefault(item => item.Id == expected.Id))) return false;
            if (RevokeOnRemove)
            {
                Access = ListenerAccess.Denied;
                throw new UnauthorizedAccessException();
            }
            Removes++;
            if (Reject) throw new InvalidOperationException();
            if (!Ignore) Items = Items.Where(t => t != expected).ToArray();
            return true;
        }
        internal ToastItem[] Items = [];
        internal Func<Task<IReadOnlyList<ToastItem>>>? Override;
        public Task<ListenerAccess> RequestAsync()
        {
            Requests++;
            return Task.FromResult(Access);
        }
        public ListenerAccess Check()
        {
            Checks++;
            if (RejectAccessCheck) throw new UnauthorizedAccessException();
            return Access;
        }
        public Task<IReadOnlyList<ToastItem>> ReadAsync()
        {
            Reads++;
            return Override?.Invoke() ?? Task.FromResult<IReadOnlyList<ToastItem>>(Items);
        }
    }

    private static async Task CheckSingleToast()
    {
        var folder = Directory.CreateTempSubdirectory("HubSingle-");
        try
        {
            var store = new LayoutStore(Path.Combine(folder.FullName, "layout.db"));
            var a = new ToastItem("app", "test", 11, DateTimeOffset.UtcNow, "first");
            var b = a with { Id = 12, Preview = "second" };
            var reader = new TestReader { Items = [a, b] };
            NotificationCenter StartCenter() => new BoardViewModel(store.Read(), store, DemoCards.All, reader).Notifications;
            var center = StartCenter();
            await center.EnableAsync();
            Require(center.ShowGuide && !center.AllowRemoval, "first use notice");
            int requests = reader.Requests;
            center.DismissGuide();
            var reopened = StartCenter();
            Require(!reopened.ShowGuide && reader.Requests == requests && store.Read().ResumeNotifications == true &&
                !reopened.AllowRemoval, "guide dismissal persists without changing permission or listener");
            await center.ReadOneAsync(a);
            await center.RemoveOneAsync(b);
            Require(center.Rows.Single().Messages.Single().Item == b && center.UnreadCount == 1 &&
                reader.Removes == 0 && reader.Items.Length == 2, "read local and opt in");
            center.AllowRemoval = true;
            center.SetRule(center.Rows.Single(), null);
            await center.RemoveOneAsync(b);
            Require(reader.Removes == 0, "hidden source");
            center.Restore(center.Rows.Single());
            reader.Reject = true;
            await center.RemoveOneAsync(b);
            Require(center.RemovalStatus.Contains("无法") && center.UnreadCount == 1, "failure");
            reader.Reject = false;
            reader.Ignore = true;
            await center.RemoveOneAsync(b);
            Require(center.RemovalStatus.Contains("未确认"), "verify after remove");
            reader.Override = () => Task.FromResult<IReadOnlyList<ToastItem>>([a]);
            await center.RemoveOneAsync(b);
            Require(center.RemovalStatus.Contains("未确认"), "incomplete snapshot cannot confirm removal");
            reader.Override = null;
            await center.TickAsync();
            reader.Ignore = false;
            await center.RemoveOneAsync(b);
            await center.RemoveOneAsync(b);
            Require(reader.Removes == 4 && reader.Items.Single() == a && center.UnreadCount == 0, "only selected, repeat ignored");
            var restarted = StartCenter();
            await restarted.ResumeAsync();
            Require(!restarted.AllowRemoval && restarted.UnreadCount == 1, "restart from system");
            restarted.Selected = restarted.Rows.Single().Messages.Single().Key;
            reader.Items = [a with { Created = a.Created.AddSeconds(1) }];
            restarted.AllowRemoval = true;
            await restarted.RemoveOneAsync(a);
            Require(reader.Removes == 4 && restarted.UnreadCount == 1 && restarted.CurrentMessage is null,
                "reused id never redirects the open detail");
            reader.Items = [];
            await restarted.TickAsync();
            Require(restarted.UnreadCount == 0 && restarted.Rows.Count == 0, "system removal");
            reader.Items = [a];
            await restarted.TickAsync();
            reader.Access = ListenerAccess.Denied;
            await restarted.RemoveOneAsync(a);
            Require(!restarted.Enabled && !restarted.AllowRemoval && reader.Removes == 4, "revocation");
            Console.WriteLine("PASS #39 single removal, read, mute, revoke, stale ID and restart");

            // Windows can revoke access between the preflight and the reader's final check.
            reader.Access = ListenerAccess.Allowed;
            reader.RevokeOnRemove = true;
            var racing = StartCenter();
            await racing.EnableAsync();
            racing.AllowRemoval = true;
            Require(store.Read().ResumeNotifications == true, "opt-in before mid-operation revocation");
            await racing.RemoveOneAsync(a);
            Require(!racing.Enabled && !racing.AllowRemoval && racing.Rows.Count == 0 &&
                reader.Items.Single() == a && reader.Removes == 4 && racing.RemovalStatus.Contains("无法确认"),
                "last-moment revocation stops listening without claiming removal");
            reader.Access = ListenerAccess.Allowed;
            reader.RevokeOnRemove = false;
            var calls = (reader.Requests, reader.Checks, reader.Reads, reader.RemovalAttempts);
            var afterRevocation = StartCenter();
            await afterRevocation.ResumeAsync();
            Require(!afterRevocation.Enabled && store.Read().ResumeNotifications == false &&
                calls == (reader.Requests, reader.Checks, reader.Reads, reader.RemovalAttempts),
                "late access denial must prevent automatic resume even if permission returns");
            await afterRevocation.EnableAsync();
            Require(afterRevocation.Enabled && afterRevocation.UnreadCount == 1 && reader.Removes == 4 &&
                !afterRevocation.AllowRemoval, "explicit restart restores listening without replaying the removal");
            reader.Override = () => throw new UnauthorizedAccessException();
            await afterRevocation.TickAsync();
            Require(!afterRevocation.Enabled && store.Read().ResumeNotifications == false,
                "access denied during polling must also disable automatic resume");
            Console.WriteLine("PASS #39 late access denial, no auto-resume, explicit reconnect and no removal replay");

            reader.Override = null;
            ToastItem Long(string tail) => ToastItem.FromText("app", "test", 21, a.Created, new string('x', 320) + tail);
            var before = Long("before");
            var after = Long("after");
            reader.Items = [before];
            var longToast = StartCenter();
            await longToast.EnableAsync();
            longToast.AllowRemoval = true;
            int removes = reader.Removes;
            reader.Items = [after];
            await longToast.RemoveOneAsync(before);
            Require(reader.Removes == removes && longToast.RemovalStatus.Contains("已变化") &&
                longToast.Rows.Single().Messages.Single().Item == after && longToast.UnreadCount == 1,
                "a changed tail with the same preview must block a stale manual removal");
            reader.Items = [Long("after")];
            await longToast.RemoveOneAsync(after);
            Require(reader.Removes == removes + 1 && reader.Items.Length == 0 && longToast.UnreadCount == 0,
                "a fresh read of identical long text still permits an explicitly selected removal");
            reader.Items = [before];
            await longToast.TickAsync();
            longToast.ChangeReadRemoval(true, () => true);
            reader.Items = [after];
            await longToast.ReadOneAsync(before);
            Require(reader.Removes == removes + 1 && reader.Items.Single() == after &&
                longToast.RemovalStatus.Contains("已变化") && longToast.UnreadCount == 0,
                "a stale read must stay local without removing the edited system notification");
            Console.WriteLine("PASS #116 long toast edits block stale removal, identical text remains actionable");
        }
        finally { SqliteConnection.ClearAllPools(); folder.Delete(true); }
    }

    private static async Task CheckReadRemoval()
    {
        var folder = Directory.CreateTempSubdirectory("HubReadRemoval-");
        try
        {
            var store = new LayoutStore(Path.Combine(folder.FullName, "layout.db"));
            var a = new ToastItem("app", "Test", 1, DateTimeOffset.UtcNow, "first");
            var b = a with { Id = 2, Preview = "second" };
            var c = a with { Id = 3, Preview = "third" };
            var reader = new TestReader { Items = [a, b] };
            NotificationCenter Start() => new BoardViewModel(store.Read(), store, DemoCards.All, reader).Notifications;
            var center = Start();
            await center.EnableAsync();
            center.ChangeReadRemoval(true, () => false);
            Require(!center.RemoveOnRead && store.Read().RemoveOnRead is null, "cancel leaves first-use consent pending");
            await center.ReadOneAsync(a);
            center.ChangeReadRemoval(true, () => true);
            await center.ReadOneAsync(a);
            await center.TickAsync();
            Require(center.RemoveOnRead && !center.AllowRemoval && reader.Removes == 0 &&
                center.Rows.Single().Messages.Single().Item == b, "no removal of historical reads");

            var demo = new BoardViewModel(store.Read(), store, DemoCards.All).Notifications;
            Require(!demo.RemoveOnRead && !demo.CanChangeReadRemoval, "persisted consent cannot enable a demo system action");
            center = Start();
            await center.ResumeAsync();
            Require(center.RemoveOnRead && reader.Removes == 0, "restart restores preference without a removal");
            center.Selected = b.Key;
            await center.ReadOneAsync(b);
            await center.ReadOneAsync(b);
            Require(reader.Removes == 1 && reader.Items.Single() == a && center.UnreadCount == 1 &&
                center.CurrentMessage is { Unread: false } detail && detail.Item == b &&
                center.Rows.Single().Messages.Single().Item == a, "read removes once and keeps the opened detail");
            center.Selected = null;
            center.ChangeReadRemoval(false, () => throw new InvalidOperationException());
            await center.ReadOneAsync(a);
            Require(store.Read().RemoveOnRead == false && reader.Removes == 1 && center.Rows.Count == 0,
                "disable takes effect immediately and retires the last local card");

            center.ChangeReadRemoval(true, () => throw new InvalidOperationException());
            reader.Items = [a, c];
            await center.TickAsync();
            var group = center.Rows.Single();
            center.SetRule(group, TimeSpan.FromHours(1));
            await center.ReadOneAsync(c);
            center.Restore(group);
            center.MarkRead(group);
            await center.ReadOneAsync(c);
            Require(center.UnreadCount == 0 && reader.Removes == 1, "mute, bulk read and viewing an already-read toast stay local");

            // The reader can temporarily omit metadata for a toast that is still in Windows.
            int attempts = reader.RemovalAttempts;
            reader.Override = () => Task.FromResult<IReadOnlyList<ToastItem>>([a]);
            await center.TickAsync();
            Require(center.Rows.Count == 0, "omitted group-read notifications leave the visible list");
            reader.Override = null;
            await center.TickAsync();
            bool stayedRead = center.UnreadCount == 0 && center.Rows.Single().Messages.Single() is { Unread: false };
            await center.ReadOneAsync(c);
            Require(stayedRead && reader.RemovalAttempts == attempts && reader.Items.Contains(c),
                "viewing a group-read notification after a snapshot gap must not request system removal");
            reader.Items = [c with { AppId = "other" }, c with { Created = c.Created.AddSeconds(1) }];
            await center.TickAsync();
            Require(center.UnreadCount == 2 && reader.RemovalAttempts == attempts,
                "group read markers cannot hide another app or a new occurrence of the same ID");

            b = b with { Created = b.Created.AddMinutes(1) };
            var next = b with { Created = b.Created.AddMinutes(1) };
            reader.Items = [a, b];
            await center.TickAsync();
            reader.Items = [a, next];
            await center.ReadOneAsync(b);
            Require(center.RemovalStatus.Contains("已变化") && reader.Removes == 1 &&
                center.Rows.Single().Messages.Single().Item == next, "same ID with a new creation time survives");
            reader.Reject = true;
            await center.ReadOneAsync(next);
            reader.Reject = false;
            reader.Override = () => Task.FromResult<IReadOnlyList<ToastItem>>([a]);
            await center.TickAsync();
            reader.Override = null;
            await center.TickAsync();
            await center.ReadOneAsync(next);
            Require(center.RemovalStatus.Contains("无法") && reader.Removes == 2 && center.Rows.Count == 0,
                "failed removal stays read across a missing snapshot without a delayed retry");
            c = c with { Created = c.Created.AddMinutes(3) };
            reader.Items = [next, c];
            await center.TickAsync();
            reader.Access = ListenerAccess.Denied;
            await center.ReadOneAsync(c);
            Require(!center.Enabled && center.RemovalStatus.Contains("无法确认") && reader.Removes == 2,
                "revocation during read never claims success");
            reader.Access = ListenerAccess.Allowed;
            await center.EnableAsync();
            Require(center.Rows.Count == 0 && reader.Removes == 2, "regrant does not undo local reads or replay removals");
            b = b with { Created = b.Created.AddMinutes(4) };
            reader.Items = [b];
            await center.TickAsync();
            var pending = new TaskCompletionSource<IReadOnlyList<ToastItem>>();
            reader.Override = () => pending.Task;
            var refresh = center.TickAsync();
            Require(!center.CanSelectToast, "do not accept a second system action during a pending refresh");
            center.StopByUser();
            pending.SetResult([b]);
            await refresh;
            await center.ReadOneAsync(b);
            center.ChangeReadRemoval(false, () => throw new InvalidOperationException());
            Require(reader.Removes == 2 && !center.RemoveOnRead, "cannot remove while stopped, opt-out still available");
            Console.WriteLine("PASS #41 read removal opt-in, exact identity, detail, filtering, restart, failures and revocation");
        }
        finally { SqliteConnection.ClearAllPools(); folder.Delete(true); }
    }

    private static async Task CheckFormattedToastIdentity()
    {
        var folder = Directory.CreateTempSubdirectory("HubToastElements-");
        try
        {
            var clock = new TestClock();
            var store = new LayoutStore(Path.Combine(folder.FullName, "layout.db"));
            ToastItem Make(uint id, params string[] parts) => ToastItem.FromElements("app", "Test", id, clock.Now, parts);
            var original = Make(7, "A · B", "C");
            var edited = Make(7, "A", "B · C");
            var reader = new TestReader { Items = [original] };
            var center = new BoardViewModel(store.Read(), store, DemoCards.All, reader, clock).Notifications;
            await center.EnableAsync();
            center.AllowRemoval = true;
            var menu = center.Rows.Single();
            reader.Items = [edited];
            await center.RemoveOneAsync(original);
            center.MarkRead(menu);
            Require(original.Preview == edited.Preview && reader.Removes == 0 && center.UnreadCount == 1 &&
                center.RemovalStatus.Contains("未同步"), "equal formatted text cannot authorize a stale removal or bulk read");
            reader.Items = [Make(7, "A", "B · C")];
            await center.RemoveOneAsync(edited);
            Require(reader.Removes == 1 && reader.Items.Length == 0, "fresh identical elements remain removable");

            var line = Make(8, "one\r\ntwo");
            var space = Make(8, "one two");
            reader.Items = [line];
            await center.TickAsync();
            center.ChangeReadRemoval(true, () => true);
            reader.Items = [space];
            await center.ReadOneAsync(line);
            int attempts = reader.RemovalAttempts;
            await center.TickAsync();
            await center.ReadOneAsync(space);
            Require(line.Preview == space.Preview && reader.Removes == 1 && reader.Items.Single() == space &&
                center.UnreadCount == 0 && reader.RemovalAttempts == attempts && center.RemovalStatus.Contains("未同步"),
                "an edited line break blocks removal while preserving the local read without replay");
            var missing = ToastItem.FromElements("app", "Test", 9, clock.Now, null);
            Require(!missing.MatchesForRemoval(missing) && Make(9).MatchesForRemoval(Make(9)) &&
                !Make(9, " ").MatchesForRemoval(Make(9)), "missing binding, empty binding and whitespace stay distinct");
            Console.WriteLine("PASS #39/#41 original toast elements, line breaks, stale menu, missing binding and no replay");
        }
        finally { SqliteConnection.ClearAllPools(); folder.Delete(true); }
    }

    private static async Task CheckToastMetadata()
    {
        var folder = Directory.CreateTempSubdirectory("HubToastMetadata-");
        try
        {
            var store = new LayoutStore(Path.Combine(folder.FullName, "layout.db"));
            var clock = new TestClock();
            var noText = ToastItem.FromText("app", "Test", 1, clock.Now, "");
            var literal = ToastItem.FromText("app", "Test", 1, clock.Now, noText.Preview);
            var reader = new TestReader { Items = [literal] };
            var center = new BoardViewModel(store.Read(), store, DemoCards.All, reader, clock).Notifications;
            await center.EnableAsync();
            center.AllowRemoval = true;
            reader.Items = [noText];
            await center.RemoveOneAsync(literal);
            Require(reader.Removes == 0 && reader.Items.Length == 1 && center.UnreadCount == 1 &&
                center.RemovalStatus.Contains("未同步"),
                "a placeholder is not equivalent to a real notification with the same literal text");
            await center.RemoveOneAsync(noText);
            Require(reader.Removes == 1 && reader.Items.Length == 0,
                "a fresh selection can remove a successfully parsed textless notification");

            var unavailable = ToastItem.FromText("app", "Test", 2, clock.Now, null);
            reader.Items = [unavailable];
            await center.TickAsync();
            await center.RemoveOneAsync(unavailable);
            Require(reader.Removes == 1 && reader.Items.Single() == unavailable && center.UnreadCount == 1 &&
                center.RemovalStatus.Contains("未同步"),
                "two identical metadata failures cannot establish a safe removal target");
            center.ChangeReadRemoval(true, () => true);
            await center.ReadOneAsync(unavailable);
            Require(reader.Removes == 1 && reader.Items.Single() == unavailable && center.UnreadCount == 0 &&
                center.RemovalStatus.Contains("未同步"), "an unverifiable read still takes effect locally");
            int attempts = reader.RemovalAttempts;
            reader.Items = [ToastItem.FromText("app", "Test", 2, clock.Now, "metadata recovered")];
            await center.TickAsync();
            Require(center.Rows.Count == 0 && reader.RemovalAttempts == attempts,
                "metadata recovery cannot replay the action or undo a local read");
            Console.WriteLine("PASS #39 missing toast metadata, literal placeholder, textless toast and no removal replay");
        }
        finally { SqliteConnection.ClearAllPools(); folder.Delete(true); }
    }

    private static async Task CheckReadRemovalIsolation()
    {
        var folder = Directory.CreateTempSubdirectory("HubReadIsolation-");
        try
        {
            var store = new LayoutStore(Path.Combine(folder.FullName, "layout.db"));
            var clock = new TestClock();
            var first = new ToastItem("source.a", "Same", 42, clock.Now, "Same body");
            var replacement = first with { AppId = "source.b" };
            var sibling = first with { Id = 43 };
            var reader = new TestReader { Items = [first, sibling] };
            NotificationCenter Start() => new BoardViewModel(store.Read(), store, DemoCards.All, reader, clock).Notifications;
            var center = Start();
            await center.EnableAsync();
            center.ChangeReadRemoval(true, () => true);
            center.Selected = first.Key;

            // Only the source changes between the snapshot and the user's read.
            reader.Items = [replacement, sibling];
            await center.ReadOneAsync(first);
            Require(reader.RemovalAttempts == 1 && reader.Removes == 0 && center.RemovalStatus.Contains("已变化") &&
                reader.Items.SequenceEqual([replacement, sibling]) && center.CurrentMessage is null &&
                center.UnreadCount == 2 && center.Rows.SelectMany(row => row.Messages).All(message => message.Unread),
                "an id reused by another app cannot redirect the detail, inherit a read or be removed");
            await center.ReadOneAsync(first);
            Require(reader.RemovalAttempts == 1, "a stale activation never reaches the system again");

            reader.Reject = true;
            await center.ReadOneAsync(replacement);
            reader.Reject = false;
            reader.Items = [replacement with { Preview = "Changed preview" }, sibling];
            await center.TickAsync();
            await center.ReadOneAsync(reader.Items[0]);
            Require(reader.RemovalAttempts == 2 && reader.Removes == 1 && center.RemovalStatus.Contains("无法") &&
                center.UnreadCount == 1 && center.Rows.Single().Messages.Single().Item == sibling,
                "failed removal remains locally read after a preview refresh without replay");

            var pending = new TaskCompletionSource<IReadOnlyList<ToastItem>>();
            reader.Override = () => pending.Task;
            var removal = center.ReadOneAsync(sibling);
            Require(center.Busy && reader.RemovalAttempts == 3 && reader.Items.Single().AppId == replacement.AppId,
                "the selected sibling alone is removed before verification");
            await center.ReadOneAsync(sibling);
            center.StopByUser();
            pending.SetResult(reader.Items);
            await removal;
            Require(!center.Enabled && center.Rows.Count == 0 && !center.RemovalStatus.Contains("已确认") &&
                reader.RemovalAttempts == 3, "double activation and a late response after stop cannot claim success or retry");

            reader.Override = null;
            var restarted = Start();
            await restarted.EnableAsync();
            await restarted.TickAsync();
            Require(restarted.RemoveOnRead && reader.RemovalAttempts == 3 && reader.Items.Length == 1,
                "restart with automatic removal enabled does not retry historical failures");
            Console.WriteLine("PASS #41 cross-app ID reuse, failed preview refresh, late verification and no replay");
            await CheckLateRemovalStatus(store);
        }
        finally { SqliteConnection.ClearAllPools(); folder.Delete(true); }
    }

    private static async Task CheckLateRemovalStatus(LayoutStore store)
    {
        var clock = new TestClock();
        var first = new ToastItem("chat", "Chat", 1, clock.Now, "first");
        var second = first with { Id = 2, Preview = "second" };
        var later = first with { Id = 3, Preview = "later" };
        foreach (string outcome in new[] { "confirmed", "failed", "revoked" })
        {
            var reader = new TestReader { Items = [first, second] };
            var center = new BoardViewModel(store.Read(), store, DemoCards.All, reader, clock).Notifications;
            await center.EnableAsync();
            center.ChangeReadRemoval(true, () => true);
            center.Open = true;
            var pending = new TaskCompletionSource<IReadOnlyList<ToastItem>>();
            reader.Override = () => pending.Task;
            var removal = center.ReadOneAsync(first);
            Require(center.Busy && !center.CanSelectToast && center.CanChangeReadRemoval &&
                reader.Items.Single() == second, "only the first removal is waiting for verification");

            center.ChangeReadRemoval(false, () => throw new InvalidOperationException());
            Require(center.CanSelectToast && !center.RemoveOnRead, "local reads resume immediately after opt-out");
            center.Selected = second.Key;
            await center.ReadOneAsync(second);
            Require(center.CurrentMessage?.Item == second && center.RemovalStatus.Length == 0,
                "the second detail starts without a removal claim");

            reader.Items = [second, later];
            reader.Override = null;
            if (outcome == "revoked") reader.Access = ListenerAccess.Denied;
            if (outcome == "failed") pending.SetException(new InvalidOperationException());
            else pending.SetResult(reader.Items);
            await removal;
            Require(!center.Busy && reader.RemovalAttempts == 1 && reader.Items.Contains(second),
                "a later local read never triggers a second removal");
            if (outcome == "revoked")
                Require(!center.Enabled && center.CurrentMessage is null && center.Rows.Count == 0 &&
                    store.Read().ResumeNotifications == false && center.RemovalStatus.Contains("无法确认"),
                    "a stale UI result must not suppress revocation");
            else
                Require(center.CurrentMessage?.Item == second && center.RemovalStatus.Length == 0 &&
                    center.Rows.Single().Messages.Single().Item == later && center.UnreadCount == 1,
                    $"late {outcome} must refresh the snapshot without labeling the second detail");
        }
        Console.WriteLine("PASS #41 late removal reports cannot overwrite a newer local read, revocation still clears");
    }

    private static async Task CheckPrivacyWrites()
    {
        var folder = Directory.CreateTempSubdirectory("HubPrivacy-");
        string path = Path.Combine(folder.FullName, "layout.db");
        try
        {
            var store = new LayoutStore(path);
            var reader = new TestReader();
            var board = new BoardViewModel(store.Read(), store, DemoCards.All, reader);
            await board.Notifications.EnableAsync();
            board.Notifications.ChangeReadRemoval(true, () => true);
            var handler = new DelayedTodo();
            using var client = new HttpClient(handler);
            var todo = new TodoBoard(board, client, () => (new("p", "example/hub"), "test"));
            await todo.Toggle();
            Require(store.Read().ResumeNotifications == true && store.Read().Todo.Rows.Count == 1, "persist initial data");
            using var other = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
            other.Open();
            using (var writeLock = other.BeginTransaction())
            {
                board.Notifications.StopByUser();
                // Simulate another process briefly holding the first marker while
                // the user makes additional choices before exiting with SQLite busy.
                using var held = File.Open(path + ".edgehub-stop.pending", FileMode.Open, FileAccess.Read, FileShare.None);
                board.Notifications.HidePreviews = true;
                board.Notifications.ChangeReadRemoval(false, () => throw new InvalidOperationException());
                handler.Code = HttpStatusCode.Forbidden;
                await todo.Sync(force: true);
                Require(!board.Notifications.Enabled && !todo.Enabled && todo.Rows.Length == 0 &&
                    board.StorageError.Contains("停止监听") && board.StorageError.Contains("清除待办") &&
                    board.StorageError.Contains("关闭已读移除"), "all pending changes visible");
                board.RetryPendingSave();
                Require(board.StorageError.Contains("重启可能失效") && held.Length == 0 &&
                    folder.EnumerateFiles("*.pending").Count() == 4,
                    "one locked marker must leave the warning and still write every other opt-out");
                writeLock.Rollback();
            }

            // Simulate exiting before the next timer tick, with Windows access still granted.
            var fresh = new LayoutStore(path);
            var restarted = new BoardViewModel(fresh.Read(), fresh, DemoCards.All, reader);
            await restarted.Notifications.ResumeAsync();
            Require(!restarted.Notifications.Enabled && !restarted.Notifications.RemoveOnRead && restarted.Document.Todo.Rows.Count == 0 &&
                restarted.Document.Todo.Cursor == "*" && restarted.Notifications.HidePreviews &&
                fresh.Pending == (PrivacyChange.StopListener | PrivacyChange.ClearTodo | PrivacyChange.DisableReadRemoval |
                    PrivacyChange.HideToastPreviews), "all independent choices survive a locked marker and shutdown");
            restarted.RetryPendingSave();
            var saved = new LayoutStore(path).Read();
            Require(fresh.Pending == PrivacyChange.None && saved.ResumeNotifications == false && saved.RemoveOnRead == false &&
                saved.Todo.Rows.Count == 0 && saved.Todo.Cursor == "*" &&
                !folder.EnumerateFiles("*.pending").Any(), "retry commits privacy changes and removes markers");
            Require(saved.HideToastPreviews, "recovered redaction persisted before marker cleanup");
            restarted.Notifications.HidePreviews = false;
            Console.WriteLine("PASS locked first marker preserves three later privacy choices across restart");
            await restarted.Notifications.EnableAsync();
            Require(fresh.Read().ResumeNotifications == true, "explicit consent can re-enable after recovery");
            Console.WriteLine("PASS locked SQLite stop and purge, restart, recovery and re-enable");

            // Exit after hiding previews while the database is locked, before a save retry.
            const string body = "Synthetic preview #105";
            reader.Items = [new("chat", "Chat", 1, DateTimeOffset.UtcNow, body)];
            await restarted.Notifications.TickAsync();
            static HubCard Card(BoardViewModel model) => model.Sections.SelectMany(s => s.Cards)
                .Single(c => c.Kind == CardKind.Notifications);
            Require(Card(restarted).Summary == body, "previews initially visible");
            using (var writeLock = other.BeginTransaction())
            {
                restarted.Notifications.HidePreviews = true;
                Require(restarted.StorageError.Length > 0 && Card(restarted).Lines.Count == 0,
                    "the card is redacted immediately despite a locked layout");
                writeLock.Rollback();
            }

            var recoveredStore = new LayoutStore(path);
            var recovered = new BoardViewModel(recoveredStore.Read(), recoveredStore, DemoCards.All, reader);
            await recovered.Notifications.ResumeAsync();
            Require(recovered.Notifications.HidePreviews && Card(recovered).Lines.Count == 0 &&
                !Card(recovered).Summary.Contains(body) && recovered.Notifications.Rows.Single().Messages.Single().Value == body,
                "a locked shutdown must not re-expose private text on the next home card");
            Require(folder.EnumerateFiles("*.pending").Single().Length == 0 &&
                restarted.StorageError.Contains("隐藏通知卡片正文"), "the pending choice contains no message data");
            recovered.RetryPendingSave();
            Require(new LayoutStore(path).Read().HideToastPreviews && !folder.EnumerateFiles("*.pending").Any(),
                "save the recovered privacy choice before retiring the marker");
            recovered.Notifications.HidePreviews = false;
            Require(!new LayoutStore(path).Read().HideToastPreviews && Card(recovered).Summary == body &&
                reader.RemovalAttempts == 0, "an explicit later toggle restores previews without system actions");
            Console.WriteLine("PASS #105 locked SQLite preview privacy, restart, marker cleanup and explicit restore");
        }
        finally { folder.Delete(recursive: true); }
    }

    private static void CheckLayoutRecovery()
    {
        var folder = Directory.CreateTempSubdirectory("HubRecovery-");
        string path = Path.Combine(folder.FullName, "layout.db");
        try
        {
            var store = new LayoutStore(path);
            store.Save(store.Read());
            using var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
            db.Open();
            using var replace = db.CreateCommand();
            replace.CommandText = "UPDATE layout SET json=$json";
            using var read = db.CreateCommand();
            read.CommandText = "SELECT json FROM layout";
            foreach (string json in new[] {
                "{", """{"Version":2,"Sections":[{}]}""", """{"Sections":[]}""",
                """{"Sections":null}""", """{"Sections":[null]}""", """{"Sections":[{"Horizontal":null}]}""",
                """{"Sections":[{"Vertical":[null]}]}""", """{"Sections":[{}],"Placement":{"Edge":9}}""",
                """{"Sections":[{}],"Todo":{"Rows":null}}"""
            })
            {
                replace.Parameters.Clear();
                replace.Parameters.AddWithValue("$json", json);
                replace.ExecuteNonQuery();
                var recovery = new LayoutStore(path);
                Require(recovery.ReadForStartup(() => false) is null, "may decline temporary layout");
                var layout = recovery.ReadForStartup(() => true)!;
                var board = new BoardViewModel(layout, recovery, DemoCards.All);
                Require(recovery.Temporary && layout.ResumeNotifications == false && board.Sections.Count == 2 &&
                    !board.Save() && (string)read.ExecuteScalar()! == json, "recover without overwriting invalid layout");
            }
            replace.Parameters["$json"].Value = """{"Sections":[{"Name":"legacy"}]}""";
            replace.ExecuteNonQuery();
            Require(store.ReadForStartup(() => false)?.Sections.Single().Name == "legacy", "old missing fields still work");
            Console.WriteLine("PASS invalid, null and future layout recovery preserves original data");
        }
        finally { folder.Delete(recursive: true); }
    }

    private static async Task CheckNotifications()
    {
        CheckLayoutRecovery();
        await CheckPrivacyWrites();
        await CheckSourceBatches();
        await CheckSingleToast();
        await CheckToastMetadata();
        await CheckFormattedToastIdentity();
        await CheckReadRemoval();
        await CheckReadRemovalIsolation();
        var path = Path.Combine(AppContext.BaseDirectory, $"notify-{Guid.NewGuid():N}.db");
        var store = new LayoutStore(path);
        var clock = new TestClock();
        var reader = new TestReader();
        BoardViewModel Start() => new(store.Read(), store, DemoCards.All, reader, clock);
        static HubCard[] Active(BoardViewModel vm) =>
            vm.Sections.SelectMany(s => s.Cards).Where(c => c.Kind == CardKind.Notifications).ToArray();
        try
        {
            var board = Start();
            var center = board.Notifications;
            await center.TickAsync();
            Require(!center.Enabled && reader.Requests + reader.Checks + reader.Reads == 0 && Active(board).Length == 0,
                "startup does not touch listener");
            reader.Supported = false;
            await center.EnableAsync();
            Require(center.Status.Contains("不支持") && reader.Requests == 0, "unsupported");
            reader.Supported = true;
            foreach (var denied in new[] { ListenerAccess.Denied, ListenerAccess.Unspecified })
            {
                reader.Access = denied;
                await center.EnableAsync();
                await center.TickAsync();
                Require(!center.Enabled && reader.Reads == 0 &&
                    center.Status.Contains(denied == ListenerAccess.Denied ? "拒绝" : "尚未授权"), "denied or prompt closed");
            }

            reader.Access = ListenerAccess.Allowed;
            await center.EnableAsync();
            Require(center.Enabled && center.Status.Contains("暂无通知"), "allowed empty list");
            var first = new ToastItem("example.chat", "同名应用", 1, clock.Now, "SYNTHETIC_PRIVATE_SENTINEL");
            var second = first with { Id = 2, Preview = "another" };
            var other = first with { AppId = "example.calendar" };
            reader.Items = [first, first, second, other, other with { AppId = "" }];
            await center.TickAsync();
            await center.TickAsync();
            Require(center.Rows.Count == 2 && center.Badge == "通知 3" && Active(board).All(t => !t.IsDemo),
                "dedup across snapshots, ID scoped per AUMID, no name guessing");
            var chat = center.Rows.Single(r => r.Messages.Count == 2);
            var calendar = center.Rows.Single(r => r.Messages.Count == 1);
            Require(center.UnreadCount == 3 && Active(board).Single(t => t.Id == chat.Key).UnreadCount == 2,
                "toolbar and card counters exclude duplicate notifications");
            center.MarkRead(chat);
            Require(center.Badge == "通知 1" && center.UnreadCount == 1 &&
                Active(board).Single(t => t.Id == chat.Key).UnreadCount == 0, "local read clears the card counter");
            reader.Items = [first with { Created = clock.Now.AddSeconds(3) }, second, other];
            await center.TickAsync();
            Require(center.Badge == "通知 2", "reused ID with a new creation time counts again");
            var card = Active(board).Single(t => t.Id == chat.Key);
            board.MoveCard(board.Sections[0], board.Sections[1], card, 1);
            center.SetRule(chat, TimeSpan.FromHours(1));
            Require(Active(board).Single().Id == calendar.Key && center.UnreadCount == 1 && reader.Removes == 0 &&
                center.Rows.Single(r => r.Key == chat.Key).Status.Contains("仅 Hub"), "mute only A, leave B and Windows alone");
            center.SetRule(calendar, null);
            Require(Active(board).Length == 0 && center.Badge == "通知" && center.Rows.All(r => r.Messages.Count == 0),
                "filters suppress cards and badges");
            var work = board.Sections[0];
            board.MoveCard(work, work, work.Cards.First(), 2);
            Require(work.Cards.Select(c => c.Id).SequenceEqual(["github", "tasks"]), "hidden slots do not offset drops");
            center.Stop();
            Require(!Encoding.UTF8.GetString(File.ReadAllBytes(path)).Contains("SYNTHETIC_PRIVATE_SENTINEL"),
                "notification content absent from SQLite");
            clock.Now = clock.Now.AddMinutes(59);
            board = Start();
            center = board.Notifications;
            Require(!center.Enabled && center.Rows.Count == 2, "SQLite restores rules but never opts in");
            await center.EnableAsync();
            Require(Active(board).Length == 0, "mute survives restart");
            clock.Now = clock.Now.AddMinutes(1);
            await center.TickAsync();
            Require(Active(board).Single().Id == chat.Key && board.Sections[1].Cards[1].Id == chat.Key &&
                center.Badge == "通知 2" && store.Read().NotificationRules.Count == 1, "expiry and saved position, permanent off");
            center.Restore(calendar);
            Require(Active(board).Length == 2 && store.Read().NotificationRules.Count == 0, "restore");
            center.SetRule(chat, TimeSpan.FromHours(1));
            center.Stop();
            clock.Now = clock.Now.AddHours(2);
            board = Start();
            center = board.Notifications;
            await center.ResumeAsync();
            Require(Active(board).Length == 2 && store.Read().NotificationRules.Count == 0 && reader.Removes == 0,
                "local mute expires while closed without modifying Windows");
            reader.Items = [];
            await center.TickAsync();
            Require(Active(board).Length == 0 && center.Status.Contains("暂无通知"), "removed from system snapshot");
            reader.Items = [first];
            await center.TickAsync();
            reader.Access = ListenerAccess.Denied;
            int reads = reader.Reads;
            await center.TickAsync();
            Require(!center.Enabled && reader.Reads == reads && Active(board).Length == 0 && center.Status.Contains("撤销"),
                "revocation before read");
            reader.Access = ListenerAccess.Allowed;
            reader.Override = () => {
                reader.Access = ListenerAccess.Denied;
                return Task.FromResult<IReadOnlyList<ToastItem>>([first]);
            };
            await center.EnableAsync();
            Require(!center.Enabled && center.Rows.Count == 0 && center.Status.Contains("撤销"), "revocation during read");
            reader.Access = ListenerAccess.Allowed;
            reader.Override = () => throw new InvalidOperationException(first.Preview);
            await center.EnableAsync();
            Require(!center.Enabled && !center.Status.Contains(first.Preview), "sanitized failure");
            var pending = new TaskCompletionSource<IReadOnlyList<ToastItem>>();
            reader.Override = () => pending.Task;
            var refresh = center.EnableAsync();
            center.Stop();
            pending.SetResult([first]);
            await refresh;
            Require(!center.Enabled && center.Rows.Count == 0, "late result after stop discarded");

            reader.Override = null;
            reader.Items = [first];
            string marker = "";
            string Send(string value) { marker = value; return "test.hub"; }
            center.SendProbe(Send);
            Require(marker == "", "probe requires enabled listener");
            await center.EnableAsync();
            center.SendProbe(_ => throw new UnauthorizedAccessException());
            Require(center.Enabled && center.CanProbe && center.ProbeStatus.Contains("无法发送") &&
                center.UnreadCount == 1 && store.Read().ResumeNotifications == true,
                "a blocked sender does not revoke listener access");
            reader.RejectAccessCheck = true;
            center.SendProbe(Send);
            Require(marker == "" && !center.Enabled && !center.CanProbe && center.UnreadCount == 0 &&
                center.Rows.Count == 0 && Active(board).Length == 0 && store.Read().ResumeNotifications == false,
                "access denied during probe preflight must clear notifications and prevent automatic resume");
            reader.RejectAccessCheck = false;
            int beforeProbeRestart = reader.Checks;
            await Start().Notifications.ResumeAsync();
            Require(reader.Checks == beforeProbeRestart, "restored permission needs an explicit reconnect after probe denial");
            await center.EnableAsync();
            center.SendProbe(Send);
            Require(marker.Length > 0 && !center.CanProbe, "manual test started");
            var echo = first with { Preview = "Hub 通知自检 · " + marker };
            reader.Items = [echo];
            await center.TickAsync();
            Require(!center.CanProbe && !center.ProbeStatus.Contains("已从通知中心读回"),
                "a different app echoing the test marker must not count as a Hub probe");
            reader.Items = [echo with { AppId = "test.hub" }];
            await center.TickAsync();
            Require(center.CanProbe && center.ProbeStatus.Contains("已从通知中心读回"), "test round trip");
            center.SendProbe(Send);
            clock.Now = clock.Now.AddSeconds(26);
            await center.TickAsync();
            Require(center.CanProbe && center.ProbeStatus.Contains("未收到"), "timeout on identical snapshot");
            center.Stop();
            Require(!center.CanProbe && center.ProbeStatus == "", "clear probe on stop");
            Console.WriteLine("PASS #12 probe sender identity, listener revocation, blocked sender and timeout");

            var before = reader.Requests;
            var restart = Start().Notifications;
            await restart.ResumeAsync();
            Require(restart.Enabled && reader.Requests == before && store.Read().ResumeNotifications == true,
                "resume with Windows grant without requesting permission");
            restart.StopByUser();
            var checks = reader.Checks;
            restart = Start().Notifications;
            await restart.ResumeAsync();
            Require(!restart.Enabled && reader.Checks == checks && store.Read().ResumeNotifications == false,
                "manual stop survives restart");
            await restart.EnableAsync();
            restart.Stop();
            reader.Access = ListenerAccess.Denied;
            before = reader.Requests;
            reads = reader.Reads;
            restart = Start().Notifications;
            await restart.ResumeAsync();
            Require(!restart.Enabled && reader.Requests == before && reader.Reads == reads &&
                store.Read().ResumeNotifications == false, "revoked while closed, no prompt or read");
            var legacy = store.Read();
            legacy.ResumeNotifications = null;
            store.Save(legacy);
            reader.Access = ListenerAccess.Unspecified;
            await Start().Notifications.ResumeAsync();
            Require(reader.Requests == before && reader.Reads == reads, "fresh install never requests at startup");
            reader.Access = ListenerAccess.Allowed;
            restart = Start().Notifications;
            await restart.ResumeAsync();
            Require(restart.Enabled && reader.Requests == before && reader.Reads == reads + 1,
                "legacy profile resumes with existing grant");
            Console.WriteLine("PASS notification startup migration, opt-out, re-enable and revocation");

            var demo = new BoardViewModel(store.Read(), store, DemoCards.All, null, clock);
            await demo.Notifications.ResumeAsync();
            await demo.Notifications.EnableAsync();
            Require(!demo.Notifications.Enabled && Active(demo).Length == 2 && Active(demo).All(c => c.IsDemo),
                "portable demo cannot request access");
            Console.WriteLine("PASS synthetic Toast access, classification, deduplication, unread, revocation, expiry, restart and privacy");
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }
}
