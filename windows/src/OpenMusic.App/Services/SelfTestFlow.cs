#if DEBUG
using System.Buffers.Binary;
using System.Globalization;
using OpenMusic.Core;

namespace OpenMusic.App.Services;

/// <summary>
/// win-flow: the self-test's Flow commands (demo runs). <c>flow on|off</c>, <c>flow-default &lt;style&gt; &lt;beats|auto&gt;</c>,
/// <c>flow-audio &lt;bpm&gt; &lt;bpm&gt; …</c> (drum tracks at those tempos for the first songs of the test playlist, written
/// where the mock resolver looks), <c>flow-play [index] [twice]</c> (plays the test playlist, that song two times in a row), <c>flow-playlist on|off</c>,
/// <c>flow-file &lt;i&gt; [file]</c> (song i kept as played before, with that file as it is, as an older version may have left it; without
/// one it only logs what is kept), <c>flow-pair &lt;i&gt; &lt;style&gt; &lt;beats&gt; &lt;outShift&gt; &lt;inShift&gt;</c>, <c>flow-places &lt;i&gt; &lt;out ms|-&gt; &lt;in ms|-&gt; [beats] [style] [version] [blend]</c>, <c>flow-rows</c> (what the rows on screen say of their transitions, and what is read out),
/// <c>flow-source &lt;i&gt; &lt;url&gt; &lt;mime&gt; &lt;seconds&gt;</c> (what song i plays), <c>flow-decode &lt;i&gt; &lt;from&gt; &lt;to&gt; &lt;file&gt;</c> (a piece of it as it is
/// measured, as raw floats), <c>flow-after &lt;i&gt; &lt;style&gt; [beats|auto]</c>, <c>flow-open</c> (the playlist's page),
/// <c>flow-version classic|experimental</c>, <c>flow-tip on|off</c>, <c>flow-mark [begun] &lt;start&gt; &lt;end&gt;|off</c> (marked by hand), <c>flow-colored on|off</c>, <c>flow-show on|off</c>, <c>flow-contrast on|off</c>, <c>flow-calm on|off</c> (as with Windows' animation effects off), <c>flow-tempo &lt;rate&gt;</c>, <c>flow-line</c>, <c>flow-edit &lt;i&gt;</c> (the transition editor from song i into song i + 1) and <c>flow-marker</c> (logs the progress
/// bar's transition mark).
/// </summary>
internal static class SelfTestFlow
{
    /// <summary>A length word: "auto" (Flow picks it) or beats.</summary>
    private static int Length(string word) => word == "auto" ? TransitionChoice.AutomaticBeats : int.Parse(word, CultureInfo.InvariantCulture);

    private static Playlist? _playlist;
    private static List<Track> _tracks = [];

