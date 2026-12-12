using BillsMinimalApi.Contracts;
using BillsMinimalApi.Receipts;
using Microsoft.Extensions.Logging.Abstractions;

namespace BillsMinimalApi.UnitTests;

public sealed class TwoTierReceiptReaderTests
{
    private static readonly ReceiptImage RawPhoto = new("image/jpeg", new byte[] { 1, 2, 3 });
    private static readonly ReceiptImage NormalizedPhoto = new("image/jpeg", new byte[] { 9, 8, 7 });

    private sealed class StubReader(
        Func<IReadOnlyList<ReceiptImage>, CancellationToken, Task<ReceiptReaderResult>> handler) : IReceiptReader
    {
        public int Calls { get; private set; }

        public List<IReadOnlyList<ReceiptImage>> ReceivedImages { get; } = new();

        public Task<ReceiptReaderResult> ReadAsync(IReadOnlyList<ReceiptImage> images, CancellationToken cancellationToken)
        {
            Calls++;
            ReceivedImages.Add(images);
            return handler(images, cancellationToken);
        }
    }

    private static RawReceiptReading MakeReading(
        string? merchant = "Corner Grocery",
        decimal? total = 11.30m,
        List<RawReceiptItem>? items = null,
        string? note = null) =>
        new()
        {
            Merchant = merchant,
            Date = "2026-12-03",
            DateOrderClear = true,
            Total = total,
            Category = "Groceries",
            Items = items ?? new List<RawReceiptItem> { new() { Name = "Item", Amount = 10.00m } },
            Note = note,
        };

    [Fact]
    public async Task Taxed_canadian_receipt_and_non_receipt_stay_on_tier_one()
    {
        // (a) $10.00 item + $11.30 total (13% HST) stays on Tier 1.
        {
            var taxedReading = MakeReading(
                merchant: "Loblaws",
                total: 11.30m,
                items: new List<RawReceiptItem> { new() { Name = "Soap", Amount = 10.00m } });

            var primary = new StubReader((_, _) => Task.FromResult(
                ReceiptReaderResult.Read(taxedReading, "gemini-2.5-flash-lite", 100, 20, 50)));
            var fallback = new StubReader((_, _) => throw new InvalidOperationException("Fallback should not be called."));
            var reader = new TwoTierReceiptReader(
                primary, fallback, NullLogger<TwoTierReceiptReader>.Instance, normalizer: imgs => imgs);

            var result = await reader.ReadAsync(new[] { RawPhoto }, CancellationToken.None);

            Assert.Equal(1, primary.Calls);
            Assert.Equal(0, fallback.Calls);
            Assert.False(result.Escalated);
            Assert.Same(taxedReading, result.Reading);
            Assert.Equal("gemini-2.5-flash-lite", result.Model);
            Assert.Equal(100, result.InputTokens);
            Assert.Equal(20, result.OutputTokens);
            Assert.Equal(50, result.CachedInputTokens);
        }

        // (b) Explicit non-receipt stays on Tier 1.
        {
            var nonReceipt = new RawReceiptReading
            {
                Merchant = null,
                Date = null,
                DateOrderClear = true,
                Total = null,
                Category = "Other",
                Items = new List<RawReceiptItem>(),
                Note = "This photo is not a receipt.",
            };

            var primary = new StubReader((_, _) => Task.FromResult(
                ReceiptReaderResult.Read(nonReceipt, "gemini-2.5-flash-lite", 80, 15)));
            var fallback = new StubReader((_, _) => throw new InvalidOperationException("Fallback should not be called."));
            var reader = new TwoTierReceiptReader(
                primary, fallback, NullLogger<TwoTierReceiptReader>.Instance, normalizer: imgs => imgs);

            var result = await reader.ReadAsync(new[] { RawPhoto }, CancellationToken.None);

            Assert.Equal(1, primary.Calls);
            Assert.Equal(0, fallback.Calls);
            Assert.False(result.Escalated);
            Assert.Same(nonReceipt, result.Reading);
        }
    }

