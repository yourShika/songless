using System.Runtime.InteropServices;
using OpenMusic.Core.Support;

namespace OpenMusic.App.Interop;

/// <summary>
/// The taskbar jump list (ICustomDestinationList): Play/Pause, Next, Previous and Search as tasks, and the listener's
/// recent Songless playlists. Each entry starts Songless with <c>--jump …</c> (<see cref="JumpCommand"/>); a second
/// launch hands that to the running app. The list is kept by Windows, so isolated, demo and snapshot runs never write
/// it (the caller checks).
/// </summary>
internal static class JumpList
{
    public sealed record Entry(string Title, JumpCommand Command, string? Description = null);

    /// <summary>Replaces the jump list. Errors (no shell, Explorer restarting) are logged and ignored.</summary>
    public static void Set(IReadOnlyList<Entry> tasks, string playlistsCategory, IReadOnlyList<Entry> playlists)
    {
        var exe = Environment.ProcessPath;
        if (exe is null) return;
        var icon = Path.Combine(AppContext.BaseDirectory, "Assets", "Songless.ico");
        try
        {
            var list = (ICustomDestinationList)new DestinationList();
            list.SetAppID(AppIdentity.AppUserModelId);
            var iid = typeof(IObjectArray).GUID;
            var hr = list.BeginList(out _, ref iid, out _);
            if (hr < 0) return;
            try
            {
                if (playlists.Count > 0)
                {
                    var category = (IObjectCollection)new EnumerableObjectCollection();
                    foreach (var p in playlists) category.AddObject(Link(exe, icon, p));
                    // Fails when the user turned off recent items in jump lists: the tasks still go in.
                    _ = list.AppendCategory(playlistsCategory, (IObjectArray)category);
                }
                var collection = (IObjectCollection)new EnumerableObjectCollection();
                foreach (var t in tasks) collection.AddObject(Link(exe, icon, t));
                hr = list.AddUserTasks((IObjectArray)collection);
                if (hr < 0) Services.Log.Info($"jump list: tasks refused (0x{hr:X8})");
                list.CommitList();
            }
            catch
            {
                list.AbortList();
                throw;
            }
        }
        catch (Exception e)
        {
            Services.Log.Error($"jump list: {e.GetType().Name}: {e.Message}");
        }
    }

    private static IShellLinkW Link(string exe, string icon, Entry entry)
    {
        var link = (IShellLinkW)new CShellLink();
        link.SetPath(exe);
        link.SetArguments(entry.Command.Arguments);
        link.SetWorkingDirectory(Path.GetDirectoryName(exe)!);
        if (File.Exists(icon)) link.SetIconLocation(icon, 0);
        link.SetDescription(entry.Description ?? entry.Title);
        // The jump list shows the link's title property, not its description.
        var store = (IPropertyStore)link;
        var key = new PropertyKey { FormatId = new Guid("F29F85E0-4FF9-1068-AB91-08002B27B3D9"), PropertyId = 2 };
        var value = new PropVariant { VarType = 31 /* VT_LPWSTR */, Pointer = Marshal.StringToCoTaskMemUni(entry.Title) };
        try
        {
            store.SetValue(ref key, ref value);
            store.Commit();
        }
        finally
        {
            Marshal.FreeCoTaskMem(value.Pointer);
        }
        return link;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct PropertyKey
    {
        public Guid FormatId;
        public uint PropertyId;
    }

    [StructLayout(LayoutKind.Explicit, Size = 24)]
    private struct PropVariant
    {
        [FieldOffset(0)] public ushort VarType;
        [FieldOffset(8)] public IntPtr Pointer;
    }

    [ComImport, Guid("77f10cf0-3db5-4966-b520-b7c54fd35ed6"), ClassInterface(ClassInterfaceType.None)]
    private class DestinationList;

    [ComImport, Guid("2d3468c1-36a7-43b6-ac24-d3f02fd9607a"), ClassInterface(ClassInterfaceType.None)]
    private class EnumerableObjectCollection;

    [ComImport, Guid("00021401-0000-0000-C000-000000000046"), ClassInterface(ClassInterfaceType.None)]
    private class CShellLink;

    [ComImport, Guid("6332debf-87b5-4670-90c0-5e57b408a49e"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ICustomDestinationList
    {
        void SetAppID([MarshalAs(UnmanagedType.LPWStr)] string appId);
        [PreserveSig] int BeginList(out uint minSlots, ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out object removed);
        [PreserveSig] int AppendCategory([MarshalAs(UnmanagedType.LPWStr)] string category, [MarshalAs(UnmanagedType.Interface)] IObjectArray items);
        void AppendKnownCategory(int category);
        [PreserveSig] int AddUserTasks([MarshalAs(UnmanagedType.Interface)] IObjectArray tasks);
        void CommitList();
        void GetRemovedDestinations(ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out object removed);
        void DeleteList([MarshalAs(UnmanagedType.LPWStr)] string appId);
        void AbortList();
    }

    [ComImport, Guid("92CA9DCD-5622-4bba-A805-5E9F541BD8C9"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IObjectArray
    {
        void GetCount(out uint count);
        void GetAt(uint index, ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out object item);
    }

    [ComImport, Guid("5632b1a4-e38a-400a-928a-d4cd63230295"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IObjectCollection
    {
        // IObjectArray
        void GetCount(out uint count);
        void GetAt(uint index, ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out object item);
        // IObjectCollection
        void AddObject([MarshalAs(UnmanagedType.Interface)] object item);
        void AddFromArray([MarshalAs(UnmanagedType.Interface)] IObjectArray items);
        void RemoveObjectAt(uint index);
        void Clear();
    }

    [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 1)] char[] file, int cch, IntPtr findData, uint flags);
        void GetIDList(out IntPtr idl);
        void SetIDList(IntPtr idl);
        void GetDescription([Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 1)] char[] name, int cch);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string name);
        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 1)] char[] dir, int cch);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string dir);
        void GetArguments([Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 1)] char[] args, int cch);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string args);
        void GetHotkey(out short hotkey);
        void SetHotkey(short hotkey);
        void GetShowCmd(out int showCmd);
        void SetShowCmd(int showCmd);
        void GetIconLocation([Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 1)] char[] iconPath, int cch, out int icon);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string iconPath, int icon);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string path, uint reserved);
        void Resolve(IntPtr hwnd, uint flags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string file);
    }

    [ComImport, Guid("886d8eeb-8cf2-4446-8d02-cdba1dbdcf99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        void GetCount(out uint count);
        void GetAt(uint index, out PropertyKey key);
        void GetValue(ref PropertyKey key, out PropVariant value);
        void SetValue(ref PropertyKey key, ref PropVariant value);
        void Commit();
    }
}
