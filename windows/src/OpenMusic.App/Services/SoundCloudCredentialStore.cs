using System.Text;
using System.Text.Json;
using OpenMusic.Core;
using OpenMusic.Providers.SoundCloud;

namespace OpenMusic.App.Services;

/// <summary>The SoundCloud sign-in on this PC: the web session's token and its account, each a DPAPI-protected file in
/// the secrets folder (only this Windows account can read them). The client_id read from soundcloud.com is no secret
/// but lives there too, so everything SoundCloud keeps is in one place.</summary>
public sealed class SoundCloudCredentialStore(DpapiSecretStore secrets) : ISoundCloudCredentialStore
{
    private const string TokenName = "soundcloud";
    private const string AccountName = "soundcloud-account";
    private const string ClientIdName = "soundcloud-clientid";

    public string? LoadToken() => secrets.Read(TokenName) is { Length: > 0 } b ? Encoding.UTF8.GetString(b) : null;

    public bool SaveToken(string? token) => secrets.Write(TokenName, token is null ? null : Encoding.UTF8.GetBytes(token));

    public AccountInfo? LoadAccount()
    {
        if (secrets.Read(AccountName) is not { Length: > 0 } b) return null;
        try
        {
            using var doc = JsonDocument.Parse(b);
            var r = doc.RootElement;
            return new AccountInfo(r.GetProperty("name").GetString() ?? "SoundCloud",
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

    public string? LoadClientId() => secrets.Read(ClientIdName) is { Length: > 0 } b ? Encoding.UTF8.GetString(b) : null;

    public void SaveClientId(string clientId) => secrets.Write(ClientIdName, Encoding.UTF8.GetBytes(clientId));
}
