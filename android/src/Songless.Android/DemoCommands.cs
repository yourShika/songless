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
            Log.Info("do: " + line);
            switch (words[0])
            {
                case "mix": model.Play(model.Mixes.All[(int)Number(1)], 0, false); break;
                case "play": player.Resume(); break;
                case "pause": player.Pause(); break;
                // A folder with videos in place of YouTube's: adb push … /sdcard/Android/data/<app>/files/canvas
                case "canvas": model.Canvases.Mock = Word(1) == "none" ? null : Android.App.Application.Context.GetExternalFilesDir("canvas")!.AbsolutePath; if (Word(1) is "on" or "off") model.Canvases.Turn(on); Shell.Current.NowPlaying.Reload(); break;
                case "discord": model.Discord.Turn(on); break;
                case "choose": if (player.Current is { } chosen) model.ShowSheet(new Songless.Mobile.PlayerViews.CanvasChooser(chosen)); break;
                case "next": player.Next(); break;
                // Android Auto without a car: browse the own CarService as a car would, and play through the session.
                case "car": Car.Browse(Word(1) is { Length: > 0 } parent ? parent : null); break;
                case "livelyrics": model.LiveLyrics.SetOn(on); break;
                case "carplay": Car.Controls()?.PlayFromMediaId(Word(1), null); break;
                case "carsearch": Car.Controls()?.PlayFromSearch(string.Join(' ', words.Skip(1)), null); break;
                case "seek": player.Seek(Number(1)); break;
                case "left": player.Seek((player.Duration ?? 200) - Number(1)); break;
                case "wait": await Task.Delay((int)(Number(1) * 1000)); break;
                case "flow":
                    model.TransitionMode = on ? TransitionMode.Flow : TransitionMode.None;
                    if (on && TransitionStyles.Parse(Word(1)) is { } style) { model.Flow.FlowDefault = new TransitionChoice { Style = style, Beats = (int)Number(2) }; model.Flow.Changed?.Invoke(); }
                    break;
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
                    if (Word(1) == "editor" && player.Current is { } first && player.UpNext.FirstOrDefault()?.Track is { } second) model.ShowSheet(new Songless.Mobile.PlayerViews.TransitionEditor(first, second));
                    else Shell.Current.CloseOverlays();
                    break;
                case "state":
                    Log.Info(string.Create(CultureInfo.InvariantCulture, $"do: “{player.Current?.Title}” at {player.CurrentTime:F2} of {player.Duration:F2}, {player.State}, next “{player.UpNext.FirstOrDefault()?.Track.Title}”, tempo {player.Rate}, trim {player.CurrentTrim}"));
                    break;
            }
        }
    }
}
#endif
