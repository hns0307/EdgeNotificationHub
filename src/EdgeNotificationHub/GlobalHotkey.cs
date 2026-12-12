using System.Runtime.InteropServices;

namespace EdgeNotificationHub;

internal readonly record struct HotkeySpec(uint Modifiers, uint Key)
{
    private const uint Alt = 1, Ctrl = 2, Shift = 4;
    internal static HotkeySpec Default => new(Ctrl | Alt, 0x20);

    internal static bool TryParse(string text, out HotkeySpec spec)
    {
        spec = default;
        var parts = text.Split('+', StringSplitOptions.TrimEntries);
        uint modifiers = 0;
        foreach (var part in parts[..^1])
        {
            uint flag = part.ToUpperInvariant() switch
            {
                "ALT" => Alt,
                "CTRL" => Ctrl,
                "SHIFT" => Shift,
                _ => 0U
            };
            if (flag == 0 || (modifiers & flag) != 0)
                return false;
            modifiers |= flag;
        }

        var keyName = parts[^1].ToUpperInvariant();
        uint key = keyName switch
        {
            "SPACE" => 0x20,
            { Length: 1 } when keyName[0] is (>= 'A' and <= 'Z') or (>= '0' and <= '9') => keyName[0],
            _ when keyName.StartsWith('F') && int.TryParse(keyName.AsSpan(1), out int n) && n is >= 1 and <= 11
                => (uint)(0x6F + n),
            _ => 0
        };

        if (key == 0 || modifiers is not (3 or 5 or 6 or 7))
            return false;
        spec = new(modifiers, key);
        return true;
    }

    public override string ToString()
    {
        string keyName = Key switch
        {
            0x20 => "Space",
            >= 0x70 and <= 0x7A => $"F{Key - 0x6F}",
            _ => ((char)Key).ToString()
        };
        return ((Modifiers & Ctrl) != 0 ? "Ctrl+" : "") +
            ((Modifiers & Alt) != 0 ? "Alt+" : "") +
            ((Modifiers & Shift) != 0 ? "Shift+" : "") + keyName;
    }
}

internal sealed class GlobalHotkey(nint handle) : IDisposable
{
    private int registration;
    internal HotkeySpec? Current { get; private set; }
    internal bool Matches(nint id) => registration != 0 && id == registration;

    internal bool TryChange(HotkeySpec spec, out string? error)
    {
        error = null;
        if (Current == spec)
            return true;
        int next = registration == 1 ? 2 : 1;
        if (!NativeWindow.RegisterHotKey(handle, next, spec.Modifiers | 0x4000, spec.Key))
        {
            int code = Marshal.GetLastPInvokeError();
            error = code == 1409 ? $"快捷键 {spec} 已被占用，请换一个组合。" : $"无法注册 {spec}（Windows 错误 {code}）。";
            return false;
        }

        if (registration != 0)
            NativeWindow.UnregisterHotKey(handle, registration);
        registration = next;
        Current = spec;
        return true;
    }

    public void Dispose()
    {
        if (registration != 0)
            NativeWindow.UnregisterHotKey(handle, registration);
        registration = 0;
        Current = null;
    }
}
