using System.Security.Cryptography;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;

namespace EdgeNotificationHub;

internal sealed record NotificationRule(string Name, DateTimeOffset? Until);
internal sealed record AppRow(string Key, string Name, string Status, bool Visible, bool HasUnread,
    IReadOnlyList<ToastRow> Messages);
internal readonly record struct ToastKey(string App, uint Id, DateTimeOffset Created);
internal sealed record ToastRow(ToastItem Item, bool Unread)
{
    public ToastKey Key => new(Item.AppId, Item.Id, Item.Created);
    public string Label => Item.Created.ToLocalTime().ToString("MM-dd HH:mm") + (Unread ? " · 未读" : " · 已读");
    public string Value => Item.Preview;
}

internal sealed partial class NotificationCenter : ObservableObject
{
    private readonly BoardViewModel board;
    private readonly IToastReader? reader;
    private readonly TimeProvider clock;
    private readonly Dictionary<string, NotificationRule> rules;
    private readonly HashSet<(string App, uint Id, DateTimeOffset Created)> seen = [];
    private ToastItem[] items = [];
    private HashSet<string> githubKeys = new(StringComparer.OrdinalIgnoreCase);

    internal void SetGitHubThreads(IEnumerable<GitHubThread> threads)
    {
        var keys = threads.Select(t => t.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (githubKeys.SetEquals(keys)) return;
        githubKeys = keys;
        Render();
    }

    private bool IsDuplicate(ToastItem item) => githubKeys.Count > 0 &&
        (item.GitHubKey ?? (item.Preview.Length <= 320
            ? GitHubMatch.ForToast(item.AppId, item.Name, item.Preview) : null)) is { } key && githubKeys.Contains(key);
    private string Prefix => Demo ? "demo:" : "toast:";
    private string Key(string app) => Prefix + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(app)));
    private IEnumerable<KeyValuePair<string, NotificationRule>> CurrentRules =>
        rules.Where(pair => pair.Key.StartsWith(Prefix, StringComparison.Ordinal));

    public bool ShowGuide => !board.Document.NotificationGuideDismissed;
    public string Guide => (Demo ? "当前为演示。签名版授权后可读取各应用的通知。" : "授权后可读取各应用的通知。") +
        "已读、静音只影响 Hub。仅单独确认移除才会删除系统通知。监听与测试位于「设置 → 通知与集成 → Windows 通知」。";

    internal void DismissGuide()
    {
        board.Document.NotificationGuideDismissed = true;
        board.Save();
        OnPropertyChanged(nameof(ShowGuide));
    }

    public bool Demo => reader is null;
    public bool Packaged => !Demo;
    public string Heading => Demo ? "通知 · 演示数据" : "Windows 通知";
    public string Explanation => Demo
        ? "便携版仅使用合成通知，不支持从 Windows 移除。可在这里试用静音、关闭与恢复。"
        : "开启后，Hub 每 5 秒读取所有应用的通知，仅在内存中显示。下次启动有权限时自动监听。点「停止监听」可取消自动恢复。";
    [ObservableProperty] private string status = "监听已关闭";
    [ObservableProperty] private string toggleLabel = "开启只读监听";
    [ObservableProperty] private string badge = "通知";
    [ObservableProperty] private int unreadCount;
    [ObservableProperty] private IReadOnlyList<AppRow> rows = [];
    [ObservableProperty] private bool open;
    [ObservableProperty] private bool canProbe;
    [ObservableProperty] private string probeStatus = "";
    private string? pendingProbe;
    private DateTimeOffset probeDeadline;

    internal void SendProbe(Action<string> send)
    {
        if (!CanProbe || !Enabled || Busy) return;
        try
        {
            if (!CheckAccess()) return;
            var marker = "Hub-" + Guid.NewGuid().ToString("N")[..12];
            send(marker);
            pendingProbe = marker;
            probeDeadline = clock.GetUtcNow().AddSeconds(25);
            ProbeStatus = $"等待通知中心回传 {marker}…";
            CanProbe = false;
        }
        catch (Exception)
        {
            ProbeStatus = "无法发送，请检查 Windows 是否允许 Hub 显示通知。";
        }
    }

    [ObservableProperty] private bool allowRemoval;
    [ObservableProperty] private string removalStatus = "";
    [ObservableProperty] private bool enabled;
    partial void OnAllowRemovalChanged(bool value) => RemovalStatus = "";

    private bool Visible(ToastItem item) => items.Contains(item) && !IsDuplicate(item) && !rules.ContainsKey(Key(item.AppId));

    internal void ReadOne(ToastItem item)
    {
        if (Visible(item) && seen.Add((item.AppId, item.Id, item.Created))) Render();
    }

    internal async Task RemoveOneAsync(ToastItem item)
    {
        if (reader is null || !Enabled || !AllowRemoval || Busy || !Visible(item))
        {
            RemovalStatus = Demo ? "便携版不支持系统移除。" : "未移除，请检查监听、同步开关和通知状态。";
            return;
        }
        Busy = true;
        try
        {
            RemovalStatus = "正在核对系统通知…";
            if (!CheckAccess()) return;
            bool requested = reader.TryRemove(item);
            await ReadAsync();
            if (!Enabled) return;
            RemovalStatus = !requested ? "原通知已变化，未执行移除。" :
                items.Any(t => t.Id == item.Id && t.AppId == item.AppId && t.Created == item.Created)
                ? "系统仍显示这条通知，未确认移除。" : "已确认该通知不在 Windows 通知中心。";
        }
        catch (UnauthorizedAccessException error) { Fail(error); }
        catch (Exception)
        {
            if (!Enabled) return;
            RemovalStatus = "无法确认移除结果，请检查 Windows 通知中心。";
            try { await ReadAsync(); }
            catch (Exception error) { Fail(error); }
        }
        finally { Busy = false; }
    }
    internal bool Busy { get; private set; }

    internal NotificationCenter(BoardViewModel board, IToastReader? reader, TimeProvider? clock = null)
    {
        this.board = board;
        this.reader = reader;
        this.clock = clock ?? TimeProvider.System;
        rules = board.Document.NotificationRules;
        if (Demo)
        {
            var now = this.clock.GetUtcNow();
            items = [
                new("demo.qq", "QQ", 1, now, "项目群有更新"),
                new("demo.qq", "QQ", 2, now.AddMinutes(-3), "收到一份设计稿"),
                new("demo.calendar", "日历", 1, now.AddMinutes(-5), "明天 09:30 例会")
            ];
        }
        Render();
    }

    // Older profiles have no preference. Only resume when Windows already grants access.
    internal Task ResumeAsync() => board.Document.ResumeNotifications == false
        ? Task.CompletedTask : StartAsync(interactive: false);

    internal Task EnableAsync() => StartAsync(interactive: true);

    private void Remember(bool resume)
    {
        if (board.Document.ResumeNotifications == resume) return;
        board.Document.ResumeNotifications = resume;
        board.Save(resume ? PrivacyChange.None : PrivacyChange.StopListener);
    }

    internal void StopByUser()
    {
        Stop();
        Remember(false);
    }

    private async Task StartAsync(bool interactive)
    {
        if (reader is null || Busy || Enabled)
            return;
        Busy = true;
        Enabled = true;
        ToggleLabel = "停止监听";
        Status = interactive ? "正在请求 Windows 授权…" : "正在检查通知访问权限…";
        try
        {
            if (!reader.Supported)
            {
                Stop("当前系统不支持通知监听");
                return;
            }
            var result = interactive ? await reader.RequestAsync() : reader.Check();
            if (!Enabled)
                return;
            if (result != ListenerAccess.Allowed)
            {
                if (board.Document.ResumeNotifications == true) Remember(false);
                Stop(result == ListenerAccess.Denied
                    ? "Windows 已拒绝访问。请检查系统的通知访问权限后再试。"
                    : "尚未授权，点「开启只读监听」授权");
                return;
            }
            await ReadAsync(initial: true);
            if (Enabled) Remember(true);
        }
        catch (Exception error)
        {
            Fail(error);
        }
        finally { Busy = false; }
    }

    internal async Task TickAsync()
    {
        if (Busy)
            return;
        if (!Enabled)
        {
            if (CurrentRules.Any(p => p.Value.Until <= clock.GetUtcNow()))
                Render();
            return;
        }
        Busy = true;
        try { await ReadAsync(); }
        catch (Exception error) { Fail(error); }
        finally { Busy = false; }
    }

    private async Task ReadAsync(bool initial = false)
    {
        if (!CheckAccess())
            return;
        var snapshot = await reader!.ReadAsync();
        if (!Enabled || !CheckAccess())
            return;
        var next = snapshot.Where(t => !string.IsNullOrWhiteSpace(t.AppId))
            .OrderByDescending(t => t.Created).ThenBy(t => t.AppId, StringComparer.Ordinal).ThenBy(t => t.Id)
            .DistinctBy(t => (t.AppId, t.Id)).ToArray();
        if (initial) CanProbe = true;
        if (pendingProbe is { } probe)
        {
            bool received = next.Any(t => t.Preview.Contains(probe, StringComparison.Ordinal));
            if (received || clock.GetUtcNow() >= probeDeadline)
            {
                ProbeStatus = received ? $"已从通知中心读回 {probe}" : "未收到测试通知，请检查系统通知设置。";
                pendingProbe = null;
                CanProbe = true;
            }
        }
        if (!initial && items.SequenceEqual(next) && CurrentRules.All(p => p.Value.Until is null || p.Value.Until > clock.GetUtcNow()))
            return;
        items = next;
        seen.IntersectWith(items.Select(t => (t.AppId, t.Id, t.Created)));
        Render();
    }

    private bool CheckAccess()
    {
        if (reader!.Check() == ListenerAccess.Allowed)
            return true;
        Stop("通知访问权限已撤销，已停止监听");
        Remember(false);
        return false;
    }

    private void Fail(Exception error)
    {
        if (Enabled)
            Stop(error switch
            {
                UnauthorizedAccessException => "Windows 不允许访问通知，已停止监听",
                NotSupportedException => "当前系统不支持通知监听",
                _ => "无法读取 Windows 通知，已停止监听。可重新开启。"
            });
    }

    internal void Stop(string reason = "监听已关闭")
    {
        Enabled = false;
        AllowRemoval = false;
        RemovalStatus = "";
        CanProbe = false;
        pendingProbe = null;
        ProbeStatus = "";
        ToggleLabel = "开启只读监听";
        Status = reason;
        items = [];
        seen.Clear();
        Render();
    }

    internal void SetRule(AppRow row, TimeSpan? duration)
    {
        rules[row.Key] = new(row.Name, duration is { } span ? clock.GetUtcNow() + span : null);
        board.Save();
        Render();
    }

    internal void Restore(AppRow row)
    {
        rules.Remove(row.Key);
        board.Save();
        Render();
    }

    internal void MarkRead(AppRow row)
    {
        foreach (var item in items.Where(t => !IsDuplicate(t) && Key(t.AppId) == row.Key))
            seen.Add((item.AppId, item.Id, item.Created));
        Render();
    }

    private ToastKey? selected;
    public bool InMessage => selected.HasValue;
    public bool InList => !InMessage;
    public ToastRow? CurrentMessage => selected is { } key
        ? Rows.SelectMany(r => r.Messages).FirstOrDefault(m => m.Key == key) : null;
    public string MessageHeading => CurrentMessage?.Item.Name ?? "消息已移除或不可见";
    public string MessageBody => CurrentMessage?.Value ?? "请返回通知列表查看最新消息。";

    internal ToastKey? Selected
    {
        get => selected;
        set
        {
            selected = value;
            OnPropertyChanged(nameof(InMessage));
            OnPropertyChanged(nameof(InList));
            RefreshMessage();
        }
    }

    private void RefreshMessage()
    {
        OnPropertyChanged(nameof(CurrentMessage));
        OnPropertyChanged(nameof(MessageHeading));
        OnPropertyChanged(nameof(MessageBody));
    }

    private void Render()
    {
        var now = clock.GetUtcNow();
        var expired = CurrentRules.Where(p => p.Value.Until <= now).Select(p => p.Key).ToArray();
        foreach (string key in expired)
            rules.Remove(key);
        if (expired.Length != 0)
            board.Save();

        List<HubCard> cards = [];
        List<AppRow> sources = [];
        int unread = 0;
        int merged = items.Count(IsDuplicate);
        foreach (var group in items.Where(t => !IsDuplicate(t)).GroupBy(t => t.AppId))
        {
            string key = Key(group.Key);
            if (rules.ContainsKey(key))
                continue;
            int count = group.Count(t => !seen.Contains((t.AppId, t.Id, t.Created)));
            unread += count;
            string name = group.First().Name;
            string state = count > 0 ? $"{count} 未读" : "已读";
            var messages = group.Select(t => new ToastRow(t, !seen.Contains((t.AppId, t.Id, t.Created)))).ToArray();
            sources.Add(new(key, name, state, true, count > 0, messages));
            cards.Add(new(key, CardKind.Notifications, $"通知 · {state}", name,
                group.First().Preview, messages.Take(4).Select(m => new CardLine(m.Label, m.Value)).ToArray(), Demo) { UnreadCount = count });
        }
        foreach (var (key, rule) in CurrentRules)
        {
            string status = rule.Until is { } until ? $"仅 Hub 静音至 {until.ToLocalTime():MM-dd HH:mm}" : "仅 Hub 已关闭";
            sources.Add(new(key, rule.Name, status, false, false, []));
        }

        Rows = sources;
        if (InMessage) RefreshMessage();
        if (Demo || Enabled)
            Status = items.Length == 0 ? "已连接 · 暂无通知"
                : merged == items.Length ? "相关消息已合并至 GitHub 卡片"
                : cards.Count == 0 ? "全部来源已静音或关闭" : $"{cards.Count} 个应用 · {unread} 条未读";
        if (merged > 0 && merged < items.Length) Status += $" · 已合并 {merged} 条 GitHub 通知";
        string label = Demo ? "通知演示" : "通知";
        UnreadCount = unread;
        Badge = unread > 0 ? $"{label} {unread}" : label;
        board.ReplaceNotifications(cards);
    }
}
