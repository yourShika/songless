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
        TransitionStyle.Auto => T("Listens to both songs and picks what suits them: how they meet, on which bar, and for how many beats."),
        TransitionStyle.Blend => T("The beats line up, the next song comes in without its bass, and the bass lines swap on a bar."),
        TransitionStyle.Filter => T("The song closes through a falling filter while the next one opens from thin to full."),
        TransitionStyle.Echo => T("The last beat echoes away while the next song starts on the bar."),
        TransitionStyle.Cut => T("Straight into the next song, on the beat."),
        _ => T("A plain crossfade, without matching beats."),
    };

    /// <summary>What Automatic does with the two songs at hand.</summary>
    public static string Detail(FlowRecipe recipe) => recipe switch
    {
        FlowRecipe.Drop => T("The next song builds up underneath, and its drop takes over."),
        FlowRecipe.Quick => T("A short mix on one beat, then the next song has the bass."),
        FlowRecipe.Handover => T("Highs, middle and bass pass to the next song one after another."),
        FlowRecipe.Wash => T("This song sinks away under the next one, on one beat."),
        FlowRecipe.Lift => T("This song thins out, then the next one comes in at full strength on its first beat."),
        FlowRecipe.Dive => T("This song grows muffled, then the next one comes in at full strength on its first beat."),
        FlowRecipe.Trail => T("This song stops on the next one's first beat, and its last sound trails off."),
        FlowRecipe.Sink => T("This song sinks away while the quiet start of the next one comes up."),
        FlowRecipe.PlayOut => T("This song plays out, and the next one comes up under its quiet ending."),
        FlowRecipe.Cut => Detail(TransitionStyle.Cut),
        _ => Detail(TransitionStyle.Blend),
    };

    /// <summary>The way Automatic found, by name ("Drop In").</summary>
    public static string Title(FlowRecipe recipe) => recipe switch
    {
        FlowRecipe.Drop => T("Drop In"),
        FlowRecipe.Quick => T("Quick Mix"),
        FlowRecipe.Handover => T("Handover"),
        FlowRecipe.Wash => T("Wash Out"),
        FlowRecipe.Lift => T("Lift"),
        FlowRecipe.Dive => T("Dive"),
        FlowRecipe.Trail => T("Trail Off"),
        FlowRecipe.Sink => T("Sink Away"),
        FlowRecipe.Cut => T("Cut on the Beat"),
        FlowRecipe.PlayOut => T("Play Out"),
        _ => T("Blend"),
    };

    /// <summary>The ways of Flow Experimental.</summary>
    public static string Title(FlowBlend blend) => blend switch
    {
        FlowBlend.Silk => T("Silk Blend"),
        FlowBlend.Harmonic => T("Harmonic Blend"),
        FlowBlend.Bass => T("Smooth Bass Transfer"),
        FlowBlend.Floating => T("Floating"),
        FlowBlend.Layered => T("Layered Blend"),
        FlowBlend.Vocal => T("Vocal Safe"),
        FlowBlend.Outro => T("Natural Outro"),
        FlowBlend.Invisible => T("Invisible"),
        FlowBlend.Bridge => T("Energy Bridge"),
        FlowBlend.Rhythm => T("Rhythm Blend"),
        FlowBlend.Separation => T("Soft Separation"),
        _ => T("Ambient Blend"),
    };

    public static string Detail(FlowBlend blend) => blend switch
    {
        FlowBlend.Silk => T("The two songs melt into each other, all of the sound almost together."),
        FlowBlend.Harmonic => T("Beats and keys fit, so both play together for a long time, the next one first softly underneath."),
        FlowBlend.Bass => T("The next song comes in without its bass, then takes it over on a bar."),
        FlowBlend.Floating => T("This song dies away while the next one rises from the background."),
        FlowBlend.Layered => T("First the top, then the middle, then the bass goes to the next song."),
        FlowBlend.Vocal => T("The voices change over where nobody sings."),
        FlowBlend.Outro => T("The ending is heard almost to its end, with the next song coming in under it."),
        FlowBlend.Invisible => T("A short, plain crossfade. These songs need no more."),
        FlowBlend.Bridge => T("One song is much louder than the other, so their levels meet first."),
        FlowBlend.Rhythm => T("On one beat and brief: the drums change over within a beat."),
        FlowBlend.Separation => T("These songs don't go together: this one leaves, a breath, then the next one comes."),
        _ => T("Calm music without a beat: very long and very slow."),
    };

    /// <summary>Why Flow Experimental chose a way.</summary>
    public static string Why(FlowReason reason) => reason switch
    {
        FlowReason.Kept => T("You kept this way for these two songs."),
        FlowReason.SameBeat => T("Both songs run on one beat."),
        FlowReason.TemposApart => T("Their tempos are too far apart to match."),
        FlowReason.NoBeat => T("At least one song has no steady beat."),
        FlowReason.KeysFit => T("Their keys go together."),
        FlowReason.KeysClash => T("Their keys clash, so they are together only briefly."),
        FlowReason.BothBass => T("Both have strong bass, so only one plays it at a time."),
        FlowReason.Voices => T("The voices keep out of each other's way."),
        FlowReason.QuietEnding => T("This song has a quiet ending."),
        FlowReason.QuietStart => T("The next song starts quietly."),
        FlowReason.LevelsApart => T("One song is much louder than the other."),
        FlowReason.Calm => T("Both songs are calm there."),
        FlowReason.Alike => T("The songs already go together well."),
        _ => T("Not everything could be measured, so it stays simple."),
    };

    /// <summary>A planned transition's way: what Flow found, else the style.</summary>
    public static string Way(FlowPlan plan) => Way(plan.Style, plan.Recipe, plan.Score?.Blend);

    /// <summary>The same for what is shown while it plays: one made for the two songs is the listener's own, whatever it came
    /// from.</summary>
    public static string Way(FlowMark mark) => mark.IsOwn ? T("Your Transition") : Way(mark.Style, mark.Recipe, mark.Blend);

    private static string Way(TransitionStyle style, FlowRecipe? recipe, FlowBlend? blend) =>
        blend is { } b ? Title(b) : recipe is { } r ? Title(r) : Title(style);

    /// <summary>What a planned transition does, in a sentence.</summary>
    public static string Detail(FlowPlan plan) =>
        plan.Score is { } score ? Detail(score.Blend) : plan.Recipe is { } recipe ? Detail(recipe) : Detail(plan.Style);

    /// <summary>"11 s".</summary>
    public static string Seconds(double seconds) => F("{0} s", (int)Math.Round(seconds, MidpointRounding.AwayFromZero));

    /// <summary>"Transition at 3:58 · Harmonic Blend · 11 s" (a cut has no length). Without the <paramref name="way"/>:
    /// "Transition at 3:58 · 11 s". One made for the two songs: "Your Transition at 3:58 · 11 s", either way.</summary>
    public static string Line(FlowMark mark, bool way = true)
    {
        var line = F(mark.IsOwn ? "Your Transition at {0}" : "Transition at {0}", ViewModels.Format.Time(mark.Start));
        if (way && !mark.IsOwn) line += $" · {Way(mark)}";
        return mark.Length >= 0.5 ? $"{line} · {Seconds(mark.Length)}" : line;
    }

    /// <summary>"16 beats".</summary>
    public static string Beats(int beats) => F("{0} beats", beats);

    /// <summary>A length to pick: "Automatic" (Flow picks it for each pair of songs) or "16 beats".</summary>
    public static string Length(int beats) => beats == TransitionChoice.AutomaticBeats ? T("Automatic") : Beats(beats);

    /// <summary>"Blend · 16 beats", "Blend · Automatic Length" (Flow (Automatic) alone: its text says it picks the
    /// length), "Silk Blend" for a way of Flow Experimental kept for two songs, or "Transition" when the song has none of its own.</summary>
    /// <param name="isOwn">Made for two songs: "Your Transition · Blend · 16 beats" (<see cref="TransitionWording"/>).</param>
    public static string Line(TransitionChoice? choice, bool isOwn = false)
    {
        return choice is null ? T("Transition") : Line(TransitionWording.Of(choice, isOwn));
    }

    /// <summary>The same, and shorter for where that doesn't fit (<see cref="TransitionWording.Forms"/>).</summary>
    public static string[] Lines(TransitionChoice choice, bool isOwn) => [.. TransitionWording.Of(choice, isOwn).Forms().Select(Line)];

    private static string Line(TransitionWording words)
    {
        var way = words.IsCustom ? T("Custom") : words.Blend is { } blend ? Title(blend) : words.Style is { } style ? Title(style) : null;
        var line = !words.IsOwn ? way! : way is null ? T("Your Transition") : $"{T("Your Transition")} · {way}";
        return words.Beats is { } beats ? $"{line} · {Beats(beats)}" : words.SaysAutomaticLength ? F("{0} · Automatic Length", line) : line;
    }

    /// <summary>Under a length picker while the length is automatic.</summary>
    public static string AutomaticLengthDetail => T("Flow picks how many beats each transition takes, to fit the two songs.");

    /// <summary>A tempo as the playlist rows and the editor show it ("124 BPM").</summary>
    public static string Bpm(double bpm) => F("{0} BPM", Math.Round(bpm).ToString("0", System.Globalization.CultureInfo.CurrentCulture));
}
