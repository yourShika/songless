using OpenMusic.Core;
using OpenMusic.Core.Library;

namespace Songless.Mobile.App;

public sealed partial class AppModel
{
    /// <summary>For screenshots and tests: a smart playlist, a linked one, a folder, pins and a deleted one.</summary>
    private void SeedLists(IReadOnlyList<Track> songs)
    {
        var rules = new SmartRules { Rules = [SmartRule.Of(SmartKind.Played) with { Days = 30, Count = 2 }], Limit = 25 };
        var smart = Mixes.Create("On Repeat", songs.Take(8));
        _ = Smart.SetAsync(smart.Id, rules);
        var linked = Mixes.Create("New Music Friday", songs.Skip(4).Take(14));
        SharedRecords.Get(PlaylistLink.Shared).Set(OpenMusic.Core.Library.SharedRecords.MixId(linked.Id), new PlaylistLink
        {
            Source = new LinkSource { Provider = ProviderId.YouTubeMusic.RawValue(), Id = "demo", Title = "New Music Friday" },
            Checked = DateTimeOffset.Now.AddMinutes(-12).ToUnixTimeMilliseconds(), Gone = [.. songs.Skip(5).Take(3).Select(t => t.Id)],
        }, byHand: true);
        var gym = Mixes.Create("Gym", songs.Skip(2).Take(11));
        var road = Mixes.Create("Road Trip", songs.Skip(9).Take(6));
        Mixes.SetPinned(Mixes.All[0].Id, true);
        if (Folders.Create("Summer") is { } summer)
        {
            Folders.Put([PlaylistRef.Mix(gym.Id), PlaylistRef.Mix(road.Id)], summer.Id);
            Settings.OpenFolders.Add(summer.Id);
        }
        Folders.Create("Work");
        Mixes.Delete(Mixes.Create("Old Favorites", songs.Take(10)).Id);
    }
}
