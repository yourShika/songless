using OpenMusic.Core;
using static OpenMusic.App.Services.Strings;

namespace OpenMusic.App.Services;

/// <summary>Flow's words, as the iPhone's FlowViews has them (TransitionStyle.title/detail, transitionLine).</summary>
public static class FlowText
{
    public static string Title(TransitionStyle style) => style switch
    {
        TransitionStyle.Auto => T("Flow (Automatic)"),
        TransitionStyle.Blend => T("Blend"),
        TransitionStyle.Filter => T("Filter Sweep"),
        TransitionStyle.Echo => T("Echo Out"),
        TransitionStyle.Cut => T("Cut on the Beat"),
        _ => T("Crossfade"),
    };

    public static string Detail(TransitionStyle style) => style switch
    {
        TransitionStyle.Auto => T("Picks for every pair of songs: a blend when their beats fit, a filter sweep when they don't, and how many beats it takes."),
        TransitionStyle.Blend => T("The beats line up, the next song comes in without its bass, and the bass lines swap on a bar."),
        TransitionStyle.Filter => T("The song closes through a falling filter while the next one opens from thin to full."),
        TransitionStyle.Echo => T("The last beat echoes away while the next song starts on the bar."),
        TransitionStyle.Cut => T("Straight into the next song, on the beat."),
        _ => T("A plain crossfade, without matching beats."),
    };

    /// <summary>"16 beats".</summary>
    public static string Beats(int beats) => F("{0} beats", beats);

    /// <summary>A length to pick: "Automatic" (Flow picks it for each pair of songs) or "16 beats".</summary>
    public static string Length(int beats) => beats == TransitionChoice.AutomaticBeats ? T("Automatic") : Beats(beats);

    /// <summary>"Blend · 16 beats", "Blend · Automatic Length" (Flow (Automatic) alone: its text says it picks the
    /// length), or "Transition" when the song has none of its own.</summary>
    public static string Line(TransitionChoice? choice) =>
        choice is null ? T("Transition")
        : choice.Style == TransitionStyle.Cut ? Title(choice.Style)
        : !choice.IsAutomaticLength ? $"{Title(choice.Style)} · {Beats(choice.Beats)}"
        : choice.Style == TransitionStyle.Auto ? Title(choice.Style)
        : F("{0} · Automatic Length", Title(choice.Style));

    /// <summary>Under a length picker while the length is automatic.</summary>
    public static string AutomaticLengthDetail => T("Flow picks how many beats each transition takes, to fit the two songs.");

    /// <summary>A tempo as the playlist rows and the editor show it ("124 BPM").</summary>
    public static string Bpm(double bpm) => F("{0} BPM", Math.Round(bpm).ToString("0", System.Globalization.CultureInfo.CurrentCulture));
}
