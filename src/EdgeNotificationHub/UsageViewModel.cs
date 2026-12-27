using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;

namespace EdgeNotificationHub;

internal sealed partial class UsageViewModel(IUsageSource source, TimeProvider clock) : ObservableObject
{
    private DateTimeOffset nextRead = DateTimeOffset.MinValue;
    private DateTimeOffset? lastSuccess;
    private DateTimeOffset? reset;

    [ObservableProperty] private bool open;
    [ObservableProperty] private bool canRefresh = true;
    [ObservableProperty] private string summary = "正在读取…";
    [ObservableProperty] private string status = "正在读取本机 Codex 额度…";
    [ObservableProperty] private string updated = "尚未更新";
    [ObservableProperty] private string hint = "通过本机 Codex App Server 读取";
    [ObservableProperty, NotifyPropertyChangedFor(nameof(PreviewWindows)), NotifyPropertyChangedFor(nameof(ShowMeters))]
    private UsageWindow[] windows = [];
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShowMeters))] private bool restricted;
    public IEnumerable<UsageWindow> PreviewWindows => Windows.Take(2);
    public bool ShowMeters => Windows.Length > 0 && !Restricted;
    [ObservableProperty] private string dotValue = "暂不可用";
    [ObservableProperty] private string dotReset = "";

    internal async Task RefreshAsync(bool manual, CancellationToken lifetime)
    {
        var now = clock.GetUtcNow();
        if (lifetime.IsCancellationRequested || !CanRefresh || (!manual && now < nextRead))
            return;

        CanRefresh = false;
        // Refresh may cross a reset or an account switch. Never show the last
        // account's numbers as current while a new snapshot is outstanding.
        bool expired = reset <= now;
        Clear();
        Summary = "正在更新…";
        Status = expired ? "已到重置时间，正在重新读取…" : "正在读取本机 Codex 额度…";
        Updated = PreviousUpdate();
        Hint = $"{Status}\n{Updated}";
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
        timeout.CancelAfter(TimeSpan.FromSeconds(18));
        try
        {
            var snapshot = await Task.Run(() => source.ReadAsync(timeout.Token), timeout.Token);
            timeout.Token.ThrowIfCancellationRequested();
            var received = clock.GetUtcNow();
            var codex = snapshot.Codex.Where(w => !(w.Reset <= received)).ToArray();
            var dot = snapshot.Dot is { Reset: { } end } daily && end > received ? daily : null;
            if (codex.Length == 0 && dot is null && !snapshot.Restricted)
            {
                Unavailable("App Server 未返回有效额度，请稍后刷新");
                return;
            }
            Restricted = snapshot.Restricted;
            Windows = Restricted ? [] : codex;
            DotValue = dot?.Value ?? "暂不可用";
            DotReset = dot?.ResetText ?? "";
            Summary = Restricted ? "当前使用受限" : codex.Length == 0 ? "暂不可用" :
                string.Join(" · ", codex.Select(w => $"{w.Label} {w.Remaining}%"));
            Status = Restricted ? "App Server 提示当前使用受限" :
                codex.Length == 0 ? "Codex 额度暂不可用" : "Codex · 各周期剩余额度";
            lastSuccess = received;
            Updated = $"更新于 {received.ToLocalTime():MM-dd HH:mm:ss}";
            Hint = string.Join("\n", Windows.Select(w => $"{w.Label}  {w.Value}  ·  {w.ResetText}")
                .Prepend(Status).Append($"Dot 日额度  {DotValue}").Append(Updated));
            reset = codex.Select(w => w.Reset).Append(dot?.Reset).Min();
            nextRead = received.AddMinutes(5);
            if (reset is { } due && due < nextRead)
                nextRead = due;
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (OperationCanceledException) { Unavailable("App Server 响应超时，请稍后刷新"); }
        catch (FileNotFoundException) { Unavailable("未找到本机 codex.exe，请检查 Codex CLI"); }
        catch (Exception)
        {
            // Never expose raw JSON, login details, diagnostics or exception messages.
            Unavailable("无法读取额度，请检查 Codex 登录状态和网络");
        }
        finally { CanRefresh = true; }
    }

    private void Clear()
    {
        Windows = [];
        Restricted = false;
        DotValue = "暂不可用";
        DotReset = "";
        reset = null;
    }

    private string PreviousUpdate() =>
        lastSuccess is { } time ? $"上次成功 {time.ToLocalTime():MM-dd HH:mm:ss}" : "尚未更新";

    private void Unavailable(string message)
    {
        Clear();
        Summary = "暂不可用";
        Status = message;
        Updated = PreviousUpdate();
        Hint = $"{Status}\nDot 日额度  {DotValue}\n{Updated}";
        nextRead = clock.GetUtcNow().AddMinutes(1);
    }
}
