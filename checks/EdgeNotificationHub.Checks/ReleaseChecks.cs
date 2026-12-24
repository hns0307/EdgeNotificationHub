using System.Net;
using System.Net.Http;
using System.Text.Json;
using EdgeNotificationHub;

internal static partial class Program
{
    private sealed class MockReleases : HttpMessageHandler
    {
        internal string Body = "[]";
        internal HttpStatusCode Status = HttpStatusCode.OK;
        internal bool Offline;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Require(request.Method == HttpMethod.Get && request.Content is null && request.Headers.Authorization is null &&
                request.Headers.UserAgent.Count > 0 &&
                request.RequestUri!.AbsoluteUri == "https://api.github.com/repos/hns0307/EdgeNotificationHub/releases?per_page=100",
                "only query public releases, never fetch pages or attachments");
            if (Offline) throw new HttpRequestException("private diagnostic");
            var response = new HttpResponseMessage(Status) { Content = new StringContent(Body) };
            if (Status == HttpStatusCode.TooManyRequests) response.Headers.Add("Retry-After", "300");
            return Task.FromResult(response);
        }
    }

    private static async Task VerifyReleases()
    {
        using var transport = new MockReleases();
        using var client = new HttpClient(transport);
        Task<ReleaseResult> Check(string current = "0.5.5", ReleaseKind kind = ReleaseKind.Portable, bool preview = false) =>
            ReleaseSource.CheckAsync(current, kind, default, client, preview);
        const string root = "https://github.com/hns0307/EdgeNotificationHub/releases";
        const string tag = "windows-assets-v0.5.10";
        static object Entry(string tag_name, bool prerelease = false, bool draft = false, object[]? assets = null) =>
            new { tag_name, prerelease, draft, assets, html_url = "https://example.invalid/" };
        static object Asset(string suffix, string? url = null, string state = "uploaded", int size = 1)
        {
            string name = "EdgeNotificationHub-0.5.10-" + suffix;
            return new { name, size, state, browser_download_url = url ?? $"{root}/download/{tag}/{name}" };
        }
        void Set(params object[] entries) => transport.Body = JsonSerializer.Serialize(entries);

        Require(await Check() is { Failed: false, Update: null }, "empty release list");
        Require((await Check("development")).Failed, "unknown local revision cannot select downloads");
        Set(Entry("v0.5.6", draft: true), Entry("windows-assets-v0.5.5"), Entry("v0.5.4.8"), Entry("v2.0.0/../../other"),
            Entry("v00.9.0"), Entry("v0.9.0-beta.02"),
            Entry("windows-assets-v0.6.0", prerelease: true), Entry("v0.5.7-beta.2"));
        Require((await Check("0.5.5.1+local")).Update is null && (await Check("0.5.5.0")).Update is null,
            "stable channel skips drafts, previews, malformed tags and older or equal revisions");
        Require((await Check(preview: true)).Update is { Version: "0.6.0", Prerelease: true }, "preview flag without suffix");
        Set(Entry("v0.5.6-rc.10"), Entry("v0.5.6-rc.2"));
        Require((await Check("0.5.6-rc.3", preview: true)).Update?.Version == "0.5.6-rc.10", "numeric preview order");
        Set(Entry("v0.5.6"), Entry("v0.5.6-rc.10"));
        Require((await Check("0.5.6-rc.10", preview: true)).Update is { Prerelease: false }, "stable supersedes candidate");
        Set(Entry("v0.5.5.2"));
        Require((await Check("0.5.5.1")).Update?.Version == "0.5.5.2", "newer revision");

        Set(Entry(tag, assets: [Asset("Setup-x64.exe"), Asset("win-x64-simple.zip"), Asset("x64-unsigned.msix")]),
            Entry("v0.5.9"));
        foreach (var (kind, file) in new[] { (ReleaseKind.Portable, "win-x64-simple.zip"), (ReleaseKind.Setup, "Setup-x64.exe") })
        {
            var result = (await Check(kind: kind)).Update;
            Require(result?.Version == "0.5.10" && result.NotesUrl == $"{root}/tag/{tag}" &&
                result.DownloadUrl == $"{root}/download/{tag}/EdgeNotificationHub-0.5.10-{file}",
                "only a matching x64 asset and fixed release page");
        }
        var msix = (await Check(kind: ReleaseKind.Msix)).Update;
        Require(msix is { DownloadUrl: null } && msix.Message.Contains("未签名"), "unsigned MSIX is not an upgrade");
        Require((await Check(kind: ReleaseKind.Unknown)).Update is { DownloadUrl: null } unknown &&
            unknown.Message.Contains("无法确认"), "unknown installation only offers release notes");
        Set(Entry(tag, assets: [Asset("x64-unsigned.msix"), Asset("x64-signed.msix")]));
        Require((await Check(kind: ReleaseKind.Msix)).Update?.DownloadUrl?.EndsWith("-x64-signed.msix") == true &&
            (await Check()).Update is { DownloadUrl: null }, "MSIX is not a fallback for missing ZIP");

        const string good = $"{root}/download/{tag}/EdgeNotificationHub-0.5.10-Setup-x64.exe";
        foreach (string bad in new[] { good.Replace("https:", "http:"), good.Replace("github.com", "github.com@other.invalid"),
            good.Replace("hns0307", "other"), good.Replace(tag, "v0.5.1"), good + "?download=1", good + "/../other.exe" })
        {
            Set(Entry(tag, assets: [Asset("Setup-x64.exe", bad), Asset("Setup-arm64.exe"),
                Asset("Setup-x64.exe", state: "starter"), Asset("Setup-x64.exe", size: 0)]));
            Require((await Check(kind: ReleaseKind.Setup)).Update is { DownloadUrl: null }, "reject unsafe or unavailable assets");
        }
        foreach (string body in new[] { "invalid", "null", "{}", "[{}]" })
        {
            transport.Body = body;
            Require(await Check() is { Failed: true, Update: null }, "malformed release response");
        }
        transport.Body = "[]";
        transport.Status = HttpStatusCode.Found;
        Require((await Check()).Failed, "release lookup refuses redirects");
        transport.Status = HttpStatusCode.TooManyRequests;
        Require((await Check()).RetryAfter == TimeSpan.FromMinutes(5), "release rate limit");
        transport.Offline = true;
        var offline = await Check();
        Require(offline.Failed && !offline.Message.Contains("private"), "release failure keeps diagnostics private");
        try
        {
            await ReleaseSource.CheckAsync("0.5.5", ReleaseKind.Portable, new CancellationToken(true), client);
            throw new InvalidOperationException("release lookup must respect cancellation");
        }
        catch (OperationCanceledException) { }
        Console.WriteLine("PASS GitHub release channels, versions, downloads and failures");
    }
}
