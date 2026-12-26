using Avalonia.Controls;
using Avalonia.Input.TextInput;
using Avalonia.Media;
using Songless.Hub.Client;
using Songless.Mobile.Devices;
using H = Songless.Hub.Protocol;

namespace Songless.Mobile.Pages;

/// <summary>
/// Settings › Devices &amp; Hub › Songless Server (HubServerPage.swift): signing in to the listener's own server, and once
/// signed in how it stands and the way out.
/// <para>The password goes only to an address where a hub was found, with a certificate the phone trusts or a fingerprint the
/// listener compared. It stays in the page until it was sent, and nowhere else.</para>
/// </summary>
public sealed partial class SettingsSheet
{
    private const string OnlySyncs = "Away from home, your server only syncs. At home you can play on your other devices again.";

    /// <summary>What is typed, and what came of it.</summary>
    internal sealed class SignInForm
    {
        public string Address = "", Name = "", Password = "";
        /// <summary>Found, and waits for the listener to compare its fingerprint.</summary>
        public HubSignIn.Place? Place;
        public string? Failure;
        public bool Busy;
        /// <summary>The page it is typed on. Left, nothing is sent any more.</summary>
        public Action<Stack>? Page;
        public readonly CancellationTokenSource Stop = new();
        public bool IsComplete => Address.Trim().Length > 0 && Name.Trim().Length > 0 && Password.Length > 0;
    }

    public SettingsSheet ToServer() => ToServer(new SignInForm());

    internal SettingsSheet ToServer(SignInForm form)
    {
        form.Page = into => ServerPage(into, form);
        DetachedFromVisualTree += (_, _) => form.Stop.Cancel();
        Open(L.T("Songless Server"), form.Page);
        return this;
    }

    /// <summary>On top of Devices &amp; Hub. Signed in it is the page's head, with how the connection stands.</summary>
    private void ServerRow(Stack into)
    {
        var hub = Model.Hub;
        var title = L.T("Songless Server");
        if (!hub.IsSignedIn)
        {
            Section(into, null, hub.WasSignedIn ? hub.EndedReason : null, Tile(title, "externaldrive.fill", Look.Tint("teal"), null, () => ToServer()));
            return;
        }
        Section(into, null, null, new RowPress
        {
            OnTap = () => ToServer(),
            Child = Ui.Row(14, ServerTile(48), Ui.Column(3, Ui.Text(title, Style.Headline), ConnectionLine()).Grow(), Ui.Icon("chevron.right", 14, Look.Tertiary)).Pad(16, 14, 16, 14),
        }.Named(title));
    }

    private static Control ServerTile(double size) => Parts.ColorTile("externaldrive.fill", Look.Tint("teal"), size);

    private static string? SyncedText() => SyncedAt() is { } at ? at.ToString(at.Date == DateTime.Today ? "t" : "g", L.Culture) : null;
    private static DateTime? SyncedAt() => Model.Hub.LastSynced?.LocalDateTime;

    private static string ServerShown()
    {
        var hub = Model.Hub;
        return $"{hub.Account}|{hub.IsPaired}|{hub.HubName}|{hub.State}|{hub.IsReplaced}|{hub.IsLibraryOnly}|{hub.ServerHost}|{hub.WasSignedIn}|{hub.IsSwitching}|{SyncedText()}|{string.Join(',', hub.Devices.Select(d => d.Name))}";
    }

    private void ServerPage(Stack into, SignInForm form)
    {
        Follow(into, ServerShown);
        if (Model.Hub.IsSignedIn) SignedIn(into);
        else SignedOut(into, form);
    }

    // MARK: Signed in

    private static void SignedIn(Stack into)
    {
        var hub = Model.Hub;
        Section(into, null, null,
            Ui.Row(16, Ui.Text(L.T("Status")).Grow(), ConnectionLine()).Frame(height: 52).PadX(16),
            hub.ServerHost is { } host ? Value(L.T("Address"), host) : null,
            Value(L.T("Username"), hub.Account ?? ""),
            // In large type the day alone has room, today the time.
            Ui.Row(16, Ui.Text(L.T("Last Synced")), new Shortened(SyncedText() ?? L.T("Not yet"), SyncedAt() is { } at ? at.ToString(at.Date == DateTime.Today ? "t" : "d", L.Culture) : L.T("Not yet")).Grow()).Frame(height: 52).PadX(16));
        if (hub.Devices is { Count: > 0 } devices)
            Section(into, L.T("Devices"), null, [.. devices.OrderBy(d => d.Id == hub.DeviceId ? 0 : 1).Select(d =>
                Ui.Row(12, new Panel { Width = 34, Children = { Ui.Icon(DeviceSymbol(d.Kind), 23, Look.Label).Center() } }, Ui.Text(d.Id == hub.DeviceId ? L.T("This phone") : d.Name).Grow()).Frame(height: 52).PadX(16))]);
        Section(into, null, null, Link(L.T("Sign Out"), () => Ask.Show(L.F("Sign out of %@?", L.T("Songless Server")), L.T("Everything on this device stays here. It syncs again once you sign in."),
            (L.T("Sign Out"), true, () => _ = hub.ForgetAsync(removeFromHub: true)), (L.T("Cancel"), false, null)), Look.Red));
    }

