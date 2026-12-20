using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Songless.Hub;
using Songless.Hub.Hosting;
using Songless.Hub.Party;
using Songless.Hub.Protocol;

return await Cli.RunAsync(args);

internal static class Cli
{
    private const string Usage = """
        Songless Hub: lets your Songless devices see and control each other. No accounts, no cloud.

        Usage:
          Songless.Hub.Server [run] [options]   Run the hub (the default command).
          Songless.Hub.Server pair [--data DIR]         Make a one-time pairing code on the running hub.
          Songless.Hub.Server devices [--data DIR]      List paired devices.
          Songless.Hub.Server remove ID [--data DIR]    Remove a device and revoke its token.
          Songless.Hub.Server info [--data DIR]         Hub id, name and certificate pin.

        Options for run (each also from an environment variable):
          --data DIR          Data directory (hub.json, hub.secret, tls.pfx).   SONGLESS_HUB_DATA   default ./data
          --port N            TCP port.                                           SONGLESS_HUB_PORT   default 7843
          --bind ADDR         * (all), localhost, or an IP such as 127.0.0.1.     SONGLESS_HUB_BIND   default *
          --tls MODE          none | self-signed | PATH.pfx                       SONGLESS_HUB_TLS    default none
          --tls-password PW   Password of PATH.pfx.                               SONGLESS_HUB_TLS_PASSWORD
          --name NAME         Hub name shown on devices.                          SONGLESS_HUB_NAME
          --public-url URL    URL devices use (put into pairing links).           SONGLESS_HUB_PUBLIC_URL
          --away-url URL      URL devices use away from home, such as the         SONGLESS_HUB_AWAY_URL
                              machine's Tailscale address (default: found itself).
          --trusted-proxy IP  A reverse proxy whose X-Forwarded-For is trusted (repeatable; loopback always is).
                                                                                  SONGLESS_HUB_TRUSTED_PROXIES (comma-separated)
          --no-mdns           Don't advertise _songless._tcp on the LAN.          SONGLESS_HUB_MDNS=0
          --no-party          No party pages for guests (an iPhone can't open a party then).
                                                                                  SONGLESS_HUB_PARTY=0 (in a container it is
                                                                                  off until set to 1)
          --party-port N      TCP port of a party's page, open only while one runs (default 7847, the next four if taken).
                                                                                  SONGLESS_HUB_PARTY_PORT
          --log-level LEVEL   Information (default), Debug, Warning.             SONGLESS_HUB_LOG_LEVEL
        """;

    public static async Task<int> RunAsync(string[] args)
    {
        var list = args.ToList();
        var command = list.Count > 0 && !list[0].StartsWith('-') ? list[0] : "run";
        if (list.Count > 0 && list[0] == command) list.RemoveAt(0);
        try
        {
            return command switch
            {
                "run" => await RunHubAsync(list),
                "pair" => await PairAsync(list),
                "devices" => await DevicesAsync(list),
                "remove" => await RemoveAsync(list),
                "info" => Info(list),
                "help" or "--help" or "-h" => PrintUsage(0),
                _ => PrintUsage(2),
            };
        }
        catch (UsageException e)
        {
            Console.Error.WriteLine(e.Message);
            return PrintUsage(2);
        }
        catch (CliError e)
        {
            Console.Error.WriteLine(e.Message);
            return 1;
        }
        catch (HttpRequestException e)
        {
            Console.Error.WriteLine($"Couldn't reach the running hub: {e.Message}");
            return 1;
        }
    }

    private static int PrintUsage(int code)
    {
        (code == 0 ? Console.Out : Console.Error).WriteLine(Usage);
        return code;
    }

    private sealed class UsageException(string message) : Exception(message);

    private sealed class CliError(string message) : Exception(message);

    private static string? Option(List<string> args, string name, string? environment = null)
    {
        var index = args.IndexOf(name);
        if (index >= 0)
        {
            if (index + 1 >= args.Count) throw new UsageException($"{name} needs a value");
            var value = args[index + 1];
            args.RemoveRange(index, 2);
            return value;
        }
        return environment is null ? null : Environment.GetEnvironmentVariable(environment) is { Length: > 0 } env ? env : null;
    }

