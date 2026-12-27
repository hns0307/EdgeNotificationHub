using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;

namespace EdgeNotificationHub;

internal sealed record DeskWindow(nint Handle, uint Pid, string ApplicationKey, string Application, string Title, bool Active, bool Minimized)
{
    public string ProcessState => $"{State} · PID {Pid}";
    public string AccessibleName => $"{Application} · {Title} · {ProcessState}";
    public string State => Active ? "当前窗口" : Minimized ? "已最小化" : "可切换";
}

internal sealed record DeskApp(string Key, string Name, DeskWindow[] Windows)
{
    public string Badge => Name.Length == 0 ? "?" : Name[..1].ToUpperInvariant();
    public string Status
    {
        get
        {
            var current = Windows.Any(w => w.Active) ? "当前应用" : "运行中";
            return $"{current} · {Windows.Length} 个窗口";
        }
    }
    public System.Windows.Media.ImageSource? Icon { get; init; }
    public string Action => Windows.Length == 1 ? "切换 ›" : "窗口 ›";
}

internal sealed partial class TaskbarViewModel : ObservableObject
{
    [ObservableProperty] private bool open;
    [ObservableProperty] private DeskApp[] apps = [];
    [ObservableProperty] private DeskApp? selected;
    [ObservableProperty] private string status = "暂无可切换窗口";
    private DeskWindow[] last = [];
    internal Func<DeskWindow[]> ReadWindows { get; set; } = () => DesktopWindows.Read();
    internal Func<DeskWindow, bool> ActivateWindow { get; set; } = DesktopWindows.TryActivate;
    [ObservableProperty] private string query = "";
    [ObservableProperty] private DeskWindow[] matches = [];
    [ObservableProperty] private bool searching;

    partial void OnQueryChanged(string value) => FilterWindows();

    private void FilterWindows()
    {
        string text = Query.Trim();
        Searching = Open && text.Length > 0;
        // Reserve only a leading PID: selector. Plain numbers still search titles.
        bool byPid = text.StartsWith("pid:", StringComparison.OrdinalIgnoreCase);
        string[] terms = (byPid ? text[4..] : text).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        uint pid = 0;
        if (byPid)
        {
            if (terms.Length == 0 || !uint.TryParse(terms[0], System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture, out pid) || pid == 0)
            {
                Selected = null;
                Matches = [];
                Status = "请输入进程号，例如 PID:123";
                return;
            }
            terms = terms[1..];
        }
        if (Searching) Selected = null;
        Matches = Searching ? Apps.SelectMany(app => app.Windows).Where(w => (!byPid || w.Pid == pid) && terms.All(term =>
            w.Application.Contains(term, StringComparison.OrdinalIgnoreCase) ||
            w.Title.Contains(term, StringComparison.OrdinalIgnoreCase))).ToArray() : [];
        Status = Searching ? Matches.Length == 0 ? "没有匹配的窗口" : $"匹配 {Matches.Length} 个窗口" :
            Apps.Length == 0 ? "暂无可切换窗口" : $"{Apps.Length} 个应用 · {last.Length} 个窗口";
    }

    partial void OnOpenChanged(bool value)
    {
        if (value) return;
        Selected = null;
        Apps = [];
        last = [];
        Query = "";
        FilterWindows();
    }

    internal void Refresh()
    {
        if (!Open) return;
        ApplySnapshot(ReadWindows());
    }

    internal void ApplySnapshot(DeskWindow[] next)
    {
        if (next.SequenceEqual(last)) return;
        last = next;
        string? key = Selected?.Key;
        Apps = Group(next);
        Selected = key is null ? null : Apps.FirstOrDefault(a => a.Key.Equals(key, StringComparison.OrdinalIgnoreCase));
        FilterWindows();
    }

    internal static DeskApp[] Group(IEnumerable<DeskWindow> windows) =>
        windows.GroupBy(w => w.ApplicationKey, StringComparer.OrdinalIgnoreCase)
            .Select(g => new DeskApp(g.Key, g.First().Application,
                g.OrderByDescending(w => w.Active).ThenBy(w => w.Minimized).ThenBy(w => w.Handle.ToInt64()).ToArray())
                { Icon = DesktopWindows.ReadIcon(g.First().Handle) })
            .OrderByDescending(a => a.Windows.Any(w => w.Active)).ThenBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(a => a.Key, StringComparer.OrdinalIgnoreCase).ToArray();

    internal void Choose(DeskApp app)
    {
        if (!Open || Searching || !Apps.Contains(app)) return;
        if (app.Windows.Length == 1) Activate(app.Windows[0]);
        else Selected = app;
    }

    internal void SwitchTo(DeskWindow window)
    {
        // A closed window's handle can be reused, even by the same process.
        var current = Searching ? Matches : Selected?.Windows;
        if (!Open || current?.Contains(window, ReferenceEqualityComparer.Instance) != true) return;
        Activate(window);
    }

