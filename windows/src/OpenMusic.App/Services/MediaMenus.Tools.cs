using Microsoft.UI.Xaml.Controls;
using OpenMusic.Core;
using OpenMusic.Core.Library;

namespace OpenMusic.App.Services;

/// <summary>What a Songless playlist can do for itself, in its menu: the rules of a smart one (iOS: PlaylistTools.swift).</summary>
public static partial class MediaMenus
{
    public const string SmartGlyph = "\uE945", RefreshGlyph = "\uE72C", FlowOrderGlyph = "\uE8CB", TidyGlyph = "\uEA99";

    private static void AddToolItems(MenuFlyout menu, Mix mix)
    {
        if (mix.Tracks.Count > 1)
        {
            menu.Items.Add(Item(T("Sort for Flow…"), FlowOrderGlyph, "MenuFlowOrder", () => SortForFlow(mix)));
            if (TakesSongs(mix.Id)) menu.Items.Add(Item(T("Clean Up…"), TidyGlyph, "MenuTidy", () => Shell.Navigate("tidy", mix.Id.ToString())));
        }
        if (S.Links.Get(mix.Id) is { } link)
        {
            menu.Items.Add(Item(T("Check for New Songs"), RefreshGlyph, "MenuCheckLink", () => _ = CheckLinkAsync(mix)));
            if (link.Gone is { Count: > 0 }) menu.Items.Add(Item(T("Songs No Longer There…"), RemoveGlyph, "MenuLinkGone", () => _ = GoneAsync(mix)));
            menu.Items.Add(Item(T("Keep Linked…"), LinkedGlyph, "MenuLinkOptions", () => _ = LinkOptionsAsync(mix)));
        }
        if (S.Smart.Get(mix.Id) is not { } rules) return;
        if (rules.IsUnderstood) menu.Items.Add(Item(T("Edit Rules…"), SmartGlyph, "MenuEditRules", () => Shell.Navigate("smart", mix.Id.ToString())));
        menu.Items.Add(Item(T("Turn into a Normal Playlist"), MixGlyph, "MenuMakeNormal", () => MakeNormal(mix)));
    }

    /// <summary>The playlist keeps the songs it has and no longer fills itself; with Undo.</summary>
    internal static void MakeNormal(Mix mix)
    {
        S.Undo.Register(T("Turn into a Normal Playlist"), S.Smart.MakeNormal(mix.Id));
        Shell.ShowNotice(Strings.F("“{0}” is a normal playlist now and keeps its songs.", mix.Title), InfoBarSeverity.Success, T("Undo"), () => Shell.Undo());
    }

    internal static void SortForFlow(Mix mix) =>
        Shell.Navigate("floworder", new Pages.FlowOrderPage.Input(mix.Title, mix.Tracks, TakesSongs(mix.Id) ? mix.Id : null));

    private static async Task SortForFlowAsync(Playlist playlist)
    {
        if (await AllTracksAsync(playlist) is { Count: > 1 } tracks) Shell.Navigate("floworder", new Pages.FlowOrderPage.Input(playlist.Title, tracks, null));
    }

    /// <summary>Gives a Songless playlist another order or other songs, with Undo; what it was stays an earlier
    /// version.</summary>
    /// <param name="exactly">These songs and no others. Else songs that came in meanwhile stay, at the end, and songs that went
    /// meanwhile stay out.</param>
    internal static void Rearrange(Mix mix, IReadOnlyList<Track> tracks, string action, string said, bool exactly = false)
    {
        if (S.Mixes.Get(mix.Id) is not { } now) return;
        if (!exactly)
        {
            var here = now.Tracks.Select(t => t.Id).ToHashSet(StringComparer.Ordinal);
            var listed = tracks.Select(t => t.Id).ToHashSet(StringComparer.Ordinal);
            tracks = [.. tracks.Where(t => here.Contains(t.Id)), .. now.Tracks.Where(t => !listed.Contains(t.Id))];
        }
        if (!S.Mixes.SetTracks(mix.Id, tracks, keep: true)) return;
        S.Undo.Register(action, () => S.Mixes.SetTracks(mix.Id, now.Tracks));
        Shell.ShowNotice(said, InfoBarSeverity.Success, T("Undo"), () => Shell.Undo());
    }

    /// <summary>What a Songless playlist is called where its kind stands.</summary>
    public static string KindOf(Mix mix) => T(S.Smart.IsSmart(mix.Id) ? "Smart Playlist" : "Songless Playlist");

    /// <summary>Whether the listener puts songs in and orders them. A smart playlist does that itself.</summary>
    public static bool TakesSongs(Guid mix) => !S.Smart.IsSmart(mix);
}
