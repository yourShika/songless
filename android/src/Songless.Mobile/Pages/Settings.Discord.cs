using Avalonia.Controls;
using Avalonia.Media;
using Songless.Mobile.App;
using Songless.Mobile.Design;
using Songless.Mobile.Views;

namespace Songless.Mobile.Pages;

public sealed partial class SettingsSheet
{
    // MARK: Discord

    private Control? DiscordRow() => !DiscordPresence.IsAvailable ? null
        : Tile("Discord", "bubble.left.and.text.bubble.right.fill", Look.Tint("indigo"), L.T(Model.Discord.IsOn ? "On" : "Off"), () => Open("Discord", DiscordPage));

    private void DiscordPage(Stack into)
    {
        var words = Ui.Text(Model.Discord.Words, Style.Body, Look.Secondary, lines: 4);
        // Only means something while the status is on.
        var lyrics = new Stack { IsVisible = Model.Discord.IsOn };
        void Now() => (words.Text, lyrics.IsVisible) = (Model.Discord.Words, Model.Discord.IsOn);
        words.While(() => Model.Discord.Changed += Now, () => Model.Discord.Changed -= Now);
        Section(into, null, L.T("While Songless plays, your Discord profile shows the song, its artist and cover, and the time left. It needs the Discord app on this phone, signed in there. Songless sends Discord nothing while it's paused."),
            Switch(L.T("Show Songs on Discord"), Model.Discord.IsOn, Model.Discord.Turn), words.Pad(16, 14, 16, 14));
        Section(lyrics, null, L.T("When a song has synced lyrics, the line being sung shows under the title, short lines a few at a time. The artist then shows on the cover."),
            Switch(L.T("Lyrics in the Status"), Model.Discord.ShowsLyrics, Model.Discord.ShowLyrics));
        into.Children.Add(lyrics);
    }
}
