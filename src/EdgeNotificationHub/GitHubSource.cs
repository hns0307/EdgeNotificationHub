using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace EdgeNotificationHub;

internal sealed record GitHubThread(string Id, string Repository, int Number, bool IsPull, string Title, DateTimeOffset Updated)
{
    public string Reference => $"{(IsPull ? "PR" : "Issue")} #{Number}";
    public string Subject => Title;
    public string Time => Updated == default ? "演示" : Updated.ToLocalTime().ToString("MM-dd HH:mm");
    public string Key => $"{Repository}#{Number}";
    public Uri Link => new($"https://github.com/{Repository}/{(IsPull ? "pull" : "issues")}/{Number}");
}

internal sealed record GitHubPage(GitHubThread[] Threads, bool HasNext, int PollSeconds);
internal sealed record GitHubInbox(GitHubThread[] Threads, bool Truncated, int PollSeconds);
internal interface IGitHubSource
{
    Task<GitHubInbox> ReadAsync(CancellationToken token);
}

internal sealed class GitHubSource : IGitHubSource
{
    private const string Repo = @"[a-zA-Z0-9-]+/[a-zA-Z0-9_.-]+";
    private static readonly Regex Subject = new(
        @"\Ahttps://api\.github\.com/repos/(" + Repo + @")/(issues|pulls)/([1-9][0-9]*)\z",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    internal static ProcessStartInfo Request(int page)
    {
        var command = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "tools", "gh.exe"))
        {
            RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true,
            UseShellExecute = false, CreateNoWindow = true, StandardOutputEncoding = Encoding.UTF8,
            WorkingDirectory = AppContext.BaseDirectory
        };
        foreach (string arg in new[] { "api", "--hostname", "github.com", "--method", "GET", "--include",
            $"/notifications?all=false&per_page=50&page={page}" })
            command.ArgumentList.Add(arg);
        command.Environment["GH_PROMPT_DISABLED"] = "1";
        command.Environment["GH_NO_UPDATE_NOTIFIER"] = "1";
        command.Environment["GH_NO_EXTENSION_UPDATE_NOTIFIER"] = "1";
        command.Environment["NO_COLOR"] = "1";
        command.Environment.Remove("GH_DEBUG");
        return command;
    }

    private static async Task<GitHubPage> ReadPage(int page, CancellationToken token)
    {
        var start = Request(page);
        if (!File.Exists(start.FileName)) throw new FileNotFoundException();
        token.ThrowIfCancellationRequested();
        using var child = Process.Start(start) ?? throw new IOException();
        child.StandardInput.Close();
        try
        {
            var response = child.StandardOutput.ReadToEndAsync(token);
            var discard = child.StandardError.BaseStream.CopyToAsync(Stream.Null, token);
            await Task.WhenAll(response, discard, child.WaitForExitAsync(token)).ConfigureAwait(false);
            if (child.ExitCode == 4 || response.Result.StartsWith("HTTP/", StringComparison.Ordinal) &&
                Regex.IsMatch(response.Result, @"\AHTTP/\S+ (401|403)\b"))
                throw new UnauthorizedAccessException();
            if (child.ExitCode != 0) throw new IOException();
            return ParsePage(response.Result);
        }
        finally
        {
            if (!child.HasExited) child.Kill();
        }
    }

    internal static GitHubPage ParsePage(string response)
    {
        using var reader = new StringReader(response);
        if (!Regex.IsMatch(reader.ReadLine() ?? "", @"\AHTTP/\S+ 200\b"))
            throw new InvalidDataException();
        bool more = false;
        int interval = 60;
        while (reader.ReadLine() is { Length: > 0 } header)
        {
            if (header.StartsWith("Link:", StringComparison.OrdinalIgnoreCase))
                more = header.Contains("rel=\"next\"", StringComparison.OrdinalIgnoreCase);
            if (header.StartsWith("X-Poll-Interval:", StringComparison.OrdinalIgnoreCase) &&
                int.TryParse(header.AsSpan(header.IndexOf(':') + 1), out int seconds))
                interval = Math.Max(interval, seconds);
        }
        using var json = JsonDocument.Parse(reader.ReadToEnd());
        List<GitHubThread> threads = [];
        foreach (var item in json.RootElement.EnumerateArray())
        {
            if (!item.TryGetProperty("unread", out var unread) || unread.ValueKind != JsonValueKind.True ||
                !item.TryGetProperty("subject", out var subject) || subject.ValueKind != JsonValueKind.Object ||
                !item.TryGetProperty("repository", out var repository) || repository.ValueKind != JsonValueKind.Object ||
                Text(item, "id") is not { Length: > 0 } id ||
                Text(repository, "full_name") is not { Length: > 0 } repo ||
                Text(subject, "type") is not ("Issue" or "PullRequest") ||
                !DateTimeOffset.TryParse(Text(item, "updated_at"), out var updated))
                continue;
            bool pull = Text(subject, "type") == "PullRequest";
            var match = Subject.Match(Text(subject, "url") ?? "");
            if (!match.Success || !repo.Equals(match.Groups[1].Value, StringComparison.OrdinalIgnoreCase) ||
                repo.Split('/')[1] is "." or ".." || match.Groups[2].Value != (pull ? "pulls" : "issues") ||
                !int.TryParse(match.Groups[3].Value, out int number))
                continue;
            string title = Text(subject, "title")?.ReplaceLineEndings(" ").Trim() ?? "";
            threads.Add(new(id, repo, number, pull, title.Length > 0 ? title : "无标题", updated));
        }
        return new(threads.ToArray(), more, interval);
    }

    private static string? Text(JsonElement obj, string key) =>
        obj.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    public Task<GitHubInbox> ReadAsync(CancellationToken token) => ReadPages(ReadPage, token);

    internal static async Task<GitHubInbox> ReadPages(Func<int, CancellationToken, Task<GitHubPage>> read,
        CancellationToken token)
    {
        List<GitHubThread> rows = [];
        int poll = 60;
        for (int page = 1; ; page++)
        {
            var response = await read(page, token).ConfigureAwait(false);
            rows.AddRange(response.Threads);
            poll = Math.Max(poll, response.PollSeconds);
            if (!response.HasNext || page == 10)
                return new(rows.OrderByDescending(t => t.Updated).DistinctBy(t => t.Id)
                    .DistinctBy(t => t.Key, StringComparer.OrdinalIgnoreCase).ToArray(), response.HasNext, poll);
        }
    }
}
