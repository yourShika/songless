using OpenMusic.Core.Library;
using OpenMusic.Core.Support;

namespace OpenMusic.Core.Tests;

/// <summary>The waiting songs and the index of the saved ones while the disk refuses one of them. The rules without files are
/// the cases of DownloadLineTests.swift.</summary>
public sealed class DownloadLineTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "openmusic-line-" + Guid.NewGuid().ToString("N"));
    private readonly HashSet<string> _none = [];

    public DownloadLineTests() => Directory.CreateDirectory(_folder);

    public void Dispose() => Directory.Delete(_folder, true);

    private static Track Song(string id) => new() { ProviderID = id, Provider = ProviderId.YouTubeMusic, Title = "Song " + id };

    private DownloadedSong Made(string id, int minute = 0, string ending = "m4a")
    {
        var file = $"{id}.{ending}";
        File.WriteAllBytes(Path.Combine(_folder, file), new byte[100]);
        return new DownloadedSong { Track = Song(id), File = file, Bytes = 100, Date = DateTimeOffset.UnixEpoch.AddMinutes(minute), LoudnessDb = -3 };
    }

    private DownloadStore Store() => new(_folder, gathers: TimeSpan.FromMinutes(5));
    private DownloadLine Line(DownloadStore store) => new(store, new DownloadQueueFile(_folder));
    private static IEnumerable<string> Ids(IEnumerable<Track> songs) => songs.Select(t => t.ProviderID);

    /// <summary>The file can't be written until it is disposed.</summary>
    private sealed class Refusal : IDisposable
    {
        private readonly string _path;
        public Refusal(string folder, string file) => Directory.CreateDirectory(_path = Path.Combine(folder, file + ".tmp"));
        public void Dispose() => Directory.Delete(_path);
    }

    [Fact]
    public void WhatTheIndexLacksIsKnown()
    {
        var listed = new ListedDownloads();
        var (a, b, c) = (Made("a", 3), Made("b", 2), Made("c", 1));
        Assert.Equal([c, b, a], listed.Missing([a, b, c], _none));
        listed.Wrote([a, b]);
        Assert.Equal([c], listed.Missing([a, b, c], _none));
        Assert.Empty(listed.Missing([a, b, c], new HashSet<string> { c.Id }));
        // Downloaded again into another file: the index names the one that is gone.
        var again = a with { File = "a.mp3" };
        Assert.Equal([again], listed.Missing([again, b], _none));
    }

    [Fact]
    public void TheListenerIsToldOnceWhenSomebodyLooks()
    {
        var refused = new RefusedWrites();
        Assert.False(refused.CameBack());
        Assert.True(refused.Refused(isSeen: true));
        Assert.False(refused.Refused(isSeen: true));
        Assert.False(refused.CameBack());
        // It worked in between: told again the next time.
        refused.Wrote();
        Assert.False(refused.IsRefused);
        Assert.False(refused.Refused(isSeen: false));
        Assert.False(refused.Refused(isSeen: false));
        Assert.True(refused.CameBack());
        Assert.True(refused.Refused(isSeen: true));
        Assert.False(refused.CameBack());
        // Nobody looked, and it works again: nothing to tell.
        refused.Wrote();
        refused.Refused(isSeen: false);
        refused.Wrote();
        Assert.False(refused.CameBack());
    }

    [Fact]
    public void ARefusedIndexLosesNoSongAndBringsNoneBack()
    {
        var store = Store();
        var line = Line(store);
        store.Save(Made("a"));
        Assert.Null(line.Write([[Song("b"), Song("c"), Song("d")]], null, _none));
        Assert.False(line.NamesSaved);
        using (new Refusal(_folder, DownloadStore.IndexFileName))
        {
            // b is saved, c was cancelled, e was queued since.
            store.Save(Made("b"));
            Assert.NotNull(line.Write([[Song("d"), Song("e")]], null, _none));
            Assert.True(line.NamesSaved);
            // The app ends here.
            var next = Store();
            Assert.Equal(1, next.Count);
            var again = Line(next);
            var saved = again.Read()[0];
            Assert.True(again.NamesSaved);
            Assert.Equal(["b", "d", "e"], Ids(saved.Songs));
            Assert.Equal(2, next.Count);
            Assert.Equal(-3, next.Get("youtubeMusic:b")!.LoudnessDb);
            // Nothing is downloaded twice.
            var queue = new DownloadQueue();
            Assert.Equal(2, queue.Enqueue(saved.Songs, next.IsDownloaded));
            // Removed while the disk still refuses: written again, it is gone.
            store.Remove("youtubeMusic:b");
            Assert.NotNull(line.Write([[Song("d"), Song("e")]], null, _none));
            Assert.False(line.NamesSaved);
            Assert.Equal(["d", "e"], Ids(new DownloadQueueFile(_folder).Load().Songs));
        }
        store.Save(Made("f"));
        Assert.Null(line.Write([[Song("d"), Song("e")]], null, _none));
        Assert.Equal(["d", "e"], Ids(new DownloadQueueFile(_folder).Load().Songs));
        Assert.Equal(["youtubeMusic:a", "youtubeMusic:f"], Store().All.Select(s => s.Id).Order());
    }

    /// <summary>The file is gone or only half there: the song is downloaded again. One Smart Downloads saved isn't.</summary>
    [Fact]
    public void OnlyWholeFilesAreTakenIn()
    {
        var store = Store();
        using (new Refusal(_folder, DownloadStore.IndexFileName))
        {
            foreach (var id in new[] { "whole", "half", "gone", "smart" }) store.Save(Made(id));
            Line(store).Write([[]], null, new HashSet<string> { "youtubeMusic:smart" });
        }
        File.WriteAllBytes(Path.Combine(_folder, "half.m4a"), new byte[60]);
        File.Delete(Path.Combine(_folder, "gone.m4a"));
        var next = Store();
        var songs = Line(next).Read()[0].Songs;
        Assert.Equal(["gone", "half", "whole"], Ids(songs).Order());
        Assert.Equal(["youtubeMusic:whole"], next.All.Select(s => s.Id));
    }

    /// <summary>A song that waits again (its file didn't play) is only in the line.</summary>
    [Fact]
    public void ASongInLineIsNamedOnce()
    {
        var store = Store();
        using var refusal = new Refusal(_folder, DownloadStore.IndexFileName);
        store.Save(Made("a"));
        Line(store).Write([[Song("a"), Song("b")]], null, _none);
        var saved = new DownloadQueueFile(_folder).Load();
        Assert.Equal(["a", "b"], Ids(saved.Songs));
        Assert.Empty(saved.Here);
    }

    /// <summary>The list itself is refused: that is said, so it is tried again, and the index is written all the same.</summary>
    [Fact]
    public void ARefusedLineIsSaid()
    {
        var store = Store();
        var line = Line(store);
        store.Save(Made("a"));
        using (new Refusal(_folder, DownloadQueueFile.FileName))
        {
            Assert.NotNull(line.Write([[Song("b")]], null, _none));
            Assert.Equal(1, Store().Count);
        }
        Assert.Null(line.Write([[Song("b")]], null, _none));
        Assert.Equal(["b"], Ids(new DownloadQueueFile(_folder).Load().Songs));
    }

    [Fact]
    public void AnEmptyLineNeedsNoFolder()
    {
        var folder = Path.Combine(_folder, "never");
        Assert.Null(new DownloadLine(new DownloadStore(folder, gathers: TimeSpan.FromMinutes(5)), new DownloadQueueFile(folder)).Write([[]], null, _none));
        Assert.False(Directory.Exists(folder));
    }

    /// <summary>An index that couldn't be opened at the start isn't written over: what was saved since is in the line.</summary>
    [Fact]
    public void ABlockedIndexLosesNoSong()
    {
        var first = Store();
        first.Save(Made("a"));
        first.Flush();
        var index = Path.Combine(_folder, DownloadStore.IndexFileName);
        DownloadStore store;
        using (Unopenable(index)) store = Store();
        Assert.True(store.Problem!.SavesBlocked);
        store.Save(Made("b"));
        Assert.Null(Line(store).Write([[]], null, _none));
        var next = Store();
        Line(next).Read();
        Assert.Equal(["youtubeMusic:a", "youtubeMusic:b"], next.All.Select(s => s.Id).Order());
    }

    private static IDisposable Unopenable(string path) => new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
}
