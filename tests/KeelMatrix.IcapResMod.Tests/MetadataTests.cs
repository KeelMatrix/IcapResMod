using System.Text;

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
    [InlineData(3, 100, 100, 0, true)]
    [InlineData(3, 100, 100, 0, false)]
    [InlineData(4, 100, 100, 0, true)]
    [InlineData(4, 100, 100, 1, false)]
    [InlineData(4, 180, 80, 0, true)]
    [InlineData(4, 180, 80, 1, false)]
    public async Task MetadataLimitAcceptsItsBoundary(int fields, int block, int line, int extra, bool valid)
    {
        using var peer = new LoopbackPeer();
        const string start = "ICAP/1.0 200 OK\r\nMethods: RESPMOD\r\nEncapsulated: null-body=0\r\n";
        string body;
        if (fields == 3)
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

    [Theory]
    [InlineData(128, 512, 0)]
    [InlineData(128, 512, 1)]
    [InlineData(512, 132, 0)]
    [InlineData(512, 132, 1)]
    public async Task OutboundRequestLineUsesExactLineAndBlockBudgets(int line, int block, int extra)
    {
        var options = new IcapResModClientOptions
        {
            Limits = new() { MaxLineBytes = line, MaxHttpHeaderBytes = block }
        };
        var client = new IcapResModClient(new Uri("icap://localhost/adapt"), options);
        using var output = new MemoryStream();
        var metadata = new IcapHttpRequest(new string('M', 117 + extra), "/", "HTTP/1.1", IcapHeaders.Empty);
        var request = IcapResModRequest.ForBinaryContent(0) with { OriginalRequest = metadata };
        var canceled = new CancellationToken(canceled: true);

        if (extra == 0)
            await Assert.ThrowsAsync<IcapExchangeCanceledException>(() => client.AdaptAsync(request, Stream.Null, output, canceled));
        else
            await Assert.ThrowsAsync<ArgumentException>(() => client.AdaptAsync(request, Stream.Null, output, canceled));
    }

    [Theory]
    [InlineData("icap://SERVER.example", "icap://server.example", "/some%2Fpath?search=")]
    [InlineData("icap://LOCALHOST", "icap://localhost", "/some%2Fpath?search=")]
    [InlineData("icaps://1-icap.example:11344", "icaps://1-icap.example:11344", "/?search=")]
    [InlineData("icap://example.com:001344", "icap://example.com:1344", "?search=")]
    [InlineData("ICAP://example.com:0001", "icap://example.com:1", "?search=")]
    [InlineData("ICAPS://[::1]:00065535", "icaps://[::1]:65535", "/%2e/x%2fy?search=")]
    [InlineData("icap://bücher.example", "icap://xn--bcher-kva.example", "/some%2Fpath?search=")]
    [InlineData("icaps://bücher.example:443", "icaps://xn--bcher-kva.example:443", "/?search=")]
    [InlineData("icap://xn--bcher-kva.example.", "icap://xn--bcher-kva.example.", "/some%2Fpath?search=")]
    [InlineData("icaps://xn--bcher-kva.example:443", "icaps://xn--bcher-kva.example:443", "?search=")]
    [InlineData("icaps://XN--BCHER-KVA.EXAMPLE:443", "icaps://xn--bcher-kva.example:443", "?search=")]
    [InlineData("icaps://bücher\u3002example\uff61:00443", "icaps://xn--bcher-kva.example.:443", "/%2e/x%2fy?search=")]
    [InlineData("icap://example.net.", "icap://example.net.", "?search=")]
    [InlineData("icap://ａｂ\u3002example", "icap://ab.example", "/?search=")]
    [InlineData("icap://ａｂ\uff0eexample\u3002", "icap://ab.example.", "/?search=")]
    [InlineData("icap://127.0.0.1", "icap://127.0.0.1", "/?search=")]
    [InlineData("icaps://127.0.0.1:443", "icaps://127.0.0.1:443", "/?search=")]
    [InlineData("icap://[0000:0000:0000:0000:0000:0000:0000:0001]", "icap://[::1]", "/?search=")]
    [InlineData("icap://[::1]:001344", "icap://[::1]:1344", "/%2e/x%2fy?search=")]
    [InlineData("icaps://[2001:0db8:0:0:0:0:0:0001]:443", "icaps://[2001:db8::1]:443", "/?search=")]
    public async Task EndpointRequestLinesAndBlocksUseTheCompleteEncodedAuthority(string input, string normalized, string path)
    {
        const int limit = 128;
        string escaped = path[0] == '/' ? path : "/" + path;
        string padding = new('a', limit - normalized.Length - escaped.Length - "OPTIONS  ICAP/1.0".Length);
        var uri = new Uri(input + path + padding);
        var over = new Uri(input + path + padding + "a");
        string target = normalized + escaped + padding;
        var settings = new IcapResModClientOptions { Limits = new() { MaxLineBytes = limit } };
        Assert.Throws<ArgumentException>(() => new IcapResModClient(over, settings));
        Assert.Throws<ArgumentException>(() => new IcapResModClient(over, new() { Limits = new() { MaxIcapHeaderBytes = limit + 4 } }));
        _ = new IcapResModClient(uri, new() { Limits = new() { MaxIcapHeaderBytes = limit + 4 } });
        var canceled = new CancellationToken(canceled: true);
        var endpoint = new Endpoint(uri, settings.Limits);
        string authority = normalized[(normalized.IndexOf("://", StringComparison.Ordinal) + 3)..];
        int colon = authority.LastIndexOf(':');
        int expectedPort = colon > authority.IndexOf(']') ?
            int.Parse(authority.AsSpan(colon + 1), System.Globalization.CultureInfo.InvariantCulture) : 1344;
        Assert.Equal(expectedPort, endpoint.Port);
        if (authority.StartsWith('['))
            Assert.Equal(authority[1..authority.IndexOf(']')], endpoint.Host);
        else
            Assert.Equal(authority.Split(':')[0], endpoint.Host);
        var request = new IcapResModRequest(new("HTTP/1.1", 204, "No Content", IcapHeaders.Empty));
        const string response = "HTTP/1.1 204 No Content\r\n\r\n";
        using var output = new MemoryStream();
        foreach (bool optionsExchange in new[] { true, false })
        {
            byte[] encoded = optionsExchange ? RequestFraming.Options(endpoint, settings.Limits) :
                RequestFraming.Adapt(endpoint, request, settings).Icap;
            string method = optionsExchange ? "OPTIONS" : "RESPMOD";
            string layout = optionsExchange ? "null-body=0" : FormattableString.Invariant($"res-hdr=0, null-body={response.Length}");
            string allow = optionsExchange ? "" : "Allow: 204\r\n";
            string expected = $"{method} {target} ICAP/1.0\r\nHost: {authority}\r\nEncapsulated: {layout}\r\n{allow}\r\n";
            Assert.Equal(expected, Encoding.ASCII.GetString(encoded));

            var exactBlock = new IcapResModClient(uri, new() { Limits = new() { MaxLineBytes = limit, MaxIcapHeaderBytes = expected.Length } });
            var shortBlock = new IcapResModClient(uri, new() { Limits = new() { MaxLineBytes = limit, MaxIcapHeaderBytes = expected.Length - 1 } });
            await Assert.ThrowsAsync<IcapExchangeCanceledException>(() => ExchangeAsync(exactBlock));
            await Assert.ThrowsAsync<ArgumentException>(async () => await ExchangeAsync(shortBlock));

            Task ExchangeAsync(IcapResModClient client) => optionsExchange ? client.GetServiceOptionsAsync(canceled) :
                client.AdaptAsync(request, Stream.Null, output, canceled);
        }
    }

    [Theory]
    [InlineData("%12")]
    [InlineData("%2512")]
    [InlineData("%0")]
    [InlineData("%eth0")]
    [InlineData("%25eth0")]
    [InlineData("%25%31")]
    [InlineData("%12%34")]
    [InlineData("%")]
    [InlineData("%25")]
    [InlineData("%ZZ")]
    [InlineData("%12?if")]
    [InlineData("%test/64")]
    public void ScopedIpv6IsInvalidAtTheSharedIntake(string zone)
    {
        foreach (string scheme in new[] { "icap", "icaps" })
        {
            var uri = new Uri($"{scheme}://[fe80::1{zone}]:1344/%2e/adapt?q=%25");
            var error = Assert.Throws<ArgumentException>("endpoint", () => new IcapResModClient(uri));
            Assert.Contains("zone identifiers", error.Message, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("icap", '.', false)]
    [InlineData("icap", '.', true)]
    [InlineData("icap", '\u3002', true)]
    [InlineData("icaps", '.', false)]
    [InlineData("icaps", '.', true)]
    [InlineData("icaps", '\uff0e', false)]
    [InlineData("icaps", '\uff61', true)]
    public void CompleteDnsNameFitsInTheWireLimit(string scheme, char dot, bool explicitRoot)
    {
        string suffix = explicitRoot ? dot.ToString() : "";
        string prefix = string.Join(dot, new string('a', 63), new string('b', 63), new string('c', 63));
        string port = scheme == "icaps" ? ":11344" : "";
        Uri Service(string name) => new($"{scheme}://{name}{suffix}{port}/%2e/adapt?q=%25");

        _ = new IcapResModClient(Service(prefix + dot + new string('d', 61))); // 255 wire octets
        var oneOver = Service(prefix + dot + new string('d', 62));
        Assert.Throws<ArgumentException>("endpoint", () => new IcapResModClient(oneOver));

        var longer = Service(string.Join(dot, Enumerable.Repeat(new string('a', 63), 6)));
        Assert.Throws<ArgumentException>("endpoint", () => new IcapResModClient(longer));
    }

    [Theory]
    [InlineData("icap", '.', "", "bücher", "xn--bcher-kva")]
    [InlineData("icaps", '\u3002', "\uff61", "BÜCHER", "xn--bcher-kva")]
    [InlineData("icap", '\uff0e', "", "a\u200eb", "ab")]
    [InlineData("icaps", '\uff61', ".", "a\u200eb", "ab")]
    public void DnsWireLimitUsesTheNormalizedName(string scheme, char dot, string root, string unicode, string ascii)
    {
        string prefix = string.Join(dot, new string('a', 63), new string('b', 63), new string('c', 63));
        string port = scheme == "icaps" ? ":11344" : ":1344";
        Uri Service(string label, int tailLength) => new($"{scheme}://{prefix}{dot}{label}{dot}{new string('d', tailLength)}{root}{port}/adapt");
        int exactTailLength = 60 - ascii.Length; // 253 text octets without the root dot

        foreach (string label in new[] { unicode, ascii })
        {
            _ = new IcapResModClient(Service(label, exactTailLength));
            var oneOver = Service(label, exactTailLength + 1);
            Assert.Throws<ArgumentException>("endpoint", () => new IcapResModClient(oneOver));
        }
    }

    [Theory]
    [InlineData("icap", "")]
    [InlineData("icaps", ".")]
    public void DnsLabelLimitUsesTheNormalizedLabel(string scheme, string root)
    {
        Uri Service(string host) => new($"{scheme}://{host}{root}:11344/adapt");
        var ascii = Service(new string('a', 63));
        var unicode = Service(new string('a', 55) + "ü"); // 63 octets in Punycode
        _ = new IcapResModClient(ascii);
        _ = new IcapResModClient(unicode);

        var longAscii = Service(new string('a', 64));
        var longUnicode = Service(new string('a', 56) + "ü");
        Assert.Throws<ArgumentException>("endpoint", () => new IcapResModClient(longAscii));
        Assert.Throws<ArgumentException>("endpoint", () => new IcapResModClient(longUnicode));
    }

    [Theory]
    [InlineData("xn--.example")]
    [InlineData("xn--a.example")]
    [InlineData("example.XN--A.")]
    [InlineData("xn--abc-.example")]
    [InlineData("xn--abc-\u3002bücher.example")]
    [InlineData("xn--ab-5da.example")] // Noncanonical encoding of "a\u00adb", which maps to "ab".
    [InlineData("bücher\u3002xn--ab-5da.example")]
    public void InvalidAsciiIdnLabelsAreRejectedDuringConstruction(string host)
    {
        foreach (string authority in new[] { "icap://", "icaps://" })
        {
            var uri = new Uri($"{authority}{host}:11344/%2e/adapt?q=%25");
            Assert.Throws<ArgumentException>("endpoint", () => new IcapResModClient(uri));
        }
    }

    [Theory]
    [InlineData("example-.net")]
    [InlineData("example.-net")]
    [InlineData("example.net-")]
    [InlineData("example.ｅｎｄ－")]
    [InlineData("a_b.example")]
    [InlineData("\u200e")]
    [InlineData("\u200f")]
    [InlineData("\u202a\u202c")]
    [InlineData("\u200e.example")]
    [InlineData("\u200e\u3002example")]
    [InlineData("a.\u200e.b")]
    [InlineData("a\uff0e\u200f\uff61b")]
    [InlineData("a.\u200e")]
    [InlineData("a\uff61\u200f")]
    [InlineData("a.\u200e.")]
    [InlineData("a\uff0fb.example")]
    public void MalformedDnsNameIsAnInvalidEndpointArgument(string host)
    {
        foreach (string scheme in new[] { "icap", "icaps" })
        {
            var uri = new Uri($"{scheme}://{host}:1344/%2e/adapt?q=%25");
            Assert.Throws<ArgumentException>("endpoint", () => new IcapResModClient(uri));
        }
    }

    [Theory]
    [InlineData("example..net")]
    [InlineData("example\u3002.net")]
    [InlineData("example.net..")]
    public void RawEmptyLabelDoesNotFormAServiceEndpoint(string host)
    {
        foreach (string scheme in new[] { "icap", "icaps" })
        {
            if (Uri.TryCreate($"{scheme}://{host}:11344/adapt", UriKind.Absolute, out Uri? uri))
                Assert.Throws<ArgumentException>("endpoint", () => new IcapResModClient(uri));
        }
    }

    [Theory]
    [InlineData("abcdefghijklmnopqrstuvwxyz.example", ":001344")]
    [InlineData("bücher.example", "")]
    public void OversizedAuthoritiesAreRejectedWithoutProportionalCopies(string label, string port)
    {
        static string Service(string label, string port, int count)
        {
            string repeated = string.Join('.', Enumerable.Repeat(label, count));
            return $"icap://{repeated}{port}/path?q=value";
        }

        var small = new Uri(Service(label, port, 32));
        var large = new Uri(Service(label, port, 512));
        var options = new IcapResModClientOptions { Limits = new() { MaxLineBytes = 128 } };
        long baseline = MeasureRejection(small);
        long allocated = MeasureRejection(large);
        Assert.InRange(allocated, 0, baseline + 4096);

        long MeasureRejection(Uri uri)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            var error = Assert.Throws<ArgumentException>(() => new IcapResModClient(uri, options));
            long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
            Assert.Contains("configured byte limits", error.Message, StringComparison.Ordinal);
            return bytes;
        }
    }

    [Fact]
    public void OversizedScopeIsRejectedWithoutCopyingIt()
    {
        var uri = new Uri("icaps://[fe80::1%25" + new string('a', 40_000) + "]:443/adapt");
        _ = new IcapResModClient(new Uri("icaps://[::1]:443/adapt"));
        long before = GC.GetAllocatedBytesForCurrentThread();
        var error = Assert.Throws<ArgumentException>("endpoint", () => new IcapResModClient(uri));
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 8 * 1024);
        Assert.Contains("zone identifiers", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task OversizedCallerStringsAreRejectedWithoutProportionalCopies()
    {
        var options = new IcapResModClientOptions { Limits = new() { MaxLineBytes = 128 } };
        var client = new IcapResModClient(new Uri("icap://localhost/adapt"), options);
        string huge = new('M', 2 * 1024 * 1024);
        var request = IcapResModRequest.ForBinaryContent(0) with
        {
            OriginalRequest = new(huge, "/", "HTTP/1.1", IcapHeaders.Empty)
        };
        using var output = new MemoryStream();
        var canceled = new CancellationToken(canceled: true);
        await Assert.ThrowsAsync<ArgumentException>(() => client.AdaptAsync(request, Stream.Null, output, canceled));

        var service = new Uri("icap://localhost/adapt?query=" + new string('a', 40_000));
        long before = GC.GetAllocatedBytesForCurrentThread();
        Task adaptation = client.AdaptAsync(request, Stream.Null, output, canceled);
        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        await Assert.ThrowsAsync<ArgumentException>(() => adaptation);
        Assert.InRange(bytes, 0, 64 * 1024);
        before = GC.GetAllocatedBytesForCurrentThread();
        Assert.Throws<ArgumentException>(() => new IcapResModClient(service, options));
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 64 * 1024);
    }
}
