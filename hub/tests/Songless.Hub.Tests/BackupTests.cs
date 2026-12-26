using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Songless.Hub.Accounts;
using Songless.Hub.Engine;
using Songless.Hub.Hosting;
using Songless.Hub.Protocol;
using Songless.Hub.Storage;
using Songless.Hub.Tests.Support;

namespace Songless.Hub.Tests;

/// <summary>Backups and putting one back (hub/README.md, PROTOCOL.md section 7a).</summary>
public sealed class BackupTests : IDisposable
{
    private const string Password = "made-up-password-1";
    private readonly TempFolder _folder = new();
    private readonly ManualTime _time = new(new DateTimeOffset(2026, 12, 10, 12, 0, 0, TimeSpan.Zero));
    private string Data => _folder["data"];
    private string Backups => _folder["backups"];

    public void Dispose() => _folder.Dispose();

    private HubOptions Options() => new()
    {
        DataDirectory = Data, Port = 0, BindAddress = "127.0.0.1", Mdns = false, PairingCodeWhenEmpty = false, PasswordIterations = 100,
        BackupDirectory = Backups, TimeProvider = _time,
    };

    private HubBackups Maker(int keep = 14) => new(Data, Backups, keep, _time, NullLogger.Instance);

    private static JsonElement Json(string text) => JsonElement.Parse(Encoding.UTF8.GetBytes(text));

    private static LibraryRecord Record(string collection, string id, long updatedAt, string? data) =>
        new() { Collection = collection, Id = id, UpdatedAt = updatedAt, Deleted = data is null, Data = data is null ? null : Json(data) };

    private static Dictionary<string, string> Unpack(string zip)
    {
        using var archive = ZipFile.OpenRead(zip);
        return archive.Entries.ToDictionary(e => e.FullName, e =>
        {
            using var reader = new StreamReader(e.Open());
            return reader.ReadToEnd();
        });
    }

    /// <summary>A hub's folder with an account, two devices and these records.</summary>
    private (string PhoneToken, string PcToken, string PcId) Fill(params LibraryRecord[] records)
    {
        var engine = new HubEngine(HubStore.Open(Data, "Test Hub"), Options(), NullLogger.Instance);
        engine.AddAccount("anna", Password);
        (string Id, string Token) Pair(string name)
        {
            var paired = engine.Pair(new PairRequest { Code = engine.CreatePairingCode("test").Code, Device = new DeviceInfo { Name = name, Kind = "pc" } }, "x").Response!;
            return (paired.DeviceId, paired.Token);
        }
        var (phone, pc) = (Pair("Phone"), Pair("PC"));
        engine.Shutdown();
        Put(records);
        return (phone.Token, pc.Token, pc.Id);
    }

    private void Put(params LibraryRecord[] records)
    {
        var library = LibraryStore.Open(Data, _time.NowMs);
        library.Apply(records, "d", _time.NowMs);
        library.Save();
    }

    private Dictionary<string, LibraryRecord> Records() => LibraryStore.Read(Path.Combine(Data, LibraryStore.FileName)).Records.ToDictionary(r => $"{r.Collection}/{r.Id}", r => r.ToRecord());

    private int? CloseCodeOf(string token)
    {
        var engine = new HubEngine(HubStore.Open(Data, null), Options(), NullLogger.Instance);
        var peer = new FakePeer();
        engine.Handle(engine.Open(peer, "x"), Envelope.Create(MessageTypes.Hello, new HelloData { Token = token, Protocol = 1 }).ToJson());
        return peer.CloseCode;
    }

    private HubStore State() => HubStore.Open(Data, null);

    // ---- making them

