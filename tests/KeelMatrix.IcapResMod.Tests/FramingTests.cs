using System.Net.Sockets;

namespace KeelMatrix.IcapResMod.Tests;

public sealed class FramingTests
{
    [Theory]
    [InlineData("GET", 204, null, null)]
    [InlineData("GET", 204, 0L, null)]
    [InlineData("GET", 205, 0L, null)]
    [InlineData("GET", 304, null, null)]
    [InlineData("GET", 304, 37L, 37L)]
    [InlineData("HEAD", 200, 0L, 0L)]
    [InlineData("HEAD", 200, 37L, 37L)]
    [InlineData("HEAD", 204, 0L, null)]
    public async Task HeaderOnlyInputSendsNeitherChunksNorPreview(string method, int status, long? length, long? wireLength)
    {
        using var peer = new LoopbackPeer();
        using var source = new MemoryStream([1]);
        using var destination = new MemoryStream();
        Task server = peer.ServeAsync(async (stream, token) =>
        {
            string head = await LoopbackPeer.ReadBlockAsync(stream, token);
            string request = await LoopbackPeer.ReadBlockAsync(stream, token);
            string response = await LoopbackPeer.ReadBlockAsync(stream, token);
            Assert.Contains(FormattableString.Invariant($"null-body={request.Length + response.Length + 4}\r\n"), head);
            Assert.DoesNotContain("Preview:", head, StringComparison.Ordinal);
            if (wireLength is long expected)
                Assert.Contains(FormattableString.Invariant($"Content-Length: {expected}\r\n"), response);
            else
                Assert.DoesNotContain("Content-Length:", response, StringComparison.Ordinal);

            await LoopbackPeer.ReplyAsync(stream, "ICAP/1.0 204 No Content\r\n\r\n", token);
            Assert.Equal(0, await stream.ReadAsync(new byte[1], token));
        });

        var result = await new IcapResModClient(peer.Uri, new() { MaxInputBytes = 1 }).AdaptAsync(
            Request(method, status, length), source, destination, peer.Token);
        await server;
        Assert.Equal(IcapResModOutcome.NoModification, result.Outcome);
        Assert.Equal(0, result.InputBytesConsumed);
        Assert.Equal(0, source.Position);
        Assert.Equal(0, destination.Position);
    }

    [Theory]
    [InlineData("ICAP/1.0 100 Continue\r\n\r\n")]
    [InlineData("ICAP/1.0 204 No Content\r\n\r\n")]
    public async Task HeaderOnlyRequestDoesNotEnterThePreviewDecision(string reply)
    {
        using var peer = new LoopbackPeer();
        using var output = new MemoryStream();
        Task server = peer.ServeAsync(async (stream, token) =>
        {
            string head = await LoopbackPeer.ReadBlockAsync(stream, token);
            Assert.DoesNotContain("Preview:", head, StringComparison.Ordinal);
            Assert.DoesNotContain("Allow:", head, StringComparison.Ordinal);
            await LoopbackPeer.ReadBlockAsync(stream, token);
            await LoopbackPeer.ReadBlockAsync(stream, token);
            await LoopbackPeer.ReplyAsync(stream, reply, token);
        });
        var request = Request("GET", 204, 0) with { AllowNoModification = false };
        var error = await Assert.ThrowsAsync<IcapExchangeException>(() =>
            new IcapResModClient(peer.Uri).AdaptAsync(request, Stream.Null, output, peer.Token));
        Assert.Equal(IcapFailureKind.Protocol, error.Kind);
        await server;
    }

    [Theory]
    [InlineData("GET", 204, 1L)]
    [InlineData("HEAD", 204, 1L)]
    [InlineData("GET", 100, null)]
    [InlineData("GET", 101, null)]
    [InlineData("CONNECT", 200, null)]
    [InlineData("CONNECT", 299, null)]
    public async Task InvalidOriginalResponseFailsBeforeSocketSetup(string method, int status, long? length)
    {
        var client = new IcapResModClient(new Uri("icap://localhost/adapt"), null, () => { },
            () => throw new InvalidOperationException("Invalid input reached transport."));
        using var destination = new MemoryStream();
        await Assert.ThrowsAsync<ArgumentException>(() => client.AdaptAsync(Request(method, status, length),
            Stream.Null, destination));
    }

