using System.Text.Json;

namespace OpenMusic.Providers.Spotify;

/// <summary>Small JsonElement readers: nothing depends on reflection (the app is trimmed).</summary>
internal static class J
{
    public static JsonElement? Prop(this JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind != JsonValueKind.Null ? v : null;

    public static string? Str(this JsonElement e, string name) => e.Prop(name) is { ValueKind: JsonValueKind.String } v ? v.GetString() : null;

    public static int? Int(this JsonElement e, string name) =>
        e.Prop(name) is { ValueKind: JsonValueKind.Number } v && v.TryGetInt64(out var n) ? (int)Math.Clamp(n, int.MinValue, int.MaxValue) : null;

    public static bool? Bool(this JsonElement e, string name) => e.Prop(name) switch
    {
        { ValueKind: JsonValueKind.True } => true,
        { ValueKind: JsonValueKind.False } => false,
        _ => null,
    };

    public static string? Id(this JsonElement e, string name = "id") => e.Prop(name) switch
    {
        { ValueKind: JsonValueKind.Number } v => v.GetRawText(),
        { ValueKind: JsonValueKind.String } v => v.GetString(),
        _ => null,
    };

    /// <summary>An array's elements that <paramref name="read"/> takes; odd ones (a new kind in a mixed list) are left out.</summary>
    public static List<T> Lossy<T>(this JsonElement? array, Func<JsonElement, T?> read) where T : class
    {
        var list = new List<T>();
        if (array is not { ValueKind: JsonValueKind.Array } a) return list;
        foreach (var item in a.EnumerateArray())
        {
            try
            {
                if (read(item) is { } v) list.Add(v);
            }
            catch (Exception e) when (e is InvalidOperationException or FormatException)
            {
                // Skipped.
            }
        }
        return list;
    }
}
