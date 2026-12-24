using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using OpenMusic.Core.Support;

namespace OpenMusic.Core.Library;

// Port of Sources/SonglessLogic/Own/OwnNames.swift; both run Fixtures/own-names.json.

public enum OwnField { Title, Artist, Album }

/// <summary>What a file's name says when its tags don't, and tags that say nothing (docs/own-files.md, "Names from the
/// file").</summary>
public static partial class OwnNames
{
    public sealed record Guess(string Title, string? Artist = null, int? Track = null, int? Disc = null);

    /// <param name="fileName">With its ending, without a folder.</param>
    /// <param name="others">The other music files in the same folder: whether "03 Title" begins with a number.</param>
    public static Guess Of(string fileName, IEnumerable<string> others)
    {
        var name = Plain(fileName);
        int? track = null, disc = null;
        var rest = name;
        if (DiscAndNumber().Match(name) is { Success: true } both) (disc, track, rest) = (Number(both.Groups[1]), Number(both.Groups[2]), name[both.Length..]);
        else if (NumberAndMark().Match(name) is { Success: true } marked) (track, rest) = (Number(marked.Groups[1]), name[marked.Length..]);
        else if (NumberAndHyphen().Match(name) is { Success: true } hyphen) (track, rest) = (Number(hyphen.Groups[1]), name[hyphen.Length..]);
        else if (TwoDigits().Match(name) is { Success: true } two && others.Select(Plain).Where(o => TwoDigits().IsMatch(o)).Take(2).Count() == 2)
            (track, rest) = (Number(two.Groups[1]), name[3..]);
        rest = rest.Trim();
        if (rest.Length == 0) (rest, track, disc) = (name, null, null);
        var (artist, title) = PlaylistFiles.SplitName(rest);
        if (title.Length == 0) (artist, title) = ("", rest);
        return new Guess(title, artist.Length == 0 ? null : artist, track, disc);
    }

    /// <summary>The folder's name as the album; null when it isn't one.</summary>
    /// <param name="isRoot">The folder the listener chose itself.</param>
    /// <param name="albums">What the tags of its files say.</param>
    public static string? Album(string folder, bool isRoot, IEnumerable<string?> albums)
    {
        var name = Spaced(folder);
        return isRoot || name.Length == 0 || DiscFolder().IsMatch(name) || albums.Any(a => !string.IsNullOrEmpty(a)) || !Says(OwnField.Album, name) ? null : name;
    }

    /// <summary>Whether a tag says something: "Track 01" and "Unknown Artist" don't.</summary>
    public static bool Says(OwnField field, string text)
    {
        text = YourMusicResults.Whole(text).Trim().Normalize(NormalizationForm.FormC);
        return text.Length > 0 && !(field switch
        {
            OwnField.Title => NoTitle().IsMatch(text),
            OwnField.Artist => NoArtist().IsMatch(text),
            _ => NoAlbum().IsMatch(text),
        });
    }

    /// <summary>Without the last ending, composed, with single spaces.</summary>
    private static string Plain(string fileName)
    {
        var end = fileName.LastIndexOf('.');
        return Spaced(end > 0 ? fileName[..end] : fileName);
    }

    private static string Spaced(string name)
    {
        name = YourMusicResults.Whole(name).Normalize(NormalizationForm.FormC);
        return Spaces().Replace(name.Replace('_', ' '), " ").Trim();
    }

    private static int? Number(Group digits) => int.Parse(digits.ValueSpan, CultureInfo.InvariantCulture) is > 0 and var n ? n : null;

    /// <summary>"CD 1", "Disc 2": a part of an album, not an album.</summary>
    internal static bool IsDisc(string folder) => DiscFolder().IsMatch(folder);

    /// <summary>The 2 of "CD 2"; null for any other folder.</summary>
    internal static int? DiscOf(string folder) => IsDisc(folder) && int.TryParse(folder.AsSpan(folder.AsSpan().IndexOfAnyInRange('0', '9')), CultureInfo.InvariantCulture, out var n) ? n : null;

    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant)] private static partial Regex Spaces();
    [GeneratedRegex(@"^([0-9]{1,2})-([0-9]{2}) ", RegexOptions.CultureInvariant)] private static partial Regex DiscAndNumber();
    [GeneratedRegex(@"^([0-9]{1,3})[.)](?![0-9])", RegexOptions.CultureInvariant)] private static partial Regex NumberAndMark();
    [GeneratedRegex(@"^([0-9]{1,2}) ?-(?![0-9])", RegexOptions.CultureInvariant)] private static partial Regex NumberAndHyphen();
    [GeneratedRegex(@"^([0-9]{2}) [^-]", RegexOptions.CultureInvariant)] private static partial Regex TwoDigits();
    [GeneratedRegex(@"^(cd|disc|disk) ?[0-9]+$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex DiscFolder();
    [GeneratedRegex(@"^(-|(audio ?)?track( *[0-9]{1,3})?|(titel|ścieżka|utwór) *[0-9]{1,3}|untitled|unbenannt)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex NoTitle();
    [GeneratedRegex(@"^(unknown( artist)?|unbekannter (interpret|künstler)|nieznany wykonawca|<unknown>|artist)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex NoArtist();
    [GeneratedRegex(@"^(unknown( album)?|unbekanntes album|nieznany album|<unknown>)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)] private static partial Regex NoAlbum();
}
