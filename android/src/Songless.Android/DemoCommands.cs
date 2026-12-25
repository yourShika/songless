#if DEMO
using System.Globalization;
using OpenMusic.Core;
using Songless.Mobile.App;
using Songless.Mobile.Audio;
using Songless.Droid.Playback;

namespace Songless.Droid;

/// <summary>Sets up the demo for tests in the emulator: am start … --es do "flow blend 16;left 20". Only in demo builds.</summary>
internal static class DemoCommands
{
    /// <summary>The widget as a launcher would show it, four cells by one, into files/widget.png, and its texts in the log.</summary>
    private static void WidgetShot()
    {
        var context = Android.App.Application.Context;
        var density = context.Resources!.DisplayMetrics!.Density;
        var holder = new Android.Widget.FrameLayout(context);
        var view = HomeWidget.Views(context).Apply(context, holder)!;
        var (width, height) = ((int)(360 * density), (int)(76 * density));
        view.Measure(Android.Views.View.MeasureSpec.MakeMeasureSpec(width, Android.Views.MeasureSpecMode.Exactly),
            Android.Views.View.MeasureSpec.MakeMeasureSpec(height, Android.Views.MeasureSpecMode.Exactly));
        view.Layout(0, 0, width, height);
        using var bitmap = Android.Graphics.Bitmap.CreateBitmap(width, height, Android.Graphics.Bitmap.Config.Argb8888!)!;
        bitmap.EraseColor(Android.Graphics.Color.ParseColor("#3A4A5A"));
        view.Draw(new Android.Graphics.Canvas(bitmap));
        var file = Path.Combine(context.GetExternalFilesDir(null)!.AbsolutePath, "widget.png");
        using (var stream = File.Create(file)) bitmap.Compress(Android.Graphics.Bitmap.CompressFormat.Png!, 100, stream);
        string Text(int id) => view.FindViewById<Android.Widget.TextView>(id)!.Text ?? "";
        var toggle = view.FindViewById<Android.Widget.ImageButton>(Resource.Id.widget_toggle)!;
        Log.Info($"do: widget \"{Text(Resource.Id.widget_title)}\" / \"{Text(Resource.Id.widget_subtitle)}\", button {toggle.ContentDescription}, next {(view.FindViewById(Resource.Id.widget_next)!.Enabled ? "on" : "off")}, in {file}");
    }

    /// <summary>Waits up to a minute for <paramref name="so"/>.</summary>
    private static async Task<bool> Until(Func<bool> so)
    {
        // Often: a hard cut runs for a few hundredths only.
        var waited = System.Diagnostics.Stopwatch.StartNew();
        while (waited.Elapsed.TotalSeconds < 60)
        {
            if (so()) return true;
            await Task.Delay(10);
        }
        Log.Info("do: waited a minute for nothing");
        return false;
    }

    /// <summary>With a test's hub on this machine. The demo keeps the pairing only in memory.</summary>
    private static async Task Pair(string link)
    {
        if (Songless.Mobile.Devices.HubService.ParseLink(link) is not { } pairing) { Log.Info("do: no pairing link"); return; }
        try { await AppModel.Current.Hub.PairAsync(pairing.HubUrl, pairing.Code, pairing.Fingerprint, "Demo phone", shareLibrary: false); }
        catch (Exception e) { Log.Error("do: pair", e); }
    }

