using System.IO;
using System.Text.Json;
using EdgeNotificationHub;

internal static partial class Program
{
    private sealed class FakeUsage : IUsageSource
    {
        public int Calls;
        public required Func<Task<UsageSnapshot>> Result;
        public Task<UsageSnapshot> ReadAsync(CancellationToken _)
        {
            Calls++;
            return Result();
        }
    }

    private static async Task CheckUsage()
    {
        static UsageSnapshot Parse(string json)
        {
            using var doc = JsonDocument.Parse(json);
            return CodexUsageSource.Parse(doc.RootElement);
        }
        const string response = """
            {"id":1,"result":{}}
            {"method":"account/rateLimits/updated","params":{}}
            {"id":81,"error":{"code":-1}}
            {"id":2,"result":{"rateLimits":{"primary":{"usedPercent":98}},"rateLimitsByLimitId":{"codex":{"primary":{"usedPercent":15,"windowDurationMins":300,"resetsAt":1893456000},"secondary":{"usedPercent":100,"windowDurationMins":10080}},"review":{"primary":{"usedPercent":1,"windowDurationMins":1440}}}}}
            """;
        var sent = new StringWriter();
        var snapshot = await CodexUsageSource.ExchangeAsync(new StringReader(response), sent, default);
        var methods = sent.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries)
            .Select(line => JsonSerializer.Deserialize<JsonElement>(line).GetProperty("method").GetString());
        Require(methods.SequenceEqual(["initialize","initialized","account/rateLimits/read"]), "only usage read after handshake");
        Require(snapshot.Codex is [{ Period: "5 小时", Remaining: 85 }, { Period: "7 天", Remaining: 0 }]
            && snapshot.Codex[0].Reset?.ToUnixTimeSeconds() == 1893456000 &&
            snapshot.Codex[1].Reset is null && snapshot.Dot is null, "bucket, units, no unrelated daily substitution");
        var old = Parse("""{"rateLimits":{"primary":{"usedPercent":0,"resetsAt":9999999999999}}}""");
        Require(old.Codex is [{ Remaining: 100, Reset: null }], "legacy and invalid reset");
        Require(Parse("""{"rateLimits":{"primary":{},"secondary":{"usedPercent":-1}}}""").Codex.Length == 0, "invalid usage");
        Require(Parse("""{"rateLimits":{"limitId":"other","primary":{"usedPercent":1}}}""").Codex.Length == 0, "unrelated limits");
        var dot = Parse("""{"rateLimitsByLimitId":{"dot":{"limitId":"dot","primary":{"usedPercent":20,"windowDurationMins":300},"secondary":{"usedPercent":33,"windowDurationMins":1440,"resetsAt":1893456000}}}}""");
        Require(dot.Dot?.Remaining == 67 && dot.Dot.Reset?.ToUnixTimeSeconds() == 1893456000 &&
            dot.Codex.Length == 0, "only separate daily Dot data with its own reset");
        foreach (string invalid in new[]
        {
            """{"limitId":"codex","primary":{"usedPercent":20,"windowDurationMins":1440,"resetsAt":1893456000}}""",
            """{"spendControlReached":true,"primary":{"usedPercent":20,"windowDurationMins":1440,"resetsAt":1893456000}}""",
            """{"primary":{"usedPercent":20,"windowDurationMins":1440}}""",
            """{"primary":{"usedPercent":20,"windowDurationMins":1440,"resetsAt":null}}""",
            """{"primary":{"usedPercent":20,"windowDurationMins":1440,"resetsAt":9999999999999}}""",
            """{"primary":{"usedPercent":20,"windowDurationMins":1440,"resetsAt":1893456000},"secondary":{"usedPercent":52,"windowDurationMins":1440,"resetsAt":1893456000}}""",
            """{"primary":{"usedPercent":20,"windowDurationMins":1440,"resetsAt":1893456000},"secondary":{"windowDurationMins":1440}}"""
        })
        {
            var isolated = Parse($$$"""{"rateLimitsByLimitId":{"codex":{"primary":{"usedPercent":15,"windowDurationMins":300}},"dot":{{{invalid}}}}}""");
            Require(isolated.Dot is null && isolated.Codex is [{ Remaining: 85 }] && !isolated.Restricted,
                "ambiguous or restricted Dot data cannot supply a number or alter the independent Codex bucket");
        }
        Console.WriteLine("PASS #14 unavailable for missing reset or conflicting daily windows, independent Codex retained");
        var denied = Parse("""{"ordinaryUsageAllowed":false,"rateLimits":{"primary":{"usedPercent":10}}}""");
        Require(denied.Restricted, "do not infer permission from a percentage");

