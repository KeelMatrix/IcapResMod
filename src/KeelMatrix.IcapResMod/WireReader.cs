using System.Text;

namespace KeelMatrix.IcapResMod;

internal sealed class WireReader(Stream stream, IcapProtocolLimits limits)
{
    private readonly byte[] buffer = new byte[64 * 1024];
    private readonly byte[] line = new byte[Math.Max(limits.MaxLineBytes, limits.MaxChunkLineBytes)];
    private int offset;
    private int end;
    internal IcapExchangeStage Stage { get; set; } = IcapExchangeStage.ReadHeaders;

    internal ExchangeFault Fail(IcapFailureKind kind = IcapFailureKind.Protocol) => new(kind, Stage);

    private async ValueTask FillAsync(CancellationToken token)
    {
        try
        {
            end = await stream.ReadAsync(buffer, token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            throw new ExchangeFault(IcapFailureKind.Transport, Stage, ex);
        }

        offset = 0;
        if (end == 0)
            throw Fail();
    }

    private async ValueTask<byte> ReadByteAsync(CancellationToken token)
    {
        if (offset == end)
            await FillAsync(token).ConfigureAwait(false);
        return buffer[offset++];
    }

    internal async ValueTask RequireCrLfAsync(CancellationToken token)
    {
        if (await ReadByteAsync(token).ConfigureAwait(false) != '\r' ||
            await ReadByteAsync(token).ConfigureAwait(false) != '\n')
            throw Fail();
    }

    internal async ValueTask<string> ReadLineAsync(int limit, int remainingBlockBytes, CancellationToken token, bool framedBlock = false)
    {
        var blockFailure = framedBlock ? IcapFailureKind.Protocol : IcapFailureKind.Limit;
        if (remainingBlockBytes < 2)
            throw Fail(blockFailure);

        int count = 0;
        while (true)
        {
            byte b = await ReadByteAsync(token).ConfigureAwait(false);
            if (b == '\r')
            {
                if (await ReadByteAsync(token).ConfigureAwait(false) != '\n')
                    throw Fail();
                return Encoding.Latin1.GetString(line, 0, count);
            }

            if (b == '\n')
                throw Fail();
            if (count == remainingBlockBytes - 2)
                throw Fail(blockFailure);
            if (count == limit)
                throw Fail(IcapFailureKind.Limit);
            line[count++] = b;
        }
    }

    internal async ValueTask<(IcapHeaders Headers, int Bytes)> ReadFieldsAsync(
        int blockBytes, int maxFields, CancellationToken token, bool framedBlock = false)
    {
        var fields = new List<IcapHeader>();
        int bytes = 0;
        while (true)
        {
            string field = await ReadLineAsync(limits.MaxLineBytes, blockBytes - bytes, token, framedBlock).ConfigureAwait(false);
            bytes += field.Length + 2;
            if (field.Length == 0)
                return (new IcapHeaders(fields), bytes);
            if (fields.Count == maxFields)
                throw Fail(IcapFailureKind.Limit);

            int separator = field.IndexOf(':', StringComparison.Ordinal);
            if (separator <= 0 || !WireSyntax.IsToken(field.AsSpan(0, separator)) ||
                !WireSyntax.IsFieldValue(field.AsSpan(separator + 1)))
                throw Fail();

            fields.Add(new IcapHeader(field[..separator], WireSyntax.TrimOws(field[(separator + 1)..])));
        }
    }

    internal async ValueTask<ReadOnlyMemory<byte>> TakeAsync(int max, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (offset == end)
            await FillAsync(token).ConfigureAwait(false);
        int count = Math.Min(max, end - offset);
        var data = buffer.AsMemory(offset, count);
        offset += count;
        return data;
    }
}
