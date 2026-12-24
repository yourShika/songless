using System.Security.Cryptography;
using System.Text.Json.Nodes;
using OpenMusic.Core.Library;
using static OpenMusic.Core.Tests.MixMergeTests;

namespace OpenMusic.Core.Tests;

/// <summary>Reading music files, their id and their names (docs/own-files.md). The iPhone's twin reads the same
/// Fixtures/own-tags.json, own-prints.json, own-names.json and own-audio.</summary>
public class OwnFactsTests
{
    internal static string Audio(string name) => Path.Combine(AppContext.BaseDirectory, "Fixtures", "swift", "own-audio", name);

    /// <summary>The engine writes why a song didn't open into the log.</summary>
    [Fact]
    public void AnErrorTellsNoNameAndNoFolder()
    {
        var folder = Directory.CreateTempSubdirectory("private-folder").FullName;
        try
        {
            var path = Path.Combine(folder, "private-name.mp3");
            Check<FileNotFoundException>(() => OwnBytes.Open(path).Dispose());
            Check<DirectoryNotFoundException>(() => OwnBytes.Open(Path.Combine(folder, "gone", "private-name.mp3")).Dispose());
            File.WriteAllText(path, "x");
            using var locked = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            Check<IOException>(() => OwnBytes.Open(path).Dispose());
        }
        finally { Directory.Delete(folder, recursive: true); }
        Assert.IsType<UnauthorizedAccessException>(OwnBytes.Nameless(new UnauthorizedAccessException("Access to private-name.mp3 is denied.")));

        static void Check<T>(Action open) where T : Exception
        {
            var error = Assert.Throws<T>(open);
            Assert.Contains("private-", error.ToString(), StringComparison.Ordinal);
            var told = OwnBytes.Nameless(error);
            Assert.IsType<T>(told);
            Assert.Equal(error.HResult, told.HResult);
            Assert.DoesNotContain("private-", told.ToString(), StringComparison.Ordinal);
        }
    }

    private static OwnFacts Read(byte[] bytes, string ending)
    {
        using var file = OwnBytes.Of(bytes);
        return OwnFacts.Read(file, ending);
    }

    private static string Ending(string name) => Path.GetExtension(name)[1..];

    private static void Check(string name, JsonNode expect, OwnFacts facts, OwnBytes bytes, bool isLarge = false)
    {
        var problem = (string?)expect["problem"];
        Assert.True(problem == facts.Problem?.ToString().ToLowerInvariant(), $"{name}: {facts.Problem?.ToString() ?? "fine"}, expected {problem ?? "fine"}");
        if (problem is not null) return;
        Assert.True((string)expect["format"]! == facts.Format, $"{name}: {facts.Format}");
        Assert.True(Math.Abs((double)expect["seconds"]! - facts.Seconds) <= 0.001, $"{name}: {facts.Seconds} s");
        if (!isLarge)
        {
            Assert.True((int)expect["kbps"]! == facts.Kbps, $"{name}: {facts.Kbps} kbps");
            Assert.True((int)expect["sampleRate"]! == facts.SampleRate, $"{name}: {facts.SampleRate} Hz");
            Assert.True((int)expect["channels"]! == facts.Channels, $"{name}: {facts.Channels} channels");
        }
        var tags = facts.Tags;
        var said = new JsonObject();
        if (tags.Title is { } title) said["title"] = title;
        if (tags.Artists.Count > 0) said["artists"] = new JsonArray([.. tags.Artists.Select(a => (JsonNode)a)]);
        if (tags.Album is { } album) said["album"] = album;
        if (tags.AlbumArtist is { } albumArtist) said["albumArtist"] = albumArtist;
        if (tags.Track is { } track) said["track"] = track;
        if (tags.Disc is { } disc) said["disc"] = disc;
        if (tags.Year is { } year) said["year"] = year;
        if (tags.Isrc is { } isrc) said["isrc"] = isrc;
        if (tags.Text is { } text) said["text"] = text;
        if (tags.TimedText is { } timed) said["timedText"] = timed;
        if (tags.Picture is { } picture)
        {
            var data = picture.Read(bytes)!;
            Assert.Equal(picture.Length, data.Length);
            said["picture"] = new JsonObject { ["length"] = data.Length, ["sha256"] = Convert.ToHexStringLower(SHA256.HashData(data)) };
            if (picture.Offset is { } at) said["picture"]!["offset"] = at;
        }
        Assert.True(Sorted(expect["tags"]!) == Sorted(said), $"{name}:\n{Sorted(said)}\nexpected\n{Sorted(expect["tags"]!)}");
    }

