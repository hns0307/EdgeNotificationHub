using System.IO;
using System.Net.Http;
using System.Text;
using EdgeNotificationHub;

internal static partial class Program
{
    private sealed class MockNotifications(string credential) : HttpMessageHandler
    {
        internal int Code = 200, Calls;
        internal bool Empty;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellation)
        {
            Calls++;
            var uri = request.RequestUri!;
            Require(uri.GetLeftPart(UriPartial.Path) == "https://api.github.com/notifications" &&
                request.Method == HttpMethod.Get && request.Headers.Authorization?.Parameter == credential &&
                request.Headers.UserAgent.Count > 0 && request.Content is null, "direct API is authenticated GET only");
            var result = new HttpResponseMessage((System.Net.HttpStatusCode)Code);
            bool first = uri.Query.EndsWith("&page=1");
            if (Code == 200 && !Empty && first)
                result.Headers.TryAddWithoutValidation("Link", "<https://untrusted.invalid/>; rel=\"next\"");
            result.Headers.TryAddWithoutValidation("X-Poll-Interval", "130");
            if (Code == 429) result.Headers.TryAddWithoutValidation("Retry-After", "80");
            result.Content = new StringContent(Code != 200 ? credential : Empty || first ? "[]" :
                """[{"id":"d","unread":true,"updated_at":"2026-12-11T01:01:00Z","repository":{"full_name":"team/main"},"subject":{"type":"Issue","title":"sample","url":"https://api.github.com/repos/team/main/issues/3"}}]""");
            return Task.FromResult(result);
        }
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
