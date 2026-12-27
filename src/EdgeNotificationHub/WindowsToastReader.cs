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
    private enum TextState { Present, Empty, Unavailable }
    private TextState State { get; init; }

    internal bool MatchesForRemoval(ToastItem? current) => State != TextState.Unavailable && this == current;

    // Display formatting loses element boundaries, whitespace and line endings.
    // Match the original elements, not just the label shown to the user.
    internal static ToastItem FromElements(string appId, string name, uint id, DateTimeOffset created,
        string[]? elements)
    {
        if (elements is null) return FromText(appId, name, id, created, null);
        string text = string.Join(" · ", elements.Where(t => !string.IsNullOrWhiteSpace(t))).ReplaceLineEndings(" ");
        var item = FromText(appId, name, id, created, text);
        if (elements.Length == 0 || (elements.Length == 1 && elements[0] == text && text.Length > 0))
            return item;

        // Length-prefix the original UTF-16 spans so separators inside a title
        // cannot be confused with separators between the title and the body.
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        Span<byte> length = stackalloc byte[sizeof(int)];
        foreach (var element in elements)
        {
            BitConverter.TryWriteBytes(length, element?.Length ?? -1);
            hash.AppendData(length);
            hash.AppendData(MemoryMarshal.AsBytes(element.AsSpan()));
        }
        return item with { FullTextHash = "elements:" + Convert.ToHexString(hash.GetHashAndReset()) };
    }

    internal static ToastItem FromText(string appId, string name, uint id, DateTimeOffset created, string? text)
    {
        // A genuine textless toast and a metadata failure share a display label,
        // but neither should compare equal to a notification containing that label.
        if (string.IsNullOrEmpty(text))
            return new(appId, name, id, created, "无可用文本")
                { State = text is null ? TextState.Unavailable : TextState.Empty };
        bool truncated = text.Length > PreviewLimit;
        var preview = truncated ? text[..PreviewLimit] + "…" : text;
        return new(appId, name, id, created, preview, GitHubMatch.ForToast(appId, name, text))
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
        if (current is null || !expected.MatchesForRemoval(ReadItem(current))) return false;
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
        string[]? elements = null;
        try
        {
            if (app!.DisplayInfo?.DisplayName is { Length: > 0 } display)
                name = display;
            if (item.Notification?.Visual is { } visual)
            {
                var binding = visual.GetBinding(KnownNotificationBindings.ToastGeneric);
                elements = binding?.GetTextElements().Select(t => t.Text).ToArray();
            }
        }
        catch (Exception e) when (e is COMException or ArgumentException or InvalidOperationException)
        {
            // Keep the count but flag unreadable metadata for the final removal check.
        }
        return ToastItem.FromElements(id, name, item.Id, item.CreationTime, elements);
    }
}
