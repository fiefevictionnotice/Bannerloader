using System.Net;
using System.Text;
using CILauncher.Core;
using Xunit;

namespace CILauncher.Core.Tests;

/// <summary>
/// Fork-specific behavior, plus a full publish, HTTP download and install of the real Bloodhold module
/// into throwaway folders. Set BML_E2E_MODULE to a clean BHMod folder to include the real files.
/// Nothing here touches a real game install.
/// </summary>
public class HcaEndToEndTests
{
    [Fact]
    public void Launch_loads_the_armory_before_the_mod()
    {
        Assert.Equal("/multiplayer _MODULES_*Native*Multiplayer*BH.Armory*BHMod*_MODULES_", LaunchSelection.Build(null));
    }

    [Fact]
    public void Ticking_the_armory_does_not_load_it_twice()
    {
        Assert.Equal("/multiplayer _MODULES_*Native*Multiplayer*BH.Armory*BHMod*_MODULES_", LaunchSelection.Build(new[] { "BH.Armory" }));
    }

    [Theory]
    [InlineData("Modules/Native/SubModule.xml")]
    [InlineData("Modules/Multiplayer/bin/x.dll")]
    [InlineData("Modules/HCAMod/SubModule.xml")]
    [InlineData("Modules/BH.Armory.Extra/x.dll")]
    [InlineData("Modules/SomeoneElse/x.dll")]
    public void A_feed_cannot_name_any_other_module(string path)
    {
        var json = ManifestFor(path);
        Assert.Throws<ManifestException>(() => ManifestJson.Parse(json));
    }

    [Theory]
    [InlineData("Modules/BHMod/SubModule.xml")]
    [InlineData("Modules/BH.Armory/SubModule.xml")]
    public void A_feed_can_name_both_managed_modules(string path)
    {
        Assert.Single(ManifestJson.Parse(ManifestFor(path)).Files);
    }

    [Fact]
    public void The_old_mod_is_never_launched_or_offered()
    {
        Assert.Equal("/multiplayer _MODULES_*Native*Multiplayer*BH.Armory*BHMod*_MODULES_", LaunchSelection.Build(new[] { "HCAMod", "HCAMod.Armory" }));
        using var tree = new Tree();
        var game = FakeGame(tree.Path);
        WriteFile(Path.Combine(game, "Modules", "HCAMod", "SubModule.xml"), SubModule("HCAMod", "v2.8.6"));
        WriteFile(Path.Combine(game, "Modules", "BHMod", "SubModule.xml"), SubModule("BHMod", "v2.9.0"));
        var offered = GameLocator.ListLaunchModules(game, tree.Path).Select(module => module.Id).ToList();
        Assert.Contains("BHMod", offered);
        Assert.DoesNotContain("HCAMod", offered);
        Assert.Equal("v2.9.0", GameLocator.LocateModpack(game)!.Module.Version);
    }

    [Fact]
    public void Same_version_with_different_files_asks_for_an_update()
    {
        var ready = new GateInput { FeedConfigured = true, GameFound = true, CheckCompleted = true, CheckSucceeded = true, InstalledVersion = "v2.9.0", RemoteVersion = "v2.9.0", FilesIntact = true };
        Assert.True(VersionGate.Decide(ready).CanPlay);
        Assert.Equal(PlayBlock.UpdateRequired, VersionGate.Decide(ready with { SameBuild = false }).Block);

        var manifest = new ModpackManifest { Files = { new ModpackFile { Path = "Modules/BH.Armory/a", Sha256 = "aa" } } };
        var record = new InstallRecord { Files = { new RecordedFile { Path = "Modules/BH.Armory/a", Sha256 = "AA" } } };
        Assert.True(InstallRecordStore.MatchesFeed(record, manifest));
        record.Files[0].Sha256 = "bb";
        Assert.False(InstallRecordStore.MatchesFeed(record, manifest));
    }

