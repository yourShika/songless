using System.Security.Cryptography;
using System.Text;

namespace OpenMusic.LocalApi;

public enum LocalAccess { None, View, Control }

/// <summary>The two keys: one may only look (the overlay's), one may also control. Kept apart from the settings, as
/// secrets are.</summary>
public sealed record LocalTokens(string Control, string View)
{
    public static LocalTokens Create() => new("c-" + Random(), "v-" + Random());

    private static string Random() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(24)).Replace('+', '-').Replace('/', '_');

    public LocalAccess AccessOf(string? token)
    {
        // Both are compared, each in constant time.
        var control = Same(token, Control);
        var view = Same(token, View);
        return control ? LocalAccess.Control : view ? LocalAccess.View : LocalAccess.None;
    }

    private static bool Same(string? given, string known) =>
        known.Length > 0 && CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(given ?? ""), Encoding.UTF8.GetBytes(known));

    public byte[] Encode() => Encoding.UTF8.GetBytes($"{Control}\n{View}");

    public static LocalTokens? Decode(byte[]? data) =>
        data is not null && Encoding.UTF8.GetString(data).Split('\n') is [{ Length: > 20 } control, { Length: > 20 } view] ? new(control, view) : null;

    /// <summary>Never in a log or a message by accident.</summary>
    public override string ToString() => nameof(LocalTokens);
}
