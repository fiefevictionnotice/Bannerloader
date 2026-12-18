using System.Security.Cryptography;
using System.Text;

namespace CILauncher.Core;

/// <summary>A public key (ECDSA P-256) the launcher accepts feed signatures from.</summary>
public sealed class FeedKey
{
    public FeedKey(string name, string x, string y)
    {
        Name = name;
        X = FeedTrust.FromHex(x);
        Y = FeedTrust.FromHex(y);
        if (X.Length != 32 || Y.Length != 32)
            throw new ArgumentException("A P-256 public key has two 32-byte coordinates.");
    }

    public string Name { get; }
    public byte[] X { get; }
    public byte[] Y { get; }

    /// <summary>First 16 hex characters of SHA-256(X || Y). Short enough to read out or post on a web page.</summary>
    public string Fingerprint
    {
        get
        {
            using var sha = SHA256.Create();
            var hash = sha.ComputeHash(X.Concat(Y).ToArray());
            return IoCompat.ToHex(hash).ToLowerInvariant().Substring(0, 16);
        }
    }
}

/// <summary>
/// The feed host is not trusted. manifest.json must come with manifest.json.sig, a signature made with a
/// private key that never leaves the publisher's PC. The manifest lists the SHA-256 of every file, so one
/// signature covers the whole mod. Someone who takes over the storage bucket, the DNS name or the TLS
/// certificate still can't make the launcher install anything.
/// </summary>
public sealed class FeedTrust
{
    /// <summary>
    /// Keys built into this launcher. To rotate, add the new key here, ship the launcher, then start signing
    /// with the new key and remove the old one in a later release.
    /// </summary>
    public static FeedTrust BuiltIn { get; } = new(new[]
    {
        // FEED-KEYS-BEGIN ("CILauncher.Pack keygen" prints the line to paste here)
        new FeedKey("2026-12", "e6aa1dce96babc54b4ec2aa38aabe5037278bc8a37bd3979cb87f1a39a2f8893", "d8642917828a5f59f0ad5a9cdcddce833a818a747b24667bcc8bdbe30f57d4fe"),
        // FEED-KEYS-END
    });

    private readonly IReadOnlyList<FeedKey> _keys;

    public FeedTrust(IEnumerable<FeedKey> keys) => _keys = keys.ToList();

    public IReadOnlyList<FeedKey> Keys => _keys;

    /// <summary>Returns the key that signed these exact bytes, or throws.</summary>
    public FeedKey Verify(byte[] manifestBytes, string? signatureText)
    {
        byte[] signature;
        try
        {
            signature = Convert.FromBase64String((signatureText ?? "").Trim());
        }
        catch (FormatException)
        {
            throw new ManifestException("The mod feed's signature is unreadable. Nothing was installed.") { TrustFailure = true };
        }

        // P-256 signatures in the fixed r||s form are 64 bytes.
        if (signature.Length == 64)
        {
            foreach (var key in _keys)
            {
                try
                {
                    using var ecdsa = ECDsa.Create(new ECParameters
                    {
                        Curve = ECCurve.NamedCurves.nistP256,
                        Q = new ECPoint { X = key.X, Y = key.Y }
                    });
                    if (ecdsa.VerifyData(manifestBytes, signature, HashAlgorithmName.SHA256))
                        return key;
                }
                catch (CryptographicException)
                {
                    // A key that isn't a valid curve point can't have signed anything.
                }
            }
        }

        throw new ManifestException("The mod feed isn't signed by the mod team's key. Nothing was installed.") { TrustFailure = true };
    }

    public static byte[] FromHex(string hex)
    {
        hex = (hex ?? "").Trim();
        if (hex.Length % 2 != 0)
            throw new ArgumentException("Hex text has an odd length.");
        var bytes = new byte[hex.Length / 2];
        for (var i = 0; i < bytes.Length; i++)
            bytes[i] = Convert.ToByte(hex.Substring(i * 2, 2), 16);
        return bytes;
    }

