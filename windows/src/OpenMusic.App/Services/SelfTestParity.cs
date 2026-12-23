#if DEBUG
using OpenMusic.Core;
using OpenMusic.Core.Library;

namespace OpenMusic.App.Services;

/// <summary>
/// win-parity-links: the self-test's commands for the iPhone-parity features (demo runs). <c>link &lt;url&gt;</c> hands a
/// songless:// or service link to the shell as a launch would (never through Windows' shell); <c>paste &lt;text&gt;</c>
/// pastes into Search; <c>offline on|off|auto</c> pretends the network is gone; <c>keep-first</c> keeps the first Songless
/// playlist downloaded; <c>download-first &lt;n&gt;</c> saves the first songs of the demo's first album; <c>share-first</c>
/// logs the first Songless playlist's share text; <c>screen-keeper</c> logs whether the display is kept on; <c>backup-restore &lt;file&gt;</c> and <c>backup-save &lt;file&gt;</c>
/// restore and save a backup without the file pickers; <c>convert &lt;n&gt;</c> converts the demo's n-th playlist and
/// <c>add-fails &lt;n&gt;</c> breaks the next conversion off after n songs.
/// </summary>
internal static class SelfTestParity
{
    public static async Task<bool> Run(string command, string arg)
    {
        var services = App.Services;
        var shell = ShellPage.Current;
        switch (command)
        {
            case "link":
                shell.HandleLink(new Uri(arg));
                await Task.Delay(300);
                Log.Info($"selftest: link {arg} → playing {services.Player.IsPlaying}, {services.Player.Current?.Title}");
                return true;
            case "paste":
                Log.Info($"selftest: paste opened a link: {shell.PasteIntoSearch(arg)}");
                await Task.Delay(300);
                return true;
            case "paste-demo-song":
                // A YouTube Music link to the second song of the demo's first album.
                if (services.Mock is { } demo && demo.Catalog.Albums.FirstOrDefault() is { } first)
                {
                    var songs = (await services.Provider.AlbumAsync(first.ProviderID)).Tracks;
                    var link = $"https://music.youtube.com/watch?v={songs[Math.Min(1, songs.Count - 1)].ProviderID}&si=abc";
                    Log.Info($"selftest: paste {link} opened a link: {shell.PasteIntoSearch(link)}");
                    await Task.Delay(800);
                    Log.Info($"selftest: now playing {services.Player.Current?.Title} (expected {songs[Math.Min(1, songs.Count - 1)].Title})");
                }
                return true;
            case "convert":
                // The n-th playlist of the demo's main service, as its Convert Playlist… does.
                if (services.Mock is { } convertFrom)
                {
                    var list = convertFrom.Catalog.Playlists[int.TryParse(arg, out var at) ? at : 0];
                    var songs = convertFrom.Catalog.PlaylistTracks[list.ProviderID].ToList();
                    // Spotify's demo catalog has other artists: it gets most of these, every fourth song only as a live take and a remix.
                    if (services.ProviderFor(ProviderId.Spotify) is OpenMusic.Core.Mock.MockProvider there)
                    {
                        there.MirrorArtists(convertFrom, [.. songs.SelectMany(t => t.Artists).Select(a => a.Name).Distinct().Skip(1)]);
                        foreach (var tracks in there.Catalog.AlbumTracks.Values)
                        {
                            if (tracks.Any(t => t.Title.EndsWith("(Live)"))) continue;
                            for (var i = tracks.Count - 1; i >= 0; i--)
                            {
                                if (i % 4 != 2) continue;
                                tracks.Add(tracks[i] with { ProviderID = tracks[i].ProviderID + "-remix", Title = tracks[i].Title + " (Remix)", Duration = tracks[i].Duration + 18 });
                                tracks[i] = tracks[i] with { Title = tracks[i].Title + " (Live)", Duration = tracks[i].Duration + 14 };
                            }
                        }
                    }
                    _ = PlaylistTransfer.ConvertAsync(list.Title, list.Id, list.Provider, () => Task.FromResult<IReadOnlyList<Track>?>(songs));
                }
                return true;
            case "add-fails":
                // The next time songs are added to a Spotify playlist, only the first n arrive.
                if (services.ProviderFor(ProviderId.Spotify) is OpenMusic.Core.Mock.MockProvider to)
                    to.AddFailure = (int.Parse(arg), ProviderException.Network("The connection was lost."));
                return true;
            case "offline":
                DownloadCenter.Shared.ForceOffline(arg switch { "on" => true, "off" => false, _ => null });
                Log.Info($"selftest: online {DownloadCenter.Shared.IsOnline}");
                return true;
            case "keep-first":
                if (services.Mixes.Sorted.FirstOrDefault() is { } mix)
                {
                    DownloadCenter.Shared.Keep(KeptCollection.Of(mix), mix.Tracks);
                    Log.Info($"selftest: keeping {mix.Title} downloaded ({mix.Tracks.Count} songs)");
                }
                return true;
            case "download-first":
                if (services.Mock is { } mock && mock.Catalog.Albums.FirstOrDefault() is { } album)
                {
                    var detail = await services.Provider.AlbumAsync(album.ProviderID);
                    var n = int.TryParse(arg, out var count) ? count : 2;
                    DownloadCenter.Shared.Download(detail.Tracks.Take(n), album.Title);
                    Log.Info($"selftest: downloading {n} of {detail.Tracks.Count} songs of {album.Title}");
                }
                return true;
            case "share-card":
                // "share-card" opens Share as Picture for the playing song; "share-card <file.png>" writes the open card.
                if (arg.Length == 0)
                {
                    if (services.Player.Current is { } onCard) _ = Controls.NowPlayingCardDialog.ShowAsync(onCard);
                    return true;
                }
                if (Dialogs.Current?.Content is Microsoft.UI.Xaml.Controls.StackPanel panel && panel.Children.OfType<Microsoft.UI.Xaml.Controls.Grid>().SelectMany(g => g.Children.OfType<Microsoft.UI.Xaml.Controls.Canvas>()).FirstOrDefault()?.Children.FirstOrDefault() is Microsoft.UI.Xaml.FrameworkElement open
                    && await Controls.LyricsShareDialog.PngAsync(open, Controls.NowPlayingCardDialog.PictureWidth) is { } png)
                    await File.WriteAllBytesAsync(arg, png);
                return true;
            case "share-pick":
                // Presses a choice of the open Share as Picture dialog ("share-pick PictureSquare").
                if (Dialogs.Current?.Content is Microsoft.UI.Xaml.Controls.StackPanel choices)
                    foreach (var choice in choices.Children.OfType<Microsoft.UI.Xaml.Controls.Grid>().SelectMany(g => g.Children.OfType<Microsoft.UI.Xaml.Controls.StackPanel>())
                                 .SelectMany(s => s.Children.OfType<Microsoft.UI.Xaml.Controls.RadioButton>()))
                        if (Microsoft.UI.Xaml.Automation.AutomationProperties.GetAutomationId(choice) == arg) choice.IsChecked = true;
                return true;
            case "share-first":
                if (services.Mixes.Sorted.FirstOrDefault() is { } shared)
                    Log.Info("selftest: share text:\n" + MixSharing.ShareText(shared));
                return true;
            case "sleep":
                await Task.Delay(int.Parse(arg, System.Globalization.CultureInfo.InvariantCulture));
                return true;
            case "screen-keeper":
                if (arg is "on" or "off")
                {
                    services.Settings.Values.KeepScreenOnMinutes = arg == "on" ? -1 : 0;
                    services.Settings.Save();
                }
                Log.Info($"selftest: screen kept on {ScreenKeeper.IsActive}");
                return true;
            // "main-service spotify only": the Main Service, and Only This Service; "main-service all".
            case "main-service":
                services.Settings.Values.MainService = OpenMusic.Core.Library.MainService.Valid(arg.Split(' ')[0]);
                services.Settings.Values.OnlyMainService = arg.EndsWith(" only", StringComparison.Ordinal);
                services.Settings.Save();
                services.MainServiceChanged();
                return true;
            case "backup-restore":
                // "backup-restore <file>": restores a backup without the file picker or the question.
                Pages.SettingsPage.RestoreBackup(SonglessBackup.Decode(await File.ReadAllTextAsync(arg)));
                await Task.Delay(300);
                var eq = services.Settings.Values.Equalizer;
                var flow = services.Settings.Values.Flow;
                Log.Info($"selftest: after restore eq {(eq.IsOn ? "on" : "off")} {eq.Preset ?? "custom"} [{string.Join(" ", eq.Gains)}], flow {flow.Flow}, "
                    + $"{flow.Transitions.Count} transitions, {flow.PairTransitions.Count} pairs, {flow.FlowPlaylists.Count} flow playlists, "
                    + $"lyrics {services.Settings.Values.LyricsStyle}, plays {services.PlayLog.Plays.Count}, playlists {services.Mixes.All.Count}");
                return true;
            case "backup-save":
                // "backup-save <file>": writes what Save Backup… would.
                await File.WriteAllTextAsync(arg, (await Pages.SettingsPage.MakeBackupAsync()).Encode());
                Log.Info($"selftest: backup saved to {arg}");
                return true;
            default:
                return false;
        }
    }
}
#endif
