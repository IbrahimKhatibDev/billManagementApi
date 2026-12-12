namespace BillsMinimalApi.Photos;

public interface IReceiptPhotoStore
{
    Task PutAsync(string storageKey, ReadOnlyMemory<byte> bytes, string contentType, CancellationToken cancellationToken);

    Task<Stream?> OpenReadAsync(string storageKey, CancellationToken cancellationToken);

    Task DeleteAsync(string storageKey, CancellationToken cancellationToken);
}
