using System.Threading.Channels;

namespace BillsMinimalApi.Photos;

public sealed class PhotoDeletionSignal
{
    private readonly Channel<bool> _channel = Channel.CreateBounded<bool>(
        new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite });

    public void Notify() => _channel.Writer.TryWrite(true);

    public async ValueTask WaitAsync(TimeSpan timeout, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (_channel.Reader.TryRead(out _))
        {
            while (_channel.Reader.TryRead(out _))
            {
            }

            return;
        }

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        linked.CancelAfter(timeout);

        try
        {
            if (await _channel.Reader.WaitToReadAsync(linked.Token).ConfigureAwait(false))
            {
                while (_channel.Reader.TryRead(out _))
                {
                }
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // Timeout elapsed without a notification.
        }
    }
}
