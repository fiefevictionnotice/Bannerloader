using System.Net.Http.Headers;
using System.Text;

namespace CILauncher.Core;

public sealed class ManifestClient
{
    public const int MaxManifestBytes = 8 * 1024 * 1024;
    public const int MaxSignatureBytes = 4096;

    private readonly HttpClient _http;
    private readonly FeedTrust _trust;
    private readonly string? _rollbackStatePath;

    /// <param name="trust">Keys to accept. Defaults to the keys built into the launcher.</param>
    /// <param name="rollbackStatePath">Where to remember the newest release seen. Null skips that check.</param>
    public ManifestClient(HttpClient http, FeedTrust? trust = null, string? rollbackStatePath = null)
    {
        _http = http;
        _trust = trust ?? FeedTrust.BuiltIn;
        _rollbackStatePath = rollbackStatePath;
    }

    public async Task<ModpackManifest> GetAsync(Uri uri, CancellationToken cancellationToken)
    {
        FeedAddress.EnsureAllowed(uri);
        ModpackManifest manifest;
        try
        {
            manifest = await FetchVerifiedAsync(uri, cancellationToken).ConfigureAwait(false);
        }
        catch (ManifestException)
        {
            // manifest.json and manifest.json.sig are two uploads. A check that lands between them sees a
            // mismatched pair, so look once more before reporting a bad signature.
            await Task.Delay(TimeSpan.FromSeconds(2), cancellationToken).ConfigureAwait(false);
            manifest = await FetchVerifiedAsync(uri, cancellationToken).ConfigureAwait(false);
        }

        if (_rollbackStatePath != null)
            RollbackGuard.Check(_rollbackStatePath, uri, manifest);
        return manifest;
    }

    private async Task<ModpackManifest> FetchVerifiedAsync(Uri uri, CancellationToken cancellationToken)
    {
        var signatureUri = FeedTrust.SignatureUri(uri);
        var bytes = await ReadAsync(uri, MaxManifestBytes, "Manifest", cancellationToken).ConfigureAwait(false);
        byte[] signature;
        try
        {
            signature = await ReadAsync(signatureUri, MaxSignatureBytes, "Signature", cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is ManifestException || ex is FileNotFoundException || ex is DirectoryNotFoundException)
        {
            throw new ManifestException("The mod feed has no signature (manifest.json.sig). Nothing was installed.") { TrustFailure = true };
        }

        // Verify the exact bytes before any of them are parsed.
        var signer = _trust.Verify(bytes, Encoding.ASCII.GetString(signature));
        var json = Encoding.UTF8.GetString(bytes);
        if (json.Length > 0 && json[0] == '﻿')
            json = json.Substring(1);
        var manifest = ManifestJson.Parse(json);
        manifest.SignedBy = signer;
        return manifest;
    }

    private async Task<byte[]> ReadAsync(Uri uri, int limit, string what, CancellationToken cancellationToken)
    {
        if (uri.IsFile)
        {
            if (new FileInfo(uri.LocalPath).Length > limit)
                throw new ManifestException($"{what} is too large.");
            return await Task.Run(() => File.ReadAllBytes(uri.LocalPath), cancellationToken).ConfigureAwait(false);
        }

        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.CacheControl = new CacheControlHeaderValue { NoCache = true, NoStore = true };
        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
            throw new ManifestException($"Feed returned {(int)response.StatusCode}.");
        var declared = response.Content.Headers.ContentLength;
        if (declared > limit)
            throw new ManifestException($"{what} is too large.");

        using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        var total = 0;
        int read;
        while ((read = await stream.ReadAsync(chunk, 0, chunk.Length, cancellationToken).ConfigureAwait(false)) > 0)
        {
            total += read;
            if (total > limit)
                throw new ManifestException($"{what} is too large.");
            buffer.Write(chunk, 0, read);
        }

        return buffer.ToArray();
    }
}
