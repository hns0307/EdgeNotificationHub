using System.Security.Cryptography;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;

namespace EdgeNotificationHub;

internal sealed record NotificationRule(string Name, DateTimeOffset? Until);
internal sealed record MutePreset(int Minutes, string Display)
{
    public string ActionLabel => $"Hub 内静音 {Display}";
    public TimeSpan Duration => TimeSpan.FromMinutes(Minutes);
}

internal sealed record AppRow(string Key, string Name, string Status, bool Visible, bool HasUnread,
    IReadOnlyList<ToastRow> Messages)
{
    public bool ShowSourceActions { get; init; } = Visible;
    // The unfiltered source action still targets its full captured snapshot.
    internal IReadOnlyList<ToastRow>? PageSlice { get; init; }
    public IReadOnlyList<ToastRow> PageMessages => PageSlice ?? Messages;
}
internal readonly record struct ToastKey(string App, uint Id, DateTimeOffset Created);
internal sealed record ToastRow(ToastItem Item, bool Unread)
{
    public ToastKey Key => Item.Key;
    public string Label => Item.Created.ToLocalTime().ToString("MM-dd HH:mm") + (Unread ? " · 未读" : " · 已读");
    public string Value => Item.Preview;
}

internal sealed partial class NotificationCenter : ObservableObject
{
    private readonly BoardViewModel board;
    private readonly IToastReader? reader;
    private readonly TimeProvider clock;
    private readonly Dictionary<string, NotificationRule> rules;
    // Keep a bounded recent history in addition to identities still in the
    // current snapshot. An incomplete enumeration must not wipe every absent
    // marker at once when a long-running session crosses the retention limit.
    private sealed class ReadHistory
    {
        private const int Limit = 4096;
        private readonly HashSet<string> known = [];
        private readonly Queue<string> recent = new();
        internal int Count => known.Count;
        internal bool Contains(string marker) => known.Contains(marker);

        internal bool Add(string marker)
        {
            if (!known.Add(marker)) return false;
            recent.Enqueue(marker);
            if (recent.Count > Limit) recent.Dequeue();
            return true;
        }

        internal void Trim(ToastItem[] snapshot)
        {
            if (known.Count <= Limit) return;
            var keep = recent.ToHashSet(StringComparer.Ordinal);
            foreach (var item in snapshot) keep.Add(Marker(item));
            known.IntersectWith(keep);
        }

        internal void Clear()
        {
            recent.Clear();
            known.Clear();
        }
    }

