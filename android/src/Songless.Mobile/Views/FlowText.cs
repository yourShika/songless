using System.Globalization;
using OpenMusic.Core;

namespace Songless.Mobile.Views;

/// <summary>The words and symbols of Flow and its transitions (FlowViews.swift).</summary>
public static class FlowText
{
    public static string Title(TransitionStyle style) => L.T(style switch
    {
        TransitionStyle.Auto => "Flow (Automatic)",
        TransitionStyle.Blend => "Blend",
        TransitionStyle.Filter => "Filter Sweep",
        TransitionStyle.Echo => "Echo Out",
        TransitionStyle.Cut => "Cut on the Beat",
        _ => "Crossfade",
    });

    public static string Detail(TransitionStyle style) => L.T(style switch
    {
        TransitionStyle.Auto => "Listens to both songs and picks what suits them: how they meet, on which bar, and for how many beats.",
        TransitionStyle.Blend => "The beats line up, the next song comes in without its bass, and the bass lines swap on a bar.",
        TransitionStyle.Filter => "The song closes through a falling filter while the next one opens from thin to full.",
        TransitionStyle.Echo => "The last beat echoes away while the next song starts on the bar.",
        TransitionStyle.Cut => "Straight into the next song, on the beat.",
        _ => "A plain crossfade, without matching beats.",
    });

    /// <summary>What Automatic does with the two songs at hand.</summary>
    public static string Detail(FlowRecipe recipe) => recipe switch
    {
        FlowRecipe.Drop => L.T("The next song builds up underneath, and its drop takes over."),
        FlowRecipe.Quick => L.T("A short mix on one beat, then the next song has the bass."),
        FlowRecipe.Handover => L.T("Highs, middle and bass pass to the next song one after another."),
        FlowRecipe.Wash => L.T("This song sinks away under the next one, on one beat."),
        FlowRecipe.Lift => L.T("This song thins out, then the next one comes in at full strength on its first beat."),
        FlowRecipe.Dive => L.T("This song grows muffled, then the next one comes in at full strength on its first beat."),
        FlowRecipe.Trail => L.T("This song stops on the next one's first beat, and its last sound trails off."),
        FlowRecipe.Sink => L.T("This song sinks away while the quiet start of the next one comes up."),
        FlowRecipe.PlayOut => L.T("This song plays out, and the next one comes up under its quiet ending."),
        FlowRecipe.Cut => Detail(TransitionStyle.Cut),
        _ => Detail(TransitionStyle.Blend),
    };

    /// <summary>Automatic's ways by name (Flow Classic).</summary>
    public static string Title(FlowRecipe recipe) => L.T(recipe switch
    {
        FlowRecipe.Drop => "Drop In",
        FlowRecipe.Quick => "Quick Mix",
        FlowRecipe.Handover => "Handover",
        FlowRecipe.Wash => "Wash Out",
        FlowRecipe.Lift => "Lift",
        FlowRecipe.Dive => "Dive",
        FlowRecipe.Trail => "Trail Off",
        FlowRecipe.Sink => "Sink Away",
        FlowRecipe.Cut => "Cut on the Beat",
        FlowRecipe.PlayOut => "Play Out",
        _ => "Blend",
    });

    /// <summary>Flow Experimental's.</summary>
    public static string Title(FlowBlend blend) => L.T(blend switch
    {
        FlowBlend.Silk => "Silk Blend",
        FlowBlend.Harmonic => "Harmonic Blend",
        FlowBlend.Bass => "Smooth Bass Transfer",
        FlowBlend.Floating => "Floating",
        FlowBlend.Layered => "Layered Blend",
        FlowBlend.Vocal => "Vocal Safe",
        FlowBlend.Outro => "Natural Outro",
        FlowBlend.Invisible => "Invisible",
        FlowBlend.Bridge => "Energy Bridge",
        FlowBlend.Rhythm => "Rhythm Blend",
        FlowBlend.Separation => "Soft Separation",
        _ => "Ambient Blend",
    });

