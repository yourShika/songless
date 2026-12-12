using System.Globalization;

namespace OpenMusic.Core.Support;

/// <summary>What a system-wide hotkey does.</summary>
public enum HotkeyAction
{
    PlayPause,
    Next,
    Previous,
    Like,
    VolumeUp,
    VolumeDown,
    // Without keys until the listener picks some.
    WhatsPlaying,
    Back10,
    Forward10,
    Shuffle,
    MiniPlayer,
}

/// <summary>Modifier keys, with RegisterHotKey's values (MOD_ALT, MOD_CONTROL, MOD_SHIFT, MOD_WIN).</summary>
[Flags]
public enum HotkeyModifiers : uint
{
    None = 0,
    Alt = 1,
    Control = 2,
    Shift = 4,
    Windows = 8,
}

/// <summary>
/// A key combination for a system-wide hotkey ("Ctrl+Alt+Space"): modifiers plus one Windows virtual-key code. Text
/// round-trips through <see cref="Parse"/> and <see cref="ToString"/>, which is how Settings saves it.
/// </summary>
public readonly record struct HotkeyGesture(HotkeyModifiers Modifiers, uint Key)
{
    private static readonly (string Name, uint Key)[] Named =
    [
        ("Space", 0x20), ("PageUp", 0x21), ("PageDown", 0x22), ("End", 0x23), ("Home", 0x24),
        ("Left", 0x25), ("Up", 0x26), ("Right", 0x27), ("Down", 0x28), ("Insert", 0x2D), ("Delete", 0x2E),
        ("Pause", 0x13), ("Enter", 0x0D), ("Tab", 0x09), ("Backspace", 0x08),
        ("Num0", 0x60), ("Num1", 0x61), ("Num2", 0x62), ("Num3", 0x63), ("Num4", 0x64),
        ("Num5", 0x65), ("Num6", 0x66), ("Num7", 0x67), ("Num8", 0x68), ("Num9", 0x69),
        ("NumMultiply", 0x6A), ("NumPlus", 0x6B), ("NumMinus", 0x6D), ("NumDecimal", 0x6E), ("NumDivide", 0x6F),
        (";", 0xBA), ("=", 0xBB), (",", 0xBC), ("-", 0xBD), (".", 0xBE), ("/", 0xBF), ("`", 0xC0),
        ("[", 0xDB), ("\\", 0xDC), ("]", 0xDD), ("'", 0xDE),
    ];

    private static readonly Dictionary<string, string> Aliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Spacebar"] = "Space", ["PgUp"] = "PageUp", ["PgDn"] = "PageDown", ["PageDn"] = "PageDown", ["Ins"] = "Insert",
        ["Del"] = "Delete", ["Return"] = "Enter", ["ArrowLeft"] = "Left", ["ArrowRight"] = "Right", ["ArrowUp"] = "Up",
        ["ArrowDown"] = "Down", ["Plus"] = "=", ["Minus"] = "-", ["Comma"] = ",", ["Period"] = ".",
        ["Leertaste"] = "Space", ["Spacja"] = "Space",
    };

    /// <summary>The defaults Settings offers: Ctrl+Alt with Space, the arrows and L.</summary>
    public static HotkeyGesture Default(HotkeyAction action) => action switch
    {
        HotkeyAction.PlayPause => new(HotkeyModifiers.Control | HotkeyModifiers.Alt, 0x20),
        HotkeyAction.Next => new(HotkeyModifiers.Control | HotkeyModifiers.Alt, 0x27),
        HotkeyAction.Previous => new(HotkeyModifiers.Control | HotkeyModifiers.Alt, 0x25),
        HotkeyAction.Like => new(HotkeyModifiers.Control | HotkeyModifiers.Alt, 0x4C),
        HotkeyAction.VolumeUp => new(HotkeyModifiers.Control | HotkeyModifiers.Alt, 0x26),
        HotkeyAction.VolumeDown => new(HotkeyModifiers.Control | HotkeyModifiers.Alt, 0x28),
        _ => default,
    };

    public static IReadOnlyList<HotkeyAction> Actions { get; } = Enum.GetValues<HotkeyAction>();

    /// <summary>The name a setting is saved under ("playPause").</summary>
    public static string SettingName(HotkeyAction action)
    {
        var name = action.ToString();
        return char.ToLowerInvariant(name[0]) + name[1..];
    }

    public bool IsEmpty => Key == 0;

    /// <summary>A system-wide hotkey needs a modifier (a bare letter would steal typing everywhere); F13 to F24, which
    /// keyboards rarely have, may go without.</summary>
    public bool IsValid => Key != 0 && !IsModifierKey(Key) && (Modifiers != HotkeyModifiers.None || Key is >= 0x7C and <= 0x87);

    /// <summary>Shift, Ctrl, Alt and Windows themselves (generic, left and right), which can't be the key.</summary>
    public static bool IsModifierKey(uint key) => key is 0x10 or 0x11 or 0x12 or 0x5B or 0x5C or (>= 0xA0 and <= 0xA5);

    public override string ToString()
    {
        if (Key == 0) return "";
        var parts = new List<string>();
        if (Modifiers.HasFlag(HotkeyModifiers.Control)) parts.Add("Ctrl");
        if (Modifiers.HasFlag(HotkeyModifiers.Alt)) parts.Add("Alt");
        if (Modifiers.HasFlag(HotkeyModifiers.Shift)) parts.Add("Shift");
        if (Modifiers.HasFlag(HotkeyModifiers.Windows)) parts.Add("Win");
        parts.Add(KeyName(Key));
        return string.Join('+', parts);
    }

    public static string KeyName(uint key)
    {
        if (key is (>= 0x41 and <= 0x5A) or (>= 0x30 and <= 0x39)) return ((char)key).ToString();
        if (key is >= 0x70 and <= 0x87) return "F" + (key - 0x6F).ToString(CultureInfo.InvariantCulture);
        foreach (var (name, k) in Named)
            if (k == key) return name;
        return "0x" + key.ToString("X2", CultureInfo.InvariantCulture);
    }

    /// <summary>"Ctrl+Alt+Space", "ctrl + shift + f5", "Win+Alt+P". False for text that names no key, two keys, or
    /// an unknown name.</summary>
    public static bool TryParse(string? text, out HotkeyGesture gesture)
    {
        gesture = default;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var mods = HotkeyModifiers.None;
        uint key = 0;
        // "Ctrl++" names the plus key: split, then put back an empty last part as "+".
        var parts = text.Split('+').Select(p => p.Trim()).ToList();
        if (parts.Count >= 2 && parts[^1].Length == 0 && parts[^2].Length == 0)
        {
            parts.RemoveRange(parts.Count - 2, 2);
            parts.Add("=");
        }
        foreach (var part in parts)
        {
            if (part.Length == 0) return false;
            switch (part.ToLowerInvariant())
            {
                case "ctrl" or "control" or "strg": mods |= HotkeyModifiers.Control; continue;
                case "alt": mods |= HotkeyModifiers.Alt; continue;
                case "shift" or "umschalt": mods |= HotkeyModifiers.Shift; continue;
                case "win" or "windows" or "meta" or "super": mods |= HotkeyModifiers.Windows; continue;
            }
            if (key != 0) return false;
            if (ParseKey(part) is not { } k) return false;
            key = k;
        }
        if (key == 0) return false;
        gesture = new HotkeyGesture(mods, key);
        return true;
    }

    public static HotkeyGesture? Parse(string? text) => TryParse(text, out var g) ? g : null;

    private static uint? ParseKey(string part)
    {
        if (Aliases.TryGetValue(part, out var alias)) part = alias;
        if (part.Length == 1)
        {
            var c = char.ToUpperInvariant(part[0]);
            if (c is >= 'A' and <= 'Z' or >= '0' and <= '9') return c;
        }
        if (part.Length is 2 or 3 && part[0] is 'F' or 'f' && int.TryParse(part[1..], NumberStyles.None, CultureInfo.InvariantCulture, out var f) && f is >= 1 and <= 24)
            return (uint)(0x6F + f);
        foreach (var (name, k) in Named)
            if (string.Equals(name, part, StringComparison.OrdinalIgnoreCase)) return k;
        if (part.StartsWith("0x", StringComparison.OrdinalIgnoreCase) && uint.TryParse(part[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var hex) && hex is > 0 and < 0xFF)
            return hex;
        return null;
    }

    /// <summary>The gestures to register: the saved text per action, its default when nothing was saved, nothing when it
    /// was cleared (""), and the second of two actions with the same keys left out.</summary>
    public static IReadOnlyDictionary<HotkeyAction, HotkeyGesture> Resolve(IReadOnlyDictionary<string, string>? saved)
    {
        var result = new Dictionary<HotkeyAction, HotkeyGesture>();
        var taken = new HashSet<HotkeyGesture>();
        foreach (var action in Actions)
        {
            HotkeyGesture gesture;
            if (saved is not null && saved.TryGetValue(SettingName(action), out var text))
            {
                if (!TryParse(text, out gesture)) continue;
            }
            else gesture = Default(action);
            if (!gesture.IsValid || !taken.Add(gesture)) continue;
            result[action] = gesture;
        }
        return result;
    }
}
