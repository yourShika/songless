using OpenMusic.Core;
using Songless.Mobile.App;
using Songless.Mobile.Pages;

/// <summary>The transitions, the equalizer and what belongs to a song's sound.</summary>
internal static class SoundShots
{
    public static void Take(AppModel model, Shell shell, Action<string, double, Action> take, Action<double> wait)
    {
        void Sheet(string name, Action set)
        {
            take(name, 1.2, set);
            shell.CloseOverlays();
            wait(0.5);
        }
        Sheet("transitions-flow", () => { model.TransitionMode = TransitionMode.Flow; model.ShowSheet(new SettingsSheet().ToTransitions()); });
        Sheet("transitions-crossfade", () => { model.TransitionMode = TransitionMode.Crossfade; model.ShowSheet(new SettingsSheet().ToTransitions()); });
        Sheet("equalizer", () => { model.Settings.Equalizer.Pick(EqualizerPreset.Loudness); model.ShowSheet(new SettingsSheet().ToEqualizer()); });
        model.TransitionMode = TransitionMode.Flow;
    }
}
