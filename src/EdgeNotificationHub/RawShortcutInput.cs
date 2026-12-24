using System.Runtime.InteropServices;

namespace EdgeNotificationHub;

internal enum HotkeyTrigger { Press, Release }

internal sealed class ReleaseChord
{
    private nint? owner;
    private bool armed;
    private bool suppressUntilUp;

    internal bool Input(HotkeySpec chord, uint key, uint modifiers, nint device, bool up)
    {
        if (key != chord.Key)
        {
            if (!up) armed = false;
            return false;
        }

        // WM_HOTKEY can finish recording before WM_INPUT delivers the same press.
        // Ignore that press and its repeats, even if the raw keydown arrived first.
        if (suppressUntilUp)
        {
            if (up) Reset();
            return false;
        }

        if (up)
        {
            if (owner != device) return false;
            bool fire = armed;
            Reset();
            return fire;
        }
        if (owner is null)
        {
            owner = device;
            armed = chord.Modifiers == modifiers;
        }
        else if (owner != device)
            armed = false;
        return false;
    }

    internal void Reset(bool suppressUntilUp = false)
    {
        owner = null;
        armed = false;
        this.suppressUntilUp = suppressUntilUp;
    }
}

internal sealed class RawShortcutInput(nint window) : IDisposable
{
    internal const int InputMessage = 0x00FF, DeviceChangeMessage = 0x00FE;
    private readonly ReleaseChord chord = new();
    private bool registered;
    private uint modifiers;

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
        registered = true;
        Reset();
        return true;
    }

    internal void Reset(bool suppressUntilUp = false)
    {
        chord.Reset(suppressUntilUp);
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
        return chord.Input(spec, key, modifiers, packet.Header.Device, up);
    }

    public void Dispose()
    {
        if (!registered) return;
        var remove = new Registration { UsagePage = 1, Usage = 6, Flags = 1 };
        RegisterRawInputDevices([remove], 1, (uint)Marshal.SizeOf<Registration>());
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
}
