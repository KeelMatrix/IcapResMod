using System.Globalization;

namespace KeelMatrix.IcapResMod.Tests;

public sealed class ProtocolTests
{
    [Theory]
    [InlineData(0, 0, true, true)]
    [InlineData(0, 0, false, false)]
    [InlineData(1, 0, true, false)]
    [InlineData(1, 1, true, true)]
    [InlineData(63, 64, false, true)]
    [InlineData(64, 64, false, false)]
    [InlineData(65, 64, false, false)]
    [InlineData(65, 64, true, false)]
    [InlineData(64, 64, true, true)]
    public async Task PreviewAndContinuationPreserveShortReads(int bytes, int preview, bool known, bool ieof)
    {
        using var peer = new LoopbackPeer();
        var payload = Enumerable.Range(0, bytes).Select(b => (byte)b).ToArray();
        byte[] source = known ? [.. payload, 255] : payload;
        using var input = new ShortStream(source);
        using var output = new MemoryStream();
        var request = IcapResModRequest.ForBinaryContent(known ? bytes : null) with { PreviewBytes = preview };
        Task server = peer.ServeAsync(async (stream, token) =>
        {
            var icap = await LoopbackPeer.ReadBlockAsync(stream, token);
            var headers = await LoopbackPeer.ReadBlockAsync(stream, token);
            Assert.Contains(FormattableString.Invariant($"Preview: {preview}\r\n"), icap, StringComparison.Ordinal);
            if (known)
                Assert.Contains(FormattableString.Invariant($"Content-Length: {bytes}\r\n"), headers, StringComparison.Ordinal);

            var prefix = await LoopbackPeer.ReadChunkSeriesAsync(stream, token);
            Assert.Equal(payload.Take(preview), prefix.Body);
            Assert.Equal(ieof ? "0; ieof" : "0", prefix.Ending);
            if (!ieof)
            {
                await LoopbackPeer.ReplyAsync(stream, "ICAP/1.0 100 Continue\r\n\r\n", token);
                var tail = await LoopbackPeer.ReadChunkSeriesAsync(stream, token);
                Assert.Equal(payload.Skip(preview), tail.Body);
                Assert.Equal("0", tail.Ending);
            }

            const string http = "HTTP/1.1 403 Blocked\r\nSet-Cookie: a=1\r\nset-cookie: b=2\r\n\r\n";
            string result = FormattableString.Invariant(
                $"ICAP/1.0 200 OK\r\nEncapsulated: res-hdr=0, res-body={http.Length}\r\n\r\n{http}7; x=\"a;b\"\r\nBLOCKED\r\n0\r\nX-Trace: first\r\nx-trace: second\r\n\r\n");
            // Separate byte-sized writes exercise framing across transport reads.
            foreach (char octet in result)
                await LoopbackPeer.ReplyAsync(stream, octet.ToString(CultureInfo.InvariantCulture), token);
        });

        var client = new IcapResModClient(peer.Uri);
        var adapted = await client.AdaptAsync(request, input, output, peer.Token);
        await server;
        Assert.Equal(IcapResModOutcome.Modified, adapted.Outcome);
        Assert.Equal(bytes, adapted.InputBytesConsumed);
        Assert.Equal(7, adapted.AdaptedBodyBytesWritten);
        Assert.Equal("BLOCKED"u8.ToArray(), output.ToArray());
        Assert.Equal(403, adapted.Response?.StatusCode);
        Assert.Equal(["a=1", "b=2"], adapted.Response!.Headers.GetValues("SET-cookie"));
        Assert.Equal(["first", "second"], adapted.Trailers.GetValues("x-trace"));
        Assert.Equal(known ? 0 : 1, input.EofReads);
    }

