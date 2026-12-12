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

    private static readonly Regex Sender = new(@"(?:^|[^a-z0-9])github(?:$|[^a-z0-9])", Options, TimeSpan.FromMilliseconds(40));
    private static readonly Regex MailClient = new(@"Outlook|Thunderbird|WindowsCommunicationsApps|Gmail|邮件",
        Options, TimeSpan.FromMilliseconds(40));
    private static readonly Regex Browser = new(@"Chrome|Edge|Firefox|Brave|Vivaldi|浏览器",
        Options, TimeSpan.FromMilliseconds(40));

    internal static string? ForToast(string appId, string name, string text)
    {
        string source = name + " " + appId;
        if (Sender.IsMatch(source) ||
            (MailClient.IsMatch(source) && (text.Contains("@github.com", StringComparison.OrdinalIgnoreCase) ||
                text.StartsWith('[') || text.StartsWith("Re: [", StringComparison.OrdinalIgnoreCase))) ||
            (Browser.IsMatch(source) && text.Contains("github.com", StringComparison.OrdinalIgnoreCase)))
            return Identify(text);
        return null;
    }

    internal static string? Identify(string text)
    {
        if (text.Length > 8192) return null;
        try
        {
            var keys = Explicit.Matches(text).Concat(Mail.Matches(text))
                .Select(m => m.Groups["repo"].Value + "#" + m.Groups["number"].Value)
                .Distinct(StringComparer.OrdinalIgnoreCase).Take(2).ToArray();
            return keys.Length == 1 ? keys[0] : null;
        }
        catch (RegexMatchTimeoutException) { return null; }
    }
}
