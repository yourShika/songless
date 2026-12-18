using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;

namespace OpenMusic.Core.Discord;

/// <summary>What Discord shows of a song. Times are Unix seconds. <paramref name="Line"/>: the lyrics sung now
/// (<see cref="DiscordLyrics"/>), which then stand under the title while the artist moves to the cover's text.</summary>
public sealed record DiscordSong(string Title, string Artist, string? Album, string? Cover, string? Link, double Start, double? End, string? Line = null);

/// <summary>Where the status goes: Discord, or only the log in a test.</summary>
public interface IDiscordStatus : IDisposable
{
    void Pump();
    void Show(DiscordSong song, Action<string?> done);
    void Clear();
}

/// <summary>
/// The few calls of Discord's Social SDK (its C interface, cdiscord.h 1.11) that set a status. No sign-in: with only the
/// application ID set, the SDK talks to the Discord app on this PC or Android phone, which shows the status on the account
/// signed in there. Everything here runs on one thread, which calls <see cref="Pump"/> a few times a second; the answers arrive
/// inside it. Plain .NET, without the app around it, so that it can be run against a stand-in for Discord.
/// <para>The library (discord_partner_sdk) is not in the repository: its license lets it ship inside the app only.</para>
/// </summary>
public sealed unsafe class DiscordSdk : IDiscordStatus
{
    /// <summary>The Songless application at Discord (public, as on the iPhone).</summary>
    public const ulong ApplicationId = 1580950426822647970;
    private const string Library = "discord_partner_sdk";

    /// <summary>Whether this build of the Windows app has the library. (Android's says so itself.)</summary>
    public static bool IsAvailable { get; } = OperatingSystem.IsWindows() && File.Exists(Path.Combine(AppContext.BaseDirectory, Library + ".dll"));

    private Handle* _client;

    public DiscordSdk()
    {
        _client = (Handle*)NativeMemory.AllocZeroed((nuint)sizeof(Handle));
        Discord_Client_Init(_client);
        Discord_Client_SetApplicationId(_client, ApplicationId);
    }

    public void Dispose()
    {
        if (_client is null) return;
        Discord_Client_Drop(_client);
        NativeMemory.Free(_client);
        _client = null;
    }

    public void Pump() => Discord_RunCallbacks();

    /// <summary>Shows the song. <paramref name="done"/>: null, or why it didn't work (no Discord app running, mostly).</summary>
    public void Show(DiscordSong song, Action<string?> done)
    {
        ObjectDisposedException.ThrowIf(_client is null, this);
        Handle activity, times, assets, button;
        Discord_Activity_Init(&activity);
        Discord_Activity_SetType(&activity, 2); // Listening
        var details = 2;
        Discord_Activity_SetStatusDisplayType(&activity, &details); // the title next to the name, as on the iPhone
        // With lyrics the line sung now stands under the title, as Overtone shows it; the artist goes to the cover.
        var state = song.Line is { Length: > 0 } line ? "♪ " + line : song.Artist;
        using (var title = new Text(Clip(song.Title)))
        using (var under = new Text(Clip(state)))
        {
            Discord_Activity_SetDetails(&activity, title.Pointer);
            if (state.Length > 0) Discord_Activity_SetState(&activity, under.Pointer);
        }
        Discord_ActivityTimestamps_Init(&times);
        Discord_ActivityTimestamps_SetStart(&times, (ulong)(Math.Max(0, song.Start) * 1000));
        if (song.End is { } end) Discord_ActivityTimestamps_SetEnd(&times, (ulong)(Math.Max(0, end) * 1000));
        Discord_Activity_SetTimestamps(&activity, &times);
        Discord_ActivityTimestamps_Drop(&times);
        Discord_ActivityAssets_Init(&assets);
        if (IsWeb(song.Cover))
        {
            using var cover = new Text(song.Cover!);
            Discord_ActivityAssets_SetLargeImage(&assets, cover.Pointer);
            // Discord refuses a text of one letter; the title a second time says nothing.
            if (song.Line is { Length: > 0 })
            {
                if (song.Artist.Length >= 2)
                {
                    using var text = new Text(Clip(song.Artist));
                    Discord_ActivityAssets_SetLargeText(&assets, text.Pointer);
                }
            }
            else if (song.Album is { Length: >= 2 } album && album != song.Title)
            {
                using var text = new Text(Clip(album));
                Discord_ActivityAssets_SetLargeText(&assets, text.Pointer);
            }
        }
        Discord_Activity_SetAssets(&activity, &assets);
        Discord_ActivityAssets_Drop(&assets);
        if (IsWeb(song.Link))
        {
            using var label = new Text("Open song");
            using var link = new Text(song.Link!);
            Discord_ActivityButton_Init(&button);
            Discord_ActivityButton_SetLabel(&button, *label.Pointer);
            Discord_ActivityButton_SetUrl(&button, *link.Pointer);
            Discord_Activity_AddButton(&activity, &button);
            Discord_ActivityButton_Drop(&button);
        }
        Discord_Client_UpdateRichPresence(_client, &activity, &Updated, &Forget, (void*)GCHandle.ToIntPtr(GCHandle.Alloc(done)));
        Discord_Activity_Drop(&activity);
    }

