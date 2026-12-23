using OpenMusic.Core.Library;
using OpenMusic.Core.Support;

namespace OpenMusic.Core.Tests;

/// <summary>The Windows shell features' logic: playlist files (M3U8/CSV), hotkeys, jump list commands, downloads.</summary>
public class PlaylistFilesTests
{
    private static readonly PlaylistFileEntry[] Entries =
    [
        new() { Title = "Song, With \"Quotes\"", Artist = "A, B", Album = "Album", Duration = 187, Service = "YouTube Music", Link = "https://music.youtube.com/watch?v=abc" },
        new() { Title = "Second", Artist = "C", Album = "", Duration = 3723, Service = "Spotify", Link = "https://open.spotify.com/track/xyz" },
        new() { Title = "No Link", Artist = "", Duration = null, Service = "SoundCloud", Link = "" },
    ];

    [Fact]
    public void CsvRoundTrips()
    {
        var csv = PlaylistFiles.WriteCsv(Entries);
        Assert.StartsWith("Title,Artist,Album,Duration,Service,Link\r\n", csv);
        Assert.Contains("\"Song, With \"\"Quotes\"\"\",\"A, B\",Album,3:07,YouTube Music,https://music.youtube.com/watch?v=abc", csv);
        Assert.Contains("1:02:03", csv);
        var back = PlaylistFiles.Read(csv, "list.csv");
        Assert.Equal(Entries, back);
    }

    [Fact]
    public void M3U8RoundTripsTitleArtistLengthAndLink()
    {
        var m3u = PlaylistFiles.WriteM3U8("My List", Entries);
        Assert.StartsWith("#EXTM3U\n#PLAYLIST:My List\n#EXTINF:187,A, B - Song, With \"Quotes\"\n#EXTALB:Album\nhttps://music.youtube.com/watch?v=abc\n", m3u);
        var back = PlaylistFiles.Read(m3u, "list.m3u8");
        Assert.Equal(3, back.Count);
        Assert.Equal(("A, B", "Song, With \"Quotes\"", 187.0, "Album", "https://music.youtube.com/watch?v=abc"),
            (back[0].Artist, back[0].Title, back[0].Duration!.Value, back[0].Album, back[0].Link));
        Assert.Equal(("C", "Second", 3723.0), (back[1].Artist, back[1].Title, back[1].Duration!.Value));
        Assert.Equal(("", "No Link", null, ""), (back[2].Artist, back[2].Title, back[2].Duration, back[2].Link));
        Assert.Equal(ProviderId.YouTubeMusic, back[0].LinkedService);
        Assert.Equal(ProviderId.Spotify, back[1].LinkedService);
    }

    [Fact]
    public void ReadsLocalPlayersM3U()
    {
        var text = "#EXTM3U\r\n#EXTINF:200,Daft Punk - One More Time\r\nC:\\Music\\01 One More Time.mp3\r\nD:/Music/03 Aerodynamic.flac\r\n";
        var list = PlaylistFiles.Read(text);
        Assert.Equal(2, list.Count);
        Assert.Equal(("Daft Punk", "One More Time", 200.0, ""), (list[0].Artist, list[0].Title, list[0].Duration!.Value, list[0].Link));
        Assert.Equal(("", "Aerodynamic"), (list[1].Artist, list[1].Title));
    }

    [Fact]
    public void ReadsExportifyCsv()
    {
        var text = "\uFEFF\"Track URI\",\"Track Name\",\"Artist Name(s)\",\"Album Name\",\"Duration (ms)\"\n"
            + "\"spotify:track:1\",\"Levitating\",\"Dua Lipa,DaBaby\",\"Future Nostalgia\",\"203064\"\n";
        var list = PlaylistFiles.Read(text, "export.csv");
        var e = Assert.Single(list);
        Assert.Equal(("Levitating", "Dua Lipa,DaBaby", "Future Nostalgia"), (e.Title, e.Artist, e.Album));
        Assert.Equal(203.064, e.Duration!.Value, 3);
        Assert.Equal("Dua Lipa,DaBaby Levitating", e.Query);
    }

    [Fact]
    public void ReadsHeaderlessAndSemicolonCsv()
    {
        var plain = PlaylistFiles.ReadCsv("Title One,Artist One\nTitle Two,Artist Two\n");
        Assert.Equal(["Title One", "Title Two"], plain.Select(e => e.Title));
        var semi = PlaylistFiles.ReadCsv("Titel;Interpret;Dauer\nLied;Band;4:05\n");
        var e = Assert.Single(semi);
        Assert.Equal(("Lied", "Band", 245.0), (e.Title, e.Artist, e.Duration!.Value));
    }