    public static string Detail(FlowBlend blend) => L.T(blend switch
    {
        FlowBlend.Silk => "The two songs melt into each other, all of the sound almost together.",
        FlowBlend.Harmonic => "Beats and keys fit, so both play together for a long time, the next one first softly underneath.",
        FlowBlend.Bass => "The next song comes in without its bass, then takes it over on a bar.",
        FlowBlend.Floating => "This song dies away while the next one rises from the background.",
        FlowBlend.Layered => "First the top, then the middle, then the bass goes to the next song.",
        FlowBlend.Vocal => "The voices change over where nobody sings.",
        FlowBlend.Outro => "The ending is heard almost to its end, with the next song coming in under it.",
        FlowBlend.Invisible => "A short, plain crossfade. These songs need no more.",
        FlowBlend.Bridge => "One song is much louder than the other, so their levels meet first.",
        FlowBlend.Rhythm => "On one beat and brief: the drums change over within a beat.",
        FlowBlend.Separation => "These songs don't go together: this one leaves, a breath, then the next one comes.",
        _ => "Calm music without a beat: very long and very slow.",
    });

    /// <summary>What spoke for a way.</summary>
    public static string Reason(FlowReason reason) => L.T(reason switch
    {
        FlowReason.Kept => "You kept this way for these two songs.",
        FlowReason.SameBeat => "Both songs run on one beat.",
        FlowReason.TemposApart => "Their tempos are too far apart to match.",
        FlowReason.NoBeat => "At least one song has no steady beat.",
        FlowReason.KeysFit => "Their keys go together.",
        FlowReason.KeysClash => "Their keys clash, so they are together only briefly.",
        FlowReason.BothBass => "Both have strong bass, so only one plays it at a time.",
        FlowReason.Voices => "The voices keep out of each other's way.",
        FlowReason.QuietEnding => "This song has a quiet ending.",
        FlowReason.QuietStart => "The next song starts quietly.",
        FlowReason.LevelsApart => "One song is much louder than the other.",
        FlowReason.Calm => "Both songs are calm there.",
        FlowReason.Alike => "The songs already go together well.",
        _ => "Not everything could be measured, so it stays simple.",
    });

    /// <summary>The name of the way a transition goes, whichever Flow made it; one made for the two songs is the listener's own,
    /// whatever it came from.</summary>
    public static string Way(FlowMark mark) => mark.IsOwn ? L.T("Your Transition") : mark.Blend is { } blend ? Title(blend) : mark.Recipe is { } recipe ? Title(recipe) : Title(mark.Style);
    public static string Way(FlowPlan plan) => plan.Score is { } score ? Title(score.Blend) : plan.Recipe is { } recipe ? Title(recipe) : Title(plan.Style);
    public static string WayDetail(FlowPlan plan) => plan.Score is { } score ? Detail(score.Blend) : plan.Recipe is { } recipe ? Detail(recipe) : Detail(plan.Style);

    /// <summary>"11 s", as long as both songs are heard together.</summary>
    public static string Seconds(double seconds) => L.F("%lld s", (int)Math.Round(seconds, MidpointRounding.AwayFromZero));

    public static string Title(FlowVersion version) => L.T(version == FlowVersion.Experimental ? "Flow Experimental (Beta)" : "Flow Classic");
    public static string Detail(FlowVersion version) => L.T(version == FlowVersion.Experimental
        ? "A gentler way to mix: top, middle and bass change over at their own pace, without loud effects. Still being worked on. A change applies from the next transition."
        : "The mix as you know it. A change applies from the next transition.");
    public static string Title(FlowCharacter character) => L.T(character switch { FlowCharacter.Balanced => "Balanced", FlowCharacter.Creative => "Creative", _ => "Natural" });
    public static string Detail(FlowCharacter character) => L.T(character switch
    {
        FlowCharacter.Balanced => "Between unnoticed and mixed.",
        FlowCharacter.Creative => "Mixes more audibly and with more variety.",
        _ => "As unnoticed as possible.",
    });
    public static string Title(FlowLength length) => L.T(length switch
    {
        FlowLength.Short => "Short (up to 4 s)",
        FlowLength.Medium => "Medium (4 to 10 s)",
        FlowLength.Long => "Long (9 s and more)",
        _ => "Automatic",
    });

