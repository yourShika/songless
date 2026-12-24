using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.VisualTree;
using OpenMusic.Core;
using OpenMusic.Core.Library;
using OpenMusic.Core.Mock;
using OpenMusic.Core.Support;
using OpenMusic.Providers.SoundCloud;
using Songless.Mobile.App;
using Songless.Mobile.Audio;
using Songless.Mobile.Design;
using Songless.Mobile.Pages;
using Songless.Mobile.PlayerViews;
using Songless.Mobile.Views;

/// <summary>A song that can't play (<c>--checks</c>): what the listener is told, what the settings say and keep, how the
/// queue shows it, and the version picked for it. No network.</summary>
internal static class CantPlayChecks
{
    public static IEnumerable<(string, Func<string?>)> All(AppModel model, Shell shell, Action<double> pump, Action<Task> wait) =>
    [
        ("cant-play-reasons", () => Reasons(model)),
        ("cant-play-settings", () => Settings(model)),
        ("cant-play-update", Update),
        ("cant-play-backup", () => Backup(model)),
        ("cant-play-copy", () => Copy(model, pump)),
        ("cant-play-skipped", () => Skipped(model, shell, pump)),
        ("cant-play-sources", () => Sources(model, pump)),
        ("cant-play-version", () => Version(model, shell, pump, wait)),
        ("cant-play-page", () => Page(model, shell, pump)),
        ("cant-play-menu", () => Menu(shell, pump)),
        ("cant-play-downloads", () => Downloads(model)),
    ];

    private static readonly SoundCloudUnavailable Gone = new(SoundCloudUnavailableReason.Missing);

    private static Track Song(string id, ProviderId service, string? title = null) =>
        new() { ProviderID = id, Provider = service, Title = title ?? $"Test Song {id}", Artists = [new ArtistRef(null, "Sample Artist")], Duration = 200 };

    /// <summary>A song of the demo's YouTube Music as SoundCloud would have it: its copy is found there.</summary>
    private static Track FromSoundCloud(AppModel model, int at) =>
        model.Providers.OfType<MockProvider>().First(p => p.Id == ProviderId.YouTubeMusic).SampleTracks(at + 1)[at] with { Provider = ProviderId.SoundCloud, ProviderID = $"cant{at}" };

    private static string? Reasons(AppModel model)
    {
        var (spotify, soundCloud, youtube) = (Song("a", ProviderId.Spotify), Song("b", ProviderId.SoundCloud), Song("c", ProviderId.YouTubeMusic));
        using var _ = new Kept(model);
        model.SetSource(ProviderId.Spotify, SongSource.ThenCopy);
        foreach (var (song, error, noCopy, wanted) in new (Track, Exception, bool, string)[]
        {
            (soundCloud, Gone, true, "SoundCloud can't play this song, no copy found elsewhere."),
            (soundCloud, Gone, false, "SoundCloud can't play this song."),
            (soundCloud, new SoundCloudUnavailable(SoundCloudUnavailableReason.Protected), true, "Protected on SoundCloud, no copy found elsewhere."),
            (soundCloud, new SoundCloudUnavailable(SoundCloudUnavailableReason.Blocked), true, "Not available on SoundCloud in your country, no copy found elsewhere."),
            (youtube, ProviderException.Unplayable("Video unavailable"), true, "Not available on YouTube, no copy found elsewhere."),
            (youtube, ProviderException.NotFound(), false, "Not available on YouTube."),
            (youtube, ProviderException.Unplayable("Sign in to confirm your age"), true, "Age-restricted on YouTube, no copy found elsewhere."),
            (youtube, ProviderException.Unplayable("Sign in to confirm you're not a bot"), true, "YouTube is blocking this network for a while (too many requests). Try again later or switch between Wi-Fi and mobile data."),
            (youtube, ProviderException.Network("gone"), true, "You're offline. Check your connection and try again."),
            (youtube, ProviderException.RateLimited(), false, "Too many requests. Try again in a moment."),
            (spotify, ProviderException.Unplayable("no"), true, "Spotify can't play this song, no copy found elsewhere."),
            (spotify, new PlaysElsewhereException("elsewhere"), true, "No YouTube Music copy of this song was found."),
        })
        {
            var said = model.WhyNot(song, error, error.Message, noCopy);
            if (said != L.T(wanted)) return $"{song.Provider}, {error.GetType().Name} \"{error.Message}\": \"{said}\"";
            if (L.Culture.TwoLetterISOLanguageName != "en" && said == wanted) return $"not translated: \"{said}\"";
        }
        // Without a connection nobody could be asked for a copy: neither is there none, nor would another version help.
        var offline = new PlayerController.LoadFailure(soundCloud, "elsewhere", new PlaysElsewhereException("elsewhere"), IsNetwork: true, Skipped: false) { HasNoCopy = true };
        if (model.WhyNot(offline) != L.T("You're offline. Check your connection and try again.")) return $"no connection: \"{model.WhyNot(offline)}\"";
        if (AppModel.IsTheSongsFault(offline) || !AppModel.IsTheSongsFault(offline with { IsNetwork = false })) return "another version is offered without a connection, or not with one";
        // "No copy" isn't true where none may be looked for.
        model.SetSource(ProviderId.SoundCloud, SongSource.OwnOnly);
        return model.WhyNot(soundCloud, Gone, Gone.Message, noCopy: true) == L.T("SoundCloud can't play this song.") ? null : "SoundCloud Only: it says no copy was found";
    }

