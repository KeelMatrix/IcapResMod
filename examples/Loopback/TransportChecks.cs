using System.Diagnostics;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using KeelMatrix.IcapResMod;

internal static class TransportChecks
{
    private static bool TestTrust => Environment.GetEnvironmentVariable("KEELMATRIX_CONSUMER_TEST_TRUST") == "1";

    internal static async Task RunAsync(CancellationToken token)
    {
        await CheckCancellationAsync(token);
        await CheckIpv6Async(null, token);

        using var authority = TlsCertificates.CreateAuthority();
        using var server = TlsCertificates.Issue(authority, server: true, IPAddress.Loopback);
        await CheckTlsAsync(server, SslProtocols.Tls12, expectedSuccess: false, token);
        if (!TestTrust)
            return;

        using var root = X509CertificateLoader.LoadCertificate(authority.Export(X509ContentType.Cert));
        await WithTemporaryTrustAsync(root, server, () => CheckTrustedAsync(root, authority, server, token), token);

        Console.WriteLine("Checking that the synthetic peer is rejected after removing the test CA.");
        await CheckTlsAsync(server, SslProtocols.Tls12, expectedSuccess: false, token);
    }

    internal static async Task CheckWindowsTls13Async(CancellationToken token)
    {
        if (!OperatingSystem.IsWindows() || !TestTrust)
            throw new InvalidOperationException("The Windows TLS 1.3 check requires a disposable Windows host with trust testing enabled.");

        using var authority = TlsCertificates.CreateAuthority();
        using var server = TlsCertificates.Issue(authority, server: true, IPAddress.Loopback);
        using var root = X509CertificateLoader.LoadCertificate(authority.Export(X509ContentType.Cert));
        await CheckTlsAsync(server, SslProtocols.Tls13, expectedSuccess: false, token);

        // Exercise exceptional cleanup with the same root lifetime as the successful TLS 1.2 case.
        var failure = new InvalidOperationException("Simulated failure after the trusted TLS 1.3 exchange.");
        try
        {
            await WithTemporaryTrustAsync(root, server, async () =>
            {
                await CheckTlsAsync(server, SslProtocols.Tls13, expectedSuccess: true, token);
                throw failure;
            }, token);
            throw new InvalidOperationException("The trust fixture swallowed the test failure.");
        }
        catch (InvalidOperationException ex) when (ReferenceEquals(ex, failure))
        {
            Console.WriteLine("Checking rejection after exceptional cleanup of the Windows test root.");
        }
        await CheckTlsAsync(server, SslProtocols.Tls13, expectedSuccess: false, token);
    }

    private static async Task WithTemporaryTrustAsync(X509Certificate2 root, X509Certificate2 server,
        Func<Task> check, CancellationToken token)
    {
        if (OperatingSystem.IsWindows())
        {
            await WindowsTestTrust.WithRootAsync(root, server, check);
        }
        else if (OperatingSystem.IsMacOS())
        {
            // .NET also builds a basic X.509 chain on macOS. Install the root without a policy filter.
            // Delete the exact certificate by hash to avoid an interactive trust-settings removal.
            const string keychain = "/Library/Keychains/System.keychain";
            const string certificateFile = "loopback-test-ca.cer";
            await File.WriteAllBytesAsync(certificateFile, root.RawData, token);
            Console.WriteLine("Installing the synthetic CA in the macOS system keychain.");
            await RunSecurityAsync("add-trusted-cert", "-d", "-r", "trustRoot", "-k", keychain, certificateFile);
            try { await check(); }
            finally { await RunSecurityAsync("delete-certificate", "-Z", root.GetCertHashString(HashAlgorithmName.SHA256), keychain); }
        }
        else
        {
            using var trust = new X509Store(StoreName.Root, StoreLocation.CurrentUser);
            trust.Open(OpenFlags.ReadWrite);
            Console.WriteLine("Installing the synthetic CA in the CurrentUser root store.");
            trust.Add(root);
            try { await check(); }
            finally { trust.Remove(root); }
        }
    }

