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

    public static string Symbol(TransitionStyle style) => style switch
    {
        TransitionStyle.Auto => "wand.and.stars",
        TransitionStyle.Blend => "arrow.triangle.merge",
        TransitionStyle.Filter => "camera.filters",
        TransitionStyle.Echo => "dot.radiowaves.right",
        TransitionStyle.Cut => "scissors",
        _ => "circle.lefthalf.filled",
    };

    /// <summary>"Blend · 16 beats"; with an automatic length "Blend · Automatic Length", and Flow (Automatic) alone.</summary>
    public static string Line(TransitionChoice choice)
    {
        if (choice.Style == TransitionStyle.Cut) return Title(choice.Style);
        if (choice.IsAutomaticLength) return choice.Style == TransitionStyle.Auto ? Title(choice.Style) : L.F("%@ · Automatic Length", Title(choice.Style));
        return L.F("%@ · %lld beats", Title(choice.Style), choice.Beats);
    }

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
    public static MenuLine Transition(Track track)
    {
        var flow = Model.Flow;
        var id = AppModel.FlowId(track);
        var shown = flow.TransitionAfter(id) ?? (flow.Flow ? flow.FlowDefault : null);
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
