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
    private IGitHubSource? direct;
    private DateTimeOffset blockedUntil;
    private GitHubVault? vault;
    private string? pendingSave;
    [ObservableProperty] private string storage = "此布局仅在本次连接使用令牌。";
    public string StopLabel => Saved ? "停止并清除授权" : "停止";
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StopLabel))]
    private bool saved;
    [ObservableProperty] private bool clearPending;

    internal Task RestoreAsync(GitHubVault store, CancellationToken lifetime,
        System.Net.Http.HttpClient? testClient = null)
    {
        vault = store;
        Storage = "验证成功后由 Windows 为当前用户加密保存，下次启动自动连接。";
        try
        {
            var credential = store.Load();
            if (credential is null) return Task.CompletedTask;
            Saved = true;
            Storage = "已加密保存 · 启动自动连接";
            return ConnectAsync(credential, lifetime, testClient, restoring: true);
        }
        catch (Exception)
        {
            ClearPending = true;
            Storage = "无法解密，请清除本机授权后重新连接。";
            return Task.CompletedTask;
        }
    }

    private void ClearSaved()
    {
        if (vault is null) return;
        try
        {
            vault.Clear();
            ClearPending = false;
            Saved = false;
            Storage = "验证成功后由 Windows 为当前用户加密保存，下次启动自动连接。";
        }
        catch (Exception)
        {
            ClearPending = true;
            Storage = "清除失败，下次启动可能仍会连接。请重试。";
        }
    }

    internal void Forget()
    {
        Stop();
        ClearSaved();
    }

    private void SaveVerified()
    {
        if (vault is null || pendingSave is null) return;
        try
        {
            vault.Save(pendingSave);
            Saved = true;
            Storage = "已加密保存 · 启动自动连接";
            ClearPending = false;
            pendingSave = null;
        }
        catch (Exception) { Storage = "保存失败，本次仍可用，将在刷新时重试。"; }
    }

    internal Task ConnectAsync(string value, CancellationToken lifetime, System.Net.Http.HttpClient? testClient = null, bool restoring = false)
    {
        if (request is not null || active || Demo || lifetime.IsCancellationRequested) return Task.CompletedTask;
        if (string.IsNullOrWhiteSpace(value)) { Status = "请在密码框填入 GitHub 经典令牌，或选择本机 CLI。"; return Task.CompletedTask; }
        if (clock.GetUtcNow() < blockedUntil) { Status = $"请求限流，请在 {blockedUntil.ToLocalTime():HH:mm:ss} 后重试"; return Task.CompletedTask; }
        if (!restoring && vault is not null) pendingSave = value.Trim();
        direct = new GitHubRestSource(value.Trim(), testClient);
        next = default;
        return RefreshAsync(true, lifetime);
    }
    [ObservableProperty] private bool open;
    [ObservableProperty] private bool demo;
    [ObservableProperty] private bool canRead = true;
    [ObservableProperty] private bool canStop;
    [ObservableProperty] private string summary = "未开启";
    [ObservableProperty] private string subtitle = "Issue 与 PR";
    [ObservableProperty] private string status = "直连不需要安装 GitHub CLI。仅查询未读 Issue 和 PR，点击标题打开原网页。";
    [ObservableProperty] private string readLabel = "使用本机 CLI";
    [ObservableProperty] private string updated = "";
    [ObservableProperty] private RepositoryGroup[] groups = [];

    public bool CanPreview => !CanStop && !ClearPending;
    partial void OnClearPendingChanged(bool value) => OnPropertyChanged(nameof(CanPreview));
    partial void OnCanStopChanged(bool value) => OnPropertyChanged(nameof(CanPreview));

    internal async Task RefreshAsync(bool manual, CancellationToken lifetime)
    {
        if (ClearPending || lifetime.IsCancellationRequested || request is not null || (!active && !manual)) return;
        var now = clock.GetUtcNow();
        if (now < blockedUntil) { if (manual) Status = $"请求限流，请在 {blockedUntil.ToLocalTime():HH:mm:ss} 后重试"; return; }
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
            var selected = direct ?? source;
            var result = await Task.Run(() => selected.ReadAsync(run.Token), run.Token);
            run.Token.ThrowIfCancellationRequested();
            var received = clock.GetUtcNow();
            next = received.AddSeconds(Math.Max(60, result.PollSeconds));
            Updated = $"{(direct is null ? "本机 CLI" : "API 直连")} · 更新于 {received.ToLocalTime():MM-dd HH:mm:ss}";
            SaveVerified();
            Display(result.Threads);
            Status = result.Truncated ? "仅显示前 500 条通知中的未读 Issue 和 PR" :
                Groups.Length == 0 ? "没有未读的 Issue 或 PR" : "点击标题在默认浏览器中打开";
        }
        catch (Exception) when (lifetime.IsCancellationRequested || run.IsCancellationRequested && !active) { }
        catch (FileNotFoundException) { Failed("未找到标准安装目录中的 GitHub CLI，可直接使用上方令牌连接。", false); }
        catch (System.ComponentModel.Win32Exception) { Failed("无法启动本机 CLI，请检查执行权限或使用直连。", false); }
        catch (GitHubFailure error)
        {
            if (direct is not null && error.Problem is GitHubProblem.Login or GitHubProblem.UnsupportedToken)
                ClearSaved();
            if (error.Problem == GitHubProblem.RateLimit)
                blockedUntil = clock.GetUtcNow().AddSeconds(error.Delay);
            Failed(error.Problem switch
            {
                GitHubProblem.Login => direct is null ? "CLI 未登录或授权已失效。请先运行 gh auth login，或使用直连。" : "令牌无效或已过期，请重新连接。",
                GitHubProblem.Scope => "GitHub 拒绝访问。请检查 notifications 权限及组织授权。",
                GitHubProblem.RateLimit => $"GitHub 限流，请在 {blockedUntil.ToLocalTime():HH:mm:ss} 后重试。",
                GitHubProblem.Redirect => "GitHub 请求被重定向，已停止发送凭据。",
                _ => "请使用 GitHub 经典个人令牌（ghp_），细粒度令牌不支持此接口。"
            }, direct is not null && vault is not null && error.Problem == GitHubProblem.RateLimit);
        }
        catch (UnauthorizedAccessException) { Failed("GitHub CLI 未授权或访问受限，请确认 github.com 登录状态和通知权限", false); }
        catch (Exception ex)
        {
            Failed(ex is OperationCanceledException ? "读取超时，稍后自动重试" :
                "暂时无法读取。请检查网络或服务状态，稍后自动重试", true);
        }
        finally
        {
            request = null;
            CanRead = true;
        }
    }

    private void Failed(string message, bool retry)
    {
        if (!retry)
        {
            if (direct is not null && vault is not null && pendingSave is null && Saved)
                ClearPending = true;
            direct = null;
            pendingSave = null;
        }
        active = retry;
        CanStop = retry;
        next = retry ? clock.GetUtcNow().AddMinutes(2) : default;
        ReadLabel = retry ? "刷新" : "使用本机 CLI";
        Display([]);
        Summary = "暂不可用";
        Subtitle = retry ? "稍后重试" : "检查授权";
        Updated = "";
        Status = message;
    }

    internal void Stop()
    {
        pendingSave = null;
        direct = null;
        next = default;
        active = false;
        request?.Cancel();
        CanStop = Demo = false;
        CanRead = request is null;
        Display([]);
        Updated = "";
        Summary = "未开启";
        Subtitle = "Issue 与 PR";
        Status = "已停止读取，已清除本次 GitHub 列表";
        ReadLabel = "使用本机 CLI";
    }

    internal void Preview()
    {
        if (ClearPending || CanStop || request is not null) return;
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