    private void Activate(DeskWindow window)
    {
        if (!ActivateWindow(window)) Status = "窗口已关闭，或 Windows 未允许切换。";
    }
}

internal static class DesktopWindows
{
    private const int GwlExStyle = -20, GwOwner = 4, DwmaCloaked = 14, SwRestore = 9;
    private const long ToolWindow = 0x80, AppWindow = 0x40000;

    internal static DeskWindow[] Read(bool includeThisProcessForTest = false)
    {
        var windows = new List<DeskWindow>();
        var identities = new Dictionary<uint, (string Key, string Name)>();
        nint foreground = GetForegroundWindow();
        nint shell = GetShellWindow();
        EnumWindows((hwnd, _) =>
        {
            if (hwnd == shell || !IsWindowVisible(hwnd)) return true;
            long style = GetWindowLongPtr(hwnd, GwlExStyle).ToInt64();
            if ((style & AppWindow) == 0 && ((style & ToolWindow) != 0 || GetWindow(hwnd, GwOwner) != 0)) return true;
            if (DwmGetWindowAttribute(hwnd, DwmaCloaked, out int cloak, sizeof(int)) == 0 && cloak != 0) return true;
            GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid == 0 || (!includeThisProcessForTest && pid == Environment.ProcessId)) return true;
            var title = new StringBuilder(512);
            if (GetWindowText(hwnd, title, title.Capacity) <= 0 || string.IsNullOrWhiteSpace(title.ToString())) return true;
            if (!identities.TryGetValue(pid, out var identity))
                identities[pid] = identity = Identify(pid);
            // Shared shell hosts can represent unrelated apps. Avoid merging those windows.
            string key = identity.Name.Equals("ApplicationFrameHost", StringComparison.OrdinalIgnoreCase)
                ? $"frame:{hwnd}" : identity.Key;
            string name = key.StartsWith("frame:", StringComparison.Ordinal) ? title.ToString() : identity.Name;
            windows.Add(new(hwnd, pid, key, name, title.ToString(), hwnd == foreground, IsIconic(hwnd)));
            return true;
        }, 0);
        return windows.OrderBy(w => w.Handle.ToInt64()).ToArray();
    }

    private static (string Key, string Name) Identify(uint pid)
    {
        var handle = OpenProcess(0x1000, false, pid); // Query metadata only, never read process memory or command lines.
        if (handle != 0)
        {
            try
            {
                var executable = new StringBuilder(1024);
                int capacity = executable.Capacity;
                if (QueryFullProcessImageName(handle, 0, executable, ref capacity))
                {
                    var path = executable.ToString();
                    return (path, System.IO.Path.GetFileNameWithoutExtension(path));
                }
            }
            finally { CloseHandle(handle); }
        }
        try { using var process = Process.GetProcessById((int)pid); return ($"pid:{pid}", process.ProcessName); }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        { return ($"pid:{pid}", "应用窗口"); }
    }

    internal static System.Windows.Media.ImageSource? ReadIcon(nint hwnd)
    {
        if (!IsWindow(hwnd)) return null;
        nint icon = GetClassLongPtr(hwnd, -34);
        if (icon == 0) icon = GetClassLongPtr(hwnd, -14);
        if (icon == 0) return null;
        try
        {
            var image = System.Windows.Interop.Imaging.CreateBitmapSourceFromHIcon(icon,
                System.Windows.Int32Rect.Empty, System.Windows.Media.Imaging.BitmapSizeOptions.FromWidthAndHeight(24, 24));
            image.Freeze();
            return image;
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or ExternalException)
        { return null; }
    }

    internal static bool TryActivate(DeskWindow window)
    {
        if (!IsWindow(window.Handle) || !IsWindowVisible(window.Handle)) return false;
        GetWindowThreadProcessId(window.Handle, out uint pid);
        if (pid != window.Pid) return false;
        if (IsIconic(window.Handle)) ShowWindowAsync(window.Handle, SwRestore);
        return SetForegroundWindow(window.Handle) || GetForegroundWindow() == window.Handle;
    }

    private delegate bool EnumCallback(nint hwnd, nint data);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumCallback callback, nint data);
    [DllImport("user32.dll")] private static extern bool IsWindow(nint hwnd);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32.dll")] private static extern bool IsIconic(nint hwnd);
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern nint GetShellWindow();
    [DllImport("user32.dll")] private static extern nint GetWindow(nint hwnd, int command);
    [DllImport("user32.dll", EntryPoint = "GetClassLongPtrW")] private static extern nint GetClassLongPtr(nint hwnd, int index);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern nint GetWindowLongPtr(nint hwnd, int index);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint hwnd, out uint pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(nint hwnd, StringBuilder text, int maximum);
    [DllImport("user32.dll")] private static extern bool ShowWindowAsync(nint hwnd, int command);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(nint hwnd);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(nint hwnd, int attribute, out int value, int size);
    [DllImport("kernel32.dll")] private static extern nint OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(nint handle);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern bool QueryFullProcessImageName(nint handle, int flags, StringBuilder name, ref int size);
}
