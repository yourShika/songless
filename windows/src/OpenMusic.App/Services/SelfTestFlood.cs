#if DEBUG
using System.Globalization;
using OpenMusic.Core;
using Songless.Hub.Client;

namespace OpenMusic.App.Services;

/// <summary>
/// The self-test's measure for many songs coming from another device at once: <c>flood &lt;songs&gt; [&lt;saved before&gt;]</c>
/// queues made-up songs that a pretended iPhone gives as fast as a real one, <c>flood-report &lt;name&gt;</c> logs how long
/// clicks had to wait since the last report.
/// </summary>
internal static class SelfTestFlood
{
    private static readonly List<double> Waits = [];
    private static bool _watches;
    private static int _given;

    public static async Task<bool> Run(string command, string arg)
    {
        switch (command)
        {
            case "flood":
            {
                var words = arg.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                var count = int.Parse(words[0], CultureInfo.InvariantCulture);
                var before = words.Length > 1 ? int.Parse(words[1], CultureInfo.InvariantCulture) : 0;
                var center = DownloadCenter.Shared;
                var songs = Songs(count + before);
                await Task.Run(() => Directory.CreateDirectory(center.Store.Folder));
                var file = Path.Combine(AppPaths.Root, "selftest-song.wav");
                await File.WriteAllBytesAsync(file, Wav(12));
                foreach (var song in songs.Take(before))
                {
                    var name = Core.Library.DownloadStore.FileName(song.Id, "wav");
                    await Task.Run(() =>
                    {
                        File.Copy(file, Path.Combine(center.Store.Folder, name), overwrite: true);
                        center.Store.Save(new Core.Library.DownloadedSong { Track = song, File = name, Bytes = 2_400_000, Date = DateTimeOffset.UtcNow, Duration = 12, LoudnessDb = -5, FromDevice = "iphone" });
                    });
                }
                HubService.DebugGiver = async (track, path, progress) =>
                {
                    for (var i = 1; i <= 10; i++)
                    {
                        await Task.Delay(40);
                        progress("iphone", i / 10.0);
                    }
                    await Task.Run(() => File.Copy(file, path, overwrite: true));
                    _given++;
                    return (new FetchedSong("wav", 2_400_000, null, 12_000, -5), null, "iphone");
                };
                Watch();
                center.Download(songs.Skip(before), "Self-Test");
                return true;
            }
            case "flood-list":
                // A playlist of all these songs, on screen while they come.
                ShellPage.Current.Navigate("mix", App.Services.Mixes.Create("Flood", Songs(int.Parse(arg, CultureInfo.InvariantCulture))).Id.ToString());
                return true;
            case "flood-report":
            {
                List<double> waits;
                lock (Waits)
                {
                    waits = [.. Waits];
                    Waits.Clear();
                }
                var given = _given;
                _given = 0;
                waits.Sort();
                Log.Info(string.Create(CultureInfo.InvariantCulture,
                    $"selftest: flood {arg}: {given} songs, {DownloadCenter.Shared.Pending.Count} left; a click waits {Middle(0.5):F0} ms (median), {Middle(0.95):F0} ms (95 %), {(waits.Count == 0 ? 0 : waits[^1]):F0} ms at most; {waits.Count} looks"));
                return true;
                double Middle(double part) => waits.Count == 0 ? 0 : waits[Math.Min(waits.Count - 1, (int)(waits.Count * part))];
            }
            default:
                return false;
        }
    }

    /// <summary>Asks the UI thread for an answer every 50 ms, as a click would, and notes how long it took.</summary>
    private static void Watch()
    {
        if (_watches) return;
        _watches = true;
        var queue = App.Services.Dispatcher;
        _ = Task.Run(async () =>
        {
            while (true)
            {
                await Task.Delay(50);
                var asked = System.Diagnostics.Stopwatch.StartNew();
                var answered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                if (!queue.TryEnqueue(() => answered.SetResult())) return;
                await answered.Task;
                lock (Waits) Waits.Add(asked.Elapsed.TotalMilliseconds);
            }
        });
    }

    internal static List<Track> Songs(int count) =>
        [.. Enumerable.Range(0, count).Select(i => new Track
        {
            ProviderID = $"flood{i:D5}", Provider = ProviderId.YouTubeMusic, Title = $"Song {i + 1}", Artists = [new ArtistRef { Name = $"Artist {i % 40}" }],
            Album = new AlbumRef { Title = $"Album {i % 90}" }, Duration = 12, IsPlayable = true,
        })];

    /// <summary>Quiet noise, so the check for a playable file finds sound. Nothing plays it.</summary>
    private static byte[] Wav(int seconds)
    {
        const int rate = 22_050;
        var bytes = seconds * rate * 2;
        using var memory = new MemoryStream();
        using var writer = new BinaryWriter(memory);
        writer.Write("RIFF"u8);
        writer.Write(36 + bytes);
        writer.Write("WAVEfmt "u8);
        writer.Write(16);
        writer.Write((short)1);
        writer.Write((short)1);
        writer.Write(rate);
        writer.Write(rate * 2);
        writer.Write((short)2);
        writer.Write((short)16);
        writer.Write("data"u8);
        writer.Write(bytes);
        var random = new Random(1);
        for (var i = 0; i < bytes / 2; i++) writer.Write((short)random.Next(-200, 200));
        return memory.ToArray();
    }
}
#endif