    private static string? Settings(AppModel model)
    {
        using var _ = new Kept(model);
        var s = model.Settings;
        (s.SpotifyPlayback, s.YouTubeStandIn, s.SoundCloudFallback, s.SoundCloudAlwaysYouTube, s.SoundCloudStandIn) = ("youtube", true, null, false, true);
        if ((model.SourceOf(ProviderId.Spotify), model.SourceOf(ProviderId.SoundCloud), model.SourceOf(ProviderId.YouTubeMusic)) != (SongSource.YouTube, SongSource.ThenCopy, SongSource.ThenCopy)) return "a new phone has other values";
        // An older version's one switch counts for both, until one of them is changed.
        s.YouTubeStandIn = false;
        if (model.SourceOf(ProviderId.SoundCloud) != SongSource.OwnOnly) return "an old \"off\" doesn't count for SoundCloud";
        model.SetSource(ProviderId.Spotify, SongSource.ThenCopy);
        if (model.SourceOf(ProviderId.SoundCloud) != SongSource.OwnOnly) return "Spotify's choice changed SoundCloud's";
        foreach (var service in new[] { ProviderId.Spotify, ProviderId.SoundCloud, ProviderId.YouTubeMusic })
            foreach (var source in Enum.GetValues<SongSource>())
            {
                if (service == ProviderId.YouTubeMusic && source == SongSource.YouTube) continue;
                var others = new[] { ProviderId.Spotify, ProviderId.SoundCloud, ProviderId.YouTubeMusic }.Where(p => p != service).Select(model.SourceOf).ToList();
                model.SetSource(service, source);
                if (model.SourceOf(service) != source) return $"{service}: {source} isn't kept";
                if (!others.SequenceEqual(new[] { ProviderId.Spotify, ProviderId.SoundCloud, ProviderId.YouTubeMusic }.Where(p => p != service).Select(model.SourceOf))) return $"{service}: {source} changes another service's";
            }
        return null;
    }