    [Fact]
    public async Task Files_from_the_old_workshop_armory_are_reused_and_left_alone()
    {
        using var made = new Tree();
        var eventMod = Path.Combine(made.Path, "BHMod");
        WriteFile(Path.Combine(eventMod, "SubModule.xml"), SubModule("BHMod", "v2.9.0"));
        var armory = Path.Combine(made.Path, "BH.Armory");
        WriteFile(Path.Combine(armory, "SubModule.xml"), SubModule("BH.Armory", "v1.1.0"));
        WriteFile(Path.Combine(armory, "AssetPackages", "big.tpac"), new string('x', 200_000));
        WriteFile(Path.Combine(armory, "AssetPackages", "changed.tpac"), "new-content");
        using var feed = new Tree();
        using var server = new LocalFeed(feed.Path);
        var uri = new Uri(server.Url + "manifest.json");
        using var http = new HttpClient();
        await PublishAll(feed.Path, armory, eventMod);
        var manifest = await new ManifestClient(http, TestTrust).GetAsync(uri, CancellationToken.None);

        using var tree = new Tree();
        var game = FakeGame(tree.Path);
        var workshop = Path.Combine(tree.Path, "steamapps", "workshop", "content", GameLocator.BannerlordAppId, "3745005399");
        WriteFile(Path.Combine(workshop, "SubModule.xml"), SubModule("HCAMod.Armory", "v1.0.6"));
        var oldBig = WriteFile(Path.Combine(workshop, "AssetPackages", "big.tpac"), new string('x', 200_000));
        // Same name and size, different content: must come from the feed, not from here.
        WriteFile(Path.Combine(workshop, "AssetPackages", "changed.tpac"), "old-content");

        var target = GameLocator.ChooseInstallTarget(game, tree.Path);
        var result = await new ModpackInstaller(http).InstallAsync(manifest, uri, target, 4, null, CancellationToken.None);

        Assert.True(result.DownloadedBytes < 5_000, $"downloaded {result.DownloadedBytes}");
        Assert.Null(await new ModpackInstaller(http).VerifyAsync(manifest, target, null, CancellationToken.None));
        Assert.Equal("new-content", File.ReadAllText(Path.Combine(game, "Modules", "BH.Armory", "AssetPackages", "changed.tpac")));
        Assert.True(File.Exists(oldBig));
        Assert.Equal("old-content", File.ReadAllText(Path.Combine(workshop, "AssetPackages", "changed.tpac")));
        Assert.True(GameLocator.HasArmory(game));
    }

    [Fact]
    public async Task A_dropped_connection_carries_on_from_where_it_stopped()
    {
        using var made = new Tree();
        var eventMod = Path.Combine(made.Path, "BHMod");
        WriteFile(Path.Combine(eventMod, "SubModule.xml"), SubModule("BHMod", "v2.9.0"));
        WriteFile(Path.Combine(eventMod, "big.bin"), new string('y', 3_000_000));
        using var feed = new Tree();
        await Publish(eventMod, feed.Path);
        var flaky = new FlakyHandler(feed.Path, dropAfter: 900_000);
        using var http = new HttpClient(flaky);
        var uri = new Uri("http://127.0.0.1/manifest.json");
        var manifest = ManifestJson.Parse(File.ReadAllText(Path.Combine(feed.Path, "manifest.json")));
        using var tree = new Tree();
        var game = FakeGame(tree.Path);
        var reported = new List<InstallProgress>();
        var installer = new ModpackInstaller(http) { RetryDelay = TimeSpan.FromMilliseconds(5) };
        var target = GameLocator.ChooseInstallTarget(game, tree.Path);

        var result = await installer.InstallAsync(manifest, uri, target, 4, new Inline(reported), CancellationToken.None);

        Assert.Null(await installer.VerifyAsync(manifest, target, null, CancellationToken.None));
        Assert.True(flaky.Resumed >= 2, $"resumed {flaky.Resumed}");
        // Nothing was fetched twice, and the bar never passed 100%.
        Assert.Equal(manifest.Files.Sum(file => file.Size), result.DownloadedBytes);
        Assert.All(reported, progress => Assert.True(progress.CompletedBytes <= progress.TotalBytes || progress.Phase != InstallPhase.Downloading));
    }