    [Fact]
    public async Task Weak_reads_and_tier_one_failures_escalate_once_to_tier_two_with_combined_tokens()
    {
        var tierTwoReading = MakeReading(
            merchant: "FreshCo",
            total: 15.00m,
            items: new List<RawReceiptItem> { new() { Name = "Apples", Amount = 15.00m } });

        var triggers = new ReceiptReaderResult[]
        {
            // 1. Tier 1 failed / null reading
            ReceiptReaderResult.Failed(ReceiptReadings.CouldNotRead, "gemini-2.5-flash-lite", 500, 10, 200),
            // 2. total == null on real receipt
            ReceiptReaderResult.Read(MakeReading(merchant: "FreshCo", total: null), "gemini-2.5-flash-lite", 500, 10, 200),
            // 3. merchant == null on real receipt
            ReceiptReaderResult.Read(MakeReading(merchant: null, total: 15.00m), "gemini-2.5-flash-lite", 500, 10, 200),
            // 4. item with amount == null
            ReceiptReaderResult.Read(
                MakeReading(
                    merchant: "FreshCo",
                    total: 15.00m,
                    items: new List<RawReceiptItem> { new() { Name = "Smudged", Amount = null } }),
                "gemini-2.5-flash-lite", 500, 10, 200),
            // 5. sum(items) > total + 0.01m
            ReceiptReaderResult.Read(
                MakeReading(
                    merchant: "FreshCo",
                    total: 10.00m,
                    items: new List<RawReceiptItem> { new() { Name = "Item", Amount = 10.02m } }),
                "gemini-2.5-flash-lite", 500, 10, 200),
        };

        foreach (var tierOneResult in triggers)
        {
            var primary = new StubReader((_, _) => Task.FromResult(tierOneResult));
            var fallback = new StubReader((_, _) => Task.FromResult(
                ReceiptReaderResult.Read(tierTwoReading, "gemini-2.5-flash", 700, 40, 300)));
            var reader = new TwoTierReceiptReader(
                primary, fallback, NullLogger<TwoTierReceiptReader>.Instance, normalizer: imgs => imgs);

            var result = await reader.ReadAsync(new[] { RawPhoto }, CancellationToken.None);

            Assert.Equal(1, primary.Calls);
            Assert.Equal(1, fallback.Calls);
            Assert.True(result.Escalated);
            Assert.Same(tierTwoReading, result.Reading);
            Assert.Equal("gemini-2.5-flash", result.Model);
            Assert.Equal(1200, result.InputTokens);
            Assert.Equal(50, result.OutputTokens);
            Assert.Equal(500, result.CachedInputTokens);
        }
    }

    [Fact]
    public async Task Tier_two_failure_preserves_tier_one_partial_reading()
    {
        var partialReading = MakeReading(
            merchant: "Metro",
            total: 20.00m,
            items: new List<RawReceiptItem>
            {
                new() { Name = "Milk", Amount = 5.00m },
                new() { Name = "Blurry item", Amount = null },
            });

        var primary = new StubReader((_, _) => Task.FromResult(
            ReceiptReaderResult.Read(partialReading, "gemini-2.5-flash-lite", 400, 35, null)));
        var fallback = new StubReader((_, _) => Task.FromResult(
            ReceiptReaderResult.Failed(ReceiptReadings.CouldNotRead, "gemini-2.5-flash", 600, null, 150)));
        var reader = new TwoTierReceiptReader(
            primary, fallback, NullLogger<TwoTierReceiptReader>.Instance, normalizer: imgs => imgs);

        var result = await reader.ReadAsync(new[] { RawPhoto }, CancellationToken.None);

        Assert.Equal(1, primary.Calls);
        Assert.Equal(1, fallback.Calls);
        Assert.True(result.Escalated);
        Assert.Null(result.FailureReason);
        Assert.Same(partialReading, result.Reading);
        Assert.Equal("gemini-2.5-flash-lite", result.Model);
        Assert.Equal(1000, result.InputTokens);
        Assert.Equal(35, result.OutputTokens);
        Assert.Equal(150, result.CachedInputTokens);
    }

    [Fact]
    public async Task Tier_one_timeout_leaves_budget_for_tier_two_to_succeed()
    {
        var tierTwoReading = MakeReading(merchant: "Shoppers", total: 24.50m);

        var primary = new StubReader(async (_, ct) =>
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            throw new InvalidOperationException("unreachable");
        });
        var fallback = new StubReader((_, ct) =>
        {
            Assert.False(ct.IsCancellationRequested);
            return Task.FromResult(ReceiptReaderResult.Read(tierTwoReading, "gemini-2.5-flash", 800, 50));
        });

        var reader = new TwoTierReceiptReader(
            primary,
            fallback,
            NullLogger<TwoTierReceiptReader>.Instance,
            totalTimeout: TimeSpan.FromSeconds(2),
            primaryTimeout: TimeSpan.FromMilliseconds(100),
            normalizer: imgs => imgs);

        var result = await reader.ReadAsync(new[] { RawPhoto }, CancellationToken.None);

