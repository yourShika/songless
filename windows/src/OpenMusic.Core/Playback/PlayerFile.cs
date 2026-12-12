using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using OpenMusic.Core.Support;

namespace OpenMusic.Core;

/// <summary>A small JSON file the player keeps beside its queue (the earlier queues, each song's tempo and its own start and
/// end): read at launch, written off the UI thread, always the newest state last (<see cref="JsonFileStore{T}"/> keeps a
/// damaged file and goes back to the last good one).</summary>
internal sealed class PlayerFile<T> where T : class
{
    private readonly JsonFileStore<T> _file;
    private readonly Func<T, byte[]> _encode;
    /// <summary>What is taken out on purpose doesn't stay in the .bak either.</summary>
    private readonly bool _alsoAsBackup;
    private readonly Lock _lock = new();
    private Task _saving = Task.CompletedTask;

    /// <param name="type">From <see cref="PlayerFilesJson.Swift"/>.</param>
    /// <param name="check">Returns the value, or throws when something in it is missing.</param>
    public PlayerFile(string path, JsonTypeInfo<T> type, Func<T, T>? check = null)
        : this(path, bytes =>
        {
            var value = JsonSerializer.Deserialize(bytes, type) ?? throw new JsonException("empty");
            return check is null ? value : check(value);
        }, value => System.Text.Encoding.UTF8.GetBytes(OpenMusicJson.SwiftEscapes(JsonSerializer.Serialize(value, type))), alsoAsBackup: true)
    {
    }

    public PlayerFile(string path, Func<byte[], T> decode, Func<T, byte[]> encode, bool alsoAsBackup = false)
    {
        _file = new JsonFileStore<T>(path, decode);
        _encode = encode;
        _alsoAsBackup = alsoAsBackup;
    }

    public JsonFileProblem? Problem => _file.Problem;

    public T? Load() => _file.Load();

    /// <summary>Saves <paramref name="value"/> in the background. The caller doesn't change it afterwards.</summary>
    public void Save(T value)
    {
        lock (_lock)
        {
            _saving = _saving.ContinueWith(_ =>
            {
                try
                {
                    _file.Save(_encode(value), _alsoAsBackup);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                }
            }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
        }
    }

    /// <summary>Waits for the saves already started.</summary>
    public void Flush()
    {
        Task saving;
        lock (_lock) saving = _saving;
        saving.Wait(TimeSpan.FromSeconds(5));
    }
}

/// <summary>Source-generated metadata for the player's small files, in the Swift app's format.</summary>
[JsonSourceGenerationOptions(
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    Converters = [typeof(UppercaseGuidConverter)])]
[JsonSerializable(typeof(List<EarlierQueue>))]
internal sealed partial class PlayerFilesJson : JsonSerializerContext
{
    private static PlayerFilesJson? _swift;

    /// <summary>The context that doesn't escape what Swift leaves as it is (see <see cref="OpenMusicJsonContext.Swift"/>).</summary>
    public static PlayerFilesJson Swift => _swift ??= new PlayerFilesJson(new JsonSerializerOptions(Default.Options) { Encoder = OpenMusicJson.Encoder });
}