    private static async Task CheckCancellationAsync(CancellationToken token)
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var endpoint = new Uri($"icap://{listener.LocalEndpoint}/adapt");
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
        var query = new IcapResModClient(endpoint).GetServiceOptionsAsync(cancellation.Token);
        using var peer = await listener.AcceptTcpClientAsync(token);
        await cancellation.CancelAsync();
        try
        {
            await query;
            throw new InvalidOperationException("Expected cancellation while waiting for OPTIONS.");
        }
        catch (IcapExchangeCanceledException ex) when (ex.CancellationToken == cancellation.Token)
        {
            Console.WriteLine("Canceled OPTIONS with the original caller token.");
        }
    }

    private static async Task CheckTrustedAsync(X509Certificate2 root, X509Certificate2 authority,
        X509Certificate2 server, CancellationToken token)
    {
        await CheckTlsAsync(server, SslProtocols.Tls12, expectedSuccess: true, token);
        using var ipv6 = TlsCertificates.Issue(authority, server: true, IPAddress.IPv6Loopback);
        await CheckIpv6Async(ipv6, token);
        if (OperatingSystem.IsWindows())
        {
            // The trusted ::1 identity must fail on the IPv4 listener. A matching IP alone is insufficient too.
            await CheckTlsAsync(ipv6, SslProtocols.Tls12, expectedSuccess: false, token,
                expectedCertificateError: nameof(SslPolicyErrors.RemoteCertificateNameMismatch));
            using var unrelated = TlsCertificates.CreateAuthority();
            using var otherServer = TlsCertificates.Issue(unrelated, server: true, IPAddress.Loopback);
            Console.WriteLine("Checking rejection of an IPv4 peer issued by an unrelated CA.");
            await CheckTlsAsync(otherServer, SslProtocols.Tls12, expectedSuccess: false, token);
        }
        await CheckIssuerAvailabilityAsync(authority, token);

        // macOS uses the default platform TLS provider. TLS 1.3 on .NET 10 is client-only
        // and requires host opt-in, so the managed loopback server cannot qualify it there.
        if (OperatingSystem.IsLinux())
        {
            await CheckTlsAsync(server, SslProtocols.Tls13, expectedSuccess: true, token);
            using var expired = TlsCertificates.Issue(authority, server: true, IPAddress.Loopback, expired: true);
            using var wrongHost = TlsCertificates.Issue(authority, server: true, IPAddress.Parse("127.0.0.2"));
            using var client = TlsCertificates.Issue(authority, server: false, IPAddress.Loopback);
            await CheckTlsAsync(expired, SslProtocols.Tls12, expectedSuccess: false, token,
                expectedCertificateError: nameof(X509ChainStatusFlags.NotTimeValid));
            await CheckTlsAsync(wrongHost, SslProtocols.Tls12, expectedSuccess: false, token,
                expectedCertificateError: nameof(SslPolicyErrors.RemoteCertificateNameMismatch));
            await CheckTlsAsync(server, SslProtocols.Tls12, expectedSuccess: false, token, clientRoot: root);
            await CheckTlsAsync(server, SslProtocols.Tls12, expectedSuccess: true, token, clientRoot: root, client: client);
        }
    }

    private static async Task CheckIpv6Async(X509Certificate2? certificate, CancellationToken token)
    {
        using var listener = new TcpListener(IPAddress.IPv6Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        const string service = "/one/%2e%2e/adapt%2Fpath?q=%25";
        string scheme = certificate is null ? "icap" : "icaps";
        string authority = FormattableString.Invariant($"[::1]:{port}");
        var client = new IcapResModClient(new Uri(FormattableString.Invariant(
            $"{scheme}://[0000:0000:0000:0000:0000:0000:0000:0001]:{port}{service}")));

        var options = client.GetServiceOptionsAsync(token);
        await Task.WhenAll(options, ServeAsync("OPTIONS", 1,
            "ICAP/1.0 200 OK\r\nMethods: RESPMOD\r\nEncapsulated: null-body=0\r\n\r\n"));
        using var output = new MemoryStream();
        var adapt = client.AdaptAsync(new(new("HTTP/1.1", 204, "No Content", IcapHeaders.Empty)),
            Stream.Null, output, token);
        await Task.WhenAll(adapt, ServeAsync("RESPMOD", 2,
            "ICAP/1.0 204 No Content\r\nEncapsulated: null-body=0\r\n\r\n"));
        if (!(await options).Methods.Contains("RESPMOD") || (await adapt).Outcome != IcapResModOutcome.NoModification)
            throw new InvalidOperationException("Unexpected IPv6 loopback result.");
        Console.WriteLine($"Checked {scheme} OPTIONS and RESPMOD with compressed IPv6 wire authority and escaped path and query.");

        async Task ServeAsync(string method, int blocks, string reply)
        {
            using var peer = await listener.AcceptTcpClientAsync(token);
            using var network = peer.GetStream();
            using var tls = certificate is null ? null : new SslStream(network, leaveInnerStreamOpen: true);
            if (tls is not null)
                await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
                {
                    ServerCertificate = certificate,
                    EnabledSslProtocols = SslProtocols.Tls12
                }, token);
            Stream wire = tls ?? (Stream)network;
            using var reader = new StreamReader(wire, leaveOpen: true);
            if (await reader.ReadLineAsync(token) != $"{method} {scheme}://{authority}{service} ICAP/1.0" ||
                await reader.ReadLineAsync(token) != $"Host: {authority}")
                throw new IOException("Unexpected IPv6 wire authority or service identifier.");
            for (int i = 0; i < blocks; i++)
            {
                string? line;
                do { line = await reader.ReadLineAsync(token); } while (line is { Length: > 0 });
                if (line is null)
                    throw new EndOfStreamException("Incomplete ICAP request.");
            }
            await wire.WriteAsync(Encoding.ASCII.GetBytes(reply), token);
        }
    }

    private static async Task CheckIssuerAvailabilityAsync(X509Certificate2 authority, CancellationToken token)
    {
        using var issuerService = new TcpListener(IPAddress.Loopback, 0);
        issuerService.Start();
        // An issuer service that never replies would stall a chain builder that tries to fetch.
        // Advertise only an issuer URL so Schannel server-side OCSP does not contact this listener.
        string issuerUrl = $"http://{issuerService.LocalEndpoint}/issuer.cer";
        using var intermediate = TlsCertificates.IssueIntermediate(authority);
        using var leaf = TlsCertificates.Issue(intermediate, server: true, IPAddress.Loopback, issuerUrl: issuerUrl);
        using var publicIntermediate = X509CertificateLoader.LoadCertificate(intermediate.RawData);
        var leafOnly = SslStreamCertificateContext.Create(leaf, additionalCertificates: null, offline: true);
        if (leafOnly.IntermediateCertificates.Count != 0)
            throw new InvalidOperationException("The fresh TLS fixture already has its issuer.");

        await CheckTlsAsync(leaf, SslProtocols.Tls12, expectedSuccess: false, token, serverContext: leafOnly);
        CheckNoIssuerConnection("missing intermediate");

        if (OperatingSystem.IsWindows() || OperatingSystem.IsLinux())
        {
            using var store = new X509Store(StoreName.CertificateAuthority, StoreLocation.CurrentUser);
            store.Open(OpenFlags.ReadWrite);
            try
            {
                store.Add(publicIntermediate);
                if (OperatingSystem.IsWindows())
                    WindowsTestTrust.Refresh();
                using var chain = new X509Chain();
                chain.ChainPolicy.DisableCertificateDownloads = true;
                chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
                if (!chain.Build(leaf) || chain.ChainElements.Count != 3 ||
                    !chain.ChainElements[1].Certificate.RawDataMemory.Span.SequenceEqual(publicIntermediate.RawDataMemory.Span) ||
                    !chain.ChainElements[2].Certificate.RawDataMemory.Span.SequenceEqual(authority.RawDataMemory.Span))
                    throw new InvalidOperationException($"The TLS fixture could not use the issuer in {store.Location}/{store.Name}. " +
                        $"Chain elements: {chain.ChainElements.Count}. Status: {string.Join(", ", chain.ChainStatus.Select(status => status.Status))}.");
                await CheckTlsAsync(leaf, SslProtocols.Tls12, expectedSuccess: true, token, serverContext: leafOnly);
                CheckNoIssuerConnection("local intermediate");
                Console.WriteLine($"Checked TLS with an intermediate in {store.Location}/{store.Name}.");
            }
            finally
            {
                store.Remove(publicIntermediate);
                if (OperatingSystem.IsWindows())
                    WindowsTestTrust.Refresh();
            }
        }

        using var suppliedIntermediate = TlsCertificates.IssueIntermediate(authority);
        using var suppliedLeaf = TlsCertificates.Issue(suppliedIntermediate, server: true, IPAddress.Loopback, issuerUrl: issuerUrl);
        using var publicSuppliedIntermediate = X509CertificateLoader.LoadCertificate(suppliedIntermediate.RawData);
        try
        {
            var complete = SslStreamCertificateContext.Create(suppliedLeaf, [publicSuppliedIntermediate], offline: true);
            // The Windows context can contain the root alongside the intermediate.
            if (!complete.IntermediateCertificates.Any(certificate =>
                    certificate.RawDataMemory.Span.SequenceEqual(publicSuppliedIntermediate.RawDataMemory.Span)))
                throw new InvalidOperationException("The complete TLS fixture lacks the configured intermediate.");
            await CheckTlsAsync(suppliedLeaf, SslProtocols.Tls12, expectedSuccess: true, token, serverContext: complete);
            CheckNoIssuerConnection("server-supplied intermediate");
        }
        finally
        {
            if (OperatingSystem.IsWindows())
                WindowsTestTrust.RemoveCachedIssuer(publicSuppliedIntermediate);
        }
        Console.WriteLine("Checked TLS issuer availability with a fresh missing chain and a complete chain, without issuer connections.");

        void CheckNoIssuerConnection(string issuerCase)
        {
            if (issuerService.Pending())
                throw new InvalidOperationException($"TLS opened an unexpected issuer connection in the {issuerCase} case.");
        }
    }

    private static async Task CheckTlsAsync(X509Certificate2 certificate, SslProtocols protocol,
        bool expectedSuccess, CancellationToken token, X509Certificate2? clientRoot = null,
        X509Certificate2? client = null, string? expectedCertificateError = null,
        SslStreamCertificateContext? serverContext = null)
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var endpoint = new Uri($"icaps://{listener.LocalEndpoint}/adapt");
        var consumer = new IcapResModClient(endpoint, new() { ClientCertificate = client });
        var options = new SslServerAuthenticationOptions
        {
            ServerCertificate = serverContext is null ? certificate : null,
            ServerCertificateContext = serverContext,
            EnabledSslProtocols = protocol,
            AllowTlsResume = false,
            ClientCertificateRequired = clientRoot is not null
        };
        if (clientRoot is not null)
        {
            options.CertificateChainPolicy = new X509ChainPolicy
            {
                TrustMode = X509ChainTrustMode.CustomRootTrust,
                DisableCertificateDownloads = true,
                RevocationMode = X509RevocationMode.NoCheck
            };
            options.CertificateChainPolicy.CustomTrustStore.Add(clientRoot);
            options.CertificateChainPolicy.ApplicationPolicy.Add(new Oid("1.3.6.1.5.5.7.3.2"));
        }

        bool missingClient = clientRoot is not null && client is null;
        Task query = CheckClientAsync();
        Task<bool> peer = ServeOptionsAsync();
        try { await Task.WhenAll(query, peer); }
        catch
        {
            if (query.Exception is { } clientFailure)
                Console.Error.WriteLine($"ICAPS {protocol} client failure: {clientFailure.InnerException}");
            if (peer.Exception is { } serverFailure)
                Console.Error.WriteLine($"ICAPS {protocol} server failure: {serverFailure.InnerException}");
            throw;
        }
        if (await peer != expectedSuccess)
            throw new InvalidOperationException("Unexpected ICAPS server result.");

        Console.WriteLine($"ICAPS {protocol}: {(expectedSuccess ? "accepted" : "rejected")} synthetic peer" +
            (clientRoot is null ? "." : " with client authentication required."));

        async Task CheckClientAsync()
        {
            try
            {
                var result = await consumer.GetServiceOptionsAsync(token);
                if (!expectedSuccess || !result.Methods.Contains("RESPMOD"))
                    throw new InvalidOperationException("Unexpected ICAPS OPTIONS result.");
            }
            catch (IcapExchangeException ex) when (!expectedSuccess && ex.IcapStatusCode is null)
            {
                // A server can reject a missing client certificate after the client's handshake returns.
                if (missingClient && ex.Kind is IcapFailureKind.Tls or IcapFailureKind.Transport or IcapFailureKind.Protocol)
                    return;

                if (ex.Kind == IcapFailureKind.Tls && ex.Stage == IcapExchangeStage.Tls &&
                    ex.GetBaseException() is AuthenticationException certificateFailure)
                {
                    // SslStream reports the certificate status using enum names in its exception.
                    string reason = certificateFailure.Message;
                    bool rejectedForExpectedReason = expectedCertificateError is not null
                        ? reason.Contains(expectedCertificateError, StringComparison.Ordinal)
                        : reason.Contains(nameof(X509ChainStatusFlags.UntrustedRoot), StringComparison.Ordinal) ||
                          reason.Contains(nameof(X509ChainStatusFlags.PartialChain), StringComparison.Ordinal);
                    if (rejectedForExpectedReason)
                    {
                        Console.WriteLine($"ICAPS {protocol} client certificate validation: {reason}");
                        return;
                    }
                }
                throw;
            }
        }

        async Task<bool> ServeOptionsAsync()
        {
            using var connection = await listener.AcceptTcpClientAsync(token);
            await using var tls = new SslStream(connection.GetStream());
            try
            {
                await tls.AuthenticateAsServerAsync(options, token);
                if (missingClient)
                    throw new InvalidOperationException("The server accepted a client without its required certificate.");
                if (tls.SslProtocol != protocol)
                    throw new InvalidOperationException("Unexpected negotiated TLS protocol.");

                byte[] octet = new byte[1];
                int matched = 0;
                int remaining = 1024;
                while (remaining-- > 0 && await tls.ReadAsync(octet, token) != 0)
                {
                    matched = octet[0] == "\r\n\r\n"u8[matched] ? matched + 1 : octet[0] == '\r' ? 1 : 0;
                    if (matched == 4)
                    {
                        await tls.WriteAsync("ICAP/1.0 200 OK\r\nMethods: RESPMOD\r\nEncapsulated: null-body=0\r\n\r\n"u8.ToArray(), token);
                        return true;
                    }
                }
                if (expectedSuccess)
                    throw new IOException("The client did not complete its ICAPS request.");
                return false;
            }
            catch (Exception ex) when (!expectedSuccess && ex is AuthenticationException or IOException)
            {
                Console.WriteLine($"ICAPS {protocol} server ended the rejected exchange: {ex.Message}");
                return false;
            }
        }
    }

    private static async Task RunSecurityAsync(params string[] arguments)
    {
        var startInfo = new ProcessStartInfo("/usr/bin/sudo");
        startInfo.ArgumentList.Add("-n");
        startInfo.ArgumentList.Add("/usr/bin/security");
        foreach (string argument in arguments)
            startInfo.ArgumentList.Add(argument);
        using var process = Process.Start(startInfo) ?? throw new InvalidOperationException("Could not start security.");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        try { await process.WaitForExitAsync(timeout.Token); }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync();
            throw new TimeoutException($"The macOS {arguments[0]} command timed out.");
        }
        if (process.ExitCode != 0)
            throw new InvalidOperationException($"The macOS {arguments[0]} command exited with {process.ExitCode}.");
    }
}
