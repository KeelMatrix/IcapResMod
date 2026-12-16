namespace KeelMatrix.IcapResMod;

public sealed partial class IcapResModClient
{
    /// <summary>Adapts an HTTP response using caller-owned streams. Partial output is invalid on failure.</summary>
    /// <remarks>
    /// Caller streams must honor cancellation. An early final reply stops the upload and can leave input unread.
    /// Successful results report exact byte counts. If the pending input read throws, the exchange reports
    /// <see cref="IcapFailureKind.Input"/> with a lower-bound count of bytes from completed reads.
    /// Caller cancellation and deadline failures take precedence.
    /// </remarks>
    public async Task<IcapResModResult> AdaptAsync(IcapResModRequest request, Stream input, Stream adaptedDestination,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(adaptedDestination);
        if (ReferenceEquals(input, adaptedDestination))
            throw new ArgumentException("Input and adapted destination must be different streams.", nameof(adaptedDestination));
        if (!input.CanRead)
            throw new ArgumentException("Input must be readable.", nameof(input));
        if (!adaptedDestination.CanWrite)
            throw new ArgumentException("Adapted destination must be writable.", nameof(adaptedDestination));

        AdaptationRequest metadata = RequestFraming.Adapt(endpoint, request, options);
        var result = await RunAsync((stream, reader, framing, progress, token) =>
            AdaptOnConnectionAsync(request, metadata, input, adaptedDestination, stream, reader, framing, progress, token),
            cancellationToken).ConfigureAwait(false);
        completed();
        return result;
    }

    private async Task<IcapResModResult> AdaptOnConnectionAsync(IcapResModRequest request, AdaptationRequest metadata,
        Stream input, Stream destination, Stream stream, WireReader reader, ResponseFraming framing, Progress progress,
        CancellationToken token)
    {
        progress.Stage = IcapExchangeStage.SendHeaders;
        await WriteAsync(stream, metadata.Icap, progress.Stage, token).ConfigureAwait(false);
        if (metadata.Request is not null)
            await WriteAsync(stream, metadata.Request, progress.Stage, token).ConfigureAwait(false);
        await WriteAsync(stream, metadata.Response, progress.Stage, token).ConfigureAwait(false);

        string? method = request.OriginalRequest?.Method;
        FinalResponse final;
        if (!metadata.HasBody)
        {
            progress.Stage = IcapExchangeStage.ReadHeaders;
            ResponseHead head = await framing.ReadHeadAsync(token).ConfigureAwait(false);
            final = ValidateFinal(head, request.AllowNoModification, framing);
            return await CompleteAsync(final, method, destination, reader, framing, progress, token).ConfigureAwait(false);
        }

        var uploader = new BodyUploader(input, stream, request.ContentLength, options.MaxInputBytes, progress);
        if (request.PreviewBytes is int preview)
        {
            progress.Stage = IcapExchangeStage.SendPreview;
            bool ieof = await uploader.SendPreviewAsync(preview, token).ConfigureAwait(false);
            progress.Stage = IcapExchangeStage.ReadHeaders;
            ResponseHead decision = await framing.ReadHeadAsync(token).ConfigureAwait(false);
            if (decision.Status != 100)
            {
                final = ValidateFinal(decision, allow204: true, framing);
                return await CompleteAsync(final, method, destination, reader, framing, progress, token).ConfigureAwait(false);
            }

            if (ieof)
                throw reader.Fail();
            framing.RequireNoBody(decision.Encapsulated);
            progress.Status = null;
        }

        final = await ExchangeBodyAsync(uploader, request.AllowNoModification, framing, progress, token)
            .ConfigureAwait(false);
        return await CompleteAsync(final, method, destination, reader, framing, progress, token).ConfigureAwait(false);
    }

    private static async Task<FinalResponse> ExchangeBodyAsync(BodyUploader uploader, bool allow204,
        ResponseFraming framing, Progress progress, CancellationToken token)
    {
        using var stopUpload = CancellationTokenSource.CreateLinkedTokenSource(token);
        using var stopResponse = CancellationTokenSource.CreateLinkedTokenSource(token);
        progress.Stage = IcapExchangeStage.ReadHeaders;
        Task<FinalResponse> response = ReceiveFinalAsync(stopResponse.Token);
        Task upload = uploader.SendRemainderAsync(stopUpload.Token);

        if (await Task.WhenAny(response, upload).ConfigureAwait(false) == upload &&
            (upload.IsFaulted || upload.IsCanceled && !stopUpload.IsCancellationRequested))
        {
            await ObserveAsync(stopResponse.CancelAsync()).ConfigureAwait(false);
            await ObserveAsync(response).ConfigureAwait(false);
            await upload.ConfigureAwait(false);
        }

        FinalResponse final;
        try
        {
            final = await response.ConfigureAwait(false);
        }
        catch
        {
            await ObserveAsync(stopUpload.CancelAsync()).ConfigureAwait(false);
            await ObserveAsync(upload).ConfigureAwait(false);
            if (token.IsCancellationRequested && upload.Exception?.InnerException is ExchangeFault)
                await upload.ConfigureAwait(false);
            throw;
        }

        try
        {
            await upload.ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            // The accepted response stopped the upload at a library checkpoint or cancellable network write.
        }

        return final;

        async Task<FinalResponse> ReceiveFinalAsync(CancellationToken responseToken)
        {
            ResponseHead head = await framing.ReadHeadAsync(responseToken).ConfigureAwait(false);
            FinalResponse accepted = ValidateFinal(head, allow204, framing);
            try
            {
                await stopUpload.CancelAsync().ConfigureAwait(false);
            }
            catch (AggregateException ex)
            {
                throw new ExchangeFault(IcapFailureKind.Input, IcapExchangeStage.SendBody, ex);
            }
            return accepted;
        }
    }

