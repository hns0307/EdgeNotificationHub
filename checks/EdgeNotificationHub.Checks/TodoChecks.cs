using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using EdgeNotificationHub;

internal static partial class Program
{
    private sealed class TodoFixture : HttpMessageHandler
    {
        internal int Reads, Writes;
        internal HttpStatusCode? NextFailure;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Require(request.RequestUri!.AbsoluteUri == "https://api.todoist.com/api/v1/sync" &&
                request.Headers.Authorization?.Parameter == "synthetic", "Todoist fixture validates destination and synthetic auth");
            if (NextFailure is { } failure)
            {
                NextFailure = null;
                return new(failure);
            }
            var form = (await request.Content!.ReadAsStringAsync(ct)).Split('&').Select(term => term.Split('=', 2))
                .ToDictionary(pair => WebUtility.UrlDecode(pair[0]), pair => WebUtility.UrlDecode(pair[1]));
            string body;
            if (form.TryGetValue("commands", out var mutation))
            {
                using var document = JsonDocument.Parse(mutation);
                var command = document.RootElement[0];
                var args = command.GetProperty("args");
                if (++Writes == 1)
                    Require(command.GetProperty("type").GetString() == "item_add" &&
                        args.GetProperty("project_id").GetString() == "p" &&
                        args.GetProperty("description").GetString() == "https://github.com/example/hub/issues/8",
                        "new Todoist task uses configured project and canonical Issue reference");
                else
                    Require(command.GetProperty("type").GetString() == "item_close" &&
                        args.GetProperty("id").GetString() == "a", "complete uses stable task ID");
                body = JsonSerializer.Serialize(new { sync_status = new Dictionary<string, string>
                    { [command.GetProperty("uuid").GetString()!] = "ok" } });
            }
            else
            {
                Require(form["resource_types"] == "[\"items\"]" && form["sync_token"] == (Reads == 0 ? "*" : "s" + Reads),
                    "request only task resource and use incremental cursor");
                body = ++Reads switch
                {
                    1 => """{"full_sync":true,"sync_token":"s1","items":[{"id":"a","project_id":"p","content":"first"},{"id":"b","project_id":"foreign","content":"never-cache"}]}""",
                    2 => """{"full_sync":false,"sync_token":"s2","items":[{"id":"a","project_id":"p","content":"updated by Codex","due":{"date":"2026-12-27"}}]}""",
                    3 => """{"full_sync":false,"sync_token":"s3","items":[]}""",
                    4 => """{"full_sync":false,"sync_token":"s4","items":[{"id":"c","project_id":"p","content":"linked","description":"https://github.com/example/hub/issues/8"}]}""",
                    5 => """{"full_sync":false,"sync_token":"s5","items":[]}""",
                    6 => """{"full_sync":false,"sync_token":"s6","items":[{"id":"a","checked":true}]}""",
                    7 => """{"full_sync":false,"sync_token":"s7","items":[{"id":"c","is_deleted":true}]}""",
                    8 => """{"full_sync":false,"sync_token":"s8","items":[{"id":"d","project_id":"p","content":"restored","description":"[Issue #8](https://github.com/example/hub/issues/8)"}]}""",
                    9 => """{"full_sync":false,"sync_token":"s9","items":[]}""",
                    _ => """{"full_sync":false,"sync_token":"","items":[]}"""
                };
            }
            return new(HttpStatusCode.OK) { Content = new StringContent(body) };
        }
    }

    private sealed class DelayedTodo : HttpMessageHandler
    {
        internal int Reads, Writes;
        internal string? Cursor;
        internal JsonElement Sent;
        internal object CommandStatus = "ok";
        internal bool LoseReply, IncompleteSnapshot, DelayedIssue;
        internal string? ReadPayload;
        internal (Guid Uuid, Guid TempId) LastAdd;
        internal Action? AddReceived;
        internal Func<object[]>? ReadItems;
        internal string? LastCommand;
        internal TaskCompletionSource? ReadGate, WriteGate;
        internal readonly TaskCompletionSource Writing = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal HttpStatusCode Code = HttpStatusCode.OK;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var form = (await request.Content!.ReadAsStringAsync(ct)).Split('&').Select(term => term.Split('=', 2))
                .ToDictionary(pair => WebUtility.UrlDecode(pair[0]), pair => WebUtility.UrlDecode(pair[1]));
            string body;
            if (form.TryGetValue("commands", out var commands))
            {
                Writes++;
                using var json = JsonDocument.Parse(commands);
                var command = json.RootElement[0];
                Sent = command.GetProperty("args").Clone();
                LastCommand = command.GetProperty("type").GetString();
                if (LastCommand == "item_add")
                {
                    LastAdd = (command.GetProperty("uuid").GetGuid(), command.GetProperty("temp_id").GetGuid());
                    AddReceived?.Invoke();
                }
                Writing.TrySetResult();
                if (WriteGate != null) await WriteGate.Task;
                if (LoseReply) throw new HttpRequestException("connection lost after command");
                body = JsonSerializer.Serialize(new { sync_status = new Dictionary<string, object>
                    { [command.GetProperty("uuid").GetString()!] = CommandStatus } });
            }
            else
            {
                var id = (++Reads).ToString();
                Cursor = form["sync_token"];
                if (ReadGate != null) await ReadGate.Task; // Simulate cancellation observed late.
                if (ReadItems != null)
                    body = JsonSerializer.Serialize(new { full_sync = Cursor == "*", sync_token = id, items = ReadItems() });
                else if (IncompleteSnapshot) body = """{"full_sync":true,"sync_token":"broken"}""";
                else if (DelayedIssue && Cursor == "snapshot")
                    body = """{"full_sync":false,"sync_token":"fresh","items":[{"id":"t","project_id":"p","content":"linked","description":"https://github.com/example/hub/issues/8"}]}""";
                else if (ReadPayload is not null) body = ReadPayload;
                else body = JsonSerializer.Serialize(new { full_sync = true, sync_token = DelayedIssue ? "snapshot" : id,
                    items = new[] { new { id, project_id = "p", content = "task" } } });
            }
            return new(Code) { Content = new StringContent(body) };
        }
    }

    private static async Task CheckCommandReceipts(LayoutStore store)
    {
        var handler = new DelayedTodo();
        using var client = new HttpClient(handler);
        TodoBoard Start() => new(new BoardViewModel(store.Read(), store, DemoCards.All), client,
            () => (new TodoTarget("p", "example/hub"), "receipt-test"));
        const string draft = "verify uncertain receipt";
        var vm = Start();
        await vm.Toggle();
        vm.Title = draft;
        (Guid Uuid, Guid TempId)? first = null;
        foreach (var receipt in new object[] { new { }, new { http_code = "400" }, new { http_code = 503 }, new { http_code = 429 } })
        {
            handler.CommandStatus = receipt;
            await vm.Sync(force: true, add: true);
            first ??= handler.LastAdd;
            Require(vm.Status.Contains("不确定") && vm.Title == draft && handler.LastAdd == first.Value &&
                store.Read().Todo.PendingAdds.Count == 1, "uncertain command receipts must retain retry IDs and draft");
        }
        vm.Stop();
        vm = Start();
        await vm.Toggle();
        Require(handler.Writes == 4, "no automatic replay after an uncertain command receipt");
        vm.Title = draft;
        handler.CommandStatus = new { http_code = 400, error = "invalid input" };
        await vm.Sync(force: true, add: true);
        Require(handler.LastAdd == first && vm.Status.Contains("拒绝") && vm.Title == draft &&
            store.Read().Todo.PendingAdds.Count == 0, "explicit rejection retires the original command IDs after restart");
        handler.CommandStatus = "ok";
        await vm.Sync(force: true, add: true);
        Require(handler.Writes == 6 && handler.LastAdd != first && vm.Title == "", "confirmed new action gets fresh IDs");
        vm.Stop();
        Console.WriteLine("PASS #10 uncertain command receipts, manual retry, restart and terminal rejection");
    }

    private static async Task CheckIssuePermalinks(LayoutStore store)
    {
        var target = new TodoTarget("p", "example/hub");
        const string token = "fixture-scope";
        var pending = new PendingTodoAdd(Guid.NewGuid(), Guid.NewGuid(), DateTimeOffset.UtcNow);
        var doc = store.Read();
        doc.Todo = new TodoCache { Scope = target.CacheScope(token), Cursor = "old",
            Rows = new() { ["t"] = new("t", "existing", "", "") },
            PendingAdds = new() { ["opaque"] = pending } };
        store.Save(doc);
        var handler = new DelayedTodo { Code = HttpStatusCode.ServiceUnavailable };
        using var client = new HttpClient(handler);
        TodoBoard Start() => new(new BoardViewModel(store.Read(), store, DemoCards.All), client, () => (target, token));
        var vm = Start();
        await vm.Toggle();
        Require(handler.Cursor == "*" && store.Read().Todo.Cursor == "old" && vm.Rows.Length == 1 &&
            !store.Read().Todo.PermalinksIndexed, "offline migration retains cached rows and cursor");
        handler.Code = HttpStatusCode.OK;
        string description = "[see comment](https://github.com/Example/Hub/issues/8#issuecomment-123)";
        handler.ReadItems = () => [new { id = "t", project_id = "p", content = "existing", description }];
        vm.Title = "do not send";
        vm.Issue = "8";
        await vm.Sync(force: true, add: true);
        var cached = store.Read().Todo;
        Require(handler.Writes == 0 && cached.PermalinksIndexed && cached.PendingAdds["opaque"] == pending &&
            vm.Rows.Single().Issue == "example/hub#8" && vm.Status.Contains("不重复") && vm.Title == "do not send",
            "migration catches a comment permalink before add without losing pending command IDs");
        vm.Stop();
        vm = Start();
        handler.ReadItems = () => [];
        await vm.Toggle();
        Require(handler.Cursor == cached.Cursor && vm.Rows.Single().Issue == "example/hub#8",
            "restart returns to incremental reads after reindex");
        description = "Notes\nhttps://github.com/example/hub/issues/008/?ref=task#issue-9";
        handler.ReadItems = () => [new { id = "t", project_id = "p", content = "existing", description }];
        vm.Title = "second attempt";
        vm.Issue = "8";
        await vm.Sync(force: true, add: true);
        Require(handler.Writes == 0 && vm.Status.Contains("不重复"), "query and fragment identify the same Issue");
        foreach (string notIssue in new[] { "https://github.com/example/other/issues/8",
            "https://github.com.example.invalid/example/hub/issues/8", "https://github.com/example/hub/pull/8",
            target.IssuePrefix + "8/files", target.IssuePrefix + "8 trailing", target.IssuePrefix + "0",
            "[https://github.com/example/hub/issues/8](https://example.invalid/)" })
            Require(target.FindIssue(notIssue) == "", "avoid a false project link");
        Require(!JsonSerializer.Serialize(store.Read().Todo).Contains("issuecomment-"), "no source descriptions stored");
        vm.Stop();
        Console.WriteLine("PASS #10 issue permalink dedup, offline reindex, pending IDs, restart and repository isolation");
    }

    private static async Task CheckTodoRetries(LayoutStore store)
    {
        var handler = new DelayedTodo { LoseReply = true };
        using var client = new HttpClient(handler);
        TodoBoard Start() => new(new BoardViewModel(store.Read(), store, DemoCards.All), client,
            () => (new TodoTarget("p", "example/hub"), "retry-token"));
        var vm = Start();
        await vm.Toggle();
        vm.Title = "synthetic unsaved draft";
        await vm.Sync(force: true, add: true);
        var first = handler.LastAdd;
        var cached = store.Read().Todo;
        string payload = JsonSerializer.Serialize(cached);
        Require(vm.Status.Contains("不确定") && cached.PendingAdds.Count == 1 &&
            !payload.Contains(vm.Title) && !payload.Contains("retry-token"), "lost reply retains only opaque retry metadata");
        var expiry = cached.PendingAdds.Single().Value.Created.AddDays(14);
        using var delta = JsonDocument.Parse("""{"full_sync":false,"sync_token":"next","items":[]}""");
        Require(cached.Merge(delta.RootElement, new("p", "example/hub"), expiry).PendingAdds.Count == 0,
            "expired command IDs are retired on the next successful sync");
        vm.Stop();
        vm = Start();
        handler.LoseReply = false;
        await vm.Toggle();
        await vm.Sync(force: true);
        Require(handler.Writes == 1, "restart and refresh never replay an uncertain write");
        vm.Title = "synthetic unsaved draft";
        await vm.Sync(force: true, add: true);
        Require(handler.Writes == 2 && handler.LastAdd == first && store.Read().Todo.PendingAdds.Count == 0,
            "manual retry reuses both Todoist IDs across restart until acknowledged");
        vm.Title = "synthetic unsaved draft";
        await vm.Sync(force: true, add: true);
        Require(handler.LastAdd != first, "new action after acknowledgement receives fresh IDs");
        handler.IncompleteSnapshot = true;
        cached = store.Read().Todo;
        vm.Title = "skip write";
        await vm.Sync(force: true, add: true);
        Require(handler.Writes == 3 && store.Read().Todo.Cursor == cached.Cursor && vm.Rows.Single().Id == cached.Rows.Keys.Single(),
            "incomplete full sync cannot wipe a good cache or authorize a write");
        handler.IncompleteSnapshot = false;
        handler.DelayedIssue = true;
        vm.Issue = "8";
        await vm.Sync(force: true, add: true);
        Require(handler.Writes == 3 && vm.Status.Contains("不重复") && store.Read().Todo.Cursor == "fresh",
            "incremental catch-up after a delayed full snapshot prevents duplicate Issue tasks");

        handler.DelayedIssue = false;
        cached = store.Read().Todo;
        foreach (var malformed in new[]
        {
            """{"id":"t","project_id":"p","content":"linked","checked":true,"is_completed":false}""",
            """{"id":"t","project_id":"p","content":"linked","checked":"unknown"}""",
            """{"id":"t","project_id":"p","content":"linked","is_deleted":{}}""",
            """{"id":"t","project_id":"p","content":"linked","description":"https://github.com/example/hub/issues/8"},{"id":"t","is_deleted":true}""",
            """{"id":"123","is_deleted":true},{"id":"t","checked":true}""",
            """{"id":"t","content":"incomplete"}""",
            """{"id":"t","project_id":null,"content":"incomplete"}""",
            """{"id":"t","project_id":"  ","content":"incomplete"}""",
            """{"id":"t","project_id":{},"content":"incomplete"}""",
            """{"id":"t","project_id":"p"}""",
            """{"id":"t","project_id":"p","content":null}""",
            """{"id":"t","project_id":"p","content":"  "}""",
            """{"id":"t","project_id":"p","content":{}}""",
            """{"id":"t","project_id":"p","content":"linked","description":[]}""",
            """{"id":" ","project_id":"p","content":"invalid id"}""",
            """{"id":{},"project_id":"p","content":"invalid id"}""",
            """{"id":false,"is_deleted":true}""",
            """{"id":"t","project_id":1.5,"content":"not a move"}"""
        })
        {
            handler.ReadPayload = """{"full_sync":false,"sync_token":"bad","items":[{"id":123,"project_id":"p","content":"partial"},""" + malformed + "]}";
            await vm.Sync(force: true, add: true);
            var retained = store.Read().Todo;
            Require(handler.Writes == 3 && retained.Cursor == "fresh" && retained.Updated == cached.Updated &&
                retained.Rows.Count == cached.Rows.Count && vm.Rows.Length == cached.Rows.Count &&
                vm.Rows.All(row => cached.Rows[row.Id] == row && retained.Rows[row.Id] == row) &&
                vm.Title == "skip write" && vm.Issue == "8" && vm.Status.Contains("本地缓存"),
                $"malformed delta must not commit partial rows, advance the cursor or allow a duplicate add: {malformed}");
        }
        handler.ReadPayload = """{"full_sync":false,"sync_token":"unsafe","items":[{"id":"t","checked":true},{"id":"t","project_id":"p","content":"linked","description":"https://github.com/example/hub/issues/8"}]}""";
        await vm.Sync(force: true, complete: cached.Rows["t"]);
        Require(handler.Writes == 3 && store.Read().Todo.Cursor == "fresh" && vm.Status.Contains("本地缓存"),
            "a contradictory task cannot authorize completing the last version either");
        vm.Stop();
        vm = Start();
        handler.ReadPayload = """{"full_sync":false,"sync_token":"recovered","items":[]}""";
        await vm.Toggle();
        Require(handler.Cursor == "fresh" && vm.Rows.Single(row => row.Id == "t").Issue == "example/hub#8",
            "restart resumes from the last valid delta with the linked task intact");
        vm.Title = "skip write";
        vm.Issue = "8";
        await vm.Sync(force: true, add: true);
        Require(handler.Writes == 3 && vm.Status.Contains("不重复"), "recovered task still blocks duplicate adds");
        handler.ReadPayload = """{"full_sync":false,"sync_token":"moved","items":[{"id":"t","project_id":"other"}]}""";
        await vm.Sync(force: true);
        Require(handler.Writes == 3 && vm.Rows.Length == cached.Rows.Count - 1 &&
            vm.Rows.All(row => row.Id != "t" && row == cached.Rows[row.Id]) && store.Read().Todo.Cursor == "moved",
            "an explicit move to another project still removes the task");
        handler.ReadPayload = """{"full_sync":false,"sync_token":"numeric","items":[{"id":123,"project_id":"p","content":"valid"}]}""";
        await vm.Sync(force: true);
        Require(vm.Rows.Single(row => row.Id == "123").Name == "valid", "keep supporting numeric task IDs");
        handler.ReadPayload = """{"full_sync":false,"sync_token":"deleted","items":[{"id":123,"is_deleted":true}]}""";
        await vm.Sync(force: true);
        Require(vm.Rows.All(row => row.Id != "123") && store.Read().Todo.Cursor == "deleted",
            "a minimal tombstone still removes the numeric task");
        Console.WriteLine("PASS #10 duplicate IDs, conflicting flags and malformed deltas preserve linked tasks and cursor, valid moves and deletions recover");
        vm.Stop();
    }

    private static async Task CheckTodoSessions(LayoutStore store)
    {
        var target = new TodoTarget("p", "example/hub");
        var token = "synthetic-one";
        var handler = new DelayedTodo();
        using var client = new HttpClient(handler);
        TodoBoard Start() => new(new BoardViewModel(store.Read(), store, DemoCards.All), client, () => (target, token));
        var vm = Start();
        await vm.Toggle();
        Require(vm.Destination.Contains("example/hub"), "display pinned destination");
        handler.ReadGate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        handler.WriteGate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        vm.Title = "first"; vm.Issue = "11";
        var add = vm.Sync(force: true, add: true);
        vm.Title = "second"; vm.Issue = "22";
        handler.ReadGate.SetResult();
        await handler.Writing.Task.WaitAsync(TimeSpan.FromSeconds(5));
        vm.Title = "third"; vm.Issue = "33";
        handler.WriteGate.SetResult();
        await add;
        Require(handler.Sent.GetProperty("content").GetString() == "first" &&
            handler.Sent.GetProperty("description").GetString()!.EndsWith("/11") &&
            vm.Title == "third" && vm.Issue == "33", "capture submitted draft and preserve later edits");

        handler.ReadGate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        add = vm.Sync(force: true, add: true);
        target = new("q", "example/other");
        handler.ReadGate.SetResult();
        await add;
        Require(!vm.Enabled && handler.Writes == 1 && vm.Title == "third", "mapping changed during preflight");
        target = new("p", "example/hub");
        await vm.Toggle();
        target = new("q", "example/other");
        await vm.Sync(force: true, complete: vm.Rows.Single());
        Require(!vm.Enabled && handler.Writes == 1, "block completion after project change");
        target = new("p", "example/hub");
        await vm.Toggle();
        target = new("p", "example/other");
        await vm.Sync(force: true, add: true);
        Require(!vm.Enabled && handler.Writes == 1, "block add after repository change");

        target = new("p", "example/hub");
        handler.Code = HttpStatusCode.ServiceUnavailable;
        token = "synthetic-two";
        vm = Start();
        await vm.Toggle();
        Require(handler.Cursor == "*" && vm.Rows.Length == 0, "different credentials cannot reuse old tasks or cursor offline");
        vm.Stop();
        token = "synthetic-one";
        await vm.Toggle();
        Require(handler.Cursor != "*" && vm.Rows.Length == 1, "matching credential can resume offline");
        vm.Stop();

        handler.Code = HttpStatusCode.OK;
        foreach (bool finishOldFirst in new[] { true, false })
        {
            var oldGate = handler.ReadGate = new(TaskCreationOptions.RunContinuationsAsynchronously);
            var oldRead = vm.Toggle();
            vm.Stop();
            var nextGate = handler.ReadGate = new(TaskCreationOptions.RunContinuationsAsynchronously);
            int before = handler.Reads;
            var newRead = vm.Toggle();
            Require(handler.Reads == before + 1 && !vm.Ready, "new session reads immediately");
            if (finishOldFirst)
            {
                oldGate.SetResult();
                await oldRead;
                Require(!vm.Ready, "old request cannot unlock a busy new session");
            }
            nextGate.SetResult();
            await newRead;
            if (!finishOldFirst) { oldGate.SetResult(); await oldRead; }
            Require(vm.Ready && vm.Rows.Single().Id == handler.Reads.ToString() && vm.Status.Contains("更新"),
                "new session owns rows, readiness and status");
            vm.Stop();
        }
        Console.WriteLine("PASS Todoist draft, destination, offline scope and restart races");
    }

    private static async Task CheckTemporaryTodo(string path)
    {
        const string damaged = "invalid temporary test database";
        File.WriteAllText(path, damaged);
        try
        {
            var store = new LayoutStore(path);
            var board = new BoardViewModel(store.ReadForStartup(() => true)!, store, DemoCards.All);
            var handler = new DelayedTodo();
            using var client = new HttpClient(handler);
            var vm = new TodoBoard(board, client, () => (new TodoTarget("p", "example/hub"), "synthetic"));
            await vm.Toggle();
            vm.Title = "draft in temporary mode";
            vm.Issue = "10";
            await vm.Sync(force: true, add: true);
            Require(store.Temporary && vm.Rows.Length == 1 && handler.Writes == 0 && vm.Status.Contains("本次未发送") &&
                vm.Title == "draft in temporary mode" && vm.Issue == "10" && board.Document.Todo.PendingAdds.Count == 0 &&
                File.ReadAllText(path) == damaged, "temporary recovery can read but must not send an untracked add");
            vm.Stop();
        }
        finally { File.Delete(path); }
    }

    private static async Task CheckTodo()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"hub-todo-{Guid.NewGuid():N}");
        var path = Path.Combine(dir, "layout.db");
        try
        {
            var store = new LayoutStore(path);
            using var fixture = new TodoFixture();
            using var client = new HttpClient(fixture, disposeHandler: false);
            TodoBoard Start() => new(new BoardViewModel(store.Read(), store, DemoCards.All), client,
                () => (new TodoTarget("p", "example/hub"), "synthetic"));
            var vm = Start();
            await vm.Sync(force: true);
            Require(fixture.Reads == 0 && !vm.Enabled, "Todoist cannot poll or write before deliberate opt-in");
            await vm.Toggle();
            Require(vm.Rows.Single().Id == "a" && store.Read().Todo.Rows.Count == 1 && !store.Read().Todo.Rows.ContainsKey("b"),
                "show and persist only configured project");
            await vm.Sync(force: true);
            Require(vm.Rows.Single().Name == "updated by Codex" && vm.Rows.Single().Due == "2026-12-27",
                "process remote task updates and preserve date-only value");
            vm.Title = "create";
            vm.Issue = "8";
            await vm.Sync(force: true, add: true);
            Require(vm.Rows.Any(row => row.Id == "c" && row.Issue == "example/hub#8"), "linked new task uses server ID");
            await vm.Sync(force: true, complete: vm.Rows.Single(row => row.Id == "a"));
            Require(vm.Rows.Single().Id == "c" && fixture.Writes == 2, "completion reflects remote state");
            vm.Stop();
            Require(vm.Rows.Length == 0 && !vm.Enabled, "turning off hides tasks");
            vm = Start();
            await vm.Toggle();
            Require(vm.Rows.Length == 0 && store.Read().Todo.Cursor == "s7", "restart resumes cursor and observes deletion");
            fixture.NextFailure = HttpStatusCode.ServiceUnavailable;
            await vm.Sync(force: true);
            Require(vm.Status.Contains("本地缓存", StringComparison.Ordinal), "offline retains clearly labelled cache");
            await vm.Sync(force: true);
            Require(vm.Rows.Single().Id == "d" && store.Read().Todo.Cursor == "s8", "recover after offline");
            vm.Title = "duplicate";
            vm.Issue = "8";
            await vm.Sync(force: true, add: true);
            Require(fixture.Writes == 2 && vm.Status.Contains("不重复"), "avoid duplicate Issue after recovery");
            await vm.Sync(force: true);
            Require(vm.Rows.Single().Id == "d" && store.Read().Todo.Cursor == "s9", "invalid cursor preserves last good cache");
            fixture.NextFailure = HttpStatusCode.Forbidden;
            await vm.Sync(force: true);
            Require(!vm.Enabled && vm.Rows.Length == 0 && fixture.Writes == 2 &&
                store.Read().Todo.Rows.Count == 0 && store.Read().Todo.Cursor == "*" && vm.Status.Contains("验证邮箱", StringComparison.Ordinal), "auth failures stop and do not retry mutations");
            await CheckTodoSessions(store);
            await CheckTodoRetries(store);
            await CheckIssuePermalinks(store);
            await CheckCommandReceipts(store);
            await CheckTemporaryTodo(Path.Combine(dir, "recovery.db"));
            Console.WriteLine("PASS #10 Todoist temporary layout protects unsaved drafts and original database");
            Console.WriteLine("PASS Todoist opt-in, project-only cache, cursor, writes, stable IDs, external update and auth/offline paths");
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
            if (Directory.Exists(dir)) Directory.Delete(dir);
        }
    }
}
