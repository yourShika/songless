using System.Globalization;
using System.Text.Json;
using OpenMusic.Core;
using OpenMusic.Core.Support;

namespace OpenMusic.LocalApi;

/// <summary>
/// A command of the local interface: everything the <c>songless://</c> links know, under the same names and parameters,
/// and what only makes sense here: <c>seek?seconds=|by=</c>, <c>like?on=1|0|toggle</c>, <c>volume?level=|by=</c>, <c>mute?on=</c>.
/// </summary>
public abstract record LocalCommand
{
    public sealed record Link(SonglessCommand Command) : LocalCommand;
    public sealed record SeekTo(double Seconds) : LocalCommand;
    public sealed record SeekBy(double Seconds) : LocalCommand;
    /// <summary>Null switches over.</summary>
    public sealed record SetLiked(bool? On) : LocalCommand;
    /// <summary>0…1.</summary>
    public sealed record SetVolume(double Level) : LocalCommand;
    /// <summary>-1…1.</summary>
    public sealed record VolumeBy(double Change) : LocalCommand;
    /// <summary>Null switches over.</summary>
    public sealed record Mute(bool? On) : LocalCommand;

    /// <summary>Every command's name (docs/local-api.md describes them).</summary>
    public static IReadOnlyList<string> Names { get; } =
    [
        "play", "pause", "resume", "toggle", "playpause", "next", "previous", "back", "seek", "like", "volume", "mute", "shuffle", "repeat",
        "flow", "private", "sleep", "radio", "liked", "downloads", "playlist", "mix", "open", "search",
    ];

    public static bool IsKnown(string name) => Names.Contains(name.ToLowerInvariant());

    /// <summary>The command, or null when it's unknown or a parameter is missing or makes no sense.</summary>
    public static LocalCommand? Parse(string name, IReadOnlyDictionary<string, string> query)
    {
        string Text(string key) => (query.GetValueOrDefault(key) ?? "").Trim();
        switch (name.ToLowerInvariant())
        {
            case "seek":
                if (Number(Text("seconds")) is { } to) return to >= 0 ? new SeekTo(to) : null;
                return Number(Text("by")) is { } by ? new SeekBy(by) : null;
            case "like" when Text("on") is { Length: > 0 } on:
                return on.Equals("toggle", StringComparison.OrdinalIgnoreCase) ? new SetLiked(null) : Switch(on) is { } liked ? new SetLiked(liked) : null;
            case "volume" when Text("by") is { Length: > 0 } step:
                return Number(step.TrimEnd('%')) is { } change ? new VolumeBy(Math.Clamp(change, -100, 100) / 100) : null;
            case "volume":
                return Number(Text("level").TrimEnd('%')) is { } level ? new SetVolume(Math.Clamp(level, 0, 100) / 100) : null;
            case "mute":
                if (Text("on") is not { Length: > 0 } mute) return new Mute(null);
                return Switch(mute) is { } muted ? new Mute(muted) : null;
            default:
                // Read as the link it would be, so both always know the same.
                var link = $"{ProductInfo.UrlScheme}://{name}?" + string.Join('&', query.Select(p => $"{Uri.EscapeDataString(p.Key)}={Uri.EscapeDataString(p.Value)}"));
                return IsKnown(name) && SonglessCommand.Parse(new Uri(link)) is { } command ? new Link(command) : null;
        }
    }

    private static bool? Switch(string text) => text.ToLowerInvariant() switch
    {
        "1" or "true" or "yes" or "on" => true,
        "0" or "false" or "no" or "off" => false,
        _ => null,
    };

    private static double? Number(string text) =>
        double.TryParse(text, NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var value) && double.IsFinite(value) ? value : null;

    /// <summary>Reads {"command": "volume", "level": 40, "id": "7"}: the values as a link would have them. Null when it
    /// isn't an object with a command.</summary>
    internal static (string Name, Dictionary<string, string> Query, string? Id)? FromJson(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 4 });
            if (document.RootElement.ValueKind != JsonValueKind.Object) return null;
            var query = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var property in document.RootElement.EnumerateObject())
            {
                var value = property.Value.ValueKind switch
                {
                    JsonValueKind.String => property.Value.GetString(),
                    JsonValueKind.Number => property.Value.GetRawText(),
                    JsonValueKind.True => "1",
                    JsonValueKind.False => "0",
                    _ => null,
                };
                if (value is not null) query[property.Name] = value;
            }
            if (!query.Remove("command", out var name) || name.Length == 0) return null;
            query.Remove("id", out var id);
            return (name, query, id);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