    [Fact]
    public void CsvFieldsMayHoldLineBreaks()
    {
        var rows = PlaylistFiles.ParseCsvRows("a,\"b\nc\",d\r\ne,f,g");
        Assert.Equal(2, rows.Count);
        Assert.Equal(["a", "b\nc", "d"], rows[0]);
        Assert.Equal(["e", "f", "g"], rows[1]);
    }

    [Theory]
    [InlineData("3:07", 187.0)]
    [InlineData("1:02:03", 3723.0)]
    [InlineData("187", 187.0)]
    [InlineData("", null)]
    [InlineData("x", null)]
    public void ParsesDurations(string text, double? seconds) => Assert.Equal(seconds, PlaylistFiles.ParseDuration(text));

    [Fact]
    public void EntryFromTrackHasLinkAndService()
    {
        var track = new Track { ProviderID = "vid1", Provider = ProviderId.YouTubeMusic, Title = "T", Artists = [new ArtistRef(null, "A"), new ArtistRef(null, "B")], Album = new AlbumRef(null, "Al"), Duration = 61 };
        var e = PlaylistFileEntry.Of(track);
        Assert.Equal(("T", "A, B", "Al", 61.0, "YouTube Music", "https://music.youtube.com/watch?v=vid1"), (e.Title, e.Artist, e.Album, e.Duration!.Value, e.Service, e.Link));
    }

    [Fact]
    public void SafeFileNames() => Assert.Equal("AC DC Best Of", PlaylistFiles.SafeFileName("AC/DC: Best Of?"));

    [Fact]
    public void NameComesFromPlaylistLineElseFileName()
    {
        Assert.Equal("Road Trip", PlaylistFiles.NameIn("#EXTM3U\n#PLAYLIST:Road Trip\nhttps://x\n", "other.m3u8"));
        Assert.Equal("My List", PlaylistFiles.NameIn("Title,Artist\nA,B\n", @"C:\Music\My List.csv"));
        Assert.Equal("Imported Playlist", PlaylistFiles.NameIn("", null));
    }

    [Fact]
    public void TargetSplitsArtistsForMatching()
    {
        var t = new PlaylistFileEntry { Title = "Song", Artist = "A, B & C", Album = "LP", Duration = 200 }.Target(ProviderId.SoundCloud);
        Assert.Equal(ProviderId.SoundCloud, t.Provider);
        Assert.Equal(["A", "B", "C"], t.Artists.Select(a => a.Name));
        Assert.Equal("LP", t.Album?.Title);
        Assert.Equal(200, t.Duration);
    }
}

public class HotkeyTests
{
    [Theory]
    [InlineData("Ctrl+Alt+Space", HotkeyModifiers.Control | HotkeyModifiers.Alt, 0x20u)]
    [InlineData("ctrl + shift + f5", HotkeyModifiers.Control | HotkeyModifiers.Shift, 0x74u)]
    [InlineData("Win+Alt+P", HotkeyModifiers.Windows | HotkeyModifiers.Alt, 0x50u)]
    [InlineData("Strg+Alt+Right", HotkeyModifiers.Control | HotkeyModifiers.Alt, 0x27u)]
    [InlineData("Ctrl++", HotkeyModifiers.Control, 0xBBu)]
    [InlineData("Alt+7", HotkeyModifiers.Alt, 0x37u)]
    public void Parses(string text, HotkeyModifiers mods, uint key)
    {
        Assert.True(HotkeyGesture.TryParse(text, out var g));
        Assert.Equal(new HotkeyGesture(mods, key), g);
    }

    [Theory]
    [InlineData("")]
    [InlineData("Ctrl+Alt")]
    [InlineData("Ctrl+A+B")]
    [InlineData("Ctrl+Nope")]
    public void RefusesNonsense(string text) => Assert.False(HotkeyGesture.TryParse(text, out _));

