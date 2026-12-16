using System.Diagnostics;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using KeelMatrix.IcapResMod;

internal static class TransportChecks
{
    private static ReadOnlySpan<byte> OptionsResponse => "ICAP/1.0 200 OK\r\nMethods: RESPMOD\r\n\r\n"u8;

    internal static async Task RunAsync(CancellationToken token)
    {
        await CheckCancellationAsync(token);

        bool checkTrusted = Environment.GetEnvironmentVariable("KEELMATRIX_CONSUMER_TEST_TRUST") == "1";
        using var authority = TlsCertificates.CreateAuthority();
        using var server = TlsCertificates.Issue(authority, server: true, IPAddress.Loopback,
            exportable: checkTrusted && OperatingSystem.IsWindows());
        await CheckTlsAsync(server, SslProtocols.Tls12, expectedSuccess: false, token);
        if (!checkTrusted)
            return;

        using var root = X509CertificateLoader.LoadCertificate(authority.Export(X509ContentType.Cert));
        if (OperatingSystem.IsWindows())
        {
            await CheckWindowsTlsAsync(root, server, token);
            return;
        }

        if (OperatingSystem.IsMacOS())
        {
            // .NET also builds a basic X.509 chain on macOS. Install the root without a policy filter.
            // Delete the exact certificate by hash to avoid an interactive trust-settings removal.
            const string keychain = "/Library/Keychains/System.keychain";
            const string certificateFile = "loopback-test-ca.cer";
            await File.WriteAllBytesAsync(certificateFile, root.RawData, token);
            Console.WriteLine("Installing the synthetic CA in the macOS system keychain.");
            await RunSecurityAsync("add-trusted-cert", "-d", "-r", "trustRoot", "-k", keychain, certificateFile);
            try { await CheckTrustedAsync(root, authority, server, token); }
            finally { await RunSecurityAsync("delete-certificate", "-Z", root.GetCertHashString(HashAlgorithmName.SHA256), keychain); }
        }
        else
        {
            using var trust = new X509Store(StoreName.Root, StoreLocation.CurrentUser);
            trust.Open(OpenFlags.ReadWrite);
            Console.WriteLine("Installing the synthetic CA in the CurrentUser root store.");
            trust.Add(root);
            try { await CheckTrustedAsync(root, authority, server, token); }
            finally { trust.Remove(root); }
        }

        Console.WriteLine("Checking that the synthetic peer is rejected after removing the test CA.");
        await CheckTlsAsync(server, SslProtocols.Tls12, expectedSuccess: false, token);
    }

    private static async Task CheckWindowsTlsAsync(X509Certificate2 root, X509Certificate2 server,
        CancellationToken token)
    {
        Console.WriteLine($"[Windows TLS] {RuntimeInformation.OSDescription}, {RuntimeInformation.ProcessArchitecture}, " +
            $"{RuntimeInformation.FrameworkDescription}, image {Environment.GetEnvironmentVariable("ImageOS")} " +
            $"{Environment.GetEnvironmentVariable("ImageVersion")}, checkout {Environment.GetEnvironmentVariable("GITHUB_SHA")}.");

        // The per-user store can open a confirmation dialog. This check runs on a disposable administrator's host.
        using var trust = new X509Store(StoreName.Root, StoreLocation.LocalMachine);
        trust.Open(OpenFlags.ReadWrite);
        // Each trial imports the same synthetic leaf and key from its private stdin pipe.
        byte[] pfx = server.Export(X509ContentType.Pkcs12, string.Empty);
        try
        {
            var failures = new List<Exception>();
            Console.WriteLine("Installing the synthetic CA in the LocalMachine root store.");
            trust.Add(root);
            try
            {
                foreach (bool allowResume in new[] { false, true })
                {
                    foreach (string history in new[] { "direct", "after-tls12" })
                    {
                        await ProbeAsync("package", history, allowResume);
                        await ProbeAsync("sslstream", history, allowResume);
                    }
                }
            }
            finally { trust.Remove(root); }

            await ProbeAsync("package", "after-removal", allowResume: false);
            if (failures.Count > 0)
                throw new AggregateException("Windows TLS checks failed.", failures);

            async Task ProbeAsync(string client, string history, bool allowResume)
            {
                token.ThrowIfCancellationRequested();
                string description = $"{client}, {history}, AllowTlsResume={allowResume}";
                var elapsed = Stopwatch.StartNew();
                Console.WriteLine($"[Windows TLS] Starting {description}.");
                try
                {
                    await RunTrialProcessAsync(pfx, client, history, allowResume, token);
                    Console.WriteLine($"[Windows TLS] Passed {description} ({elapsed.Elapsed.TotalSeconds:F2}s).");
                }
                catch (Exception ex) when (!token.IsCancellationRequested)
                {
                    Console.Error.WriteLine($"[Windows TLS] Failed {description} ({elapsed.Elapsed.TotalSeconds:F2}s): {ex.Message}");
                    failures.Add(new InvalidOperationException(description, ex));
                }
            }
        }
        finally { CryptographicOperations.ZeroMemory(pfx); }
    }