    [Fact]
    public async Task A_connection_that_stays_broken_gives_up_but_keeps_the_download()
    {
        using var made = new Tree();
        var eventMod = Path.Combine(made.Path, "BHMod");
        WriteFile(Path.Combine(eventMod, "SubModule.xml"), SubModule("BHMod", "v2.9.0"));
        WriteFile(Path.Combine(eventMod, "big.bin"), new string('z', 9_000_000));
        using var feed = new Tree();
        await Publish(eventMod, feed.Path);
        using var http = new HttpClient(new FlakyHandler(feed.Path, dropAfter: 500_000));
        var manifest = ManifestJson.Parse(File.ReadAllText(Path.Combine(feed.Path, "manifest.json")));
        using var tree = new Tree();
        var game = FakeGame(tree.Path);
        var installer = new ModpackInstaller(http) { RetryDelay = TimeSpan.FromMilliseconds(5) };
        await Assert.ThrowsAnyAsync<IOException>(() => installer.InstallAsync(manifest, new Uri("http://127.0.0.1/manifest.json"), GameLocator.ChooseInstallTarget(game, tree.Path), 4, null, CancellationToken.None));
        Assert.False(File.Exists(Path.Combine(game, "Modules", "BHMod", "big.bin")));
        Assert.True(new FileInfo(Path.Combine(game, "Modules", "BHMod", "big.bin.bml-partial")).Length >= 2_000_000);
    }

    private sealed class Inline : IProgress<InstallProgress>
    {
        private readonly List<InstallProgress> _seen;
        public Inline(List<InstallProgress> seen) => _seen = seen;
        public void Report(InstallProgress value) { lock (_seen) _seen.Add(value); }
    }

    /// <summary>Serves the feed, but every response dies after a set number of bytes.</summary>
    private sealed class FlakyHandler : HttpMessageHandler
    {
        private readonly string _root;
        private readonly int _dropAfter;
        public int Resumed;
        public FlakyHandler(string root, int dropAfter) { _root = root; _dropAfter = dropAfter; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var bytes = File.ReadAllBytes(Path.Combine(_root, request.RequestUri!.AbsolutePath.TrimStart('/')));
            var from = (int)(request.Headers.Range?.Ranges.First().From ?? 0);
            if (from > 0)
                Interlocked.Increment(ref Resumed);
            return Task.FromResult(new HttpResponseMessage(from > 0 ? HttpStatusCode.PartialContent : HttpStatusCode.OK)
            {
                Content = new StreamContent(new DyingStream(bytes[from..], _dropAfter))
            });
        }
    }