    public static async void Run(string said)
    {
        var model = AppModel.Current;
        var (player, s) = (model.Player, model.Settings);
        foreach (var line in said.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            var words = line.Split(' ');
            string Word(int i) => words.Length > i ? words[i] : "";
            double Number(int i) => double.TryParse(Word(i), CultureInfo.InvariantCulture, out var n) ? n : 0;
            var on = Word(1) != "off";
            var sound = model.Engine as ExoEngine;
            // A song kept from an earlier play would come from the phone, whatever the source does.
            void KeepsPlayed() => model.Played.Limit = DemoAudio.Late > 0 || DemoAudio.Fails || DemoAudio.Offline || DemoAudio.Server is not null ? 0 : model.Settings.PlayedSongsLimit * OpenMusic.Core.Library.PlayedSongs.Megabyte;
            Log.Info("do: " + line);
            if (words[0] is not ("wait" or "begun" or "runup" or "verdict" or "state" or "probe")) sound?.Expect();
            switch (words[0])
            {
                case "mix": model.Play(model.Mixes.All[(int)Number(1)], 0, false); break;
                case "play": player.Resume(); break;
                case "pause": model.Pause(); break;
                // A folder with videos in place of YouTube's: adb push … /sdcard/Android/data/<app>/files/canvas
                case "canvas": model.Canvases.Mock = Word(1) == "none" ? null : Android.App.Application.Context.GetExternalFilesDir("canvas")!.AbsolutePath; if (Word(1) is "on" or "off") model.Canvases.Turn(on); Shell.Current.NowPlaying.Reload(); break;
                case "discord": model.Discord.Turn(on); break;
                case "choose": if (player.Current is { } chosen) model.ShowSheet(new Songless.Mobile.PlayerViews.CanvasChooser(chosen)); break;
                case "next": player.Next(); break;
                // Now Playing with its queue open (one list, scrolled to the current song).
                case "queue": Shell.Current.NowPlaying.Open(Songless.Mobile.PlayerViews.PlayerMode.Queue); break;
                // Android Auto without a car: browse the own CarService as a car would, and play through the session.
                case "car": Car.Browse(Word(1) is { Length: > 0 } parent ? parent : null); break;
                case "livelyrics": model.LiveLyrics.SetOn(on); break;
                // The Home screen widget: "widget toggle|next|previous" presses a button, "widget" draws it into files/widget.png.
                case "widget" when Word(1) is { Length: > 0 } button: WidgetButtons.Press(model, "songless.widget." + button); break;
                case "widget": WidgetShot(); break;
                case "carplay": Car.Controls()?.PlayFromMediaId(Word(1), null); break;
                case "carsearch": Car.Controls()?.PlayFromSearch(string.Join(' ', words.Skip(1)), null); break;
                case "seek": player.Seek(Number(1)); break;
                case "left": player.Seek((player.Duration ?? 200) - Number(1)); break;
                case "wait": await Task.Delay((int)(Number(1) * 1000)); break;
                case "flow":
                    model.TransitionMode = on ? TransitionMode.Flow : TransitionMode.None;
                    if (on && TransitionStyles.Parse(Word(1)) is { } style) { model.Flow.FlowDefault = new TransitionChoice { Style = style, Beats = (int)Number(2) }; model.Flow.Changed?.Invoke(); }
                    break;
                // "place 90.5 30.2 14 blend": this song is left there, the next one comes in there; 0 beats: automatic. "place off".
                case "place":
                    if (player.Current is { } left && model.Following?.Track is { } entered)
                        model.Flow.SetTransition(!on ? null : new TransitionChoice
                        {
                            Style = TransitionStyles.Parse(Word(4)) ?? TransitionStyle.Auto, Beats = (int)Number(3), Version = model.Flow.Version,
                            OutAt = TransitionPlaces.Ms(Number(1)), InAt = TransitionPlaces.Ms(Number(2)),
                        }, AppModel.FlowId(left), AppModel.FlowId(entered));
                    model.Flow.Changed?.Invoke();
                    break;
                // The next song's tempo in the transition from this one: "pace match", "pace own", "pace 1.25", "pace off".
                case "pace":
                    if (player.Current is { } leaves && model.Following?.Track is { } comes)
                        model.Flow.SetTransition((model.Flow.TransitionBetween(AppModel.FlowId(leaves), AppModel.FlowId(comes)) ?? new TransitionChoice { Version = model.Flow.Version }) with
                        {
                            TempoMatch = Word(1) == "match", TempoRate = Word(1) == "own" ? 1 : Number(1) is > 0 and var pace ? pace : null,
                        }, AppModel.FlowId(leaves), AppModel.FlowId(comes));
                    model.Flow.Changed?.Invoke();
                    break;
                // The planned transition as the editor plays it, n seconds around it.
                case "hear": if (sound is not null) await sound.TestPreviewAsync(Math.Max(1, Number(1))); break;
                case "version": model.Flow.Version = Word(1) == "experimental" ? FlowVersion.Experimental : FlowVersion.Classic; model.Flow.Changed?.Invoke(); break;
                case "repeat": player.RepeatMode = Word(1) switch { "one" => RepeatMode.One, "all" => RepeatMode.All, _ => RepeatMode.Off }; break;
                // The song that plays once more after itself; "alone": nothing else in the queue.
                case "twice": if (player.Current is { } again) player.PlayNext([again]); break;
                case "alone": if (player.Current is { } only) player.Play([only]); break;
                case "fade": s.Crossfade = Number(1); model.Flow.Flow = false; model.ApplySound(); break;
                case "eq": s.Equalizer.IsOn = on; if (EqualizerPresets.Parse(Word(1)) is { } preset) s.Equalizer.Apply(preset); model.ApplySound(); break;
                case "vocals": model.Karaoke = Number(1) > 0; model.ReduceVocals = Number(1); break;
                case "tempo": player.SetTempo(new SongTempo(Number(1), Word(2) != "pitch")); break;
                case "trim": if (player.Current is { } track) player.SetTrim(track, new SongTrim((int)(Number(1) * 1000), (int)(Number(2) * 1000))); break;
                case "soft": s.SoftNext = on; model.ApplySound(); break;
                case "skip": s.SkipSilence = on; model.ApplySound(); break;
                case "pausefade": s.FadeOnPause = on; model.ApplySound(); break;
                case "at":
                    if (model.Mixer is not { } engine) break;
                    engine.InTime = true;
                    Log.Info($"do: cued {await engine.CueAsync(Number(1))}");
                    var started = System.Diagnostics.Stopwatch.StartNew();
                    engine.PlayAt(Number(1), Number(2));
                    for (var i = 0; i < 12; i++)
                    {
                        await Task.Delay(500);
                        Log.Info(string.Create(CultureInfo.InvariantCulture, $"do: {started.Elapsed.TotalSeconds:F3} s, song at {engine.PreciseTime:F3}, should be {Math.Max(Number(1), Number(1) + started.Elapsed.TotalSeconds - Number(2)):F3}"));
                    }
                    break;
                // Scenarios (ExoEngine.Scenes.cs): "scene name" starts the watching afresh, "verdict" ends it.
                case "scene": sound?.Watch(true); Log.Info("scene: " + string.Join(' ', words.Skip(1))); break;
                // The way back to the song's own tempo: its next n starts come too late (three to a try); "step": as a new rate at once.
                case "latestarts": if (sound is not null) sound.TestLateStarts = (int)Number(1); break;
                case "step": sound?.TestStep(); break;
                case "verdict": if (sound is not null) Log.Info("verdict: " + await sound.VerdictAsync()); sound?.Watch(false); break;
                // To n seconds before the transition that is planned, once it is.
                case "near": if (await Until(() => FlowMarker.Mark is { Begun: false } && sound?.IsSettled == true)) { sound?.Expect(); player.Seek(FlowMarker.Mark!.Start - Number(1)); } break;
                // Until the next song runs up, or until both play; and n seconds more.
                case "runup": if (await Until(() => sound?.RunsUp == true)) await Task.Delay((int)(Number(1) * 1000)); break;
                case "begun": if (await Until(() => FlowMarker.Mark is { Begun: true })) await Task.Delay((int)(Number(1) * 1000)); break;
                // YouTube Music's songs of all the playlists, n of them from the m-th on: none that needs its copy looked for.
                case "songs":
                    var songs = model.Mixes.All.SelectMany(m => m.Tracks).Where(t => t.Provider == ProviderId.YouTubeMusic).DistinctBy(t => t.Id).Skip((int)Number(2)).Take(Math.Max(1, (int)Number(1))).ToList();
                    Log.Info($"do: {songs.Count} songs");
                    player.Play(songs, 0, false);
                    break;
                // A folder with music of the test's own: adb push … /sdcard/Android/data/<app>/files/own. "own", "own check", "own play [n]",
                // "own list" (the phone's music list, once it may be read), "own page", "own state".
                case "own" when Word(1) == "check": model.Own.CheckNow(); break;
                case "own" when Word(1) == "list": await model.Own.AddAsync([new OpenMusic.Core.Library.OwnRoot("library", OpenMusic.Core.Library.OwnRoot.LibraryList, "Music")]); break;
                case "own" when Word(1) == "page": model.Open(new Songless.Mobile.Pages.OwnFilesPage()); break;
                case "own" when Word(1) == "play": model.Play([.. model.Own.Library.Shown.OrderBy(o => o.Title, StringComparer.Ordinal).Select(o => o.Track)], null, (int)Number(2)); break;
                case "own" when Word(1) == "state":
                    foreach (var o in model.Own.Library.All) Log.Info(string.Create(CultureInfo.InvariantCulture, $"do: own {o.Format} {o.Seconds:F1} s, {(model.Own.IsHere(o) ? "here" : "not here")}, {o.State}, cover {(o.Cover is null ? "no" : "yes")}, loudness {o.Loudness:F1}"));
                    foreach (var no in model.Own.Library.Refused) Log.Info($"do: own refused, {no.Why}");
                    break;
                case "own":
                    var came = await model.Own.AddAsync([Platform.FolderAt(Android.App.Application.Context.GetExternalFilesDir("own")!.AbsolutePath)]);
                    Log.Info($"do: own {came?.Found} files, {came?.Added.Count} songs, {came?.NotAdded.Count} refused");
                    break;
                case "by": player.Skip(Number(1)); break;
                case "end": player.Seek(player.Duration ?? 0); break;
                case "previous": player.Previous(); break;
                case "drop": player.RemoveUpNext([0]); break;
                case "swap": player.MoveUpNext([0], 3); break;
                case "insert": player.PlayNext([model.Mixes.All.SelectMany(m => m.Tracks).Last(t => t.Provider == ProviderId.YouTubeMusic)]); break;
                case "clear": player.ClearUpNext(null, includingAutoplay: true); break;
                case "late": DemoAudio.Late = Number(1); KeepsPlayed(); break;
                case "fails": (DemoAudio.Fails, DemoAudio.Passing) = (on, Word(1) == "passing"); KeepsPlayed(); break;
                case "server": DemoAudio.Server = on ? Word(1) : null; KeepsPlayed(); break;
                // The n-th song to come is one of SoundCloud's that can't play: "broken 1 copy" has the same song on YouTube
                // Music, "broken 1" has none. "broken off": all play.
                case "broken" when !on: DemoAudio.Broken.Clear(); break;
                case "broken":
                    if (player.CurrentIndex is not { } here || here + (int)Number(1) is var place && place >= player.Queue.Count) break;
                    var list = player.Queue.Select(e => e.Track).ToList();
                    list[place] = list[place] with { Provider = ProviderId.SoundCloud, ProviderID = "broken-" + list[place].ProviderID, Title = Word(2) == "copy" ? list[place].Title : "Nowhere Else " + place };
                    DemoAudio.Broken[list[place].Id] = true;
                    player.Play(list, here, false);
                    break;
                case "nobeats": DemoAudio.NoBeats = on; break;
                // The connection gone: the app is told, and no stream comes ("saved": all the songs are on the phone).
                case "offline": DemoAudio.Offline = on && Word(1) != "saved"; KeepsPlayed(); player.PlaysOffline = track => Word(1) == "saved" || model.PlaysOffline(track) || model.Played.Has(track); model.Downloads.ForceOffline(on ? true : null); break;
                case "lyrics":
                    foreach (var sung in new[] { player.Current, model.Following?.Track }.OfType<Track>())
                    {
                        await model.Lyrics.LoadAsync(sung);
                        Log.Info($"do: {SungLine.Of(model.Lyrics.Cached(sung), model.Lyrics.Offset(sung))?.Count ?? 0} timed lines of {sung.Title}");
                    }
                    break;
                case "nolyrics": if (model.Mixer is { } mixer) mixer.Sung = on ? _ => null : track => SungLine.Of(model.Lyrics.Cached(track), model.Lyrics.Offset(track)); break;
                case "pair": await Pair(string.Join(' ', words.Skip(1))); break;
                case "nudge": model.Mixer?.Nudge(Number(1)); break;
                case "together": if (model.Mixer is { } e) e.InTime = on; break;
                case "probe":
                    for (var i = 0; i < Number(1); i++)
                    {
                        Log.Info("do: " + (model.Engine as Playback.ExoEngine)?.Probe());
                        await Task.Delay(500);
                    }
                    break;
                case "shuffle": model.NextShuffle(); break;
                case "auto": if (on) model.Auto.Open(); else Shell.Current.CloseOverlays(); break;
                case "sheet":
                    if (Word(1) == "editor" && player.Current is { } first && model.Following?.Track is { } second) model.ShowSheet(new Songless.Mobile.PlayerViews.TransitionEditor(first, second));
                    else Shell.Current.CloseOverlays();
                    break;
                case "state":
                    Log.Info(string.Create(CultureInfo.InvariantCulture, $"do: “{player.Current?.Title}” at {player.CurrentTime:F2} of {player.Duration:F2}, {player.State}, next “{model.Following?.Track.Title}”, tempo {player.Rate}, trim {player.CurrentTrim}, mark {(Songless.Mobile.Audio.FlowMarker.Mark is { } mark ? $"{mark.Start:F1}–{mark.End:F1} into {mark.NextId}" : "none")}, skips {player.UpNext.Count(e => player.IsPassedOver(e.Uid))}"));
                    break;
            }
        }
    }
}
#endif