    [Fact]
    public void FormatsRoundTrip()
    {
        foreach (var action in HotkeyGesture.Actions)
        {
            var g = HotkeyGesture.Default(action);
            if (action >= HotkeyAction.WhatsPlaying)
            {
                // The later ones have no keys until the listener picks some.
                Assert.True(g.IsEmpty);
                continue;
            }
            Assert.True(g.IsValid);
            Assert.Equal(g, HotkeyGesture.Parse(g.ToString()));
        }
        Assert.Equal("Ctrl+Alt+Space", HotkeyGesture.Default(HotkeyAction.PlayPause).ToString());
        Assert.Equal("Ctrl+Alt+Left", HotkeyGesture.Default(HotkeyAction.Previous).ToString());
        Assert.Equal("Ctrl+Shift+F12", new HotkeyGesture(HotkeyModifiers.Shift | HotkeyModifiers.Control, 0x7B).ToString());
    }

    [Fact]
    public void BareKeysAreNotGlobal()
    {
        Assert.False(new HotkeyGesture(HotkeyModifiers.None, 0x41).IsValid);
        Assert.True(new HotkeyGesture(HotkeyModifiers.None, 0x7C).IsValid); // F13
        Assert.False(new HotkeyGesture(HotkeyModifiers.Control, 0x11).IsValid); // Ctrl as the key
    }

    [Fact]
    public void ResolveUsesDefaultsSavedTextAndClearedEntries()
    {
        var saved = new Dictionary<string, string> { ["next"] = "Ctrl+Shift+N", ["like"] = "", ["volumeUp"] = "Ctrl+Shift+N" };
        var map = HotkeyGesture.Resolve(saved);
        Assert.Equal(HotkeyGesture.Default(HotkeyAction.PlayPause), map[HotkeyAction.PlayPause]);
        Assert.Equal("Ctrl+Shift+N", map[HotkeyAction.Next].ToString());
        Assert.False(map.ContainsKey(HotkeyAction.Like)); // cleared
        Assert.False(map.ContainsKey(HotkeyAction.VolumeUp)); // same keys as Next
        Assert.Equal(4, map.Count);
        Assert.Equal("playPause", HotkeyGesture.SettingName(HotkeyAction.PlayPause));
    }
}

public class JumpCommandTests
{
    [Fact]
    public void RoundTripsThroughArguments()
    {
        var mix = Guid.Parse("6A1F3C2E-0B7D-4E59-9C4A-1D2E3F405162");
        foreach (var command in new JumpCommand[] { new(JumpCommandKind.PlayPause), new(JumpCommandKind.Next), new(JumpCommandKind.Previous), new(JumpCommandKind.Search), new(JumpCommandKind.YourMix), new(JumpCommandKind.OpenMix, mix) })
        {
            Assert.Equal(command, JumpCommand.FindIn(command.Arguments));
            Assert.Equal(command, JumpCommand.Find(["Songless.exe", .. JumpCommand.SplitCommandLine(command.Arguments)]));
        }
        Assert.Equal("--jump mix:6A1F3C2E-0B7D-4E59-9C4A-1D2E3F405162", new JumpCommand(JumpCommandKind.OpenMix, mix).Arguments);
    }

    [Fact]
    public void ReadsARedirectedCommandLine()
    {
        Assert.Equal(new JumpCommand(JumpCommandKind.Next), JumpCommand.FindIn("\"C:\\Program Files\\Songless\\Songless.exe\" --jump next"));
        Assert.Null(JumpCommand.FindIn("\"C:\\Songless.exe\" songless://pair?x=1"));
        Assert.Null(JumpCommand.FindIn("--jump"));
        Assert.Null(JumpCommand.FindIn("--jump mix:not-a-guid"));
        Assert.Equal(["a b", "c"], JumpCommand.SplitCommandLine("\"a b\"  c"));
    }
}