    private static bool Flag(List<string> args, string name)
    {
        var found = args.Remove(name);
        return found;
    }

    private static string DataDirectory(List<string> args) => Option(args, "--data", "SONGLESS_HUB_DATA") ?? "data";

    private static async Task<int> RunHubAsync(List<string> args)
    {
        var options = new HubOptions
        {
            DataDirectory = DataDirectory(args),
            Port = int.Parse(Option(args, "--port", "SONGLESS_HUB_PORT") ?? HubProtocol.DefaultPort.ToString(System.Globalization.CultureInfo.InvariantCulture), System.Globalization.CultureInfo.InvariantCulture),
            BindAddress = Option(args, "--bind", "SONGLESS_HUB_BIND") ?? "*",
            Name = Option(args, "--name", "SONGLESS_HUB_NAME"),
        };
        var tls = Option(args, "--tls", "SONGLESS_HUB_TLS") ?? "none";
        options.Tls = tls switch
        {
            "none" or "off" => HubTlsMode.None,
            "self-signed" or "selfsigned" => HubTlsMode.SelfSigned,
            _ => HubTlsMode.Certificate,
        };
        if (options.Tls == HubTlsMode.Certificate)
        {
            options.CertificatePath = tls;
            options.CertificatePassword = Option(args, "--tls-password", "SONGLESS_HUB_TLS_PASSWORD");
        }
        if (Option(args, "--public-url", "SONGLESS_HUB_PUBLIC_URL") is { } url)
            options.PublicUrl = Uri.TryCreate(url, UriKind.Absolute, out var parsed) ? parsed : throw new UsageException($"--public-url: {url} isn't an absolute URL");
        if (Option(args, "--away-url", "SONGLESS_HUB_AWAY_URL") is { } awayUrl)
            options.AwayUrl = Uri.TryCreate(awayUrl, UriKind.Absolute, out var parsedAway) ? parsedAway : throw new UsageException($"--away-url: {awayUrl} isn't an absolute URL");
        while (Option(args, "--trusted-proxy") is { } proxy) options.TrustedProxies.Add(IPAddress.Parse(proxy));
        if (Environment.GetEnvironmentVariable("SONGLESS_HUB_TRUSTED_PROXIES") is { Length: > 0 } proxies)
            foreach (var proxy in proxies.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)) options.TrustedProxies.Add(IPAddress.Parse(proxy));
        options.Mdns = !Flag(args, "--no-mdns") && Environment.GetEnvironmentVariable("SONGLESS_HUB_MDNS") is not ("0" or "false");
        var partySetting = Environment.GetEnvironmentVariable("SONGLESS_HUB_PARTY");
        options.Party = !Flag(args, "--no-party") && partySetting is not ("0" or "false");
        // The .NET images set it.
        options.InContainer = Environment.GetEnvironmentVariable("DOTNET_RUNNING_IN_CONTAINER") is "1" or "true";
        var noParty = options is { Party: true, InContainer: true } ? PartyContainer.WhyNot(partySetting, options.PublicUrl) : null;
        if (noParty is not null) options.Party = false;
        if (Option(args, "--party-port", "SONGLESS_HUB_PARTY_PORT") is { } partyPort)
            options.PartyPort = int.TryParse(partyPort, System.Globalization.CultureInfo.InvariantCulture, out var number) && number is > 0 and <= 65535 ? number : throw new UsageException($"--party-port: {partyPort} isn't a port");
        var level = Enum.TryParse<LogLevel>(Option(args, "--log-level", "SONGLESS_HUB_LOG_LEVEL") ?? "Information", true, out var parsedLevel) ? parsedLevel : LogLevel.Information;
        if (args.Count > 0) throw new UsageException($"unknown argument: {args[0]}");

