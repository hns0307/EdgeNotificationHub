using System.Runtime.InteropServices;

namespace EdgeNotificationHub;

internal static class NativeWindow
{
    internal const int WmHotkey = 0x0312;
    internal const int WmDpiChanged = 0x02E0;
    internal const int WmDisplayChange = 0x007E;
    internal const int WmSettingChange = 0x001A;
    internal const int WmMouseActivate = 0x0021;
    internal const int MouseNoActivate = 3;

    internal static IReadOnlyList<DisplayArea> Displays()
    {
        var displays = new List<DisplayArea>();
        EnumDisplayMonitors(0, 0, (handle, _, _, _) =>
        {
            var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
            if (!GetMonitorInfoW(handle, ref info))
                return true;

            var device = new DisplayDevice { Size = Marshal.SizeOf<DisplayDevice>() };
            string id = EnumDisplayDevicesW(info.Name, 0, ref device, 1)
                && !string.IsNullOrWhiteSpace(device.Id) ? device.Id : info.Name;
            uint dpi = GetDpiForMonitor(handle, 0, out uint x, out _) == 0 && x > 0 ? x : 96;
            displays.Add(new DisplayArea(id, (info.Flags & 1) != 0, info.Bounds.ToPixelRect(), info.Work.ToPixelRect(), dpi));
            return true;
        }, 0);
        return displays;
    }

    internal static bool TryCursor(out PixelPoint point)
    {
        bool success = GetCursorPos(out var position);
        point = new PixelPoint(position.X, position.Y);
        return success;
    }

    internal static bool TryBounds(nint hwnd, out PixelRect bounds)
    {
        bool success = GetWindowRect(hwnd, out var rect);
        bounds = rect.ToPixelRect();
        return success;
    }

    internal static void Place(nint hwnd, PixelRect bounds, bool? topmost = null)
    {
        const uint noActivate = 0x0010;
        const uint noOwnerZOrder = 0x0200;
        const uint noZOrder = 0x0004;
        nint insertion = topmost == true ? -1 : -2;
        SetWindowPos(hwnd, insertion, bounds.Left, bounds.Top, bounds.Width, bounds.Height,
            noActivate | noOwnerZOrder | (topmost.HasValue ? 0 : noZOrder));
    }

    internal static bool LeftButtonDown => (GetAsyncKeyState(1) & 0x8000) != 0;

    internal static void SetPanelCorners(nint handle, bool floating)
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000)) return;
        const int windowCornerPreference = 33, doNotRound = 1, round = 2;
        int preference = floating ? round : doNotRound;
        // DWM may decline this hint, for example when running in a remote session.
        _ = DwmSetWindowAttribute(handle, windowCornerPreference, ref preference, sizeof(int));
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint handle, int attribute, ref int value, int size);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool RegisterHotKey(nint handle, int id, uint modifiers, uint virtualKey);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool UnregisterHotKey(nint handle, int id);

    [DllImport("user32.dll")]
    private static extern bool EnumDisplayMonitors(nint dc, nint clip, MonitorCallback callback, nint data);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern bool GetMonitorInfoW(nint monitor, ref MonitorInfo info);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern bool EnumDisplayDevicesW(string deviceName, uint index, ref DisplayDevice device, uint flags);

    [DllImport("shcore.dll")]
    private static extern int GetDpiForMonitor(nint monitor, int type, out uint x, out uint y);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(nint handle, nint insertAfter, int x, int y, int width, int height, uint flags);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(nint handle, out Rect rect);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out Point point);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int key);

    private delegate bool MonitorCallback(nint monitor, nint dc, nint rect, nint data);

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        internal int Left, Top, Right, Bottom;
        internal readonly PixelRect ToPixelRect() => new(Left, Top, Right, Bottom);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Point { internal int X, Y; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MonitorInfo
    {
        internal int Size;
        internal Rect Bounds, Work;
        internal uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] internal string Name;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DisplayDevice
    {
        internal int Size;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] internal string Name;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] internal string Description;
        internal uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] internal string Id;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] internal string Key;
    }
}
