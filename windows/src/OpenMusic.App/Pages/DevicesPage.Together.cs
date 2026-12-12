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
            BuildTogether();
        };
        Unloaded += (_, _) => App.Services.Party.Changed -= BuildTogether;
    }

    private void BuildTogether()
    {
        Together.Children.Clear();
        Together.Children.Add(PageParts.Section(Strings.T("Listening Together")));
        var party = App.Services.Party;
        var caption = party.State is { } state
            ? $"{Strings.T("Running")} · {Strings.F("Guests: {0}", state.Guests.Count(g => g.Here && !g.Blocked))}"
              + (state.Wishes.Count(w => w.Status == PartyWishStatus.Waiting) is > 0 and var waiting ? $" · {Strings.F("Waiting for your OK: {0}", waiting)}" : "")
            : Strings.T("Guests in your Wi-Fi scan a code, wish for songs and vote.");
        Together.Children.Add(SettingsPage.NavCard(PartyService.Glyph, Strings.T("Party"), caption, () => ShellPage.Current.Navigate("party")));
    }
}