    public static async Task<bool> Run(string command, string arg)
    {
        var services = App.Services;
        var flow = services.Flow;
        var words = arg.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        switch (command)
        {
            case "flow":
                flow.Flow = arg != "off";
                flow.Changed?.Invoke();
                Log.Info($"selftest: flow {(flow.Flow ? "on" : "off")}");
                return true;
            case "flow-version":
                flow.Version = Enum.Parse<FlowVersion>(arg, ignoreCase: true);
                flow.Changed?.Invoke();
                Log.Info($"selftest: flow-version {flow.Version}");
                return true;
            case "flow-tip":
                // The progress bar's tooltip, as when the pointer rests on the capsule.
                FlowMarkerOverlay.TestTip(arg != "off");
                return true;
            case "flow-mark":
                // "flow-mark <start> <end>": marked by hand on the song playing (paused, or the engine plans anew);
                // "flow-mark begun <start> <end>": where it came in; "flow-mark off".
                if (arg == "off") FlowMarker.Clear();
                else
                {
                    var place = words.SkipWhile(w => w == "begun").Select(w => double.Parse(w, CultureInfo.InvariantCulture)).ToArray();
                    var (mine, other) = (services.Player.Current!.Id, (services.Player.UpNext.FirstOrDefault()?.Track ?? services.Player.Current!).Id);
                    FlowMarker.Set(words[0] == "begun"
                        ? new FlowMark { TrackId = other, NextId = mine, NextStart = place[0], NextEnd = place[1], Length = place[1] - place[0], Begun = true }
                        : new FlowMark { TrackId = mine, NextId = other, Start = place[0], End = place[1], Length = place[1] - place[0] });
                }
                return true;
            case "flow-contrast":
                FlowMarkerOverlay.TestContrast = arg != "off";
                FlowMarkerOverlay.Latest?.Update(atOnce: true);
                return true;
            case "flow-calm":
                Controls.Motion.TestCalm = arg != "off";
                return true;
            case "flow-show":
                // Settings › Flow › Show Transitions on the Progress Bar.
                services.Settings.Values.FlowMarker = arg != "off";
                services.Settings.Save();
                return true;
            case "flow-colored":
                services.Settings.Values.SongColoredProgress = arg != "off";
                services.Settings.Save();
                return true;
            case "flow-line":
                // As a click on the player's or the queue's line.
                FlowMarker.Edit();
                return true;
            case "flow-default":
                flow.FlowDefault = new TransitionChoice { Style = TransitionStyles.Parse(words[0]) ?? TransitionStyle.Auto, Beats = words.Length > 1 ? Length(words[1]) : 16 };
                flow.Changed?.Invoke();
                return true;
            case "flow-audio":
            {
                await PickPlaylistAsync(words.Length);
                for (var i = 0; i < words.Length && i < _tracks.Count; i++)
                {
                    var bpm = double.Parse(words[i], CultureInfo.InvariantCulture);
                    var (path, seconds) = MockAudioResolver.PathFor(_tracks[i]);
                    await Task.Run(() => WriteDrums(path, bpm, seconds, seed: i));
                    Log.Info(FormattableString.Invariant($"selftest: flow-audio {i}: {_tracks[i].Title} ({_tracks[i].Id}) at {bpm} BPM, {seconds:F0} s"));
                }
                return true;
            }
            case "flow-play":
            {
                await PickPlaylistAsync(2);
                var index = words.Length > 0 ? int.Parse(words[0], CultureInfo.InvariantCulture) : 0;
                List<Track> songs = words.Length > 1 && words[1] == "twice" ? [.. _tracks.Take(index + 1), .. _tracks.Skip(index)] : _tracks;
                services.Player.Play(songs, startAt: index, context: PlaybackContext.ForPlaylist(_playlist!));
                return true;
            }
            case "next-fails":
            {
                // "next-fails protected|blocked|missing|age|late <s> [nocopy] [after <s>] [now]": the test playlist's first song, then its
                // second one as its service has it that can't play there (age: YouTube Music, the others: SoundCloud) or that
                // opens late, then the third. nocopy: a song no service has another copy of; after: its service says no that
                // much later; now: that song is started itself.
                await PickPlaylistAsync(4);
                var from = words[0] is "age" or "late" ? ProviderId.YouTubeMusic : ProviderId.SoundCloud;
                var odd = _tracks[1] with { Provider = from, ProviderID = "selftest-" + words[0], Title = words.Contains("nocopy") ? "Qxv Zzk Wjf" : _tracks[1].Title };
                if (words.Contains("nocopy")) odd = odd with { Artists = [new ArtistRef(null, "Vbq Hhx")] };
                if (words[0] == "late") MockAudioResolver.Late[odd.Id] = TimeSpan.FromSeconds(double.Parse(words[1], CultureInfo.InvariantCulture));
                else
                    MockAudioResolver.Refused[odd.Id] = words[0] switch
                    {
                        "age" => () => ProviderException.Unplayable("Sign in to confirm your age"),
                        "protected" => () => new OpenMusic.Providers.SoundCloud.SoundCloudUnavailable(OpenMusic.Providers.SoundCloud.SoundCloudUnavailableReason.Protected),
                        "blocked" => () => new OpenMusic.Providers.SoundCloud.SoundCloudUnavailable(OpenMusic.Providers.SoundCloud.SoundCloudUnavailableReason.Blocked),
                        _ => () => new OpenMusic.Providers.SoundCloud.SoundCloudUnavailable(OpenMusic.Providers.SoundCloud.SoundCloudUnavailableReason.Missing),
                    };
                if (Array.IndexOf(words, "after") is > 0 and var after) MockAudioResolver.Late[odd.Id] = TimeSpan.FromSeconds(double.Parse(words[after + 1], CultureInfo.InvariantCulture));
                services.Player.Play([_tracks[0], odd, _tracks[2], _tracks[3]], startAt: words.Contains("now") ? 1 : 0);
                return true;
            }
            case "flow-count":
                // "flow-count <s>": for so long, what the player's Flow line says, each time it changes, and the queue's rows.
                _ = CountAsync(double.Parse(arg, CultureInfo.InvariantCulture));
                return true;
            case "flow-file":
            {
                await PickPlaylistAsync(2);
                var parts = arg.Split(' ', 2);
                var track = _tracks[int.Parse(parts[0], CultureInfo.InvariantCulture)];
                var played = services.Played;
                if (parts.Length > 1)
                {
                    if (played.StreamOf(track) is { } there) File.Copy(parts[1], there.Url.LocalPath, overwrite: true);
                    else
                    {
                        // One that just failed would rest.
                        if (!played.Wants(track)) played.Clear();
                        await played.KeepAsync(track, _ =>
                        {
                            var name = $"selftest-{Guid.NewGuid():N}{Path.GetExtension(parts[1])}";
                            File.Copy(parts[1], Path.Combine(played.Folder, name));
                            return Task.FromResult(new OpenMusic.Core.Library.PlayedSongs.Fetched(name, new FileInfo(parts[1]).Length, null, null));
                        });
                    }
                }
                Log.Info($"selftest: flow-file {parts[0]}: {(played.Giving(track.Id) is { } kept ? $"kept, {new FileInfo(kept.Path).Length} bytes, {(OpenMusic.Providers.YouTube.Playback.FragmentedMp4File.IsFragmented(kept.Path) ? "in fragments" : "flat")}" : "not kept")}");
                return true;
            }
            case "flow-playlist":
                await PickPlaylistAsync(2);
                flow.SetFlow(arg != "off", PlaybackContext.ForPlaylist(_playlist!));
                return true;
            case "flow-pair":
            {
                await PickPlaylistAsync(2);
                var i = int.Parse(words[0], CultureInfo.InvariantCulture);
                if (words.Length < 2 || words[1] == "off") flow.SetTransition(null, _tracks[i].Id, _tracks[i + 1].Id);
                else
                    flow.SetTransition(new TransitionChoice
                    {
                        Style = TransitionStyles.Parse(words[1]) ?? TransitionStyle.Auto,
                        Beats = words.Length > 2 ? Length(words[2]) : 16,
                        OutShift = words.Length > 3 ? int.Parse(words[3], CultureInfo.InvariantCulture) : 0,
                        InShift = words.Length > 4 ? int.Parse(words[4], CultureInfo.InvariantCulture) : 0,
                    }, _tracks[i].Id, _tracks[i + 1].Id);
                return true;
            }
            case "flow-places":
            {
                await PickPlaylistAsync(2);
                var i = int.Parse(words[0], CultureInfo.InvariantCulture);
                int? Ms(string word) => word == "-" ? null : int.Parse(word, CultureInfo.InvariantCulture);
                flow.SetTransition(new TransitionChoice
                {
                    OutAt = Ms(words[1]), InAt = Ms(words[2]),
                    Beats = words.Length > 3 ? Length(words[3]) : TransitionChoice.AutomaticBeats,
                    Style = words.Length > 4 ? TransitionStyles.Parse(words[4]) ?? TransitionStyle.Auto : TransitionStyle.Auto,
                    Version = words.Length > 5 ? Enum.Parse<FlowVersion>(words[5], ignoreCase: true) : flow.Version,
                    Blend = words.Length > 6 ? Enum.Parse<FlowBlend>(words[6], ignoreCase: true) : null,
                }, _tracks[i].Id, _tracks[i + 1].Id);
                return true;
            }
            case "flow-rows":
                foreach (var column in SelfTest.FindAll<Controls.FlowRowLine>(ShellPage.Current).Where(p => p.ActualWidth > 0))
                {
                    double X(Microsoft.UI.Xaml.UIElement e) => e.TransformToVisual(column).TransformPoint(default).X;
                    var button = SelfTest.FindAll<Microsoft.UI.Xaml.Controls.HyperlinkButton>(column).First();
                    var row = (Microsoft.UI.Xaml.FrameworkElement)((Microsoft.UI.Xaml.FrameworkElement)column.Parent).Parent;
                    var tempo = (Microsoft.UI.Xaml.Controls.TextBlock)column.Children[0];
                    Log.Info(FormattableString.Invariant($"selftest: flow-line \"{tempo.Text}\" to {tempo.ActualWidth:F0}, the button {X(button):F0} to {X(button) + button.ActualWidth:F0} of {column.ActualWidth:F0}, tip \"{Microsoft.UI.Xaml.Controls.ToolTipService.GetToolTip(button)}\", row {row.ActualHeight:F0} high"));
                    var panel = (Controls.FirstFitPanel)column.Children[2];
                    if (panel.Visibility != Microsoft.UI.Xaml.Visibility.Visible) continue;
                    var line = panel.Children.OfType<Microsoft.UI.Xaml.Controls.TextBlock>().First(t => X(t) >= 0);
                    var said = Microsoft.UI.Xaml.Automation.Peers.FrameworkElementAutomationPeer.CreatePeerForElement(panel);
                    var edits = Microsoft.UI.Xaml.Automation.Peers.FrameworkElementAutomationPeer.CreatePeerForElement(button);
                    Log.Info(FormattableString.Invariant($"selftest: flow-row \"{line.Text}\"{(line.IsTextTrimmed ? " trimmed" : "")}, {X(panel):F0} to {X(panel) + panel.ActualWidth:F0} of {column.ActualWidth:F0}, read as {said.GetAutomationControlType()} \"{said.GetName()}\" ({said.GetChildren()?.Count ?? 0} inside), the button \"{edits.GetName()}\", \"{edits.GetHelpText()}\""));
                }
                return true;
            case "flow-source":
            {
                await PickPlaylistAsync(2);
                var url = new Uri(words[1]);
                MockAudioResolver.Own[_tracks[int.Parse(words[0], CultureInfo.InvariantCulture)].Id] = new PlayableStream(url)
                {
                    Duration = double.Parse(words[3], CultureInfo.InvariantCulture), MimeType = words[2],
                    HttpHeaders = url.IsFile ? new Dictionary<string, string>() : new Dictionary<string, string> { ["User-Agent"] = "selftest" },
                };
                return true;
            }
            case "flow-decode":
            {
                await PickPlaylistAsync(2);
                var track = _tracks[int.Parse(words[0], CultureInfo.InvariantCulture)];
                var stream = await services.Streams.ResolveStreamAsync(track, false, CancellationToken.None);
                var clock = System.Diagnostics.Stopwatch.StartNew();
                double from = double.Parse(words[1], CultureInfo.InvariantCulture), to = double.Parse(words[2], CultureInfo.InvariantCulture);
                var samples = await Task.Run(() => services.FlowDecoder.DecodeAsync(stream, from, to, CancellationToken.None));
                if (samples is not null) File.WriteAllBytes(string.Join(' ', words[3..]), System.Runtime.InteropServices.MemoryMarshal.AsBytes(samples.AsSpan()).ToArray());
                Log.Info(FormattableString.Invariant($"selftest: flow-decode {from}-{to}: {samples?.Length ?? 0} samples ({(samples?.Length ?? 0) / FlowAnalyzer.Rate:F3} s) in {clock.ElapsedMilliseconds} ms"));
                return true;
            }
            case "flow-after":
            {
                // "flow-after <i> off|<style> [beats|auto]": song i's own transition into whatever comes next (its menu's).
                await PickPlaylistAsync(2);
                var i = int.Parse(words[0], CultureInfo.InvariantCulture);
                flow.SetTransition(words.Length < 2 || words[1] == "off" ? null : new TransitionChoice
                {
                    Style = TransitionStyles.Parse(words[1]) ?? TransitionStyle.Auto,
                    Beats = words.Length > 2 ? Length(words[2]) : TransitionChoice.AutomaticBeats,
                }, _tracks[i].Id);
                return true;
            }
            case "flow-open":
                await PickPlaylistAsync(2);
                ShellPage.Current.Navigate("playlist", _playlist!.ProviderID);
                return true;
            case "flow-edit":
            {
                await PickPlaylistAsync(2);
                var i = words.Length > 0 ? int.Parse(words[0], CultureInfo.InvariantCulture) : 0;
                _ = Controls.TransitionEditor.ShowAsync(_tracks[i], _tracks[i + 1], PlaybackContext.ForPlaylist(_playlist!));
                return true;
            }
            case "flow-menu":
            {
                // "flow-menu <i>": the song's Transition submenu as it would show, logged.
                await PickPlaylistAsync(2);
                var sub = MediaMenus.TransitionMenu(_tracks[int.Parse(arg, CultureInfo.InvariantCulture)]);
                var items = sub.Items.Select(i => i switch
                {
                    Microsoft.UI.Xaml.Controls.RadioMenuFlyoutItem r => (r.IsChecked ? "(x) " : "( ) ") + r.Text,
                    Microsoft.UI.Xaml.Controls.MenuFlyoutItem m => m.Text,
                    _ => "---",
                });
                Log.Info($"selftest: flow-menu {sub.Text}: {string.Join(" | ", items)}");
                return true;
            }
            case "flow-tempo":
                // The playing song's own tempo, as its menu sets it.
                services.Player.SetTempo(new SongTempo(double.Parse(arg, CultureInfo.InvariantCulture)));
                return true;
            case "flow-ratetest":
            {
                // "flow-ratetest <rate> <rate> …": the current song's rate changed every 2 s; its position against the
                // clock logged around each change (how long a change holds the song up).
                var player = services.Engine.ActivePlayer;
                var clock = System.Diagnostics.Stopwatch.StartNew();
                var startPos = player.PlaybackSession.Position.TotalSeconds;
                var expected = 0.0;
                var rateNow = player.PlaybackSession.PlaybackRate;
                var last = 0.0;
                foreach (var w in words.Append(words[^1]))
                {
                    var until = clock.Elapsed.TotalSeconds + 2;
                    while (clock.Elapsed.TotalSeconds < until)
                    {
                        await Task.Delay(100);
                        var now = clock.Elapsed.TotalSeconds;
                        expected += (now - last) * rateNow;
                        last = now;
                        var pos = player.PlaybackSession.Position.TotalSeconds - startPos;
                        Log.Info(FormattableString.Invariant($"selftest: ratetest {now:F2} s, rate {rateNow:F3}, moved {pos:F3} s, behind {(expected - pos) * 1000:F0} ms"));
                    }
                    rateNow = double.Parse(w, CultureInfo.InvariantCulture);
                    player.PlaybackSession.PlaybackRate = rateNow;
                }
                return true;
            }
            case "flow-gap":
            {
                // "flow-gap <s>": for so long, how long at most the song playing didn't move on (a gap in the sound; not by
                // volume, which is 0 in a test), and how the song went back to its own tempo.
                var players = services.Engine.Players;
                var (places, moved) = (new double[2], new double[2]);
                var clock = System.Diagnostics.Stopwatch.StartNew();
                var (worst, worstAt, heard) = (0.0, 0.0, 0.0);
                while (clock.Elapsed.TotalSeconds < double.Parse(words[0], CultureInfo.InvariantCulture))
                {
                    await Task.Delay(5);
                    var now = clock.Elapsed.TotalSeconds;
                    for (var i = 0; i < 2; i++)
                    {
                        var at = players[i].PlaybackSession.Position.TotalSeconds;
                        if (Math.Abs(at - places[i]) > 0.0005) (places[i], moved[i]) = (at, now);
                        if (ReferenceEquals(players[i], services.Engine.ActivePlayer) && now - moved[i] < 0.02) heard = now;
                    }
                    if (now - heard > worst) (worst, worstAt) = (now - heard, now);
                }
                Log.Info(FormattableString.Invariant($"selftest: flow-gap: longest {worst * 1000:F0} ms, over at {worstAt:F2} s; own tempo {services.Engine.TempoReturnResult}; rate {services.Engine.ActivePlayer.PlaybackSession.PlaybackRate:F4} at {services.Engine.ActivePlayer.PlaybackSession.Position.TotalSeconds:F2} s of {services.Player.Current?.Title}"));
                return true;
            }
            case "flow-marker":
                // Where the progress bar marks the transition now (its song and the next), or that nothing is marked.
                Log.Info(FlowMarker.Mark is { } marked
                    ? FormattableString.Invariant($"selftest: flow-marker {marked.TrackId} > {marked.NextId}{(marked.Begun ? " begun" : "")}: {marked.Start:F2}–{marked.End:F2} s, in at {marked.NextStart:F2}–{marked.NextEnd:F2} s, \"{FlowText.Line(marked)}\", {FlowMarker.Now.Moment} {FlowMarker.Now.Seconds:F1} s (now {services.Player.CurrentTime:F2} s, current {services.Player.Current?.Id})")
                    : FormattableString.Invariant($"selftest: flow-marker none (now {services.Player.CurrentTime:F2} s, current {services.Player.Current?.Id})"));
                Log.Info($"selftest: flow-marker drawn: {FlowMarkerOverlay.Latest?.DebugState}");
                return true;
            case "flow-editor":
                // "flow-editor <style>|beats <n>|drag <a|b> <beats>|preview|save|reset": acts on the open editor.
                if (Controls.TransitionEditor.Current is not { } editor) throw new InvalidOperationException("no transition editor open");
                await editor.SelfTestAsync(arg.StartsWith("snap ", StringComparison.Ordinal) ? ["snap", arg[5..]] : words);
                return true;
        }
        return false;
    }