    [Fact]
    public void The_newest_stay_and_nothing_else_is_touched()
    {
        Fill();
        Directory.CreateDirectory(Backups);
        string[] others = ["notes.txt", "songless-hub-holiday.zip", "songless-hub-20200101-000000.zip.txt", "my-songless-hub-20200101-000000.zip", "songless-hub-20200101-0000.zip"];
        foreach (var name in others) File.WriteAllText(Path.Combine(Backups, name), "x");
        var maker = Maker(keep: 3);
        Assert.True(maker.IsDue);
        var made = new List<string>();
        for (var i = 0; i < 5; i++)
        {
            made.Add(maker.Make());
            Assert.False(maker.IsDue);
            _time.Advance(TimeSpan.FromHours(24));
            Assert.True(maker.IsDue);
        }
        Assert.Equal("songless-hub-20261210-120000.zip", Path.GetFileName(made[0]));
        Assert.Equal(others.Concat(made.Skip(2).Select(Path.GetFileName)).Order(), Directory.EnumerateFiles(Backups).Select(Path.GetFileName).Order());
        Assert.Equal(["hub.json", "hub.secret", "library.json"], Unpack(made[^1]).Keys.Order());
        if (!OperatingSystem.IsWindows()) Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(made[^1]));
    }

    /// <summary>As hub.json spells it.</summary>
    private static string Saved(string build) => JsonSerializer.Serialize(build);

    /// <summary>The number alone says little: it stays the same while the code changes.</summary>
    [Theory]
    [InlineData("0.0.1")]
    [InlineData("same")]
    [InlineData("same+01234567.89abcdef")]
    public async Task Data_from_another_hub_is_backed_up_before_it_is_touched(string savedBy)
    {
        savedBy = savedBy.Replace("same", HubEngine.Version, StringComparison.Ordinal);
        Fill();
        var path = Path.Combine(Data, HubStore.StateFile);
        Assert.False(Maker().IsFromAnother(HubEngine.Build));
        var before = File.ReadAllText(path).Replace($"\"savedBy\": {Saved(HubEngine.Build)}", $"\"savedBy\": \"{savedBy}\",\n  \"somethingNew\": [1, 2]", StringComparison.Ordinal);
        Assert.Contains("somethingNew", before);
        File.WriteAllText(path, before);
        await using (await SonglessHub.StartAsync(Options()))
        {
            Assert.Equal(before, Unpack(Assert.Single(Directory.EnumerateFiles(Backups)))[HubStore.StateFile]);
        }
        Assert.DoesNotContain("somethingNew", File.ReadAllText(path));

        // Of the same hub none is due, a day later one is; without savedBy (a hub from before) it is another one.
        _time.Advance(TimeSpan.FromHours(23));
        await using (var hub = await SonglessHub.StartAsync(Options())) hub.BackUpIfDue();
        Assert.Single(Directory.EnumerateFiles(Backups));
        _time.Advance(TimeSpan.FromHours(1));
        await using (var hub = await SonglessHub.StartAsync(Options())) hub.BackUpIfDue();
        Assert.Equal(2, Directory.EnumerateFiles(Backups).Count());
        File.WriteAllText(path, File.ReadAllText(path).Replace($"\"savedBy\": {Saved(HubEngine.Build)},", "", StringComparison.Ordinal));
        Assert.DoesNotContain("savedBy", File.ReadAllText(path));
        Assert.True(Maker().IsFromAnother(HubEngine.Build));
    }

    [Fact]
    public async Task A_backup_that_fails_stops_nothing()
    {
        Fill();
        File.WriteAllText(Backups, "a file where the folder should be");
        var log = new ListLogger();
        File.WriteAllText(Path.Combine(Data, HubStore.StateFile), File.ReadAllText(Path.Combine(Data, HubStore.StateFile)).Replace(HubEngine.Version, "0.0.1", StringComparison.Ordinal));
        await using var hub = await SonglessHub.StartAsync(Options(), log);
        Assert.Contains(log.Lines, l => l.StartsWith("The backup to", StringComparison.Ordinal));
        hub.BackUpIfDue();
        Assert.Equal(2, hub.Devices.Count);
        // Nor does a failure that is no IOException.
        new HubBackups(Data, "no\0folder", 14, _time, log).TryMake();
        Assert.Contains(log.Lines, l => l.StartsWith("The backup to no", StringComparison.Ordinal));
    }

    /// <summary>Docker starts a hub that can't open its data over and over. The good backups have to be there when somebody looks.</summary>
    [Fact]
    public async Task A_hub_that_cant_open_its_data_pushes_no_backup_out()
    {
        Fill();
        var maker = Maker(keep: 3);
        var good = new List<string>();
        for (var i = 0; i < 3; i++)
        {
            good.Add(maker.Make());
            _time.Advance(TimeSpan.FromHours(24));
        }
        var options = Options();
        options.BackupKeep = 3;
        var state = Path.Combine(Data, HubStore.StateFile);
        var secret = Path.Combine(Data, HubStore.SecretFile);
        var whole = File.ReadAllText(secret);
        File.WriteAllText(state, File.ReadAllText(state).Replace(HubEngine.Version, "0.0.1", StringComparison.Ordinal));
        File.WriteAllText(secret, "damaged");
        for (var i = 0; i < 5; i++)
        {
            await Assert.ThrowsAsync<HubDataException>(() => SonglessHub.StartAsync(options));
            _time.Advance(TimeSpan.FromMinutes(1));
        }
        Assert.All(good, file => Assert.True(File.Exists(file)));
        Assert.Equal(4, Directory.EnumerateFiles(Backups).Count());

        // Repaired, it is another state and gets its own; the next daily one lets the oldest go.
        File.WriteAllText(secret, whole);
        await using var hub = await SonglessHub.StartAsync(options);
        Assert.Equal(5, Directory.EnumerateFiles(Backups).Count());
        _time.Advance(TimeSpan.FromHours(24));
        hub.BackUpIfDue();
        Assert.Equal(3, Directory.EnumerateFiles(Backups).Count());
    }

    [Fact]
    public void A_date_in_the_future_pushes_nothing_out()
    {
        Fill();
        var maker = Maker(keep: 3);
        _time.Advance(TimeSpan.FromDays(60));
        var ahead = maker.Make();
        _time.Advance(TimeSpan.FromDays(-60));
        Assert.Null(maker.Newest);
        Assert.True(maker.IsDue);
        var made = new List<string>();
        for (var i = 0; i < 4; i++)
        {
            made.Add(maker.Make());
            Assert.False(maker.IsDue);
            _time.Advance(TimeSpan.FromHours(23));
            Assert.False(maker.IsDue);
            _time.Advance(TimeSpan.FromHours(1));
            Assert.True(maker.IsDue);
        }
        Assert.Equal(made.Skip(1).Append(ahead).Order(), Directory.EnumerateFiles(Backups).Order());
    }

    [Fact]
    public void One_that_breaks_off_leaves_nothing()
    {
        Fill();
        Directory.CreateDirectory(Backups);
        // Of a process that was killed while it wrote.
        var left = Path.Combine(Backups, "songless-hub-20261209-120000.zip.tmp");
        var other = Path.Combine(Backups, "notes.zip.tmp");
        foreach (var path in new[] { left, other }) File.WriteAllText(path, "x");
        // Somebody else holds the library, after others were written already.
        var library = Path.Combine(Data, LibraryStore.FileName);
        var whole = File.ReadAllBytes(library);
        using (new FileStream(library, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            Assert.ThrowsAny<IOException>(() => Maker().Make());
        Assert.Equal([other], Directory.EnumerateFiles(Backups));
        Assert.Equal(whole, File.ReadAllBytes(library));

        // The same for every file the hub writes.
        Assert.Throws<IOException>(() => HubStore.WritePrivateFile(library, stream =>
        {
            stream.Write("half"u8);
            throw new IOException("the disk is full");
        }));
        Assert.Equal(whole, File.ReadAllBytes(library));
        Assert.False(File.Exists(library + ".tmp"));
    }

    // ---- putting one back

    [Fact]
    public void Into_a_hub_only_the_library_comes_back()
    {
        var (_, pcToken, pcId) = Fill(Record("folder", "a", 5_000, """{"name":"mine"}"""));
        var backup = Maker().Make();
        _time.Advance(TimeSpan.FromHours(1));
        // Since then: a device was thrown out, the password changed, and somebody deleted the folder.
        var engine = new HubEngine(State(), Options(), NullLogger.Instance);
        engine.RemoveDevice(pcId, "test");
        engine.SetPassword("anna", "another-password");
        engine.Shutdown();
        Put(Record("folder", "a", _time.NowMs, null), Record("folder", "theirs", _time.NowMs, """{"name":"theirs"}"""));
        var before = LibraryStore.Open(Data, _time.NowMs).Id;
        var state = File.ReadAllBytes(Path.Combine(Data, HubStore.StateFile));
        var library = File.ReadAllBytes(Path.Combine(Data, LibraryStore.FileName));

        var result = HubRestore.Run(Data, backup, all: false, _time);
        Assert.False(result.Everything);
        Assert.Equal(state, File.ReadAllBytes(Path.Combine(Data, HubStore.StateFile)));
        Assert.Equal(library, File.ReadAllBytes(Path.Combine(result.Replaced!, LibraryStore.FileName)));
        Assert.Equal([LibraryStore.FileName], Directory.EnumerateFiles(result.Replaced!).Select(Path.GetFileName));
        Assert.Empty(Directory.EnumerateFiles(Data, "*.restore"));
        Assert.NotEqual(before, LibraryStore.Open(Data, _time.NowMs).Id);
        Assert.Equal("mine", Records()["folder/a"].Data!.Value.GetProperty("name").GetString());
        // It wins over the deletion that a device sends again.
        Assert.Empty(LibraryStore.Open(Data, _time.NowMs).Apply([Record("folder", "a", _time.NowMs, null)], "d", _time.NowMs));
        Assert.Equal(CloseCodes.Unauthorized, CloseCodeOf(pcToken));
        var account = State().Data.Accounts![0];
        Assert.True(PasswordHash.Verify("another-password", account.Salt, account.Iterations, account.Hash));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Everything_comes_back_but_no_device(bool intoAnEmptyFolder)
    {
        var (phoneToken, pcToken, pcId) = Fill(Record("folder", "a", 5_000, """{"name":"mine"}"""), Record("folder", "gone", 5_000, null));
        var hubId = State().Data.HubId;
        var secret = File.ReadAllText(Path.Combine(Data, HubStore.SecretFile));
        var backup = Maker().Make();
        _time.Advance(TimeSpan.FromHours(1));
        if (intoAnEmptyFolder) Directory.Delete(Data, recursive: true);
        else
        {
            var engine = new HubEngine(State(), Options(), NullLogger.Instance);
            engine.RemoveDevice(pcId, "test");
            engine.SetPassword("anna", "another-password");
            engine.Shutdown();
        }
        var result = HubRestore.Run(Data, backup, all: !intoAnEmptyFolder, _time);
        Assert.True(result.Everything);
        Assert.Equal(intoAnEmptyFolder, result.Replaced is null);
        var state = State();
        Assert.Equal(hubId, state.Data.HubId);
        Assert.Empty(state.Data.Devices);
        Assert.Equal(secret, File.ReadAllText(Path.Combine(Data, HubStore.SecretFile)));
        Assert.True(PasswordHash.Verify(Password, state.Data.Accounts![0].Salt, 100, state.Data.Accounts[0].Hash));
        foreach (var token in new[] { phoneToken, pcToken }) Assert.Equal(CloseCodes.Unauthorized, CloseCodeOf(token));
        // On a new machine the devices' own changes since the backup are newer and win.
        Assert.Equal(intoAnEmptyFolder ? 5_000 : _time.NowMs, Records()["folder/a"].UpdatedAt);
        Assert.Equal(5_000, Records()["folder/gone"].UpdatedAt);
    }

    [Fact]
    public void What_comes_back_is_newer_than_everything_since()
    {
        const long made = 1_000_000_000_000;
        Fill(
            Record("mix", "p1", made, $$"""{"title":"Mine","tracks":[],"created":1,"updated":{{made}},"base":999}"""),
            Record("mix", "big", made, $$"""{"name":"Big","parts":2,"count":900,"created":1,"updated":{{made}}.0}"""),
            Record("mix.part", "big/0", made, """{"tracks":[1]}"""), Record("mix.part", "big/cover", made, """{"image":"x"}"""),
            Record("transition", "t", made, """{"kind":"cut"}"""), Record("mix", "gone", made, null),
            Record("play", "one", made + 400, """{"track":{"id":"x"}}"""), Record("play", "cleared", made - 5_000, $$"""{"before":{{made - 5_000}}}"""));
        var backup = Maker().Make();
        var backedUp = Records();
        _time.Advance(TimeSpan.FromHours(1));
        // A deletion dated ahead, as far as the hub lets it.
        Put(Record("mix", "p1", _time.NowMs + 9 * 60_000 + 500, null), Record("play", "later", _time.NowMs + 86_400_000, """{"track":{"id":"y"}}"""));
        HubRestore.Run(Data, backup, all: false, _time);

        var records = Records();
        Assert.Equal(backedUp.Keys.Order(), records.Keys.Order());
        var at = records["mix/p1"].UpdatedAt;
        Assert.Equal(0, at % 1000);
        Assert.InRange(at, _time.NowMs + 9 * 60_000 + 1_500, _time.NowMs + 9 * 60_000 + 2_500);
        foreach (var id in new[] { "mix/p1", "mix/big" })
        {
            var data = records[id].Data!.Value;
            Assert.Equal((at, at, made), (records[id].UpdatedAt, data.GetProperty("updated").GetInt64(), data.GetProperty("base").GetInt64()));
            Assert.Single(data.EnumerateObject(), p => p.Name == "base");
        }
        Assert.Equal("Mine", records["mix/p1"].Data!.Value.GetProperty("title").GetString());
        foreach (var id in new[] { "mix.part/big/0", "mix.part/big/cover", "transition/t" })
            Assert.Equal((at, backedUp[id].Data!.Value.GetRawText()), (records[id].UpdatedAt, records[id].Data!.Value.GetRawText()));
        foreach (var id in new[] { "mix/gone", "play/one", "play/cleared" })
            Assert.Equal((backedUp[id].UpdatedAt, backedUp[id].Data?.GetRawText()), (records[id].UpdatedAt, records[id].Data?.GetRawText()));
        // The hub takes what comes after it.
        Assert.Single(LibraryStore.Open(Data, at).Apply([Record("mix", "p1", at + 1000, null)], "d", at));
    }

    [Fact]
    public void A_date_far_ahead_from_before_the_limit_doesnt_carry_the_backup_along()
    {
        Fill(Record("folder", "a", 5_000, """{"name":"mine"}"""));
        var backup = Maker().Make();
        var path = Path.Combine(Data, LibraryStore.FileName);
        var file = LibraryStore.Read(path);
        file.Records[0] = file.Records[0] with { UpdatedAt = 32_503_680_000_000 };
        LibraryStore.Write(path, file);
        HubRestore.Run(Data, backup, all: false, _time);
        Assert.Equal(_time.NowMs, Records()["folder/a"].UpdatedAt);
    }

    [Fact]
    public void A_record_that_cant_be_sent_stays_out_of_what_comes_back()
    {
        Fill(Record("folder", "a", 5_000, """{"name":"mine"}"""), Record("mix", "bad", 5_000, """{"title":"\ud83d","updated":5000}"""), Record("mix", "worse", 5_000, """{"\ud83d":1}"""));
        var backup = Maker().Make();
        var result = HubRestore.Run(Data, backup, all: false, _time);
        Assert.Equal(2, result.Skipped);
        Assert.Equal(["folder/a"], Records().Keys);
    }

    [Fact]
    public void What_isnt_a_backup_changes_nothing()
    {
        Fill(Record("folder", "a", 5_000, """{"name":"mine"}"""));
        var good = Maker().Make();
        string Zip(string name, Action<ZipArchive> change)
        {
            File.Copy(good, _folder[name]);
            using var zip = ZipFile.Open(_folder[name], ZipArchiveMode.Update);
            change(zip);
            return _folder[name];
        }
        void Replace(ZipArchive zip, string name, string text)
        {
            zip.GetEntry(name)!.Delete();
            using var writer = new StreamWriter(zip.CreateEntry(name).Open());
            writer.Write(text);
        }
        File.WriteAllText(_folder["no.zip"], "not a zip");
        File.WriteAllBytes(_folder["half.zip"], File.ReadAllBytes(good)[..200]);
        string[] bad =
        [
            _folder["missing.zip"], _folder["no.zip"], _folder["half.zip"],
            Zip("stranger.zip", z => z.CreateEntry("../evil.sh")), Zip("twice.zip", z => z.CreateEntry("hub.json")),
            Zip("nohub.zip", z => z.GetEntry("hub.json")!.Delete()), Zip("badhub.zip", z => Replace(z, "hub.json", "{")),
            Zip("badlibrary.zip", z => Replace(z, "library.json", "{\"records\":[")), Zip("nolibrary.zip", z => z.GetEntry("library.json")!.Delete()),
        ];
        var before = Directory.EnumerateFiles(Data).Order().Select(f => (f, Convert.ToBase64String(File.ReadAllBytes(f)))).ToList();
        foreach (var zip in bad) Assert.Throws<HubDataException>(() => HubRestore.Run(Data, zip, all: false, _time));
        Assert.Throws<HubDataException>(() => HubRestore.Run(Data, Zip("nosecret.zip", z => Replace(z, "hub.secret", "short")), all: true, _time));
        Assert.Equal(before, Directory.EnumerateFiles(Data).Where(f => !f.EndsWith(DataFolderLock.FileName, StringComparison.Ordinal)).Order().Select(f => (f, Convert.ToBase64String(File.ReadAllBytes(f)))));
        Assert.Empty(Directory.EnumerateDirectories(Data));
    }

    [Fact]
    public async Task A_certificate_comes_back_only_when_it_opens()
    {
        var options = Options();
        options.Tls = HubTlsMode.SelfSigned;
        string pin;
        await using (var hub = await SonglessHub.StartAsync(options)) pin = hub.Fingerprint!;
        var good = Maker().Make();
        // Garbage, and one that another hub's secret opens.
        using (var other = new TempFolder())
        {
            var store = HubStore.Open(other["data"], null);
            using var _ = TlsCertificates.LoadOrCreateSelfSigned(store, NullLogger.Instance);
            foreach (var (name, pfx) in new[] { ("garbage.zip", "not a certificate"u8.ToArray()), ("stranger.zip", File.ReadAllBytes(Path.Combine(other["data"], TlsCertificates.SelfSignedFile))) })
            {
                File.Copy(good, _folder[name]);
                using (var zip = ZipFile.Open(_folder[name], ZipArchiveMode.Update))
                {
                    zip.GetEntry(TlsCertificates.SelfSignedFile)!.Delete();
                    using var stream = zip.CreateEntry(TlsCertificates.SelfSignedFile).Open();
                    stream.Write(pfx);
                }
                var before = File.ReadAllBytes(Path.Combine(Data, HubStore.StateFile));
                Assert.Contains("tls.pfx is damaged", Assert.Throws<HubDataException>(() => HubRestore.Run(Data, _folder[name], all: true, _time)).Message);
                Assert.Equal(before, File.ReadAllBytes(Path.Combine(Data, HubStore.StateFile)));
                Assert.Empty(Directory.EnumerateDirectories(Data));
                Assert.Empty(Directory.EnumerateFiles(Data, "*.restore"));
            }
        }
        Directory.Delete(Data, recursive: true);
        Assert.True(HubRestore.Run(Data, good, all: false, _time).Everything);
        await using var back = await SonglessHub.StartAsync(options);
        Assert.Equal(pin, back.Fingerprint);
    }

    [Fact]
    public async Task Not_while_a_hub_runs_and_not_over_one_that_cant_be_read()
    {
        Fill(Record("folder", "a", 5_000, """{"name":"mine"}"""));
        var backup = Maker().Make();
        await using (await SonglessHub.StartAsync(Options()))
            Assert.Contains("another hub uses this folder", Assert.Throws<HubFolderInUseException>(() => HubRestore.Run(Data, backup, all: true, _time)).Message);
        File.WriteAllText(Path.Combine(Data, HubStore.StateFile), "{");
        Assert.Contains("--all", Assert.Throws<HubDataException>(() => HubRestore.Run(Data, backup, all: false, _time)).Message);
        Assert.True(HubRestore.Run(Data, backup, all: true, _time).Everything);
        await using var hub = await SonglessHub.StartAsync(Options());
        Assert.Empty(hub.Devices);
    }

    /// <summary>An app that shows a damaged file's name tells people to move the hub's files away.</summary>
    [Fact]
    public async Task A_folder_in_use_isnt_a_damaged_one()
    {
        await using (await SonglessHub.StartAsync(Options()))
        {
            var e = await Assert.ThrowsAsync<HubFolderInUseException>(() => SonglessHub.StartAsync(Options()));
            Assert.Contains("another hub uses this folder", e.Message);
            var (exit, said) = await HubProcess.RunAsync(null, "run", "--data", Data, "--port", "0", "--bind", "127.0.0.1", "--no-mdns", "--no-party");
            Assert.Equal(1, exit);
            Assert.StartsWith("another hub uses this folder", said);
        }
        // Another trouble with the file isn't another hub.
        File.Delete(Path.Combine(Data, DataFolderLock.FileName));
        Directory.CreateDirectory(Path.Combine(Data, DataFolderLock.FileName));
        Assert.IsNotType<HubFolderInUseException>(Xunit.Record.Exception(() => DataFolderLock.Take(Data)));
        Assert.Equal(1, (await HubProcess.RunAsync(null, "run", "--data", Data, "--port", "0", "--bind", "127.0.0.1", "--no-mdns", "--no-party")).Exit);
    }
}