    [Theory]
    [InlineData("GET", 200, null, null, null)]
    [InlineData("GET", 200, 0L, null, null)]
    [InlineData("GET", 200, 1L, null, IcapFailureKind.Protocol)]
    [InlineData("GET", 200, 0L, "", null)]
    [InlineData("GET", 200, 0L, "A", IcapFailureKind.Protocol)]
    [InlineData("GET", 200, 1L, "", IcapFailureKind.Protocol)]
    [InlineData("GET", 200, 1L, "A", null)]
    [InlineData("GET", 200, null, "A", null)]
    [InlineData("GET", 204, null, null, null)]
    [InlineData("GET", 204, 0L, null, IcapFailureKind.Protocol)]
    [InlineData("GET", 204, null, "", IcapFailureKind.Protocol)]
    [InlineData("GET", 304, 37L, null, null)]
    [InlineData("GET", 304, null, "", IcapFailureKind.Protocol)]
    [InlineData("HEAD", 200, 37L, null, null)]
    [InlineData("HEAD", 200, 37L, "A", IcapFailureKind.Protocol)]
    [InlineData("GET", 100, null, null, IcapFailureKind.UnsupportedResponse)]
    [InlineData("CONNECT", 200, null, null, IcapFailureKind.UnsupportedResponse)]
    [InlineData("CONNECT", 403, 1L, "A", null)]
    public async Task AdaptedResponseMustAgreeWithMethodStatusAndBodySection(
        string method, int status, long? length, string? body, IcapFailureKind? expectedFailure)
    {
        using var peer = new LoopbackPeer();
        using var source = new MemoryStream([1, 2]);
        using var destination = new MemoryStream();
        Task server = peer.ServeAsync(async (stream, token) =>
        {
            string head = await LoopbackPeer.ReadBlockAsync(stream, token);
            await LoopbackPeer.ReadBlockAsync(stream, token);
            await LoopbackPeer.ReadBlockAsync(stream, token);
            if (head.Contains("Preview:", StringComparison.Ordinal))
                await LoopbackPeer.ReadChunkSeriesAsync(stream, token);

            string http = FormattableString.Invariant($"HTTP/1.1 {status} fixture\r\n");
            if (length.HasValue)
                http += FormattableString.Invariant($"Content-Length: {length}\r\n");
            http += "\r\n";
            string layout = body is null ? "null-body" : "res-body";
            string reply = FormattableString.Invariant($"ICAP/1.0 200 OK\r\nEncapsulated: res-hdr=0, {layout}={http.Length}\r\n\r\n{http}");
            if (body is not null)
                reply += body.Length == 0 ? "0\r\n\r\n" : $"1\r\n{body}\r\n0\r\n\r\n";
            await LoopbackPeer.ReplyAsync(stream, reply, token);
        });

        var exchange = new IcapResModClient(peer.Uri).AdaptAsync(Request(method, 403, 1), source, destination, peer.Token);
        if (expectedFailure is IcapFailureKind kind)
            Assert.Equal(kind, (await Assert.ThrowsAsync<IcapExchangeException>(() => exchange)).Kind);
        else
        {
            var result = await exchange;
            Assert.Equal(status, result.Response?.StatusCode);
            Assert.Equal(body?.Length ?? 0, result.AdaptedBodyBytesWritten);
        }
        await server;
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task SocketSetupUsesTypedConnectBoundary(bool adapt, bool afterAcquisition)
    {
        using var acquired = new TcpClient();
        acquired.Client.Dispose();
        Func<TcpClient> factory = afterAcquisition ? () => acquired : () => throw new SocketException(10055);
        var client = new IcapResModClient(new Uri("icap://localhost/adapt"), null, () => { }, factory);
        using var destination = new MemoryStream();
        var failure = await Assert.ThrowsAsync<IcapExchangeException>(async () =>
        {
            if (adapt)
                await client.AdaptAsync(IcapResModRequest.ForBinaryContent(0), Stream.Null, destination, CancellationToken.None);
            else
                await client.GetServiceOptionsAsync(CancellationToken.None);
        });
        Assert.Equal(IcapFailureKind.Transport, failure.Kind);
        Assert.Equal(IcapExchangeStage.Connect, failure.Stage);
        if (afterAcquisition)
        {
            Assert.IsType<ObjectDisposedException>(failure.InnerException);
            Assert.Null(acquired.Client);
        }
        else
            Assert.IsType<SocketException>(failure.InnerException);
    }

    [Fact]
    public async Task PreCanceledOperationsNeverCreateASocket()
    {
        var client = new IcapResModClient(new Uri("icap://localhost/adapt"), null, () => { },
            () => throw new InvalidOperationException("Cancellation reached transport."));
        var token = new CancellationToken(canceled: true);
        var options = await Assert.ThrowsAsync<IcapExchangeCanceledException>(() => client.GetServiceOptionsAsync(token));
        using var destination = new MemoryStream();
        var adapt = await Assert.ThrowsAsync<IcapExchangeCanceledException>(() =>
            client.AdaptAsync(IcapResModRequest.ForBinaryContent(), Stream.Null, destination, token));
        Assert.Equal(token, options.CancellationToken);
        Assert.Equal(token, adapt.CancellationToken);
        Assert.Equal(IcapExchangeStage.Connect, options.Stage);
        Assert.Equal(IcapExchangeStage.Connect, adapt.Stage);
    }

    private static IcapResModRequest Request(string method, int status, long? length) =>
        new(new("HTTP/1.1", status, "fixture", IcapHeaders.Empty))
        {
            OriginalRequest = new(method, "/", "HTTP/1.1", IcapHeaders.Empty),
            ContentLength = length,
            PreviewBytes = 0
        };

}