    /// <summary>The demo's first playlist with enough songs (the same one every run).</summary>
    private static async Task CountAsync(double seconds)
    {
        var (player, clock, last, rows) = (App.Services.Player, System.Diagnostics.Stopwatch.StartNew(), "", "");
        while (clock.Elapsed.TotalSeconds < seconds)
        {
            var (moment, left, _) = FlowMarker.Mark?.At(player.Current?.Id, player.CurrentTime) ?? (FlowMoment.None, 0, 0);
            var says = moment == FlowMoment.None ? "nothing" : FormattableString.Invariant($"{moment} {(int)Math.Ceiling(left)} s");
            if (says != last) Log.Info(FormattableString.Invariant($"selftest: count {player.CurrentTime:F1}: {last = says}"));
            var list = string.Join(" | ", App.Services.PlayerViewModel.UpNext.Take(4).Select(r => $"{r}{(r.FlowLine is { Length: > 0 } line ? $" [{line}]" : "")}"));
            if (list != rows) Log.Info(FormattableString.Invariant($"selftest: rows {player.CurrentTime:F1}: {rows = list}"));
            await Task.Delay(100);
        }
    }

    private static async Task PickPlaylistAsync(int count)
    {
        if (_playlist is not null && _tracks.Count >= count) return;
        var mock = App.Services.Mock ?? throw new InvalidOperationException("flow self-test needs --demo");
        foreach (var p in mock.Catalog.Playlists)
        {
            var tracks = mock.Catalog.PlaylistTracks.GetValueOrDefault(p.ProviderID) ?? [];
            if (tracks.Count < Math.Max(count, 3) || p.Extra.ContainsKey(Playlist.LikedSongsKey)) continue;
            _playlist = p;
            _tracks = [.. tracks];
            Log.Info($"selftest: flow playlist {p.Title} ({p.ProviderID}), {tracks.Count} songs");
            await Task.Yield();
            return;
        }
        throw new InvalidOperationException("no playlist with enough songs");
    }