    /// <summary>What two songs without a transition of their own get: Flow Experimental picks everything itself.</summary>
    public static TransitionChoice Default(FlowSettings flow) => flow.Version == FlowVersion.Experimental ? new TransitionChoice() : flow.FlowDefault;

    public static string Symbol(TransitionStyle style) => style switch
    {
        TransitionStyle.Auto => "wand.and.stars",
        TransitionStyle.Blend => "arrow.triangle.merge",
        TransitionStyle.Filter => "camera.filters",
        TransitionStyle.Echo => "dot.radiowaves.right",
        TransitionStyle.Cut => "scissors",
        _ => "circle.lefthalf.filled",
    };

    /// <summary>"Blend · 16 beats"; with an automatic length "Blend · Automatic Length", Flow (Automatic) alone, and a way of
    /// Flow Experimental kept for the songs by its name.</summary>
    /// <param name="isOwn">Made for two songs: "Your Transition · Blend · 16 beats" (<see cref="TransitionWording"/>).</param>
    public static string Line(TransitionChoice choice, bool isOwn = false)
    {
        var words = TransitionWording.Of(choice, isOwn);
        var way = words.IsCustom ? L.T("Custom") : words.Blend is { } blend ? Title(blend) : words.Style is { } style ? Title(style) : null;
        var line = !words.IsOwn ? way! : way is null ? L.T("Your Transition") : $"{L.T("Your Transition")} · {way}";
        return words.Beats is { } beats ? L.F("%@ · %lld beats", line, beats) : words.SaysAutomaticLength ? L.F("%@ · Automatic Length", line) : line;
    }

    /// <summary><see cref="Line"/>, and shorter for where that doesn't fit: of one made for two songs the length goes first, then
    /// the way. That it is the listener's own stays.</summary>
    public static string[] Lines(TransitionChoice choice, bool isOwn) => !isOwn ? [Line(choice)]
        : [.. new[] { Line(choice, true), Line(choice with { Beats = TransitionChoice.AutomaticBeats }, true), L.T("Your Transition") }.Distinct()];

    /// <summary>The symbol of one made for two songs.</summary>
    public const string OwnSymbol = "slider.horizontal.3";

    public static string Length(int beats) => beats <= TransitionChoice.AutomaticBeats ? L.T("Automatic") : L.F("%lld beats", beats);

    public static string Title(MixVolume volume) => L.T(volume switch
    {
        MixVolume.Seamless => "Seamless Crossfade",
        MixVolume.Even => "Even Crossfade",
        MixVolume.Overlap => "Overlap",
        MixVolume.Linear => "Fade In and Out",
        MixVolume.HardIn => "Hard In, Fade Out",
        MixVolume.HardOut => "Fade In, Hard Out",
        MixVolume.EarlyLate => "Next Song Early, This One Late",
        _ => "Quick In",
    });

    public static string Title(MixEQ eq) => L.T(eq switch
    {
        MixEQ.None => "None",
        MixEQ.SwapMiddle => "Bass Swap in the Middle",
        MixEQ.SwapEnd => "Bass Swap at the End",
        MixEQ.SwapStart => "Bass Swap at the Start",
        MixEQ.Gradual => "Three-Band Handover",
        _ => "Quick Bass Cut",
    });

    public static string Title(MixFilter filter) => L.T(filter switch
    {
        MixFilter.None => "None",
        MixFilter.LowPassOut => "Low-Pass Out",
        MixFilter.LowPassIn => "Low-Pass In",
        MixFilter.LowPassBoth => "Low-Pass In and Out",
        MixFilter.HighPassOut => "High-Pass Out",
        MixFilter.HighPassIn => "High-Pass In",
        MixFilter.LowPassOutHighPassIn => "Low-Pass Out, High-Pass In",
        MixFilter.LowPassInHighPassOut => "Low-Pass In, High-Pass Out",
        _ => "Close the Highs at the End",
    });

