using Microsoft.UI.Xaml.Controls;
using OpenMusic.Core;
using OpenMusic.Core.Library;

namespace OpenMusic.App.Services;

/// <summary>What a Songless playlist can do for itself, in its menu: the rules of a smart one (iOS: PlaylistTools.swift).</summary>
public static partial class MediaMenus
{
    public const string SmartGlyph = "\uE945", RefreshGlyph = "\uE72C";

    private static void AddToolItems(MenuFlyout menu, Mix mix)
    {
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

    /// <summary>What a Songless playlist is called where its kind stands.</summary>
    public static string KindOf(Mix mix) => T(S.Smart.IsSmart(mix.Id) ? "Smart Playlist" : "Songless Playlist");

    /// <summary>Whether the listener puts songs in and orders them. A smart playlist does that itself.</summary>
    public static bool TakesSongs(Guid mix) => !S.Smart.IsSmart(mix);
}