        using var loggerFactory = LoggerFactory.Create(builder => builder
            .SetMinimumLevel(level)
            .AddFilter("Microsoft", LogLevel.Warning)
            .AddSimpleConsole(console =>
            {
                console.SingleLine = true;
                console.TimestampFormat = "yyyy-MM-dd HH:mm:ss ";
            }));
        if (noParty is not null) loggerFactory.CreateLogger("Songless.Hub.Party").LogInformation("{Why}", noParty);
        SonglessHub hub;
        try
        {
            hub = await SonglessHub.StartAsync(options, loggerFactory);
        }
        catch (IOException e) when (e.InnerException is Microsoft.AspNetCore.Connections.AddressInUseException)
        {
            Console.Error.WriteLine($"Port {options.Port} is already in use. Is the hub already running? Pick another with --port.");
            return 1;
        }
        catch (HubDataException e)
        {
            Console.Error.WriteLine(e.Message);
            return 1;
        }
        await using var _ = hub;

        using var stop = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            stop.Cancel();
        };
        using var sigterm = System.Runtime.InteropServices.PosixSignalRegistration.Create(System.Runtime.InteropServices.PosixSignal.SIGTERM, context =>
        {
            context.Cancel = true;
            stop.Cancel();
        });
        try
        {
            await Task.Delay(Timeout.Infinite, stop.Token);
        }
        catch (OperationCanceledException)
        {
        }
        await hub.StopAsync();
        return 0;
    }

    // -------------------------------------------------------------------------------------------------------------
    // Admin commands: talk to the running hub over loopback with the key derived from hub.secret.

    private static async Task<int> PairAsync(List<string> args)
    {
        using var admin = Admin.Open(DataDirectory(args));
        using var response = await admin.Http.PostAsync(admin.Url(HubProtocol.AdminPairingCodePath), null);
        if (!await admin.CheckAsync(response)) return 1;
        var code = await response.Content.ReadFromJsonAsync<PairingCodeData>(HubProtocol.Json);
        if (code is null) return 1;
        var expires = DateTimeOffset.FromUnixTimeMilliseconds(code.ExpiresAt).ToLocalTime();
        Console.WriteLine($"Pairing code: {PairingCodes.Format(code.Code)}   (one use, valid until {expires:HH:mm:ss})");
        if (code.HubUrl is not null) Console.WriteLine($"Hub address:  {code.HubUrl}");
        if (code.Fingerprint is not null) Console.WriteLine($"Certificate:  {Fingerprints.Short(code.Fingerprint)}   (pin {code.Fingerprint})");
        if (code.Uri is not null) Console.WriteLine($"Link:         {code.Uri}");
        return 0;
    }

    private static async Task<int> DevicesAsync(List<string> args)
    {
        using var admin = Admin.Open(DataDirectory(args));
        using var response = await admin.Http.GetAsync(admin.Url(HubProtocol.AdminDevicesPath));
        if (!await admin.CheckAsync(response)) return 1;
        var devices = await response.Content.ReadFromJsonAsync<List<DeviceView>>(HubProtocol.Json) ?? [];
        if (devices.Count == 0) Console.WriteLine("No devices paired yet. Run `pair` to make a code.");
        foreach (var device in devices)
        {
            var seen = DateTimeOffset.FromUnixTimeMilliseconds(device.LastSeenAt).ToLocalTime();
            Console.WriteLine($"{device.Id}  {(device.Online ? "online " : "offline")}  {device.Kind,-7}  {device.Name}  (last seen {seen:yyyy-MM-dd HH:mm})");
        }
        return 0;
    }

    private static async Task<int> RemoveAsync(List<string> args)
    {
        var data = DataDirectory(args);
        if (args.Count != 1) throw new UsageException("remove takes one device id");
        using var admin = Admin.Open(data);
        using var response = await admin.Http.DeleteAsync(admin.Url($"{HubProtocol.AdminDevicesPath}/{Uri.EscapeDataString(args[0])}"));
        if (!await admin.CheckAsync(response)) return 1;
        Console.WriteLine($"Removed {args[0]}; its token no longer works.");
        return 0;
    }

    private static int Info(List<string> args)
    {
        var directory = Path.GetFullPath(DataDirectory(args));
        var path = Path.Combine(directory, "hub.json");
        if (!File.Exists(path))
        {
            Console.Error.WriteLine($"No hub in {directory} yet (run the hub once).");
            return 1;
        }
        using var document = JsonDocument.Parse(File.ReadAllText(path));
        Console.WriteLine($"Hub:      {document.RootElement.GetProperty("name").GetString()}");
        Console.WriteLine($"Id:       {document.RootElement.GetProperty("hubId").GetString()}");
        Console.WriteLine($"Devices:  {document.RootElement.GetProperty("devices").GetArrayLength()}");
        Console.WriteLine($"Data:     {directory}");
        var pfx = Path.Combine(directory, TlsCertificates.SelfSignedFile);
        if (File.Exists(pfx))
        {
            var secret = Convert.FromBase64String(File.ReadAllText(Path.Combine(directory, "hub.secret")).Trim());
            var password = Convert.ToBase64String(HMACSHA256.HashData(secret, "songless.tls.v1"u8));
            using var certificate = X509CertificateLoader.LoadPkcs12FromFile(pfx, password);
            var pin = TlsCertificates.Pin(certificate);
            Console.WriteLine($"TLS pin:  {pin}   ({Fingerprints.Short(pin)})");
            Console.WriteLine($"Expires:  {certificate.NotAfter:yyyy-MM-dd} (renewed with the same key; the pin stays)");
        }
        return 0;
    }

    private sealed class Admin : IDisposable
    {
        private readonly Uri _base;
        public HttpClient Http { get; }

        private Admin(Uri baseUri, HttpClient http)
        {
            _base = baseUri;
            Http = http;
        }

        public Uri Url(string path) => new(_base, path);

        public static Admin Open(string dataDirectory)
        {
            var directory = Path.GetFullPath(dataDirectory);
            var runtime = SonglessHub.ReadRuntimeInfo(directory)
                          ?? throw new CliError($"No running hub found (no runtime.json in {directory}). Is the hub running with --data {directory}?");
            var secret = Convert.FromBase64String(File.ReadAllText(Path.Combine(directory, "hub.secret")).Trim());
            var adminKey = Convert.ToBase64String(HMACSHA256.HashData(secret, "songless.admin.v1"u8)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

            string? pin = null;
            if (runtime.Tls && File.Exists(Path.Combine(directory, TlsCertificates.SelfSignedFile)))
            {
                var password = Convert.ToBase64String(HMACSHA256.HashData(secret, "songless.tls.v1"u8));
                using var certificate = X509CertificateLoader.LoadPkcs12FromFile(Path.Combine(directory, TlsCertificates.SelfSignedFile), password);
                pin = TlsCertificates.Pin(certificate);
            }
            var handler = new SocketsHttpHandler
            {
                SslOptions = new SslClientAuthenticationOptions
                {
                    // Loopback: the pin of our own certificate when we have it; a user-provided certificate is checked by name.
                    RemoteCertificateValidationCallback = (_, certificate, _, errors) =>
                        pin is null ? errors == SslPolicyErrors.None || errors == SslPolicyErrors.RemoteCertificateNameMismatch
                        : certificate is not null && TlsCertificates.Pin(X509CertificateLoader.LoadCertificate(certificate.GetRawCertData())) == pin,
                },
            };
            var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(10) };
            http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", adminKey);
            return new Admin(new Uri($"{(runtime.Tls ? "https" : "http")}://127.0.0.1:{runtime.Port}"), http);
        }

        public async Task<bool> CheckAsync(HttpResponseMessage response)
        {
            if (response.IsSuccessStatusCode) return true;
            var body = await response.Content.ReadAsStringAsync();
            Console.Error.WriteLine($"The hub answered {(int)response.StatusCode}: {body}");
            return false;
        }

        public void Dispose() => Http.Dispose();
    }
}