    [Theory]
    [InlineData("ICAP/1.0 204 No Content\r\nISTag: \"unfinished\"", IcapFailureKind.Protocol)]
    [InlineData("ICAP/1.0 204 No Content\r\nEncapsulated: null-body=1\r\n\r\n", IcapFailureKind.Protocol)]
    [InlineData("ICAP/1.0 204 No Content\r\nEncapsulated: null-body=0\r\nencapsulated: null-body=0\r\n\r\n", IcapFailureKind.Protocol)]
    [InlineData("ICAP/1.0 100 Continue\r\n\r\n", IcapFailureKind.Protocol)]
    [InlineData("ICAP/1.0 20x Bad\r\n\r\n", IcapFailureKind.Protocol)]
    [InlineData("ICAP/1.0 201 Created\r\n\r\n", IcapFailureKind.UnsupportedResponse)]
    [InlineData("ICAP/1.0 206 Partial\r\n\r\n", IcapFailureKind.UnsupportedResponse)]
    [InlineData("ICAP/1.0 400 Bad Request\r\n\r\n", IcapFailureKind.Server)]
    [InlineData("ICAP/1.0 503 Unavailable\r\n\r\n", IcapFailureKind.Server)]
    [InlineData("ICAP/1.0 200 OK\r\nEncapsulated: res-body=1\r\n\r\n", IcapFailureKind.Protocol)]
    [InlineData("ICAP/1.0 200 OK\r\nEncapsulated: req-body=0\r\n\r\n", IcapFailureKind.Protocol)]
    [InlineData("ICAP/1.0 200 OK\r\nEncapsulated: res-hdr=0,res-hdr=10,res-body=20\r\n\r\n", IcapFailureKind.Protocol)]
    [InlineData("ICAP/1.0 200 OK\r\nEncapsulated: res-hdr=0,res-body=18\r\n\r\nHTTP/1.1 200 OK\r\n\r\n", IcapFailureKind.Protocol)]
    [InlineData("ICAP/1.0 200 OK\r\nEncapsulated: res-hdr=0,res-body=20\r\n\r\nHTTP/1.1 200 OK\r\n\r\n", IcapFailureKind.Protocol)]
    [InlineData("ICAP/1.0 200 OK\r\nEncapsulated: res-body=0\r\n\r\n-1\r\n", IcapFailureKind.Protocol)]
    [InlineData("ICAP/1.0 200 OK\r\nEncapsulated: res-body=0\r\n\r\n8000000000000000\r\n", IcapFailureKind.Protocol)]
    [InlineData("ICAP/1.0 200 OK\r\nEncapsulated: res-body=0\r\n\r\n2\r\nA", IcapFailureKind.Protocol)]
    [InlineData("ICAP/1.0 200 OK\r\nEncapsulated: res-body=0\r\n\r\n1\r\nAX\r\n", IcapFailureKind.Protocol)]
    [InlineData("ICAP/1.0 200 OK\r\nEncapsulated: res-body=0\r\n\r\n0; use-original-body=4\r\n\r\n", IcapFailureKind.UnsupportedResponse)]
    [InlineData("ICAP/1.0 200 OK\r\nEncapsulated: res-body=0\r\n\r\n0; x=\"unterminated\r\n\r\n", IcapFailureKind.Protocol)]
    [InlineData("ICAP/1.0 200 OK\r\nEncapsulated: res-body=0\r\n\r\n0\r\nContent-Length: 1\r\n\r\n", IcapFailureKind.Protocol)]
    public async Task InvalidOrUnsupportedResponsesFail(string response, IcapFailureKind kind)
    {
        using var peer = new LoopbackPeer();
        Task server = peer.ServeAsync(async (stream, token) =>
        {
            await LoopbackPeer.ReadBlockAsync(stream, token);
            await LoopbackPeer.ReadBlockAsync(stream, token);
            await LoopbackPeer.ReadChunkSeriesAsync(stream, token);
            await LoopbackPeer.ReplyAsync(stream, response, token);
        });
        using var destination = new MemoryStream();
        var error = await Assert.ThrowsAsync<IcapExchangeException>(() => new IcapResModClient(peer.Uri)
            .AdaptAsync(IcapResModRequest.ForBinaryContent(0), Stream.Null, destination, peer.Token));
        await server;
        Assert.Equal(kind, error.Kind);
        Assert.DoesNotContain("unfinished", error.Message, StringComparison.Ordinal);
        Assert.True(destination.CanWrite);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ContinueIsOnlyValidOnceAfterIncompletePreview(bool ieof)
    {
        using var peer = new LoopbackPeer();
        Task server = peer.ServeAsync(async (stream, token) =>
        {
            await LoopbackPeer.ReadBlockAsync(stream, token);
            await LoopbackPeer.ReadBlockAsync(stream, token);
            await LoopbackPeer.ReadChunkSeriesAsync(stream, token);
            await LoopbackPeer.ReplyAsync(stream, "ICAP/1.0 100 Continue\r\n\r\n", token);
            if (!ieof)
            {
                await LoopbackPeer.ReadChunkSeriesAsync(stream, token);
                await LoopbackPeer.ReplyAsync(stream, "ICAP/1.0 100 Continue\r\n\r\n", token);
            }
        });
        using var input = new MemoryStream([1, 2]);
        using var output = new MemoryStream();
        var error = await Assert.ThrowsAsync<IcapExchangeException>(() => new IcapResModClient(peer.Uri).AdaptAsync(
            IcapResModRequest.ForBinaryContent(2) with { PreviewBytes = ieof ? 2 : 1 }, input, output, peer.Token));
        Assert.Equal(IcapFailureKind.Protocol, error.Kind);
        await server;
    }

    private sealed class ShortStream(byte[] bytes) : MemoryStream(bytes)
    {
        internal int EofReads { get; private set; }
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override bool CanSeek => false;
        public override long Seek(long offset, SeekOrigin loc) => throw new NotSupportedException();

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            int result = await base.ReadAsync(buffer[..1], cancellationToken);
            if (result == 0)
                EofReads++;
            return result;
        }
    }
}
