#if DEBUG
using System.Globalization;
using OpenMusic.Core;

namespace OpenMusic.App.Services;

/// <summary>
/// The self-test's commands for the window's own features. <c>pane-width &lt;px&gt;|reset</c> is dragging the right pane's
/// edge (<c>pane-width</c> alone logs how wide it is).
/// </summary>
internal static class SelfTestWindow
{
    public static Task<bool> Run(string command, string arg)
    {
        var shell = ShellPage.Current;
        switch (command)
        {
            case "pane-width":
                if (arg == "reset") shell.ResetPaneWidth();
                else if (arg.Length > 0) shell.ResizePane(double.Parse(arg, CultureInfo.InvariantCulture), done: true);
                Log.Info($"selftest: pane is {shell.PaneWidthNow:0} wide, chosen {App.Services.Settings.Values.PaneWidth?.ToString("0", CultureInfo.InvariantCulture) ?? "none"}");
                break;
            default: return Task.FromResult(false);
        }
        return Task.FromResult(true);
    }
}
#endif
