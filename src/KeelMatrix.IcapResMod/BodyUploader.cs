using System.Buffers;
using System.Buffers.Text;

namespace KeelMatrix.IcapResMod;

internal sealed class BodyUploader(Stream input, Stream connection, long? knownLength, long cap, Progress progress)
{
    private const int ChunkCapacity = 64 * 1024;
    private const int PayloadOffset = 8;
    private readonly byte[] frame = new byte[PayloadOffset + ChunkCapacity + 2];
    private bool atEnd;

    // Returns true when the end is known without any read beyond the preview boundary.
    internal async Task<bool> SendPreviewAsync(int previewBytes, CancellationToken token)
    {
        await SendAsync(previewBytes, IcapExchangeStage.SendPreview, token).ConfigureAwait(false);
        return atEnd;
    }

    internal Task SendRemainderAsync(CancellationToken token) =>
        SendAsync(long.MaxValue, IcapExchangeStage.SendBody, token);

    private async Task SendAsync(long phaseLength, IcapExchangeStage stage, CancellationToken token)
    {
        long remaining = phaseLength;
        while (remaining > 0 && !atEnd && progress.Input != knownLength)
        {
            token.ThrowIfCancellationRequested();
            long allowance = knownLength is long length ? length - progress.Input : cap - progress.Input;
            int requested = (int)Math.Min(ChunkCapacity, Math.Min(remaining, allowance == 0 ? 1 : allowance));
            int count;
            try
            {
                count = await input.ReadAsync(frame.AsMemory(PayloadOffset, requested), token).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                progress.CountsMayBeLowerBounds = true;
                if (ex is OperationCanceledException cancelled && token.IsCancellationRequested &&
                    (cancelled.CancellationToken == token || !cancelled.CancellationToken.CanBeCanceled))
                    throw;
                throw new ExchangeFault(IcapFailureKind.Input, stage, ex);
            }

            if (count < 0 || count > requested)
            {
                progress.CountsMayBeLowerBounds = true;
                throw new ExchangeFault(IcapFailureKind.Input, stage);
            }

            if (count == 0)
            {
                if (knownLength.HasValue)
                    throw new ExchangeFault(IcapFailureKind.Input, stage);
                atEnd = true;
                break;
            }

            progress.Input += count;
            if (count > allowance)
                throw new ExchangeFault(IcapFailureKind.Limit, stage);
            token.ThrowIfCancellationRequested();
            await WriteChunkAsync(count, stage, token).ConfigureAwait(false);
            remaining -= count;
        }

        token.ThrowIfCancellationRequested();
        atEnd |= progress.Input == knownLength;
        ReadOnlyMemory<byte> end = stage == IcapExchangeStage.SendPreview && atEnd ? PreviewEnd : ChunkEnd;
        await WriteAsync(end, stage, token).ConfigureAwait(false);
    }

    private static readonly byte[] PreviewEnd = "0; ieof\r\n\r\n"u8.ToArray();
    private static readonly byte[] ChunkEnd = "0\r\n\r\n"u8.ToArray();

    private ValueTask WriteChunkAsync(int count, IcapExchangeStage stage, CancellationToken token)
    {
        Span<byte> digits = stackalloc byte[6];
        Utf8Formatter.TryFormat(count, digits, out int digitCount, new StandardFormat('x'));
        int first = PayloadOffset - 2 - digitCount;
        digits[..digitCount].CopyTo(frame.AsSpan(first));
        frame[PayloadOffset - 2] = (byte)'\r';
        frame[PayloadOffset - 1] = (byte)'\n';
        frame[PayloadOffset + count] = (byte)'\r';
        frame[PayloadOffset + count + 1] = (byte)'\n';
        return WriteAsync(frame.AsMemory(first, digitCount + count + 4), stage, token);
    }

    private async ValueTask WriteAsync(ReadOnlyMemory<byte> bytes, IcapExchangeStage stage, CancellationToken token)
    {
        try
        {
            await connection.WriteAsync(bytes, token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            throw new ExchangeFault(IcapFailureKind.Transport, stage, ex);
        }
    }
}
