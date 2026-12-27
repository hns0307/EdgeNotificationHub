using System.Runtime.InteropServices;

namespace EdgeNotificationHub;

internal readonly record struct HotkeySpec(uint Modifiers, uint Key)
{
    internal const uint Alt = 1, Ctrl = 2, Shift = 4, Win = 8;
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
                "WIN" => Win,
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
            "HOME" => 0x24, "END" => 0x23, "PAGEUP" => 0x21, "PAGEDOWN" => 0x22,
            "INSERT" => 0x2D, "LEFT" => 0x25, "UP" => 0x26, "RIGHT" => 0x27, "DOWN" => 0x28,
            { Length: 1 } when keyName[0] is (>= 'A' and <= 'Z') or (>= '0' and <= '9') => keyName[0],
            _ when keyName.StartsWith('F') && int.TryParse(keyName.AsSpan(1), out int n) && n is >= 1 and <= 24 && n != 12
                => (uint)(0x6F + n),
            _ => 0
        };

        if (key == 0 || (modifiers == 0 && key is not (>= 0x70 and <= 0x87)))
            return false;
        spec = new(modifiers, key);
        return true;
    }

    // Persisted settings bypass the editor. A numeric virtual key can even
    // format as another key name, so require an exact round trip.
    internal bool Supported => TryParse(ToString(), out var parsed) && parsed == this;
    internal string EditorText => Supported ? ToString() : "";

    internal string ModifierPrefix => ((Modifiers & Ctrl) != 0 ? "Ctrl+" : "") +
        ((Modifiers & Alt) != 0 ? "Alt+" : "") + ((Modifiers & Shift) != 0 ? "Shift+" : "") +
        ((Modifiers & Win) != 0 ? "Win+" : "");

    public override string ToString()
    {
        string keyName = Key switch
        {
            0x20 => "Space",
            0x24 => "Home", 0x23 => "End", 0x21 => "PageUp", 0x22 => "PageDown",
            0x2D => "Insert", 0x25 => "Left", 0x26 => "Up", 0x27 => "Right", 0x28 => "Down",
            >= 0x70 and <= 0x87 => $"F{Key - 0x6F}",
            _ => ((char)Key).ToString()
        };
        return ModifierPrefix + keyName;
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
