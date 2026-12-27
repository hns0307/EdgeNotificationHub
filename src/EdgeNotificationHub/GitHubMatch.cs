using System.Text.RegularExpressions;

namespace EdgeNotificationHub;

internal static class GitHubMatch
{
    // GitHub uses one number sequence for Issues and PRs in each repository.
    private const string Repo = @"(?<repo>[a-zA-Z0-9-]+/[a-zA-Z0-9._-]+)";
    private const string Number = @"(?<number>[1-9][0-9]{0,9})(?![a-zA-Z0-9_])";
    private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    private static readonly Regex Explicit = new(
        @"(?:https://github\.com/" + Repo + @"/(?:issues|pull)/|(?<![\w./-])" + Repo + @"#)" + Number,
        Options, TimeSpan.FromMilliseconds(40));
    private static readonly Regex Mail = new(@"\[" + Repo + @"\].{0,300}?\(#" + Number + @"\)",
        Options, TimeSpan.FromMilliseconds(40));
    private static readonly Regex MailRepository = new(@"\[" + Repo + @"\]", Options, TimeSpan.FromMilliseconds(40));

    private static readonly Regex Mention = new(@"#" + Number, Options, TimeSpan.FromMilliseconds(40));
    private static readonly Regex Sender = new(@"^github(?:$|[ .!_])", Options, TimeSpan.FromMilliseconds(40));
    private static readonly Regex MailClient = new(@"Outlook|Thunderbird|WindowsCommunicationsApps|Gmail|邮件",
        Options, TimeSpan.FromMilliseconds(40));
    // Match browser tokens in display names and dotted package IDs. "Knowledge"
    // and "EdgeNotificationHub" also contain Edge but cannot establish a web origin.
    private static readonly Regex Browser = new(
        @"(?<![a-z0-9])(?:Chrome|(?:MS|Microsoft)?Edge|Firefox|Brave|Vivaldi)(?![a-z0-9])|浏览器",
        Options, TimeSpan.FromMilliseconds(40));

    internal static string? ForToast(string appId, string name, string text)
    {
        string source = name + " " + appId;
        // An unrelated application may have a reverse-domain ID such as io.github.owner.chat.
        if (Sender.IsMatch(name) || Sender.IsMatch(appId)) return Identify(text);
        if (MailClient.IsMatch(source)) return Identify(text, requireMailHeader: true);
        return Browser.IsMatch(source) && IsGitHubBrowserText(text) ? Identify(text) : null;
    }

    // WindowsToastReader joins text elements with " · ". Only the first one is
    // evidence of origin. A forwarded link or address in the body is not.
    private static bool IsGitHubMailHeader(string text)
    {
        int split = text.IndexOf(" · ", StringComparison.Ordinal);
        string header = (split < 0 ? text : text[..split]).Trim();
        const string sender = "notifications@github.com";
        if (header.Equals(sender, StringComparison.OrdinalIgnoreCase) ||
            header.Equals($"<{sender}>", StringComparison.OrdinalIgnoreCase) ||
            header.EndsWith($" <{sender}>", StringComparison.OrdinalIgnoreCase))
            return true;
        if (header.StartsWith("Re:", StringComparison.OrdinalIgnoreCase))
            header = header[3..].TrimStart();
        return Mail.Match(header) is { Success: true, Index: 0 } subject && subject.Length == header.Length;
    }

    // A browser can also be the host for chat. A link embedded in prose
    // is insufficient evidence that the notification came from GitHub.
    private static bool IsGitHubBrowserText(string text)
    {
        if (text.Length > 8192) return false;
        string value = text.Trim();
        if (value.StartsWith("github.com · ", StringComparison.OrdinalIgnoreCase) ||
            value.EndsWith(" · github.com", StringComparison.OrdinalIgnoreCase))
        {
            // A site label permits text such as owner/repo#8, but cannot turn
            // a search result or a nested link into a direct thread URL.
            return value.Split(" · ", StringSplitOptions.TrimEntries)
                .All(part => !part.Contains("://", StringComparison.Ordinal) || IsThreadUrl(part));
        }
        return IsThreadUrl(value);
    }

    private static bool IsThreadUrl(string value)
    {
        const string origin = "https://github.com";
        if (!value.StartsWith(origin + "/", StringComparison.OrdinalIgnoreCase) ||
            value.Any(char.IsWhiteSpace) || !Uri.TryCreate(value, UriKind.Absolute, out var uri)) return false;
        try
        {
            var match = Explicit.Match(value);
            if (!match.Success || match.Index != 0 ||
                (match.Length < value.Length && value[match.Length] is not ('/' or '?' or '#'))) return false;
            // Compare the actual destination after resolving dot segments,
            // including encoded ones. /issues/8/../89 belongs to #89.
            var thread = value.AsSpan(origin.Length, match.Length - origin.Length);
            var path = uri.AbsolutePath.AsSpan();
            return path.StartsWith(thread, StringComparison.Ordinal) &&
                (path.Length == thread.Length || path[thread.Length] == '/');
        }
        catch (RegexMatchTimeoutException) { return false; }
    }

    internal static string? Identify(string text, bool requireMailHeader = false)
    {
        if (text.Length > 8192) return null;
        try
        {
            if (requireMailHeader && !IsGitHubMailHeader(text)) return null;
            // Direct GitHub and mail senders can also quote a search result,
            // nested URL or path resolving to a different thread. Never extract
            // a shorter thread prefix from such a token as dedup evidence.
            if (text.Contains("://", StringComparison.Ordinal))
            {
                foreach (string token in text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
                {
                    if (!token.Contains("://", StringComparison.Ordinal) || !Explicit.IsMatch(token)) continue;
                    var url = token.Length >= 2 && token[0] == '<' && token[^1] == '>' ? token[1..^1] : token;
                    if (!IsThreadUrl(url)) return null;
                }
            }
            var keys = Explicit.Matches(text).Concat(Mail.Matches(text))
                .Select(m => m.Groups["repo"].Value + "#" + m.Groups["number"].Value)
                .Distinct(StringComparer.OrdinalIgnoreCase).Take(2).ToArray();
            if (keys.Length != 1) return null;
            // A subject can quote another "[owner/repo]" or "(#123)" before its own reference.
            int separator = keys[0].LastIndexOf('#');
            string repo = keys[0][..separator], number = keys[0][(separator + 1)..];
            return MailRepository.Matches(text).All(m => repo.Equals(m.Groups["repo"].Value, StringComparison.OrdinalIgnoreCase))
                && Mention.Matches(text).All(m => m.Groups["number"].Value == number) ? keys[0] : null;
        }
        catch (RegexMatchTimeoutException) { return null; }
    }
}
