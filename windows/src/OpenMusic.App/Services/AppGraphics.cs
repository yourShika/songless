using System.Runtime.InteropServices;
using Microsoft.Win32;
using OpenMusic.Core;
using OpenMusic.Core.Support;

namespace OpenMusic.App.Services;

/// <summary>Which graphics card draws Songless, or the processor (<see cref="GraphicsPreference"/>): the entry Windows
/// keeps for this program, and the cards in this PC.</summary>
public static unsafe partial class AppGraphics
{
    /// <summary>The pick this run started with: another one counts from the next start.</summary>
    public static string Started { get; private set; } = GraphicsPreference.Automatic;

    public static bool OnProcessor => Started == GraphicsCard.Processor.ToString();

    /// <summary>Called first thing, before anything draws.</summary>
    public static void Remember() => Started = Pick;

    public static string Pick
    {
        get
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(GraphicsPreference.Key);
                return GraphicsPreference.Pick(Environment.ProcessPath is { } exe ? key?.GetValue(exe) as string : null);
            }
            catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException)
            {
                return GraphicsPreference.Automatic;
            }
        }
    }

    /// <summary>False when Windows doesn't let it be written.</summary>
    public static bool Set(string pick)
    {
        if (Environment.ProcessPath is not { } exe) return false;
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(GraphicsPreference.Key);
            if (GraphicsPreference.With(key.GetValue(exe) as string, pick) is { } entry) key.SetValue(exe, entry);
            else key.DeleteValue(exe, throwOnMissingValue: false);
            Log.Info($"graphics: from the next start {(pick.Length == 0 ? "as Windows decides" : pick)}");
            return true;
        }
        catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            Log.Error("graphics: the pick couldn't be written", e);
            return false;
        }
    }

    /// <summary>The cards in this PC by name, without Windows' own renderer; two of the same model once (Windows can't
    /// tell them apart either).</summary>
    public static IReadOnlyList<(GraphicsCard Card, string Name)> Cards()
    {
        var cards = new List<(GraphicsCard, string)>();
        var id = new Guid("770aae78-f26f-4dba-a829-253c83d1b387"); // IDXGIFactory1
        if (CreateDXGIFactory1(&id, out var factory) < 0) return cards;
        try
        {
            for (uint i = 0; ; i++)
            {
                nint adapter;
                // IDXGIFactory1::EnumAdapters1
                if (((delegate* unmanaged[Stdcall]<nint, uint, nint*, int>)(*(nint**)factory)[12])(factory, i, &adapter) < 0) break;
                AdapterDescription about;
                // IDXGIAdapter1::GetDesc1
                var known = ((delegate* unmanaged[Stdcall]<nint, AdapterDescription*, int>)(*(nint**)adapter)[10])(adapter, &about) >= 0;
                Marshal.Release(adapter);
                const uint software = 2;
                if (!known || (about.Flags & software) != 0) continue;
                var card = new GraphicsCard(about.Vendor, about.Device, about.Subsystem);
                if (card != GraphicsCard.Processor && !cards.Any(c => c.Item1 == card)) cards.Add((card, new string(about.Name).Trim()));
            }
        }
        finally
        {
            Marshal.Release(factory);
        }
        // Windows lists the picked one first: by name they stay where they are.
        return [.. cards.OrderBy(c => c.Item2, StringComparer.CurrentCultureIgnoreCase)];
    }

    [LibraryImport("dxgi.dll")]
    private static partial int CreateDXGIFactory1(Guid* id, out nint factory);

    /// <summary>DXGI_ADAPTER_DESC1.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct AdapterDescription
    {
        public fixed char Name[128];
        public uint Vendor, Device, Subsystem, Revision;
        public nuint VideoMemory, SystemMemory, SharedMemory;
        public long Id;
        public uint Flags;
    }
}
