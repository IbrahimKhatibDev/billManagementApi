using BillsMinimalApi.Photos;

namespace BillsMinimalApi.UnitTests;

public sealed class LocalFileReceiptPhotoStoreTests : IDisposable
{
    private readonly string _parentDir;
    private readonly string _rootDir;

    public LocalFileReceiptPhotoStoreTests()
    {
        _parentDir = Path.Combine(Path.GetTempPath(), $"bills-photo-tests-{Guid.NewGuid():N}");
        _rootDir = Path.Combine(_parentDir, "store");
        Directory.CreateDirectory(_rootDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_parentDir))
        {
            Directory.Delete(_parentDir, recursive: true);
        }
    }

    [Fact]
    public async Task Round_trip_put_read_overwrite_and_idempotent_delete()
    {
        var store = new LocalFileReceiptPhotoStore(_rootDir);
        var key = PhotoStorageKeys.NewKey();
        Assert.StartsWith("receipt-photos/", key, StringComparison.Ordinal);

        var firstBytes = new byte[] { 1, 2, 3, 4, 5 };
        await store.PutAsync(key, firstBytes, "image/webp", CancellationToken.None);

        await using (var readStream = await store.OpenReadAsync(key, CancellationToken.None))
        {
            Assert.NotNull(readStream);
            using var ms = new MemoryStream();
            await readStream.CopyToAsync(ms);
            Assert.Equal(firstBytes, ms.ToArray());
        }

        var secondBytes = new byte[] { 9, 8, 7, 6 };
        await store.PutAsync(key, secondBytes, "image/webp", CancellationToken.None);

        Assert.Empty(Directory.EnumerateFiles(_rootDir, "*.tmp", SearchOption.AllDirectories));

        await using (var readStream = await store.OpenReadAsync(key, CancellationToken.None))
        {
            Assert.NotNull(readStream);
            using var ms = new MemoryStream();
            await readStream.CopyToAsync(ms);
            Assert.Equal(secondBytes, ms.ToArray());
        }

        await store.DeleteAsync(key, CancellationToken.None);
        Assert.Null(await store.OpenReadAsync(key, CancellationToken.None));

        // Idempotent delete on already-deleted and never-created keys.
        await store.DeleteAsync(key, CancellationToken.None);
        await store.DeleteAsync("receipt-photos/missing", CancellationToken.None);
        Assert.Null(await store.OpenReadAsync("receipt-photos/missing", CancellationToken.None));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("../escape.jpg")]
    [InlineData("receipt-photos/../../escape")]
    [InlineData("/etc/passwd")]
    [InlineData(@"receipt-photos\a.jpg")]
    public async Task Path_traversal_and_invalid_keys_are_rejected(string badKey)
    {
        var store = new LocalFileReceiptPhotoStore(_rootDir);
        var payload = new byte[] { 1, 2, 3 };

        await Assert.ThrowsAsync<ArgumentException>(() =>
            store.PutAsync(badKey, payload, "image/webp", CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            store.OpenReadAsync(badKey, CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            store.DeleteAsync(badKey, CancellationToken.None));

        Assert.False(File.Exists(Path.Combine(_parentDir, "escape.jpg")));
        Assert.False(File.Exists(Path.Combine(_parentDir, "escape")));
        Assert.Empty(Directory.EnumerateFiles(_rootDir, "*", SearchOption.AllDirectories));
    }
}
