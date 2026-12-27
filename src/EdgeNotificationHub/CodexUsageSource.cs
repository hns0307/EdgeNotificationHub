using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;

namespace EdgeNotificationHub;

internal sealed record UsageWindow(string Period, int Remaining, DateTimeOffset? Reset)
{
    public string Label => Period;
    public string Value => $"剩余 {Remaining}%";
    public int Percent => Remaining;
    public string ResetText => Reset is { } time ? $"{time.ToLocalTime():MM-dd HH:mm} 重置" : "重置时间暂不可用";
}

internal sealed record UsageSnapshot(UsageWindow[] Codex, UsageWindow? Dot, bool Restricted);

internal interface IUsageSource
{
    Task<UsageSnapshot> ReadAsync(CancellationToken cancellationToken);
}

internal sealed class CodexUsageSource : IUsageSource
{
    // Use only an absolute executable path. Never run a shell, a script or a working-directory shim.
    internal static string? FindCli()
    {
        var installed = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Programs", "OpenAI", "Codex", "bin", "codex.exe");
        if (File.Exists(installed)) return installed;
        foreach (string raw in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
        {
            string dir = raw.Trim().Trim('"');
            if (!Path.IsPathFullyQualified(dir) ||
                string.Equals(Path.TrimEndingDirectorySeparator(dir), Environment.CurrentDirectory, StringComparison.OrdinalIgnoreCase))
                continue;
            string path = Path.Combine(dir, "codex.exe");
            if (File.Exists(path)) return path;
        }
        return null;
    }

    public async Task<UsageSnapshot> ReadAsync(CancellationToken cancellationToken)
    {
        string cli = FindCli() ?? throw new FileNotFoundException();
        var start = new ProcessStartInfo(cli)
        {
            UseShellExecute = false, CreateNoWindow = true,
            WorkingDirectory = AppContext.BaseDirectory,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = Encoding.UTF8
        };
        start.ArgumentList.Add("app-server");
        start.ArgumentList.Add("--listen");
        start.ArgumentList.Add("stdio://");
        cancellationToken.ThrowIfCancellationRequested();
        using var process = Process.Start(start) ?? throw new IOException();
        // Drain diagnostics without storing or displaying server output.
        var drain = process.StandardError.BaseStream.CopyToAsync(Stream.Null, cancellationToken);
        try
        {
            return await ExchangeAsync(process.StandardOutput, process.StandardInput, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            try
            {
                process.StandardInput.Close();
                await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(1)).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or TimeoutException) { }
            finally
            {
                if (!process.HasExited) process.Kill();
            }
            try { await drain.WaitAsync(TimeSpan.FromSeconds(1)).ConfigureAwait(false); }
            catch (Exception ex) when (ex is IOException or TimeoutException or OperationCanceledException) { }
        }
    }

    internal static async Task<UsageSnapshot> ExchangeAsync(TextReader input, TextWriter output, CancellationToken token)
    {
        async Task Send(string line)
        {
            await output.WriteLineAsync(line.AsMemory(), token).ConfigureAwait(false);
            await output.FlushAsync(token).ConfigureAwait(false);
        }

        async Task<JsonElement> Reply(int id)
        {
            while (await input.ReadLineAsync(token).ConfigureAwait(false) is { } line)
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                using var message = JsonDocument.Parse(line);
                var root = message.RootElement;
                if (root.ValueKind != JsonValueKind.Object || root.TryGetProperty("method", out _) ||
                    !root.TryGetProperty("id", out var key) || key.ValueKind != JsonValueKind.Number ||
                    !key.TryGetInt32(out var number) || number != id)
                    continue;
                if (root.TryGetProperty("error", out _) || !root.TryGetProperty("result", out var result) ||
                    result.ValueKind != JsonValueKind.Object)
                    throw new InvalidDataException();
                return result.Clone();
            }
            throw new EndOfStreamException();
        }

        await Send("""{"method":"initialize","id":1,"params":{"clientInfo":{"name":"edge_notification_hub","title":"Edge Notification Hub","version":"0.4.0"},"capabilities":{"experimentalApi":false}}}""");
        await Reply(1);
        await Send("""{"method":"initialized","params":{}}""");
        await Send("""{"method":"account/rateLimits/read","id":2,"params":{"excludeResetCreditDetails":true}}""");
        return Parse(await Reply(2));
    }

    private static JsonElement Field(JsonElement obj, string name) =>
        obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name, out var value) ? value : default;

    private static long? Number(JsonElement obj, string name) =>
        Field(obj, name) is { ValueKind: JsonValueKind.Number } value && value.TryGetInt64(out long n) ? n : null;

    internal static UsageSnapshot Parse(JsonElement result)
    {
        var buckets = Field(result, "rateLimitsByLimitId");
        var codex = Field(buckets, "codex");
        if (codex.ValueKind != JsonValueKind.Object)
        {
            codex = Field(result, "rateLimits");
            if (Field(codex, "limitId").ValueKind is JsonValueKind.Undefined or JsonValueKind.Null &&
                buckets.ValueKind == JsonValueKind.Object && buckets.EnumerateObject().Any())
                codex = default;
        }

        var windows = ReadBucket(codex, "codex").ToArray();
        // A daily window on another bucket is not Dot. When the server returns
        // conflicting daily windows, there is no reliable remaining percentage.
        var dotBucket = Field(buckets, "dot");
        // Check both periods before filtering invalid readings. A malformed
        // second daily entry still makes the choice of window ambiguous.
        bool primaryDaily = Number(Field(dotBucket, "primary"), "windowDurationMins") == 1440;
        bool secondaryDaily = Number(Field(dotBucket, "secondary"), "windowDurationMins") == 1440;
        var dot = primaryDaily != secondaryDaily && Field(dotBucket, "spendControlReached").ValueKind != JsonValueKind.True
            ? ReadBucket(dotBucket, "dot", dailyOnly: true).SingleOrDefault() : null;
        bool restricted = Field(result, "ordinaryUsageAllowed").ValueKind == JsonValueKind.False ||
            Field(codex, "spendControlReached").ValueKind == JsonValueKind.True;
        return new(windows, dot, restricted);
    }

    private static IEnumerable<UsageWindow> ReadBucket(JsonElement bucket, string expected, bool dailyOnly = false)
    {
        var id = Field(bucket, "limitId");
        if (id.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null) &&
            (id.ValueKind != JsonValueKind.String || id.GetString() != expected))
            yield break;
        foreach (var key in new[] { "primary", "secondary" })
        {
            var entry = Field(bucket, key);
            var duration = Number(entry, "windowDurationMins");
            if (dailyOnly && duration != 1440) continue;
            if (Number(entry, "usedPercent") is not long used || used is < 0 or > 100) continue;
            DateTimeOffset? reset = Number(entry, "resetsAt") is long seconds && seconds is > 0 and <= 253402300799
                ? DateTimeOffset.FromUnixTimeSeconds(seconds) : null;
            if (dailyOnly && reset is null) continue;
            string label = duration switch
            {
                > 0 when duration % 1440 == 0 => $"{duration / 1440} 天",
                > 0 when duration % 60 == 0 => $"{duration / 60} 小时",
                > 0 => $"{duration} 分钟",
                _ => key == "primary" ? "主周期" : "次周期"
            };
            yield return new(label, 100 - (int)used, reset);
        }
    }
}
