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
        internal int Requests, Reads, Checks, Removes;
        internal bool Reject, Ignore;
        public bool TryRemove(ToastItem expected)
        {
            if (!Items.Contains(expected)) return false;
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
            center.ReadOne(a);
            await center.RemoveOneAsync(b);
            Require(center.UnreadCount == 1 && reader.Removes == 0 && reader.Items.Length == 2, "read local and opt in");
            center.AllowRemoval = true;
            center.SetRule(center.Rows.Single(), null);
            await center.RemoveOneAsync(a);
            Require(reader.Removes == 0, "hidden source");
            center.Restore(center.Rows.Single());
            reader.Reject = true;
            await center.RemoveOneAsync(b);
            Require(center.RemovalStatus.Contains("无法") && center.UnreadCount == 1, "failure");
            reader.Reject = false;
            reader.Ignore = true;
            await center.RemoveOneAsync(b);
            Require(center.RemovalStatus.Contains("未确认"), "verify after remove");
            reader.Ignore = false;
            await center.RemoveOneAsync(b);
            await center.RemoveOneAsync(b);
            Require(reader.Removes == 3 && reader.Items.Single() == a && center.UnreadCount == 0, "only selected, repeat ignored");
            var restarted = StartCenter();
            await restarted.ResumeAsync();
            Require(!restarted.AllowRemoval && restarted.UnreadCount == 1, "restart from system");
            restarted.Selected = restarted.Rows.Single().Messages.Single().Key;
            reader.Items = [a with { Created = a.Created.AddSeconds(1) }];
            restarted.AllowRemoval = true;
            await restarted.RemoveOneAsync(a);
            Require(reader.Removes == 3 && restarted.UnreadCount == 1 && restarted.CurrentMessage is null,
                "reused id never redirects the open detail");
            reader.Items = [];
            await restarted.TickAsync();
            Require(restarted.UnreadCount == 0 && restarted.Rows.Count == 0, "system removal");
            reader.Items = [a];
            await restarted.TickAsync();
            reader.Access = ListenerAccess.Denied;
            await restarted.RemoveOneAsync(a);
            Require(!restarted.Enabled && !restarted.AllowRemoval && reader.Removes == 3, "revocation");
            Console.WriteLine("PASS #39 single removal, read, mute, revoke, stale ID and restart");
        }
        finally { SqliteConnection.ClearAllPools(); folder.Delete(true); }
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
                handler.Code = HttpStatusCode.Forbidden;
                await todo.Sync(force: true);
                Require(!board.Notifications.Enabled && !todo.Enabled && todo.Rows.Length == 0 &&
                    board.StorageError.Contains("停止监听") && board.StorageError.Contains("清除待办"), "both pending changes visible");
                board.RetryPendingSave();
                Require(board.StorageError.Length > 0, "locked retry keeps warning");
                writeLock.Rollback();
            }

            // Simulate exiting before the next timer tick, with Windows access still granted.
            var fresh = new LayoutStore(path);
            var restarted = new BoardViewModel(fresh.Read(), fresh, DemoCards.All, reader);
            await restarted.Notifications.ResumeAsync();
            Require(!restarted.Notifications.Enabled && restarted.Document.Todo.Rows.Count == 0 &&
                restarted.Document.Todo.Cursor == "*" && fresh.Pending != PrivacyChange.None, "privacy survives locked shutdown");
            restarted.RetryPendingSave();
            var saved = new LayoutStore(path).Read();
            Require(fresh.Pending == PrivacyChange.None && saved.ResumeNotifications == false &&
                saved.Todo.Rows.Count == 0 && saved.Todo.Cursor == "*" &&
                !folder.EnumerateFiles("*.pending").Any(), "retry commits privacy changes and removes markers");
            await restarted.Notifications.EnableAsync();
            Require(fresh.Read().ResumeNotifications == true, "explicit consent can re-enable after recovery");
            Console.WriteLine("PASS locked SQLite stop and purge, restart, recovery and re-enable");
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
        await CheckSingleToast();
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
            reader.Items = [];
            string marker = "";
            center.SendProbe(value => marker = value);
            Require(marker == "", "probe requires enabled listener");
            await center.EnableAsync();
            center.SendProbe(value => marker = value);
            Require(marker.Length > 0 && !center.CanProbe, "manual test started");
            reader.Items = [first with { Preview = marker }];
            await center.TickAsync();
            Require(center.CanProbe && center.ProbeStatus.Contains("已从通知中心读回"), "test round trip");
            center.SendProbe(_ => { });
            clock.Now = clock.Now.AddSeconds(26);
            await center.TickAsync();
            Require(center.CanProbe && center.ProbeStatus.Contains("未收到"), "timeout on identical snapshot");
            center.Stop();
            Require(!center.CanProbe && center.ProbeStatus == "", "clear probe on stop");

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
