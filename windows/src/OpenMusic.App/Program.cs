using OpenMusic.App.Services;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.Windows.AppLifecycle;

namespace OpenMusic.App;

/// <summary>
/// The entry point (XAML's generated Main is off): one Songless at a time. A second launch, and a <c>songless://</c> link the
/// browser opens (the Google sign-in coming back), is handed to the running instance, which brings its window forward.
/// Demo and snapshot runs don't take part, so they can run beside a normal one.
/// </summary>
public static class Program
{
    public const string InstanceKey = "Songless.Main";

    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Contains(OpenMusic.Core.Support.Autostart.RemoveFlag))
        {
            AutostartRegistry.RemoveForUninstall();
            return 0;
        }
        AppGraphics.Remember();
        WinRT.ComWrappersSupport.InitializeComWrappers();
        var isolated = args.Any(a => a is "--demo" or "--snapshot");
        if (!isolated)
        {
            for (var attempt = 1; ; attempt++)
            {
                var main = AppInstance.FindOrRegisterForKey(InstanceKey);
                if (main.IsCurrent)
                {
                    main.Activated += (_, e) => App.OnRedirected(e);
                    break;
                }
                var handed = HandTo(main);
                if (handed == Handover.Done) return 0;
                // A redirect that failed outright: the running one may have just quit, so look again once (this start
                // then becomes the running one). One that hangs, or fails twice, is told to the listener.
                if (handed == Handover.Failed && attempt == 1) continue;
                ShowNotResponding();
                return 1;
            }
        }
        Application.Start(callback =>
        {
            var context = new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread());
            SynchronizationContext.SetSynchronizationContext(context);
            new App();
        });
        return 0;
    }

    private enum Handover { Done, Hung, Failed }

    /// <summary>Hands this start (or link) to the running instance. Off the STA thread: redirecting waits on a
    /// cross-process call. A running Songless that doesn't answer within 10 s is hung (a launch that fails before its
    /// window shows ends its process, App.StartupFailed, so this is a rare one).</summary>
    private static Handover HandTo(AppInstance main)
    {
        try
        {
            var activation = AppInstance.GetCurrent().GetActivatedEventArgs();
            if (Task.Run(() => main.RedirectActivationToAsync(activation).AsTask()).Wait(TimeSpan.FromSeconds(10))) return Handover.Done;
            Log.Error($"the running {OpenMusic.Core.ProductInfo.Name} didn't take this start within 10 s");
            return Handover.Hung;
        }
        catch (Exception e)
        {
            Log.Error($"couldn't hand this start to the running {OpenMusic.Core.ProductInfo.Name}", e is AggregateException { InnerException: { } inner } ? inner : e);
            return Handover.Failed;
        }
    }

    /// <summary>The running instance didn't take this start: a plain message box (no XAML in this process), in the
    /// language picked in Settings, so a click on the shortcut never seems to do nothing.</summary>
    private static void ShowNotResponding()
    {
        try
        {
            string language = "";
            try { language = new AppSettings(Path.Combine(AppPaths.Root, "settings.json")).Values.Language; } catch (Exception) { }
            Strings.Apply(language);
            var name = OpenMusic.Core.ProductInfo.Name;
            var text = Strings.F("{0} is already running but not responding. End it in Task Manager and start it again.", name);
            Interop.Native.MessageBox(IntPtr.Zero, text, name, Interop.Native.MB_OK | Interop.Native.MB_ICONERROR | Interop.Native.MB_SETFOREGROUND);
        }
        catch (Exception) { }
    }

    /// <summary>Registers <c>songless:</c> for this user (HKCU) to open this exe, so the browser can hand sign-ins back.</summary>
    public static void RegisterUrlScheme()
    {
        try
        {
            var exe = Environment.ProcessPath;
            if (exe is null) return;
            using var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey($@"Software\Classes\{OpenMusic.Core.ProductInfo.UrlScheme}");
            var command = $"\"{exe}\" \"%1\"";
            using var open = key.CreateSubKey(@"shell\open\command");
            if (open.GetValue(null) as string == command) return;
            key.SetValue(null, $"URL:{OpenMusic.Core.ProductInfo.Name}");
            key.SetValue("URL Protocol", "");
            using (var icon = key.CreateSubKey("DefaultIcon")) icon.SetValue(null, $"\"{exe}\",0");
            open.SetValue(null, command);
            Log.Info($"registered the {OpenMusic.Core.ProductInfo.UrlScheme}: URL scheme for this user");
        }
        catch (Exception e)
        {
            Log.Error($"couldn't register the {OpenMusic.Core.ProductInfo.UrlScheme}: URL scheme: {e.GetType().Name}");
        }
    }
}
