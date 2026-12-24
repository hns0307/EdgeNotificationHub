using System.Net.Http;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using Windows.ApplicationModel;

namespace EdgeNotificationHub;

internal enum ReleaseKind { Unknown, Portable, Setup, Msix }
internal sealed record HubRelease(string Version, string NotesUrl, string? DownloadUrl, string Message, bool Prerelease = false);
internal sealed record ReleaseResult(HubRelease? Update, string Message, TimeSpan? RetryAfter = null)
{
    internal bool Failed { get; init; }
}

internal static class ReleaseSource
{
    private const string Repository = "hns0307/EdgeNotificationHub";
    private const string Releases = $"https://github.com/{Repository}/releases";
    private static readonly HttpClient PublicClient = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
    {
        Timeout = TimeSpan.FromSeconds(12), MaxResponseContentBufferSize = 4 * 1024 * 1024
    };
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };
    private sealed record Asset(string? Name, string? BrowserDownloadUrl, string? State, long Size);
    private sealed record Entry(string? TagName, bool? Draft, bool? Prerelease, Asset?[]? Assets);

    internal static string CurrentVersion
    {
        get
        {
            if (OperatingSystem.IsWindows() && WindowsToastReader.ForCurrentPackage() is not null)
                return PackageVersion();
            var assembly = typeof(ReleaseSource).Assembly;
            return assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0]
                ?? assembly.GetName().Version!.ToString();
        }
    }

    private static string PackageVersion()
    {
        var v = Package.Current.Id.Version;
        return $"{v.Major}.{v.Minor}.{v.Build}.{v.Revision}";
    }

    private sealed record Tag(string Label, Version Number, string[] Suffix, bool Prerelease) : IComparable<Tag>
    {
        private static readonly Regex Pattern = new(
            @"\A(?:windows-assets-v|v)?(?<label>(?<number>[0-9]+\.[0-9]+\.[0-9]+(?:\.[0-9]+)?)(?:-(?<suffix>[0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*))?)\z",
            RegexOptions.NonBacktracking);

        internal static Tag? Parse(string value, bool preview = false)
        {
            if (value.Length > 100) return null;
            var match = Pattern.Match(value);
            string core = match.Groups["number"].Value;
            if (!match.Success || !Version.TryParse(core, out var number)) return null;
            // Windows package revisions are significant. A missing revision means zero.
            if (number.Revision < 0) number = new(number.Major, number.Minor, number.Build, 0);
            string[] suffix = match.Groups["suffix"].Value.Split('.', StringSplitOptions.RemoveEmptyEntries);
            if (core.Split('.').Concat(suffix).Any(s => s.Length > 1 && s[0] == '0' && s.All(char.IsAsciiDigit)))
                return null;
            return new(match.Groups["label"].Value, number, suffix, preview || suffix.Length > 0);
        }

        public int CompareTo(Tag? other)
        {
            if (other is null) return 1;
            int order = Number.CompareTo(other.Number);
            if (order != 0) return order;
            if (Prerelease != other.Prerelease) return Prerelease ? -1 : 1;
            // SemVer numeric identifiers compare numerically, even when larger than Int32.
            for (int i = 0; i < Math.Min(Suffix.Length, other.Suffix.Length); i++)
            {
                string a = Suffix[i], b = other.Suffix[i];
                bool numeric = a.All(char.IsAsciiDigit);
                if (numeric != b.All(char.IsAsciiDigit)) return numeric ? -1 : 1;
                if (numeric && a.Length != b.Length) return a.Length.CompareTo(b.Length);
                order = string.CompareOrdinal(a, b);
                if (order != 0) return order;
            }
            return Suffix.Length.CompareTo(other.Suffix.Length);
        }
    }

    internal static async Task<ReleaseResult> CheckAsync(string currentVersion, ReleaseKind kind,
        CancellationToken token, HttpClient? client = null, bool includePrereleases = false)
    {
        token.ThrowIfCancellationRequested();
        if (Tag.Parse(currentVersion.Split('+')[0]) is not { } current)
            return new(null, "无法识别本地版本。") { Failed = true };
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get,
                $"https://api.github.com/repos/{Repository}/releases?per_page=100");
            request.Headers.UserAgent.ParseAdd("EdgeNotificationHub");
            request.Headers.Accept.ParseAdd("application/vnd.github+json");
            using var response = await (client ?? PublicClient).SendAsync(request, token).ConfigureAwait(false);
            GitHubFailure.Check((int)response.StatusCode, response.Headers.ToString());
            var bytes = await response.Content.ReadAsByteArrayAsync(token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            var entries = JsonSerializer.Deserialize<Entry?[]>(bytes, Json) ?? throw new JsonException();
            Tag best = current;
            HubRelease? update = null;
            foreach (var entry in entries)
            {
                if (entry?.Draft is null || entry.Prerelease is null || entry.TagName is null) throw new JsonException();
                if (entry.Draft.Value || Tag.Parse(entry.TagName, entry.Prerelease.Value) is not { } tag ||
                    (tag.Prerelease && !includePrereleases) || tag.CompareTo(best) <= 0) continue;
                best = tag;
                update = SelectAsset(entry, tag, kind);
            }
            return new(update, update?.Message ?? (includePrereleases ? "暂无更新。" : "暂无更新的正式版。"));
        }
        catch (GitHubFailure e) when (e.Problem == GitHubProblem.RateLimit)
        {
            return new(null, "GitHub 限流，请稍后再试。", TimeSpan.FromSeconds(e.Delay)) { Failed = true };
        }
        catch (JsonException)
        {
            return new(null, "无法解析 GitHub 发布信息。") { Failed = true };
        }
        catch (Exception e) when (e is HttpRequestException or GitHubFailure ||
            e is OperationCanceledException && !token.IsCancellationRequested)
        {
            return new(null, "无法获取 GitHub 发布信息，请稍后再试。") { Failed = true };
        }
    }

    private static HubRelease SelectAsset(Entry entry, Tag tag, ReleaseKind kind)
    {
        // Never open arbitrary URLs supplied in release metadata, including a release's html_url.
        string notes = $"{Releases}/tag/{entry.TagName}";
        string? Download(string suffix)
        {
            string name = $"EdgeNotificationHub-{tag.Label}-{suffix}";
            string url = $"{Releases}/download/{entry.TagName}/{name}";
            return entry.Assets?.Any(a => a is { State: "uploaded", Size: > 0 } &&
                a.Name == name && a.BrowserDownloadUrl == url) == true ? url : null;
        }
        var (url, description) = kind switch
        {
            ReleaseKind.Msix => (Download("x64-signed.msix"), "标注已签名的 x64 MSIX 通知版"),
            ReleaseKind.Setup => (Download("Setup-x64.exe"), "x64 普通安装版"),
            ReleaseKind.Portable => (Download("win-x64-simple.zip"), "x64 便携版"),
            _ => (null, null)
        };
        string message;
        if (description is null) message = "无法确认当前安装类型，仅提供发布说明。";
        else if (url is not null) message = $"提供 {description}，安装前请核对发布者与签名。";
        else if (kind == ReleaseKind.Msix && Download("x64-unsigned.msix") is not null)
            message = "通知版仅有未签名的 MSIX，无法直接更新。";
        else message = $"此版本缺少 {description}。";
        return new(tag.Label, notes, url, message, tag.Prerelease);
    }
}
