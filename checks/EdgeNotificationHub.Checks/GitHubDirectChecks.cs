using System.IO;
using System.Net.Http;
using System.Text;
using EdgeNotificationHub;

internal static partial class Program
{
    private sealed class MockNotifications(string credential) : HttpMessageHandler
    {
        internal int Code = 200, Calls;
        internal bool Empty, Offline;
        internal string Page = """[{"id":"d","unread":true,"updated_at":"2026-12-11T01:01:00Z","repository":{"full_name":"team/main"},"subject":{"type":"Issue","title":"sample","url":"https://api.github.com/repos/team/main/issues/3"}}]""";
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellation)
        {
            Calls++;
            var uri = request.RequestUri!;
            Require(uri.GetLeftPart(UriPartial.Path) == "https://api.github.com/notifications" &&
                uri.Query is "?all=false&per_page=50&page=1" or "?all=false&per_page=50&page=2" &&
                request.Method == HttpMethod.Get && request.Headers.Authorization?.Parameter == credential &&
                request.Headers.UserAgent.Count > 0 && request.Content is null, "direct API is authenticated GET only");
            if (Offline) throw new HttpRequestException("offline " + credential);
            var result = new HttpResponseMessage((System.Net.HttpStatusCode)Code);
            bool first = uri.Query.EndsWith("&page=1");
            if (Code == 200 && !Empty && first)
                result.Headers.TryAddWithoutValidation("Link", "<https://untrusted.invalid/>; rel=\"next\"");
            result.Headers.TryAddWithoutValidation("X-Poll-Interval", "130");
            if (Code == 429) result.Headers.TryAddWithoutValidation("Retry-After", "80");
            result.Content = new StringContent(Code != 200 ? credential : Empty || first ? "[]" : Page);
            return Task.FromResult(result);
        }
    }

    private static async Task VerifyGitHubSessions(BoardViewModel board, TestReader win, TestClock clock, string path)
    {
        const string title = "SyntheticThread-13";
        static string Issue(string repo, bool unread = true) => System.Text.Json.JsonSerializer.Serialize(new
        {
            id = "same-id", unread, updated_at = "2026-12-11T01:01:00Z", repository = new { full_name = repo },
            subject = new { type = "Issue", title, url = $"https://api.github.com/repos/{repo}/issues/3" }
        });
        var gh = board.GitHub;
        var alerts = board.Notifications;
        const string link = "https://github.com/team/main/issues/3";
        ToastItem Mail(uint id, string text) => new("mail", "Outlook", id, clock.Now, text,
            GitHubMatch.ForToast("mail", "Outlook", text));
        var original = Mail(1, "Re: [Team/Main] Update (#3) · New comment");
        var other = Mail(2, "[team/other] Update (#3)");
        var calendar = Mail(3, "[Calendar] Review · " + link);
        var quote = Mail(4, "Alice · Please contact notifications@github.com about team/main#3");
        var sender = Mail(5, "GitHub <notifications@github.com> · " + link);
        var nested = Mail(6, "notifications@github.com · https://example.org/?next=" + link);
        var redirected = ToastItem.FromText("github", "GitHub", 7, clock.Now, link + "/../4");
        win.Items = [original, original, other, calendar, quote, sender, nested, redirected];
        await alerts.TickAsync();
        bool Visible(params uint[] ids) => alerts.UnreadCount == ids.Length &&
            alerts.Rows.SelectMany(r => r.Messages).Select(m => m.Item.Id).Order().SequenceEqual(ids);
        Require(Visible(1, 2, 3, 4, 5, 6, 7), "collapse identical Windows redelivery");

        string a = "ghp_" + Guid.NewGuid().ToString("N"), b = "ghp_" + Guid.NewGuid().ToString("N");
        string issue = Issue("team/main");
        using var first = new MockNotifications(a) { Page = $"[{issue},{issue}]" };
        using var second = new MockNotifications(b) { Page = $"[{Issue("team/other")}]" };
        using var clientA = new HttpClient(first);
        using var clientB = new HttpClient(second);
        await gh.ConnectAsync(a, default, clientA);
        var thread = gh.Groups.Single().Items.Single();
        Require(thread.Key == "team/main#3" && Visible(2, 3, 4, 6, 7),
            $"merge only matching GitHub mail, keep calendar and quoted address (Windows unread {alerts.UnreadCount}, expected 5)");
        await alerts.TickAsync();
        Require(Visible(2, 3, 4, 6, 7) && board.Save(), "repeated snapshot and save with active GitHub data");
        first.Offline = true;
        clock.Now = clock.Now.AddSeconds(131);
        await gh.RefreshAsync(false, default);
        Require(gh.CanStop && gh.Groups.Length == 0 && !gh.Status.Contains(a) && Visible(1, 2, 3, 4, 5, 6, 7),
            "offline clears GitHub data, hides exception details and restores Windows");
        await alerts.ReadOneAsync(original);
        int calls = first.Calls;
        Require(calls == 3, "one request on disconnect after the initial two pages");
        first.Offline = false;
        clock.Now = clock.Now.AddSeconds(119);
        await gh.RefreshAsync(false, default);
        Require(first.Calls == calls && Visible(2, 3, 4, 5, 6, 7), "local read survives retry delay");
        clock.Now = clock.Now.AddSeconds(1);
        await gh.RefreshAsync(false, default);
        Require(first.Calls == calls + 2 && gh.Groups.Single().Items.Single() == thread && Visible(2, 3, 4, 6, 7),
            "automatic retry completes both pages without duplicate rows");
        first.Page = $"[{Issue("team/main", unread: false)}]";
        clock.Now = clock.Now.AddSeconds(131);
        await gh.RefreshAsync(false, default);
        Require(gh.CanStop && gh.Groups.Length == 0 && gh.Status.Contains("没有未读") && Visible(2, 3, 4, 5, 6, 7),
            "GitHub read restores only the Windows copy not locally read");

        first.Page = $"[{issue}]";
        clock.Now = clock.Now.AddSeconds(131);
        await gh.RefreshAsync(false, default);
        Require(Visible(2, 3, 4, 6, 7), "new GitHub activity deduplicates the same thread again");
        gh.Forget();
        Require(gh.Groups.Length == 0 && Visible(2, 3, 4, 5, 6, 7), "forget clears account A before reconnect");
        await gh.ConnectAsync(b, default, clientB);
        bool launched = false;
        gh.OpenOriginal(thread, _ => launched = true);
        Require(!launched && second.Calls == 2 && gh.Groups.Single().Items.Single().Key == "team/other#3" && Visible(3, 4, 5, 6, 7),
            "new account, same thread ID and number, different repository, no stale link");
        Require(board.Save(), "save isolated layout with account B active");
        gh.Forget();
        var disk = Encoding.UTF8.GetString(File.ReadAllBytes(path));
        Require(Visible(2, 3, 4, 5, 6, 7) && win.Removes == 0 && !disk.Contains(a) && !disk.Contains(b) &&
            !disk.Contains(title) && !disk.Contains(link), "local read persists in memory only, no removal or inbox data in layout");
        var reopened = new LayoutStore(path);
        var fresh = new BoardViewModel(reopened.Read(), reopened, DemoCards.All, win, clock);
        await fresh.Notifications.ResumeAsync();
        Require(fresh.GitHub.Groups.Length == 0 && !fresh.GitHub.CanStop && fresh.Notifications.UnreadCount == 7,
            "fresh layout has neither inbox data nor local read markers");
        Console.WriteLine("PASS #13 direct and mail URL boundaries, GitHub mail provenance, repeat delivery, offline retry, read state and account switch");
    }

    private static async Task VerifyDirectGitHub(NotificationCenter alerts, TestClock clock, string path)
    {
        string value = "ghp_" + Guid.NewGuid().ToString("N");
        using var mock = new MockNotifications(value);
        using var client = new HttpClient(mock);
        var vm = new GitHubViewModel(new GitHubSource(), alerts, clock);
        await vm.ConnectAsync("github_pat_invalid", default, client);
        Require(mock.Calls == 0 && vm.Status.Contains("细粒度"), "unsupported token never leaves device");
        foreach (var (code, expected) in new[] { (401, "无效"), (403, "权限"), (302, "重定向"), (429, "限流") })
        {
            mock.Code = code;
            await vm.ConnectAsync(value, default, client);
            Require(vm.Status.Contains(expected) && !vm.Status.Contains(value) && !vm.CanStop, "safe HTTP failure " + code);
        }
        int calls = mock.Calls;
        await vm.ConnectAsync(value, default, client);
        Require(mock.Calls == calls, "honor retry-after");
        clock.Now = clock.Now.AddSeconds(81);
        mock.Code = 200;
        await vm.ConnectAsync(value, default, client);
        Require(vm.Groups.Single().Items.Single().Key == "team/main#3" && mock.Calls == calls + 2,
            "direct pagination uses fixed host and recovers");
        clock.Now = clock.Now.AddSeconds(65);
        await vm.RefreshAsync(false, default);
        Require(mock.Calls == calls + 2, "direct poll interval");
        vm.Stop();
        mock.Empty = true;
        await vm.ConnectAsync(value, default, client);
        Require(vm.Status.Contains("没有未读") && vm.Groups.Length == 0, "empty differs from failure");
        vm.Stop();
        Require(!Encoding.UTF8.GetString(File.ReadAllBytes(path)).Contains(value), "no direct token in SQLite");
        Console.WriteLine("PASS GitHub native REST, pagination, status, rate limits, recovery and privacy");
        if (!OperatingSystem.IsWindows())
        {
            Console.WriteLine("SKIP GitHub DPAPI checks require Windows");
            return;
        }
        var file = path + ".dpapi";
        var vault = new GitHubVault(file);
        GitHubViewModel Fresh() => new(new GitHubSource(), alerts, clock);
        try
        {
            var first = Fresh();
            await first.RestoreAsync(vault, default, client);
            mock.Code = 401;
            await first.ConnectAsync(value, default, client);
            Require(!File.Exists(file), "rejected token not saved");
            mock.Code = 200;
            await first.ConnectAsync(value, default, client);
            first.Stop();
            Require(!Encoding.UTF8.GetString(File.ReadAllBytes(file)).Contains(value), "ciphertext only");
            var second = Fresh();
            await second.RestoreAsync(vault, default, client);
            Require(second.Saved && second.Updated.Contains("API") && second.CanStop, "automatic encrypted reconnect");
            second.Forget();
            Require(!File.Exists(file) && !second.Saved, "forget survives exit");
            File.WriteAllText(file, "broken");
            var broken = Fresh();
            await broken.RestoreAsync(vault, default, client);
            Require(broken.ClearPending && !broken.CanStop, "corrupt secret isolated");
            broken.Forget();
            vault.Save(value);
            mock.Code = 401;
            await Fresh().RestoreAsync(vault, default, client);
            Require(!File.Exists(file), "expired saved token removed");
            Console.WriteLine("PASS GitHub DPAPI reconnect, forget, corrupt and expired credentials");
        }
        finally { vault.Clear(); }
    }
}
