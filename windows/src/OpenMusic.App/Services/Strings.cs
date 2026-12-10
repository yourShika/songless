using System.Globalization;
using Microsoft.Windows.ApplicationModel.Resources;

namespace OpenMusic.App.Services;

/// <summary>
/// The app's text in the language picked in Settings › Language (System, English, Deutsch, Polski), from
/// <c>Strings/&lt;lang&gt;/Resources.resw</c> (made from the iPhone app's Localizable.strings by
/// scripts/windows-strings.py). XAML uses <c>x:Uid</c>; code asks here, with the English text as the fallback so a
/// missing key never shows a key name. The language applies at launch (<see cref="Apply"/>).
/// </summary>
public static class Strings
{
    public static readonly string[] Languages = ["en", "de", "pl"];
    private static ResourceManager? _manager;
    private static ResourceContext? _context;
    private static ResourceMap? _map;

    /// <summary>The language in use: the setting, else Windows' first language we have, else English.</summary>
    public static string Current { get; private set; } = "en";

    /// <summary>Picks the language before any window exists, so XAML's x:Uid text and code agree.</summary>
    public static void Apply(string setting)
    {
        Current = Resolve(setting);
        try
        {
            Microsoft.Windows.Globalization.ApplicationLanguages.PrimaryLanguageOverride = Current switch { "de" => "de-DE", "pl" => "pl-PL", _ => "en-US" };
        }
        catch (Exception e)
        {
            Log.Error($"language override: {e.GetType().Name}");
        }
        CultureInfo.DefaultThreadCurrentUICulture = new CultureInfo(Current switch { "de" => "de-DE", "pl" => "pl-PL", _ => "en-US" });
        try
        {
            _manager = new ResourceManager();
            _context = _manager.CreateResourceContext();
            _context.QualifierValues["Language"] = Current switch { "de" => "de-DE", "pl" => "pl-PL", _ => "en-US" };
            _map = _manager.MainResourceMap.TryGetSubtree("Resources");
        }
        catch (Exception e)
        {
            Log.Error($"strings: {e.GetType().Name}: {e.Message}");
        }
    }

    public static string Resolve(string setting)
    {
        if (Languages.Contains(setting)) return setting;
        foreach (var tag in Windows.System.UserProfile.GlobalizationPreferences.Languages)
        {
            var two = tag.Split('-')[0].ToLowerInvariant();
            if (Languages.Contains(two)) return two;
        }
        return "en";
    }

    /// <summary>The text for this English text, translated when the iPhone app (or scripts/windows-strings-extra.json)
    /// has it. Placeholders are .NET's ({0}); the resource name is "T_" + FNV-1a of the English text, as
    /// scripts/windows-strings.py names them.</summary>
    public static string T(string english) => Lookup(Name(english), english);

    /// <summary><see cref="T"/> with {0}-style arguments.</summary>
    public static string F(string english, params object?[] args) =>
        string.Format(CultureInfo.CurrentCulture, T(english), args);

    public static string Name(string english)
    {
        var h = 0x811C9DC5u;
        foreach (var b in System.Text.Encoding.UTF8.GetBytes(english))
        {
            h ^= b;
            h *= 0x01000193u;
        }
        return "T_" + h.ToString("X8", CultureInfo.InvariantCulture);
    }

    /// <summary>Older call sites: the key is ignored, the English text is what's looked up.</summary>
    public static string Get(string key, string english) => T(english);

    private static string Lookup(string key, string english)
    {
        if (_map is null || _context is null) return english;
        try
        {
            var value = _map.TryGetValue(key, _context)?.ValueAsString;
            return string.IsNullOrEmpty(value) ? english : value;
        }
        catch (Exception)
        {
            return english;
        }
    }

    public static string Format(string key, string english, params object?[] args) => F(english, args);
}
