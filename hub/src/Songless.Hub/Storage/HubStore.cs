using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Songless.Hub.Protocol;

namespace Songless.Hub.Storage;

/// <summary>A paired device as stored on disk. The token itself is never stored, only its keyed hash.</summary>
internal sealed class DeviceRecord
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Kind { get; set; } = DeviceKinds.Other;
    public string? Model { get; set; }
    public string? AppVersion { get; set; }
    public string TokenHash { get; set; } = "";
    public long PairedAt { get; set; }
    public long LastSeenAt { get; set; }
    /// <summary>The account it signed in with; null for a device paired by code.</summary>
    public string? AccountId { get; set; }
    /// <summary>Its installation (<see cref="DeviceInfo.InstallId"/>): signing in again takes this entry.</summary>
    public string? InstallId { get; set; }
}

/// <summary>The hub's account. The password is kept as a hash only (<see cref="Accounts.PasswordHash"/>).</summary>
internal sealed class AccountRecord
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Salt { get; set; } = "";
    public int Iterations { get; set; }
    public string Hash { get; set; } = "";
    public long CreatedAt { get; set; }
    public long PasswordChangedAt { get; set; }
}

internal sealed class HubFile
{
    public int Version { get; set; } = 1;
    public string HubId { get; set; } = "";
    public string Name { get; set; } = "";
    /// <summary>The hub that wrote the file (<see cref="Engine.HubEngine.Build"/>): another one backs it up before it writes it again.</summary>
    public string? SavedBy { get; set; }
    public List<DeviceRecord> Devices { get; set; } = [];
    /// <summary>One at most for now; null when there is none.</summary>
    public List<AccountRecord>? Accounts { get; set; }
}

/// <summary>
/// The data directory: <c>hub.secret</c> (32 random bytes, base64; made on first run), <c>hub.json</c> (hub id, name,
/// devices with hashed tokens) and, with self-signed TLS, <c>tls.pfx</c>. Files are written atomically and, on Unix,
/// readable by the owner only.
/// </summary>
internal sealed class HubStore
{
    public const string SecretFile = "hub.secret";
    public const string StateFile = "hub.json";
    public const string RuntimeFile = "runtime.json";

    private readonly byte[] _secret;

    public string Directory { get; }
    public HubFile Data { get; }

    private HubStore(string directory, byte[] secret, HubFile data)
    {
        Directory = directory;
        _secret = secret;
        Data = data;
    }