// A bot check here starts YouTubeBotCheck's pause: not while its own tests run.
[Collection("YouTubeBotCheck")]
public class DownloadTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "songless-dl-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        YouTubeBotCheck.Reset();
        if (Directory.Exists(_folder)) Directory.Delete(_folder, true);
    }

    private static Track Song(string id, ProviderId provider = ProviderId.YouTubeMusic) =>
        new() { ProviderID = id, Provider = provider, Title = "Song " + id, Artists = [new ArtistRef(null, "A")], Duration = 100 };

    private DownloadedSong Save(DownloadStore store, Track track, Track? source = null, int bytes = 10, int minutesAgo = 0)
    {
        var file = DownloadStore.FileName(track.Id, "m4a");
        Directory.CreateDirectory(_folder);
        File.WriteAllBytes(Path.Combine(_folder, file), new byte[bytes]);
        var song = new DownloadedSong { Track = track, Source = source, File = file, Bytes = bytes, Date = DateTimeOffset.UtcNow.AddMinutes(-minutesAgo), Duration = 100 };
        store.Save(song);
        return song;
    }

    [Fact]
    public void SavesFindsAndReloads()
    {
        var store = new DownloadStore(_folder);
        var changes = 0;
        store.Changed += () => changes++;
        var a = Save(store, Song("a"), minutesAgo: 5);
        Save(store, Song("b"), bytes: 30);
        Assert.Equal(2, changes);
        Assert.Equal(40, store.TotalBytes);
        Assert.Equal(["youtubeMusic:b", "youtubeMusic:a"], store.All.Select(s => s.Id));
        Assert.True(store.IsDownloaded(Song("a")));
        Assert.Equal(store.PathOf(a), store.PlayableFile(Song("a")));
        Assert.Equal("youtubeMusic_a.m4a", a.File);

        var again = new DownloadStore(_folder);
        Assert.Null(again.LoadError);
        Assert.Equal(2, again.Count);
        Assert.Equal(store.All.Select(s => (s.Id, s.File, s.Bytes)), again.All.Select(s => (s.Id, s.File, s.Bytes)));
    }

    /// <summary>What was measured goes to the file that was measured, quietly, and never over what the service said.</summary>
    [Fact]
    public void TheMeasuredLoudnessIsKept()
    {
        var store = new DownloadStore(_folder);
        var (a, b, gone) = (Save(store, Song("a")), Save(store, Song("b"), minutesAgo: 5), Save(store, Song("c")));
        store.Remove(gone.Id);
        store.Save(b with { LoudnessDb = 1.5 });
        var changes = 0;
        store.Changed += () => changes++;
        store.SetLoudness([(a, -3.25), (b, 9), (gone, 2)]);
        Assert.Equal((0, 2), (changes, store.Count));
        var again = new DownloadStore(_folder);
        Assert.Equal((-3.25, 1.5), (again.Get(a.Id)!.LoudnessDb, again.Get(b.Id)!.LoudnessDb));
        // Downloaded again meanwhile: another file.
        store.Save(a with { Date = a.Date.AddMinutes(1) });
        store.SetLoudness([(a, 4)]);
        Assert.Null(store.Get(a.Id)!.LoudnessDb);
    }

    [Fact]
    public void RemoveDeletesTheFile()
    {
        var store = new DownloadStore(_folder);
        var a = Save(store, Song("a"));
        Assert.True(store.Remove(a.Id));
        Assert.False(File.Exists(store.PathOf(a)));
        Assert.False(store.Remove(a.Id));
        Save(store, Song("b"));
        Save(store, Song("c"));
        store.RemoveAll();
        Assert.Equal(0, store.Count);
        Assert.Empty(Directory.GetFiles(_folder, "*.m4a"));
    }

    /// <summary>Hundreds of songs from another device within a minute: the index is written for many of them together, and
    /// it is whole once it is flushed.</summary>
    [Fact]
    public void ManySongsAreWrittenTogether()
    {
        var store = new DownloadStore(_folder, gathers: TimeSpan.FromMinutes(5));
        var index = Path.Combine(_folder, DownloadStore.IndexFileName);
        var changes = 0;
        store.Changed += () => changes++;
        for (var i = 0; i < 300; i++) Save(store, Song($"s{i}"), minutesAgo: i);
        Assert.Equal((300, 300), (changes, store.Count));
        Assert.False(File.Exists(index));
        store.Flush();
        Assert.Equal(300, new DownloadStore(_folder).Count);
        // What went is gone after the next one too, and without a change nothing is written.
        store.Remove("youtubeMusic:s7");
        store.Flush();
        Assert.False(new DownloadStore(_folder).IsDownloaded(Song("s7")));
        File.Delete(index);
        store.Flush();
        Assert.False(File.Exists(index));
    }

    [Fact]
    public async Task GatheredSongsAreWrittenByThemselves()
    {
        var store = new DownloadStore(_folder, gathers: TimeSpan.FromMilliseconds(20));
        Save(store, Song("a"));
        Save(store, Song("b"));
        for (var i = 0; i < 250 && new DownloadStore(_folder).Count < 2; i++) await Task.Delay(20);
        Assert.Equal(2, new DownloadStore(_folder).Count);
        // And again for what comes later.
        Save(store, Song("c"));
        for (var i = 0; i < 250 && new DownloadStore(_folder).Count < 3; i++) await Task.Delay(20);
        Assert.Equal(3, new DownloadStore(_folder).Count);
    }

    /// <summary>The disk refuses: the songs aren't forgotten, the next try writes them.</summary>
    [Fact]
    public void WhatCouldNotBeWrittenIsWrittenLater()
    {
        var store = new DownloadStore(_folder, gathers: TimeSpan.FromMinutes(5));
        Save(store, Song("a"));
        var blocker = Path.Combine(_folder, DownloadStore.IndexFileName + ".tmp");
        Directory.CreateDirectory(blocker);
        Assert.ThrowsAny<Exception>(store.Flush);
        Directory.Delete(blocker);
        store.Flush();
        Assert.Equal(1, new DownloadStore(_folder).Count);
    }

    [Fact]
    public void TheQueuedSongsAreTheRunningAndTheWaitingOnes()
    {
        var queue = new DownloadQueue();
        queue.Enqueue([Song("a"), Song("b"), Song("c")]);
        var running = queue.TakeNext()!;
        Assert.Equal(["youtubeMusic:a", "youtubeMusic:b", "youtubeMusic:c"], queue.QueuedIds.Order());
        Assert.All(queue.QueuedIds, id => Assert.True(queue.IsQueued(id)));
        queue.Complete(running.Id);
        Assert.Equal(["youtubeMusic:b", "youtubeMusic:c"], queue.QueuedIds.Order());
    }

    [Fact]
    public void AMissingFileIsNotADownload()
    {
        var store = new DownloadStore(_folder);
        var a = Save(store, Song("a"));
        File.Delete(store.PathOf(a));
        Assert.Null(store.PlayableFile(Song("a")));
        Assert.Equal(0, new DownloadStore(_folder).Count); // dropped from the index at the next start
    }

    [Fact]
    public void ASpotifySongPlaysItsYouTubeCopy()
    {
        var store = new DownloadStore(_folder);
        var spotify = Song("sp1", ProviderId.Spotify) with { Title = "Original Title" };
        var copy = Song("yt1") with { Title = "Copy Title (Official Audio)" };
        var song = Save(store, spotify, copy);
        var playable = song.PlayableTrack;
        Assert.Equal(ProviderId.YouTubeMusic, playable.Provider);
        Assert.Equal("Original Title", playable.Title);
        Assert.Equal("spotify:sp1", playable.Extra["substituteFor"]);
        Assert.Equal("1", playable.Extra["downloaded"]);
        // The stand-in is recognised as the downloaded Spotify song.
        Assert.Equal("spotify:sp1", DownloadStore.SongId(playable));
        Assert.Equal(store.PathOf(song), store.PlayableFile(playable));
        var reloaded = new DownloadStore(_folder).Get("spotify:sp1");
        Assert.Equal("youtubeMusic:yt1", reloaded!.Source!.Id);
    }

    [Fact]
    public void QueueRunsTwoAtATimeAndSkipsDuplicates()
    {
        var queue = new DownloadQueue();
        Assert.Equal(3, queue.Enqueue([Song("a"), Song("b"), Song("c"), Song("a")]));
        Assert.Equal(0, queue.Enqueue([Song("d")], skip: _ => true));
        Assert.Equal("youtubeMusic:a", queue.TakeNext()!.Id);
        Assert.Equal("youtubeMusic:b", queue.TakeNext()!.Id);
        Assert.Null(queue.TakeNext());
        queue.Complete("youtubeMusic:a");
        Assert.Equal("youtubeMusic:c", queue.TakeNext()!.Id);
        Assert.True(queue.IsQueued("youtubeMusic:b"));
        Assert.True(queue.Cancel("youtubeMusic:b"));
        Assert.False(queue.IsQueued("youtubeMusic:b"));
    }

    /// <summary>Only a song asked for on its own, into an empty queue, gets its Canvas with the download: not the last
    /// song of a batch, nor a song added while others wait or run.</summary>
    [Fact]
    public void OnlyASongDownloadedOnItsOwnIsSingle()
    {
        var queue = new DownloadQueue();
        queue.Enqueue([Song("a")]);
        Assert.True(queue.Waiting[0].Single);
        var a = queue.TakeNext()!;
        Assert.True(a.Single);
        queue.Enqueue([Song("b")]); // "a" still runs
        Assert.False(queue.Waiting[0].Single);
        queue.Complete(a.Id);
        queue.TakeNext();
        queue.Complete("youtubeMusic:b");

        queue.Enqueue([Song("c"), Song("d")]);
        Assert.All(queue.Waiting, j => Assert.False(j.Single));
        queue.TakeNext();
        queue.Complete("youtubeMusic:c");
        Assert.False(queue.TakeNext()!.Single); // the batch's last song

        // A bot check puts it back in line as it was.
        var single = new DownloadQueue(() => DateTimeOffset.FromUnixTimeSeconds(1_800_000_000));
        single.Enqueue([Song("e")]);
        var e = single.TakeNext()!;
        try
        {
            single.Fail(e.Id, "Sign in to confirm you're not a bot");
            Assert.True(single.Waiting[0].Single);
        }
        finally
        {
            YouTubeBotCheck.Reset();
        }
    }

    [Fact]
    public void ABotCheckPausesEverythingForAnHour()
    {
        var now = DateTimeOffset.FromUnixTimeSeconds(1_800_000_000);
        var queue = new DownloadQueue(() => now);
        queue.Enqueue([Song("a"), Song("b"), Song("c")]);
        var a = queue.TakeNext()!;
        queue.TakeNext();
        Assert.Equal(DownloadQueue.Outcome.Paused, queue.Fail(a.Id, "Sign in to confirm you're not a bot"));
        Assert.Equal(now + TimeSpan.FromHours(1), queue.PausedUntil);
        Assert.Equal("youtubeMusic:a", queue.Waiting[0].Id); // back in line, first
        queue.Complete("youtubeMusic:b");
        Assert.Null(queue.TakeNext());
        now += TimeSpan.FromMinutes(59);
        Assert.Null(queue.TakeNext());
        now += TimeSpan.FromMinutes(2);
        Assert.Equal("youtubeMusic:a", queue.TakeNext()!.Id);
        Assert.Null(queue.PausedUntil);
    }

    [Fact]
    public void OtherFailuresAreRemembered()
    {
        var queue = new DownloadQueue();
        queue.Enqueue([Song("a")]);
        var a = queue.TakeNext()!;
        Assert.Equal(DownloadQueue.Outcome.Failed, queue.Fail(a.Id, "Video unavailable"));
        Assert.Equal("Video unavailable", queue.Failed[a.Id]);
        Assert.Null(queue.PausedUntil);
        queue.Enqueue([Song("a")]); // asked for again: the failure is forgotten
        Assert.Empty(queue.Failed);
    }
}