    // MARK: Signing in

    private void SignedOut(Stack into, SignInForm form)
    {
        var hub = Model.Hub;
        if (hub.WasSignedIn && hub.EndedReason is { } ended) Section(into, null, null, Alert(ended));
        Section(into, null, null, Ui.Column(12, ServerTile(48).Leading(),
            Ui.Text(L.T("Keeps your playlists the same on all devices, even with your PC off."), Style.Subheadline, Look.Secondary, lines: 6)).Pad(16, 18, 16, 16));

        // One begun on this page before it was left goes on too.
        var busy = form.Busy || hub.IsSwitching;
        var address = Typed("songless.example.org", form.Address, TextInputContentType.Url, busy).Named(L.T("Address"));
        var name = Typed(L.T("Username"), form.Name, TextInputContentType.Normal, busy).Named(L.T("Username"));
        var password = Typed(L.T("Password"), form.Password, TextInputContentType.Password, busy).Named(L.T("Password"));
        password.PasswordChar = '•';
        TextInputOptions.SetIsSensitive(password, true);
        TextInputOptions.SetReturnKeyType(password, TextInputReturnKeyType.Go);
        Section(into, L.T("Address"), null, Submits(address, () => name.Focus()));
        Section(into, null, null, Submits(name, () => password.Focus()), Submits(password, () =>
        {
            // The password goes to a place with its own certificate only by the button.
            if (form.Place is null) SignIn(form);
            else Unfocus();
        }));

        if (hub.IsPaired) Section(into, null, null, Alert(L.F("This replaces the pairing with %@.", hub.HubName)));
        var print = new Stack();
        if (form.Place?.Pin is { } pin) Print(print, pin);
        into.Children.Add(print);

        var plain = Act(L.T("Sign In"), null, () => SignIn(form), form.IsComplete && !busy, busy);
        var confirms = Act(L.T("Fingerprint Matches, Sign In"), null, () => SignIn(form), form.IsComplete && !busy, busy);
        void Changed()
        {
            plain.IsEnabled = confirms.IsEnabled = form.IsComplete && !busy;
            (plain.IsVisible, confirms.IsVisible, print.IsVisible) = (form.Place is null, form.Place is not null, form.Place is not null);
        }
        Changed();
        address.TextChanged += (_, _) =>
        {
            if ((address.Text ?? "") == form.Address) return;
            // The fingerprint was another address's.
            (form.Address, form.Place) = (address.Text ?? "", null);
            Changed();
        };
        name.TextChanged += (_, _) => { form.Name = name.Text ?? ""; Changed(); };
        password.TextChanged += (_, _) => { form.Password = password.Text ?? ""; Changed(); };
        Section(into, null, L.T("Playlists, folders, listening, transitions and song settings are synced. Song files and your other sign-ins stay on this device."),
            new Panel { Children = { plain, confirms } }, form.Failure is { } failure ? Alert(failure) : null);
    }

    private static Field Typed(string placeholder, string text, TextInputContentType type, bool busy)
    {
        var field = Line(placeholder, text);
        field.IsEnabled = !busy;
        TextInputOptions.SetContentType(field, type);
        TextInputOptions.SetAutoCapitalization(field, false);
        TextInputOptions.SetShowSuggestions(field, false);
        TextInputOptions.SetReturnKeyType(field, TextInputReturnKeyType.Next);
        return field;
    }

    private bool IsUp(SignInForm form) => _pages[^1].Fill == form.Page && !form.Stop.IsCancellationRequested;

    private async void SignIn(SignInForm form)
    {
        if (form.Busy || !form.IsComplete) return;
        Unfocus();
        (form.Busy, form.Failure) = (true, null);
        Write();
        var done = false;
        try
        {
            if (form.Place is null)
            {
                var place = await Task.Run(() => HubSignIn.FindAsync(form.Address, form.Stop.Token));
                if (!IsUp(form)) return;
                form.Place = place;
                // Its own certificate: the listener compares the fingerprint first.
                if (place.Pin is not null) return;
            }
            try { done = await Model.Hub.SignInAsync(form.Place, form.Name, form.Password); }
            finally { form.Password = ""; }
        }
        catch (OperationCanceledException) { }
        catch (Exception e)
        {
            form.Failure = HubService.ExplainSignIn(e);
            // The place is still good for another password; anything else is looked for anew.
            if (e is not HubException { Code: H.ErrorCodes.InvalidCredentials or H.ErrorCodes.RateLimited }) form.Place = null;
        }
        finally
        {
            form.Busy = false;
            // Without a fingerprint to confirm, the next tap finds the hub again.
            if (form.Place?.Pin is null) form.Place = null;
            if (IsUp(form)) Write();
            // The page is gone: it says so wherever the listener is now.
            else if (form.Failure is { } failure) Model.Show(failure, "exclamationmark.triangle");
        }
        if (!done) return;
        form.Place = null;
        Model.Show(L.T("Signed in"), "checkmark.circle.fill");
        Haptics.Success();
    }
}
