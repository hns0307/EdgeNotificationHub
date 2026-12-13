using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.RegularExpressions;

namespace EdgeNotificationHub;

internal enum GitHubProblem { Login, Scope, RateLimit, Redirect, UnsupportedToken }
internal sealed class GitHubFailure(GitHubProblem problem, int delay = 0) : Exception
{
    internal GitHubProblem Problem => problem;
    internal int Delay => delay;

    internal static void Check(int status, string headers)
    {
        if (status == 401) throw new GitHubFailure(GitHubProblem.Login);
        if (status is 403 or 429)
        {
            var retry = Regex.Match(headers, @"(?im)^Retry-After:\s*(\d+)");
            if (status == 429 || retry.Success || Regex.IsMatch(headers, @"(?im)^X-RateLimit-Remaining:\s*0\b"))
            {
                var reset = Regex.Match(headers, @"(?im)^X-RateLimit-Reset:\s*(\d+)");
                long delay = int.TryParse(retry.Groups[1].Value, out int seconds) ? seconds :
                    long.TryParse(reset.Groups[1].Value, out long epoch) ? epoch - DateTimeOffset.UtcNow.ToUnixTimeSeconds() : 120;
                throw new GitHubFailure(GitHubProblem.RateLimit, (int)Math.Clamp(delay, 60, 86400));
            }
            throw new GitHubFailure(GitHubProblem.Scope);
        }
        if (status is >= 300 and < 400) throw new GitHubFailure(GitHubProblem.Redirect);
        if (status != 200) throw new HttpRequestException();
    }
}

internal sealed class GitHubRestSource(string secret, HttpClient? transport = null) : IGitHubSource
{
    private static readonly HttpClient Client = new(new HttpClientHandler
    {
        AllowAutoRedirect = false, UseCookies = false
    }) { MaxResponseContentBufferSize = 8 * 1024 * 1024 };

    public Task<GitHubInbox> ReadAsync(CancellationToken token) => GitHubSource.ReadPages(ReadPage, token);

    private async Task<GitHubPage> ReadPage(int page, CancellationToken token)
    {
        if (!Regex.IsMatch(secret, @"\Aghp_[a-zA-Z0-9_]{20,250}\z"))
            throw new GitHubFailure(GitHubProblem.UnsupportedToken);
        using var request = new HttpRequestMessage(HttpMethod.Get,
            $"https://api.github.com/notifications?all=false&per_page=50&page={page}");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", secret);
        request.Headers.UserAgent.ParseAdd("EdgeNotificationHub/0.5.3");
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        using var response = await (transport ?? Client).SendAsync(request, token).ConfigureAwait(false);
        var headers = response.Headers.ToString();
        GitHubFailure.Check((int)response.StatusCode, headers);
        bool more = response.Headers.TryGetValues("Link", out var links) &&
            links.Any(link => link.Contains("rel=\"next\"", StringComparison.OrdinalIgnoreCase));
        int interval = response.Headers.TryGetValues("X-Poll-Interval", out var values) &&
            int.TryParse(values.FirstOrDefault(), out var seconds) ? Math.Max(60, seconds) : 60;
        return GitHubSource.ParseBody(await response.Content.ReadAsStringAsync(token).ConfigureAwait(false), more, interval);
    }
}
