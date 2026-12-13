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
            await vm.Sync(force: true, complete: "a");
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
            Console.WriteLine("PASS Todoist opt-in, project-only cache, cursor, writes, stable IDs, external update and auth/offline paths");
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
            if (Directory.Exists(dir)) Directory.Delete(dir);
        }
    }
}