    // Retain only opaque identities for bulk reads until listening stops.
    private readonly ReadHistory groupRead = new();
    private bool IsGroupRead(ToastItem item) => groupRead.Count != 0 && groupRead.Contains(Marker(item));
    // Keep only opaque local markers across a failed read or loss of access.
    // Never persist a notification or enqueue a system action for a later refresh.
    private readonly ReadHistory dismissed = new();
    private ToastRow? removedDetail;
    private static string Marker(ToastItem item) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
        FormattableString.Invariant($"{item.Id}:{item.Created.UtcTicks}:{item.AppId}"))));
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
        (item.GitHubKey ?? (item.Preview.Length <= ToastItem.PreviewLimit
            ? GitHubMatch.ForToast(item.AppId, item.Name, item.Preview) : null)) is { } key && githubKeys.Contains(key);
    private string Prefix => Demo ? "demo:" : "toast:";
    private string Key(string app) => Prefix + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(app)));
    private IEnumerable<KeyValuePair<string, NotificationRule>> CurrentRules =>
        rules.Where(pair => pair.Key.StartsWith(Prefix, StringComparison.Ordinal));

    public const string ReadAllLabel = "本应用全部已读（仅 Hub）";
    private static readonly MutePreset DefaultMute = new(60, "1 小时");
    public IReadOnlyList<MutePreset> MutePresets { get; } =
        [new(15, "15 分钟"), new(30, "30 分钟"), DefaultMute, new(240, "4 小时")];

    public MutePreset QuickMute
    {
        get => MutePresets.FirstOrDefault(p => p.Minutes == board.Document.QuickMuteMinutes) ?? DefaultMute;
        set
        {
            if (value is null || !MutePresets.Contains(value) || QuickMute == value) return;
            board.Document.QuickMuteMinutes = value.Minutes;
            OnPropertyChanged();
            board.Save();
        }
    }

    public bool HidePreviews
    {
        get => board.Document.HideToastPreviews;
        set
        {
            if (value == HidePreviews) return;
            board.Document.HideToastPreviews = value;
            OnPropertyChanged();
            // Reproject only the home cards. Do not read, expire rules or
            // change the current notification list, filter or detail.
            board.ReplaceNotifications(Rows.Where(r => r.Visible).Select(HomeCard), board.GitHubUnreadCount);
            board.Save(value ? PrivacyChange.HideToastPreviews : PrivacyChange.None);
        }
    }

    private HubCard HomeCard(AppRow row)
    {
        var latest = row.Messages[0];
        // Both the compact tile and its tooltip consume the same card data.
        string summary = HidePreviews
            ? $"{latest.Item.Created.ToLocalTime():MM-dd HH:mm} · {row.Messages.Count} 条"
            : latest.Value;
        return new(row.Key, CardKind.Notifications, $"通知 · {row.Status}", row.Name, summary,
            HidePreviews ? [] : row.Messages.Take(4).Select(m => new CardLine(m.Label, m.Value)).ToArray(), Demo)
            { UnreadCount = row.Messages.Count(m => m.Unread) };
    }

    public const string DisableLabel = "Hub 内持续关闭";

    public bool ShowGuide => !board.Document.NotificationGuideDismissed;
    public string Guide => (Demo ? "当前为演示。签名版授权后可读取各应用的通知。" :
        "单条已读默认仅从 Hub 列表移出。可在「设置 → 通知与集成 → Windows 通知」选择同时移除系统通知。") +
        "静音和持续关闭按应用隐藏 Hub 卡片和角标，不改变 Windows 的横幅、提示音和通知中心留存。";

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
        ? "普通安装版和便携版仅使用合成通知，不支持从 Windows 移除。可在这里试用静音、关闭与恢复。"
        : "开启后，Hub 每 5 秒读取所有应用的通知，仅在内存中显示。下次启动有权限时自动监听。点「停止监听」可取消自动恢复。";
    [ObservableProperty] private string status = "监听已关闭";
    public string ToggleLabel => Enabled ? "停止监听" : RemoveOnRead ? "开启监听（已读时移除）" : "开启只读监听";
    [ObservableProperty] private string badge = "通知";
    [ObservableProperty] private int unreadCount;
    public bool ShowMuteHelp => Packaged && Rows.Any(row => !row.Visible);
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowMuteHelp))] private IReadOnlyList<AppRow> rows = [];
    [ObservableProperty] private bool open;
    [ObservableProperty] private bool canProbe;
    [ObservableProperty] private string probeStatus = "";
    private (string AppId, string Marker, DateTimeOffset Deadline)? pendingProbe;

    internal void SendProbe(Func<string, string> sendAndGetAppId)
    {
        if (!CanProbe || !Enabled || Busy) return;
        try
        {
            if (!CheckAccess()) return;
        }
        catch (Exception error)
        {
            // A failed listener preflight has the same privacy implications as a failed poll.
            Fail(error);
            return;
        }
        try
        {
            var marker = "Hub-" + Guid.NewGuid().ToString("N")[..12];
            string appId = sendAndGetAppId(marker);
            pendingProbe = (appId, marker, clock.GetUtcNow().AddSeconds(25));
            ProbeStatus = $"等待通知中心回传 {marker}…";
            CanProbe = false;
        }
        catch (Exception)
        {
            ProbeStatus = "无法发送，请检查 Windows 是否允许 Hub 显示通知。";
        }
    }

    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanSelectToast))] private bool allowRemoval;
    [ObservableProperty] private string removalStatus = "";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanChangeReadRemoval), nameof(ToggleLabel))] private bool enabled;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(CanChangeReadRemoval), nameof(CanSelectToast))] private bool busy;
    partial void OnAllowRemovalChanged(bool value) => RemovalStatus = "";
    private long removalStatusVersion;
    partial void OnRemovalStatusChanged(string value) => removalStatusVersion++;

    public bool RemoveOnRead => Packaged && board.Document.RemoveOnRead == true;
    public bool CanChangeReadRemoval => Packaged && (Enabled && !Busy || RemoveOnRead);
    public bool CanSelectToast => !Busy || (!RemoveOnRead && !AllowRemoval);

    internal void ChangeReadRemoval(bool value, Func<bool> confirm)
    {
        if (value == RemoveOnRead || !CanChangeReadRemoval) return;
        if (!value || (board.Document.RemoveOnRead.HasValue || confirm()) && Enabled)
        {
            board.Document.RemoveOnRead = value;
            board.Save(value ? PrivacyChange.None : PrivacyChange.DisableReadRemoval);
            RemovalStatus = "";
            OnPropertyChanged(nameof(CanChangeReadRemoval));
            OnPropertyChanged(nameof(CanSelectToast));
            OnPropertyChanged(nameof(ToggleLabel));
        }
        OnPropertyChanged(nameof(RemoveOnRead));
    }

    private bool Visible(ToastItem item) => items.Contains(item) && !IsDuplicate(item) && !rules.ContainsKey(Key(item.AppId));

    internal Task ReadOneAsync(ToastItem item)
    {
        if (!Visible(item) || IsGroupRead(item) || !dismissed.Add(Marker(item)))
            return Task.CompletedTask;
        RemovalStatus = "";
        Render();
        return RemoveOnRead ? RemoveAsync(item, onRead: true) : Task.CompletedTask;
    }

    internal Task RemoveOneAsync(ToastItem item) => RemoveAsync(item, onRead: false);

    private async Task RemoveAsync(ToastItem item, bool onRead)
    {
        bool allowed = onRead ? RemoveOnRead : AllowRemoval && !dismissed.Contains(Marker(item));
        if (reader is null || !Enabled || !allowed || Busy || !Visible(item))
        {
            RemovalStatus = Demo ? "演示版不支持系统移除。" : "未同步移除，请检查监听、同步开关和通知状态。";
            return;
        }
        Busy = true;
        // Turning off removal permits another local read while verification is pending.
        // Finish the access and snapshot checks even if the user clears this report.
        RemovalStatus = "正在核对系统通知…";
        long report = removalStatusVersion;
        try
        {
            if (!CheckAccess()) return;
            bool requested = reader.TryRemove(item);
            await ReadAsync();
            if (!Enabled) return;
            // A missing row can mean Windows omitted metadata during enumeration.
            // Confirm by system ID before reporting success, even if the local row is hidden.
            bool absent = requested && !items.Any(t => t.Key == item.Key) && reader.IsAbsent(item.Id);
            if (!CheckAccess()) return;
            // Keep the selected detail readable when this very click removes its system copy.
            if (absent && onRead && selected == item.Key)
            {
                removedDetail = new(item, false);
                RefreshMessage();
            }
            if (report == removalStatusVersion)
                RemovalStatus = !requested ? "原通知已变化或无法核对，未同步移除。" :
                    absent ? "已确认该通知不在 Windows 通知中心。" : "未确认移除，请检查 Windows 通知中心。";
        }
        catch (UnauthorizedAccessException error) { Fail(error); }
        catch (Exception)
        {
            if (!Enabled) return;
            if (report == removalStatusVersion) RemovalStatus = "无法确认同步移除结果，请检查 Windows 通知中心。";
            try { await ReadAsync(); }
            catch (Exception error) { Fail(error); }
        }
        finally
        {
            Busy = false;
            if (!Enabled) RemovalStatus = $"{Status} · 无法确认是否同步移除。";
        }
    }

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
            bool received = next.Any(t => t.AppId == probe.AppId && t.Preview.Contains(probe.Marker, StringComparison.Ordinal));
            if (received || clock.GetUtcNow() >= probe.Deadline)
            {
                ProbeStatus = received ? $"已从通知中心读回 {probe.Marker}" : "未收到测试通知，请检查系统通知设置。";
                pendingProbe = null;
                CanProbe = true;
            }
        }
        if (!initial && items.SequenceEqual(next) && CurrentRules.All(p => p.Value.Until is null || p.Value.Until > clock.GetUtcNow()))
            return;
        items = next;
        groupRead.Trim(items);
        dismissed.Trim(items);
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
        if (!Enabled) return;
        Stop(error switch
        {
            UnauthorizedAccessException => "Windows 不允许访问通知，已停止监听",
            NotSupportedException => "当前系统不支持通知监听",
            _ => "无法读取 Windows 通知，已停止监听。可重新开启。"
        });
        // Access can be lost after CheckAccess, including inside TryRemove.
        // Persist the same opt-out as an explicit denial from the preflight.
        if (error is UnauthorizedAccessException) Remember(false);
    }

    internal void Stop(string reason = "监听已关闭")
    {
        ClearFilter();
        Enabled = false;
        AllowRemoval = false;
        RemovalStatus = "";
        CanProbe = false;
        pendingProbe = null;
        ProbeStatus = "";
        Status = reason;
        items = [];
        removedDetail = null;
        Selected = null;
        groupRead.Clear();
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
        // A card menu can stay open across refreshes. Intersect the captured
        // messages with the currently visible source, including the full payload:
        // a replacement can reuse the ID and timestamp but change its text.
        if (!row.Visible || !row.ShowSourceActions ||
            Rows.FirstOrDefault(r => r.Visible && r.Key == row.Key) is not { } current) return;
        var captured = row.Messages.Where(m => m.Unread).Select(m => m.Item).ToHashSet();
        bool changed = false;
        foreach (var message in current.Messages)
            if (message.Unread && captured.Contains(message.Item))
                changed |= groupRead.Add(Marker(message.Item));
        if (changed) Render();
    }

    private ToastKey? selected;
    public bool InMessage => selected.HasValue;
    public bool InList => !InMessage;
    public ToastRow? CurrentMessage
    {
        get
        {
            if (selected is not { } key) return null;
            if (removedDetail?.Key == key) return removedDetail;
            if (items.FirstOrDefault(t => t.Key == key) is not { } item || !Visible(item)) return null;
            return new(item, !IsGroupRead(item) && !dismissed.Contains(Marker(item)));
        }
    }
    public string MessageHeading => CurrentMessage?.Item.Name ?? "消息已移除或不可见";
    public string MessageBody => CurrentMessage?.Value ?? "请返回通知列表查看最新消息。";

    internal ToastKey? Selected
    {
        get => selected;
        set
        {
            if (value != selected) removedDetail = null;
            if (value is not null && value != selected) RemovalStatus = "";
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
        int merged = 0;
        var active = new List<ToastItem>(items.Length);
        foreach (var item in items)
        {
            // Matching may parse a GitHub URL. Count and filter in one pass.
            if (IsDuplicate(item)) { merged++; continue; }
            if (dismissed.Count == 0 || !dismissed.Contains(Marker(item))) active.Add(item);
        }
        foreach (var group in active.GroupBy(t => t.AppId))
        {
            string key = Key(group.Key);
            if (rules.ContainsKey(key))
                continue;
            var messages = group.Select(t => new ToastRow(t, !IsGroupRead(t))).ToArray();
            int count = messages.Count(m => m.Unread);
            unread += count;
            string name = group.First().Name;
            string state = count > 0 ? $"{count} 未读" : "已读";
            sources.Add(new(key, name, state, true, count > 0, messages));
            cards.Add(HomeCard(sources[^1]));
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
                : merged == items.Length ? "相关消息已合并，点「GitHub」查看"
                : cards.Count == 0 ? "暂无活动通知" : $"{cards.Count} 个应用 · {unread} 条未读";
        if (merged > 0 && merged < items.Length) Status += $" · 已合并 {merged} 条 GitHub 通知";
        string label = Demo ? "通知演示" : "通知";
        UnreadCount = unread;
        Badge = unread > 0 ? $"{label} {unread}" : label;
        board.ReplaceNotifications(cards, githubKeys.Count);
    }
}
