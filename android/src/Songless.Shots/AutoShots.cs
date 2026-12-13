using Avalonia.Controls;
using Songless.Mobile.App;
using Songless.Mobile.Pages;
using Songless.Mobile.PlayerViews;

/// <summary>Auto Mode, upright and sideways, and its settings.</summary>
internal static class AutoShots
{
    public static void Run(Action<string, double, Action> take, Action<double> wait, AppModel model, Shell shell, Window window, IReadOnlySet<string> only)
    {
        if (only.Count > 0 && !only.Any(n => n.StartsWith("auto"))) return;
        var settings = model.Settings;
        settings.AutoModeOpens = true;
        settings.AutoModeOutputs = [new("A1:B2:C3:D4:E5:F6", "Sample Car")];
        settings.AutoModeKnown = [new("A1:B2:C3:D4:E5:F6", "Sample Car"), new("B1:B2:C3:D4:E5:F6", "Kitchen Speaker")];
        take("auto-settings", 1.2, () => model.ShowSheet(new SettingsSheet().To("auto")));
        shell.CloseOverlays(); wait(0.5);
        take("auto", 1.6, model.Auto.Open);
        var (wide, tall) = (window.Width, window.Height);
        take("auto-sideways", 1.6, () => (window.Width, window.Height) = (tall, wide));
        (window.Width, window.Height) = (wide, tall);
        shell.CloseOverlays(); wait(0.5);
        take("auto-plain", 1.6, () => { (settings.AutoModePlainBackground, settings.AutoModeButton) = (true, "none"); model.Auto.Open(); });
        (settings.AutoModePlainBackground, settings.AutoModeButton, settings.AutoModeOpens) = (false, "downloads", false);
        shell.CloseOverlays(); wait(0.5);
        shell.NowPlaying.ShowAtOnce(PlayerMode.Artwork); wait(0.5);
    }
}