        Assert.Equal(1, primary.Calls);
        Assert.Equal(1, fallback.Calls);
        Assert.True(result.Escalated);
        Assert.Same(tierTwoReading, result.Reading);
        Assert.Equal("gemini-2.5-flash", result.Model);
    }

    [Fact]
    public async Task Caller_cancellation_during_tier_one_propagates_without_calling_tier_two()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var primary = new StubReader(async (_, ct) =>
        {
            started.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            throw new InvalidOperationException("unreachable");
        });
        var fallback = new StubReader((_, _) =>
            throw new InvalidOperationException("Tier 2 must never be called on caller cancellation."));

        var reader = new TwoTierReceiptReader(
            primary,
            fallback,
            NullLogger<TwoTierReceiptReader>.Instance,
            totalTimeout: TimeSpan.FromSeconds(5),
            primaryTimeout: TimeSpan.FromSeconds(2),
            normalizer: imgs => imgs);

        using var caller = new CancellationTokenSource();
        var readTask = reader.ReadAsync(new[] { RawPhoto }, caller.Token);

        await started.Task;
        caller.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => readTask);
        Assert.Equal(1, primary.Calls);
        Assert.Equal(0, fallback.Calls);
    }

    [Fact]
    public async Task Normalizes_images_once_and_reuses_normalized_bytes_across_both_tiers()
    {
        var normalizeCalls = 0;
        var normalizedList = new[] { NormalizedPhoto };

        IReadOnlyList<ReceiptImage> Normalizer(IReadOnlyList<ReceiptImage> input)
        {
            normalizeCalls++;
            return normalizedList;
        }

        var tierTwoReading = MakeReading(merchant: "Costco", total: 99.00m);
        var primary = new StubReader((_, _) => Task.FromResult(
            ReceiptReaderResult.Failed(ReceiptReadings.CouldNotRead, "gemini-2.5-flash-lite")));
        var fallback = new StubReader((_, _) => Task.FromResult(
            ReceiptReaderResult.Read(tierTwoReading, "gemini-2.5-flash")));

        var reader = new TwoTierReceiptReader(
            primary, fallback, NullLogger<TwoTierReceiptReader>.Instance, normalizer: Normalizer);

        var result = await reader.ReadAsync(new[] { RawPhoto }, CancellationToken.None);

        Assert.True(result.Escalated);
        Assert.Equal(1, normalizeCalls);
        Assert.Same(normalizedList, Assert.Single(primary.ReceivedImages));
        Assert.Same(normalizedList, Assert.Single(fallback.ReceivedImages));
    }

    [Fact]
    public async Task Single_tier_mode_returns_primary_result_without_quality_escalation_and_handles_timeout()
    {
        var weakReading = MakeReading(merchant: null, total: null);
        var primary = new StubReader((_, _) => Task.FromResult(
            ReceiptReaderResult.Read(weakReading, "gemini-2.5-flash", 100, 20)));
        var singleTier = new TwoTierReceiptReader(
            primary, fallback: null, NullLogger<TwoTierReceiptReader>.Instance, normalizer: imgs => imgs);

        var result = await singleTier.ReadAsync(new[] { RawPhoto }, CancellationToken.None);

        Assert.Equal(1, primary.Calls);
        Assert.False(result.Escalated);
        Assert.Same(weakReading, result.Reading);

        var hangingPrimary = new StubReader(async (_, ct) =>
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            throw new InvalidOperationException("unreachable");
        });
        var timeoutReader = new TwoTierReceiptReader(
            hangingPrimary,
            fallback: null,
            NullLogger<TwoTierReceiptReader>.Instance,
            totalTimeout: TimeSpan.FromMilliseconds(100),
            normalizer: imgs => imgs);

        var timedOut = await timeoutReader.ReadAsync(new[] { RawPhoto }, CancellationToken.None);

        Assert.Null(timedOut.Reading);
        Assert.Equal(ClaudeReceiptReader.TimedOutMessage, timedOut.FailureReason);
    }

    [Fact]
    public async Task Total_budget_exhausted_after_tier_one_does_not_start_tier_two_and_both_failing_returns_tier_two_failure()
    {
        // Case 1: Total budget expires during Tier 1 when fallback is configured -> returns TimedOutMessage without calling Tier 2.
        {
            var primary = new StubReader(async (_, ct) =>
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, ct);
                throw new InvalidOperationException("unreachable");
            });
            var fallback = new StubReader((_, _) =>
                throw new InvalidOperationException("Fallback must not start after total budget expires."));

            var reader = new TwoTierReceiptReader(
                primary,
                fallback,
                NullLogger<TwoTierReceiptReader>.Instance,
                totalTimeout: TimeSpan.FromMilliseconds(100),
                primaryTimeout: TimeSpan.FromSeconds(5),
                normalizer: imgs => imgs);

            var result = await reader.ReadAsync(new[] { RawPhoto }, CancellationToken.None);

            Assert.Equal(1, primary.Calls);
            Assert.Equal(0, fallback.Calls);
            Assert.Null(result.Reading);
            Assert.Equal(ClaudeReceiptReader.TimedOutMessage, result.FailureReason);
        }

        // Case 2: Both tiers fail -> returns Tier 2 failure with Escalated = true and null+null token preserved as null.
        {
            var primary = new StubReader((_, _) => Task.FromResult(
                ReceiptReaderResult.Failed(ReceiptReadings.CouldNotRead, "gemini-2.5-flash-lite", 300, 10, null)));
            var fallback = new StubReader((_, _) => Task.FromResult(
                ReceiptReaderResult.Failed(ClaudeReceiptReader.DeclinedMessage, "gemini-2.5-flash", 400, 0, null)));

            var reader = new TwoTierReceiptReader(
                primary, fallback, NullLogger<TwoTierReceiptReader>.Instance, normalizer: imgs => imgs);

            var result = await reader.ReadAsync(new[] { RawPhoto }, CancellationToken.None);

            Assert.True(result.Escalated);
            Assert.Null(result.Reading);
            Assert.Equal(ClaudeReceiptReader.DeclinedMessage, result.FailureReason);
            Assert.Equal("gemini-2.5-flash", result.Model);
            Assert.Equal(700, result.InputTokens);
            Assert.Equal(10, result.OutputTokens);
            Assert.Null(result.CachedInputTokens);
        }
    }
}
