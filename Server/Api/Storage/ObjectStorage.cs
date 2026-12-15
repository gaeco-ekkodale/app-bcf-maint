// Copyright (c) 2025 Ekkodale GmbH. All rights reserved.
//
// This file is part of the gaeco platform system.
//
// Use of this file is governed by the terms of the license
// in LICENSE.md at the root of this repository.
// Unauthorized copying, modification, distribution, or use of this file,
// via any medium, is strictly prohibited except as expressly permitted
// under that license.

using Amazon.Runtime;
using Amazon.S3;
using Amazon.S3.Model;
using Amazon.S3.Util;
using Gaeco.BcfMaint.Api.Options;
using Microsoft.Extensions.Options;

namespace Gaeco.BcfMaint.Api.Storage;

public sealed record StoredObject(string Bucket, string ObjectKey, long Size, string ContentType);

public sealed record PresignedUrl(string Url, DateTimeOffset ExpiresAt);

/// <summary>Binary content of bcfMaint in gaeco-s3: snapshots, bitmaps, documents, BIM snippets.</summary>
public interface IObjectStorage
{
    string Bucket { get; }

    Task<StoredObject> PutAsync(string objectKey, Stream content, string contentType, CancellationToken cancellationToken = default);

    /// <summary>The object as a stream, or null when it does not exist.</summary>
    Task<(Stream Content, string ContentType)?> GetAsync(string objectKey, CancellationToken cancellationToken = default);

    Task<PresignedUrl> PresignGetAsync(string objectKey, string? downloadName = null);

    Task EnsureBucketAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// S3 client for gaeco-s3 (SeaweedFS): path style, s3v4. Two clients: one against the internal
/// service URL for transfers, one against the public URL for presigning (the host is signed).
/// </summary>
public sealed class S3ObjectStorage : IObjectStorage, IDisposable
{
    private readonly AmazonS3Client _client;
    private readonly AmazonS3Client _presigner;
    private readonly ObjectStorageOptions _options;
    private readonly TimeProvider _clock;

    public S3ObjectStorage(IOptions<ObjectStorageOptions> options, TimeProvider clock)
    {
        _options = options.Value;
        _clock = clock;
        var credentials = new BasicAWSCredentials(_options.AccessKey, _options.SecretKey);
        _client = new AmazonS3Client(credentials, Config(_options.ServiceUrl));
        _presigner = new AmazonS3Client(credentials, Config(_options.EffectivePublicUrl));
    }

    public string Bucket => _options.Bucket;

    public async Task<StoredObject> PutAsync(string objectKey, Stream content, string contentType, CancellationToken cancellationToken = default)
    {
        // S3 needs the length up front without chunked encoding; small BCF payloads are buffered.
        var buffer = content.CanSeek ? content : await Buffer(content, cancellationToken);
        var size = buffer.Length - buffer.Position;
        if (size > _options.MaxUploadBytes)
            throw new Bcf.BcfException(StatusCodes.Status413PayloadTooLarge, $"The upload exceeds {_options.MaxUploadBytes} bytes.");

        await _client.PutObjectAsync(new PutObjectRequest
        {
            BucketName = _options.Bucket,
            Key = objectKey,
            InputStream = buffer,
            ContentType = contentType,
            AutoCloseStream = false,
            UseChunkEncoding = false,
        }, cancellationToken);
        return new StoredObject(_options.Bucket, objectKey, size, contentType);
    }

    public async Task<(Stream Content, string ContentType)?> GetAsync(string objectKey, CancellationToken cancellationToken = default)
    {
        try
        {
            var response = await _client.GetObjectAsync(_options.Bucket, objectKey, cancellationToken);
            return (response.ResponseStream, response.Headers.ContentType ?? "application/octet-stream");
        }
        catch (AmazonS3Exception exception) when (exception.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            return null;
        }
    }

    public async Task<PresignedUrl> PresignGetAsync(string objectKey, string? downloadName = null)
    {
        var expiresAt = _clock.GetUtcNow().AddSeconds(_options.UrlTtlSeconds);
        var request = new GetPreSignedUrlRequest
        {
            BucketName = _options.Bucket,
            Key = objectKey,
            Verb = HttpVerb.GET,
            Expires = expiresAt.UtcDateTime,
            Protocol = _options.EffectivePublicUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ? Protocol.HTTPS : Protocol.HTTP,
        };
        if (downloadName is not null)
            request.ResponseHeaderOverrides.ContentDisposition = $"attachment; filename=\"{downloadName.Replace("\"", "'")}\"";
        return new PresignedUrl(await _presigner.GetPreSignedURLAsync(request), expiresAt);
    }

    public async Task EnsureBucketAsync(CancellationToken cancellationToken = default)
    {
        if (!await AmazonS3Util.DoesS3BucketExistV2Async(_client, _options.Bucket))
            await _client.PutBucketAsync(new PutBucketRequest { BucketName = _options.Bucket }, cancellationToken);
    }

    public void Dispose()
    {
        _client.Dispose();
        _presigner.Dispose();
    }

    private AmazonS3Config Config(string url) => new()
    {
        ServiceURL = url.TrimEnd('/'),
        ForcePathStyle = true,
        AuthenticationRegion = _options.Region,
    };

    private static async Task<MemoryStream> Buffer(Stream content, CancellationToken cancellationToken)
    {
        var memory = new MemoryStream();
        await content.CopyToAsync(memory, cancellationToken);
        memory.Position = 0;
        return memory;
    }
}

/// <summary>Object keys: one prefix per project, so a project can be exported or removed as a whole.</summary>
public static class ObjectKeys
{
    public static string Snapshot(Guid project, Guid topic, Guid viewpoint, string type) =>
        $"projects/{project:D}/topics/{topic:D}/viewpoints/{viewpoint:D}/snapshot.{type}";

    public static string Bitmap(Guid project, Guid topic, Guid viewpoint, Guid bitmap, string type) =>
        $"projects/{project:D}/topics/{topic:D}/viewpoints/{viewpoint:D}/bitmaps/{bitmap:D}.{type}";

    public static string Document(Guid project, Guid document) => $"projects/{project:D}/documents/{document:D}";

    public static string Snippet(Guid project, Guid topic) => $"projects/{project:D}/topics/{topic:D}/snippet";
}
