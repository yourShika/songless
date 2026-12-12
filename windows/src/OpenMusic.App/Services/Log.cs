namespace OpenMusic.App.Services;

/// <summary>A plain text log at %LOCALAPPDATA%\Songless\logs\songless.log (rotated at 1 MB; a demo run's own --data-dir has its own), for debugging over SSH.
/// Never log tokens, cookies, pairing codes or account data.</summary>
public static class Log
{
    private static readonly Lock Gate = new();
    public static string Path { get; } = System.IO.Path.Combine(AppPaths.Root, "logs", "songless.log");

    public static void Info(string message) => Write("INFO", message);

    public static void Error(string message, Exception? e = null) => Write("ERROR", e is null ? message : $"{message}: {e}");

    /// <summary>Strips anything shaped like a secret (<see cref="OpenMusic.Core.Support.LogRedaction"/>).</summary>
    public static string Redact(string text) => OpenMusic.Core.Support.LogRedaction.Redact(text);

    private static void Write(string level, string message)
    {
        message = Redact(message);
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
                var info = new FileInfo(Path);
                if (info.Exists && info.Length > 1_000_000) File.Move(Path, Path + ".1", overwrite: true);
                File.AppendAllText(Path, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {level} {message}{Environment.NewLine}");
            }
        }
        catch (IOException)
        {
        }
    }
}