    public void Clear()
    {
        if (_client is not null) Discord_Client_ClearRichPresence(_client);
    }

    private static bool IsWeb(string? url) => url?.StartsWith("https://", StringComparison.Ordinal) == true;

    /// <summary>At most 128 characters and, as Discord wants, at least 2.</summary>
    internal static string Clip(string text)
    {
        if (text.Length < 2) return text.PadRight(2);
        if (text.Length <= 128) return text;
        var end = char.IsHighSurrogate(text[126]) ? 126 : 127;
        return text[..end] + "…";
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void Updated(Handle* result, void* user)
    {
        // Nothing may be thrown into native code.
        try
        {
            string? why = null;
            if (Discord_ClientResult_Successful(result) == 0)
            {
                String text;
                Discord_ClientResult_Error(result, &text);
                why = text.Size > 0 ? Encoding.UTF8.GetString(text.Bytes, (int)text.Size) : "unknown";
                if (text.Bytes is not null) Discord_Free(text.Bytes);
            }
            (GCHandle.FromIntPtr((nint)user).Target as Action<string?>)?.Invoke(why);
        }
        catch (Exception e)
        {
            System.Diagnostics.Debug.WriteLine(e);
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void Forget(void* user) => GCHandle.FromIntPtr((nint)user).Free();

    // MARK: The C interface

    /// <summary>Every object of the SDK: one pointer.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct Handle
    {
        public void* Opaque;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct String
    {
        public byte* Bytes;
        public nuint Size;
    }

    /// <summary>A text for the length of a call (the SDK copies what it keeps).</summary>
    private sealed class Text : IDisposable
    {
        private readonly String* _value;

        public Text(string text)
        {
            var bytes = Encoding.UTF8.GetBytes(text);
            _value = (String*)NativeMemory.Alloc((nuint)(sizeof(String) + bytes.Length + 1));
            var at = (byte*)(_value + 1);
            bytes.CopyTo(new Span<byte>(at, bytes.Length));
            at[bytes.Length] = 0;
            _value->Bytes = at;
            _value->Size = (nuint)bytes.Length;
        }

        public String* Pointer => _value;

        public void Dispose() => NativeMemory.Free(_value);
    }

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern void Discord_RunCallbacks();
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern void Discord_Free(void* pointer);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern void Discord_Client_Init(Handle* self);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern void Discord_Client_Drop(Handle* self);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern void Discord_Client_SetApplicationId(Handle* self, ulong id);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern void Discord_Client_ClearRichPresence(Handle* self);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern void Discord_Client_UpdateRichPresence(Handle* self, Handle* activity, delegate* unmanaged[Cdecl]<Handle*, void*, void> done,
        delegate* unmanaged[Cdecl]<void*, void> free, void* user);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern byte Discord_ClientResult_Successful(Handle* self);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern void Discord_ClientResult_Error(Handle* self, String* value);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern void Discord_Activity_Init(Handle* self);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern void Discord_Activity_Drop(Handle* self);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern void Discord_Activity_SetType(Handle* self, int type);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern void Discord_Activity_SetStatusDisplayType(Handle* self, int* type);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern void Discord_Activity_SetDetails(Handle* self, String* value);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern void Discord_Activity_SetState(Handle* self, String* value);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern void Discord_Activity_SetTimestamps(Handle* self, Handle* times);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern void Discord_Activity_SetAssets(Handle* self, Handle* assets);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern void Discord_Activity_AddButton(Handle* self, Handle* button);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern void Discord_ActivityTimestamps_Init(Handle* self);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern void Discord_ActivityTimestamps_Drop(Handle* self);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern void Discord_ActivityTimestamps_SetStart(Handle* self, ulong value);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern void Discord_ActivityTimestamps_SetEnd(Handle* self, ulong value);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern void Discord_ActivityAssets_Init(Handle* self);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern void Discord_ActivityAssets_Drop(Handle* self);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern void Discord_ActivityAssets_SetLargeImage(Handle* self, String* value);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern void Discord_ActivityAssets_SetLargeText(Handle* self, String* value);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern void Discord_ActivityButton_Init(Handle* self);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern void Discord_ActivityButton_Drop(Handle* self);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern void Discord_ActivityButton_SetLabel(Handle* self, String value);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern void Discord_ActivityButton_SetUrl(Handle* self, String value);
}