    public static Uri SignatureUri(Uri manifestUri)
    {
        if (manifestUri.IsFile)
            return new Uri(manifestUri.LocalPath + ".sig");
        return new UriBuilder(manifestUri) { Path = manifestUri.AbsolutePath + ".sig" }.Uri;
    }
}

/// <summary>
/// Refuses a manifest older than one this PC has already accepted, so a host can't replay an old signed
/// version that had a bug. To go back to old files on purpose, publish them again: the publisher stamps a
/// new date.
/// </summary>
public static class RollbackGuard
{
    private static readonly object Sync = new();

    public static void Check(string statePath, Uri feed, ModpackManifest manifest)
    {
        if (manifest.PublishedAt == null)
            throw new ManifestException("The mod feed has no publish date. Nothing was installed.") { TrustFailure = true };

        lock (Sync)
        {
            var state = Load(statePath);
            var key = feed.ToString();
            if (state.TryGetValue(key, out var seen) && manifest.PublishedAt.Value < seen)
                throw new ManifestException(
                    $"The mod feed offered an older release ({manifest.PublishedAt.Value:u}) than one this PC already saw ({seen:u}). Nothing was installed.") { TrustFailure = true };

            if (!state.TryGetValue(key, out seen) || manifest.PublishedAt.Value > seen)
            {
                state[key] = manifest.PublishedAt.Value;
                Save(statePath, state);
            }
        }
    }

    private static Dictionary<string, DateTimeOffset> Load(string path)
    {
        try
        {
            if (File.Exists(path))
                return System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, DateTimeOffset>>(File.ReadAllText(path))
                       ?? new Dictionary<string, DateTimeOffset>();
        }
        catch (Exception ex) when (ex is IOException || ex is System.Text.Json.JsonException || ex is UnauthorizedAccessException)
        {
            // A damaged state file must not lock the player out. The signature check still applies.
        }

        return new Dictionary<string, DateTimeOffset>();
    }

    private static void Save(string path, Dictionary<string, DateTimeOffset> state)
    {
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);
        File.WriteAllText(path, System.Text.Json.JsonSerializer.Serialize(state), new UTF8Encoding(false));
    }
}

/// <summary>What an update would change, in plain text, for players who want to look before installing.</summary>
public static class UpdateSummary
{
    public static bool IsCode(string path)
        => path.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)
           || path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);

    public static string Describe(ModpackManifest manifest, Uri feed, InstallPlan plan, string? installedVersion)
    {
        var text = new StringBuilder();
        text.AppendLine(string.IsNullOrEmpty(installedVersion)
            ? $"Install {manifest.Version}"
            : $"Update {installedVersion} to {manifest.Version}");
        text.AppendLine();
        text.AppendLine($"From: {(feed.IsFile ? feed.LocalPath : feed.Host)}");
        if (manifest.SignedBy != null)
            text.AppendLine($"Signed by key: {manifest.SignedBy.Name} ({manifest.SignedBy.Fingerprint})");
        if (manifest.PublishedAt != null)
            text.AppendLine($"Published: {manifest.PublishedAt.Value.ToLocalTime():yyyy-MM-dd HH:mm}");
        text.AppendLine();

        var megabytes = plan.Download.Sum(file => file.Size) / (1024d * 1024d);
        var code = plan.Download.Where(file => IsCode(file.Path)).OrderBy(file => file.Path, StringComparer.OrdinalIgnoreCase).ToList();
        text.AppendLine($"Download: {plan.Download.Count} files, {megabytes:0.0} MB");
        text.AppendLine($"Already correct: {plan.Reuse.Count} files");
        text.AppendLine($"Remove: {plan.Remove.Count} files");
        text.AppendLine();
        text.AppendLine(code.Count == 0 ? "No program files (.dll, .exe) change." : $"Program files that change ({code.Count}):");
        foreach (var file in code.Take(12))
            text.AppendLine($"  {file.Path}\n    SHA-256 {file.Sha256}");
        if (code.Count > 12)
            text.AppendLine($"  and {code.Count - 12} more");
        return text.ToString().TrimEnd();
    }
}
