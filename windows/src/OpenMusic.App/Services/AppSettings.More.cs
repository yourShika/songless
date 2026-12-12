using System.Text.Json.Serialization;

namespace OpenMusic.App.Services;

/// <summary>The Recap on Home.</summary>
public sealed partial class AppSettings
{
    public sealed partial class Data
    {
        /// <summary>Home shows the Recap of the last week and month (the iPhone: Stats too).</summary>
        [JsonPropertyName("homeStats")] public bool HomeStats { get; set; } = true;
        /// <summary>The Recaps closed on Home (<see cref="OpenMusic.Core.Library.RecapSpan.Id"/>), the last few.</summary>
        [JsonPropertyName("recapsClosed")] public List<string> RecapsClosed { get; set; } = [];
    }
}
