using System.Diagnostics;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;

namespace EdgeNotificationHub;

internal sealed record RepositoryGroup(string Name, GitHubThread[] Items)
{
    public string DisplayName => Name;
    public string Amount => $"{Items.Length} 条";
    public GitHubThread[] Entries => Items;
}

internal sealed partial class GitHubViewModel(IGitHubSource source, NotificationCenter notifications, TimeProvider clock)
    : ObservableObject
{
    private DateTimeOffset next;
    private CancellationTokenSource? request;
    private bool active;
    [ObservableProperty] private bool open;
    [ObservableProperty] private bool demo;
    [ObservableProperty] private bool canRead = true;
    [ObservableProperty] private bool canStop;
    [ObservableProperty] private string summary = "未开启";
    [ObservableProperty] private string subtitle = "Issue 与 PR";
    [ObservableProperty] private string status = "使用本机 GitHub CLI 的已有授权。只读获取未读 Issue 和 PR，点击标题打开原网页。";
    [ObservableProperty] private string readLabel = "开始读取";
    [ObservableProperty] private string updated = "";
    [ObservableProperty] private RepositoryGroup[] groups = [];

    public bool CanPreview => !CanStop;
    partial void OnCanStopChanged(bool value) => OnPropertyChanged(nameof(CanPreview));

    internal async Task RefreshAsync(bool manual, CancellationToken lifetime)
    {
        if (lifetime.IsCancellationRequested || request is not null || (!active && !manual)) return;
        var now = clock.GetUtcNow();
        if (now < next)
        {
            if (manual) Status = $"按刷新间隔，请在 {next.ToLocalTime():HH:mm:ss} 后重试";
            return;
        }
        active = true;
        Demo = false;
        CanRead = false;
        CanStop = true;
        ReadLabel = "刷新";
        Status = "正在读取 GitHub 通知…";
        using var run = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
        request = run;
        run.CancelAfter(TimeSpan.FromSeconds(30));
        try
        {
            var result = await Task.Run(() => source.ReadAsync(run.Token), run.Token);
            run.Token.ThrowIfCancellationRequested();
            var received = clock.GetUtcNow();
            next = received.AddSeconds(Math.Max(60, result.PollSeconds));
            Updated = $"更新于 {received.ToLocalTime():MM-dd HH:mm:ss}";
            Display(result.Threads);
            Status = result.Truncated ? "仅显示前 500 条通知中的未读 Issue 和 PR" :
                Groups.Length == 0 ? "没有未读的 Issue 或 PR" : "点击标题在默认浏览器中打开";
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested || !active) { }
        catch (FileNotFoundException) { Failed("缺少 tools/gh.exe，请检查发布目录", false); }
        catch (UnauthorizedAccessException) { Failed("GitHub CLI 未授权或访问受限，请确认 github.com 登录状态和通知权限", false); }
        catch (Exception ex)
        {
            Failed(ex is OperationCanceledException ? "读取超时，稍后自动重试" :
                "暂时无法读取。请检查网络或 GitHub CLI 授权，稍后自动重试", true);
        }
        finally
        {
            request = null;
            CanRead = true;
        }
    }

    private void Failed(string message, bool retry)
    {
        active = retry;
        CanStop = retry;
        next = retry ? clock.GetUtcNow().AddMinutes(2) : default;
        ReadLabel = retry ? "刷新" : "重试";
        Display([]);
        Summary = "暂不可用";
        Subtitle = retry ? "稍后重试" : "检查授权";
        Updated = "";
        Status = message;
    }

    internal void Stop()
    {
        active = false;
        request?.Cancel();
        CanStop = Demo = false;
        CanRead = request is null;
        Display([]);
        Updated = "";
        Summary = "未开启";
        Subtitle = "Issue 与 PR";
        Status = "已停止读取，已清除本次 GitHub 列表";
        ReadLabel = "开始读取";
    }

    internal void Preview()
    {
        if (CanStop) return;
        Demo = CanStop = true;
        CanRead = false;
        Display([
            new("1", "cli/cli", 1, true, "交互式 PR 列表", default),
            new("2", "cli/cli", 10000, false, "仓库派生设置", default),
            new("3", "dotnet/wpf", 1, false, "资源名称的写法", default)
        ]);
        Status = "演示数据 · 点击可查看公开示例，未读取个人通知";
    }

    private void Display(GitHubThread[] items)
    {
        Groups = items.GroupBy(t => t.Repository, StringComparer.OrdinalIgnoreCase)
            .Select(g => new RepositoryGroup(g.Key, g.ToArray())).ToArray();
        Summary = Demo ? $"{items.Length} 条演示" : $"{items.Length} 条未读";
        Subtitle = $"{Groups.Length} 个仓库";
        notifications.SetGitHubThreads(Demo ? [] : items);
    }

    internal void OpenOriginal(GitHubThread item, Action<Uri>? launch = null)
    {
        if (!Groups.Any(g => g.Items.Contains(item))) return;
        try
        {
            if (launch is not null) launch(item.Link);
            else Process.Start(new ProcessStartInfo(item.Link.AbsoluteUri) { UseShellExecute = true });
        }
        catch (Exception) { Status = "无法打开链接，请检查默认浏览器"; }
    }
}
