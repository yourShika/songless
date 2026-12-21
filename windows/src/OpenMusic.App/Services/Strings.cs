using System.Globalization;
using Microsoft.Windows.ApplicationModel.Resources;
using OpenMusic.Core;
using OpenMusic.Core.Support;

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
    /// <summary>The region as Windows has it, before <see cref="Apply"/>.</summary>
    private static readonly CultureInfo Region = CultureInfo.CurrentCulture;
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
        CultureInfo.DefaultThreadCurrentCulture = RegionFormats.For(Current, Region);
        AlbumFootnote.Songs = ViewModels.Format.SongCount;
        AlbumFootnote.Minutes = n => F("{0} minutes", n);
        AlbumFootnote.Hours = (h, m) => F("{0} hr {1} min", h, m);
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

    /// <summary>An error for the listener in the app's language: the ones Songless itself says (a sign-in's) are translated,
    /// a service's own text stays as it came.</summary>
    public static string Error(Exception e) =>
        e is ProviderException { Kind: ProviderErrorKind.Decoding, Detail: { } detail } && T(detail) is var said && said != detail ? said : T(e.Message);

    /// <summary><see cref="T"/> with {0}-style arguments. A text with a count ("{0} songs", from the iPhone's
    /// Localizable.stringsdict) comes in the form the number asks for, so the number itself has to be passed, or
    /// <see cref="Count"/>.</summary>
    public static string F(string english, params object?[] args)
    {
        var text = T(english);
        return Plurals.Has(text) ? Plurals.Fill(text, Current, CultureInfo.CurrentCulture, args) : string.Format(CultureInfo.CurrentCulture, text, args);
    }

    /// <summary>A count for <see cref="F"/> with its thousands apart ("1,234").</summary>
    public static Counted Count(int n) => new(n, n.ToString("N0", CultureInfo.CurrentCulture));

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

    /// <summary>
    /// Translates the fixed English text a XAML file sets (Text, Content, headers, placeholders, tooltips, automation
    /// names) by walking its elements, so the XAML can keep plain English. Call right after InitializeComponent, before
    /// x:Bind fills in data (a song called "Home" must stay "Home"). Text without a translation stays as it is.
    /// </summary>
    public static void Localize(object? node)
    {
        Translate(node);
        // In every language: a button showing an icon and a word is named by the word (BUG-23).
        AccessibleNames.Fill(node);
    }

    private static void Translate(object? node)
    {
        if (Current == "en" || node is null) return;
        if (node is Microsoft.UI.Xaml.DependencyObject d)
        {
            if (Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(d) is { Length: > 0 } name)
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(d, T(name));
            if (Microsoft.UI.Xaml.Controls.ToolTipService.GetToolTip(d) is string tip)
                Microsoft.UI.Xaml.Controls.ToolTipService.SetToolTip(d, T(tip));
        }
        switch (node)
        {
            case Microsoft.UI.Xaml.Controls.TextBlock text:
                LocalizeInlines(text.Inlines);
                break;
            case Microsoft.UI.Xaml.Controls.TextBox box:
                if (box.Header is string header) box.Header = T(header);
                if (!string.IsNullOrEmpty(box.PlaceholderText)) box.PlaceholderText = T(box.PlaceholderText);
                break;
            case Microsoft.UI.Xaml.Controls.AutoSuggestBox suggest:
                if (!string.IsNullOrEmpty(suggest.PlaceholderText)) suggest.PlaceholderText = T(suggest.PlaceholderText);
                break;
            case Microsoft.UI.Xaml.Controls.SelectorBar bar:
                foreach (var item in bar.Items) item.Text = T(item.Text);
                break;
            case Microsoft.UI.Xaml.Controls.InfoBar info:
                if (!string.IsNullOrEmpty(info.Title)) info.Title = T(info.Title);
                if (!string.IsNullOrEmpty(info.Message)) info.Message = T(info.Message);
                Translate(info.ActionButton);
                Translate(info.Content);
                break;
            case Microsoft.UI.Xaml.Controls.NavigationView nav:
                foreach (var item in nav.MenuItems) Translate(item);
                foreach (var item in nav.FooterMenuItems) Translate(item);
                Translate(nav.PaneHeader);
                Translate(nav.PaneFooter);
                Translate(nav.Content);
                break;
            case Microsoft.UI.Xaml.Controls.NavigationViewItem item:
                if (item.Content is string label) item.Content = T(label);
                foreach (var child in item.MenuItems) Translate(child);
                break;
            case Microsoft.UI.Xaml.Controls.NavigationViewItemHeader itemHeader:
                if (itemHeader.Content is string label2) itemHeader.Content = T(label2);
                break;
            case Microsoft.UI.Xaml.Controls.ToggleSwitch toggle:
                if (toggle.Header is string toggleHeader) toggle.Header = T(toggleHeader);
                break;
            case Microsoft.UI.Xaml.Controls.ContentControl content:
                if (content.Content is string value) content.Content = T(value);
                else Translate(content.Content);
                if (content is Microsoft.UI.Xaml.Controls.Button { Flyout: Microsoft.UI.Xaml.Controls.Flyout flyout }) Translate(flyout.Content);
                break;
            case Microsoft.UI.Xaml.Controls.UserControl user:
                Translate(user.Content);
                break;
            case Microsoft.UI.Xaml.Controls.Panel panel:
                foreach (var child in panel.Children) Translate(child);
                break;
            case Microsoft.UI.Xaml.Controls.Border border:
                Translate(border.Child);
                break;
            case Microsoft.UI.Xaml.Controls.Viewbox viewbox:
                Translate(viewbox.Child);
                break;
            case Microsoft.UI.Xaml.Controls.ListViewBase list:
                Translate(list.Header);
                Translate(list.Footer);
                break;
            case Microsoft.UI.Xaml.Controls.ItemsControl items:
                foreach (var item in items.Items) Translate(item);
                break;
        }
    }

    private static void LocalizeInlines(Microsoft.UI.Xaml.Documents.InlineCollection inlines)
    {
        foreach (var inline in inlines)
        {
            if (inline is Microsoft.UI.Xaml.Documents.Run run) run.Text = T(run.Text);
            else if (inline is Microsoft.UI.Xaml.Documents.Span span) LocalizeInlines(span.Inlines);
        }
    }
}
