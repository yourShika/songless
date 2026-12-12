using Microsoft.Win32;
using OpenMusic.Core.Support;

namespace OpenMusic.App.Services;

/// <summary>The Start with Windows entry in this user's registry; demo and isolated runs keep it in memory.</summary>
internal sealed class AutostartRegistry : IAutostartStore
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ApprovedKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";

    private sealed class Memory : IAutostartStore
    {
        public string? Command { get; set; }
        public byte[]? Approval { get; set; }
    }

    private static Autostart? _current;

    /// <summary>This run's entry. A test run never touches the registry.</summary>
    public static Autostart Current => _current ??= new Autostart(
        AppPaths.Isolated || App.Services.Options.IsDemo ? Store : new AutostartRegistry(), Environment.ProcessPath ?? "");

    /// <summary>What test runs use (the self-test sets Task Manager's choice here).</summary>
    public static IAutostartStore Store { get; } = new Memory();

    public string? Command { get => Read(RunKey) as string; set => Write(RunKey, value); }
    public byte[]? Approval { get => Read(ApprovedKey) as byte[]; set => Write(ApprovedKey, value); }

    private static object? Read(string path)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(path);
            return key?.GetValue(Autostart.ValueName);
        }
        catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return null;
        }
    }

    private static void Write(string path, object? value)
    {
        if (value is null)
        {
            using var key = Registry.CurrentUser.OpenSubKey(path, writable: true);
            key?.DeleteValue(Autostart.ValueName, throwOnMissingValue: false);
            return;
        }
        using var made = Registry.CurrentUser.CreateSubKey(path);
        made.SetValue(Autostart.ValueName, value);
    }

    /// <summary>A launch by hand or at sign-in: an entry that points at a Songless that's gone gets this one.</summary>
    public static void Repair()
    {
        try
        {
            if (Current.Repair(File.Exists)) Log.Info("autostart: the entry now points at this copy");
        }
        catch (Exception e)
        {
            Log.Error($"autostart: couldn't repair the entry: {e.GetType().Name}");
        }
    }

    /// <summary><c>--remove-autostart</c>: the uninstaller's call, before any of the app starts.</summary>
    public static void RemoveForUninstall()
    {
        try { new Autostart(new AutostartRegistry(), Environment.ProcessPath ?? "").RemoveOwn(); }
        catch (Exception) { }
    }
}
