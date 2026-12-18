using System.Security.Cryptography;
using CILauncher.Core;
using CILauncher.Pack;

if (args.Length == 0 || args.Contains("-h") || args.Contains("--help"))
{
    PrintHelp();
    return 0;
}

try
{
    if (args[0].Equals("keygen", StringComparison.OrdinalIgnoreCase))
        return KeyGen(Required(args, "--out"), Optional(args, "--name") ?? DateTime.UtcNow.ToString("yyyy-MM"));
    if (args[0].Equals("upload", StringComparison.OrdinalIgnoreCase))
        return await R2Upload.RunAsync(Required(args, "--feed"), Required(args, "--token-file"), Required(args, "--account"),
            Required(args, "--bucket"), Required(args, "--prefix"));
    if (args[0].Equals("pubkey", StringComparison.OrdinalIgnoreCase))
        return PrintPublic(LoadKey(Required(args, "--key")), Optional(args, "--name") ?? "key");

    var version = Optional(args, "--version");
    var output = Required(args, "--output");
    var maps = ReadMaps(args);
    var gameVersion = Optional(args, "--game-version");
    var notes = Optional(args, "--notes");
    var launchArgs = Optional(args, "--launch-args");
    foreach (var id in GameLocator.ManagedModuleIds)
    {
        // Leaving one out would publish a feed that can't be played.
        if (!maps.Any(map => map.Destination.Equals("Modules/" + id, StringComparison.OrdinalIgnoreCase)))
            throw new ArgumentException($"Missing --map Modules/{id}=<folder>. Every release carries both Bloodhold mods.");
        var found = ModpackPublisher.ReadModuleIdentity(maps.First(map => map.Destination.Equals("Modules/" + id, StringComparison.OrdinalIgnoreCase)).SourceDirectory).Id;
        if (!id.Equals(found, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException($"The folder mapped to Modules/{id} has module ID {found ?? "(none)"}.");
    }

    using var key = LoadKey(Required(args, "--key"));
    var manifest = await ModpackPublisher.PublishAsync(new PublishRequest
    {
        Version = version,
        OutputDirectory = output,
        GameVersion = gameVersion,
        Notes = notes,
        LaunchArguments = launchArgs,
        Maps = maps,
        Sign = bytes => key.SignData(bytes, HashAlgorithmName.SHA256)
    });

    // Read the feed back the way a launcher does, against the keys built into this build.
    var check = await new ManifestClient(new HttpClient()).GetAsync(new Uri(Path.Combine(Path.GetFullPath(output), "manifest.json")), CancellationToken.None);

    var total = manifest.Files.Sum(file => file.Size);
    Console.WriteLine($"Published {manifest.Version}");
    Console.WriteLine($"Files: {manifest.Files.Count}");
    Console.WriteLine($"Size: {total / (1024d * 1024d):0.0} MB");
    Console.WriteLine($"Game: {manifest.GameVersion ?? "(not set)"}");
    Console.WriteLine($"Launch: {manifest.Launch.Arguments}");
    Console.WriteLine($"Signed by: {check.SignedBy!.Name} ({check.SignedBy.Fingerprint})");
    Console.WriteLine($"Feed: {Path.GetFullPath(output)}");
    Console.WriteLine("Upload the blobs first, then manifest.json.sig and manifest.json.");
    return 0;
}
catch (Exception ex)
{
    Console.Error.WriteLine(ex.Message);
    return 1;
}

static ECDsa LoadKey(string path)
{
    var key = ECDsa.Create();
    key.ImportFromPem(File.ReadAllText(path));
    if (key.KeySize != 256)
        throw new ArgumentException("The signing key must be ECDSA P-256.");
    return key;
}

static int KeyGen(string path, string name)
{
    if (File.Exists(path))
        throw new IOException($"{path} already exists. Refusing to overwrite a signing key.");
    using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
    File.WriteAllText(path, key.ExportPkcs8PrivateKeyPem());
    Console.Error.WriteLine($"Private key written to {path}. Keep it off the feed host and back it up offline.");
    return PrintPublic(key, name);
}

static int PrintPublic(ECDsa key, string name)
{
    var q = key.ExportParameters(false).Q;
    Console.WriteLine($"new FeedKey(\"{name}\", \"{Convert.ToHexString(q.X!).ToLowerInvariant()}\", \"{Convert.ToHexString(q.Y!).ToLowerInvariant()}\"),");
    return 0;
}

static string Required(string[] args, string name)
{
    var value = Optional(args, name);
    if (string.IsNullOrWhiteSpace(value))
        throw new ArgumentException($"Missing {name}.");
    return value;
}

static string? Optional(string[] args, string name)
{
    for (var i = 0; i < args.Length - 1; i++)
    {
        if (args[i].Equals(name, StringComparison.OrdinalIgnoreCase))
            return args[i + 1];
    }

    return null;
}

static List<ModuleMap> ReadMaps(string[] args)
{
    var maps = new List<ModuleMap>();
    for (var i = 0; i < args.Length - 1; i++)
    {
        if (!args[i].Equals("--map", StringComparison.OrdinalIgnoreCase))
            continue;
        var value = args[i + 1];
        var split = value.IndexOf('=');
        if (split <= 0 || split == value.Length - 1)
            throw new ArgumentException("--map must look like Modules/BHMod=D:\\path\\to\\BHMod");
        maps.Add(new ModuleMap
        {
            Destination = value[..split],
            SourceDirectory = value[(split + 1)..]
        });
    }

    if (maps.Count == 0)
        throw new ArgumentException("Add at least one --map Modules/BHMod=<folder with SubModule.xml>.");
    return maps;
}

static void PrintHelp()
{
    Console.WriteLine("""
        Bannerloader feed publisher

        Builds manifest.json, manifest.json.sig and a blobs folder you can host over HTTPS.
        Point --map at a clean copy of the client module (the folder that contains
        SubModule.xml, bin, GUI, ModuleData and AssetPackages), not the git repo.

        dotnet run --project CILauncher.Pack -- --output D:\feed --key D:\keys\feed.pem --map "Modules/BHMod=D:\clean\BHMod" --map "Modules/BH.Armory=D:\clean\BH.Armory"

        The published version is the <Version> of the module whose Id is BHMod
        (Name "Bloodhold Event"). Bump that value in SubModule.xml on every publish.

        --key feed.pem           Required. The private signing key. Launchers refuse an unsigned feed.
        --version v1.9.0.1       Optional. Must match SubModule.xml if you pass it.
        --notes "text"           Shown in the launcher.
        --launch-args "..."      Optional. Defaults to both Bloodhold mods.

        keygen --out feed.pem [--name 2026-12]   Makes a signing key and prints the line for FeedTrust.cs.
        pubkey --key feed.pem [--name 2026-12]   Prints that line again for an existing key.

        upload --feed D:\feed --token-file t.txt --account <id> --bucket <name> --prefix bloodhold
                                 Sends the feed to Cloudflare R2. Blobs first, manifest last.
        """);
}
