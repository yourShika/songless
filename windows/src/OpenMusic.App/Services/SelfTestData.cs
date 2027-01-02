#if DEBUG
using OpenMusic.Core.Library;

namespace OpenMusic.App.Services;

/// <summary>
/// win-n-data: the self-test's commands for Stats, the Recap, Private Session, Your Music and Songless playlist
/// details (kept apart from SelfTest's own list). Returns false for a command it doesn't know.
/// </summary>
internal static class SelfTestData
{
    private static Microsoft.UI.Xaml.FrameworkElement? FindPart(Microsoft.UI.Xaml.DependencyObject root, string name)
    {
        for (var i = 0; i < Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChild(root, i);
            if (child is Microsoft.UI.Xaml.FrameworkElement { Name: var n } e && n == name) return e;
            if (FindPart(child, name) is { } found) return found;
        }
        return null;
    }

    public static async Task<bool> Run(string command, string arg)
    {
        var shell = ShellPage.Current;
        var services = App.Services;
        switch (command)
        {
            case "wait":
                await Task.Delay(int.Parse(arg, System.Globalization.CultureInfo.InvariantCulture));
                return true;
            case "private":
                // "private hour|threehours|untiltomorrow|untiloff|off"
                if (arg == "off") services.Private.Stop();
                else services.Private.Start(Enum.Parse<PrivateSession.Length>(arg, ignoreCase: true));
                return true;
            case "recap":
                // "recap [year] [page]": opens the Recap, on a page at once when given.
                var words = arg.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                int? year = words.Length > 0 && int.TryParse(words[0], out var y) ? y : null;
                // "recap 2026-11 [page]" and "recap 2026-11-30 [page]": a month, a week.
                var recap = words.Length > 0 && RecapSpan.Parse(words[0]) is { Kind: not RecapKind.Year } span ? await shell.ShowRecapAsync(span) : shell.ShowRecap(year);
                await Task.Delay(300);
                if (recap is not null && words.Length > 1) recap.Jump(int.Parse(words[1], System.Globalization.CultureInfo.InvariantCulture));
                return true;
            case "recap-page":
                await Task.Yield();
                shell.CurrentRecap?.Jump(int.Parse(arg, System.Globalization.CultureInfo.InvariantCulture));
                return true;
            case "home-recap":
                // "home-recap 2026-12-07": Home on that day, for its Recap card and the mix of the year.
                Pages.ShelvesPage.TestNow = DateTimeOffset.Parse(arg, System.Globalization.CultureInfo.InvariantCulture);
                await services.Suggestions.LookAtYearMixAsync();
                return true;
            case "recap-close":
                shell.CloseRecap();
                return true;
            case "eq":
            {
                // win-eq: "eq on|off|<preset raw value>|band <0-9> <dB>", as Settings › Equalizer does it.
                var eq = services.Settings.Values.Equalizer;
                var w = arg.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (w is ["on"] or ["off"]) eq.IsOn = w[0] == "on";
                else if (w is ["band", var band, var db])
                    eq.Set(int.Parse(band, System.Globalization.CultureInfo.InvariantCulture), double.Parse(db, System.Globalization.CultureInfo.InvariantCulture));
                else if (w is [var raw] && OpenMusic.Core.EqualizerPresets.Parse(raw) is { } preset) eq.Apply(preset);
                else return false;
                services.Settings.Save();
                Log.Info($"selftest: eq {(eq.IsOn ? "on" : "off")} {eq.Preset ?? "custom"} [{string.Join(" ", eq.Gains)}]");
                return true;
            }
            case "search-yours":
                // "search-yours <query>": Search with the Your Music chip.
                Pages.SearchPage.LastScope = "Yours";
                await shell.OpenScreenAsync("search:" + arg);
                return true;
            case "edit-mix":
                // "edit-mix [title]": Edit Details of a Songless playlist (the first when no title).
                var mix = services.Mixes.Sorted.FirstOrDefault(m => arg.Length == 0 || m.Title.Contains(arg, StringComparison.OrdinalIgnoreCase));
                if (mix is not null) _ = MediaMenus.EditMixDetailsAsync(mix);
                return true;
            case "pin-mix":
                var pin = services.Mixes.Sorted.FirstOrDefault(m => m.Title.Contains(arg, StringComparison.OrdinalIgnoreCase));
                if (pin is not null) services.Mixes.SetPinned(pin.Id, true);
                return true;
            case "cover-mix":
                // "cover-mix <title>|<image file>|<description>": as Edit Details would save them.
                var fields = arg.Split('|', StringSplitOptions.TrimEntries);
                var target = services.Mixes.Sorted.FirstOrDefault(m => m.Title.Contains(fields[0], StringComparison.OrdinalIgnoreCase));
                if (target is null) return true;
                using (var stream = await (await Windows.Storage.StorageFile.GetFileFromPathAsync(Path.GetFullPath(fields[1]))).OpenReadAsync())
                {
                    var jpeg = await MediaMenus.SquareJpegAsync(stream);
                    Log.Info($"selftest: cover {jpeg?.Length ?? 0} bytes");
                    services.Mixes.Edit(target.Id, target.Title, fields.Length > 2 ? fields[2] : "", jpeg);
                }
                return true;
            case "add-songs":
                // "add-songs new": a new, empty playlist's page. "add-songs", then "add-songs type <words>", "add-songs ask <words>" (Enter) and "add-songs press <n>": the open playlist's Add Songs.
                var step = arg.Split(' ', 2);
                if (arg == "new") shell.Navigate("mix", services.Mixes.Create("Road Trip").Id.ToString());
                else if (arg.Length == 0 && shell.ContentFrameElement.Content is Pages.MixPage filled) _ = Controls.AddSongsDialog.ShowAsync(filled.MixId);
                else if (Controls.AddSongsDialog.Current is { } adding)
                {
                    if (step[0] == "press") Log.Info($"selftest: add-songs {adding.Press(int.Parse(step[1], System.Globalization.CultureInfo.InvariantCulture))}");
                    else await adding.TypeAsync(step.Length > 1 ? step[1] : "", step[0] == "ask");
                }
                await Task.Delay(800);
                return true;
            case "snap-popup":
                // "snap-popup <file.png>": each open dialog or menu as <file>-<n>.png (window snaps can't see popups).
                var n = 0;
                foreach (var popup in Microsoft.UI.Xaml.Media.VisualTreeHelper.GetOpenPopupsForXamlRoot(shell.XamlRoot))
                {
                    if (popup.Child is not Microsoft.UI.Xaml.FrameworkElement child || child.ActualWidth <= 0) continue;
                    var shot = child is Microsoft.UI.Xaml.Controls.ContentDialog dialog
                        && FindPart(dialog, "BackgroundElement") is { } box ? box
                        // A flyout's own frame can't be drawn, what is in it can.
                        : child is Microsoft.UI.Xaml.Controls.FlyoutPresenter { Content: Microsoft.UI.Xaml.FrameworkElement inner } ? inner
                        : child is Microsoft.UI.Xaml.Controls.ToolTip && Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(child) > 0
                            && Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChild(child, 0) is Microsoft.UI.Xaml.FrameworkElement tip ? tip : child;
                    var file = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(arg))!, $"{Path.GetFileNameWithoutExtension(arg)}-{++n}.png");
                    await Snapshotter.Save(shot, file, (int)shot.ActualWidth, (int)shot.ActualHeight, shell.ActualTheme);
                    Log.Info($"selftest: popup {n} {child.GetType().Name} {shot.ActualWidth}x{shot.ActualHeight}");
                }
                return true;
            default:
                return false;
        }
    }
}
#endif
