using Microsoft.UI.Xaml;
using OpenMusic.App.Services;
using OpenMusic.Core;
using Songless.Hub.Protocol;

namespace OpenMusic.App.Pages;

/// <summary>Under the devices: listening with others.</summary>
public sealed partial class DevicesPage
{
    private void WatchTogether()
    {
        Loaded += (_, _) =>
        {
            App.Services.Party.Changed += BuildTogether;
            App.Services.Sync.Changed += BuildTogether;
            BuildTogether();
        };
        Unloaded += (_, _) =>
        {
            App.Services.Party.Changed -= BuildTogether;
            App.Services.Sync.Changed -= BuildTogether;
        };
    }

    private string _together = "";

    private void BuildTogether()
    {
        var sync = App.Services.Sync;
        // Built anew only when something in it changed: the focus stays.
        var shape = $"{sync.IsAvailable}|{sync.Room?.Members.Count}|{App.Services.Party.State?.Guests.Count(g => g.Here && !g.Blocked)}|{App.Services.Party.State?.Wishes.Count(w => w.Status == PartyWishStatus.Waiting)}";
        if (shape == _together && Together.Children.Count > 0) return;
        _together = shape;
        Together.Children.Clear();
        Together.Children.Add(PageParts.Section(Strings.T("Listening Together")));
        var party = App.Services.Party;
        var caption = party.State is { } state
            ? $"{Strings.T("Running")} · {Strings.F("Guests: {0}", state.Guests.Count(g => g.Here && !g.Blocked))}"
              + (state.Wishes.Count(w => w.Status == PartyWishStatus.Waiting) is > 0 and var waiting ? $" · {Strings.F("Waiting for your OK: {0}", waiting)}" : "")
            : Strings.T("Guests in your Wi-Fi scan a code, wish for songs and vote.");
        Together.Children.Add(SettingsPage.NavCard(PartyService.Glyph, Strings.T("Party"), caption, () => ShellPage.Current.Navigate("party")));
        // Not with a hub that can't.
        if (!sync.IsAvailable) return;
        Together.Children.Add(SettingsPage.NavCard(SyncService.Glyph, Strings.T("Play in Sync"), sync.Room is not { } room
            ? Strings.T("Your devices play the same song at the same time.")
            : $"{Strings.T("Running")} · {Strings.F("Devices: {0}", room.Members.Count)}", () => ShellPage.Current.Navigate("sync")));
    }
}
