using System.Runtime.InteropServices;
using Windows.ApplicationModel.DataTransfer;

namespace OpenMusic.App.Services;

/// <summary>Windows' share sheet (Share… on the iPhone) for some text, on the main window. Unpackaged apps reach it
/// through <c>IDataTransferManagerInterop</c>.</summary>
public static class ShareSheet
{
    [ComImport, Guid("3A3DCD6C-3EAB-43DC-BCDE-45671CE800C8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDataTransferManagerInterop
    {
        IntPtr GetForWindow(IntPtr appWindow, ref Guid riid);
        void ShowShareUIForWindow(IntPtr appWindow);
    }

    private static readonly Guid DataTransferManagerIid = new(0xa5caee9b, 0x8708, 0x49d1, 0x8d, 0x36, 0x67, 0xd2, 0x5a, 0x8d, 0xa0, 0x0c);
    private static (string Title, string Text)? _pending;
    private static bool _hooked;

    public static void Show(string title, string text)
    {
        if (App.MainWindow is not { } window) return;
        try
        {
            var hwnd = window.Hwnd;
            var interop = DataTransferManager.As<IDataTransferManagerInterop>();
            var iid = DataTransferManagerIid;
            var manager = WinRT.MarshalInterface<DataTransferManager>.FromAbi(interop.GetForWindow(hwnd, ref iid));
            _pending = (title, text);
            if (!_hooked)
            {
                manager.DataRequested += (_, e) =>
                {
                    if (_pending is not { } p) return;
                    e.Request.Data.Properties.Title = p.Title;
                    e.Request.Data.SetText(p.Text);
                };
                _hooked = true;
            }
            interop.ShowShareUIForWindow(hwnd);
        }
        catch (Exception e)
        {
            // The text is on the clipboard already.
            Log.Info($"share: no share sheet ({e.GetType().Name})");
        }
    }
}
