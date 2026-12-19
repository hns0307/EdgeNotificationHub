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

    // Only an explicit CLI selection can start gh. Never search the working directory.
    internal static string? LocalCli()
    {
        foreach (var path in new[] {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "GitHub CLI", "gh.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "GitHub CLI", "gh.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WinGet", "Links", "gh.exe")
        })
            if (Path.IsPathFullyQualified(path) && File.Exists(path)) return path;
        return null;
    }

    internal static ProcessStartInfo Request(int page, int perPage = 50)
    {
        var command = new ProcessStartInfo(LocalCli() ?? "")
        {
            RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true,
            UseShellExecute = false, CreateNoWindow = true, StandardOutputEncoding = Encoding.UTF8,
            WorkingDirectory = AppContext.BaseDirectory
        };
        foreach (string arg in new[] { "api", "--hostname", "github.com", "--method", "GET", "--include",
            $"/notifications?all=false&per_page={perPage}&page={page}" })
            command.ArgumentList.Add(arg);
        command.Environment["GH_PROMPT_DISABLED"] = "1";
        command.Environment["GH_NO_UPDATE_NOTIFIER"] = "1";
        command.Environment["GH_NO_EXTENSION_UPDATE_NOTIFIER"] = "1";
        command.Environment["NO_COLOR"] = "1";
        command.Environment.Remove("GH_DEBUG");
        return command;
    }

    internal static async Task<GitHubPage> ReadPage(int page, CancellationToken token, int perPage = 50)
    {
        var start = Request(page, perPage);
        if (!File.Exists(start.FileName)) throw new FileNotFoundException();
        token.ThrowIfCancellationRequested();
        using var child = Process.Start(start) ?? throw new IOException();
        child.StandardInput.Close();
        try
        {
            var response = child.StandardOutput.ReadToEndAsync(token);
            var discard = child.StandardError.ReadToEndAsync(token);
            await Task.WhenAll(response, discard, child.WaitForExitAsync(token)).ConfigureAwait(false);
            var status = Regex.Match(response.Result, @"\AHTTP/\S+ (\d{3})\b");
            if (status.Success)
                GitHubFailure.Check(int.Parse(status.Groups[1].Value), response.Result.Split(["\r\n\r\n", "\n\n"], 2, StringSplitOptions.None)[0]);
            if (child.ExitCode == 4 || (child.ExitCode != 0 &&
                Regex.IsMatch(discard.Result, @"(?i)gh auth login|not logged in|authentication required")))
                throw new GitHubFailure(GitHubProblem.Login);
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
                more |= header.Contains("rel=\"next\"", StringComparison.OrdinalIgnoreCase);
            if (header.StartsWith("X-Poll-Interval:", StringComparison.OrdinalIgnoreCase) &&
                int.TryParse(header.AsSpan(header.IndexOf(':') + 1), out int seconds))
                interval = Math.Max(interval, seconds);
        }
        return ParseBody(reader.ReadToEnd(), more, interval);
    }

    internal static GitHubPage ParseBody(string body, bool more, int interval)
    {
        using var json = JsonDocument.Parse(body);
        List<GitHubThread> threads = [];
        foreach (var item in json.RootElement.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object ||
                !item.TryGetProperty("unread", out var unread) || unread.ValueKind != JsonValueKind.True ||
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

    public Task<GitHubInbox> ReadAsync(CancellationToken token) => ReadPages((page, ct) => ReadPage(page, ct), token);

    internal static async Task<GitHubInbox> ReadPages(Func<int, CancellationToken, Task<GitHubPage>> read,
        CancellationToken token)
    {
        List<GitHubThread> rows = [];
        int poll = 60;
        for (int page = 1; ; page++)
        {
            token.ThrowIfCancellationRequested();
            var response = await read(page, token).ConfigureAwait(false);
            rows.AddRange(response.Threads);
            poll = Math.Max(poll, response.PollSeconds);
            if (!response.HasNext || page == 10)
                return new(rows.OrderByDescending(t => t.Updated).DistinctBy(t => t.Id)
                    .DistinctBy(t => t.Key, StringComparer.OrdinalIgnoreCase).ToArray(), response.HasNext, poll);
        }
    }
}