    public static HubStore Open(string directory, string? name)
    {
        directory = Path.GetFullPath(directory);
        CreatePrivateDirectory(directory);
        var secret = LoadOrCreateSecret(directory);
        var path = Path.Combine(directory, StateFile);
        HubFile data;
        if (File.Exists(path))
        {
            // Not started over: an empty hub.json would undo every pairing. The file stays as it is for whoever repairs it.
            try
            {
                data = JsonSerializer.Deserialize(File.ReadAllText(path), StoreJsonContext.Default.HubFile)
                       ?? throw new JsonException("it holds null");
            }
            catch (JsonException e)
            {
                throw new HubDataException(path, $"{path} is damaged and can't be read ({e.Message}). The hub doesn't start and leaves the file as it is: "
                    + "put back a copy from a backup, or move the file away to start a new hub, with which every device then pairs again.", e);
            }
        }
        else
        {
            data = new HubFile { HubId = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16)) };
        }
        // A configured name always wins; otherwise keep the stored one, or make one up on first run.
        if (!string.IsNullOrWhiteSpace(name)) data.Name = name.Trim();
        else if (string.IsNullOrWhiteSpace(data.Name)) data.Name = DefaultName();
        var store = new HubStore(directory, secret, data);
        store.Save();
        return store;
    }

    private static string DefaultName()
    {
        var machine = Environment.MachineName;
        return string.IsNullOrWhiteSpace(machine) ? "Songless Hub" : $"Songless Hub ({machine})";
    }

    /// <summary>Hex HMAC-SHA256 of a token under the hub secret. What is stored instead of the token.</summary>
    public string HashToken(string token) =>
        Convert.ToHexStringLower(HMACSHA256.HashData(_secret, Encoding.UTF8.GetBytes("songless.token.v1:" + token)));

    /// <summary>The key the local admin endpoints take (the CLI derives it from the same secret file).</summary>
    public string AdminKey => DeriveAdminKey(_secret);

    /// <summary>A password for the self-signed certificate's PKCS#12 file.</summary>
    public string CertificatePassword => DeriveCertificatePassword(_secret);

    public static string DeriveCertificatePassword(byte[] secret) =>
        Convert.ToBase64String(HMACSHA256.HashData(secret, "songless.tls.v1"u8));

    public static string DeriveAdminKey(byte[] secret) =>
        Base64Url(HMACSHA256.HashData(secret, "songless.admin.v1"u8));

    public static byte[] ReadSecret(string directory) =>
        Convert.FromBase64String(File.ReadAllText(Path.Combine(Path.GetFullPath(directory), SecretFile)).Trim());

    public void Save()
    {
        Data.SavedBy = Engine.HubEngine.Build;
        WritePrivateFile(Path.Combine(Directory, StateFile), JsonSerializer.Serialize(Data, StoreJsonContext.Default.HubFile));
    }

    public static string Base64Url(ReadOnlySpan<byte> bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    /// <summary>The bytes in a <c>hub.secret</c>; null when it is damaged.</summary>
    internal static byte[]? ParseSecret(string text)
    {
        try
        {
            return Convert.FromBase64String(text.Trim()) is { Length: >= 32 } secret ? secret : null;
        }
        catch (FormatException)
        {
            return null;
        }
    }

    private static byte[] LoadOrCreateSecret(string directory)
    {
        var path = Path.Combine(directory, SecretFile);
        if (File.Exists(path))
        {
            if (ParseSecret(File.ReadAllText(path)) is not { } secret)
                throw new HubDataException(path, $"{path} is damaged and can't be read. The hub doesn't start and leaves the file as it is: put back a copy "
                    + "from a backup, or move the whole data directory away to start a new hub, with which every device then pairs again.");
            return secret;
        }
        var created = RandomNumberGenerator.GetBytes(32);
        WritePrivateFile(path, Convert.ToBase64String(created) + "\n");
        return created;
    }

    internal static void CreatePrivateDirectory(string directory)
    {
        if (System.IO.Directory.Exists(directory)) return;
        if (OperatingSystem.IsWindows()) System.IO.Directory.CreateDirectory(directory);
        else System.IO.Directory.CreateDirectory(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    /// <summary>Opens a file for writing, for the owner only on Unix.</summary>
    internal static FileStream OpenPrivateFile(string path, FileMode mode, int bufferSize = 4096)
    {
        var options = new FileStreamOptions { Mode = mode, Access = FileAccess.Write, Share = FileShare.None, BufferSize = bufferSize };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        return new FileStream(path, options);
    }

    /// <summary>Writes to a temporary file (owner-only on Unix) and renames it over the target. When that fails, the temporary
    /// file goes again: on a full disk it would keep the last of the room.</summary>
    internal static void WritePrivateFile(string path, string contents) => WritePrivateFile(path, Encoding.UTF8.GetBytes(contents));

    internal static void WritePrivateFile(string path, byte[] contents) => WritePrivateFile(path, stream => stream.Write(contents));

    internal static void WritePrivateFile(string path, Action<Stream> write)
    {
        var temp = path + ".tmp";
        try
        {
            using (var stream = OpenPrivateFile(temp, FileMode.Create))
            {
                write(stream);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temp, path, overwrite: true);
        }
        catch
        {
            try
            {
                File.Delete(temp);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // What went wrong first is what counts.
            }
            throw;
        }
    }
}

[JsonSourceGenerationOptions(JsonSerializerDefaults.Web, WriteIndented = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(HubFile))]
[JsonSerializable(typeof(SonglessHub.RuntimeInfo))]
internal sealed partial class StoreJsonContext : JsonSerializerContext;