    private static async Task RunTrialProcessAsync(byte[] pfx, string client, string history, bool allowResume,
        CancellationToken token)
    {
        string executable = Environment.ProcessPath ?? throw new InvalidOperationException("The process path is unavailable.");
        var startInfo = new ProcessStartInfo(executable) { RedirectStandardInput = true };
        if (string.Equals(Path.GetFileNameWithoutExtension(executable), "dotnet", StringComparison.OrdinalIgnoreCase))
            startInfo.ArgumentList.Add(typeof(TransportChecks).Assembly.Location);
        startInfo.ArgumentList.Add("--windows-tls-trial");
        startInfo.ArgumentList.Add(client);
        startInfo.ArgumentList.Add(history);
        startInfo.ArgumentList.Add(allowResume.ToString());

        using var process = Process.Start(startInfo) ?? throw new InvalidOperationException("Could not start the TLS trial.");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(18));
        try
        {
            using (var input = process.StandardInput.BaseStream)
                await input.WriteAsync(pfx, timeout.Token);
            await process.WaitForExitAsync(timeout.Token);
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill();
                await process.WaitForExitAsync(CancellationToken.None);
            }
        }
        if (process.ExitCode != 0)
            throw new InvalidOperationException($"TLS trial exited with code {process.ExitCode}.");
    }

    internal static async Task RunWindowsTrialAsync(string client, string history, bool allowResume)
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("The session reuse comparison requires Windows.");

        Console.WriteLine($"[Windows TLS] Trial process {Environment.ProcessId}, {RuntimeInformation.FrameworkDescription}.");
        using var pfx = new MemoryStream();
        using var startup = new CancellationTokenSource(TimeSpan.FromSeconds(4));
        using (var input = Console.OpenStandardInput())
            await input.CopyToAsync(pfx, startup.Token);
        X509Certificate2 certificate;
        try
        {
            certificate = X509CertificateLoader.LoadPkcs12(pfx.GetBuffer().AsSpan(0, (int)pfx.Length),
                string.Empty, X509KeyStorageFlags.UserKeySet);
        }
        finally { CryptographicOperations.ZeroMemory(pfx.GetBuffer()); }
        using var server = certificate;

        bool useSslStream = client == "sslstream";
        if (history == "after-tls12")
            await CheckProtocolAsync(SslProtocols.Tls12, expectedSuccess: true, resume: false);

        if (history == "after-removal")
            await CheckProtocolAsync(SslProtocols.Tls12, expectedSuccess: false, resume: false);
        else
            await CheckProtocolAsync(SslProtocols.Tls13, expectedSuccess: true, resume: allowResume);

        async Task CheckProtocolAsync(SslProtocols protocol, bool expectedSuccess, bool resume)
        {
            Console.WriteLine($"[Windows TLS] Starting {protocol}, AllowTlsResume={resume}.");
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(4));
            await CheckTlsAsync(server, protocol, expectedSuccess, timeout.Token,
                allowTlsResume: resume, useSslStreamClient: useSslStream);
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

        // macOS uses the default platform TLS provider. TLS 1.3 on .NET 10 is client-only
        // and requires host opt-in, so the managed loopback server cannot qualify it there.
        if (OperatingSystem.IsLinux())
            await CheckTlsAsync(server, SslProtocols.Tls13, expectedSuccess: true, token);

        if (OperatingSystem.IsLinux())
        {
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

    private static async Task CheckTlsAsync(X509Certificate2 certificate, SslProtocols protocol,
        bool expectedSuccess, CancellationToken token, X509Certificate2? clientRoot = null,
        X509Certificate2? client = null, string? expectedCertificateError = null, bool allowTlsResume = false,
        bool useSslStreamClient = false)
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var endpoint = new Uri($"icaps://{listener.LocalEndpoint}/adapt");
        var options = new SslServerAuthenticationOptions
        {
            ServerCertificate = certificate,
            EnabledSslProtocols = protocol,
            AllowTlsResume = allowTlsResume,
            ClientCertificateRequired = clientRoot is not null
        };
        if (clientRoot is not null)
        {
            options.CertificateChainPolicy = new X509ChainPolicy
            {
                TrustMode = X509ChainTrustMode.CustomRootTrust,
                RevocationMode = X509RevocationMode.NoCheck
            };
            options.CertificateChainPolicy.CustomTrustStore.Add(clientRoot);
            options.CertificateChainPolicy.ApplicationPolicy.Add(new Oid("1.3.6.1.5.5.7.3.2"));
        }

        bool missingClient = clientRoot is not null && client is null;
        Task query = useSslStreamClient ? CheckSslStreamClientAsync() : CheckClientAsync();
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

        async Task CheckSslStreamClientAsync()
        {
            using var connection = new TcpClient();
            await connection.ConnectAsync(endpoint.Host, endpoint.Port, token);
            await using var tls = new SslStream(connection.GetStream());
            await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
            {
                TargetHost = endpoint.Host,
                EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13
            }, token);
            if (tls.SslProtocol != protocol)
                throw new InvalidOperationException("Unexpected TLS protocol on the SslStream client.");

            await tls.WriteAsync("OPTIONS * ICAP/1.0\r\n\r\n"u8.ToArray(), token);
            byte[] reply = new byte[OptionsResponse.Length];
            await tls.ReadExactlyAsync(reply, token);
            if (!reply.AsSpan().SequenceEqual(OptionsResponse))
                throw new InvalidOperationException("Unexpected OPTIONS response on the SslStream client.");
        }

        async Task CheckClientAsync()
        {
            var consumer = new IcapResModClient(endpoint, new() { ClientCertificate = client });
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
                        await tls.WriteAsync(OptionsResponse.ToArray(), token);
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
