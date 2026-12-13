using OpenMusic.Core.Support;

namespace Songless.Mobile.App;

public sealed partial class Updates
{
    /// <summary>The versions GitHub told of last, newest first, for What's New.</summary>
    public IReadOnlyList<UpdateRelease> Known { get; internal set; } = [];

    public async Task<IReadOnlyList<UpdateRelease>> LoadKnownAsync()
    {
        if (!model.IsDemo || TestFeed is not null) await CheckAsync();
        return Known;
    }
}
