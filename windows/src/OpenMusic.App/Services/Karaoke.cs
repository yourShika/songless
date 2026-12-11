using OpenMusic.Core;

namespace OpenMusic.App.Services;

/// <summary>
/// Karaoke in the lyrics (iOS <c>AppModel.karaoke</c>): one switch for every lyrics view (the pane, Now Playing, full
/// screen), not kept across launches. It ends when no lyrics are on screen any more, and ending it turns Reduce Vocals
/// off. UI thread.
/// </summary>
internal static class Karaoke
{
    private static bool _on;

    public static bool IsOn
    {
        get => _on;
        set
        {
            if (_on == value) return;
            _on = value;
            if (!value) VocalReduction.Amount = 0;
            Log.Info($"karaoke: {(value ? "on" : "off")}");
            Changed?.Invoke();
        }
    }

    public static event Action? Changed;

    /// <summary>The Lyrics Style setting, calmed when Windows' animation effects are off (Bounce and Wave fade like Classic).</summary>
    public static string Style
    {
        get
        {
            var style = App.Services.Settings.Values.LyricsStyle;
            if (style is not ("glow" or "focus" or "bounce" or "wave")) return "classic";
            return !Controls.Motion.Enabled && style is "bounce" or "wave" ? "classic" : style;
        }
    }

    /// <summary>The five styles, in order: id, title, what it does (iOS <c>LyricsStyle</c>).</summary>
    public static IReadOnlyList<(string Id, string Title, string Detail)> Styles =>
    [
        ("classic", Strings.T("Classic"), Strings.T("The sung line lights up, the others dim.")),
        ("glow", Strings.T("Glow"), Strings.T("The sung line glows in the song's color.")),
        ("focus", Strings.T("Focus"), Strings.T("The sung line grows, the others blur the further away they are.")),
        ("bounce", Strings.T("Bounce"), Strings.T("Each new line springs up.")),
        ("wave", Strings.T("Wave"), Strings.T("The words of each new line rise one after another.")),
    ];
}
