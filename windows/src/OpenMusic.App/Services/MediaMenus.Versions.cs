using Microsoft.UI.Xaml.Controls;
using OpenMusic.App.Pages;
using OpenMusic.Core;

namespace OpenMusic.App.Services;

/// <summary>Other Versions: its menu entry, and a version in a song's place in a Songless playlist.</summary>
public static partial class MediaMenus
{
    internal const string VersionsGlyph = "\uE81E";

    private static MenuFlyoutItem VersionsItem(Track track, Guid? mix) =>
        Item(T("Other Versions"), VersionsGlyph, "MenuVersions", () => Shell.Navigate("versions", new VersionsPage.Request(track, mix)));

    /// <summary>The Songless playlist in which a version can take a song's place. None for a smart playlist: that fills itself
    /// and would put the song back.</summary>
    internal static Core.Library.Mix? ReplacesIn(Guid? mix) => mix is { } id && TakesSongs(id) ? S.Mixes.Get(id) : null;

    /// <summary>Puts <paramref name="version"/> where <paramref name="song"/> is in the playlist, with Undo.</summary>
    internal static void ReplaceInMix(Track song, Track version, Guid mixId)
    {
        if (ReplacesIn(mixId) is not { } mix) return;
        var before = mix.Tracks.ToList();
        var at = before.FindIndex(t => t.Id == song.Id);
        if (at < 0 || before.Any(t => t.Id == version.Id))
        {
            Shell.ShowNotice(at < 0 ? Strings.F("“{0}” is no longer in {1}", song.DisplayTitle, mix.Title) : Strings.F("Already in {0}", mix.Title), InfoBarSeverity.Informational);
            return;
        }
        S.Mixes.Add([version], mixId);
        S.Mixes.Move(mixId, before.Count, at);
        S.Mixes.Remove(song, mixId);
        S.Undo.Register(T("Replace in Playlist"), () =>
        {
            S.Mixes.Remove(version, mixId);
            RestoreMix(mixId, before);
        });
        Shell.ShowNotice(Strings.F("“{0}” is now in {1}", version.DisplayTitle, mix.Title), InfoBarSeverity.Success, T("Undo"), () => Shell.Undo());
    }
}
