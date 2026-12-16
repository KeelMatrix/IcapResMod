using System.Globalization;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text;
using KeelMatrix.IcapResMod;

internal static class EndpointChecks
{
    private const string Path = "/one/%2e%2e/two%2Fthree?q=a%2fb";
    private const string OriginalResponse = "HTTP/1.1 200 OK\r\nContent-Length: 1\r\n\r\n";
    private const string UploadedBody = "1\r\nA\r\n0\r\n\r\n";
    private const string UnicodeLoopback = "ＬＯＣＡＬＨＯＳＴ";

    internal static async Task RunAsync(string mode, CancellationToken token)
    {
        using var explicitListener = new TcpListener(IPAddress.Loopback, 0);
        explicitListener.Start();
        int explicitPort = ((IPEndPoint)explicitListener.LocalEndpoint).Port;
        string port = explicitPort.ToString(CultureInfo.InvariantCulture);
        if (mode != "unregistered")
        {
            GenericUriParserOptions options = mode.EndsWith("-idn", StringComparison.Ordinal) ?
                GenericUriParserOptions.Idn | GenericUriParserOptions.IriParsing : GenericUriParserOptions.Default;
            int registeredPort = mode.StartsWith("positive-", StringComparison.Ordinal) ? explicitPort : -1;
            UriParser.Register(new GenericUriParser(options), "icap", registeredPort);
            UriParser.Register(new GenericUriParser(options), "icaps", registeredPort);
        }

        CheckConstructorCases(explicitPort, mode == "unregistered" || mode.EndsWith("-idn", StringComparison.Ordinal));
        using var defaultListener = new TcpListener(IPAddress.Loopback, 1344);
        defaultListener.Start();
        await CheckPlainAsync(defaultListener, "icap://127.0.0.1", "icap://127.0.0.1", token);
        await CheckPlainAsync(defaultListener, $"icap://{UnicodeLoopback}:001344", "icap://localhost:1344", token);
        await CheckPlainAsync(explicitListener, $"icap://127.0.0.1:00{port}", $"icap://127.0.0.1:{port}", token);

        using var ca = TlsCertificates.CreateAuthority();
        using var certificate = TlsCertificates.Issue(ca, server: true, IPAddress.Loopback);
        var secure = new IcapResModClient(new Uri($"icaps://{UnicodeLoopback}:00{port}{Path}"));
        foreach (string method in new[] { "OPTIONS", "RESPMOD" })
        {
            Task server = ObserveTlsAsync();
            try
            {
                await ExchangeAsync(secure, method, Stream.Null, token);
                throw new InvalidOperationException("The untrusted loopback certificate was accepted.");
            }
            catch (IcapExchangeException error) when (error.Kind == IcapFailureKind.Tls && error.Stage == IcapExchangeStage.Tls)
            {
                await server;
            }
        }
        Console.WriteLine($"Checked endpoint authority in a fresh process ({mode}).");

        async Task ObserveTlsAsync()
        {
            using var peer = await explicitListener.AcceptTcpClientAsync(token);
            await using var tls = new SslStream(peer.GetStream());
            string? name = null;
            try
            {
                await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
                {
                    EnabledSslProtocols = SslProtocols.Tls12,
                    ServerCertificateSelectionCallback = (_, host) =>
                    {
                        name = host;
                        return certificate;
                    }
                }, token);
            }
            catch (Exception error) when (error is AuthenticationException or IOException)
            {
                // A rejecting client can abort the server handshake.
            }
            if (name != "localhost")
                throw new InvalidOperationException("The ICAPS operation selected the wrong TLS server name.");
        }
    }

    private static void CheckConstructorCases(int explicitPort, bool uriSupportsUnicodeDots)
    {
        foreach (string host in new[] { "localhost", "127.0.0.1", "[::1]" })
        {
            Accept($"icap://{host}{Path}");
            Reject($"icaps://{host}{Path}");
            foreach (string scheme in new[] { "icap", "icaps" })
            {
                string authority = $"{scheme}://{host}";
                foreach (int port in new[] { 1, 1344, explicitPort, 65535 })
                    Accept(FormattableString.Invariant($"{authority}:00{port}{Path}"));
                foreach (string port in new[] { "", "0", "000", "65536" })
                    Reject($"{authority}:{port}{Path}");
            }
        }

        foreach (string scheme in new[] { "icap", "icaps" })
        {
            string Service(string host) => FormattableString.Invariant($"{scheme}://{host}:{explicitPort}{Path}");
            // A registered parser without IRI rejects Unicode dots during Uri construction.
            char[] separators = uriSupportsUnicodeDots ? ['.', '\u3002', '\uff0e', '\uff61'] : ['.'];
            foreach (char dot in separators)
            {
                string prefix = string.Join(dot, new string('a', 63), new string('b', 63), new string('c', 63));
                foreach (string root in new[] { "", dot.ToString() })
                {
                    Accept(Service($"bücher{dot}example{root}"));
                    Accept(Service($"XN--BCHER-KVA{dot}example{root}"));
                    Accept(Service(prefix + dot + new string('d', 61) + root));
                    Reject(Service(prefix + dot + new string('d', 62) + root));
                }
            }
            Accept(Service(new string('a', 63)));
            Accept(Service(new string('a', 55) + "ü"));
            Reject(Service(new string('a', 64)));
            Reject(Service(new string('a', 56) + "ü"));
            Reject(Service("xn--ab-5da.example"));
            Reject(Service("a.\u200e.b"));
            Reject(Service("[fe80::1%25eth0]"));
            Reject(Service("[fe80::1%12]"));
        }

        static void Accept(string address) => _ = new IcapResModClient(new Uri(address));

        static void Reject(string address)
        {
            // Some rejected forms, such as an overflowing port, may fail in Uri first.
            if (!Uri.TryCreate(address, UriKind.Absolute, out Uri? uri))
                return;
            try
            {
                _ = new IcapResModClient(uri);
            }
            catch (ArgumentException error) when (error.ParamName == "endpoint")
            {
                return;
            }
            throw new InvalidOperationException($"The client accepted invalid endpoint {address}.");
        }
    }

    private static async Task CheckPlainAsync(TcpListener listener, string address, string normalized, CancellationToken token)
    {
        string authority = normalized["icap://".Length..];
        const int lineLimit = 128;
        string path = Path + new string('x', lineLimit - normalized.Length - Path.Length - "OPTIONS  ICAP/1.0".Length);
        var uri = new Uri(address + path);
        var tooLong = new Uri(address + path + "x");
        RequireArgumentError(() => _ = new IcapResModClient(tooLong, new() { Limits = new() { MaxLineBytes = lineLimit } }));
        RequireArgumentError(() => _ = new IcapResModClient(tooLong, new() { Limits = new() { MaxIcapHeaderBytes = lineLimit + 4 } }));
        _ = new IcapResModClient(uri, new() { Limits = new() { MaxIcapHeaderBytes = lineLimit + 4 } });

        foreach (string method in new[] { "OPTIONS", "RESPMOD" })
        {
            string layout = method == "OPTIONS" ? "null-body=0" :
                FormattableString.Invariant($"res-hdr=0, res-body={OriginalResponse.Length}");
            string allow = method == "OPTIONS" ? "" : "Allow: 204\r\n";
            string expected = $"{method} {normalized}{path} ICAP/1.0\r\nHost: {authority}\r\nEncapsulated: {layout}\r\n{allow}\r\n";
            using var source = new MemoryStream([(byte)'A']);
            Task exchange = ExchangeAsync(WithBudget(expected.Length), method, source, token);
            Task<TcpClient> accept = listener.AcceptTcpClientAsync(token).AsTask();
            if (await Task.WhenAny(accept, exchange) == exchange)
                await exchange;
            using var peer = await accept;
            await using var wire = peer.GetStream();
            using var reader = new StreamReader(wire, leaveOpen: true);
            var header = new StringBuilder();
            string? line;
            do
            {
                line = await reader.ReadLineAsync(token);
                if (line is null)
                    throw new IOException("The client ended the request before the headers were complete.");
                header.Append(line).Append("\r\n");
            } while (line.Length != 0);
            if (!string.Equals(header.ToString(), expected, StringComparison.Ordinal))
                throw new InvalidOperationException("Unexpected ICAP request authority or service identifier.");
            if (method == "RESPMOD")
            {
                char[] response = new char[OriginalResponse.Length + UploadedBody.Length];
                if (await reader.ReadBlockAsync(response, token) != response.Length ||
                    !response.AsSpan().SequenceEqual(OriginalResponse + UploadedBody))
                    throw new InvalidOperationException("Unexpected encapsulated response and body.");
            }
            string reply = method == "OPTIONS"
                ? "ICAP/1.0 200 OK\r\nMethods: RESPMOD\r\nEncapsulated: null-body=0\r\n\r\n"
                : "ICAP/1.0 204 No Content\r\nEncapsulated: null-body=0\r\n\r\n";
            await wire.WriteAsync(Encoding.ASCII.GetBytes(reply), token);
            await exchange;

            using var unreadInput = new MemoryStream([42]);
            var shortBlock = WithBudget(expected.Length - 1);
            try
            {
                await ExchangeAsync(shortBlock, method, unreadInput, token);
                throw new InvalidOperationException("The client accepted a request above its header budget.");
            }
            catch (ArgumentException)
            {
                if (listener.Pending() || unreadInput.Position != 0)
                    throw new InvalidOperationException("The client performed I/O before rejecting a request.");
            }

            IcapResModClient WithBudget(int bytes) =>
                new(uri, new() { Limits = new() { MaxLineBytes = lineLimit, MaxIcapHeaderBytes = bytes } });
        }
    }

    private static void RequireArgumentError(Action construct)
    {
        try { construct(); }
        catch (ArgumentException error) when (error.ParamName == "endpoint") { return; }
        throw new InvalidOperationException("The client accepted a service identifier above its request budget.");
    }

    private static async Task ExchangeAsync(IcapResModClient client, string method, Stream input, CancellationToken token)
    {
        if (method == "OPTIONS")
        {
            IcapServiceOptions result = await client.GetServiceOptionsAsync(token);
            if (!result.Methods.Contains("RESPMOD", StringComparer.Ordinal))
                throw new InvalidOperationException("The loopback service did not advertise RESPMOD.");
        }
        else
        {
            var request = new IcapResModRequest(new("HTTP/1.1", 200, "OK", IcapHeaders.Empty)) { ContentLength = 1 };
            using var output = new MemoryStream();
            IcapResModResult result = await client.AdaptAsync(request, input, output, token);
            if (result.Outcome != IcapResModOutcome.NoModification)
                throw new InvalidOperationException("The loopback service did not retain the original response.");
        }
    }
}
