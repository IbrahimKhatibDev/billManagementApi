using System.Net;
using Amazon.Runtime;
using Amazon.S3;
using Amazon.S3.Model;
using BillsMinimalApi.Photos;

namespace BillsMinimalApi.UnitTests;

public sealed class S3ReceiptPhotoStoreTests
{
    private sealed class TrackingMemoryStream(byte[] buffer) : MemoryStream(buffer, writable: false)
    {
        public bool IsDisposed { get; private set; }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                IsDisposed = true;
            }

            base.Dispose(disposing);
        }
    }

    private sealed class TrackingGetObjectResponse(byte[] bytes) : GetObjectResponse
    {
        public TrackingMemoryStream InnerStream { get; } = new(bytes);

        public TrackingGetObjectResponse Init()
        {
            ResponseStream = InnerStream;
            return this;
        }
    }

    private sealed class StubS3Client : AmazonS3Client
    {
        public StubS3Client()
            : base(
                new BasicAWSCredentials("test-access", "test-secret"),
                new AmazonS3Config
                {
                    ServiceURL = "https://example.invalid",
                    AuthenticationRegion = "auto",
                    ForcePathStyle = true,
                })
        {
        }

        public PutObjectRequest? LastPutRequest { get; private set; }
        public byte[]? LastPutBytes { get; private set; }
        public GetObjectRequest? LastGetRequest { get; private set; }
        public DeleteObjectRequest? LastDeleteRequest { get; private set; }

        public Func<GetObjectRequest, GetObjectResponse>? OnGet { get; set; }
        public Func<DeleteObjectRequest, DeleteObjectResponse>? OnDelete { get; set; }

        public override Task<PutObjectResponse> PutObjectAsync(
            PutObjectRequest request, CancellationToken cancellationToken = default)
        {
            LastPutRequest = request;
            using var ms = new MemoryStream();
            request.InputStream.CopyTo(ms);
            LastPutBytes = ms.ToArray();
            return Task.FromResult(new PutObjectResponse());
        }

        public override Task<GetObjectResponse> GetObjectAsync(
            GetObjectRequest request, CancellationToken cancellationToken = default)
        {
            LastGetRequest = request;
            if (OnGet is null)
            {
                throw new InvalidOperationException("OnGet was not configured.");
            }

            return Task.FromResult(OnGet(request));
        }

        public override Task<DeleteObjectResponse> DeleteObjectAsync(
            DeleteObjectRequest request, CancellationToken cancellationToken = default)
        {
            LastDeleteRequest = request;
            if (OnDelete is not null)
            {
                return Task.FromResult(OnDelete(request));
            }

            return Task.FromResult(new DeleteObjectResponse());
        }
    }

    [Fact]
    public async Task Put_sets_r2_compatibility_flags_and_read_disposes_response_and_maps_missing_to_null()
    {
        using var s3 = new StubS3Client();
        var store = new S3ReceiptPhotoStore(s3, "receipts-bucket");
        var key = "receipt-photos/abc123";
        var payload = new byte[] { 10, 20, 30, 40 };

        await store.PutAsync(key, payload, "image/webp", CancellationToken.None);

        Assert.NotNull(s3.LastPutRequest);
        Assert.Equal("receipts-bucket", s3.LastPutRequest.BucketName);
        Assert.Equal(key, s3.LastPutRequest.Key);
        Assert.Equal("image/webp", s3.LastPutRequest.ContentType);
        Assert.True(s3.LastPutRequest.DisablePayloadSigning);
        Assert.True(s3.LastPutRequest.DisableDefaultChecksumValidation);
        Assert.Equal(payload, s3.LastPutBytes);

        // Read returns exact bytes and disposing stream disposes both response and response stream.
        var syncResponse = new TrackingGetObjectResponse(payload).Init();
        s3.OnGet = _ => syncResponse;

        using (var stream = await store.OpenReadAsync(key, CancellationToken.None))
        {
            Assert.NotNull(stream);
            using var ms = new MemoryStream();
            await stream.CopyToAsync(ms);
            Assert.Equal(payload, ms.ToArray());
        }

        Assert.True(syncResponse.InnerStream.IsDisposed);
        Assert.Null(syncResponse.ResponseStream);

        // Async dispose also disposes both response and response stream.
        var asyncResponse = new TrackingGetObjectResponse(payload).Init();
        s3.OnGet = _ => asyncResponse;

        await using (var stream = await store.OpenReadAsync(key, CancellationToken.None))
        {
            Assert.NotNull(stream);
        }

        Assert.True(asyncResponse.InnerStream.IsDisposed);
        Assert.Null(asyncResponse.ResponseStream);

        // 404 NotFound maps to null on OpenReadAsync and succeeds on DeleteAsync.
        s3.OnGet = _ => throw new AmazonS3Exception("Not found") { StatusCode = HttpStatusCode.NotFound };
        Assert.Null(await store.OpenReadAsync(key, CancellationToken.None));

        s3.OnDelete = _ => throw new AmazonS3Exception("Not found") { StatusCode = HttpStatusCode.NotFound };
        await store.DeleteAsync(key, CancellationToken.None);

        // NoSuchKey ErrorCode maps to null on OpenReadAsync and succeeds on DeleteAsync.
        s3.OnGet = _ => throw new AmazonS3Exception("NoSuchKey") { ErrorCode = "NoSuchKey", StatusCode = HttpStatusCode.BadRequest };
        Assert.Null(await store.OpenReadAsync(key, CancellationToken.None));

        s3.OnDelete = _ => throw new AmazonS3Exception("NoSuchKey") { ErrorCode = "NoSuchKey", StatusCode = HttpStatusCode.BadRequest };
        await store.DeleteAsync(key, CancellationToken.None);

        // Non-404 / non-NoSuchKey S3 errors propagate.
        s3.OnGet = _ => throw new AmazonS3Exception("Internal error") { StatusCode = HttpStatusCode.InternalServerError, ErrorCode = "InternalError" };
        await Assert.ThrowsAsync<AmazonS3Exception>(() => store.OpenReadAsync(key, CancellationToken.None));

        s3.OnDelete = _ => throw new AmazonS3Exception("Forbidden") { StatusCode = HttpStatusCode.Forbidden, ErrorCode = "AccessDenied" };
        await Assert.ThrowsAsync<AmazonS3Exception>(() => store.DeleteAsync(key, CancellationToken.None));
    }
}
