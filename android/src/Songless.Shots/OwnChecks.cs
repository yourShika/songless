using System.Diagnostics;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.VisualTree;
using OpenMusic.Core;
using OpenMusic.Core.Library;
using OpenMusic.Core.Mock;
using OpenMusic.Core.Support;
using Songless.Mobile.App;
using Songless.Mobile.Design;
using Songless.Mobile.Devices;
using Songless.Mobile.Pages;
using Songless.Mobile.Views;

/// <summary>Your Files with real, small files made here: taken in without asking anybody, found again, played from the match
/// when the file is gone, looked for once, and ten thousand of them.</summary>
internal static class OwnChecks
{
    public static IEnumerable<(string, Func<string?>)> All(AppModel model, Shell shell, Action<double> pump, Action<Task> wait) =>
    [
        ("own-adding", () => In(model, shell, pump, wait, Adding)),
        ("own-gone", () => In(model, shell, pump, wait, Gone)),
        ("own-removed", () => In(model, shell, pump, wait, Removed)),
        ("own-one-file", () => In(model, shell, pump, wait, OneFile)),
        ("own-again", () => In(model, shell, pump, wait, Again)),
        ("own-matching", () => In(model, shell, pump, wait, Matching)),
        ("own-lyrics", () => In(model, shell, pump, wait, Words)),
        ("own-lookup", () => In(model, shell, pump, wait, Lookup)),
        ("own-stand-in", () => In(model, shell, pump, wait, StandIn)),
        ("own-skipped", () => In(model, shell, pump, wait, Skipped)),
        ("own-elsewhere", () => In(model, shell, pump, wait, Elsewhere)),
        ("own-search", () => In(model, shell, pump, wait, Search)),
        ("own-many", () => In(model, shell, pump, wait, Many)),
        ("own-order", () => In(model, shell, pump, wait, Order)),
        ("own-access-given", () => In(model, shell, pump, wait, AccessGiven)),
        ("own-access-back", () => In(model, shell, pump, wait, AccessBack)),
        ("own-sampler", () => In(model, shell, pump, wait, Sampler)),
        ("own-marks", () => In(model, shell, pump, wait, Marks)),
        ("own-private", () => In(model, shell, pump, wait, InPrivate)),
    ];

    private sealed class Test(AppModel model, Shell shell, Action<double> pump, Action<Task> wait, string folder)
    {
        public AppModel Model => model;
        public Shell Shell => shell;
        public OwnFiles Own => model.Own;
        public Action<double> Pump => pump;
        public string Folder => folder;
        public int Asked, AskedForText;
        public Func<ProviderId, string, IReadOnlyList<Track>> Answer = (_, _) => [];
        public Func<OwnSong, Lyrics?> Text = _ => null;
        public List<string> Said { get; } = [];
        public List<string> Logged { get; } = [];

        public OwnResult? Add(params OwnRoot[] roots)
        {
            var adding = Own.AddAsync(roots.Length > 0 ? roots : [Platform.FolderAt(folder)]);
            wait(adding);
            return adding.Result;
        }

        public void Check()
        {
            Own.CheckNow();
            Until(() => !Own.IsChecking);
        }

        public void Until(Task done) => wait(done);

        public bool Until(Func<bool> done, double seconds = 10)
        {
            var end = DateTime.UtcNow.AddSeconds(seconds);
            do pump(0.02);
            while (!done() && DateTime.UtcNow < end);
            return done();
        }

        public OwnSong Song(string title) => Own.Library.Shown.First(s => s.Title == title);
    }

    private static string? In(AppModel model, Shell shell, Action<double> pump, Action<Task> wait, Func<Test, string?> check)
    {
        var folder = Directory.CreateTempSubdirectory("songless-own-").FullName;
        var music = Directory.CreateDirectory(Path.Combine(folder, "Geheimer Ordner")).FullName;
        var test = new Test(model, shell, pump, wait, music);
        var (sink, own) = (Log.Sink, model.Own);
        void Said(Toast toast) => test.Said.Add(toast.Text);
        model.ToastShown += Said;
        Log.Sink = line => { lock (test.Logged) test.Logged.Add(line); sink?.Invoke(line); };
        OwnFiles.Pace = TimeSpan.Zero;
        _first += 20_000;
        own.SearchForChecks = async (service, query) => { Interlocked.Increment(ref test.Asked); await Task.Delay(5); return test.Answer(service, query); };
        own.LyricsForChecks = async song => { Interlocked.Increment(ref test.AskedForText); await Task.Delay(5); return test.Text(song); };
        try
        {
            if (check(test) is { } problem) return problem;
            lock (test.Logged)
                return test.Logged.FirstOrDefault(l => l.Contains("Geheim", StringComparison.OrdinalIgnoreCase) || l.Contains("Testton", StringComparison.OrdinalIgnoreCase)) is { } line ? "a path or name is in the log: " + line : null;
        }
        finally
        {
            model.ToastShown -= Said;
            Log.Sink = sink;
            (own.SearchForChecks, own.LyricsForChecks) = (null, null);
            model.Settings.OwnLookup = true;
            model.Private.Stop();
            model.Player.Pause();
            shell.CloseOverlays();
            while (shell.Stack.Pop()) pump(0.5);
            foreach (var root in own.Library.Roots.ToList()) own.Remove(root);
            own.Seen();
            pump(0.4);
            try { Directory.Delete(folder, true); } catch (IOException) { }
        }
    }

    private static int _first;

    // MARK: Files