    /// <summary>A drum track at <paramref name="bpm"/>, 44.1 kHz mono: half a second of silence, then a kick on every beat
    /// (the bar's first one louder), a hat between beats, a bass note per bar and a chord, to the end (faded over 2 s).
    /// At 0 BPM a chord that only swells (no beat to find).</summary>
    private static void WriteDrums(string path, double bpm, double seconds, int seed)
    {
        const int rate = 44100;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var samples = (int)(seconds * rate);
        var x = new float[samples];
        var rng = new Random(seed + 11);
        var period = 60 / bpm;
        const double offset = 0.5;
        var root = 55.0 * Math.Pow(2, seed * 3 / 12.0);
        if (bpm <= 0)
        {
            // No beat at all: a slowly swelling chord.
            for (var i = 0; i < samples; i++)
            {
                var t = (double)i / rate;
                var swell = 0.6 + 0.4 * Math.Sin(2 * Math.PI * t / 7.3);
                x[i] = (float)(swell * (0.12 * Math.Sin(2 * Math.PI * root * 2 * t) + 0.06 * Math.Sin(2 * Math.PI * root * 2.52 * t) + 0.05 * Math.Sin(2 * Math.PI * root * 3 * t)));
            }
        }
        else
        for (var b = 0; ; b++)
        {
            var t0 = offset + b * period;
            if (t0 >= seconds) break;
            var start = (int)(t0 * rate);
            var accent = b % 4 == 0 ? 1.0 : 0.7;
            for (var i = 0; i < (int)(0.15 * rate) && start + i < samples; i++)
            {
                var t = (double)i / rate;
                var f = 48 + 100 * Math.Exp(-t * 35);
                x[start + i] += (float)(accent * 0.55 * Math.Exp(-t * 22) * Math.Sin(2 * Math.PI * f * t));
            }
            var hat = (int)((t0 + period / 2) * rate);
            for (var i = 0; i < (int)(0.04 * rate) && hat + i < samples; i++)
                x[hat + i] += (float)(0.12 * Math.Exp(-(double)i / rate * 90) * (rng.NextDouble() * 2 - 1));
            if (b % 4 != 0) continue;
            // A bass note and a soft chord for the bar (so the filters have something to take away).
            var bar = (int)(4 * period * rate);
            var chord = (b / 4) % 2 == 0 ? new[] { 1.0, 1.26, 1.5 } : new[] { 1.12, 1.41, 1.68 };
            for (var i = 0; i < bar && start + i < samples; i++)
            {
                var t = (double)i / rate;
                var env = Math.Min(1, t / 0.02) * Math.Exp(-t * 0.8);
                var v = 0.18 * env * Math.Sin(2 * Math.PI * root * t);
                foreach (var c in chord) v += 0.035 * env * Math.Sin(2 * Math.PI * root * 4 * c * t);
                x[start + i] += (float)v;
            }
        }
        var data = new byte[44 + samples * 2];
        var span = data.AsSpan();
        "RIFF"u8.CopyTo(span);
        BinaryPrimitives.WriteInt32LittleEndian(span[4..], 36 + samples * 2);
        "WAVEfmt "u8.CopyTo(span[8..]);
        BinaryPrimitives.WriteInt32LittleEndian(span[16..], 16);
        BinaryPrimitives.WriteInt16LittleEndian(span[20..], 1);
        BinaryPrimitives.WriteInt16LittleEndian(span[22..], 1);
        BinaryPrimitives.WriteInt32LittleEndian(span[24..], rate);
        BinaryPrimitives.WriteInt32LittleEndian(span[28..], rate * 2);
        BinaryPrimitives.WriteInt16LittleEndian(span[32..], 2);
        BinaryPrimitives.WriteInt16LittleEndian(span[34..], 16);
        "data"u8.CopyTo(span[36..]);
        BinaryPrimitives.WriteInt32LittleEndian(span[40..], samples * 2);
        for (var i = 0; i < samples; i++)
        {
            var t = (double)i / rate;
            var fade = Math.Min(1, (seconds - t) / 2);
            BinaryPrimitives.WriteInt16LittleEndian(span[(44 + i * 2)..], (short)Math.Clamp(x[i] * fade * short.MaxValue, short.MinValue, short.MaxValue));
        }
        var tmp = path + ".tmp";
        File.WriteAllBytes(tmp, data);
        File.Move(tmp, path, overwrite: true);
    }
}
#endif
