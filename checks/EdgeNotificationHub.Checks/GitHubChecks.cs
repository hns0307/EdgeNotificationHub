using System.IO;
using EdgeNotificationHub;

internal static partial class Program
{
    private sealed class GitHubReader(GitHubInbox inbox) : IGitHubSource
    {
        internal int Reads;
        internal bool Denied;
        public Task<GitHubInbox> ReadAsync(CancellationToken token)
        {
            Reads++;
            if (Denied) throw new UnauthorizedAccessException("PRIVATE");
            return Task.FromResult(inbox);
        }
    }

    private static async Task CheckGitHub()
    {
        var args = GitHubSource.Request(1).ArgumentList;
        Require(args.SequenceEqual(["api","--hostname","github.com","--method","GET","--include",
            "/notifications?all=false&per_page=50&page=1"]), "only GET GitHub notifications");
        var first = GitHubSource.ParsePage("""
            HTTP/2.0 200 OK
            Link: <https://api.github.com/notifications?page=2>; rel="next"
            X-Poll-Interval: 120

            [
              {"id":"a","unread":true,"updated_at":"2026-12-10T01:01:00Z","repository":{"full_name":"team/main"},"subject":{"type":"Issue","title":"one","url":"https://api.github.com/repos/team/main/issues/3"}},
              {"id":"b","unread":true,"updated_at":"2026-12-11T01:01:00Z","repository":{"full_name":"Team/Main"},"subject":{"type":"PullRequest","title":"two","url":"https://api.github.com/repos/team/main/pulls/8"}},
              {"id":"c","unread":true,"updated_at":"2026-12-09T01:01:00Z","repository":{"full_name":"org/other"},"subject":{"type":"Issue","title":"one","url":"https://api.github.com/repos/org/other/issues/3"}},
              {"id":"z","unread":false,"updated_at":"2026-12-10T01:01:00Z","repository":{"full_name":"team/main"},"subject":{"type":"Issue","title":"read","url":"https://api.github.com/repos/team/main/issues/4"}},
              {"id":"f","unread":true,"updated_at":"2026-12-10T01:01:00Z","repository":{"full_name":"team/main"},"subject":{"type":"Issue","title":"bad","url":"https://api.github.com.invalid/repos/team/main/issues/5"}},
              {"id":"g","unread":true,"updated_at":"2026-12-10T01:01:00Z","repository":{"full_name":"team/main"},"subject":{"type":"Issue","title":"wrong repository","url":"https://api.github.com/repos/org/other/issues/7"}},
              {"id":"d","unread":true,"updated_at":"2026-12-10T01:01:00Z","repository":{"full_name":"team/main"},"subject":{"type":"Release","url":null}}
            ]
            """);
        Require(first.Threads.Length == 3 && first.PollSeconds == 120 && first.HasNext, "unread issues and PRs with verified GitHub URLs");
        var inbox = await GitHubSource.ReadPages((page, _) =>
            Task.FromResult(page == 1 ? first : new GitHubPage([first.Threads[0], first.Threads[1] with { Id = "n" }], false, 60)), default);
        Require(inbox.Threads.Length == 3 && inbox.Threads[0].IsPull && !inbox.Truncated && inbox.PollSeconds == 120,
            "pagination, duplicates and poll interval");
        Require(GitHubSource.ParsePage("HTTP/1.1 200 OK\r\n\r\n[]").Threads.Length == 0, "empty inbox");
        Require(GitHubMatch.Identify("Re: [team/main] Hello (#3)") == "team/main#3" &&
            GitHubMatch.Identify("team/main#3 and team/main#8") is null &&
            GitHubMatch.Identify("https://github.com.fake/owner/name/issues/8") is null &&
            GitHubMatch.Identify("[other/main] Hello (#3)") == "other/main#3" &&
            GitHubMatch.Identify("[team/main] Hello (#4)") == "team/main#4" &&
            GitHubMatch.Identify("#3") is null, "Windows evidence and ambiguous references");
        const string link = "https://github.com/team/main/pull/8";
        Require(GitHubMatch.ForToast("chat", "QQ", link) is null &&
            GitHubMatch.ForToast("browser", "Microsoft Edge", link) == "team/main#8" &&
            GitHubMatch.ForToast("mail", "Outlook", "[team/main] Update (#3)") == "team/main#3",
            "keep forwarded chat links, accept explicit mail and browser references");

        Require(GitHubMatch.ForToast("browser", "Microsoft Edge", "Slack · Alice: see " + link) is null &&
            GitHubMatch.ForToast("mail", "Outlook", "[team/main] Revert “Test update (#12)” (#34)") is null &&
            GitHubMatch.ForToast("mail", "Outlook", "[team/main] Revert #12 (#34)") is null &&
            GitHubMatch.ForToast("browser", "Chrome", "github.com · team/main#8") == "team/main#8",
            "preserve chat forwards and ambiguous subjects, merge explicit GitHub origin");

        var path = Path.Combine(AppContext.BaseDirectory, $"github-{Guid.NewGuid():N}.db");
        try
        {
            var clock = new TestClock();
            var store = new LayoutStore(path);
            var win = new TestReader
            {
                Items = [
                    new("test", "GitHub", 1, clock.Now, "https://github.com/team/main/pull/8#discussion_r1"),
                    new("test", "GitHub", 2, clock.Now, "TEAM/main#3"),
                    new("test", "GitHub", 3, clock.Now, "one #3"),
                    new("test", "GitHub", 4, clock.Now, "else/main#3")
                ]
            };
            var board = new BoardViewModel(store.Read(), store, DemoCards.All, win, clock);
            var alerts = board.Notifications;
            var tasks = board.Sections.SelectMany(s => s.Cards).Where(c => c.Kind == CardKind.Tasks).ToArray();
            await VerifyDirectGitHub(alerts, clock, path);
            var fake = new GitHubReader(inbox);
            var gh = new GitHubViewModel(fake, alerts, clock);
            await alerts.EnableAsync();
            await gh.RefreshAsync(false, default);
            Require(fake.Reads == 0 && alerts.Badge == "通知 4", "no GitHub read before opt-in");
            await gh.RefreshAsync(true, default);
            Require(gh.Groups is [{ Items.Length: 2 }, { Items.Length: 1 }] && alerts.Badge == "通知 2" &&
                alerts.Rows.Single().Messages.Count == 2, "repository groups, Windows first and no title-only merging");
            List<string> links = [];
            foreach (var item in gh.Groups[0].Items)
                gh.OpenOriginal(item, link => links.Add(link.AbsoluteUri));
            Require(links.SequenceEqual(["https://github.com/Team/Main/pull/8", "https://github.com/team/main/issues/3"]),
                "issue and PR browser targets");
            Require(tasks.SequenceEqual(board.Sections.SelectMany(s => s.Cards).Where(c => c.Kind == CardKind.Tasks)),
                "no automatic tasks");
            alerts.Stop();
            await alerts.EnableAsync();
            Require(alerts.Badge == "通知 2", "GitHub first");
            await gh.RefreshAsync(true, default);
            Require(fake.Reads == 1, "honor poll interval");
            clock.Now = clock.Now.AddSeconds(121);
            fake.Denied = true;
            await gh.RefreshAsync(false, default);
            Require(gh.Groups.Length == 0 && alerts.Badge == "通知 4" && !gh.Status.Contains("PRIVATE"),
                "revoked restores Windows and hides diagnostics");
            fake.Denied = false;
            await gh.RefreshAsync(true, default);
            gh.Stop();
            Require(gh.Groups.Length == 0 && alerts.Badge == "通知 4", "stop restores Windows");
            win.Items = [
                new("browser", "Microsoft Edge", 1, clock.Now, "Slack · Alice: see " + link),
                new("mail", "Outlook", 2, clock.Now, "[team/main] Revert (#3) (#34)"),
                new("github", "GitHub", 3, clock.Now, link)
            ];
            await alerts.TickAsync();
            alerts.SetGitHubThreads(inbox.Threads);
            Require(alerts.Badge == "通知 2" && alerts.Rows.All(r => r.Name != "GitHub"),
                "dedup only the actual GitHub notification");
            alerts.SetGitHubThreads([]);
            gh.Preview();
            Require(gh.Demo && gh.Groups.Length == 2 && alerts.Badge == "通知 3", "demo stays separate");
        }
        finally { if (File.Exists(path)) File.Delete(path); }
        Console.WriteLine("PASS GitHub GET, filtering, pagination, grouping, safe issue/PR links, Windows dedup both orders and no task creation");
    }
}