    /// <summary>The update changes nothing in a settings file of the version before.</summary>
    private static string? Update()
    {
        var folder = Directory.CreateTempSubdirectory("songless-settings-").FullName;
        try
        {
            var path = Path.Combine(folder, "settings.json");
            File.WriteAllText(path, """{"YouTubeStandIn":false,"SoundCloudStandIn":false,"SpotifyPlayback":"connect"}""");
            var read = MobileSettings.Load(path);
            return read is { SoundCloudFallback: null, SoundCloudFallsBack: false, YouTubeStandIn: false, SoundCloudStandIn: false, SpotifyPlayback: "connect" } ? null : "the old values changed";
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    private static string? Backup(AppModel model)
    {
        using var _ = new Kept(model);
        const string key = "playback.soundCloudFallback";
        (model.Settings.YouTubeStandIn, model.Settings.SoundCloudFallback) = (true, null);
        var written = BackupParts.Write(model);
        if (written.GetValueOrDefault(key) is not true) return "the value in effect isn't in the backup";
        (model.Settings.YouTubeStandIn, model.Settings.SoundCloudFallback) = (true, false);
        written.Remove(key);
        BackupParts.Read(model, written);
        if (model.Settings.SoundCloudFallsBack) return "an old backup changed it";
        written[key] = true;
        BackupParts.Read(model, written);
        return model.Settings.SoundCloudFallsBack ? null : "the backup's value wasn't taken";
    }

    /// <summary>The next song can't be opened and has a copy: that is prepared while this one plays, without a word. The note
    /// comes when it is heard.</summary>
    private static string? Copy(AppModel model, Action<double> pump)
    {
        using var kept = new Kept(model);
        var (first, broken, last) = (Song("first", ProviderId.YouTubeMusic), FromSoundCloud(model, 1), Song("last", ProviderId.YouTubeMusic));
        ReportingEngine.Broken[broken.Id] = Gone;
        model.Player.Play([first, broken, last]);
        pump(1);
        var next = model.Player.UpNext[0];
        if (next.Track.Provider != ProviderId.YouTubeMusic || SongKey.Of(next.Track) != broken.Id) return $"the next song is {next.Track.Provider}'s";
        if (model.Player.IsPassedOver(next.Uid) || Engine(model).Next != next.Track.Id) return $"{Engine(model).Next} is prepared";
        if (kept.Said.Count > 0) return $"it said \"{kept.Said[0]}\" already";
        model.Player.Next();
        pump(1);
        if (model.Player.Current?.Id != next.Track.Id) return "the copy doesn't play";
        return kept.Said is [var said] && said == L.F("From YouTube Music. %@.", L.T("SoundCloud can't play this song.").TrimEnd('.')) ? null : $"it said {string.Join(" | ", kept.Said)}";
    }

    /// <summary>None: the row steps back in its place and says so, the song after it is prepared and has the transition's line,
    /// and there is one note.</summary>
    private static string? Skipped(AppModel model, Shell shell, Action<double> pump)
    {
        using var kept = new Kept(model);
        var (first, broken, last) = (Song("first", ProviderId.YouTubeMusic), Song("none", ProviderId.SoundCloud, "Nowhere Else"), Song("last", ProviderId.YouTubeMusic));
        try
        {
            model.Player.Play([first, broken, last]);
            shell.NowPlaying.ShowAtOnce(PlayerMode.Queue);
            pump(0.8);
            var (row, y) = Row("Nowhere Else");
            if (row.Opacity != 1) return "it is faded before";
            ReportingEngine.Broken[broken.Id] = Gone;
            model.Player.SourcesChanged();
            pump(0.12);
            // While it fades the row is the same one, at the same place.
            if (!row.IsAttachedToVisualTree()) return "the row is made anew";
            if (Math.Abs(Row("Nowhere Else").Y - y) > 0.01) return "the row moves";
            pump(1.2);
            var uid = model.Player.UpNext[0].Uid;
            if (model.Player.UpNext.Count != 2 || !model.Player.IsPassedOver(uid)) return "it isn't skipped, or it is gone";
            if (Engine(model).Next != last.Id) return $"{Engine(model).Next} is prepared, not the song after it";
            (row, var now) = Row("Nowhere Else");
            if (Math.Abs(row.Opacity - 0.45) > 0.01 || Math.Abs(now - y) > 0.01) return $"its title is at {row.Opacity:0.00}, {now - y:0.0} lower";
            var words = shell.NowPlaying.GetVisualDescendants().OfType<TextBlock>().Where(t => t.Text == L.T("Will be skipped") && t.Opacity > 0.99).ToList();
            if (words.Count != 1) return $"\"Will be skipped\" is there {words.Count} times";
            var press = row.FindAncestorOfType<Press>()!;
            var spoken = L.F("Will be skipped: %@", L.T("SoundCloud can't play this song, no copy found elsewhere."));
            if (AutomationProperties.GetName(press) != $"Nowhere Else, {spoken}") return $"TalkBack says \"{AutomationProperties.GetName(press)}\"";
            FlowMarker.Mark = new FlowMark { TrackId = first.Id, NextId = last.Id, Start = 100, End = 111, NextStart = 1, NextEnd = 12, Length = 11, Blend = FlowBlend.Harmonic };
            pump(0.6);
            if (shell.NowPlaying.GetVisualDescendants().OfType<FlowQueueLine>().Count(l => l.IsVisible) != 1) return "the transition's line isn't at the song after it";
            if (kept.Said is not [var said] || said != L.F("Skipped %@: %@", "Nowhere Else", L.T("SoundCloud can't play this song, no copy found elsewhere."))) return $"it said {string.Join(" | ", kept.Said)}";
            if (kept.Toasts[0].Action != L.T("Choose Another Version")) return "the note has no way to another version";
            model.Player.Next();
            pump(0.5);
            if (model.Player.Current?.Id != last.Id) return $"{model.Player.Current?.Title} plays after it";
            return kept.Said.Count == 1 ? null : "it was told twice";

            (TextBlock, double Y) Row(string title) => shell.NowPlaying.GetVisualDescendants().OfType<TextBlock>().First(t => t.Text == title && t.IsEffectivelyVisible) is var t ? (t, t.TranslatePoint(default, shell)!.Value.Y) : default;
        }
        finally
        {
            FlowMarker.Mark = null;
            shell.NowPlaying.Show(false);
            pump(0.4);
        }
    }

    /// <summary>Where songs come from is changed: what was to be skipped is looked at again.</summary>
    private static string? Sources(AppModel model, Action<double> pump)
    {
        using var kept = new Kept(model);
        var (first, broken, last) = (Song("first", ProviderId.YouTubeMusic), FromSoundCloud(model, 2), Song("last", ProviderId.YouTubeMusic));
        ReportingEngine.Broken[broken.Id] = Gone;
        model.SetSource(ProviderId.SoundCloud, SongSource.OwnOnly);
        model.Player.Play([first, broken, last]);
        pump(1);
        if (!model.Player.IsPassedOver(model.Player.UpNext[0].Uid)) return "SoundCloud Only: it isn't skipped";
        if (kept.Said is not [var said] || said != L.F("Skipped %@: %@", broken.DisplayTitle, L.T("SoundCloud can't play this song."))) return $"it said {string.Join(" | ", kept.Said)}";
        model.SetSource(ProviderId.SoundCloud, SongSource.ThenCopy);
        pump(1);
        return model.Player.IsPassedOver(model.Player.UpNext[0].Uid) || SongKey.Of(model.Player.UpNext[0].Track) != broken.Id || model.Player.UpNext[0].Track.Id == broken.Id ? "with a copy allowed it is still skipped" : null;
    }

    /// <summary>A version picked for a song that was to be skipped: it plays in its place, the song that plays isn't
    /// interrupted, and the choice stays for the next time.</summary>
    private static string? Version(AppModel model, Shell shell, Action<double> pump, Action<Task> wait)
    {
        using var kept = new Kept(model);
        var (first, broken, last) = (Song("first", ProviderId.YouTubeMusic), Song("none2", ProviderId.SoundCloud, "Nowhere Else"), Song("last", ProviderId.YouTubeMusic));
        ReportingEngine.Broken[broken.Id] = Gone;
        var picked = model.Providers.OfType<MockProvider>().First(p => p.Id == ProviderId.YouTubeMusic).SampleTracks(1)[0];
        try
        {
            model.Player.Play([first, broken, last]);
            pump(1);
            if (!model.Player.IsPassedOver(model.Player.UpNext[0].Uid)) return "it isn't skipped";
            kept.Toasts[0].Undo!();
            pump(1);
            if (shell.GetVisualDescendants().OfType<GlassMenu>().FirstOrDefault() is not { } menu) return "the note's button opens no menu";
            if (menu.GetVisualDescendants().OfType<TextBlock>().All(t => t.Text != L.T("Version on YouTube Music"))) return "its menu doesn't list versions";
            shell.CloseOverlays();
            pump(0.5);
            wait(model.ChooseStandInAsync(picked, broken));
            pump(0.5);
            var next = model.Player.UpNext[0];
            if (next.Track.Id != picked.Id || model.Player.IsPassedOver(next.Uid) || Engine(model).Next != picked.Id) return "the version picked isn't what is prepared";
            if (model.Player.Current?.Id != first.Id || model.Player.State != PlaybackState.Playing) return "the song that plays was interrupted";
            model.Player.Play([first, broken, last]);
            pump(1);
            if (model.Player.UpNext[0].Track.Id != picked.Id) return "the choice is forgotten the next time";
            // The last one, at its turn: what is picked plays then.
            wait(model.ChooseStandInAsync(null, broken));
            model.Player.Play([broken]);
            pump(1);
            if (model.Player.State != PlaybackState.Failed) return $"alone, the player is {model.Player.State}";
            wait(model.ChooseStandInAsync(picked, broken));
            pump(0.5);
            return model.Player.Current?.Id == picked.Id && model.Player.State == PlaybackState.Playing ? null : $"picked at its turn, the player is {model.Player.State}";
        }
        finally
        {
            model.Choices.Set(null, broken.Id);
            shell.CloseOverlays();
            pump(0.4);
        }
    }

    /// <summary>A menu whose lines take a while says so, then has them; Back from a line's own lines has the header again.</summary>
    private static string? Menu(Shell shell, Action<double> pump)
    {
        try
        {
            var slow = new TaskCompletionSource<IReadOnlyList<MenuLine>>();
            var header = Ui.Text("Test Header");
            _ = Menus.ShowAsync(shell, slow.Task, header);
            pump(0.1);
            if (Texts().Any(t => t == L.T("Loading"))) return "it is there at once";
            pump(0.6);
            if (!Texts().Contains(L.T("Loading"))) return "nothing says that it looks for them";
            var deep = new TaskCompletionSource<IReadOnlyList<MenuLine>>();
            slow.SetResult([new("Test Line", More: () => deep.Task)]);
            pump(0.3);
            if (Texts().Contains(L.T("Loading")) || !Texts().Contains("Test Line") || !Texts().Contains("Test Header")) return $"found, it has {string.Join(", ", Texts())}";
            Line("Test Line").OnTap!();
            pump(0.6);
            if (!Texts().Contains(L.T("Loading"))) return "a line's own lines: nothing says that it looks for them";
            Line("Test Line").OnTap!();
            pump(0.2);
            deep.SetResult([new("Too Late")]);
            pump(0.2);
            return Texts().Contains("Test Header") && !Texts().Contains("Too Late") ? null : $"back, it has {string.Join(", ", Texts())}";
        }
        finally
        {
            shell.CloseOverlays();
            pump(0.4);
        }

        List<string?> Texts() => shell.GetVisualDescendants().OfType<GlassMenu>().SelectMany(m => m.GetVisualDescendants().OfType<TextBlock>()).Select(t => t.Text).ToList();
        Press Line(string text) => shell.GetVisualDescendants().OfType<GlassMenu>().Last().GetVisualDescendants().OfType<Press>().First(p => p.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == text));
    }

    /// <summary>The section on Playback, and the way there from a service's page.</summary>
    private static string? Page(AppModel model, Shell shell, Action<double> pump)
    {
        using var _ = new Kept(model);
        try
        {
            var sheet = new SettingsSheet().To(ProviderId.SoundCloud);
            model.ShowSheet(sheet);
            pump(0.8);
            if (Texts().Any(t => t.Text!.Contains("SoundCloud: "))) return "the service's page still has the old words";
            if (sheet.GetVisualDescendants().OfType<Press>().LastOrDefault(p => AutomationProperties.GetName(p) == L.T("When a Song Can't Play")) is not { } link) return "the service's page has no way there";
            link.OnTap!();
            pump(0.8);
            var head = Texts().First(t => t.Text == L.T("When a Song Can't Play"));
            if (head.TranslatePoint(default, sheet)!.Value.Y is var y && y is < 60 or > 140) return $"the section is at {y:0}";
            foreach (var title in new[] { "Spotify Songs", "SoundCloud Songs", "YouTube Music Songs", "Keep Played Songs" })
                if (Texts().All(t => t.Text != L.T(title))) return $"{title} is missing";
            foreach (var old in new[] { "Play from YouTube Music Instead", "Play from SoundCloud Instead", "SoundCloud: Always Play from YouTube Music" })
                if (Texts().Any(t => t.Text == L.T(old))) return $"{old} is still there";
            model.SetSource(ProviderId.SoundCloud, SongSource.ThenCopy);
            shell.CloseOverlays();
            pump(0.5);
            model.ShowSheet(sheet = new SettingsSheet().ToCantPlay());
            pump(0.8);
            var said = $"{L.T("SoundCloud Songs")}, {L.T("SoundCloud, Then YouTube Music")}";
            if (sheet.GetVisualDescendants().OfType<Press>().All(p => AutomationProperties.GetName(p) != said)) return $"TalkBack doesn't hear \"{said}\"";
            var first = L.F("“Only This Service” is on: songs play from %@ first.", "YouTube Music");
            if (Texts().Any(t => t.Text == first && t.IsEffectivelyVisible)) return "it speaks of Only This Service without it";
            (model.Settings.MainService, model.Settings.OnlyMainService) = (ProviderId.YouTubeMusic.RawValue(), true);
            shell.CloseOverlays();
            pump(0.5);
            model.ShowSheet(sheet = new SettingsSheet().ToCantPlay());
            pump(0.8);
            return Texts().Any(t => t.Text == first && t.IsEffectivelyVisible) ? null : "it doesn't say Only This Service comes first";

            IEnumerable<TextBlock> Texts() => sheet.GetVisualDescendants().OfType<TextBlock>().Where(t => t.Text is not null);
        }
        finally
        {
            shell.CloseOverlays();
            pump(0.5);
        }
    }

    /// <summary>A file saved by older rules with another version of its song: it isn't played, unless it was picked.</summary>
    private static string? Downloads(AppModel model)
    {
        var folder = Directory.CreateTempSubdirectory("songless-versions-").FullName;
        var (one, two, right) = (Song("v1", ProviderId.Spotify, "Night Drive"), Song("v2", ProviderId.Spotify, "Night Drive"), Song("v3", ProviderId.Spotify, "Night Drive"));
        var edit = Song("edit", ProviderId.YouTubeMusic, "Night Drive (8D Audio)");
        var same = Song("same", ProviderId.YouTubeMusic, "Night Drive");
        try
        {
            var store = new DownloadStore(folder);
            foreach (var (song, copy) in new[] { (one, edit), (two, edit), (right, same) })
            {
                File.WriteAllBytes(Path.Combine(folder, song.ProviderID + ".m4a"), [1]);
                store.Save(new DownloadedSong { Track = song, Source = copy, File = song.ProviderID + ".m4a", Bytes = 1, Date = DateTimeOffset.UtcNow });
            }
            model.Choices.Set(edit, two.Id);
            var center = new DownloadCenter(model, folder);
            if (center.IsDownloaded(one) || !center.HoldsAnotherVersion(one) || center.StandInFor(one) is not null) return "the 8D edit still counts as the song";
            if (!center.SavedSongs.Any(s => s.Id == one.Id)) return "its file is gone from the list";
            if (!center.IsDownloaded(two)) return "the version that was picked doesn't count";
            if (!center.IsDownloaded(right)) return "the same recording doesn't count";
            // Another version picked since: the file isn't it.
            model.Choices.Set(edit, right.Id);
            if (center.AudioId(StandIns.StandIn(edit, right)) == same.Id) return "the file plays for another version picked since";
            center.Remove(one);
            return center.HoldsAnotherVersion(one) ? "removed, it is still marked" : null;
        }
        finally
        {
            model.Choices.Set(null, two.Id);
            model.Choices.Set(null, right.Id);
            try { Directory.Delete(folder, true); } catch (IOException) { }
        }
    }

    private static ReportingEngine Engine(AppModel model) => (ReportingEngine)model.Engine;

    /// <summary>The settings as they were, and what is said meanwhile.</summary>
    private sealed class Kept : IDisposable
    {
        private readonly AppModel _model;
        private readonly bool _autoplay;
        private readonly (string, bool, bool?, bool, bool, string, bool) _was;
        public List<Toast> Toasts { get; } = [];
        public List<string> Said => [.. Toasts.Select(t => t.Text)];

        public Kept(AppModel model)
        {
            var s = (_model = model).Settings;
            _was = (s.SpotifyPlayback, s.YouTubeStandIn, s.SoundCloudFallback, s.SoundCloudAlwaysYouTube, s.SoundCloudStandIn, s.MainService, s.OnlyMainService);
            // Songs that come while the queue is looked at would make its rows anew.
            (_autoplay, model.Player.Autoplay) = (model.Player.Autoplay, false);
            model.ToastShown += Toasts.Add;
        }

        public void Dispose()
        {
            _model.ToastShown -= Toasts.Add;
            ReportingEngine.Broken.Clear();
            var s = _model.Settings;
            (s.SpotifyPlayback, s.YouTubeStandIn, s.SoundCloudFallback, s.SoundCloudAlwaysYouTube, s.SoundCloudStandIn, s.MainService, s.OnlyMainService) = _was;
            _model.Player.SourcesChanged();
            _model.Player.Autoplay = _autoplay;
            _model.Player.Pause();
        }
    }
}
