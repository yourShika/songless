#if DEBUG
using OpenMusic.App.Controls;
using OpenMusic.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;

namespace OpenMusic.App.Services;

/// <summary>
/// Debug builds only: <c>--self-test &lt;file&gt;</c> reads commands appended to a file (one per line) and runs them in
/// the real window, logging "selftest: done N &lt;command&gt;" after each. It lets a script in the VM put the app in a
/// state (a screen, a pane, an open menu or flyout) for a screen capture, where QEMU has no mouse. It reads the file
/// twice a second only while the self-test runs; normal launches never start it.
/// </summary>
public static class SelfTest
{
    public static async Task RunAsync(string file)
    {
        Log.Info($"selftest: watching {file}");
        WindowSight.Force(false); // its window lies behind the others, and its pictures should move all the same
        var done = 0;
        while (true)
        {
            await Task.Delay(500);
            string[] lines;
            try { lines = File.Exists(file) ? await File.ReadAllLinesAsync(file) : []; }
            catch (IOException) { continue; }
            for (; done < lines.Length; done++)
            {
                var line = lines[done].Trim();
                if (line.Length == 0 || line.StartsWith('#')) continue;
                try
                {
                    if (!await Run(line)) return;
                    Log.Info($"selftest: done {done + 1} {line}");
                }
                catch (Exception e)
                {
                    Log.Error($"selftest: failed {done + 1} {line}: {e.GetType().Name}: {e.Message}");
                }
            }
        }
    }

