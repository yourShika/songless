namespace Songless.Hub.Storage;

/// <summary>Holds <c>hub.lock</c> in the data directory open for itself alone, so no second hub and no restore works on the same
/// files, not from another container either.</summary>
internal sealed class DataFolderLock : IDisposable
{
    public const string FileName = "hub.lock";
    private readonly FileStream _file;

    private DataFolderLock(FileStream file) => _file = file;

    public static DataFolderLock Take(string directory)
    {
        directory = Path.GetFullPath(directory);
        HubStore.CreatePrivateDirectory(directory);
        var path = Path.Combine(directory, FileName);
        var options = new FileStreamOptions { Mode = FileMode.OpenOrCreate, Access = FileAccess.ReadWrite, Share = FileShare.None };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        try
        {
            return new DataFolderLock(new FileStream(path, options));
        }
        catch (IOException e)
        {
            throw new HubDataException(path, $"another hub uses this folder ({directory}). Stop it first.", e);
        }
    }

    public void Dispose() => _file.Dispose();
}
