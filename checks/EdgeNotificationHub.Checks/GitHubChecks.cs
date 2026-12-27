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

    // Explicit --live-github only. Use a dedicated test account with an unread Issue and PR.
    // The CLI handles credentials. Never print its output, error details, links or thread data.
    private static async Task CheckLiveGitHub()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        try
        {
            int pages = 0;
            var inbox = await GitHubSource.ReadPages(async (page, token) =>
            {
                var result = await GitHubSource.ReadPage(page, token, perPage: 1);
                pages++;
                return result;
            }, timeout.Token);
            if (pages >= 2 && inbox.Threads.Any(t => t.IsPull) && inbox.Threads.Any(t => !t.IsPull))
            {
                Console.WriteLine("PASS GitHub CLI online pagination with unread Issue and PR");
                return;
            }
            Console.Error.WriteLine("INCOMPLETE Need an unread Issue and PR within the first ten notifications and at least two pages.");
        }
        catch (FileNotFoundException) { Console.Error.WriteLine("FAIL Install GitHub CLI in a supported location."); }
        catch (GitHubFailure e) { Console.Error.WriteLine($"FAIL GitHub CLI request: {e.Problem}"); }
        catch (Exception) { Console.Error.WriteLine("FAIL Could not read GitHub notifications."); }
        Environment.ExitCode = 1;
    }

    private static async Task CheckGitHub()
    {
        var args = GitHubSource.Request(1).ArgumentList;
        Require(args.SequenceEqual(["api","--hostname","github.com","--method","GET","--include",
            "/notifications?all=false&per_page=50&page=1"]), "only GET GitHub notifications");
        Require(GitHubSource.Request(2, 1).ArgumentList[^1] == "/notifications?all=false&per_page=1&page=2",
            "small live fixture can exercise the next page");
        var first = GitHubSource.ParsePage("""
            HTTP/2.0 200 OK
            Link: <https://api.github.com/notifications?page=2>; rel="next"
            Link: <https://api.github.com/notifications?page=2>; rel="last"
            X-Poll-Interval: 120

            [
              null,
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
        int requested = 0;
        var capped = await GitHubSource.ReadPages((page, _) =>
        {
            Require(page == ++requested && page <= 10, "next page is sequential and bounded");
            return Task.FromResult(first);
        }, default);
        Require(capped.Truncated && requested == 10 && capped.Threads.Length == 3, "bounded pagination deduplicates repeated pages");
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

        string? BrowserKey(string url) => GitHubMatch.ForToast("MSEdge", "Microsoft Edge", url);
        Require(BrowserKey("https://github.com/search?q=" + link) is null &&
            BrowserKey("https://github.com/explore?query=team/main#8") is null &&
            BrowserKey(link + "-notes") is null,
            "a nested reference or partial path is not a direct browser thread");
        Require(BrowserKey(link + "#discussion_r1") == "team/main#8" &&
            BrowserKey(link + "/files?diff=split") == "team/main#8" &&
            BrowserKey("https://github.com/team/main/issues/8?view=full") == "team/main#8" &&
            BrowserKey(link + "?next=https://github.com/team/other/issues/8") is null,
            "keep direct issue and pull links while rejecting ambiguous destinations");
        foreach (string wrong in new[] { "https://github.com/search?q=" + link, link + "-notes",
            link + "/../9", link + "/%2e%2e/89", "https://example.org/?next=" + link })
        {
            Require(BrowserKey(wrong) is null && BrowserKey("github.com · " + wrong) is null &&
                BrowserKey(wrong + " · github.com") is null,
                "site labels cannot turn a nested, partial or redirected path into a thread");
        }
        Require(BrowserKey("github.com · " + link + "/files") == "team/main#8" &&
            BrowserKey(link + "#discussion_r1 · github.com") == "team/main#8" &&
            BrowserKey("Review · " + link + " · github.com") == "team/main#8" &&
            BrowserKey("team/main#8 · github.com") == "team/main#8",
            "labeled direct URLs and unambiguous repository references remain eligible");
        Console.WriteLine("PASS #13 labeled browser notifications and normalized thread paths");
        Console.WriteLine("PASS #13 browser thread paths versus nested references");

        Require(GitHubMatch.ForToast("MSEdge", "Browser", link) == "team/main#8" &&
            GitHubMatch.ForToast("Microsoft.MicrosoftEdge_8wekyb3d8bbwe!MicrosoftEdge", "Browser", link) == "team/main#8" &&
            GitHubMatch.ForToast("Google.Chrome", "Chrome", link) == "team/main#8" &&
            GitHubMatch.ForToast("org.mozilla.firefox", "Firefox", link) == "team/main#8",
            "keep browser display names and common executable or package IDs");

        Require(GitHubMatch.ForToast("browser", "Microsoft Edge", "Slack · Alice: see " + link) is null &&
            GitHubMatch.ForToast("io.github.owner.chat", "Chat", link) is null &&
            GitHubMatch.ForToast("mail", "Outlook", "[team/main] Re: [other/main] same title (#3)") is null &&
            GitHubMatch.ForToast("mail", "Outlook", "[team/main] Revert “Test update (#12)” (#34)") is null &&
            GitHubMatch.ForToast("mail", "Outlook", "[team/main] Revert #12 (#34)") is null &&
            GitHubMatch.ForToast("browser", "Chrome", "github.com · team/main#8") == "team/main#8",
            "preserve chat forwards and ambiguous subjects, merge explicit GitHub origin");

        string? MailKey(string text) => GitHubMatch.ForToast("mail", "Outlook", text);
        foreach (var invalid in new[] { link + "-notes", link + "/../9", link + "/%2e%2e/89",
            "https://example.org/?next=" + link, "https://github.com/search?q=team/main#8",
            "https://github.com/search?q=" + link })
        {
            Require(GitHubMatch.ForToast("github", "GitHub", invalid) is null &&
                MailKey("notifications@github.com · " + invalid) is null &&
                MailKey("[team/main] Review (#8) · " + invalid) is null,
                "a trusted sender or matching subject cannot validate a nested or redirected destination");
        }
        Require(MailKey("notifications@github.com · <" + link + "#discussion_r1>") == "team/main#8" &&
            GitHubMatch.ForToast("github", "GitHub", "Review · " + link + "/files?diff=split") == "team/main#8",
            "keep standalone thread links in mail and direct GitHub notifications");
        Require(MailKey("NOTIFICATIONS@github.com · " + link) == "team/main#8" &&
            MailKey("<notifications@github.com> · team/main#8") == "team/main#8" &&
            MailKey("Re: [team/main] Update (#8) · " + link) == "team/main#8" &&
            MailKey("support@github.com · " + link) is null &&
            MailKey("notifications@github.community · " + link) is null &&
            MailKey("Re: [Planning] See team/main#8") is null &&
            MailKey("[team/main] Schedule · see changes (#8)") is null &&
            MailKey("[team/main] Update (#8) · see team/other#8") is null &&
            MailKey("notifications@github.com · team/main#8 and team/other#8") is null,
            "require a complete GitHub mail header and one unambiguous thread in the full toast");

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
                new("github", "GitHub", 3, clock.Now, link),
                new("mail", "Outlook", 4, clock.Now, "[team/main] Re: [other/main] one (#3)"),
                new("example.knowledge", "Knowledge Base", 5, clock.Now, link),
                new("EdgeNotificationHub", "Hub", 6, clock.Now, link)
            ];
            await alerts.TickAsync();
            alerts.SetGitHubThreads(inbox.Threads);
            Require(alerts.Badge == "通知 5" && alerts.Rows.All(r => r.Name != "GitHub") &&
                alerts.Rows.Any(r => r.Name == "Knowledge Base") && alerts.Rows.Any(r => r.Name == "Hub"),
                "a browser name embedded in another app name or ID must not hide a forwarded GitHub link");
            alerts.SetGitHubThreads([]);
            gh.Preview();
            Require(gh.Demo && gh.Groups.Length == 2 && alerts.Badge == "通知 6", "demo stays separate");
            gh.Stop();
            await VerifyGitHubSessions(board, win, clock, path);
        }
        finally { if (File.Exists(path)) File.Delete(path); }
        Console.WriteLine("PASS GitHub GET, filtering, pagination, grouping, safe issue/PR links, Windows dedup both orders and no task creation");
    }
}
