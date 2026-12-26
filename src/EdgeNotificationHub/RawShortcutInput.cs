using System.Runtime.InteropServices;
using System.Windows.Threading;

namespace EdgeNotificationHub;

internal enum HotkeyTrigger { Press, Release }

internal sealed class ReleaseChord
{
    private nint? owner;
    private bool armed, confirmed, cancelled, sampledUp, suppressUntilUp;
    private long? completedAt;

    internal bool Pending => confirmed || suppressUntilUp;

    // WM_HOTKEY confirms the registered combination, but carries no keyboard device ID.
    // A queued confirmation for a completed gesture must not start a second release.
    internal bool Confirm(long time)
    {
        if (Pending || IsStale(time)) return false;
        confirmed = true;
        armed = !cancelled;
        return true;
    }

    private bool IsStale(long time) => completedAt is long end && time <= end;

    internal bool Sample(bool down, long time)
    {
        if (!Pending) return false;
        if (!down && sampledUp) return Complete(time);
        sampledUp = !down;
        return false;
    }

    private bool Complete(long? time)
    {
        bool fire = armed;
        bool recognized = armed || confirmed || suppressUntilUp;
        Reset();
        if (recognized) completedAt = time;
        return fire;
    }

    internal bool Input(HotkeySpec chord, uint key, uint modifiers, nint device, bool up,
        long? time = null, uint modifier = 0)
    {
        if (key != chord.Key)
        {
            // Windows can post WM_HOTKEY ahead of the raw modifier and primary packets.
            if (!up && (owner != null || (confirmed && (modifier & chord.Modifiers) == 0)))
            {
                cancelled = true;
                armed = false;
            }
            return false;
        }

        if (time is long stamp && IsStale(stamp)) return false;
        if (!up) sampledUp = false;
        if (suppressUntilUp)
        {
            if (up) Complete(time);
            return false;
        }
        if (up)
        {
            if (owner != null ? owner != device : !confirmed) return false;
            return Complete(time);
        }
        if (owner is null)
        {
            owner = device;
            armed = !cancelled && (confirmed || chord.Modifiers == modifiers);
        }
        else if (owner != device)
        {
            cancelled = true;
            armed = false;
        }
        return false;
    }

    internal void Reset(bool suppressUntilUp = false)
    {
        owner = null;
        completedAt = null;
        armed = confirmed = cancelled = sampledUp = false;
        this.suppressUntilUp = suppressUntilUp;
    }
}

internal sealed class RawShortcutInput(nint window) : IDisposable
{
    internal const int InputMessage = 0x00FF, DeviceChangeMessage = 0x00FE;
    internal const int DeviceRemoved = 2; // GIDC_REMOVAL
    private readonly ReleaseChord chord = new();
    private bool registered;
    private uint modifiers;
    private uint primary;
    private readonly DispatcherTimer fallback = new(DispatcherPriority.Background)
    {
        Interval = TimeSpan.FromMilliseconds(40)
    };
    internal event Action? Released;

    internal void Confirm(HotkeySpec spec)
    {
        if (registered && chord.Confirm(MessageTime())) WatchRelease(spec.Key);
    }

    // GetMessageTime carries the low 32 bits of the uptime when Windows queued the event.
    // Recover its age modulo 2^32 so idle periods and tick wrap cannot block a fresh gesture.
    internal static long ExpandTime(int queued, long now) => now - unchecked((uint)(now - queued));
    private static long MessageTime() => ExpandTime(GetMessageTime(), GetTickCount64());

    private void WatchRelease(uint key)
    {
        primary = key;
        fallback.Start();
    }

    private void CheckRelease(object? sender, EventArgs e)
    {
        if (!registered || !chord.Pending) return;
        // A desktop transition can make GetAsyncKeyState return zero for every key.
        if (GetForegroundWindow() == 0) { Reset(); return; }
        bool fire = chord.Sample(Down((int)primary), GetTickCount64());
        if (!chord.Pending) fallback.Stop();
        if (fire) Released?.Invoke();
    }