    /// <summary>A short WAV with tags; the number makes its sound its own.</summary>
    internal static string Wav(string folder, string name, int number, string? title, string? artist, string? album = null, int track = 0, double seconds = 0.2)
    {
        // Not the sound of a song an earlier check had: what was known of it would still be.
        number += _first;
        byte[] Chunk(string id, byte[] data) => [.. Encoding.ASCII.GetBytes(id), .. BitConverter.GetBytes(data.Length), .. data, .. data.Length % 2 == 1 ? new byte[1] : []];
        byte[] Text(string id, string? text) => text is null ? [] : Chunk(id, [.. Encoding.UTF8.GetBytes(text), 0]);
        var samples = new byte[(int)(seconds * 8000) * 2];
        for (var i = 0; i < samples.Length / 2; i++) BitConverter.TryWriteBytes(samples.AsSpan(i * 2), (short)(6000 * Math.Sin(i * (0.1 + number % 97 * 0.004))));
        BitConverter.TryWriteBytes(samples, number);
        byte[] format = [1, 0, 1, 0, .. BitConverter.GetBytes(8000), .. BitConverter.GetBytes(16000), 2, 0, 16, 0];
        byte[] list = [.. Encoding.ASCII.GetBytes("INFO"), .. Text("INAM", title), .. Text("IART", artist), .. Text("IPRD", album), .. Text("ITRK", track > 0 ? track.ToString() : null)];
        byte[] inside = [.. Encoding.ASCII.GetBytes("WAVE"), .. Chunk("fmt ", format), .. Chunk("LIST", list), .. Chunk("data", samples)];
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, name);
        File.WriteAllBytes(path, Chunk("RIFF", inside));
        return path;
    }

    private static string Fixtures
    {
        get
        {
            for (var at = new DirectoryInfo(AppContext.BaseDirectory); at is not null; at = at.Parent)
                if (Path.Combine(at.FullName, "Tests", "SonglessLogicTests", "Fixtures", "own-audio") is var there && Directory.Exists(there)) return there;
            throw new DirectoryNotFoundException("own-audio");
        }
    }

    private static Dictionary<string, (string Hash, long Size, DateTime Changed)> State(string folder) => Directory.GetFiles(folder, "*", SearchOption.AllDirectories)
        .ToDictionary(f => f, f => (Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(f))), new FileInfo(f).Length, File.GetLastWriteTimeUtc(f)));

    private static bool IsSame(Dictionary<string, (string, long, DateTime)> before, string folder) => State(folder) is var now && now.Count == before.Count && now.All(n => before.TryGetValue(n.Key, out var was) && was == n.Value);

    internal static Track Copy(OwnSong song, ProviderId service = ProviderId.YouTubeMusic, string? id = null, double off = 0, string? title = null) => new()
    {
        Provider = service, ProviderID = id ?? "copy-" + song.Key[..6], Title = title ?? song.Title, Artists = [.. song.Artists.Select(a => new ArtistRef("a", a))], Duration = song.Seconds + off,
        Artwork = Artwork.FromUrl(MockUrl), Album = new AlbumRef("b", song.Album ?? "Album"),
    };

    private static readonly Uri MockUrl = new("https://example.com/cover.jpg");

    // MARK: Checks

    private static string? Adding(Test t)
    {
        foreach (var file in Directory.GetFiles(Fixtures)) if (!Path.GetFileName(file).StartsWith('.')) File.Copy(file, Path.Combine(t.Folder, Path.GetFileName(file)));
        var other = Path.Combine(t.Folder, "Zweiter");
        Wav(other, "01 Testton A.wav", 1, "Testton A", "Testkünstler", "Testalbum", 1);
        File.WriteAllText(Path.Combine(other, "01 Testton A.lrc"), "[00:00.10]Erste Zeile\n[00:00.15]Zweite Zeile");
        using (var picture = new SkiaSharp.SKBitmap(1400, 1400))
        {
            picture.Erase(SkiaSharp.SKColors.SeaGreen);
            using var data = SkiaSharp.SKImage.FromBitmap(picture).Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
            using var file = File.Create(Path.Combine(other, "cover.png"));
            data.SaveTo(file);
        }
        File.WriteAllText(Path.Combine(other, "Notizen.txt"), "kein Ton");
        var before = State(t.Folder);
        if (t.Add() is not { } result) return "nothing came of the folder";
        if (!IsSame(before, t.Folder)) return "a file of the listener's was changed";
        Console.WriteLine($"  own-adding: {result.Found} found, {result.Added.Count} songs, {result.NotAdded.Count} refused: {string.Join(", ", result.NotAdded.GroupBy(n => n.Why).Select(g => $"{g.Key} {g.Count()}"))}");
        if (result.Added.Count < 30) return $"only {result.Added.Count} songs of {result.Found} files";
        if (result.NotAdded.All(n => n.Why != OwnRefusal.Protected)) return "a protected file wasn't recognized";
        if (t.Asked + t.AskedForText != 0) return $"{t.Asked + t.AskedForText} requests while adding";
        var a = t.Song("Testton A");
        if (a.Text != OwnSong.Beside) return "the .lrc beside the file wasn't seen";
        if (a.Cover is not { } cover || !File.Exists(Path.Combine(t.Own.CoverFolder, cover))) return "cover.png beside the file wasn't taken";
        using (var kept = SkiaSharp.SKBitmap.Decode(Path.Combine(t.Own.CoverFolder, cover))) if (kept.Width != 1000) return $"the cover is {kept.Width} wide";
        if (t.Own.CoverOf(a.Track.Artwork!, 300) is not { IsFile: true }) return "the cover isn't found by its address";
        var lyrics = t.Model.Lyrics.LoadAsync(a.Track);
        t.Until(() => lyrics.IsCompleted);
        if (lyrics.Result is not { IsSynced: true, Lines.Count: 2 }) return "the .lrc isn't what is shown";
        if (t.Own.Library.All.All(s => s.Cover is null || s.Id == a.Id)) return "no picture came out of a file";
        // What leaves the device has neither the folder nor the file's name.
        foreach (var song in t.Own.Library.All)
        {
            var sent = JsonSerializer.Serialize(song.Track) + JsonSerializer.Serialize(HubTracks.ToHub(song.Track));
            if (sent.Contains("Geheim", StringComparison.Ordinal) || HubTracks.ToHub(song.Track).ArtworkUrl is not null) return "a path or the phone's own cover address leaves the device";
        }
        // Once more: nothing new, and nothing is read again.
        var logged = t.Logged.Count;
        t.Check();
        if (t.Logged.Skip(logged).Any(l => l.Contains(" new,") && !l.Contains(", 0 new"))) return "a second check took something in again";
        var again = t.Add();
        return again is not null || !t.Said.Contains(L.T("This folder is already in Your Files.")) ? "the same folder went in twice" : IsSame(before, t.Folder) ? null : "a file was changed by the check";
    }

    private static string? Gone(Test t)
    {
        var path = Wav(t.Folder, "eins.wav", 1, "Testton 1", "Testkünstler");
        Wav(t.Folder, "zwei.wav", 2, "Testton 2", "Testkünstler");
        t.Add();
        var song = t.Song("Testton 1");
        // Renamed and moved: the same song.
        var moved = Path.Combine(Directory.CreateDirectory(Path.Combine(t.Folder, "Unter")).FullName, "anders.wav");
        File.Move(path, moved);
        t.Check();
        if (!t.Own.IsHere(song.Track) || t.Own.Library.Shown.Count(s => s.Title == "Testton 1") != 1) return "a renamed file isn't the same song";
        File.Move(moved, path + ".weg");
        t.Check();
        if (t.Own.IsHere(song.Track) || !t.Own.IsLost(song.Track)) return "a file that is gone counts as here";
        t.Said.Clear();
        t.Model.Play([song.Track], null, 0);
        t.Pump(0.3);
        if (t.Model.Player.Current?.Id == song.Id || !t.Said.Contains(L.T("The file isn't on this device, and it has no match."))) return "a lost song didn't say so: " + string.Join("|", t.Said);
        File.Move(path + ".weg", path);
        t.Check();
        if (!t.Own.IsHere(song.Track)) return "a file that came back isn't here";
        // The whole folder out of reach: nothing is forgotten.
        Directory.Move(t.Folder, t.Folder + "2");
        t.Check();
        var root = t.Own.Library.Roots[0];
        if (t.Own.IsReachable(root) || t.Own.Library.Shown.Count() != 2 || t.Own.IsHere(song.Track)) return "an unreachable folder changed the list";
        Directory.Move(t.Folder + "2", t.Folder);
        t.Check();
        if (!t.Own.IsReachable(root) || !t.Own.IsHere(song.Track)) return "the folder is back, the songs aren't";
        // It goes while the app believes it is there: found out by playing.
        File.Delete(path);
        var resolving = t.Own.ResolveStreamAsync(song.Track, false, CancellationToken.None);
        t.Until(() => resolving.IsCompleted);
        return resolving.IsFaulted && !t.Own.IsHere(song.Track) ? null : "a deleted file still plays";
    }

    private static string? Removed(Test t)
    {
        for (var i = 1; i <= 4; i++) Wav(t.Folder, $"{i}.wav", i, $"Testton {i}", "Testkünstler");
        t.Add();
        var before = State(t.Folder);
        var one = t.Song("Testton 1").Track;
        t.Own.Hide([one]);
        if (t.Own.Library.Shown.Count() != 3 || t.Own.Library.Hidden.Count() != 1) return "Remove from Songless hides nothing";
        t.Check();
        if (t.Own.Library.Shown.Count() != 3) return "a check brought a removed song back";
        t.Own.Library.Show([one.Id]);
        if (t.Own.Library.Shown.Count() != 4) return "Show Again shows nothing";
        // In a playlist it stays when its folder goes.
        var mix = t.Model.Mixes.Create("Testliste", [one]);
        try
        {
            t.Own.Remove(t.Own.Library.Roots[0]);
            if (t.Own.Library.Shown.Any()) return "the folder's songs are still in Your Files";
            if (t.Model.Mixes.Get(mix.Id)!.Tracks.Count != 1) return "the song left the playlist with its folder";
            if (t.Add() is not { Added.Count: 4 } or { NotAdded.Count: > 0 }) return "the folder once more adds nothing";
            return IsSame(before, t.Folder) ? null : "removing changed a file";
        }
        finally { t.Model.Mixes.Delete(mix.Id); }
    }

    /// <summary>Files picked one by one: what is there already isn't added again, and a removed one comes back.</summary>
    private static string? OneFile(Test t)
    {
        var path = Wav(t.Folder, "1.wav", 1, "Testton 1", "Testkünstler");
        if (t.Add(Platform.FileAt(path)) is not { Added.Count: 1 }) return "a picked file isn't added";
        var copy = Path.Combine(Directory.CreateDirectory(Path.Combine(t.Folder, "Kopie")).FullName, "2.wav");
        File.Copy(path, copy);
        t.Said.Clear();
        if (t.Add(Platform.FileAt(copy)) is not { Added.Count: 0 }) return "the same song from another file counts as added";
        if (!t.Said.Contains(L.T("Nothing new: these songs are already in Your Files.")) || t.Own.Library.Shown.Count() != 1) return "it said: " + string.Join("|", t.Said);
        var song = t.Song("Testton 1");
        t.Own.Hide([song.Track]);
        var third = Path.Combine(t.Folder, "Kopie", "3.wav");
        File.Copy(path, third);
        if (t.Add(Platform.FileAt(third)) is not { Added.Count: 1 } || t.Own.Library.IsHidden(song.Id)) return "a removed song that is picked again doesn't come back";
        return null;
    }

    /// <summary>A folder that was out of reach and is added once more is looked through.</summary>
    private static string? Again(Test t)
    {
        var folder = Path.Combine(t.Folder, "Karte");
        Wav(Directory.CreateDirectory(folder).FullName, "1.wav", 1, "Testton 1", "Testkünstler");
        if (t.Add(Platform.FolderAt(folder)) is not { Added.Count: 1 }) return "the folder isn't added";
        var id = t.Song("Testton 1").Id;
        Directory.Move(folder, folder + "-weg");
        t.Add(Platform.FolderAt(folder));
        t.Own.CheckNow();
        t.Until(() => !t.Own.IsChecking);
        Directory.Move(folder + "-weg", folder);
        Wav(folder, "2.wav", 2, "Testton 2", "Testkünstler");
        t.Add(Platform.FolderAt(folder));
        t.Until(() => t.Own.Library.Shown.Count() == 2);
        return t.Own.Library.Shown.Count() == 2 && t.Own.IsHere(t.Own.Library.Song(id)!) ? null : "it wasn't looked through again";
    }

    /// <summary>Which lyrics a file shows, and that the ones that were looked up go with its match.</summary>
    private static string? Words(Test t)
    {
        // Its only lyrics are plain ones inside the file.
        File.Copy(Path.Combine(Fixtures, "odd-texts.mp3"), Path.Combine(t.Folder, "4.mp3"));
        Wav(t.Folder, "1.wav", 1, "Testton Eins", "Testkünstler", "Testalbum");
        Wav(t.Folder, "2.wav", 2, "Testton Zwei", "Testkünstler", "Testalbum");
        Wav(t.Folder, "3.wav", 3, "Testton Drei", "Testkünstler", "Testalbum");
        File.WriteAllText(Path.Combine(t.Folder, "2.lrc"), "Ohne Zeiten");
        t.Add();
        var inside = t.Own.Library.Shown.First(s => s.Format == "mp3");
        var (one, two) = (t.Song("Testton Eins"), t.Song("Testton Zwei"));
        string? Shown(OwnSong song)
        {
            var asked = t.Model.Lyrics.LoadAsync(song.Track);
            t.Until(() => asked.IsCompleted);
            return asked.Result?.Lines[0].Text;
        }
        t.Text = _ => new Lyrics([new LyricLine(0, "Gefunden")], "LRCLIB");
        if (Shown(two) != "Ohne Zeiten") return "the .lrc beside the file isn't what is shown";
        t.Model.Play([inside.Track], null, 0);
        t.Text = _ => throw ProviderException.Unplayable("away");
        if (Shown(inside) is not { } plain) return "LRCLIB can't be reached, and the file's own lyrics don't show";
        if (!t.Model.Lyrics.Knows(inside.Track) || t.Model.Lyrics.Cached(inside.Track)?.Lines[0].Text != plain) return "lyrics that stand in aren't what the page gets";
        t.Model.Play([one.Track], null, 0);
        t.Pump(0.3);
        if (t.Model.Lyrics.Knows(inside.Track)) return "what stood in is still the answer after another song";
        t.Text = _ => new Lyrics([new LyricLine(0, "Gefunden")], "LRCLIB");
        if (Shown(inside) != "Gefunden") return "what is found doesn't go before the plain lyrics in the file";
        // Remove Match: the lyrics go, and stay away.
        t.Own.Links.Choose(one.Id, Copy(one));
        if (Shown(one) != "Gefunden" || t.Own.Library.Song(one.Id)!.Text is null) return "a file has no lyrics from LRCLIB";
        var asked = t.AskedForText;
        t.Own.Links.Choose(one.Id, null);
        // Asked again at once where its lyrics are open: then it is known that there are none.
        if (t.Own.Library.Song(one.Id)!.Text is not null || t.Model.Lyrics.Cached(one.Track) is not null) return "Remove Match left the lyrics";
        if (Shown(one) is not null || t.AskedForText != asked) return "after Remove Match lyrics were looked for again";
        t.Own.Links.Forget(one.Id);
        if (Shown(one) != "Gefunden") return "Match Automatically brings no lyrics back";
        // Remove Match while LRCLIB is still being asked.
        var three = t.Song("Testton Drei");
        t.Text = song =>
        {
            t.Own.Links.Choose(song.Id, null);
            return new Lyrics([new LyricLine(0, "Zu spät")], "LRCLIB");
        };
        return Shown(three) is null && t.Own.Library.Song(three.Id)!.Text is null ? null : "lyrics that come after Remove Match are kept";
    }

    private static string? Matching(Test t)
    {
        Wav(t.Folder, "1.wav", 1, "Testton Eins", "Testkünstler", "Testalbum");
        Wav(t.Folder, "2.wav", 2, "Testton Zwei", "Testkünstler", "Anderes Album");
        Wav(t.Folder, "3.wav", 3, null, null);
        t.Add();
        var (sure, unsure) = (t.Song("Testton Eins"), t.Song("Testton Zwei"));
        t.Answer = (service, query) => service == ProviderId.YouTubeMusic ? query.Contains("Eins") ? [Copy(sure)] : [Copy(unsure, off: 90)] : [];
        t.Model.Play([sure.Track], null, 0);
        if (!t.Until(() => t.Own.MatchOf(sure.Track) is not null)) return $"a sure song has no match ({t.Asked} asked)";
        if (t.Own.Links.Of(sure.Track) is not { ByHand: false }) return "a found match counts as chosen";
        var asked = t.Asked;
        t.Model.Play([unsure.Track], null, 0);
        if (!t.Until(() => t.Own.Library.Song(unsure.Id)!.Maybe.Count > 0)) return "an unsure song has no suggestions";
        t.Pump(0.3);
        asked = t.Asked;
        t.Model.Play([sure.Track], null, 0);
        t.Pump(0.4);
        t.Model.Play([unsure.Track], null, 0);
        t.Pump(0.6);
        if (t.Asked != asked) return $"played again, {t.Asked - asked} more requests";
        var nameless = t.Own.Library.Shown.First(s => s.Artists.Count == 0);
        t.Model.Play([nameless.Track], null, 0);
        t.Pump(0.6);
        if (t.Asked != asked) return "a song without an artist was looked for";
        // By hand, taken back, and by itself again.
        t.Own.Links.Choose(sure.Id, null);
        if (t.Own.MatchOf(sure.Track) is not null) return "Remove Match left it";
        t.Model.Play([sure.Track], null, 0);
        t.Pump(0.6);
        if (t.Own.MatchOf(sure.Track) is not null) return "a removed match came back by itself";
        t.Own.Links.Forget(sure.Id);
        var looking = t.Own.LookAsync(sure.Track);
        t.Until(() => looking.IsCompleted);
        if (t.Own.MatchOf(sure.Track) is null) return "Match Automatically found nothing";
        t.Own.Links.Choose(unsure.Id, Copy(unsure, ProviderId.SoundCloud));
        if (t.Own.Links.Of(unsure.Track) is not { ByHand: true, Song.Provider: ProviderId.SoundCloud }) return "a chosen match isn't there";
        // Songs the app knows anyway match without a request.
        asked = t.Asked;
        var known = new Track { Provider = ProviderId.Spotify, ProviderID = "known", Title = "Testton Vier", Artists = [new ArtistRef(null, "Testkünstler")], Duration = 0.2 };
        var mix = t.Model.Mixes.Create("Testliste", [known]);
        try
        {
            var more = Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(t.Folder)!, "Mehr")).FullName;
            Wav(more, "4.wav", 4, "Testton Vier", "Testkünstler");
            t.Add(Platform.FolderAt(more));
            if (!t.Until(() => t.Own.MatchOf(t.Song("Testton Vier").Track)?.ProviderID == "known", 3)) return "a song of a playlist wasn't recognized";
            return t.Asked == asked ? null : "recognizing a known song asked somebody";
        }
        finally { t.Model.Mixes.Delete(mix.Id); }
    }

    /// <summary>In a Private Session nobody is asked for a file's lyrics, nor for those of the song that stands in for it, and
    /// afterwards they are looked for again.</summary>
    private static string? InPrivate(Test t)
    {
        for (var i = 1; i <= 5; i++) Wav(t.Folder, $"{i}.wav", i, $"Testton {i}", "Testkünstler", "Testalbum");
        t.Add();
        var (one, two, three, other) = (t.Song("Testton 1"), t.Song("Testton 2"), t.Song("Testton 3"), t.Song("Testton 4"));
        var lyrics = t.Model.Lyrics;
        string? Shown(Track track)
        {
            var asked = lyrics.LoadAsync(track);
            t.Until(() => asked.IsCompleted);
            return asked.Result?.Lines[0].Text;
        }
        // Coming back to a song asks again.
        void Leave()
        {
            t.Model.Play([other.Track], null, 0);
            t.Pump(0.3);
            t.Model.Player.Pause();
        }
        t.Text = _ => new Lyrics([new LyricLine(0, "Gefunden")], "LRCLIB");
        var mock = t.Model.Providers.OfType<MockProvider>().First(p => p.Id == ProviderId.YouTubeMusic);
        // One no other check kept lyrics of.
        var songs = mock.SampleTracks(40).Where(s => { var kept = lyrics.Library.LyricsAsync(s.Id); t.Until(() => kept.IsCompleted); return kept.Result is null && !lyrics.Knows(s); }).ToList();
        var match = songs[0];
        t.Own.Links.Choose(two.Id, match);
        var stand = OwnShare.StandIn(two.Track, t.Own.Links.Of(two.Track))!;
        lyrics.Choose(three.Track, new LyricsChoice(101));
        Leave();
        t.Model.Private.Start(PrivateSession.Length.UntilOff);
        var asked = t.AskedForText;
        if (Shown(one.Track) is { } mine) return "a file's lyrics came in a Private Session: " + mine;
        if (Shown(stand) is { } theirs) return "the stand-in's lyrics came in a Private Session: " + theirs;
        if (Shown(three.Track) is { } chosen) return "the version chosen earlier was fetched in a Private Session: " + chosen;
        if (t.AskedForText != asked) return "LRCLIB was asked in a Private Session";
        if (lyrics.HasNone(one.Track)) return "a file nobody was asked about counts as one without lyrics";
        // What is kept shows, also without times.
        var five = t.Song("Testton 5");
        t.Until(lyrics.Library.KeepAsync(five.Track, new Lyrics([new LyricLine(null, "Behalten")], "LRCLIB")));
        if (Shown(five.Track) != "Behalten") return "kept lyrics without times don't show in a Private Session";
        t.Until(lyrics.Library.KeepAsync(match, new Lyrics([new LyricLine(null, "Behalten")], "LRCLIB")));
        lyrics.MatchChanged(stand.Id);
        if (Shown(stand) != "Behalten") return "kept lyrics of a stand-in don't show in a Private Session";
        t.Until(lyrics.Library.RemoveAsync(match.Id));
        t.Model.Private.Stop();
        Leave();
        if (lyrics.Knows(one.Track) || lyrics.Knows(stand) || lyrics.Knows(three.Track)) return "no answer in a Private Session is remembered as one";
        if (Shown(one.Track) != "Gefunden") return "after the Private Session a file has no lyrics";
        if (Shown(stand) is null) return "after the Private Session the stand-in has no lyrics";
        if (Shown(three.Track) != "Test line number 1") return "after the Private Session the chosen version isn't there";
        // It ends while the song still plays: asked again, and what shows stays until then.
        List<string> told = [];
        void Tell(string id) => told.Add(id);
        lyrics.Changed += Tell;
        try
        {
            foreach (var (song, before) in new[] { (one, (string?)null), (five, "Behalten") })
            {
                lyrics.MatchChanged(song.Id);
                t.Model.Private.Start(PrivateSession.Length.UntilOff);
                t.Model.Play([song.Track], null, 0);
                t.Pump(0.3);
                t.Model.Player.Pause();
                if (Shown(song.Track) != before) return "in a Private Session a song that plays shows " + Shown(song.Track);
                told.Clear();
                t.Model.Private.Stop();
                if (!told.Contains(song.Id)) return "nobody was told that lyrics are asked for again";
                if (lyrics.Cached(song.Track)?.Lines[0].Text is var still && still != before && still != "Gefunden") return "the lyrics that showed are gone: " + still;
                if (Shown(song.Track) != "Gefunden") return "the song still plays, and after the Private Session it has no lyrics";
            }
        }
        finally { lyrics.Changed -= Tell; }
        t.Until(lyrics.Library.RemoveAsync(five.Id));
        // One that begins and ends while LRCLIB is asked is no error.
        var cut = false;
        t.Text = _ =>
        {
            if (cut) return new Lyrics([new LyricLine(0, "Gefunden")], "LRCLIB");
            cut = true;
            Avalonia.Threading.Dispatcher.UIThread.Invoke(() => { t.Model.Private.Start(PrivateSession.Length.UntilOff); t.Model.Private.Stop(); });
            throw new OperationCanceledException();
        };
        lyrics.MatchChanged(one.Id);
        if (Shown(one.Track) != "Gefunden" || !cut) return "a Private Session that began and ended on the way took the lyrics";
        // Get Covers and Lyrics: the song it interrupts is asked about once more.
        foreach (var song in t.Own.Library.Shown.ToList()) t.Own.Library.SetText(song.Id, song.Id == five.Id ? null : LrcLibClient.Source);
        (cut, asked) = (false, t.AskedForText);
        t.Text = _ =>
        {
            if (!cut) Avalonia.Threading.Dispatcher.UIThread.Invoke(() => t.Model.Private.Start(PrivateSession.Length.UntilOff));
            cut = true;
            return new Lyrics([new LyricLine(0, "Gefunden")], "LRCLIB");
        };
        t.Own.StartRun();
        if (!t.Until(() => cut)) return "Get Covers and Lyrics doesn't ask";
        t.Pump(0.3);
        if (t.Own.Run is null || t.Own.Library.Song(five.Id)!.Text is not null) return "Get Covers and Lyrics went on in a Private Session";
        t.Model.Private.Stop();
        if (!t.Until(() => t.Own.Run is null)) return "Get Covers and Lyrics doesn't end after a Private Session";
        if (t.AskedForText != asked + 2 || t.Own.Library.Song(five.Id)!.Text is null) return $"the song a Private Session interrupted has no lyrics ({t.AskedForText - asked} asked)";
        // It begins while LRCLIB is asked: the answer is shown, and nothing is written.
        t.Own.Links.Forget(one.Id);
        t.Own.Library.SetText(one.Id, null);
        t.Text = _ => { Avalonia.Threading.Dispatcher.UIThread.Invoke(() => t.Model.Private.Start(PrivateSession.Length.UntilOff)); return null; };
        Shown(one.Track);
        if (t.Own.Library.Song(one.Id) is not { Text: null, TextLooked: null }) return "what came in a Private Session was written down";
        t.Model.Private.Stop();
        // Off: the stand-in goes by the file.
        t.Own.SetLookUp(false);
        var another = OwnShare.StandIn(one.Track, new OwnMatch(songs[1], true, 0))!;
        // But the listener's other devices may have the file's.
        var devices = 0;
        var packs = lyrics.Packs;
        lyrics.Packs = new Songless.Devices.PackExchange(Path.Combine(t.Folder, "..", "Pakete"), () => { devices++; return null; }, _ => null);
        try
        {
            if (Shown(another) is { } off) return "Look Up Online is off, and the stand-in's lyrics came: " + off;
        }
        finally { lyrics.Packs = packs; }
        if (devices == 0) return "Look Up Online is off, and the other devices weren't asked for the file's lyrics";
        t.Own.SetLookUp(true);
        // Remove Match: only the file's own words, and it has none.
        t.Own.Links.Choose(two.Id, null);
        if (lyrics.Cached(stand) is not null || Shown(stand) is not null) return "after Remove Match the stand-in still has lyrics";
        return Shown(match) is null ? "the match by itself lost its lyrics" : null;
    }

    private static string? Lookup(Test t)
    {
        for (var i = 1; i <= 12; i++) Wav(t.Folder, $"{i}.wav", i, $"Testton {i}", "Testkünstler", i <= 10 ? "Testalbum" : $"Album {i}", i);
        t.Add();
        if (t.Own.Library.Shown.Select(s => s.Added).Distinct().Count() != 1) return "songs added together have different times";
        // Off: nobody is asked for anything, not even by playing.
        t.Own.SetLookUp(false);
        t.Own.StartRun();
        t.Model.Play([t.Song("Testton 1").Track], null, 0);
        var text = t.Model.Lyrics.LoadAsync(t.Song("Testton 1").Track);
        t.Pump(0.8);
        if (t.Asked + t.AskedForText != 0 || t.Own.Run is not null) return $"Look Up Online is off, and {t.Asked + t.AskedForText} requests went out";
        t.Own.SetLookUp(true);
        t.Model.Player.Pause();
        // The services are asked on other threads than the library lives on.
        var copies = t.Own.Library.Shown.ToDictionary(s => SongMatching.Query(s.Track), s => Copy(s));
        t.Answer = (service, query) => service == ProviderId.YouTubeMusic && copies.TryGetValue(query, out var song) ? [song] : [];
        t.Text = song => song.Title == "Testton 3" ? null : new Lyrics([new LyricLine(0, "Zeile")], "LRCLIB");
        t.Own.StartRun();
        if (t.Own.Run is null) return "Get Covers and Lyrics doesn't start";
        if (!t.Until(() => t.Own.Run is null)) return "Get Covers and Lyrics doesn't end";
        // One song an album is enough for its picture.
        if (t.Asked > 9 || t.AskedForText != 12) return $"{t.Asked} searches for 3 albums, {t.AskedForText} questions for 12 lyrics";
        if (!t.Said.Contains(L.F("%lld covers and %lld lyrics found", 3, 11))) return "it said: " + string.Join("|", t.Said);
        var (asked, asked2) = (t.Asked, t.AskedForText);
        t.Own.StartRun();
        t.Until(() => t.Own.Run is null);
        return t.Asked == asked && t.AskedForText == asked2 ? null : $"the second time {t.Asked - asked} searches and {t.AskedForText - asked2} for lyrics";
    }

    private static string? StandIn(Test t)
    {
        var path = Wav(t.Folder, "1.wav", 1, "Testton Eins", "Testkünstler", "Testalbum");
        Wav(t.Folder, "2.wav", 2, "Testton Zwei", "Testkünstler", "Testalbum");
        t.Add();
        var song = t.Song("Testton Eins");
        t.Own.Links.Choose(song.Id, t.Model.Providers.OfType<MockProvider>().First(p => p.Id == ProviderId.YouTubeMusic).SampleTracks(1)[0]);
        t.Model.Play([song.Track], null, 0);
        if (!t.Until(() => t.Model.Player.Current?.Id == song.Id)) return "a file that is here plays from " + t.Model.Player.Current?.Provider;
        // Another Main Service changes nothing for files.
        t.Model.Settings.MainService = ProviderId.SoundCloud.RawValue();
        t.Model.UseMainService();
        if (t.Model.Player.PlaysElsewhere!(song.Track)) return "the Main Service takes a file away";
        t.Model.Settings.MainService = "";
        t.Model.UseMainService();
        File.Delete(path);
        t.Check();
        t.Said.Clear();
        t.Model.Play([song.Track], null, 0);
        if (!t.Until(() => t.Model.Player.Current is { IsOwn: false } now && now.Extra.GetValueOrDefault("substituteFor") == song.Id)) return "without its file the match doesn't play: " + t.Model.Player.Current?.Id;
        if (t.Model.Player.Current!.Title != song.Title) return "the stand-in lost the listener's title";
        if (t.Asked != 0) return "the stand-in was searched for";
        if (!t.Said.Contains(L.F("The file isn't on this device. Playing from %@.", "YouTube Music"))) return "nothing said where it plays from: " + string.Join("|", t.Said);
        if (t.Model.CanLike(t.Model.Player.Current)) return "a file's stand-in has a heart";
        if (t.Model.Downloads.Download([t.Model.Player.Current, t.Song("Testton Zwei").Track]) != 0) return "a file of the listener's was put in the download line";
        // Without a connection only the file counts.
        t.Model.Downloads.ForceOffline(true);
        try
        {
            if (!t.Model.PlaysOffline(t.Song("Testton Zwei").Track) || t.Model.PlaysOffline(song.Track)) return "offline: what plays is wrong";
            // Its match is downloaded: it plays from there, known by the match and still the listener's song.
            var match = t.Own.MatchOf(song.Track)!;
            File.WriteAllBytes(Path.Combine(Directory.CreateDirectory(t.Model.Downloads.Store.Folder).FullName, "own-match.m4a"), [1]);
            // (As if it had been saved before the start: nothing downloads here.)
            var saved = typeof(DownloadCenter).GetField("_saved", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(t.Model.Downloads)!;
            ((IDictionary<string, DownloadedSong>)saved)[match.Id] = new DownloadedSong { Track = match, File = "own-match.m4a", Bytes = 1, Date = DateTimeOffset.UtcNow };
            if (!t.Until(() => t.Model.PlaysOffline(song.Track))) return "offline: a downloaded match doesn't play for its file";
            t.Model.Play([t.Song("Testton Zwei").Track], null, 0);
            t.Until(() => t.Model.Player.Current?.IsOwn == true);
            t.Model.Play([song.Track], null, 0);
            if (!t.Until(() => t.Model.Player.Current?.Extra.GetValueOrDefault("substituteFor") == song.Id)) return "offline: played " + t.Model.Player.Current?.Id;
            var now = t.Model.Player.Current!;
            if (!t.Model.Downloads.IsDownloaded(now) || DownloadStore.SongId(now) != match.Id || now.Title != song.Title) return "offline: the saved match isn't what plays";
            if (t.Asked != 0) return "offline: the match was searched for";
            t.Model.Downloads.Remove(match);
        }
        finally { t.Model.Downloads.ForceOffline(null); }
        return null;
    }

    /// <summary>The next song's file is gone: it will be skipped and the note says which and why, until the file is there again
    /// or it has a match.</summary>
    private static string? Skipped(Test t)
    {
        for (var i = 1; i <= 3; i++) Wav(t.Folder, $"{i}.wav", i, $"Testton {i}", "Testkünstler", "Testalbum");
        t.Add();
        var (gone, last, player) = (t.Song("Testton 2"), t.Song("Testton 3"), t.Model.Player);
        var (file, aside) = (Path.Combine(t.Folder, "2.wav"), Path.Combine(t.Folder, "2.weg"));
        var toasts = new List<Toast>();
        t.Model.ToastShown += toasts.Add;
        var autoplay = player.Autoplay;
        player.Autoplay = false;
        try
        {
            void Lose()
            {
                File.Move(file, aside);
                ReportingEngine.Broken[gone.Id] = ProviderException.Unplayable("File not found.");
                t.Check();
            }
            string? Next() => player.UpNext.FirstOrDefault(e => !player.IsPassedOver(e.Uid))?.Track.Id;
            Lose();
            toasts.Clear();
            t.Model.Play([t.Song("Testton 1").Track, gone.Track, last.Track], null, 0);
            if (!t.Until(() => player.UpNext.Count == 2 && Next() == last.Id)) return $"{Next()} is next, not the song after the file that is gone";
            // (These files are over after a moment.)
            player.Pause();
            t.Pump(0.6);
            var text = L.F("Skipped %@: %@", gone.Title, L.T("File not found."));
            if (toasts.Count(n => n.Text == text) != 1) return "it said " + string.Join(" | ", toasts.Select(n => n.Text));
            if (toasts.First(n => n.Text == text).Action != L.T("Change Match…")) return "the note has no way to a match";
            toasts.Clear();
            File.Move(aside, file);
            ReportingEngine.Broken.Clear();
            t.Check();
            if (!t.Until(() => Next() == gone.Id)) return "its file is there again, and it is still skipped";
            Lose();
            player.SourcesChanged();
            if (!t.Until(() => Next() == last.Id)) return "it isn't skipped once more";
            t.Own.Links.Choose(gone.Id, t.Model.Providers.OfType<MockProvider>().First(p => p.Id == ProviderId.YouTubeMusic).SampleTracks(1)[0]);
            if (!t.Until(() => player.UpNext[0].Track is { IsOwn: false } copy && SongKey.Of(copy) == gone.Id && !player.IsPassedOver(player.UpNext[0].Uid))) return "it has a match, and is still skipped";
            // The match is taken away: the entry doesn't keep it.
            t.Own.Links.Choose(gone.Id, null);
            return t.Until(() => player.UpNext[0].Track.Id == gone.Id) ? null : "Remove Match left the match in the queue";
        }
        finally
        {
            t.Model.ToastShown -= toasts.Add;
            ReportingEngine.Broken.Clear();
            player.Autoplay = autoplay;
        }
    }

    /// <summary>What other devices, menus and shared lists get of a file.</summary>
    private static string? Elsewhere(Test t)
    {
        Wav(t.Folder, "1.wav", 1, "Testton Eins", "Testkünstler", "Testalbum");
        Wav(t.Folder, "2.wav", 2, "Testton Zwei", "Testkünstler", "Testalbum");
        t.Add();
        var (with, without) = (t.Song("Testton Eins"), t.Song("Testton Zwei"));
        t.Own.Links.Choose(with.Id, Copy(with, id: "dQtestmatch"));
        string[] Lines(OwnSong song) => [.. Menus.For(MediaItem.Of(t.Own.Now(song.Track))).Select(l => l.Text ?? "")];
        var (mine, bare) = (Lines(with), Lines(without));
        foreach (var never in new[] { "Download", "Like", "Other Versions" }) if (mine.Contains(L.T(never)) || bare.Contains(L.T(never))) return $"the menu has {never}";
        foreach (var match in new[] { "Copy Link", "Share…", "Links for All Services…", "Remove Match", "Start Radio" })
            if (!mine.Contains(L.T(match)) || bare.Contains(L.T(match))) return $"{match}: with a match {mine.Contains(L.T(match))}, without {bare.Contains(L.T(match))}";
        foreach (var always in new[] { "Play Next", "Add to Playlist", "Go to Album", "Go to Artist", "Change Match…", "Remove from Songless", "Share as Picture…" }) if (!bare.Contains(L.T(always))) return $"the menu lacks {always}";
        var mix = new Mix { Id = Guid.NewGuid(), Title = "Testliste", Tracks = [t.Own.Now(with.Track), without.Track], Created = DateTimeOffset.UtcNow, Updated = DateTimeOffset.UtcNow };
        var files = Songless.Mobile.Lists.PlaylistTransfer.Write(Path.GetDirectoryName(t.Folder)!, mix, new FlowSettings(), DateTimeOffset.UtcNow, t.Own.MatchOf);
        foreach (var file in files.Values)
        {
            var text = File.ReadAllText(file);
            if (text.Contains("Geheim") || text.Contains("local:") || text.Contains("songless-own")) return Path.GetExtension(file) + " has something of the phone in it";
        }
        if (!File.ReadAllText(files[Songless.Mobile.Lists.PlaylistTransfer.Kind.M3U8]).Contains("dQtestmatch")) return "the list has no link of the match";
        // Another device's song: its own cover address is made here, and what is missing says so.
        var came = HubTracks.FromHub(HubTracks.ToHub(t.Own.Now(with.Track)))!;
        if (came.Id != with.Id || !OwnCover.IsOwn(came.Artwork?.Url(300))) return "a file's song doesn't come back from the hub as itself";
        if (t.Model.Hub.Unavailable(without.Track) is not null) return "a file that is here can't play for another device";
        var far = without.Track with { ProviderID = new string('0', 40) };
        return t.Model.Hub.Unavailable(far) is null ? "a file that isn't here plays for another device" : null;
    }

    private static string? Search(Test t)
    {
        for (var i = 1; i <= 5; i++) Wav(t.Folder, $"{i}.wav", i, $"Testton {i}", "Testkünstler", "Testalbum", i);
        t.Add();
        var page = new SearchPage();
        t.Model.Open(page);
        t.Pump(0.6);
        page.Submit("Testton");
        t.Pump(0.02);
        string[] Words() => [.. page.GetVisualDescendants().OfType<TextBlock>().Where(b => b.IsEffectivelyVisible).Select(b => b.Text ?? "")];
        if (Words().Count(w => w.StartsWith("Testton ", StringComparison.Ordinal)) != 3) return $"not three rows at once: {string.Join("|", Words())}";
        t.Pump(2);
        if (!Words().Contains(L.T("Your Files")) || !Words().Contains(L.T("See All"))) return "Your Files isn't above the results";
        page.Submit("Testton", SearchScope.Albums);
        t.Pump(1);
        if (Words().Contains(L.T("Your Files"))) return "Your Files stands above albums";
        // The same recording from a service isn't listed twice.
        var song = t.Song("Testton 1");
        var joined = OwnSearch.Join([new OwnHit(song, true)], [Copy(song)]);
        if (joined.Services.Count != 0 || joined.Own.Count != 1) return "the same recording is there twice";
        var mine = t.Model.YourSongsAsync("Testton 3");
        t.Until(() => mine.IsCompleted);
        return mine.Result.Tracks.Any(s => s.IsOwn && s.Title == "Testton 3") ? null : "Your Music doesn't find a file";
    }

    /// <summary>"Add to Playlist" for the songs just added takes them in the order the page lists them, not as the reading went.</summary>
    private static string? Order(Test t)
    {
        // The last file by name is the first song: the order of the folder isn't the album's.
        for (var i = 1; i <= 9; i++) Wav(t.Folder, $"{10 - i}.wav", i, $"Testton {i}", "Testkünstler", "Testalbum", i);
        if (t.Add() is not { Added.Count: 9 } result) return "not all songs came in";
        var titles = string.Join(" ", t.Own.TracksOf(result.Added).Select(s => s.Title[^1..]));
        return titles == "1 2 3 4 5 6 7 8 9" ? null : "a playlist gets the album as " + titles;
    }

    private static string[] Read(Test t) => [.. ((Control)t.Shell.Stack.Top).GetVisualDescendants().OfType<TextBlock>().Where(b => b.IsEffectivelyVisible).Select(b => b.Text ?? "")];

    /// <summary>Access was refused and then turned on in the system's settings, where the page itself sends the listener.</summary>
    private static string? AccessGiven(Test t)
    {
        var off = L.T("Access to music is off. Turn it on in the system settings, or add a folder.");
        (ShotPlatform.MusicList, ShotPlatform.MayReadMusic) = (t.Folder, false);
        try
        {
            t.Model.Open(new OwnFilesPage());
            t.Pump(0.6);
            var asking = t.Own.AddMusicListAsync();
            t.Until(() => asking.IsCompleted);
            // (What the page does itself after a no.)
            t.Shell.Stack.Pop();
            t.Pump(0.6);
            t.Model.Open(new OwnFilesPage());
            t.Pump(0.6);
            if (!Read(t).Contains(off)) return "a no isn't shown";
            ShotPlatform.MayReadMusic = true;
            t.Model.CameBack();
            t.Pump(0.6);
            return Read(t).Contains(off) ? "access is on, and the page still says it is off" : null;
        }
        finally { (ShotPlatform.MusicList, ShotPlatform.MayReadMusic, t.Model.Settings.OwnMusicRefused) = (null, false, false); }
    }

    /// <summary>Android took the access back (it does so by itself after months), and the listener gives it again.</summary>
    private static string? AccessBack(Test t)
    {
        Wav(t.Folder, "1.wav", 1, "Testton 1", "Testkünstler");
        (ShotPlatform.MusicList, ShotPlatform.MayReadMusic) = (t.Folder, true);
        try
        {
            var adding = t.Own.AddMusicListAsync();
            t.Until(() => adding.IsCompleted);
            if (t.Own.Library.Shown.Count() != 1) return "the music list isn't in";
            ShotPlatform.MayReadMusic = false;
            t.Check();
            t.Model.Open(new OwnFilesPage());
            t.Pump(0.8);
            var said = Read(t);
            var tells = said.Contains(L.T("Access to music is off. Turn it on in the system settings, or add a folder.")) && said.Contains(L.T("Open System Settings"));
            ShotPlatform.MayReadMusic = true;
            t.Model.CameBack();
            t.Pump(1);
            var isHere = t.Own.IsHere(t.Song("Testton 1"));
            return tells && isHere ? null : (tells ? "" : "without access the page only says: " + string.Join(" / ", said.Where(w => w == L.T("File not found.") || w == L.T("This folder can't be reached right now."))) + "; ")
                + (isHere ? "" : "access is back, the song still counts as gone");
        }
        finally { (ShotPlatform.MusicList, ShotPlatform.MayReadMusic) = (null, false); }
    }

    /// <summary>A sampler whose files name no album artist is one album, as on Windows (OwnShelves).</summary>
    private static string? Sampler(Test t)
    {
        for (var i = 1; i <= 5; i++) Wav(t.Folder, $"{i}.wav", i, $"Testton {i}", $"Testkünstler {i}", "Testsampler", i);
        t.Add();
        var (here, windows) = (OwnGroups.Albums(t.Own.Library.Shown).Count, OwnShelves.Albums(t.Own.Library.Shown, L.Culture).Count);
        return here == windows ? null : $"one sampler is {here} albums here and {windows} on Windows";
    }

    /// <summary>An album called like its artist: what plays from the one doesn't play from the other, nor from all songs. A
    /// sampler opened from one of its artists is the sampler.</summary>
    private static string? Marks(Test t)
    {
        for (var i = 1; i <= 2; i++) Wav(t.Folder, $"{i}.wav", i, $"Testton {i}", "Testkünstler", "Testkünstler", i, 30);
        for (var i = 3; i <= 5; i++) Wav(Path.Combine(t.Folder, "Sampler"), $"{i}.wav", i, $"Testton {i}", $"Testkünstler {i}", "Testsampler", i);
        t.Add();
        var song = t.Song("Testton 1");
        var (album, artist) = (OwnGroups.AlbumOf(song, t.Own.Library.Shown)!, OwnGroups.ArtistOf(song)!);
        if (album.Title != artist.Title) return "album and artist aren't called the same";
        string? On(Songless.Mobile.App.Page page, string when, Track? marked)
        {
            t.Model.Open(page);
            t.Pump(1.2);
            var wrong = MarkChecks.Wrong(when, t.Shell.Stack.Top, marked);
            t.Shell.Stack.Pop();
            t.Pump(0.6);
            return wrong;
        }
        t.Model.Play(album);
        t.Pump(0.8);
        if (t.Model.Player.Current?.Id != song.Id) return $"the album doesn't play: {t.Model.Player.State}";
        if ((On(new OwnGroupPage(album), "the album plays, on its page", song.Track) ?? On(new OwnGroupPage(artist), "the album plays, on the artist's page", null)
            ?? On(new OwnFilesPage(), "the album plays, among all songs", null)) is { } wrong) return wrong;
        t.Model.Play(artist);
        t.Pump(0.8);
        if ((On(new OwnGroupPage(artist), "the artist plays, on its page", t.Model.Player.Current) ?? On(new OwnGroupPage(album), "the artist plays, on the album's page", null)) is { } other) return other;
        var four = t.Song("Testton 4");
        var through = MediaItem.Of(OwnGroups.Albums(OwnGroups.Of(OwnGroups.ArtistOf(four)!, t.Own.Library.Shown))[0]);
        return OwnGroups.ContextOf(through, t.Own.Library.Shown) == OwnGroups.ContextOf(OwnGroups.AlbumOf(four, t.Own.Library.Shown)!, t.Own.Library.Shown) ? null : "a sampler opened from its artist is another one";
    }

    private static string? Many(Test t)
    {
        const int Count = 10_000;
        Parallel.For(0, Count, new ParallelOptions { MaxDegreeOfParallelism = 2 }, n => Wav(Path.Combine(t.Folder, $"Testalbum {n / 10}"), $"{n % 10 + 1:00} Testton {n}.wav", n + 1, $"Testton {n}", $"Testkünstler {n / 10 % 40}", $"Testalbum {n / 10}", n % 10 + 1, 0.05));
        t.Model.Open(new OwnFilesPage());
        t.Pump(1);
        var page = (OwnFilesPage)t.Shell.Stack.Top;
        var clock = Stopwatch.StartNew();
        var adding = t.Own.AddAsync([Platform.FolderAt(t.Folder)]);
        var (longest, first, steps, slow) = (0.0, 0.0, 0, 0);
        // How long a tap would wait: it is behind what is being done and before what waits. A step of this loop says something else, with
        // fast readers all ten thousand songs come in during one.
        var asked = -1.0;
        while (!adding.IsCompleted)
        {
            if (asked < 0)
            {
                asked = clock.Elapsed.TotalMilliseconds;
                Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                {
                    var took = clock.Elapsed.TotalMilliseconds - asked;
                    (longest, steps, asked) = (Math.Max(longest, took), steps + 1, -1);
                    if (took > 100) slow++;
                }, Avalonia.Threading.DispatcherPriority.Input);
            }
            t.Pump(0.001);
            if (first == 0 && t.Own.Library.All.Count > 0) first = clock.Elapsed.TotalSeconds;
        }
        var all = clock.Elapsed.TotalSeconds;
        if (adding.Result is not { } result || result.Added.Count != Count) return $"{adding.Result?.Added.Count} of {Count} songs";
        t.Pump(1.5);
        double Time(Action act) { var from = Stopwatch.StartNew(); act(); return from.Elapsed.TotalMilliseconds; }
        t.Own.Library.Search("warm");
        // The middle one: another program may get in the way of any single one.
        var search = Enumerable.Range(0, 9).Select(i => Time(() => t.Own.Library.Search($"testton {i * 1111}"))).Order().ElementAt(4);
        var letter = Time(() => t.Own.Library.Search("t"));
        var scroll = 0.0;
        for (var y = 0; y < 40; y++) scroll = Math.Max(scroll, Time(() => { page.ScrollBy(3000); t.Pump(0.001); }));
        var open = Time(() => { t.Model.Open(new OwnFilesPage()); t.Pump(0.001); });
        clock.Restart();
        t.Check();
        var check = clock.Elapsed.TotalSeconds;
        Console.WriteLine($"  own-many: {Count} files in {all:F1} s, first song after {first:F2} s, a tap waits {longest:F0} ms at most ({slow} of {steps} over 100 ms), search {search:F1} ms, one letter {letter:F1} ms, longest scroll step {scroll:F0} ms, page opens in {open:F0} ms, second check {check:F1} s");
        if (search > 50) return $"a search takes {search:F0} ms";
        if (t.Asked + t.AskedForText != 0) return "adding asked somebody";
        return longest > 700 ? $"a tap waits {longest:F0} ms" : null;
    }
}