    public static string Title(MixEffect effect) => L.T(effect switch { MixEffect.None => "None", MixEffect.Trail => "Trail Off", _ => "Echo Out" });

    /// <summary>"1.25×", in the app's language ("1,25×").</summary>
    public static string Tempo(double rate) => rate.ToString("0.##", L.Culture) + "×";

    public static string Preset(EqualizerPreset preset) => L.T(preset switch
    {
        EqualizerPreset.Flat => "Flat",
        EqualizerPreset.BassBoost => "Bass Booster",
        EqualizerPreset.BassReducer => "Bass Reducer",
        EqualizerPreset.TrebleBoost => "Treble Booster",
        EqualizerPreset.TrebleReducer => "Treble Reducer",
        EqualizerPreset.Vocal => "Vocal Booster",
        EqualizerPreset.Loudness => "Loudness",
        EqualizerPreset.Rock => "Rock",
        EqualizerPreset.Pop => "Pop",
        EqualizerPreset.Electronic => "Electronic",
        EqualizerPreset.HipHop => "Hip-Hop",
        EqualizerPreset.Acoustic => "Acoustic",
        EqualizerPreset.Classical => "Classical",
        EqualizerPreset.Jazz => "Jazz",
        EqualizerPreset.LateNight => "Late Night",
        _ => "Small Speakers",
    });
}

public static partial class Menus
{
    /// <summary>The transition after one song: its own, or the default (Flow) / none (Flow off). As one line that opens
    /// the choices.</summary>
    /// <param name="next">The song after it: with a transition made for the two, that one plays, whatever is picked here.</param>
    public static MenuLine Transition(Track track, Track? next = null)
    {
        var flow = Model.Flow;
        var id = AppModel.FlowId(track);
        if (next is not null && flow.TransitionBetween(id, AppModel.FlowId(next)) is { } pair)
            return new MenuLine(FlowText.Line(pair, isOwn: true), FlowText.OwnSymbol, More: () => Task.FromResult(Transitions(track)));
        var shown = flow.TransitionAfter(id) ?? (flow.Flow ? FlowText.Default(flow) : null);
        return new MenuLine(shown is null ? L.T("Transition") : FlowText.Line(shown), shown is null ? "arrow.triangle.merge" : FlowText.Symbol(shown.Style),
            More: () => Task.FromResult(Transitions(track)));
    }

    public static IReadOnlyList<MenuLine> Transitions(Track track)
    {
        var flow = Model.Flow;
        var id = AppModel.FlowId(track);
        var own = flow.TransitionAfter(id);
        var lines = new List<MenuLine> { new(L.T("Into the Next Song"), IsHeader: true), new(L.T(flow.Flow ? "Like All Songs" : "No Transition"), null, () => flow.SetTransition(null, id), Checked: own is null) };
        // Flow (Automatic) picks the length too; another style keeps the length as it was.
        lines.AddRange(TransitionStyles.All.Select(style => new MenuLine(FlowText.Title(style), FlowText.Symbol(style),
            () => flow.SetTransition(new TransitionChoice { Style = style, Beats = style == TransitionStyle.Auto ? TransitionChoice.AutomaticBeats : (own ?? flow.FlowDefault).Beats }, id), Checked: own?.Style == style)));
        if (own is null || own.Style == TransitionStyle.Cut) return lines;
        lines.Add(MenuLine.Gap);
        lines.Add(new(L.T("Length"), IsHeader: true));
        lines.AddRange(TransitionChoice.LengthOptions.Select(beats => new MenuLine(FlowText.Length(beats), null, () => flow.SetTransition(new TransitionChoice { Style = own.Style, Beats = beats }, id),
            Checked: beats == TransitionChoice.AutomaticBeats ? own.IsAutomaticLength : own.Beats == beats)));
        return lines;
    }
}
