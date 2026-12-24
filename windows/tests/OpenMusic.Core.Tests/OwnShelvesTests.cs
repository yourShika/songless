using System.Globalization;
using System.Text.Json.Nodes;
using OpenMusic.Core.Library;

namespace OpenMusic.Core.Tests;

/// <summary>Your Files as lists: songs in an order, albums and artists.</summary>
public sealed class OwnShelvesTests
{
    private static readonly CultureInfo English = CultureInfo.GetCultureInfo("en-US");
    private static int _next;

    private static OwnSong Song(string title, string? artist, string? album = null, string path = "", int? number = null, int? disc = null, string? albumArtist = null, long added = 0)
    {
        var print = (++_next).ToString("x40", CultureInfo.InvariantCulture);
        return new OwnSong
        {
            Id = OwnSong.IdPrefix + print, Print = print, Title = title, Artists = artist is null ? [] : [.. artist.Split('&', StringSplitOptions.TrimEntries)], Album = album,
            AlbumArtist = albumArtist, Number = number, Disc = disc, Added = added, Places = [new OwnPlace("r", path, 1, 1)],
        };
    }

    private static string Titles(IEnumerable<OwnSong> songs) => string.Join(' ', songs.Select(s => s.Title));

    [Fact]
    public void AnAlbumStaysInItsOrder()
    {
        OwnSong[] songs = [Song("c", "Ada", "One", "a/3", 1, 2), Song("a", "Ada", "One", "a/1", 1), Song("b", "Ada", "One", "a/2", 2), Song("d", "Ada", "One", "a/4")];
        Assert.Equal("a b d c", Titles(Assert.Single(OwnShelves.Albums(songs, English)).Songs));
        Assert.Equal("a b d c", Titles(OwnShelves.Sorted(songs, OwnSort.Added, English)));
        Assert.Equal("a b c d", Titles(OwnShelves.Sorted(songs, OwnSort.Title, English)));
    }

    /// <summary>The iPhone's twin (OwnShelvesTests.swift) reads the same Fixtures/own-albums.json.</summary>
    [Fact]
    public void AlbumsAsTheSharedCasesSay()
    {
        var cases = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "swift", "own-albums.json")))!["cases"]!.AsArray();
        Assert.True(cases.Count >= 9);
        foreach (var c in cases)
        {
            var songs = c!["songs"]!.AsArray().Select(s =>
            {
                var path = (string)s!["path"]!;
                var song = Song((string)s["title"]!, null, (string?)s["album"], path[(path.IndexOf('/') + 1)..], albumArtist: (string?)s["albumArtist"]);
                return song with { Artists = [.. s["artists"]!.AsArray().Select(a => (string)a!)], Places = [song.Places[0] with { Root = path[..path.IndexOf('/')] }] };
            }).ToList();
            var albums = OwnShelves.Albums(songs, English).Select(a => string.Join(' ', a.Songs.Select(s => s.Title).Order())).Order(StringComparer.Ordinal);
            var expected = c["expect"]!.AsArray().Select(a => string.Join(' ', a!.AsArray().Select(t => (string)t!)));
            Assert.True(expected.SequenceEqual(albums), $"{(string?)c["name"]}: {string.Join(" | ", albums)}");
        }
    }

    /// <summary>Android's music list only numbers its files; the app knows the folder from the last look at the list.</summary>
    [Fact]
    public void TheFolderOfTheMusicListComesFromTheApp()
    {
        OwnSong[] songs = [Song("a", "Ada", "Summer", "content://media/external/audio/media/1"), Song("b", "Ben", "Summer", "content://media/external/audio/media/2")];
        Assert.Equal(2, OwnShelves.Albums(songs, English, _ => "").Count);
        Assert.Equal("Ada, Ben", Assert.Single(OwnShelves.Albums(songs, English, _ => "Music/Summer")).Artist);
        Assert.Equal(2, OwnShelves.Albums(songs, English, s => "Music/" + s.Title).Count);
    }

    [Fact]
    public void ACompilationIsOneAlbumAndTwoBandsHaveTwo()
    {
        var mixed = OwnShelves.Albums([Song("a", "Ada", "Summer", "summer/1"), Song("b", "Ben", "Summer", "summer/2")], English);
        Assert.Equal("Ada, Ben", Assert.Single(mixed).Artist);

        var two = OwnShelves.Albums([Song("a", "Ada", "Best Of", "ada/1"), Song("b", "Ben", "Best Of", "ben/1")], English);
        Assert.Equal(["Ada", "Ben"], two.Select(a => a.Artist));
        Assert.Equal(2, two.Select(a => a.Key).Distinct().Count());
    }

    [Fact]
    public void DiscsAndOtherFoldersOfOneArtistAreOneAlbum()
    {
        var album = Assert.Single(OwnShelves.Albums(
            [Song("a", "Ada & Ben", "Live", "live/CD1/1", 1, 1), Song("b", "Cem", "Live", "live/CD 2/1", 1, 2), Song("c", "Ada", "LIVE", "live/3", 3, 2)], English));
        Assert.Equal("a b c", Titles(album.Songs));

        var apart = Assert.Single(OwnShelves.Albums([Song("a", "Ada", "Live", "x/1", 1), Song("b", "ADA", "Live", "y/1", 2), Song("c", "Ben", "Live", "z/1", 3, albumArtist: "Ada")], English));
        Assert.Equal("a b c", Titles(apart.Songs));
        Assert.Equal("Ada", apart.Artist);
    }

    [Fact]
    public void ADiscIsKnownByItsFolderWhenTheFileDoesNotSay()
    {
        OwnSong[] songs = [Song("c", "Ada", "Live", "live/CD 2/1", 1), Song("a", "Ada", "Live", "live/CD 1/1", 1), Song("b", "Ada", "Live", "live/CD 1/2", 2), Song("d", "Ada", "Live", "live/disc10/1", 1)];
        Assert.Equal("a b c d", Titles(Assert.Single(OwnShelves.Albums(songs, English)).Songs));
    }

    [Fact]
    public void AKeyTellsNoFolder()
    {
        var album = Assert.Single(OwnShelves.Albums([Song("a", "Ada", "One", "private/1"), Song("b", "Ben", "One", "private/2")], English));
        Assert.Matches("^[0-9a-f]{16}$", album.Key);
        Assert.Equal(album.Key, Assert.Single(OwnShelves.Albums([.. album.Songs], English)).Key);
    }

    [Fact]
    public void EveryoneASongNamesIsAnArtist()
    {
        OwnSong[] songs = [Song("a", "Ben & Ada", "One", "1"), Song("b", "ADA", "Two", "2"), Song("c", null, null, "3"), Song("d", "Ömer", null, "4")];
        var artists = OwnShelves.Artists(songs, English);
        Assert.Equal(["Ada", "Ben", "Ömer"], artists.Select(a => a.Name));
        Assert.Equal("a b", Titles(artists[0].Songs));
    }

    [Fact]
    public void WhatLacksANameGoesLast()
    {
        OwnSong[] songs = [Song("x", null, null, "1", added: 5), Song("y", "Ben", "Two", "2", added: 9), Song("z", "Ada", "One", "3", added: 7)];
        Assert.Equal("z y x", Titles(OwnShelves.Sorted(songs, OwnSort.Artist, English)));
        Assert.Equal("z y x", Titles(OwnShelves.Sorted(songs, OwnSort.Album, English)));
        Assert.Equal("y z x", Titles(OwnShelves.Sorted(songs, OwnSort.Added, English)));
        Assert.Empty(OwnShelves.Albums([songs[0]], English));
    }
}
