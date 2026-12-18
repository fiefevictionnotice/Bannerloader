using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Amazon.Runtime;
using Amazon.S3;
using Amazon.S3.Model;
using Amazon.S3.Transfer;

namespace CILauncher.Pack;

/// <summary>
/// Sends a packed feed to Cloudflare R2 over its S3 API. The plain Cloudflare API refuses objects over
/// 300 MB; the armory has several, up to 1.8 GB, so those go up in parts.
/// </summary>
internal static class R2Upload
{
    public static async Task<int> RunAsync(string feed, string tokenFile, string account, string bucket, string prefix)
    {
        var token = File.ReadAllText(tokenFile).Trim();
        using var s3 = await ConnectAsync(token, account);

        var have = new Dictionary<string, long>(StringComparer.Ordinal);
        var request = new ListObjectsV2Request { BucketName = bucket, Prefix = prefix + "/" };
        ListObjectsV2Response page;
        do
        {
            page = await s3.ListObjectsV2Async(request);
            foreach (var item in page.S3Objects ?? new List<S3Object>())
                have[item.Key] = item.Size ?? 0;
            request.ContinuationToken = page.NextContinuationToken;
        } while (page.IsTruncated == true);

        // Blobs are named by their SHA-256, so one that is there at the right size never needs sending again.
        var blobs = new DirectoryInfo(Path.Combine(feed, "blobs")).GetFiles();
        var todo = blobs.Where(blob => !have.TryGetValue($"{prefix}/blobs/{blob.Name}", out var size) || size != blob.Length).OrderBy(blob => blob.Length).ToList();
        var total = todo.Sum(blob => blob.Length);
        Console.WriteLine($"Blobs: {blobs.Length - todo.Count} already there, {todo.Count} to send ({total / 1e6:0.0} MB).");

        using var transfer = new TransferUtility(s3, new TransferUtilityConfig { ConcurrentServiceRequests = 6, MinSizeBeforePartUpload = 64L * 1024 * 1024 });
        long sent = 0;
        var done = 0;
        await Parallel.ForEachAsync(todo, new ParallelOptions { MaxDegreeOfParallelism = 4 }, async (blob, cancellation) =>
        {
            await SendAsync(transfer, bucket, $"{prefix}/blobs/{blob.Name}", blob.FullName, "application/octet-stream", "public, max-age=31536000, immutable", cancellation);
            var bytes = Interlocked.Add(ref sent, blob.Length);
            var count = Interlocked.Increment(ref done);
            if (count % 50 == 0 || blob.Length > 50_000_000 || count == todo.Count)
                Console.WriteLine($"  {count}/{todo.Count}  {bytes / 1e6:0.0} / {total / 1e6:0.0} MB");
        });

        // Last, so players never see a manifest that points at files that aren't there yet.
        await SendAsync(transfer, bucket, $"{prefix}/manifest.json.sig", Path.Combine(feed, "manifest.json.sig"), "text/plain", "no-store", default);
        await SendAsync(transfer, bucket, $"{prefix}/manifest.json", Path.Combine(feed, "manifest.json"), "application/json", "no-store", default);
        Console.WriteLine("Manifest and signature sent.");
        return 0;
    }

    private static Task SendAsync(TransferUtility transfer, string bucket, string key, string file, string type, string cache, CancellationToken cancellation)
    {
        var upload = new TransferUtilityUploadRequest
        {
            BucketName = bucket,
            Key = key,
            FilePath = file,
            ContentType = type,
            PartSize = 64L * 1024 * 1024,
            DisablePayloadSigning = true
        };
        upload.Headers.CacheControl = cache;
        return transfer.UploadAsync(upload, cancellation);
    }

    /// <summary>R2 takes a Cloudflare API token as an S3 key: the ID is the token's ID, the secret is its SHA-256.</summary>
    private static async Task<AmazonS3Client> ConnectAsync(string token, string account)
    {
        using var http = new HttpClient();
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        string? id = null;
        foreach (var url in new[] { "https://api.cloudflare.com/client/v4/user/tokens/verify", $"https://api.cloudflare.com/client/v4/accounts/{account}/tokens/verify" })
        {
            using var response = await http.GetAsync(url);
            if (!response.IsSuccessStatusCode)
                continue;
            id = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.GetProperty("result").GetProperty("id").GetString();
            break;
        }

        if (id == null)
            throw new InvalidOperationException("Cloudflare does not accept this token.");
        return new AmazonS3Client(new BasicAWSCredentials(id, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token))).ToLowerInvariant()), new AmazonS3Config
        {
            ServiceURL = $"https://{account}.r2.cloudflarestorage.com",
            AuthenticationRegion = "auto",
            ForcePathStyle = true,
            RequestChecksumCalculation = RequestChecksumCalculation.WHEN_REQUIRED,
            ResponseChecksumValidation = ResponseChecksumValidation.WHEN_REQUIRED,
            Timeout = TimeSpan.FromMinutes(30),
            MaxErrorRetry = 6
        });
    }
}
