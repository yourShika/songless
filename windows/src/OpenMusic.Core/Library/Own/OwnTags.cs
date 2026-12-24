using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace OpenMusic.Core.Library;

// Port of Sources/SonglessLogic/Own/OwnTags.swift.

/// <summary>The picture in a file: where it stands, or, when it had to be put together (unsynchronisation, Base64, pages), itself.</summary>
public sealed record OwnPicture(int Length, long? Offset, byte[]? Data)
{
    /// <summary>Its bytes, from the file it was found in; null when that changed.</summary>
    public byte[]? Read(OwnBytes bytes) => Data ?? (Offset is { } at ? bytes.Piece(at, Length) : null);
}

/// <summary>What a file says about itself. Only what is there and says something (docs/own-files.md, "Reading files").</summary>
public sealed partial class OwnTags
{
    /// <summary>All tags of a block together.</summary>
    internal const int MaxBlock = 32 * 1024 * 1024;
    internal const int MaxPicture = 12 * 1024 * 1024;
    internal const int MaxText = 512 * 1024;
    internal const int MaxName = 500;

    public string? Title { get; private set; }
    public IReadOnlyList<string> Artists { get; private set; } = [];
    public string? Album { get; private set; }
    public string? AlbumArtist { get; private set; }
    public int? Track { get; private set; }
    public int? Disc { get; private set; }
    public int? Year { get; private set; }
    public string? Isrc { get; private set; }
    /// <summary>Lyrics without times.</summary>
    public string? Text { get; private set; }
    /// <summary>Lyrics with times, as LRC.</summary>
    public string? TimedText { get; private set; }
    public OwnPicture? Picture { get; private set; }

    // What is there first stays.
    internal void SetTitle(string? text) => Title ??= Kept(OwnField.Title, text);
    internal void SetAlbum(string? text) => Album ??= Kept(OwnField.Album, text);
    internal void SetAlbumArtist(string? text) => AlbumArtist ??= Kept(OwnField.Artist, text);

    internal void SetArtists(IEnumerable<string> names)
    {
        if (Artists.Count == 0) Artists = [.. names.Take(100).Select(n => Kept(OwnField.Artist, n)).OfType<string>().DistinctBy(n => n.Normalize(NormalizationForm.FormC), StringComparer.Ordinal)];
    }

    internal void SetTrack(string text) => Track ??= Number(text);
    internal void SetDisc(string text) => Disc ??= Number(text);
    internal void SetTrack(int number) => Track ??= number > 0 ? number : null;
    internal void SetDisc(int number) => Disc ??= number > 0 ? number : null;

    internal void SetYear(string text)
    {
        text = text.Trim();
        if (text.Length >= 4 && text.AsSpan(0, 4).IndexOfAnyExceptInRange('0', '9') < 0 && int.Parse(text.AsSpan(0, 4), CultureInfo.InvariantCulture) is > 0 and var year) Year ??= year;
    }

    internal void SetIsrc(string text)
    {
        text = string.Concat(text.Where(char.IsAsciiLetterOrDigit)).ToUpperInvariant();
        if (text.Length is > 0 and <= 20) Isrc ??= text;
    }

    internal void SetLyrics(string text)
    {
        text = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        if (string.IsNullOrWhiteSpace(text) || Encoding.UTF8.GetByteCount(text) > MaxText) return;
        // [ar:…] in front of an LRC, or [Chorus], says nothing about times.
        var first = text.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0 && !(l.Length > 1 && l[0] == '[' && (l[1] == '#' || char.IsLetter(l[1]))));
        if (first is not null && LrcTime().IsMatch(first)) TimedText ??= text;
        else Text ??= text;
    }

    /// <summary>Times from their own frame go before a text that has some.</summary>
    internal void SetTimedText(string lrc)
    {
        if (!string.IsNullOrWhiteSpace(lrc) && Encoding.UTF8.GetByteCount(lrc) <= MaxText) TimedText = lrc;
    }

    internal void SetPicture(OwnPicture? picture)
    {
        if (picture is { Length: > 0 and <= MaxPicture }) Picture ??= picture;
    }

    /// <summary>Whatever isn't here yet, from another block.</summary>
    internal void FillFrom(OwnTags other)
    {
        Title ??= other.Title;
        if (Artists.Count == 0) Artists = other.Artists;
        Album ??= other.Album;
        AlbumArtist ??= other.AlbumArtist;
        Track ??= other.Track;
        Disc ??= other.Disc;
        Year ??= other.Year;
        Isrc ??= other.Isrc;
        Text ??= other.Text;
        TimedText ??= other.TimedText;
        Picture ??= other.Picture;
    }

    private static string? Kept(OwnField field, string? text) => text is not null && Name(text) is var name && OwnNames.Says(field, name) ? name : null;

    /// <summary>A name in one line without what isn't shown and without spaces at its ends, at most <see cref="MaxName"/>
    /// characters. Every kind of space is a plain one, but not one that holds words together.</summary>
    internal static string Name(string text)
    {
        var line = new StringBuilder();
        var last = default(Rune);
        // Nothing of a text that long shows anyway.
        foreach (var rune in text.EnumerateRunes().Take(8 * MaxName))
        {
            if (Rune.IsWhiteSpace(rune))
            {
                if (rune.Value != '\n' || last.Value != '\r') line.Append(rune.Value == '\u00A0' ? '\u00A0' : ' ');
            }
            else if (!Rune.IsControl(rune)) line.Append(rune.ToString());
            last = rune;
        }
        text = YourMusicResults.Whole(line.ToString()).Trim();
        if (text.Length <= MaxName) return text;
        var parts = StringInfo.ParseCombiningCharacters(text);
        return parts.Length <= MaxName ? text : text[..parts[MaxName]].TrimEnd();
    }

    /// <summary>"3/12" is 3; 0 is none.</summary>
    private static int? Number(string text)
    {
        text = text.Trim();
        var end = text.AsSpan().IndexOfAnyExceptInRange('0', '9');
        return int.TryParse(end < 0 ? text : text.AsSpan(0, end), NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number is > 0 and < 100_000 ? number : null;
    }

    [GeneratedRegex(@"^\[[0-9]+:[0-9][0-9]", RegexOptions.CultureInvariant)] private static partial Regex LrcTime();

    // MARK: Text as files have it

    private static readonly UTF8Encoding Strict = new(false, throwOnInvalidBytes: true);

    /// <summary>Latin-1, or the UTF-8 many programs write there.</summary>
    internal static string Latin(ReadOnlySpan<byte> bytes)
    {
        try { return Strict.GetString(bytes); }
        catch (DecoderFallbackException) { return Encoding.Latin1.GetString(bytes); }
    }

    internal static string UpToZero(string text) => text.IndexOf('\0') is >= 0 and var end ? text[..end] : text;
}
