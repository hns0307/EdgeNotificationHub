using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Windows.ApplicationModel;
using Windows.Foundation.Metadata;
using Windows.UI.Notifications;
using Windows.UI.Notifications.Management;

namespace EdgeNotificationHub;

internal enum ListenerAccess { Allowed, Denied, Unspecified }
internal sealed record ToastItem(string AppId, string Name, uint Id, DateTimeOffset Created, string Preview,
    string? GitHubKey = null)
{
    internal const int PreviewLimit = 320;
    internal ToastKey Key => new(AppId, Id, Created);
    // Record equality must detect edits past the preview before a menu action or
    // system removal. The local read marker still uses only the stable ToastKey.
    private string? FullTextHash { get; init; }

    internal static ToastItem FromText(string appId, string name, uint id, DateTimeOffset created, string text)
    {
        bool truncated = text.Length > PreviewLimit;
        var preview = truncated ? text[..PreviewLimit] + "…" : text;
        return new(appId, name, id, created, preview.Length > 0 ? preview : "无可用文本",
            GitHubMatch.ForToast(appId, name, text))
        {
            FullTextHash = truncated ? Convert.ToHexString(SHA256.HashData(MemoryMarshal.AsBytes(text.AsSpan()))) : null
        };
    }
}

internal interface IToastReader
{
    bool Supported { get; }
    Task<ListenerAccess> RequestAsync();
    ListenerAccess Check();
    Task<IReadOnlyList<ToastItem>> ReadAsync();
    bool TryRemove(ToastItem expected);
    bool IsAbsent(uint id);
}

internal sealed class WindowsToastReader : IToastReader
{
    [DllImport("kernel32.dll")]
    private static extern int GetCurrentPackageFullName(ref uint length, nint name);

    internal static IToastReader? ForCurrentPackage()
    {
        uint length = 0;
        const int insufficientBuffer = 122;
        if (GetCurrentPackageFullName(ref length, 0) != insufficientBuffer)
            return null;
        return Package.Current.Id.Name == "EdgeNotificationHub.Desktop" ? new WindowsToastReader() : null;
    }

    internal static string SendProbe(string marker)
    {
        var appId = AppInfo.Current.AppUserModelId;
        if (string.IsNullOrWhiteSpace(appId)) throw new InvalidOperationException();
        var notifier = ToastNotificationManager.CreateToastNotifier(appId);
        if (notifier.Setting != NotificationSetting.Enabled)
            throw new InvalidOperationException();
        var xml = new Windows.Data.Xml.Dom.XmlDocument();
        xml.LoadXml("<toast><visual><binding template=\"ToastGeneric\"><text>Hub 通知自检</text><text>" +
            marker + "</text></binding></visual></toast>");
        notifier.Show(new ToastNotification(xml));
        return appId;
    }

    public bool Supported => ApiInformation.IsTypePresent("Windows.UI.Notifications.Management.UserNotificationListener");

    private static ListenerAccess Map(UserNotificationListenerAccessStatus access) => access switch
    {
        UserNotificationListenerAccessStatus.Allowed => ListenerAccess.Allowed,
        UserNotificationListenerAccessStatus.Denied => ListenerAccess.Denied,
        _ => ListenerAccess.Unspecified
    };

    public async Task<ListenerAccess> RequestAsync() => Map(await UserNotificationListener.Current.RequestAccessAsync());
    public ListenerAccess Check() => Map(UserNotificationListener.Current.GetAccessStatus());
    public bool IsAbsent(uint id) => UserNotificationListener.Current.GetNotification(id) is null;

    public bool TryRemove(ToastItem expected)
    {
        var listener = UserNotificationListener.Current;
        var current = listener.GetNotification(expected.Id);
        if (current is null || ReadItem(current) != expected) return false;
        if (Check() != ListenerAccess.Allowed) throw new UnauthorizedAccessException();
        listener.RemoveNotification(expected.Id);
        return true;
    }

    public async Task<IReadOnlyList<ToastItem>> ReadAsync()
    {
        var items = await UserNotificationListener.Current.GetNotificationsAsync(NotificationKinds.Toast);
        List<ToastItem> result = [];
        foreach (var item in items)
        {
            try
            {
                if (ReadItem(item) is { } toast) result.Add(toast);
            }
            catch (Exception e) when (e is COMException or ArgumentException or InvalidOperationException)
            {
                // A single Toast may disappear while Windows is enumerating its metadata.
            }
        }
        return result;
    }

    private static ToastItem? ReadItem(UserNotification item)
    {
        var app = item.AppInfo;
        var id = app?.AppUserModelId;
        if (string.IsNullOrWhiteSpace(id))
            return null;

        string name = id;
        string text = "";
        try
        {
            if (app!.DisplayInfo.DisplayName is { Length: > 0 } display)
                name = display;
            var binding = item.Notification.Visual.GetBinding(KnownNotificationBindings.ToastGeneric);
            if (binding is not null)
                text = string.Join(" · ", binding.GetTextElements().Select(t => t.Text)
                    .Where(t => !string.IsNullOrWhiteSpace(t))).ReplaceLineEndings(" ");
        }
        catch (Exception e) when (e is COMException or ArgumentException or InvalidOperationException)
        {
            // Keep the count when an app does not provide standard Toast text.
        }
        return ToastItem.FromText(id, name, item.Id, item.CreationTime, text);
    }
}
