using System.Diagnostics;

namespace KeelMatrix.IcapResMod.Tests;

public sealed class OwnershipTests
{
    [Theory]
    [InlineData(false, false, "complete")]
    [InlineData(false, true, "complete")]
    [InlineData(true, false, "complete")]
    [InlineData(true, true, "complete")]
    [InlineData(false, false, "direct")]
    [InlineData(false, true, "linked")]
    [InlineData(true, false, "linked")]
    [InlineData(true, true, "direct")]
    [InlineData(false, true, "partial")]
    [InlineData(true, false, "partial")]
    [InlineData(false, false, "unrelated")]
    [InlineData(true, true, "unrelated")]
    [InlineData(false, true, "io")]
    [InlineData(true, false, "io")]
    public async Task EarlyFinalJoinsInputAndReportsOnlyVerifiableProgress(bool adapted, bool preview, string mode)
    {
        using var peer = new LoopbackPeer();
        using var input = new EarlyFinalInput(preview, mode);
        using var output = new MemoryStream();
        Task server = peer.ServeAsync(async (stream, token) =>
        {
            await LoopbackPeer.ReadBlockAsync(stream, token);
            await LoopbackPeer.ReadBlockAsync(stream, token);
            if (preview)
            {
                var (body, _) = await LoopbackPeer.ReadChunkSeriesAsync(stream, token);
                Assert.Single(body);
                await LoopbackPeer.ReplyAsync(stream, "ICAP/1.0 100 Continue\r\n\r\n", token);
            }
            await input.Started.Task.WaitAsync(token);
            await LoopbackPeer.ReplyAsync(stream, adapted
                ? "ICAP/1.0 200 OK\r\nEncapsulated: res-body=0\r\n\r\n3\r\nABC\r\n0\r\n\r\n"
                : "ICAP/1.0 204 No Content\r\n\r\n", token);
        });

        var request = IcapResModRequest.ForBinaryContent() with { PreviewBytes = preview ? 1 : null };
        var exchange = new IcapResModClient(peer.Uri).AdaptAsync(request, input, output, peer.Token);
        int prefix = preview ? 1 : 0;
        if (mode == "complete")
        {
            var result = await exchange;
            Assert.Equal(prefix + 1, result.InputBytesConsumed);
            Assert.Equal(result.InputBytesConsumed, input.Position);
            Assert.Equal(adapted ? 3 : 0, result.AdaptedBodyBytesWritten);
            Assert.Equal(adapted ? IcapResModOutcome.Modified : IcapResModOutcome.NoModification, result.Outcome);
        }
        else
        {
            var failure = await Assert.ThrowsAsync<IcapExchangeException>(() => exchange);
            Assert.Equal(IcapFailureKind.Input, failure.Kind);
            Assert.Equal(IcapExchangeStage.SendBody, failure.Stage);
            Assert.Equal(prefix, failure.InputBytesConsumed);
            Assert.True(failure.CountsMayBeLowerBounds);
            Assert.Equal(prefix + (mode == "partial" ? 1 : 0), input.Position);
            Assert.Equal(0, output.Length);
        }

        Assert.True(input.Finished);
        Assert.True(input.CanRead);
        Assert.Equal(prefix + 1, input.ReadCalls);
        await server;
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CallerCancellationAndDeadlineTakePrecedenceDuringEarlyFinal(bool cancelCaller)
    {
        using var peer = new LoopbackPeer();
        using var caller = new CancellationTokenSource();
        var readStopping = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseRead = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var input = new EarlyFinalInput(false, "partial", async () =>
        {
            readStopping.SetResult();
            await releaseRead.Task.WaitAsync(peer.Token);
        });
        using var output = new MemoryStream();

        Task server = peer.ServeAsync(async (stream, token) =>
        {
            try
            {
                await LoopbackPeer.ReadBlockAsync(stream, token);
                await LoopbackPeer.ReadBlockAsync(stream, token);
                await input.Started.Task.WaitAsync(token);
                await LoopbackPeer.ReplyAsync(stream, "ICAP/1.0 204 No Content\r\n\r\n", token);
                await readStopping.Task.WaitAsync(token);
                if (cancelCaller)
                    caller.Cancel();
                Assert.Equal(0, await stream.ReadAsync(new byte[1], token));
            }
            finally { releaseRead.TrySetResult(); }
        });

        var client = new IcapResModClient(peer.Uri, new() { OperationTimeout = TimeSpan.FromSeconds(2) });
        var exchange = client.AdaptAsync(IcapResModRequest.ForBinaryContent(), input, output, caller.Token);
        if (cancelCaller)
        {
            var error = await Assert.ThrowsAsync<IcapExchangeCanceledException>(() => exchange);
            Assert.Equal(caller.Token, error.CancellationToken);
            Assert.Equal(204, error.IcapStatusCode);
            Assert.Equal(0, error.InputBytesConsumed);
            Assert.True(error.CountsMayBeLowerBounds);
        }
        else
        {
            var error = await Assert.ThrowsAsync<IcapExchangeException>(() => exchange);
            Assert.Equal(IcapFailureKind.Timeout, error.Kind);
            Assert.Equal(204, error.IcapStatusCode);
            Assert.Equal(0, error.InputBytesConsumed);
            Assert.True(error.CountsMayBeLowerBounds);
        }

        Assert.True(input.Finished);
        Assert.True(input.CanRead);
        Assert.Equal(1, input.ReadCalls);
        Assert.Equal(1, input.Position);
        Assert.Equal(0, output.Length);
        await server;
    }

    [Fact]
    public async Task FinalResponseInterruptsAnUploadWhenThePeerStopsReading()
    {
        using var peer = new LoopbackPeer();
        using var input = new GeneratedInput();
        using var output = new MemoryStream();
        Task server = peer.ServeAsync(async (stream, token) =>
        {
            await LoopbackPeer.ReadBlockAsync(stream, token);
            await LoopbackPeer.ReadBlockAsync(stream, token);
            await input.Started.Task.WaitAsync(token);
            long before;
            do
            {
                before = input.Bytes;
                await Task.Delay(50, token);
            }
            while (before != input.Bytes);
            await LoopbackPeer.ReplyAsync(stream,
                "ICAP/1.0 200 OK\r\nEncapsulated: res-body=0\r\n\r\n3\r\nEND\r\n0\r\n\r\n", token);
            await input.Completed.Task.WaitAsync(token);
        });

        IcapResModResult result;
        try
        {
            result = await new IcapResModClient(peer.Uri).AdaptAsync(
                IcapResModRequest.ForBinaryContent(), input, output, peer.Token);
        }
        finally { input.Completed.TrySetResult(); }

        Assert.Equal(IcapResModOutcome.Modified, result.Outcome);
        Assert.Equal(input.Bytes, result.InputBytesConsumed);
        Assert.Equal("END"u8.ToArray(), output.ToArray());
        await server;
    }

    [Fact]
    public async Task CallerCancellationJoinsBlockedSourceAndRetainsOriginalToken()
    {
        using var peer = new LoopbackPeer();
        using var input = new BlockingInput();
        using var output = new MemoryStream();
        using var cancellation = new CancellationTokenSource();
        Task server = WaitForClientCloseAsync(peer);
        var result = new IcapResModClient(peer.Uri).AdaptAsync(
            IcapResModRequest.ForBinaryContent(), input, output, cancellation.Token);
        await input.Started.Task.WaitAsync(peer.Token);
        cancellation.CancelAfter(TimeSpan.FromMilliseconds(200));
        var started = Stopwatch.StartNew();
        var error = await Assert.ThrowsAsync<IcapExchangeCanceledException>(async () => await result);
        Assert.Equal(cancellation.Token, error.CancellationToken);
        Assert.True(input.Finished);
        Assert.True(error.CountsMayBeLowerBounds);
        Assert.InRange(started.Elapsed, TimeSpan.FromMilliseconds(100), TimeSpan.FromSeconds(1));
        await server;
    }

    [Fact]
    public async Task WholeExchangeDeadlineIncludesBlockedDestination()
    {
        using var peer = new LoopbackPeer();
        using var output = new BlockingDestination();
        Task server = peer.ServeAsync(async (stream, token) =>
        {
            await LoopbackPeer.ReadBlockAsync(stream, token);
            await LoopbackPeer.ReadBlockAsync(stream, token);
            await LoopbackPeer.ReadChunkSeriesAsync(stream, token);
            await LoopbackPeer.ReplyAsync(stream,
                "ICAP/1.0 200 OK\r\nEncapsulated: res-body=0\r\n\r\n1\r\nA\r\n0\r\n\r\n", token);
            Assert.Equal(0, await stream.ReadAsync(new byte[1], token));
        });

        var started = Stopwatch.StartNew();
        var client = new IcapResModClient(peer.Uri, new() { OperationTimeout = TimeSpan.FromSeconds(1) });
        var error = await Assert.ThrowsAsync<IcapExchangeException>(() => client.AdaptAsync(
            IcapResModRequest.ForBinaryContent(0), Stream.Null, output, peer.Token));
        Assert.Equal(IcapFailureKind.Timeout, error.Kind);
        Assert.Equal(IcapExchangeStage.ReadBody, error.Stage);
        Assert.True(error.CountsMayBeLowerBounds);
        Assert.True(output.Finished);
        Assert.InRange(started.Elapsed, TimeSpan.FromMilliseconds(800), TimeSpan.FromMilliseconds(1500));
        await server;
    }

    [Fact]
    public async Task AThrowingDestinationMayHaveWrittenUncountedBytes()
    {
        using var peer = new LoopbackPeer();
        using var output = new PartialDestination();
        using var input = new MemoryStream([1]);
        Task server = peer.ServeAsync(async (stream, token) =>
        {
            await LoopbackPeer.ReadBlockAsync(stream, token);
            await LoopbackPeer.ReadBlockAsync(stream, token);
            await LoopbackPeer.ReadChunkSeriesAsync(stream, token);
            await LoopbackPeer.ReplyAsync(stream,
                "ICAP/1.0 200 OK\r\nEncapsulated: res-body=0\r\n\r\n3\r\nABC\r\n0\r\n\r\n", token);
        });

        var error = await Assert.ThrowsAsync<IcapExchangeException>(() => new IcapResModClient(peer.Uri).AdaptAsync(
            IcapResModRequest.ForBinaryContent(1), input, output, peer.Token));
        Assert.Equal(IcapFailureKind.Output, error.Kind);
        Assert.Equal(1, error.InputBytesConsumed);
        Assert.Equal(0, error.AdaptedBodyBytesWritten);
        Assert.True(error.CountsMayBeLowerBounds);
        Assert.Equal(1, output.Length);
        Assert.True(output.CanWrite);
        Assert.True(input.CanRead);
        await server;
    }

    [Fact]
    public async Task InputFailureRemainsAFailureEvenWithAValidFinalResponse()
    {
        using var peer = new LoopbackPeer();
        using var input = new FailingInput();
        using var output = new MemoryStream();
        Task server = peer.ServeAsync(async (stream, token) =>
        {
            await LoopbackPeer.ReadBlockAsync(stream, token);
            await LoopbackPeer.ReadBlockAsync(stream, token);
            await input.Started.Task.WaitAsync(token);
            await LoopbackPeer.ReplyAsync(stream, "ICAP/1.0 204 No Content\r\n\r\n", token);
        });

        var failure = await Assert.ThrowsAsync<IcapExchangeException>(() => new IcapResModClient(peer.Uri)
            .AdaptAsync(IcapResModRequest.ForBinaryContent(), input, output, peer.Token));
        Assert.Equal(IcapFailureKind.Input, failure.Kind);
        Assert.True(failure.CountsMayBeLowerBounds);
        Assert.DoesNotContain("custom information", failure.Message, StringComparison.Ordinal);
        await server;
    }

    [Fact]
    public async Task TelemetryEligibilityAppliesOnlyAfterASupportedCompletedAdaptation()
    {
        using var peer = new LoopbackPeer();
        var observed = new List<int>();
        var client = new IcapResModClient(peer.Uri, null, () => observed.Add(1));

        Task options = peer.ServeAsync(async (stream, token) =>
        {
            await LoopbackPeer.ReadBlockAsync(stream, token);
            await LoopbackPeer.ReplyAsync(stream, "ICAP/1.0 200 OK\r\nMethods: RESPMOD\r\nEncapsulated: null-body=0\r\n\r\n", token);
        });
        await client.GetServiceOptionsAsync(peer.Token);
        await options;
        Assert.Empty(observed);

        async Task ServeAdaptation(string reply)
        {
            await peer.ServeAsync(async (stream, token) =>
            {
                await LoopbackPeer.ReadBlockAsync(stream, token);
                await LoopbackPeer.ReadBlockAsync(stream, token);
                await LoopbackPeer.ReadChunkSeriesAsync(stream, token);
                await LoopbackPeer.ReplyAsync(stream, reply, token);
            });
        }

        using var destination = new MemoryStream();
        Task invalid = ServeAdaptation("ICAP/1.0 204 No Content\r\n");
        await Assert.ThrowsAsync<IcapExchangeException>(() => client.AdaptAsync(
            IcapResModRequest.ForBinaryContent(0), Stream.Null, destination, peer.Token));
        await invalid;
        Assert.Empty(observed);

        Task valid = ServeAdaptation("ICAP/1.0 204 No Content\r\n\r\n");
        await client.AdaptAsync(IcapResModRequest.ForBinaryContent(0), Stream.Null, destination, peer.Token);
        await valid;
        Assert.Single(observed);

        Task modified = ServeAdaptation("ICAP/1.0 200 OK\r\nEncapsulated: res-body=0\r\n\r\n1\r\nA\r\n0\r\n\r\n");
        await client.AdaptAsync(IcapResModRequest.ForBinaryContent(0), Stream.Null, destination, peer.Token);
        await modified;
        Assert.Equal(2, observed.Count);

        using var partial = new PartialDestination();
        Task interrupted = ServeAdaptation("ICAP/1.0 200 OK\r\nEncapsulated: res-body=0\r\n\r\n1\r\nA\r\n0\r\n\r\n");
        await Assert.ThrowsAsync<IcapExchangeException>(() => client.AdaptAsync(
            IcapResModRequest.ForBinaryContent(0), Stream.Null, partial, peer.Token));
        await interrupted;
        await Assert.ThrowsAsync<IcapExchangeCanceledException>(() => client.AdaptAsync(
            IcapResModRequest.ForBinaryContent(0), Stream.Null, destination, new CancellationToken(canceled: true)));
        Assert.Equal(2, observed.Count);
    }

    [Fact]
    public void TestHostDisablesProductTelemetry() =>
        Assert.Equal("1", Environment.GetEnvironmentVariable("KEELMATRIX_NO_TELEMETRY"));

    private static Task WaitForClientCloseAsync(LoopbackPeer peer) =>
        peer.ServeAsync(async (stream, token) =>
        {
            await LoopbackPeer.ReadBlockAsync(stream, token);
            await LoopbackPeer.ReadBlockAsync(stream, token);
            Assert.Equal(0, await stream.ReadAsync(new byte[1], token));
        });

    private sealed class GeneratedInput : MemoryStream
    {
        private long bytes;
        internal TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Completed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal long Bytes => Interlocked.Read(ref bytes);

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            buffer.Span.Fill(0x41);
            Interlocked.Add(ref bytes, buffer.Length);
            Started.TrySetResult();
            return ValueTask.FromResult(buffer.Length);
        }
    }

