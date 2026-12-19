using System.Diagnostics;
using System.Net.Http;
using CommunityToolkit.Mvvm.ComponentModel;

namespace EdgeNotificationHub;

// Layouts persist choices and deadlines only. Links always come from a fresh, validated release.
internal sealed class UpdatePreferences
{
    public bool Automatic { get; set; } = true;
    public bool IncludePrereleases { get; set; }
    public DateTimeOffset NextCheck { get; set; }
    public DateTimeOffset RetryAt { get; set; }
    public string? ShownVersion { get; set; }
    public DateTimeOffset? RemindAfter { get; set; }
}

internal sealed partial class UpdateViewModel(UpdatePreferences settings, TimeProvider clock, Action save)
    : ObservableObject
{
    private CancellationTokenSource? request;
    private HubRelease? available;
    private readonly ReleaseKind kind = DetectInstall();
    private static ReleaseKind DetectInstall()
    {
        if (!OperatingSystem.IsWindows()) return ReleaseKind.Unknown;
        if (WindowsToastReader.ForCurrentPackage() is not null) return ReleaseKind.Msix;
        return LoginStartup.IsSetupInstall() switch
        {
            true => ReleaseKind.Setup, false => ReleaseKind.Portable, null => ReleaseKind.Unknown
        };
    }

    public string Current { get; } = ReleaseSource.CurrentVersion;
    public string Edition => kind switch
    {
        ReleaseKind.Msix => "MSIX 通知版", ReleaseKind.Setup => "普通安装版",
        ReleaseKind.Portable => "便携版", _ => "未识别安装类型"
    };
    public string AvailableVersion => available is null ? "" :
        $"{available.Version}{(available.Prerelease ? "（预发布）" : "")}";
    public bool HasUpdate => available is not null;
    public string? PackageMessage => available?.Message;
    public bool CanDownload => available?.DownloadUrl is not null;
    public string? FileName => available?.DownloadUrl?.Split('/')[^1];

    [ObservableProperty] private bool canCheck = true;
    [ObservableProperty] private bool showReminder;
    [ObservableProperty] private string status = "可手动检查更新。";

    public bool Automatic
    {
        get => settings.Automatic;
        set
        {
            if (settings.Automatic == value) return;
            settings.Automatic = value;
            if (!value)
            {
                request?.Cancel();
                ShowReminder = false;
                Status = "已关闭自动检查，仍可手动检查。";
            }
            else Status = "已启用自动检查。";
            OnPropertyChanged();
            save();
        }
    }

    public bool IncludePrereleases
    {
        get => settings.IncludePrereleases;
        set
        {
            if (settings.IncludePrereleases == value) return;
            request?.Cancel();
            settings.IncludePrereleases = value;
            settings.NextCheck = default;
            Display(null);
            Status = "已更改版本范围，可重新检查。";
            OnPropertyChanged();
            save();
        }
    }

    private void Display(HubRelease? release)
    {
        if (available?.NotesUrl != release?.NotesUrl || available?.Prerelease != release?.Prerelease)
            ShowReminder = false;
        available = release;
        OnPropertyChanged(nameof(AvailableVersion));
        OnPropertyChanged(nameof(HasUpdate));
        OnPropertyChanged(nameof(PackageMessage));
        OnPropertyChanged(nameof(CanDownload));
        OnPropertyChanged(nameof(FileName));
    }

    internal async Task CheckAsync(bool manual, CancellationToken lifetime, HttpClient? client = null)
    {
        var now = clock.GetUtcNow();
        if (lifetime.IsCancellationRequested || request is not null ||
            !manual && (!Automatic || now < settings.NextCheck)) return;
        if (now < settings.RetryAt)
        {
            if (manual) Status = $"请在 {settings.RetryAt.ToLocalTime():MM-dd HH:mm:ss} 后重试。";
            return;
        }

        using var run = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
        request = run;
        CanCheck = false;
        Status = "正在检查 GitHub 公开版本…";
        try
        {
            var preview = IncludePrereleases;
            ReleaseResult result;
            try
            {
                result = await Task.Run(() => ReleaseSource.CheckAsync(Current, kind, run.Token, client, preview), run.Token);
            }
            catch (Exception) when (run.IsCancellationRequested) { return; }
            catch (Exception)
            {
                result = new(null, "检查失败，请稍后再试。") { Failed = true };
            }
            if (run.IsCancellationRequested) return;
            now = clock.GetUtcNow();
            settings.RetryAt = now + (result.RetryAfter ?? TimeSpan.FromSeconds(30));
            settings.NextCheck = now.AddHours(result.Failed ? 1 : 24);
            var outcome = result.Update is null ? result.Message : "发现新版本。";
            Status = $"{now.ToLocalTime():MM-dd HH:mm} · {outcome}";
            if (!result.Failed)
            {
                Display(result.Update);
                if (HasUpdate && !manual && (settings.ShownVersion != AvailableVersion || settings.RemindAfter <= now))
                    ShowReminder = true;
                // A manual refresh in the middle of a snooze must not postpone the reminder.
                if (settings.RemindAfter is { } due && due > now && due < settings.NextCheck)
                    settings.NextCheck = due;
            }
            else if (HasUpdate) Status += " 仍显示上次查到的版本。";
            save();
        }
        finally
        {
            request = null;
            CanCheck = true;
        }
    }

    // A login launch can spend hours hidden. Only count a reminder when the board becomes visible.
    internal void RememberShown()
    {
        if (!ShowReminder || !HasUpdate || settings.ShownVersion == AvailableVersion && settings.RemindAfter is null) return;
        settings.ShownVersion = AvailableVersion;
        settings.RemindAfter = null;
        save();
    }

    internal void Dismiss(bool later)
    {
        ShowReminder = false;
        if (!HasUpdate) return;
        settings.ShownVersion = AvailableVersion;
        settings.RemindAfter = later ? clock.GetUtcNow().AddDays(1) : null;
        if (settings.RemindAfter is { } due) settings.NextCheck = due;
        save();
    }

    internal void Open(bool download)
    {
        if ((download ? available?.DownloadUrl : available?.NotesUrl) is not { } url) return;
        Dismiss(false);
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (Exception) { Status = "无法打开默认浏览器，请检查系统设置。"; }
    }
}
