#if DEBUG
namespace OpenMusic.App.Services;

/// <summary>Self-test steps for starting with Windows, music quieter while someone speaks and the local interface.</summary>
internal static class SelfTestSystem
{
    /// <summary>
    /// <code>
    ///   autostart on|off|blocked    the entry of this run (kept in memory)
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
                AutostartRegistry.Store.Approval = arg == "blocked" ? [3] : null;
                Log.Info($"selftest: autostart {AutostartRegistry.Current.State}: {AutostartRegistry.Store.Command}");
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
