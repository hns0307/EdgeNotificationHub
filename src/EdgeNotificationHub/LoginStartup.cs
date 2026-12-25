using Microsoft.Win32;
using Windows.ApplicationModel;

namespace EdgeNotificationHub;

internal sealed record LoginState(bool? Enabled, bool Editable, string Message);

internal static class LoginStartup
{
    internal const string Argument = "--startup";
    internal static readonly LoginState Unverified = new(null, false, "无法核对启动项，请检查系统权限后重新打开设置。");
    private const string Name = "EdgeNotificationHub.Desktop.A46C101B";
    private const string Run = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string Approval = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
    private const string Installer = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\{A46C101B-DDF8-4F1C-B7BA-182B7E2B6476}_is1";
    internal static string Command(string exe) => "\"" + exe + "\" " + Argument;

    // The portable and installed executables are identical. Reuse the installer's
    // per-user registration for both startup and download selection.
    internal static bool? IsSetupInstall()
    {
        try
        {
            using var install = Registry.CurrentUser.OpenSubKey(Installer);
            return install is null ? false : MatchesInstallLocation(install.GetValue("InstallLocation"), Environment.ProcessPath);
        }
        catch (Exception e) when (e is UnauthorizedAccessException or System.Security.SecurityException or System.IO.IOException)
        {
            return null;
        }
    }

    internal static bool? MatchesInstallLocation(object? location, string? executable)
    {
        if (location is not string path || !System.IO.Path.IsPathFullyQualified(path) || string.IsNullOrWhiteSpace(executable))
            return null;
        return string.Equals(System.IO.Path.Combine(path, "EdgeNotificationHub.exe"), executable, StringComparison.OrdinalIgnoreCase);
    }

    internal static LoginState Inspect(string command, object? entry, object? approval)
    {
        if (entry is not null && !Equals(entry, command))
            return new(false, false, "同名启动项由其他程序管理，未修改。");
        if (approval is not null && (approval is not byte[] bytes || bytes.Length < 4 || BitConverter.ToUInt32(bytes) is not (2 or 6)))
            return new(false, false, "Windows 已禁用或限制此项，请在系统的启动应用中检查。");
        if (command.Length > 260) return new(false, false, "安装路径过长，无法注册。");
        return new(entry is not null, true, entry is null ? "仅当前用户，默认关闭。" : "已开启 · 登录后静默收起");
    }

    internal static LoginState PackageState(StartupTaskState state) => state switch
    {
        StartupTaskState.Enabled => new(true, true, "已开启 · 登录后静默收起"),
        StartupTaskState.Disabled => new(false, true, "仅当前用户，默认关闭。"),
        StartupTaskState.EnabledByPolicy => new(true, false, "Windows 策略已强制开启。"),
        StartupTaskState.DisabledByUser => new(false, false, "已被 Windows 禁用，请在任务管理器的启动应用中恢复。"),
        _ => new(false, false, "Windows 策略或系统限制了此项。")
    };

    internal static async Task<LoginState> UpdateAsync(bool? enable = null)
    {
        try
        {
            if (WindowsToastReader.ForCurrentPackage() is not null)
            {
                var task = await StartupTask.GetAsync("EdgeHubLogin");
                var current = PackageState(task.State);
                if (enable is null || !current.Editable || current.Enabled == enable) return current;
                if (enable.Value) return PackageState(await task.RequestEnableAsync());
                task.Disable();
                return PackageState(task.State);
            }
            var installed = IsSetupInstall();
            if (installed is null)
                return new(null, false, "无法确认安装位置，请检查当前用户的安装信息。");
            if (!installed.Value)
                return new(false, false, "便携版不注册自启。请使用普通安装版或 MSIX。");
            string command = Command(Environment.ProcessPath!);
            LoginState Read()
            {
                using var key = Registry.CurrentUser.OpenSubKey(Run);
                using var approved = Registry.CurrentUser.OpenSubKey(Approval);
                return Inspect(command, key?.GetValue(Name, null, RegistryValueOptions.DoNotExpandEnvironmentNames), approved?.GetValue(Name));
            }
            var before = Read();
            if (enable is null || !before.Editable || before.Enabled == enable) return before;
            using var run = Registry.CurrentUser.CreateSubKey(Run);
            if (enable.Value && run.GetValue(Name) is null) run.SetValue(Name, command, RegistryValueKind.String);
            else if (!enable.Value && Equals(run.GetValue(Name, null, RegistryValueOptions.DoNotExpandEnvironmentNames), command))
                run.DeleteValue(Name, false);
            return Read();
        }
        catch (Exception) { return Unverified; }
    }
}