    private static async Task ObserveAsync(Task task)
    {
        try
        {
            await task.ConfigureAwait(false);
        }
        catch (Exception)
        {
            // The caller already holds the primary fault. Join the other half before leaving.
        }
    }

    private static FinalResponse ValidateFinal(ResponseHead head, bool allow204, ResponseFraming framing)
    {
        framing.RequireSupportedStatus(head, allow204);
        if (head.Status == 204)
            return new FinalResponse(head, null, false);

        var (headerBytes, hasBody) = framing.ReadAdaptedLayout(head.Encapsulated);
        return new FinalResponse(head, headerBytes, hasBody);
    }

    private async Task<IcapResModResult> CompleteAsync(FinalResponse final, string? method, Stream destination,
        WireReader reader, ResponseFraming framing, Progress progress, CancellationToken token)
    {
        IcapHttpResponse? response = null;
        long? contentLength = null;
        if (final.HeaderBytes is int bytes)
        {
            (response, contentLength) = await ReadHttpResponseAsync(reader, framing, bytes, token).ConfigureAwait(false);
            var body = ResponseBody.For(method, response.StatusCode);
            if (body == ResponseBodyKind.Unsupported)
                throw reader.Fail(IcapFailureKind.UnsupportedResponse);

            bool lengthForbidden = response.StatusCode == 204 && contentLength.HasValue;
            bool headerOnly = body != ResponseBodyKind.Payload;
            if (lengthForbidden || headerOnly && final.HasBody ||
                body != ResponseBodyKind.RepresentationLength && !final.HasBody && contentLength > 0)
                throw reader.Fail();
        }
        else if (final.HasBody && method == "HEAD")
        {
            throw reader.Fail();
        }

        IcapHeaders trailers = IcapHeaders.Empty;
        if (final.HasBody)
        {
            progress.Stage = IcapExchangeStage.ReadBody;
            long maximum = options.MaxAdaptedBodyBytes;
            if (contentLength > maximum)
                throw new ExchangeFault(IcapFailureKind.Limit, progress.Stage);

            long received;
            (trailers, received) = await framing.ReadChunksAsync(destination, maximum, token, contentLength).ConfigureAwait(false);
            if (contentLength.HasValue && received != contentLength.Value)
                throw reader.Fail();
        }

        return new IcapResModResult(final.Head, response, trailers, progress);
    }

    private async Task<(IcapHttpResponse Response, long? ContentLength)> ReadHttpResponseAsync(
        WireReader reader, ResponseFraming framing, int expected, CancellationToken token)
    {
        var limits = options.Limits;
        string line = await reader.ReadLineAsync(limits.MaxLineBytes, expected, token, framedBlock: true)
            .ConfigureAwait(false);
        if (line.Length < 13 || !RequestFraming.IsHttpVersion(line[..8]) ||
            line[8] != ' ' || line[12] != ' ' || !WireSyntax.TryDecimal(line.AsSpan(9, 3), out long status) ||
            status is < 100 or > 599 || !WireSyntax.IsFieldValue(line.AsSpan(13)))
            throw reader.Fail();

        int lineBytes = line.Length + 2;
        var (headers, fieldBytes) = await reader.ReadFieldsAsync(expected - lineBytes, limits.MaxHttpHeaderFields,
            token, framedBlock: true).ConfigureAwait(false);
        if (lineBytes + fieldBytes != expected || headers.Any(field => ResponseFraming.IsHopByHop(field.Name)))
            throw reader.Fail();

        long? contentLength = null;
        string? lengthField = framing.Single(headers, "Content-Length");
        if (lengthField is not null)
        {
            if (!WireSyntax.TryDecimal(lengthField, out long length))
                throw reader.Fail();
            contentLength = length;
        }

        return (new IcapHttpResponse(line[..8], (int)status, line[13..], headers), contentLength);
    }

    private sealed record FinalResponse(ResponseHead Head, int? HeaderBytes, bool HasBody);
}
