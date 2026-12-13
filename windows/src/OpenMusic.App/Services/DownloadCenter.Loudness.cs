using System.Buffers.Binary;
using OpenMusic.Core;
using OpenMusic.Core.Library;
using Windows.Media.MediaProperties;
using Windows.Media.Transcoding;
using Windows.Storage;
using Windows.Storage.Streams;

namespace OpenMusic.App.Services;

/// <summary>
/// Sound Check for saved songs from YouTube nobody told the loudness of (older downloads, some from another device): the file
/// itself is measured once (<see cref="LoudnessMeter"/>), one at a time with a pause in between. No service is asked.
/// SoundCloud gives no loudness: its songs play as loud from disk as they stream. Waits while a game runs
/// (<see cref="GameMode"/>) and while Energy Saver is on.
/// </summary>
public sealed partial class DownloadCenter
{
    /// <summary>Enough for the loudness (K-weighting says little above 12 kHz), and half the work.</summary>
    private const int LoudnessRate = 24_000;
    /// <summary>Of something longer, this much stands for the rest.</summary>
    private static readonly TimeSpan LongestMeasured = TimeSpan.FromMinutes(20);
    /// <summary>So many are written down together.</summary>
    private const int LoudnessBatch = 10;

    private bool _measuresLoudness;
    /// <summary>Files that couldn't be measured: not again before the next start.</summary>
    private readonly HashSet<string> _unmeasured = new(StringComparer.Ordinal);

    internal async void MeasureLoudness()
    {
        if (_measuresLoudness || !_started) return;
        _measuresLoudness = true;
        var measured = new List<(DownloadedSong Song, double Db)>();
        var count = 0;
        try
        {
            while (!GameMode.HoldsBack(MeasureLoudness) && !OwnAccord.SavesEnergy()
                && Store.All.FirstOrDefault(s => LacksLoudness(s) && !_unmeasured.Contains(FileKey(s))) is { } song)
            {
                // Also one that went well: until it is written down.
                _unmeasured.Add(FileKey(song));
                if (_damaged.ContainsKey(song.Id) || !File.Exists(Store.PathOf(song))) continue;
                try
                {
                    if (await Task.Run(() => LoudnessOfAsync(Store.PathOf(song), song.Duration > LongestMeasured.TotalSeconds)) is { } db) measured.Add((song, db));
                }
                catch (Exception e)
                {
                    Log.Info($"downloads: the loudness of a saved song couldn't be measured ({e.GetType().Name}: {Log.Redact(e.Message)})");
                }
                count++;
                if (measured.Count >= LoudnessBatch) Write();
                await Task.Delay(TimeSpan.FromSeconds(2));
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Info($"downloads: {e.GetType().Name} while measuring the loudness");
        }
        finally
        {
            Write();
            _measuresLoudness = false;
            if (count > 0) Log.Info($"downloads: measured the loudness of {count} saved songs");
        }

        void Write()
        {
            if (measured.Count == 0) return;
            var songs = measured.ToList();
            measured.Clear();
            try
            {
                Store.SetLoudness(songs);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Log.Info($"downloads: the measured loudness couldn't be saved ({e.GetType().Name})");
            }
        }
    }

    private static bool LacksLoudness(DownloadedSong song) => song.LoudnessDb is null && (song.Source ?? song.Track).Provider == ProviderId.YouTubeMusic;

    private static string FileKey(DownloadedSong song) => $"{song.File} {song.Date.Ticks}";

    private static async Task<double?> LoudnessOfAsync(string path, bool isLong)
    {
        var profile = MediaEncodingProfile.CreateWav(AudioEncodingQuality.Low);
        profile.Audio = AudioEncodingProperties.CreatePcm(LoudnessRate, 2, 16);
        profile.Video = null;
        var file = await StorageFile.GetFileFromPathAsync(path);
        using var input = await file.OpenReadAsync();
        using var output = new InMemoryRandomAccessStream();
        var transcoder = new MediaTranscoder { AlwaysReencode = true };
        if (isLong) transcoder.TrimStopTime = LongestMeasured;
        var prepared = await transcoder.PrepareStreamTranscodeAsync(input, output, profile);
        if (!prepared.CanTranscode) throw new InvalidOperationException($"can't decode ({prepared.FailureReason})");
        await prepared.TranscodeAsync();
        var meter = new LoudnessMeter(LoudnessRate, 2);
        using var reader = new DataReader(output.GetInputStreamAt(0));
        // The sound begins after the headers; a piece is whole frames (two samples of two bytes).
        var bytes = new byte[LoudnessRate * 4];
        var samples = new float[bytes.Length / 2];
        var head = new byte[Math.Min(output.Size, 4096)];
        await reader.LoadAsync((uint)head.Length);
        reader.ReadBytes(head);
        var start = head.AsSpan().IndexOf("data"u8) + 8;
        if (start < 8) throw new InvalidOperationException("no audio in the decoded file");
        Add(head.AsSpan(start));
        var rest = (head.Length - start) % 4;
        head.AsSpan(head.Length - rest).CopyTo(bytes);
        while (true)
        {
            var loaded = (int)await reader.LoadAsync((uint)(bytes.Length - rest));
            if (loaded == 0) break;
            var piece = new byte[loaded];
            reader.ReadBytes(piece);
            piece.CopyTo(bytes, rest);
            var length = rest + loaded;
            Add(bytes.AsSpan(0, length));
            rest = length % 4;
            bytes.AsSpan(length - rest, rest).CopyTo(bytes);
        }
        return meter.Result();

        void Add(ReadOnlySpan<byte> pcm)
        {
            var count = pcm.Length / 4 * 2;
            for (var i = 0; i < count; i++) samples[i] = BinaryPrimitives.ReadInt16LittleEndian(pcm[(i * 2)..]) / 32768f;
            meter.Add(samples.AsSpan(0, count));
        }
    }
}
