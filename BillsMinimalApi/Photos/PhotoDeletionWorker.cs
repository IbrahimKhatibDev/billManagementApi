namespace BillsMinimalApi.Photos;

/// <summary>
/// Background service that wakes on <see cref="PhotoDeletionSignal"/> or every
/// 30 seconds to drain <see cref="PhotoDeletionProcessor"/>.
/// </summary>
public sealed class PhotoDeletionWorker : BackgroundService
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(30);

    private readonly PhotoDeletionProcessor _processor;
    private readonly PhotoDeletionSignal _signal;
    private readonly ILogger<PhotoDeletionWorker> _logger;

    public PhotoDeletionWorker(
        PhotoDeletionProcessor processor,
        PhotoDeletionSignal signal,
        ILogger<PhotoDeletionWorker> logger)
    {
        ArgumentNullException.ThrowIfNull(processor);
        ArgumentNullException.ThrowIfNull(signal);
        ArgumentNullException.ThrowIfNull(logger);

        _processor = processor;
        _signal = signal;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                int claimed;
                do
                {
                    claimed = await _processor.DrainOnceAsync(stoppingToken).ConfigureAwait(false);
                }
                while (claimed >= PhotoDeletionProcessor.BatchSize && !stoppingToken.IsCancellationRequested);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogWarning("Photo deletion worker failed: {ExceptionType}", ex.GetType().Name);
            }

            try
            {
                await _signal.WaitAsync(PollInterval, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
        }
    }
}