        foreach (var broken in new[] { "", "invalid", """{"id":1,"error":{"message":"PRIVATE"}}""" })
        {
            try
            {
                await CodexUsageSource.ExchangeAsync(new StringReader(broken), new StringWriter(), default);
                throw new InvalidOperationException("Invalid server reply accepted");
            }
            catch (Exception ex) when (ex is EndOfStreamException or JsonException or InvalidDataException) { }
        }

        var clock = new TestClock();
        var fake = new FakeUsage { Result = () => Task.FromResult(snapshot) };
        var vm = new UsageViewModel(fake, clock);
        await vm.RefreshAsync(false, default);
        await vm.RefreshAsync(false, default);
        Require(fake.Calls == 1 && vm.Summary.Contains("85%") && vm.DotValue == "暂不可用", "refresh throttle and Dot fallback");
        Require(vm.ShowMeters && vm.PreviewWindows.SequenceEqual(snapshot.Codex), "preview includes the zero remaining window");
        var success = vm.Updated;
        clock.Now = clock.Now.AddMinutes(5);
        fake.Result = () => throw new IOException("PRIVATE");
        await vm.RefreshAsync(false, default);
        Require(!vm.ShowMeters && vm.Windows.Length == 0 && vm.Summary == "暂不可用" && !vm.Hint.Contains("PRIVATE") &&
            vm.Updated.EndsWith(success[^8..]), "offline failure clears numbers, retains only last success time");
        fake.Result = () => throw new OperationCanceledException();
        await vm.RefreshAsync(true, default);
        Require(vm.Status.Contains("超时"), "timeout");
        fake.Result = () => throw new FileNotFoundException();
        await vm.RefreshAsync(true, default);
        Require(vm.Status.Contains("codex.exe"), "no CLI");
        var soon = new UsageSnapshot([new("5 小时", 91, clock.Now.AddSeconds(12))], null, false);
        fake.Result = () => Task.FromResult(soon);
        await vm.RefreshAsync(true, default);
        Require(vm.Windows.Single().Remaining == 91, "manual refresh");
        clock.Now = clock.Now.AddSeconds(13);
        await vm.RefreshAsync(false, default);
        Require(vm.Windows.Length == 0 && !vm.Summary.Contains("91"), "no stale percent beyond reset");
        var pending = new TaskCompletionSource<UsageSnapshot>();
        fake.Result = () => pending.Task;
        var read = vm.RefreshAsync(true, default);
        await vm.RefreshAsync(true, default);
        pending.SetResult(snapshot);
        await read;
        Require(fake.Calls == 7 && vm.CanRefresh, "no concurrent reads");
        fake.Result = () => Task.FromResult(new UsageSnapshot(snapshot.Codex, new("1 天", 44, clock.Now.AddSeconds(2)), false));
        await vm.RefreshAsync(true, default);
        Require(vm.DotValue.Contains("44%") && vm.DotReset.Contains("重置"), "independent Dot reset");
        var previous = await fake.ReadAsync(default);
        fake.Result = () => Task.FromResult(previous);
        clock.Now = clock.Now.AddSeconds(3);
        await vm.RefreshAsync(false, default);
        Require(vm.DotValue == "暂不可用" && vm.DotReset == "" && vm.Windows.Length > 0, "expired Dot leaves Codex intact");
        fake.Result = () => Task.FromResult(denied);
        await vm.RefreshAsync(true, default);
        Require(!vm.ShowMeters && vm.Summary == "当前使用受限", "restriction takes precedence over the quota bars");
        Console.WriteLine("PASS quota handshake, multi-window remaining, independent Dot, reset, refresh, error and offline handling");
    }
}
