using System.Data;
using BillsMinimalApi.Data;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace BillsMinimalApi.Photos;

/// <summary>
/// Drains due <see cref="Models.PendingPhotoDeletion"/> outbox rows in small
/// leased batches so object storage deletes never hold a database transaction
/// open and transient storage failures retry with exponential backoff.
/// </summary>
public sealed class PhotoDeletionProcessor
{
    public const int BatchSize = 20;

    public static readonly TimeSpan LeaseDuration = TimeSpan.FromMinutes(5);

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IReceiptPhotoStore _store;
    private readonly TimeProvider _time;
    private readonly ILogger<PhotoDeletionProcessor> _logger;

    public PhotoDeletionProcessor(
        IServiceScopeFactory scopeFactory,
        IReceiptPhotoStore store,
        TimeProvider time,
        ILogger<PhotoDeletionProcessor> logger)
    {
        ArgumentNullException.ThrowIfNull(scopeFactory);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(logger);

        _scopeFactory = scopeFactory;
        _store = store;
        _time = time;
        _logger = logger;
    }

    public async Task<int> DrainOnceAsync(CancellationToken cancellationToken)
    {
        var claimed = await ClaimBatchAsync(cancellationToken).ConfigureAwait(false);
        if (claimed.Count == 0)
        {
            return 0;
        }

        foreach (var item in claimed)
        {
            try
            {
                await _store.DeleteAsync(item.StorageKey, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                var nextAttempt = _time.GetUtcNow().UtcDateTime + PhotoDeletionBackoff.ComputeDelay(item.Attempts);
                _logger.LogWarning(
                    "Photo deletion failed for key {StorageKey} (attempt {Attempts}): {ExceptionType}",
                    item.StorageKey,
                    item.Attempts,
                    ex.GetType().Name);

                await RescheduleAsync(item.Id, nextAttempt, cancellationToken).ConfigureAwait(false);
                continue;
            }

            await DeleteOutboxRowAsync(item.Id, cancellationToken).ConfigureAwait(false);
        }

        return claimed.Count;
    }

    private async Task<List<ClaimedDeletion>> ClaimBatchAsync(CancellationToken cancellationToken)
    {
        await using var scope = _scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var now = _time.GetUtcNow().UtcDateTime;
        var leaseUntil = now + LeaseDuration;

        var strategy = db.Database.CreateExecutionStrategy();
        return await strategy.ExecuteAsync(async ct =>
        {
            var connection = (NpgsqlConnection)db.Database.GetDbConnection();
            var wasClosed = connection.State != ConnectionState.Open;
            if (wasClosed)
            {
                await connection.OpenAsync(ct).ConfigureAwait(false);
            }

            try
            {
                await using var cmd = connection.CreateCommand();
                cmd.CommandText = """
                    UPDATE "PendingPhotoDeletions"
                    SET "Attempts" = "Attempts" + 1,
                        "NextAttemptAt" = @leaseUntil
                    WHERE "Id" IN (
                        SELECT "Id"
                        FROM "PendingPhotoDeletions"
                        WHERE "NextAttemptAt" <= @now
                        ORDER BY "NextAttemptAt", "Id"
                        LIMIT @batchSize
                        FOR UPDATE SKIP LOCKED
                    )
                    RETURNING "Id", "StorageKey", "Attempts";
                    """;

                cmd.Parameters.Add(new NpgsqlParameter<DateTime>("leaseUntil", leaseUntil));
                cmd.Parameters.Add(new NpgsqlParameter<DateTime>("now", now));
                cmd.Parameters.Add(new NpgsqlParameter<int>("batchSize", BatchSize));

                var rows = new List<ClaimedDeletion>(BatchSize);
                await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
                while (await reader.ReadAsync(ct).ConfigureAwait(false))
                {
                    rows.Add(new ClaimedDeletion(
                        reader.GetInt64(0),
                        reader.GetString(1),
                        reader.GetInt32(2)));
                }

                return rows;
            }
            finally
            {
                if (wasClosed)
                {
                    await connection.CloseAsync().ConfigureAwait(false);
                }
            }
        }, cancellationToken).ConfigureAwait(false);
    }

    private async Task DeleteOutboxRowAsync(long id, CancellationToken cancellationToken)
    {
        await using var scope = _scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        await db.PendingPhotoDeletions
            .Where(d => d.Id == id)
            .ExecuteDeleteAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    private async Task RescheduleAsync(long id, DateTime nextAttempt, CancellationToken cancellationToken)
    {
        await using var scope = _scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        await db.PendingPhotoDeletions
            .Where(d => d.Id == id)
            .ExecuteUpdateAsync(
                setters => setters.SetProperty(d => d.NextAttemptAt, nextAttempt),
                cancellationToken)
            .ConfigureAwait(false);
    }

    private sealed record ClaimedDeletion(long Id, string StorageKey, int Attempts);
}
