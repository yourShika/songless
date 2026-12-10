using System.Text.Json;
using OpenMusic.Core;
using OpenMusic.Providers.Spotify;

namespace OpenMusic.App.Services;

/// <summary>The Spotify sign-in on this PC: the token (with the Client ID that issued it) and its account, each a
/// DPAPI-protected file in the secrets folder (only this Windows account can read them).</summary>
public sealed class SpotifyTokenStore(DpapiSecretStore secrets) : ISpotifyTokenStore
{
    private const string TokenName = "spotify";
    private const string AccountName = "spotify-account";

    public SpotifyToken? Load() => secrets.Read(TokenName) is { Length: > 0 } b ? SpotifyToken.FromJson(b) : null;

    public bool Save(SpotifyToken? token) => secrets.Write(TokenName, token?.ToJson());

    public AccountInfo? LoadAccount()
    {
        if (secrets.Read(AccountName) is not { Length: > 0 } b) return null;
        try
        {
            using var doc = JsonDocument.Parse(b);
            var r = doc.RootElement;
            return new AccountInfo(r.GetProperty("name").GetString() ?? "Spotify",
                r.TryGetProperty("avatar", out var a) && a.GetString() is { } s && Uri.TryCreate(s, UriKind.Absolute, out var u) ? u : null,
                r.TryGetProperty("detail", out var d) ? d.GetString() : null,
                r.TryGetProperty("id", out var i) ? i.GetString() : null);
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            return null;
        }
    }

    public void SaveAccount(AccountInfo? account)
    {
        if (account is null)
        {
            secrets.Write(AccountName, null);
            return;
        }
        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream))
        {
            w.WriteStartObject();
            w.WriteString("name", account.Name);
            if (account.Avatar is { } avatar) w.WriteString("avatar", avatar.ToString());
            if (account.Detail is { } detail) w.WriteString("detail", detail);
            if (account.Id is { } id) w.WriteString("id", id);
            w.WriteEndObject();
        }
        secrets.Write(AccountName, stream.ToArray());
    }
}