public class FirstRunGateTests
{
    [Fact]
    public void NewInstallShowsTheSetup() =>
        Assert.Equal(FirstRunGate.Decision.Show, FirstRunGate.Decide(welcomeDone: false, pending: false, isNewInstall: true, signedIn: false));

    [Fact]
    public void ClosedDuringTheSetupShowsItAgain() =>
        // The first launch wrote settings.json, so the next one isn't new; the pending marker keeps the setup.
        Assert.Equal(FirstRunGate.Decision.Show, FirstRunGate.Decide(welcomeDone: false, pending: true, isNewInstall: false, signedIn: false));

    [Fact]
    public void ExistingInstallWithoutTheMarkerIsMarkedDone() =>
        Assert.Equal(FirstRunGate.Decision.MarkDone, FirstRunGate.Decide(welcomeDone: false, pending: false, isNewInstall: false, signedIn: false));

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ASignInMarksItDone(bool pending) =>
        Assert.Equal(FirstRunGate.Decision.MarkDone, FirstRunGate.Decide(welcomeDone: false, pending: pending, isNewInstall: true, signedIn: true));

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void LeftForSettingsGoesOnAlsoWithASignIn(bool signedIn) =>
        Assert.Equal(FirstRunGate.Decision.Resume, FirstRunGate.Decide(welcomeDone: false, pending: true, isNewInstall: false, signedIn: signedIn, paused: true));

    [Fact]
    public void FinishedAfterAPauseNeverShowsAgain() =>
        Assert.Equal(FirstRunGate.Decision.Hidden, FirstRunGate.Decide(welcomeDone: true, pending: false, isNewInstall: false, signedIn: true, paused: true));

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(true, true, false)]
    [InlineData(true, false, true)]
    public void FinishedNeverShowsAgain(bool pending, bool isNewInstall, bool signedIn) =>
        Assert.Equal(FirstRunGate.Decision.Hidden, FirstRunGate.Decide(welcomeDone: true, pending, isNewInstall, signedIn));
}
