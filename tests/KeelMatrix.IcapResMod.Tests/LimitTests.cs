namespace KeelMatrix.IcapResMod.Tests;

public sealed class LimitTests
{
    [Theory]
    [InlineData(64, true)]
    [InlineData(65, false)]
    public async Task ExactAdaptedLimitSucceedsAndOverflowIsNotWritten(int size, bool valid)
    {
        using var peer = new LoopbackPeer();
        using var destination = new MemoryStream();
        Task server = peer.ServeAsync(async (stream, token) =>
        {
            await LoopbackPeer.ReadBlockAsync(stream, token);
            await LoopbackPeer.ReadBlockAsync(stream, token);
            await LoopbackPeer.ReadChunkSeriesAsync(stream, token);
            await LoopbackPeer.ReplyAsync(stream,
                FormattableString.Invariant($"ICAP/1.0 200 OK\r\nEncapsulated: res-body=0\r\n\r\n{size:x}\r\n{new string('A', size)}\r\n0\r\n\r\n"), token);
        });
        var client = new IcapResModClient(peer.Uri, new() { MaxAdaptedBodyBytes = 64 });
        Task<IcapResModResult> result = client.AdaptAsync(
            IcapResModRequest.ForBinaryContent(0), Stream.Null, destination, peer.Token);
        if (valid)
            Assert.Equal(64, (await result).AdaptedBodyBytesWritten);
        else
        {
            Assert.Equal(IcapFailureKind.Limit, (await Assert.ThrowsAsync<IcapExchangeException>(async () => await result)).Kind);
            Assert.Equal(0, destination.Length);
        }
        await server;
    }

    [Theory]
    [InlineData(9, false, 8)]
    [InlineData(7, true, 8)]
    public async Task UnknownLimitProbeAndKnownEarlyEofAreFailures(int bytes, bool known, int cap)
    {
        using var peer = new LoopbackPeer();
        using var input = new MemoryStream(new byte[bytes]);
        using var output = new MemoryStream();
        Task server = peer.ServeAsync(async (stream, token) =>
        {
            await LoopbackPeer.ReadBlockAsync(stream, token);
            await LoopbackPeer.ReadBlockAsync(stream, token);
            using var sent = new MemoryStream();
            await stream.CopyToAsync(sent, token);
            string content = System.Text.Encoding.Latin1.GetString(sent.ToArray());
            Assert.Equal(known ? "7\r\n" : "8\r\n", content[..3]);
            Assert.Equal((known ? 7 : 8) + 5, content.Length);
        });
        var client = new IcapResModClient(peer.Uri, new() { MaxInputBytes = cap });
        var error = await Assert.ThrowsAsync<IcapExchangeException>(() => client.AdaptAsync(
            IcapResModRequest.ForBinaryContent(known ? 8 : null), input, output, peer.Token));
        Assert.Equal(known ? IcapFailureKind.Input : IcapFailureKind.Limit, error.Kind);
        Assert.Equal(bytes, error.InputBytesConsumed);
        await server;
    }

    [Theory]
    [InlineData("Content-Length", "3")]
    [InlineData("Transfer-Encoding", "chunked")]
    [InlineData("Connection", "x-never-send")]
    [InlineData("bad name", "yes")]
    [InlineData("Content-Type", "a\r\nb: c")]
    [InlineData("Content-Type", "h\u007fi")]
    [InlineData("Content-Type", "€")]
    public async Task InvalidRequestMetadataIsRejectedBeforeInput(string name, string value)
    {
        using var peer = new LoopbackPeer();
        using var input = new MemoryStream([1]);
        using var output = new MemoryStream();
        var request = new IcapResModRequest(new("HTTP/1.1", 200, "OK", new IcapHeaders([new(name, value)])));
        await Assert.ThrowsAsync<ArgumentException>(() => new IcapResModClient(peer.Uri)
            .AdaptAsync(request, input, output, peer.Token));
        Assert.Equal(0, input.Position);
        Assert.Equal(0, output.Position);
    }

    [Theory]
    [InlineData("icap://u@host/path")]
    [InlineData("icap://host/first#fragment")]
    [InlineData("icap://host/first%0d%0A")]
    [InlineData("icap://[::1/64]:1344/path")]
    [InlineData("icap://[::1]:0/path")]
    [InlineData("icap://[::1]:/path")]
    [InlineData("icaps://host/path")]
    [InlineData("icaps://[::1]/path")]
    [InlineData("http://host/path")]
    public void InvalidEndpointFailsDuringConstruction(string uri) =>
        Assert.Throws<ArgumentException>(() => new IcapResModClient(new Uri(uri)));

    [Theory]
    [InlineData(24, 64, true)]
    [InlineData(25, 64, false)]
    [InlineData(24, 65, true)]
    public async Task ChunkLineAndOptionsDiscardAreBounded(int lineBytes, int bodySize, bool valid)
    {
        using var peer = new LoopbackPeer();
        Task server = peer.ServeAsync(async (stream, token) =>
        {
            await LoopbackPeer.ReadBlockAsync(stream, token);
            int extra = lineBytes - 4;
            string line = FormattableString.Invariant($"{bodySize:x};{new string('a', extra)}x");
            await LoopbackPeer.ReplyAsync(stream,
                $"ICAP/1.0 200 OK\r\nMethods: RESPMOD\r\nEncapsulated: opt-body=0\r\n\r\n{line}\r\n{new string('A', bodySize)}\r\n0\r\n\r\n",
                token);
        });
        var client = new IcapResModClient(peer.Uri, new() { Limits = new() { MaxChunkLineBytes = 24 } });
        var options = client.GetServiceOptionsAsync(peer.Token);
        if (valid)
            Assert.Contains("RESPMOD", (await options).Methods);
        else
            Assert.Equal(IcapFailureKind.Limit, (await Assert.ThrowsAsync<IcapExchangeException>(async () => await options)).Kind);
        await server;
    }

    [Theory]
    [InlineData(65536, 0, true)]
    [InlineData(65537, 0, false)]
    [InlineData(32768, 32768, true)]
    [InlineData(32768, 32769, false)]
    public async Task OptionsBodyCapUsesCumulativeDeclaredChunkSizes(int first, int second, bool valid)
    {
        using var peer = new LoopbackPeer();
        Task server = peer.ServeAsync(async (stream, token) =>
        {
            await LoopbackPeer.ReadBlockAsync(stream, token);
            await LoopbackPeer.ReplyAsync(stream,
                "ICAP/1.0 200 OK\r\nMethods: RESPMOD\r\nEncapsulated: opt-body=0\r\n\r\n",
                token);
            await ReplyChunkAsync(first, valid || second != 0);
            if (second != 0)
                await ReplyChunkAsync(second, valid);
            if (valid)
                await LoopbackPeer.ReplyAsync(stream, "0\r\n\r\n", token);

            async Task ReplyChunkAsync(int size, bool includePayload)
            {
                await LoopbackPeer.ReplyAsync(stream, FormattableString.Invariant($"{size:x}\r\n"), token);
                if (includePayload)
                    await LoopbackPeer.ReplyAsync(stream, $"{new string('a', size)}\r\n", token);
            }
        });
        var result = new IcapResModClient(peer.Uri).GetServiceOptionsAsync(peer.Token);
        if (valid)
            Assert.Contains("RESPMOD", (await result).Methods);
        else
            Assert.Equal(IcapFailureKind.Limit, (await Assert.ThrowsAsync<IcapExchangeException>(async () => await result)).Kind);
        await server;
    }
}