    internal bool Enabled => registered;
    internal bool Enable(out string? error)
    {
        error = null;
        if (registered) return true;
        // Background keyboard state is needed only to resolve the configured release gesture.
        // Do not consume normal keyboard messages, translate them to text, log or retain them.
        var device = new Registration { UsagePage = 1, Usage = 6, Flags = 0x00002100, Target = window };
        if (!RegisterRawInputDevices([device], 1, (uint)Marshal.SizeOf<Registration>()))
        {
            error = $"无法监听松开事件（Windows 错误 {Marshal.GetLastPInvokeError()}）。";
            return false;
        }
        fallback.Tick += CheckRelease;
        registered = true;
        Reset();
        return true;
    }

    internal void Reset(uint? suppressKey = null)
    {
        fallback.Stop();
        chord.Reset(suppressUntilUp: suppressKey.HasValue);
        if (!registered) return;
        if (suppressKey is uint key) WatchRelease(key);
        modifiers = (Down(0x12) ? HotkeySpec.Alt : 0) | (Down(0x11) ? HotkeySpec.Ctrl : 0) |
            (Down(0x10) ? HotkeySpec.Shift : 0) | (Down(0x5B) || Down(0x5C) ? HotkeySpec.Win : 0);
    }

    private static bool Down(int key) => GetAsyncKeyState(key) < 0;

    internal bool Process(nint raw, HotkeySpec spec)
    {
        if (!registered) return false;
        uint size = (uint)Marshal.SizeOf<KeyboardPacket>();
        uint read = GetRawInputData(raw, 0x10000003, out var packet, ref size, (uint)Marshal.SizeOf<RawHeader>());
        if (read == uint.MaxValue || packet.Header.Type != 1) return false;
        uint key = packet.Keyboard.VirtualKey;
        if (packet.Keyboard.MakeCode == 0xFF || key is 0 or >= 0xFF) return false;
        bool up = (packet.Keyboard.Flags & 1) != 0;
        uint modifier = key switch
        {
            0x12 or 0xA4 or 0xA5 => HotkeySpec.Alt, 0x11 or 0xA2 or 0xA3 => HotkeySpec.Ctrl,
            0x10 or 0xA0 or 0xA1 => HotkeySpec.Shift, 0x5B or 0x5C => HotkeySpec.Win, _ => 0
        };
        if (modifier != 0) modifiers = up ? modifiers & ~modifier : modifiers | modifier;
        bool fire = chord.Input(spec, key, modifiers, packet.Header.Device, up,
            key == spec.Key ? MessageTime() : null, modifier);
        if (!chord.Pending) fallback.Stop();
        return fire;
    }

    public void Dispose()
    {
        if (!registered) return;
        var remove = new Registration { UsagePage = 1, Usage = 6, Flags = 1 };
        RegisterRawInputDevices([remove], 1, (uint)Marshal.SizeOf<Registration>());
        fallback.Stop();
        fallback.Tick -= CheckRelease;
        registered = false;
        chord.Reset();
        modifiers = 0;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Registration { public ushort UsagePage, Usage; public uint Flags; public nint Target; }
    [StructLayout(LayoutKind.Sequential)]
    private struct RawHeader { public uint Type, Size; public nint Device, WParam; }
    [StructLayout(LayoutKind.Sequential)]
    private struct RawKeyboard { public ushort MakeCode, Flags, Reserved, VirtualKey; public uint Message, Extra; }
    [StructLayout(LayoutKind.Sequential)]
    private struct KeyboardPacket { public RawHeader Header; public RawKeyboard Keyboard; }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterRawInputDevices([In] Registration[] devices, uint count, uint size);
    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint GetRawInputData(nint raw, uint command, out KeyboardPacket data, ref uint size, uint headerSize);
    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")]
    private static extern int GetMessageTime();
    [DllImport("kernel32.dll")]
    private static extern long GetTickCount64();
    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();
}
