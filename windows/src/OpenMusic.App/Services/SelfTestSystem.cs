#if DEBUG
namespace OpenMusic.App.Services;

/// <summary>Self-test steps for starting with Windows, music quieter while someone speaks and the local interface.</summary>
internal static class SelfTestSystem
{
    /// <summary>
    /// <code>
    ///   autostart on|off|blocked|other   the entry of this run (kept in memory); other: one of another copy
    ///   ducking on|off|state|programs|peak <0…1|off>   music quieter while someone speaks; peak stands in for the programs
    ///   local on|off|port <n>|files on|files off|save <file>   the local interface; save writes its links to a file
    ///   redirect [link]             a second start, or a link, handed to this run
    /// </code>
    /// </summary>
    public static Task<bool> RunAsync(string command, string arg)
    {
        switch (command)
        {
            case "autostart":
                if (arg == "off") AutostartRegistry.Current.TurnOff();
                else AutostartRegistry.Current.TurnOn();
                if (arg == "other") AutostartRegistry.Store.Command = "\"C:\\Other\\Songless.exe\" --autostart";
                AutostartRegistry.Store.Approval = arg == "blocked" ? [3] : null;
                Log.Info($"selftest: autostart {AutostartRegistry.Current.State}: {AutostartRegistry.Store.Command}");
                return Task.FromResult(true);
            case "ducking":
                // "ducking on|off", "ducking peak 0.3", "ducking peak off", "ducking programs", "ducking state"
                var duck = App.Services;
                if (arg is "on" or "off")
                {
                    duck.Settings.Values.DuckingOn = arg == "on";
                    duck.Settings.Save();
                }
                else if (arg.StartsWith("peak ", StringComparison.Ordinal))
                    SpeechDucker.TestPeak = double.TryParse(arg[5..], System.Globalization.CultureInfo.InvariantCulture, out var peak) ? peak : null;
                else if (arg == "programs")
                    Log.Info($"selftest: programs with sound: {Interop.AudioSessions.Programs().Count}");
                else
                    Log.Info(FormattableString.Invariant($"selftest: ducking gain {duck.Engine.DuckGain:F3}, volume {duck.Player.Volume:F2}, players {duck.Engine.Levels}"));
                return Task.FromResult(true);
            case "local":
                var (values, local) = (App.Services.Settings.Values, App.Services.LocalInterface);
                switch (arg.Split(' ', 2))
                {
                    case ["on" or "off"]: values.LocalInterface = arg == "on"; break;
                    case ["port", var port]: values.LocalInterfacePort = int.Parse(port, System.Globalization.CultureInfo.InvariantCulture); break;
                    case ["files", var files]: values.ObsFiles = files == "on"; break;
                    // Not into the log: the links have the keys in them.
                    case ["save", var file]: File.WriteAllLines(file, [local.OverlayLink(), local.Link("toggle")]); return Task.FromResult(true);
                }
                App.Services.Settings.Save();
                Log.Info($"selftest: local interface on {values.LocalInterface}, files {values.ObsFiles} in {local.FilesFolder}");
                return Task.FromResult(true);
            case "redirect":
                Log.Info($"selftest: window visible: {App.MainWindow!.AppWindow.IsVisible}");
                // As App.OnRedirected does for a second start ("redirect") or a link ("redirect songless://search?q=x").
                if (arg.Length == 0 || OpenMusic.Core.Support.SonglessCommand.Parse(new Uri(arg)) is not { StaysInBackground: true }) App.MainWindow!.BringToFront();
                if (arg.Length > 0) ShellPage.Current.HandleLinkOnceOpened(new Uri(arg));
                return Task.FromResult(true);
        }
        return Task.FromResult(false);
    }
}
#endif