    private sealed class DyingStream : MemoryStream
    {
        private readonly int _dropAfter;
        public DyingStream(byte[] bytes, int dropAfter) : base(bytes) => _dropAfter = dropAfter;
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            if (Position >= _dropAfter)
                throw new IOException("connection reset");
            return Task.FromResult(Read(buffer, offset, (int)Math.Min(count, _dropAfter - Position)));
        }
    }

    private static Task<ModpackManifest> PublishAll(string output, params string[] sources) => ModpackPublisher.PublishAsync(new PublishRequest
    {
        OutputDirectory = output,
        Maps = sources.Select(source => new ModuleMap { Destination = "Modules/" + Path.GetFileName(source), SourceDirectory = source }).ToArray(),
        Sign = bytes => SignWith(TestKey, bytes)
    });

    [Fact]
    public void Blank_feed_setting_uses_the_built_in_https_feed()
    {
        var resolved = FeedAddress.Resolve(null);
        Assert.Equal(FeedAddress.DefaultManifestUrl, resolved);
        Assert.Equal("https", FeedAddress.Parse(resolved).Scheme);
    }

    [Fact]
    public void Play_is_blocked_only_while_the_armory_is_missing()
    {
        GateInput Ready(bool armory) => new()
        {
            FeedConfigured = true,
            GameFound = true,
            CheckCompleted = true,
            CheckSucceeded = true,
            InstalledVersion = "v2.8.4",
            RemoteVersion = "v2.8.4",
            FilesIntact = true,
            ArmoryInstalled = armory
        };

        Assert.Equal(PlayBlock.ArmoryMissing, VersionGate.Decide(Ready(false)).Block);
        Assert.True(VersionGate.Decide(Ready(true)).CanPlay);
    }

    [Fact]
    public void Missing_armory_does_not_get_in_the_way_of_installing_the_mod()
    {
        var decision = VersionGate.Decide(new GateInput
        {
            FeedConfigured = true,
            GameFound = true,
            CheckCompleted = true,
            CheckSucceeded = true,
            RemoteVersion = "v2.8.4",
            ArmoryInstalled = false
        });
        Assert.Equal(PlayBlock.NotInstalled, decision.Block);
    }

    [Fact]
    public async Task First_install_never_touches_workshop_mods_even_if_the_armory_folder_is_empty()
    {
        using var tree = new Tree();
        var game = FakeGame(tree.Path);
        var content = Path.Combine(tree.Path, "steamapps", "workshop", "content", GameLocator.BannerlordAppId);
        var otherMod = WriteFile(Path.Combine(content, "111", "SubModule.xml"), SubModule("SomeOtherMod", "v1"));
        var pendingArmory = Path.Combine(content, "3745005399");
        Directory.CreateDirectory(pendingArmory);
        var armoryFile = WriteFile(Path.Combine(pendingArmory, "image.jpg"), "still downloading");

        var target = GameLocator.ChooseInstallTarget(game, tree.Path);
        Assert.Equal(Path.GetFullPath(game), target.Root);

        using var source = new Tree();
        WriteFile(Path.Combine(source.Path, "SubModule.xml"), SubModule(GameLocator.ModpackModuleId, "v2.8.4"));
        using var feed = new Tree();
        var manifest = await Publish(source.Path, feed.Path);
        await new ModpackInstaller(new HttpClient()).InstallAsync(manifest, new Uri(Path.Combine(feed.Path, "manifest.json")), target, 4, null, CancellationToken.None);

        Assert.True(File.Exists(otherMod));
        Assert.True(File.Exists(armoryFile));
        Assert.True(File.Exists(Path.Combine(game, "Modules", "Native", "SubModule.xml")));
        Assert.True(File.Exists(Path.Combine(game, "Modules", "BHMod", "SubModule.xml")));
    }

    [Fact]
    public async Task Real_module_publishes_downloads_updates_and_rejects_tampering()
    {
        var real = Environment.GetEnvironmentVariable("BML_E2E_MODULE");
        using var made = new Tree();
        var moduleDir = real;
        if (string.IsNullOrWhiteSpace(moduleDir))
        {
            moduleDir = Path.Combine(made.Path, "BHMod");
            WriteFile(Path.Combine(moduleDir, "SubModule.xml"), SubModule(GameLocator.ModpackModuleId, "v2.8.4"));
            WriteFile(Path.Combine(moduleDir, "bin", "Win64_Shipping_Client", "HCAMod.Client.dll"), "not a real dll");
            WriteFile(Path.Combine(moduleDir, "ModuleData", "data.xml"), "<data/>");
        }

        using var workCopy = new Tree();
        var source = Path.Combine(workCopy.Path, "BHMod");
        CopyTree(moduleDir, source);

        using var feed = new Tree();
        using var server = new LocalFeed(feed.Path);
        var manifestUri = new Uri(server.Url + "manifest.json");
        using var http = new HttpClient();

        // 1. Publish, then read the manifest back over HTTP the way a player would.
        await Publish(source, feed.Path);
        var live = await new ManifestClient(http, TestTrust).GetAsync(manifestUri, CancellationToken.None);
        Assert.Equal(ModuleVersion(source), live.Version);
        Assert.DoesNotContain(live.Files, file => file.Path.EndsWith(".pdb", StringComparison.OrdinalIgnoreCase));

        // 2. Fresh install.
        using var tree = new Tree();
        var game = FakeGame(tree.Path);
        var target = GameLocator.ChooseInstallTarget(game, tree.Path);
        var installer = new ModpackInstaller(http);
        var fresh = await installer.InstallAsync(live, manifestUri, target, 8, null, CancellationToken.None);
        Assert.Equal(live.Files.Count, fresh.DownloadedFiles);
        Assert.Null(await installer.VerifyAsync(live, target, null, CancellationToken.None));
        Assert.Equal(live.Version, GameLocator.LocateModpack(game)!.Module.Version);

        // 3. Installed files carry no Mark of the Web, so players never have to unblock DLLs.
        foreach (var file in live.Files)
            Assert.False(File.Exists(target.Absolute(file.Path) + ":Zone.Identifier"), file.Path);

        // 4. Running again downloads nothing.
        var again = await installer.InstallAsync(live, manifestUri, target, 8, null, CancellationToken.None);
        Assert.Equal(0, again.DownloadedFiles);
        Assert.Equal(live.Files.Count, again.ReusedFiles);

        // 5. Stray files in the module are removed; every other module is left alone.
        var stray = WriteFile(Path.Combine(game, "Modules", "BHMod", "stray.txt"), "stray");
        var neighbor = WriteFile(Path.Combine(game, "Modules", "Other", "keep.txt"), "keep");
        var cleaned = await installer.InstallAsync(live, manifestUri, target, 8, null, CancellationToken.None);
        Assert.Equal(1, cleaned.RemovedFiles);
        Assert.False(File.Exists(stray));
        Assert.True(File.Exists(neighbor));
        Assert.True(File.Exists(Path.Combine(game, "Modules", "Native", "SubModule.xml")));

        // 6. A changed file is noticed and repaired.
        var victim = target.Absolute(live.Files.First(file => file.Size > 0).Path);
        File.WriteAllBytes(victim, new byte[new FileInfo(victim).Length]);
        Assert.NotNull(await installer.VerifyAsync(live, target, null, CancellationToken.None));
        var repaired = await installer.InstallAsync(live, manifestUri, target, 8, null, CancellationToken.None);
        Assert.Equal(1, repaired.DownloadedFiles);
        Assert.Null(await installer.VerifyAsync(live, target, null, CancellationToken.None));

        // 7. A version bump downloads only what changed.
        var xml = Path.Combine(source, "SubModule.xml");
        File.WriteAllText(xml, File.ReadAllText(xml).Replace(live.Version, "v9.9.9"));
        await Publish(source, feed.Path);
        var bumped = await new ManifestClient(http, TestTrust).GetAsync(manifestUri, CancellationToken.None);
        Assert.Equal("v9.9.9", bumped.Version);
        var update = await installer.InstallAsync(bumped, manifestUri, target, 8, null, CancellationToken.None);
        Assert.Equal(1, update.DownloadedFiles);
        Assert.Equal("v9.9.9", GameLocator.LocateModpack(game)!.Module.Version);

        // 8. A tampered blob on the host is refused and the installed file stays as it was.
        var dataFile = bumped.Files.First(file => file.Size > 0 && !file.Path.EndsWith("SubModule.xml", StringComparison.OrdinalIgnoreCase));
        var installedPath = target.Absolute(dataFile.Path);
        var before = File.ReadAllBytes(installedPath);
        File.Delete(installedPath);
        var blob = Path.Combine(feed.Path, "blobs", dataFile.Sha256);
        var tampered = File.ReadAllBytes(blob);
        tampered[0] ^= 0xFF;
        File.WriteAllBytes(blob, tampered);
        await Assert.ThrowsAsync<IOException>(() => installer.InstallAsync(bumped, manifestUri, target, 8, null, CancellationToken.None));
        Assert.False(File.Exists(installedPath));
        Assert.False(File.Exists(installedPath + ".bml-partial"));
        Assert.True(before.Length > 0);
    }

    private static string ModuleVersion(string dir) => ModpackPublisher.ReadModuleIdentity(dir).Version!;

    private static readonly System.Security.Cryptography.ECDsa TestKey =
        System.Security.Cryptography.ECDsa.Create(System.Security.Cryptography.ECCurve.NamedCurves.nistP256);

    private static FeedTrust TestTrust
    {
        get
        {
            var q = TestKey.ExportParameters(false).Q;
            return new FeedTrust(new[] { new FeedKey("test", Convert.ToHexString(q.X!), Convert.ToHexString(q.Y!)) });
        }
    }

    private static byte[] SignWith(System.Security.Cryptography.ECDsa key, byte[] bytes)
        => key.SignData(bytes, System.Security.Cryptography.HashAlgorithmName.SHA256);

    private static Task<ModpackManifest> Publish(string source, string output, System.Security.Cryptography.ECDsa? key = null) => ModpackPublisher.PublishAsync(new PublishRequest
    {
        OutputDirectory = output,
        Maps = new[] { new ModuleMap { Destination = "Modules/" + GameLocator.ModpackModuleId, SourceDirectory = source } },
        Sign = bytes => SignWith(key ?? TestKey, bytes)
    });

    [Fact]
    public async Task Feed_must_be_signed_by_a_trusted_key_and_cannot_go_backwards()
    {
        using var made = new Tree();
        var source = Path.Combine(made.Path, "BHMod");
        WriteFile(Path.Combine(source, "SubModule.xml"), SubModule(GameLocator.ModpackModuleId, "v1.0.0"));
        WriteFile(Path.Combine(source, "bin", "Win64_Shipping_Client", "HCAMod.dll"), "code");
        using var feed = new Tree();
        using var server = new LocalFeed(feed.Path);
        var uri = new Uri(server.Url + "manifest.json");
        using var http = new HttpClient();
        var manifestPath = Path.Combine(feed.Path, "manifest.json");
        var state = Path.Combine(made.Path, "feed-state.json");
        var client = new ManifestClient(http, TestTrust, state);

        // Signed by the trusted key: accepted, over HTTP and from disk.
        await Publish(source, feed.Path);
        var first = await client.GetAsync(uri, CancellationToken.None);
        Assert.Equal("test", first.SignedBy!.Name);
        Assert.Equal("v1.0.0", (await new ManifestClient(http, TestTrust).GetAsync(new Uri(manifestPath), CancellationToken.None)).Version);
        var firstManifest = File.ReadAllBytes(manifestPath);
        var firstSignature = File.ReadAllBytes(manifestPath + ".sig");

        // The launcher's built-in keys don't accept a feed signed by anyone else.
        await Assert.ThrowsAsync<ManifestException>(() => new ManifestClient(http).GetAsync(uri, CancellationToken.None));

        // One changed byte in the manifest (say, a swapped file hash) is refused.
        var edited = (byte[])firstManifest.Clone();
        var at = Array.IndexOf(edited, (byte)'v');
        edited[at] = (byte)'w';
        File.WriteAllBytes(manifestPath, edited);
        await Assert.ThrowsAsync<ManifestException>(() => client.GetAsync(uri, CancellationToken.None));

        // No signature file is refused.
        File.WriteAllBytes(manifestPath, firstManifest);
        File.Delete(manifestPath + ".sig");
        await Assert.ThrowsAsync<ManifestException>(() => client.GetAsync(uri, CancellationToken.None));

        // A feed signed with some other key is refused.
        using var stranger = System.Security.Cryptography.ECDsa.Create(System.Security.Cryptography.ECCurve.NamedCurves.nistP256);
        await Publish(source, feed.Path, stranger);
        await Assert.ThrowsAsync<ManifestException>(() => client.GetAsync(uri, CancellationToken.None));

        // A newer release is accepted, then the older one (validly signed) is refused as a rollback.
        await Task.Delay(50);
        var xml = Path.Combine(source, "SubModule.xml");
        File.WriteAllText(xml, File.ReadAllText(xml).Replace("v1.0.0", "v1.0.1"));
        await Publish(source, feed.Path);
        Assert.Equal("v1.0.1", (await client.GetAsync(uri, CancellationToken.None)).Version);
        File.WriteAllBytes(manifestPath, firstManifest);
        File.WriteAllBytes(manifestPath + ".sig", firstSignature);
        var rollback = await Assert.ThrowsAsync<ManifestException>(() => client.GetAsync(uri, CancellationToken.None));
        Assert.Contains("older release", rollback.Message);

        // Publishing the old files again on purpose gets a new date and is accepted.
        await Task.Delay(50);
        File.WriteAllText(xml, File.ReadAllText(xml).Replace("v1.0.1", "v1.0.0"));
        await Publish(source, feed.Path);
        Assert.Equal("v1.0.0", (await client.GetAsync(uri, CancellationToken.None)).Version);
    }

    [Fact]
    public async Task Review_summary_names_the_program_files_and_the_signing_key()
    {
        using var made = new Tree();
        var source = Path.Combine(made.Path, "BHMod");
        WriteFile(Path.Combine(source, "SubModule.xml"), SubModule(GameLocator.ModpackModuleId, "v1.0.0"));
        WriteFile(Path.Combine(source, "bin", "Win64_Shipping_Client", "HCAMod.dll"), "code");
        using var feed = new Tree();
        await Publish(source, feed.Path);
        var uri = new Uri(Path.Combine(feed.Path, "manifest.json"));
        var manifest = await new ManifestClient(new HttpClient(), TestTrust).GetAsync(uri, CancellationToken.None);
        using var tree = new Tree();
        var game = FakeGame(tree.Path);
        var stale = WriteFile(Path.Combine(game, "Modules", "BHMod", "old.txt"), "old");
        var target = GameLocator.ChooseInstallTarget(game, tree.Path);

        var plan = await InstallPlanner.BuildAsync(manifest, target, null, null, CancellationToken.None);
        var text = UpdateSummary.Describe(manifest, uri, plan, null);

        Assert.Contains("Install v1.0.0", text);
        Assert.Contains("Download: 2 files", text);
        Assert.Contains("Remove: 1 files", text);
        Assert.Contains("HCAMod.dll", text);
        Assert.Contains(manifest.Files.Single(file => file.Path.EndsWith(".dll")).Sha256, text);
        Assert.Contains(manifest.SignedBy!.Fingerprint, text);
        // Building the summary changes nothing on disk.
        Assert.True(File.Exists(stale));
        Assert.False(File.Exists(target.Absolute(manifest.Files[0].Path)));
    }

    private static string ManifestFor(string path) => $$"""
        { "format": 1, "version": "v1", "launch": { "executable": "bin/Win64_Shipping_Client/Bannerlord.exe", "arguments": "/multiplayer _MODULES_*Native*Multiplayer*BHMod*_MODULES_" },
          "files": [ { "path": "{{path}}", "size": 1, "sha256": "{{new string('a', 64)}}", "url": "blobs/x" } ] }
        """;

    private static string SubModule(string id, string version) =>
        $"""<?xml version="1.0"?><Module><Name value="{id}"/><Id value="{id}"/><Version value="{version}"/></Module>""";

    /// <summary>Fake Steam library at root, containing a Bannerlord folder with an official module.</summary>
    private static string FakeGame(string root)
    {
        WriteFile(Path.Combine(root, "steam.exe"), "");
        var game = Path.Combine(root, "steamapps", "common", GameLocator.BannerlordFolderName);
        WriteFile(Path.Combine(game, "bin", "Win64_Shipping_Client", "Bannerlord.exe"), "");
        WriteFile(Path.Combine(game, "Modules", "Native", "SubModule.xml"), SubModule("Native", "v1.0.0"));
        return game;
    }

    private static string WriteFile(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    private static void CopyTree(string from, string to)
    {
        foreach (var file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
        {
            var dest = Path.Combine(to, Path.GetRelativePath(from, file));
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            File.Copy(file, dest);
        }
    }

    private sealed class Tree : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "bml-e2e-" + Guid.NewGuid().ToString("N"));
        public Tree() => Directory.CreateDirectory(Path);
        public void Dispose()
        {
            if (!Directory.Exists(Path))
                return;
            foreach (var file in Directory.EnumerateFiles(Path, "*", SearchOption.AllDirectories))
                File.SetAttributes(file, FileAttributes.Normal);
            Directory.Delete(Path, true);
        }
    }

    /// <summary>A real HTTP server on loopback, the same shape as a public bucket: plain GETs, no auth.</summary>
    private sealed class LocalFeed : IDisposable
    {
        private readonly HttpListener _listener = new();
        private readonly string _root;
        public string Url { get; }

        public LocalFeed(string root)
        {
            _root = root;
            // Loopback only: binding every interface here would raise a Windows Firewall prompt.
            var probe = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            var port = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();
            Url = $"http://127.0.0.1:{port}/";
            _listener.Prefixes.Add(Url);
            _listener.Start();
            _ = Task.Run(Loop);
        }

        private async Task Loop()
        {
            while (_listener.IsListening)
            {
                HttpListenerContext context;
                try { context = await _listener.GetContextAsync(); }
                catch { return; }

                _ = Task.Run(() =>
                {
                    using var response = context.Response;
                    var file = Path.Combine(_root, context.Request.Url!.AbsolutePath.TrimStart('/').Replace('/', Path.DirectorySeparatorChar));
                    if (!File.Exists(file))
                    {
                        response.StatusCode = 404;
                        return;
                    }

                    var bytes = File.ReadAllBytes(file);
                    response.ContentLength64 = bytes.Length;
                    response.OutputStream.Write(bytes, 0, bytes.Length);
                });
            }
        }

        public void Dispose()
        {
            _listener.Stop();
            _listener.Close();
        }
    }
}
