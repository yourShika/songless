namespace Songless.Hub;

/// <summary>A file in the hub's data directory is damaged so the hub can't start (<c>hub.json</c>, <c>hub.secret</c>). The
/// file is left as it is; <see cref="Exception.Message"/> says what to do. A damaged <c>library.json</c> doesn't stop the
/// hub: it is set aside and the library starts again.</summary>
public sealed class HubDataException(string path, string message, Exception? inner = null) : Exception(message, inner)
{
    /// <summary>The damaged file.</summary>
    public string FilePath { get; } = path;
}

/// <summary>Another hub (or a restore) works on the data directory. Nothing is damaged, so it is no
/// <see cref="HubDataException"/>: that one tells people to put files back.</summary>
public sealed class HubFolderInUseException(string directory, Exception? inner = null)
    : IOException($"another hub uses this folder ({directory}). Stop it first.", inner);
