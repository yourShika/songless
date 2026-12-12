#if DEBUG
namespace OpenMusic.App.Services;

/// <summary>The self-test's commands for backups, playlist files and imports (demo runs, no file pickers):
/// <c>autobackup &lt;folder&gt;|off|run</c> switches the weekly backup on into a folder, off, or makes one now.</summary>
internal static class SelfTestImports
{
    public static async Task<bool> Run(string command, string arg)
    {
        switch (command)
        {
            case "autobackup":
                if (arg == "off") AutoBackup.TurnOff();
                else if (arg == "run") await AutoBackup.RunAsync();
                else await AutoBackup.TurnOnAsync(arg);
                Log.Info($"selftest: autobackup problem {AutoBackup.Problem ?? "none"}, last {AutoBackup.Last:O}");
                return true;
            default:
                return false;
        }
    }
}
#endif