    private sealed class EarlyFinalInput(bool preview, string mode, Func<Task>? beforeThrow = null) : MemoryStream([1, 2, 3])
    {
        internal TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal int ReadCalls { get; private set; }
        internal bool Finished { get; private set; }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            ReadCalls++;
            if (preview && ReadCalls == 1)
                return await base.ReadAsync(buffer, cancellationToken);

            Started.TrySetResult();
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            try
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, mode == "linked" ? linked.Token : cancellationToken);
                return 0;
            }
            catch (OperationCanceledException ex)
            {
                if (mode == "complete")
                    return await base.ReadAsync(buffer[..1], CancellationToken.None);
                if (beforeThrow is not null)
                    await beforeThrow();
                if (mode == "partial")
                    _ = ReadByte();
                if (mode == "unrelated")
                    throw new OperationCanceledException(new CancellationToken(canceled: true));
                if (mode == "io")
                    throw new IOException("Fixture I/O failure.", ex);
                throw;
            }
            finally { Finished = true; }
        }
    }

    private sealed class BlockingInput : MemoryStream
    {
        internal TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal int ReadCalls { get; private set; }
        internal bool Finished { get; private set; }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            ReadCalls++;
            Started.TrySetResult();
            try
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
                return 0;
            }
            finally
            {
                Finished = true;
            }
        }
    }

    private sealed class FailingInput : MemoryStream
    {
        internal TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            Started.TrySetResult();
            try { await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken); }
            catch (OperationCanceledException ex) { throw new IOException("custom information", ex); }
            return 0;
        }
    }

    private sealed class BlockingDestination : MemoryStream
    {
        internal bool Finished { get; private set; }
        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            try { await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken); }
            finally { Finished = true; }
        }
    }

    private sealed class PartialDestination : MemoryStream
    {
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            WriteByte(buffer.Span[0]);
            throw new IOException("custom information");
        }

        public override void Flush() => throw new InvalidOperationException("Caller destination must not be flushed.");
        public override Task FlushAsync(CancellationToken cancellationToken) =>
            throw new InvalidOperationException("Caller destination must not be flushed.");
    }
}
