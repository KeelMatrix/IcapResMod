namespace KeelMatrix.IcapResMod.Tests;

public sealed class MetadataTests
{
    [Fact]
    public async Task EncapsulationOffsetsMatchLatin1OctetsAndTheEscapedServiceIdentifier()
    {
        using var peer = new LoopbackPeer();
        var uri = new Uri(peer.Uri.GetLeftPart(UriPartial.Authority) + "/one/%2e%2e/two%2Fthree?a=b%2fc");
        using var input = new MemoryStream([1, 2]);
        using var output = new MemoryStream();
        IcapHeader[] fields = [new("X-Name", "caf\u00e9"), new("X-Name", "\u00ff")];
        var headers = new IcapHeaders(fields);
        fields[0] = new IcapHeader("X-Name", "changed");
        var request = new IcapResModRequest(new("HTTP/1.1", 200, "OK", headers))
        {
            OriginalRequest = new("GET", "/private", "HTTP/1.1", new IcapHeaders([new("Host", "never-contact.invalid")])),
            ContentLength = 1
        };
        Task server = peer.ServeAsync(async (stream, token) =>
        {
            string icap = await LoopbackPeer.ReadBlockAsync(stream, token);
            string original = await LoopbackPeer.ReadBlockAsync(stream, token);
            string response = await LoopbackPeer.ReadBlockAsync(stream, token);
            var (body, _) = await LoopbackPeer.ReadChunkSeriesAsync(stream, token);
            Assert.Contains("/one/%2e%2e/two%2Fthree?a=b%2fc ICAP/1.0", icap, StringComparison.Ordinal);
            Assert.Contains(FormattableString.Invariant(
                $"Encapsulated: req-hdr=0, res-hdr={original.Length + 2}, res-body={original.Length + response.Length + 4}"),
                icap, StringComparison.Ordinal);
            Assert.Contains("Host: never-contact.invalid", original, StringComparison.Ordinal);
            Assert.Contains("X-Name: caf\u00e9\r\nX-Name: \u00ff\r\n", response, StringComparison.Ordinal);
            Assert.Equal([1], body);
            await LoopbackPeer.ReplyAsync(stream, "ICAP/1.0 200 OK\r\nEncapsulated: null-body=0\r\n\r\n", token);
        });
        var result = await new IcapResModClient(uri).AdaptAsync(request, input, output, peer.Token);
        await server;
        Assert.Equal(1, input.Position);
        Assert.Null(result.Response);
        Assert.Equal(IcapResModOutcome.Modified, result.Outcome);
    }

    [Theory]
    [InlineData(2, 100, 100, 0, true)]
    [InlineData(2, 100, 100, 0, false)]
    [InlineData(3, 100, 100, 0, true)]
    [InlineData(3, 100, 100, 1, false)]
    [InlineData(3, 180, 80, 0, true)]
    [InlineData(3, 180, 80, 1, false)]
    public async Task MetadataLimitAcceptsItsBoundary(int fields, int block, int line, int extra, bool valid)
    {
        using var peer = new LoopbackPeer();
        const string start = "ICAP/1.0 200 OK\r\nMethods: RESPMOD\r\n";
        string body;
        if (fields == 2)
            body = valid ? "X: 1\r\n" : "X: 1\r\nY: 2\r\n";
        else if (line == 80)
            body = $"X: {new string('a', line - 3 + extra)}\r\n";
        else
            body = $"X: {new string('a', block - start.Length - 7 + extra)}\r\n";
        Task server = peer.ServeAsync(async (stream, token) =>
        {
            await LoopbackPeer.ReadBlockAsync(stream, token);
            await LoopbackPeer.ReplyAsync(stream, start + body + "\r\n", token);
        });
        var limits = new IcapProtocolLimits { MaxIcapHeaderBytes = block, MaxIcapHeaderFields = fields, MaxLineBytes = line };
        var operation = new IcapResModClient(peer.Uri, new() { Limits = limits }).GetServiceOptionsAsync(peer.Token);
        if (valid)
            Assert.Contains("RESPMOD", (await operation).Methods);
        else
            Assert.Equal(IcapFailureKind.Limit, (await Assert.ThrowsAsync<IcapExchangeException>(async () => await operation)).Kind);
        await server;
    }
}
