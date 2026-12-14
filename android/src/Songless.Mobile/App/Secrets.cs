using System.Text;
using System.Text.Json.Nodes;
using OpenMusic.Core;
using OpenMusic.Providers.SoundCloud;
using OpenMusic.Providers.Spotify;
using OpenMusic.Providers.YouTube.Auth;

namespace Songless.Mobile.App;

/// <summary>Small files sealed with the phone's key store: the sign-ins.</summary>
public sealed class SecretStore(string directory, Func<byte[], byte[]> seal, Func<byte[], byte[]> unseal) : ISecretProtector
{
    private readonly Lock _lock = new();

    public byte[] Protect(byte[] plaintext) => seal(plaintext);
    public byte[] Unprotect(byte[] ciphertext) => unseal(ciphertext);

    public byte[]? Read(string name)
    {
        lock (_lock)
        {
            try
            {
                var path = Path.Combine(directory, name + ".sealed");
                return File.Exists(path) ? unseal(File.ReadAllBytes(path)) : null;
            }
            catch (Exception e)
            {
                Log.Error("secret " + name, e);
                return null;
            }
        }
    }

    public bool Write(string name, byte[]? data)
    {
        lock (_lock)
        {
            try
            {
                var path = Path.Combine(directory, name + ".sealed");
                if (data is null)
                {
                    File.Delete(path);
                    return true;
                }
                Directory.CreateDirectory(directory);
                File.WriteAllBytes(path + ".tmp", seal(data));
                File.Move(path + ".tmp", path, true);
                return true;
            }
            catch (Exception e)
            {
                Log.Error("secret " + name, e);
                return false;
            }
        }
    }

    public AccountInfo? ReadAccount(string name)
    {
        if (Read(name) is not { Length: > 0 } bytes) return null;
        try
        {
            var o = JsonNode.Parse(bytes)!.AsObject();
            return new AccountInfo((string?)o["name"] ?? "", Uri.TryCreate((string?)o["avatar"], UriKind.Absolute, out var u) ? u : null,
                (string?)o["detail"], (string?)o["id"]);
        }
        catch (Exception e) when (e is System.Text.Json.JsonException or InvalidOperationException)
        {
            return null;
        }
    }

    public void WriteAccount(string name, AccountInfo? a) => Write(name, a is null ? null : Encoding.UTF8.GetBytes(new JsonObject
    {
        ["name"] = a.Name, ["avatar"] = a.Avatar?.AbsoluteUri, ["detail"] = a.Detail, ["id"] = a.Id,
    }.ToJsonString()));
}

internal sealed class SoundCloudSecrets(SecretStore secrets) : ISoundCloudCredentialStore
{
    public string? LoadToken() => secrets.Read("soundcloud") is { Length: > 0 } b ? Encoding.UTF8.GetString(b) : null;
    public bool SaveToken(string? token) => secrets.Write("soundcloud", token is null ? null : Encoding.UTF8.GetBytes(token));
    public AccountInfo? LoadAccount() => secrets.ReadAccount("soundcloud-account");
    public void SaveAccount(AccountInfo? account) => secrets.WriteAccount("soundcloud-account", account);
    public string? LoadClientId() => secrets.Read("soundcloud-clientid") is { Length: > 0 } b ? Encoding.UTF8.GetString(b) : null;
    public void SaveClientId(string clientId) => secrets.Write("soundcloud-clientid", Encoding.UTF8.GetBytes(clientId));
}

internal sealed class SpotifySecrets(SecretStore secrets) : ISpotifyTokenStore
{
    public SpotifyToken? Load() => secrets.Read("spotify") is { Length: > 0 } b ? SpotifyToken.FromJson(b) : null;
    public bool Save(SpotifyToken? token) => secrets.Write("spotify", token?.ToJson());
    public AccountInfo? LoadAccount() => secrets.ReadAccount("spotify-account");
    public void SaveAccount(AccountInfo? account) => secrets.WriteAccount("spotify-account", account);
}

/// <summary>Hands each song to its service's stream lookup, so one engine plays them all.</summary>
public sealed partial class Streams : IStreamResolver
{
    private readonly Dictionary<ProviderId, IStreamResolver> _byService = [];
    public IStreamResolver? Fallback { get; set; }

    public Streams With(ProviderId id, IStreamResolver resolver)
    {
        _byService[id] = resolver;
        return this;
    }

    public async Task<PlayableStream> ResolveStreamAsync(Track track, bool forceRefresh, CancellationToken ct)
    {
        if (SavedOr(track, forceRefresh) is { } saved) return saved;
        if (!forceRefresh && Elsewhere is { } ask && await ask(track, ct) is { } there) return there;
        return await (_byService.GetValueOrDefault(track.Provider) ?? Fallback ?? throw ProviderException.Unplayable(L.F("%@ can't play here.", track.Provider.DisplayName())))
            .ResolveStreamAsync(track, forceRefresh, ct);
    }
}
