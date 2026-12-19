using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using EdgeNotificationHub;

internal static partial class Program
{
    private const string NewRelease = """[{"tag_name":"v99.1.0","prerelease":false,"draft":false,"assets":[]}]""";

    private static async Task CheckUpdatePolicy()
    {
        var path = Path.Combine(Path.GetTempPath(), $"hub-update-{Guid.NewGuid():N}.db");
        var clock = new TestClock();
        using var feed = new MockReleases { Body = NewRelease };
        using var client = new HttpClient(feed);
        var store = new LayoutStore(path);
        UpdateViewModel Load()
        {
            var doc = store.Read();
            return new(doc.Updates, clock, () => store.Save(doc));
        }
        try
        {
            var updates = Load();
            Require(updates.Automatic && !updates.IncludePrereleases, "default to automatic stable checks");
            await updates.CheckAsync(false, default, client);
            Require(updates.ShowReminder && updates.AvailableVersion == "99.1.0" && !updates.CanDownload,
                "missing package shows notes without download");
            Require(store.Read().Updates.ShownVersion is null, "hidden login window has not displayed anything");
            updates.RememberShown();
            Require(!JsonSerializer.Serialize(store.Read().Updates).Contains("https:"), "never restore launch URLs from layout");
            updates = Load();
            await updates.CheckAsync(false, default, client);
            Require(!updates.HasUpdate, "restart respects daily interval");
            clock.Now = clock.Now.AddDays(1);
            await updates.CheckAsync(false, default, client);
            Require(updates.HasUpdate && !updates.ShowReminder, "no repeated banner for a seen version");
            feed.Body = NewRelease.Replace("99.1", "99.2");
            clock.Now = clock.Now.AddDays(1);
            await updates.CheckAsync(false, default, client);
            Require(updates.ShowReminder && updates.AvailableVersion == "99.2.0", "new version is independent");
            updates.RememberShown();
            updates.Dismiss(later: true);
            updates = Load();
            clock.Now = clock.Now.AddHours(23);
            await updates.CheckAsync(false, default, client);
            Require(!updates.ShowReminder, "snooze survives restart");
            await updates.CheckAsync(true, default, client);
            Require(updates.HasUpdate && !updates.ShowReminder, "manual review during snooze");
            clock.Now = clock.Now.AddHours(1);
            await updates.CheckAsync(false, default, client);
            Require(updates.ShowReminder, "explicitly requested reminder");
            updates.RememberShown();
            updates.Dismiss(later: false);
            clock.Now = clock.Now.AddDays(1);
            await updates.CheckAsync(false, default, client);
            Require(!updates.ShowReminder && updates.HasUpdate, "review does not rearm the reminder");

            updates.Automatic = false;
            updates.IncludePrereleases = true;
            updates = Load();
            clock.Now = clock.Now.AddDays(2);
            feed.Body = NewRelease.Replace("\"prerelease\":false", "\"prerelease\":true");
            await updates.CheckAsync(false, default, client);
            Require(!updates.HasUpdate && !updates.Automatic && updates.IncludePrereleases, "disabled across restarts");
            await updates.CheckAsync(true, default, client);
            Require(updates.AvailableVersion.Contains("预发布") && !updates.ShowReminder, "explicit preview query without banner");
            clock.Now = clock.Now.AddMinutes(1);
            feed.Status = HttpStatusCode.TooManyRequests;
            await updates.CheckAsync(true, default, client);
            Require(updates.Status.Contains("限流") && updates.HasUpdate, "throttled query retains last known update");
            updates = Load();
            feed.Status = HttpStatusCode.OK;
            clock.Now = clock.Now.AddMinutes(4);
            await updates.CheckAsync(true, default, client);
            Require(!updates.HasUpdate && updates.Status.Contains("重试"), "rate limit persists across restarts");
            clock.Now = clock.Now.AddMinutes(1);
            feed.Offline = true;
            await updates.CheckAsync(true, default, client);
            Require(updates.CanCheck && !updates.ShowReminder && !updates.Status.Contains("private"),
                "offline recovery has no intrusive failure or leaked diagnostics");
        }
        finally { File.Delete(path); }
        Console.WriteLine("PASS release reminders, profile persistence, channel choice and rate limits");
    }
}
