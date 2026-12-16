using System.Net;
using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace KeelMatrix.IcapResMod.Tests;

[Collection("Isolated test trust")]
public sealed class TlsTests
{
    [Fact]
    public async Task UntrustedPeerFailsWithoutPlaintextFallback()
    {
        using var authority = CreateAuthority();
        using var certificate = Issue(authority, server: true, IPAddress.Loopback);
        await ExchangeTlsAsync(certificate, null, null, expectedSuccess: false);
    }

    [IsolatedTrustFact]
    public async Task PlatformTrustChecksNameAndDateAndSupportsClientCertificates()
    {
        using var authority = CreateAuthority();
        using var trust = new X509Store(StoreName.Root, StoreLocation.CurrentUser);
        using var publicRoot = X509CertificateLoader.LoadCertificate(authority.Export(X509ContentType.Cert));
        trust.Open(OpenFlags.ReadWrite);
        trust.Add(publicRoot);
        try
        {
            using var server = Issue(authority, server: true, IPAddress.Loopback);
            using var expired = Issue(authority, server: true, IPAddress.Loopback, expired: true);
            using var wrongHost = Issue(authority, server: true, IPAddress.Parse("127.0.0.2"));
            using var client = Issue(authority, server: false, IPAddress.Loopback);
            await ExchangeTlsAsync(server, null, null, expectedSuccess: true);
            await ExchangeTlsAsync(expired, null, null, expectedSuccess: false);
            await ExchangeTlsAsync(wrongHost, null, null, expectedSuccess: false);
            await ExchangeTlsAsync(server, null, publicRoot, expectedSuccess: false);
            await ExchangeTlsAsync(server, client, publicRoot, expectedSuccess: true);
            Assert.True(client.HasPrivateKey);
        }
        finally
        {
            trust.Remove(publicRoot);
        }
    }

    private static async Task ExchangeTlsAsync(X509Certificate2 serverCertificate, X509Certificate2? clientCertificate,
        X509Certificate2? acceptedClientRoot, bool expectedSuccess)
    {
        using var peer = new LoopbackPeer();
        bool missingClient = acceptedClientRoot is not null && clientCertificate is null;
        bool serverRejected = false;
        Task server = peer.ServeAsync(async (transport, token) =>
        {
            using var tls = new SslStream(transport, leaveInnerStreamOpen: true);
            var options = new SslServerAuthenticationOptions
            {
                ServerCertificate = serverCertificate,
                EnabledSslProtocols = SslProtocols.Tls12,
                ClientCertificateRequired = acceptedClientRoot is not null,
            };
            if (acceptedClientRoot is not null)
            {
                options.RemoteCertificateValidationCallback = (_, certificate, _, errors) =>
                    certificate is not null && errors == SslPolicyErrors.None;
                options.CertificateChainPolicy = new X509ChainPolicy
                {
                    TrustMode = X509ChainTrustMode.CustomRootTrust,
                    RevocationMode = X509RevocationMode.NoCheck
                };
                options.CertificateChainPolicy.CustomTrustStore.Add(acceptedClientRoot);
                options.CertificateChainPolicy.ApplicationPolicy.Add(new Oid("1.3.6.1.5.5.7.3.2"));
            }

            try
            {
                await tls.AuthenticateAsServerAsync(options, token);
                await LoopbackPeer.ReadBlockAsync(tls, token);
                await LoopbackPeer.ReadBlockAsync(tls, token);
                await LoopbackPeer.ReadChunkSeriesAsync(tls, token);
                await LoopbackPeer.ReplyAsync(tls, "ICAP/1.0 204 No Content\r\n\r\n", token);
            }
            catch (Exception ex) when (!expectedSuccess && ex is AuthenticationException or IOException)
            {
                serverRejected = ex is AuthenticationException;
            }
        });
        var endpoint = new UriBuilder(peer.Uri) { Scheme = "icaps" }.Uri;
        var client = new IcapResModClient(endpoint, new() { ClientCertificate = clientCertificate });
        using var input = new MemoryStream();
        using var output = new MemoryStream();
        Task<IcapResModResult> result = client.AdaptAsync(IcapResModRequest.ForBinaryContent(0), input, output, peer.Token);
        if (expectedSuccess)
            Assert.Equal(IcapResModOutcome.NoModification, (await result).Outcome);
        else
        {
            var failure = await Assert.ThrowsAsync<IcapExchangeException>(async () => await result);
            Assert.Null(failure.IcapStatusCode);
            if (missingClient)
            {
                // A peer may close at the TLS layer after local authentication has returned.
                Assert.Contains(failure.Kind, new[] { IcapFailureKind.Tls, IcapFailureKind.Transport, IcapFailureKind.Protocol });
            }
            else
            {
                Assert.Equal(IcapFailureKind.Tls, failure.Kind);
                Assert.Equal(IcapExchangeStage.Tls, failure.Stage);
            }
        }
        await server;
        if (missingClient)
            Assert.True(serverRejected);
    }

    private static X509Certificate2 CreateAuthority()
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest($"CN=ICAP loopback {Guid.NewGuid():N}", key,
            HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign, true));
        request.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(request.PublicKey, false));
        return request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-4), DateTimeOffset.UtcNow.AddDays(3));
    }

    private static X509Certificate2 Issue(X509Certificate2 authority, bool server, IPAddress address, bool expired = false)
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest(server ? "CN=loopback service" : "CN=loopback caller", key,
            HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        var purposes = new OidCollection { new Oid(server ? "1.3.6.1.5.5.7.3.1" : "1.3.6.1.5.5.7.3.2") };
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(purposes, false));
        if (server)
        {
            var names = new SubjectAlternativeNameBuilder();
            names.AddIpAddress(address);
            request.CertificateExtensions.Add(names.Build());
        }

        using var signed = request.Create(authority, DateTimeOffset.UtcNow.AddDays(-3),
            DateTimeOffset.UtcNow.AddDays(expired ? -1 : 1), RandomNumberGenerator.GetBytes(16));
        return signed.CopyWithPrivateKey(key);
    }
}

[CollectionDefinition("Isolated test trust", DisableParallelization = true)]
public sealed class IsolatedTrustGroup;

[AttributeUsage(AttributeTargets.Method)]
internal sealed class IsolatedTrustFactAttribute : FactAttribute
{
    public IsolatedTrustFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("KEELMATRIX_TEST_TRUST") != "1")
            Skip = "The trust-store fixture runs on an isolated test host.";
    }
}