    internal static string Sorted(JsonNode? node) => node switch
    {
        JsonObject o => "{" + string.Join(", ", o.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => $"{p.Key}: {Sorted(p.Value)}")) + "}",
        JsonArray a => "[" + string.Join(", ", a.Select(Sorted)) + "]",
        _ => node?.ToJsonString() ?? "null",
    };

    [Fact]
    public void FilesAreReadAsTheSharedCasesSay()
    {
        var cases = Fixture("own-tags")["files"]!.AsArray();
        Assert.True(cases.Count >= 96);
        foreach (var c in cases)
        {
            var name = (string)c!["file"]!;
            using var bytes = OwnBytes.Open(Audio(name));
            Check(name, c["expect"]!, OwnFacts.Read(bytes, (string?)c["fileExtension"] ?? Ending(name)), bytes);
        }
    }

    [Fact]
    public void LargeTagsAreLeftOutAsTheSharedCasesSay()
    {
        var cases = Fixture("own-tags")["large"]!.AsArray();
        Assert.True(cases.Count >= 11);
        foreach (var c in cases)
        {
            var name = (string)c!["file"]!;
            var file = File.ReadAllBytes(Audio(name));
            var piece = Convert.FromHexString((string)c["insert"]!["hex"]!);
            var (at, count) = ((int)c["insert"]!["at"]!, (int)c["insert"]!["count"]!);
            var whole = new byte[file.Length + piece.Length * count];
            file.AsSpan(0, at).CopyTo(whole);
            if (piece.Length == 1) whole.AsSpan(at, count).Fill(piece[0]);
            else for (var i = 0; i < count; i++) piece.CopyTo(whole, at + i * piece.Length);
            file.AsSpan(at).CopyTo(whole.AsSpan(at + piece.Length * count));
            using var bytes = OwnBytes.Of(whole);
            var facts = OwnFacts.Read(bytes, Ending(name));
            Check((string)c["about"]!, c["expect"]!, facts, bytes, isLarge: true);
            if (c["sound"] is { } sound) Assert.True(sound.ToJsonString() == new JsonArray([.. facts.Sound.Select(s => (JsonNode)new JsonArray(s.Start, s.Length))]).ToJsonString(), (string)c["about"]!);
        }
    }

    [Fact]
    public void PrintsAsTheSharedCasesSay()
    {
        var fixture = Fixture("own-prints");
        var prints = new Dictionary<string, string>();
        foreach (var c in fixture["files"]!.AsArray())
        {
            var name = (string)c!["file"]!;
            using var bytes = OwnBytes.Open(Audio(name));
            var sound = OwnFacts.Read(bytes, Ending(name)).Sound;
            Assert.True(c["sound"]!.AsArray().Select(s => new OwnRange((long)s![0]!, (long)s[1]!)).SequenceEqual(sound), $"{name}: {string.Join(" ", sound)}");
            prints[name] = OwnPrint.Of(bytes, sound)!;
            Assert.True((string)c["print"]! == prints[name], name);
        }
        foreach (var same in fixture["same"]!.AsArray()) Assert.Single(same!.AsArray().Select(n => prints[(string)n!]).Distinct());
        var different = fixture["different"]!.AsArray();
        Assert.Equal(different.Count, different.Select(n => prints[(string)n!]).Distinct().Count());
        foreach (var c in fixture["made"]!.AsArray())
        {
            var made = new byte[(int)c!["length"]!];
            for (var i = 0; i < made.Length; i++) made[i] = (byte)(i * 7 + (i >> 8) * 13 + (i >> 16) * 31);
            using var bytes = OwnBytes.Of(made);
            Assert.True((string)c["print"]! == OwnPrint.Of(bytes, [new(0, made.Length)]), $"{made.Length}");
            // In pieces it is the same sound.
            if (made.Length > 1000) Assert.Equal((string)c["print"]!, OwnPrint.Of(bytes, [new(0, 7), new(7, 900), new(907, made.Length - 907)]));
        }
    }

    /// <summary>An MP3 with a hole in the middle and no count of its frames is as long as the frames on both sides.</summary>
    [Fact]
    public void AHoleInAnMp3DoesntEndIt()
    {
        var file = File.ReadAllBytes(Audio("plain.mp3"));
        var facts = Read([.. file[..(file.Length / 2)], 1, 2, 3, .. file[(file.Length / 2)..]], "mp3");
        Assert.InRange(facts.Seconds, 0.522449 - 3 * 1152 / 44100.0, 0.522449);
    }

    /// <summary>The number of channels may stand inside the sound instead of in the header: the file still plays.</summary>
    [Fact]
    public void AacThatDoesntSayItsChannelsIsASong()
    {
        var file = File.ReadAllBytes(Audio("adts.aac"));
        for (var i = 0; i + 7 < file.Length;)
        {
            if (file[i] != 0xFF || (file[i + 1] & 0xF6) != 0xF0)
            {
                i++;
                continue;
            }
            var size = (file[i + 3] & 3) << 11 | file[i + 4] << 3 | file[i + 5] >> 5;
            file[i + 2] &= 0xFE;
            file[i + 3] &= 0x3F;
            i += Math.Max(size, 1);
        }
        var facts = Read(file, "aac");
        Assert.Equal((null, "aac", 0), (facts.Problem, facts.Format, facts.Channels));
    }

    /// <summary>Audiobooks have pictures for their chapters in a track of their own.</summary>
    [Fact]
    public void PicturesForChaptersAreNoVideo()
    {
        var file = File.ReadAllBytes(Audio("video.mp4"));
        Assert.Equal(OwnProblem.Unsupported, Read(file, "mp4").Problem);
        var at = file.AsSpan().IndexOf("vide"u8);
        var entries = at + file.AsSpan(at).IndexOf("stsd"u8);
        "jpeg"u8.CopyTo(file.AsSpan(entries + 16));
        Assert.NotEqual(OwnProblem.Unsupported, Read(file, "mp4").Problem);
    }

    /// <summary>Whatever is in a file, reading it ends, with an answer.</summary>
    [Fact]
    public void BrokenFilesNeverThrow()
    {
        var random = new Random(20261224);
        foreach (var path in Directory.GetFiles(Audio("")).Where(p => Path.GetFileName(p) != ".gitattributes"))
        {
            var file = File.ReadAllBytes(path);
            for (var turn = 0; turn < 60 && file.Length > 0; turn++)
            {
                var broken = file.ToArray();
                // Mostly the front, where the sizes are.
                for (var i = 0; i < 1 + turn % 6; i++) broken[random.Next(Math.Min(broken.Length, turn % 2 == 0 ? 600 : broken.Length))] = (byte)(turn % 3 == 0 ? 0xFF : random.Next(256));
                if (turn % 5 == 0) broken = broken[..random.Next(broken.Length)];
                using var bytes = OwnBytes.Of(broken);
                var facts = OwnFacts.Read(bytes, Ending(path));
                if (facts.Problem is null) Assert.NotNull(OwnPrint.Of(bytes, facts.Sound));
            }
        }
    }

    [Fact]
    public void AFileIsOnlyRead()
    {
        var path = Path.Combine(Path.GetTempPath(), $"own-{Guid.NewGuid():N}.mp3");
        File.Copy(Audio("id3v24-utf8.mp3"), path);
        try
        {
            var before = (File.GetLastWriteTimeUtc(path), Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))));
            using (var bytes = OwnBytes.Open(path))
            {
                Assert.Null(OwnFacts.Read(bytes, "mp3").Problem);
                // Other programs may go on renaming it meanwhile.
                File.Move(path, path + ".x");
                File.Move(path + ".x", path);
            }
            Assert.Equal(before, (File.GetLastWriteTimeUtc(path), Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)))));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void NamesAreGuessedAsTheSharedCasesSay()
    {
        var fixture = Fixture("own-names");
        foreach (var c in fixture["guess"]!.AsArray())
        {
            var guess = OwnNames.Of((string)c!["file"]!, c["others"]!.AsArray().Select(o => (string)o!));
            var said = new JsonObject { ["title"] = guess.Title };
            if (guess.Artist is { } artist) said["artist"] = artist;
            if (guess.Track is { } track) said["track"] = track;
            if (guess.Disc is { } disc) said["disc"] = disc;
            Assert.True(Sorted(c["expect"]) == Sorted(said), $"{c["name"]}: {Sorted(said)}");
        }
        foreach (var c in fixture["placeholders"]!.AsArray())
            Assert.True((bool)c!["kept"]! == OwnNames.Says(Enum.Parse<OwnField>((string)c["field"]!, ignoreCase: true), (string)c["text"]!), c.ToJsonString());
        foreach (var c in fixture["albums"]!.AsArray())
            Assert.True((string?)c!["expect"] == OwnNames.Album((string)c["folder"]!, (bool)c["isRoot"]!, c["albums"]!.AsArray().Select(a => (string?)a)), (string)c["name"]!);
    }
}