    private static async Task<bool> Run(string line)
    {
        var shell = ShellPage.Current;
        var window = App.MainWindow!;
        var services = App.Services;
        var parts = line.Split(' ', 2, StringSplitOptions.TrimEntries);
        var arg = parts.Length > 1 ? parts[1] : "";
        if (parts[0] is not "wait") Controls.LyricsView.TraceNote(line);
        switch (parts[0])
        {
            case "screen": await shell.OpenScreenAsync(arg); break;
            case "theme": window.SetTheme(arg switch { "dark" => ElementTheme.Dark, "light" => ElementTheme.Light, _ => ElementTheme.Default }); break;
            case "size":
                var wh = arg.Split('x');
                window.ResizeClient(int.Parse(wh[0], System.Globalization.CultureInfo.InvariantCulture), int.Parse(wh[1], System.Globalization.CultureInfo.InvariantCulture));
                break;
            // "nav-again <tag>": the navigation item pressed while it's selected.
            case "playlists-group": shell.ExpandPlaylists(arg != "off"); break;
            case "problem": shell.ShowNotice(arg, InfoBarSeverity.Error); break;
            case "nav-again": shell.OpenItemAgain(arg); break;
            case "pane": shell.ShowPane(arg switch { "lyrics" => SidePaneTab.Lyrics, "queue" => SidePaneTab.UpNext, _ => null }); break;
            case "nowplaying": shell.ShowNowPlaying(arg != "off"); break;
            case "navpane": shell.SetNavigationOpen(arg != "off"); break;
            case "scheme":
                // "scheme dusk 80 black": a color scheme, its strength and the dark base.
                var look = arg.Split(' ');
                services.Settings.Values.Scheme = look[0] == "off" ? "" : look[0];
                if (look.Length > 1) services.Settings.Values.SchemeIntensity = int.Parse(look[1], System.Globalization.CultureInfo.InvariantCulture);
                if (look.Length > 2) services.Settings.Values.DarkBase = look[2];
                Appearance.Apply();
                break;
            case "accent":
                services.Settings.Values.Accent = arg;
                Appearance.Apply();
                break;
            case "mini":
                if (arg == "off") window.MiniPlayer?.Close();
                else window.ShowMiniPlayer();
                break;
            case "devices": shell.ShowDevices(); break;
            case "close-devices": shell.CloseDevices(); break;
            case "onboarding":
                // "onboarding [welcome|services|devices]": the first-run setup at that step.
                shell.ShowOnboarding(arg switch { "services" or "music" => OnboardingView.Step.Services, "devices" => OnboardingView.Step.Devices, _ => OnboardingView.Step.Welcome });
                break;
            case "front": window.BringToFront(); break;
            case "youtube-signout":
                if (services.YouTube is { } yt) await yt.TrySignOutAsync();
                break;
            case "focus":
                // "focus <AutomationId>": keyboard focus on a control (as Tab would leave it), for focus-state captures.
                if (Find(arg) is Control focusable) focusable.Focus(FocusState.Keyboard);
                else throw new InvalidOperationException($"{arg} can't take focus");
                break;
            case "youtube-signin": shell.SignInToYouTube(); break;
            case "shortcuts": _ = Shortcuts.ShowDialogAsync(); break;
            case "delete-mix":
                // "delete-mix 1": deletes that Songless playlist without asking, for Recently Deleted.
                if (services.Mixes.Sorted.ElementAtOrDefault(int.TryParse(arg, out var which) ? which : 0) is { } doomed) services.Mixes.Delete(doomed.Id);
                break;
            case "close-dialog": Dialogs.Current?.Hide(); break;
            case "account-menu": shell.OpenAccountMenu(); break;
            case "menu": OpenMenu(arg); break;
            case "queue-menu": FindAll<Controls.SidePane>(shell).First().TestMenu(int.Parse(arg, System.Globalization.CultureInfo.InvariantCulture)); break;
            case "click": Click(arg); break;
            case "pick":
                // "pick <AutomationId> <n>": a box's nth choice.
                var pick = arg.Split(' ');
                ((ComboBox)Find(pick[0])).SelectedIndex = int.Parse(pick[1], System.Globalization.CultureInfo.InvariantCulture);
                break;
            case "type":
                // "type SignInEmail someone@example.com": sets a text box's text, as typing would.
                var (id, text) = arg.Split(' ', 2) is { Length: 2 } it ? (it[0], it[1]) : (arg, "");
                if (Find(id) is TextBox box) box.Text = text;
                else if (Find(id) is PasswordBox secret) secret.Password = text;
                else throw new InvalidOperationException($"{id} isn't a text box");
                break;
            case "play-first": PlayFirst(); break;
            case "play-search":
                // "play-search daft punk | one more time": search, then play the first song whose title matches.
                // "play-search @soundcloud nujabes | aruarian": the same on another service.
                var searchService = services.Provider;
                if (arg.StartsWith('@'))
                {
                    var at = arg.IndexOf(' ');
                    searchService = services.ProviderFor(ProviderIdExtensions.Parse(arg[1..at]) ?? services.Provider.Id);
                    arg = arg[(at + 1)..];
                }
                var (query, title) = arg.Split('|', 2, StringSplitOptions.TrimEntries) is { Length: 2 } qt ? (qt[0], qt[1]) : (arg, "");
                var results = await searchService.SearchAsync(query, SearchScope.Songs);
                var track = results.Tracks.FirstOrDefault(t => title.Length == 0 || t.Title.Contains(title, StringComparison.OrdinalIgnoreCase)) ?? results.Tracks.First();
                services.Player.Play(results.Tracks.ToList(), startAt: results.Tracks.ToList().IndexOf(track), context: new PlaybackContext(PlaybackContextKind.Search, query));
                Log.Info($"selftest: playing {track.Title} by {track.ArtistLine}");
                break;
            case "snap":
                // "snap <file.png>": the window's content as it is now.
                // "snap mini <file.png>": the mini player's.
                var ofMini = arg.StartsWith("mini ", StringComparison.Ordinal);
                if (ofMini) arg = arg[5..];
                if ((ofMini ? window.MiniPlayer?.Content : window.Content) is FrameworkElement root)
                    await Snapshotter.Save(root, Path.GetFullPath(arg), (int)root.ActualWidth, (int)root.ActualHeight, root.ActualTheme);
                break;
            // "graphics [pick]": what draws it from the next start ("" as Windows decides, a card's ids).
            case "graphics": Log.Info($"selftest: graphics written {AppGraphics.Set(arg)}, pick {AppGraphics.Pick}, started with {AppGraphics.Started}, cards {string.Join(", ", AppGraphics.Cards())}"); break;
            case "volume": services.Player.Volume = float.Parse(arg, System.Globalization.CultureInfo.InvariantCulture); break;
            case "output":
                // "output 2": the second device in the list (0: Windows' default); "output gone": one that isn't there.
                OutputDevices.Use(arg == "gone" ? "{0.0.0.00000000}.{00000000-0000-0000-0000-000000000000}" : (await OutputDevices.ListAsync())[int.Parse(arg, System.Globalization.CultureInfo.InvariantCulture)].Id);
                break;
            case "search-service": Pages.SearchPage.LastService = ProviderIdExtensions.Parse(arg); break;
            case "queue-search":
                // "queue-search @soundcloud lofi": adds the first song found to Up Next.
                {
                    var at2 = arg.IndexOf(' ');
                    var service2 = services.ProviderFor(ProviderIdExtensions.Parse(arg[1..at2]) ?? services.Provider.Id);
                    var found = (await service2.SearchAsync(arg[(at2 + 1)..], SearchScope.Songs)).Tracks.First(t => t.IsPlayable);
                    services.Player.PlayNext([found]);
                    Log.Info($"selftest: queued {found.Title} from {found.Provider.DisplayName()}");
                }
                break;
            case "radio": await services.Player.PlayRadioAsync(services.Player.Current!); break;
            case "next": services.Player.Next(); break;
            case "next-discovery":
                // Skips to the next song Shuffle & Discover put in.
                services.Player.Jump(services.Player.UpNext.First(q => q.IsDiscovery).Uid);
                break;
            // "jump <n>": a click on the n-th song of Up Next.
            case "jump": Transport.Jump(services.Player.UpNext[int.Parse(arg, System.Globalization.CultureInfo.InvariantCulture) - 1].Uid); break;
            case "jump-last": services.Player.Jump(services.Player.Queue[^1].Uid); break;
            case "seek-end": services.Player.Seek(Math.Max(0, (services.Player.Duration ?? 0) - double.Parse(arg, System.Globalization.CultureInfo.InvariantCulture))); break;
            case "pause": services.Player.Pause(); break;
            case "resume": services.Player.Resume(); break;
            case "seek": services.Player.Seek(double.Parse(arg, System.Globalization.CultureInfo.InvariantCulture)); break;
            case "queue":
                Log.Info($"selftest: shuffle {services.Player.ShuffleMode}; " + string.Join(" | ", services.Player.UpNext.Take(14).Select(q => (q.IsDiscovery ? "*" : q.IsAutoplay ? "~" : "") + q.Track.Title)));
                break;
            case "state":
                Log.Info($"selftest: state {services.Player.State} \"{services.Player.Current?.Title}\" ({services.Player.Current?.Provider}, \"{services.PlayerViewModel.ServiceName}\") at {services.Player.CurrentTime:F1}s, queue {services.Player.Queue.Count} (up next {services.Player.UpNext.Count}), " +
                         $"youtube {services.Provider.AuthStatus.State} {services.Provider.AuthStatus.Account?.Name}, hub {(services.Hub.IsPaired ? services.Hub.State.ToString() : "not paired")}, devices {services.Hub.OtherDevices.Count}, " +
                         $"lyrics {services.PlayerViewModel.LyricLines.Count} line(s) at {services.PlayerViewModel.CurrentLyricIndex}");
                break;
            case "bounds": LogBounds(arg); break;
            case "close-suggestions": shell.CloseSuggestions(); break;
            case "close-menu":
                foreach (var popup in Microsoft.UI.Xaml.Media.VisualTreeHelper.GetOpenPopupsForXamlRoot(shell.XamlRoot)) popup.IsOpen = false;
                break;
            case "close-youtube-signin": YouTubeSignInWindow.CloseOpen(); break;
            case "place":
                var xy = arg.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(v => int.Parse(v, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
                window.AppWindow.Move(new Windows.Graphics.PointInt32(xy[0], xy[1]));
                break;
            case "scroll": await ScrollAsync(arg); break;
            case "remote":
                // "remote on|off|view": pretends an iPhone is playing (no hub), or opens its large view. "remote queue": one
                // that takes every command and plays this PC's queue; "remote pane queue|lyrics|off". "remote song <s> <at>": its
                // next song, <s> seconds long and <at> seconds in; "remote say": where it is (nobody may have moved it); "remote pause"; "remote load": it moves to its next song, which loads; "remote modes|stand-in|more": shuffle and
                // Repeat One on, a copy plays, a list's later songs; "remote history|long": a song of the history,
                // 1200 songs.
                if (arg == "view") shell.ShowRemoteNowPlaying(true);
                else if (arg.StartsWith("pane ", StringComparison.Ordinal)) shell.RemotePlayer?.ShowPane(arg[5..]);
                else if (arg == "say") Log.Info($"selftest: the phone plays {services.Hub.TestRemote?.State.Track?.Title} from {services.Hub.TestRemote?.State.PositionMs / 1000}, {services.Hub.TestRemote?.State.Queue?.Tracks.Count} songs; here {services.Player.State}, {services.Player.Queue.Count} songs; shuffle {services.Hub.TestRemote?.State.Shuffle}, repeat {services.Hub.TestRemote?.State.Repeat}");
                else if (arg == "modes" && services.Hub.TestRemote is { } plain) services.Hub.TestRemote = (plain.Device, plain.State with { Shuffle = true, Repeat = "one" });
                else if (arg == "stand-in" && services.Hub.TestRemote is { State.Track: { } asked } other)
                    services.Hub.TestRemote = (other.Device, other.State with { Track = asked with { Id = "copy", Extra = new() { ["substituteFor"] = HubTracks.Key(asked) } } });
                else if (arg == "load" && services.Hub.TestRemote is { State.Queue: { } list } loading)
                    services.Hub.TestRemote = (loading.Device, loading.State with { Track = list.Tracks[list.Index + 1], IsPlaying = false, Queue = list with { Index = list.Index + 1 } });
                else if (arg == "pause") Transport.Pause();
                else if (arg == "more") Transport.SendMore([.. services.Mock!.Catalog.AllTracks.Take(3)]);
                else if (arg == "history") Transport.PlayNow(services.Mock!.Catalog.AllTracks[^1], null);
                else if (arg == "long")
                {
                    // More songs than one command carries.
                    var all = services.Mock!.Catalog.AllTracks;
                    services.Player.Play([.. Enumerable.Range(0, 1200).Select(i => all[i % all.Count])], startAt: 60, shuffled: false);
                }
                else if (arg.StartsWith("song ", StringComparison.Ordinal) && services.Hub.TestRemote is { } before)
                {
                    var next = arg.Split(' ').Skip(1).Select(long.Parse).ToArray();
                    services.Hub.TestRemote = (before.Device, before.State with { Track = new() { Title = $"Remote Song of {next[0]} s", DurationMs = next[0] * 1000 }, PositionMs = next[1] * 1000 });
                }
                else if (arg.StartsWith("queue", StringComparison.Ordinal)) services.Hub.TestRemote = SelfTestRemote.Queue(arg);
                else services.Hub.TestRemote = arg == "off" ? null
                    : (new() { Id = "test-phone", Name = "iPhone", Kind = Songless.Hub.Protocol.DeviceKinds.IPhone, Online = true },
                        new() { Track = new() { Title = "Remote Song", Provider = "youtubeMusic", Artists = [new() { Name = "Remote Artist" }], DurationMs = 200000 }, IsPlaying = true, PositionMs = 30000, Volume = 0.8 });
                break;
            case "lock":
                // "lock [keep|pause|offer|move]", "unlock [nothing|ask|continue]": as Windows says it, after choosing that setting.
                if (arg.Length > 0) services.Settings.Values.WhenLocked = arg;
                LockWatcher.Current!.Locked();
                break;
            case "unlock":
                if (arg.Length > 0) services.Settings.Values.WhenUnlocked = arg;
                LockWatcher.Current!.Unlocked();
                break;
            case "key":
                // "key mute": what the keyboard shortcut with that id does.
                Shortcuts.All.First(s => s.Id == arg).Run();
                await Task.Delay(150);
                var phone = services.Hub.TestRemote?.State;
                Log.Info($"selftest: key {arg} -> here {(services.Player.IsPlaying ? "playing" : "paused")} at {services.Player.CurrentTime:F0}, volume {services.Player.Volume:F2}, {Modes(services.Player.Shuffle, services.Player.RepeatMode.ToString(), services.PlayerViewModel.IsLiked)}; phone {(phone is null ? "-" : $"{(phone.IsPlaying ? "playing" : "paused")} at {phone.PositionMs / 1000}, volume {phone.Volume:F2}, {Modes(phone.Shuffle, phone.Repeat, phone.Liked)}")}; remote view {(shell.IsRemoteNowPlayingOpen ? "open" : "closed")}, full screen {(shell.IsFullscreenLyricsOpen ? "open" : "closed")}");
                static string Modes(bool? shuffle, string? repeat, bool? liked) => $"shuffle {shuffle?.ToString() ?? "-"}, repeat {repeat ?? "-"}, liked {liked?.ToString() ?? "-"}";
                break;
            case "search-type": shell.TypeSearch(arg, submit: false); break;
            case "search-enter": shell.TypeSearch(arg, submit: true); break;
            case "go-back": shell.GoBack(); break;
            case "search-state": Log.Info($"selftest: search box {shell.SearchState}"); break;
            case "suggest": await shell.ShowSuggestionsAsync(arg); break;
            case "onboarding-state":
                Log.Info($"selftest: onboarding {(shell.IsOnboarding ? "showing" : "hidden")}, welcomeDone {services.Settings.Values.WelcomeDone}, step {(shell.IsOnboarding ? shell.OnboardingStep.ToString() : "-")}, pending {services.Settings.Values.FirstRunPending}, paused {services.Settings.Values.SetupPaused}");
                break;
            case "memory":
                GC.Collect();
                var p = System.Diagnostics.Process.GetCurrentProcess();
                Log.Info($"selftest: memory working set {p.WorkingSet64 / 1048576.0:F1} MB, private {p.PrivateMemorySize64 / 1048576.0:F1} MB, managed {GC.GetTotalMemory(false) / 1048576.0:F1} MB, cpu {p.TotalProcessorTime.TotalMilliseconds:F0} ms, " +
                         $"art cache {ArtworkLoader.Shared.Usage.Bytes / 1048576.0:F1} MB in {ArtworkLoader.Shared.Usage.Count} images, files {ArtworkLoader.Shared.Usage.FileBytes / 1048576.0:F1} MB");
                break;
            case "quit":
                Application.Current.Exit();
                return false;
            default:
                if (await SelfTestA11y.Run(parts[0], arg)) break;
                if (await SelfTestData.Run(parts[0], arg)) break; // win-n-data
                if (await SelfTestMore.Run(parts[0], arg)) break;
                if (await SelfTestFlood.Run(parts[0], arg)) break;
                if (await SelfTestLists.Run(parts[0], arg)) break;
                if (SelfTestSuggest.Run(parts[0], arg)) break;
                if (await SelfTestFlow.Run(parts[0], arg)) break; // win-flow
                if (await SelfTestFilm.Run(parts[0], arg, Find)) break;
                if (await SelfTestScenes.Run(parts[0], arg)) break;
                if (await SelfTestParity.Run(parts[0], arg)) break; // win-parity-links
                if (await SelfTestLyrics.Run(parts[0], arg)) break; // win-par-lyrics
                if (await SelfTestPlayback.Run(parts[0], arg)) break;
                if (SelfTestShared.Run(parts[0], arg)) break;
                if (await SelfTestPlaylists.Run(parts[0], arg)) break;
                if (await SelfTestHub.RunAsync(parts[0], arg)) break;
                if (await SelfTestServer.RunAsync(parts[0], arg, Find)) break;
                if (await SelfTestPlayer.Run(parts[0], arg)) break;
                if (await SelfTestWindow.Run(parts[0], arg)) break;
                if (await SelfTestTogether.Run(parts[0], arg)) break;
                if (await SelfTestImports.Run(parts[0], arg)) break;
                if (await SelfTestSystem.RunAsync(parts[0], arg)) break;
                if (await SelfTestOwn.Run(parts[0], arg)) break;
                if (await SelfTestCovers.Run(parts[0], arg)) break;
                Log.Error($"selftest: unknown command {line}");
                break;
        }
        return true;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out NativeRect value, int size);

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct NativeRect { public int Left, Top, Right, Bottom; }

    /// <summary>"selftest: bounds x y w h": the foreground window's visible frame (no shadow) in screen pixels, so a
    /// script can crop a screenshot of the VM's screen to it.</summary>
    private static void LogBounds(string which)
    {
        var hwnd = which switch
        {
            "main" => App.MainWindow!.Hwnd,
            "mini" when App.MainWindow!.MiniPlayer is { } mini => WinRT.Interop.WindowNative.GetWindowHandle(mini),
            "youtube" when YouTubeSignInWindow.OpenHandle is { } h => h,
            _ => GetForegroundWindow(),
        };
        if (hwnd == IntPtr.Zero) hwnd = App.MainWindow!.Hwnd;
        const int ExtendedFrameBounds = 9;
        DwmGetWindowAttribute(hwnd, ExtendedFrameBounds, out var r, System.Runtime.InteropServices.Marshal.SizeOf<NativeRect>());
        Log.Info($"selftest: bounds {r.Left} {r.Top} {r.Right - r.Left} {r.Bottom - r.Top}");
    }

    /// <summary>Scrolls the page's main scroller: <c>end</c>, <c>top</c>, a number of pixels, or <c>step</c> (one
    /// screen down). <c>scroll all</c> walks to the end a screen at a time so every shelf is realized.</summary>
    private static async Task ScrollAsync(string how)
    {
        var scroller = FindAll<ScrollViewer>(ShellPage.Current.ContentFrameElement).OrderByDescending(s => s.ScrollableHeight).FirstOrDefault()
            ?? throw new InvalidOperationException("no scroller");
        switch (how)
        {
            case "end": scroller.ChangeView(null, scroller.ScrollableHeight, null, true); break;
            case "top": scroller.ChangeView(null, 0, null, true); break;
            case "step": scroller.ChangeView(null, scroller.VerticalOffset + scroller.ViewportHeight * 0.9, null, true); break;
            case "all":
                for (var i = 0; i < 60 && scroller.VerticalOffset < scroller.ScrollableHeight - 1; i++)
                {
                    scroller.ChangeView(null, scroller.VerticalOffset + scroller.ViewportHeight * 0.8, null, true);
                    await Task.Delay(600);
                }
                break;
            default: scroller.ChangeView(null, double.Parse(how, System.Globalization.CultureInfo.InvariantCulture), null, true); break;
        }
        await Task.Delay(100);
        Log.Info($"selftest: scrolled to {scroller.VerticalOffset:F0} of {scroller.ScrollableHeight:F0}");
    }

    /// <summary>Opens the right-click menu of the first song row (or card) on the page.</summary>
    private static void OpenMenu(string what)
    {
        var root = ShellPage.Current.ContentFrameElement;
        ListViewBase? list = what == "card"
            ? FindAll<ListViewBase>(root).FirstOrDefault(l => l.Items.Count > 0 && l.Items[0] is ViewModels.CardItem)
            : FindAll<ListViewBase>(root).FirstOrDefault(l => l.Items.Count > 0 && l.Items[0] is ViewModels.TrackRow);
        if (list?.ContainerFromIndex(0) is not FrameworkElement container) throw new InvalidOperationException("no row to open a menu on");
        var flyout = list.Items[0] switch
        {
            ViewModels.TrackRow row => MediaMenus.ForTrack(row.Track),
            ViewModels.CardItem card => MediaMenus.For(card.Item),
            _ => null,
        };
        if (flyout is not null) ListHelpers.ShowMenu(flyout, container, new Windows.Foundation.Point(container.ActualWidth / 3, container.ActualHeight / 2));
    }

    /// <summary>Presses the control with this AutomationId, in the window or an open popup (flyouts and menus, which
    /// the VM's UI Automation script can't reach), through its automation peer as a click would.</summary>
    private static FrameworkElement Find(string id)
    {
        var shell = ShellPage.Current;
        var roots = new List<DependencyObject>();
        // Popups first (an open dialog's buttons over the page's).
        roots.AddRange(Microsoft.UI.Xaml.Media.VisualTreeHelper.GetOpenPopupsForXamlRoot(shell.XamlRoot).Select(p => (DependencyObject)p.Child).Where(c => c is not null));
        roots.Add(shell);
        return roots.SelectMany(r => FindAll<FrameworkElement>(r).Prepend(r as FrameworkElement).OfType<FrameworkElement>())
            .FirstOrDefault(e => Microsoft.UI.Xaml.Automation.AutomationProperties.GetAutomationId(e) == id || (e.Name == id && e is Button))
            ?? throw new InvalidOperationException($"no element {id}");
    }

    private static void Click(string id)
    {
        var target = Find(id);
        var peer = Microsoft.UI.Xaml.Automation.Peers.FrameworkElementAutomationPeer.CreatePeerForElement(target);
        if (peer?.GetPattern(Microsoft.UI.Xaml.Automation.Peers.PatternInterface.Invoke) is Microsoft.UI.Xaml.Automation.Provider.IInvokeProvider invoke) invoke.Invoke();
        // A radio or toggle menu item (Sort By, a service) picks itself as a click does.
        else if (target is RadioMenuFlyoutItem radio) radio.IsChecked = true;
        else if (peer?.GetPattern(Microsoft.UI.Xaml.Automation.Peers.PatternInterface.Toggle) is Microsoft.UI.Xaml.Automation.Provider.IToggleProvider toggle) toggle.Toggle();
        // A submenu opens.
        else if (peer?.GetPattern(Microsoft.UI.Xaml.Automation.Peers.PatternInterface.ExpandCollapse) is Microsoft.UI.Xaml.Automation.Provider.IExpandCollapseProvider expand) expand.Expand();
        else throw new InvalidOperationException($"{id} can't be invoked");
    }

    private static void PlayFirst()
    {
        var list = FindAll<ListViewBase>(ShellPage.Current.ContentFrameElement).FirstOrDefault(l => l.Items.Count > 0 && l.Items[0] is ViewModels.TrackRow);
        if (list?.Items.OfType<ViewModels.TrackRow>().ToList() is { Count: > 0 } rows) App.Services.Player.Play(rows.Select(r => r.Track).ToList(), startAt: 0);
    }

    internal static IEnumerable<T> FindAll<T>(DependencyObject root) where T : DependencyObject
    {
        var count = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChild(root, i);
            if (child is T match) yield return match;
            foreach (var deeper in FindAll<T>(child)) yield return deeper;
        }
    }
}
#endif
