using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using KeelMatrix.IcapResMod;

internal static class TransportChecks
{
    internal static async Task RunAsync(CancellationToken token)
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var endpoint = new Uri($"icap://{listener.LocalEndpoint}/adapt");
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
        var query = new IcapResModClient(endpoint).GetServiceOptionsAsync(cancellation.Token);
        using (var peer = await listener.AcceptTcpClientAsync(token))
        {
            cancellation.Cancel();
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

        using RSA key = RSA.Create(2048);
        var request = new CertificateRequest("CN=ICAP loopback", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var names = new SubjectAlternativeNameBuilder();
        names.AddIpAddress(IPAddress.Loopback);
        request.CertificateExtensions.Add(names.Build());
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        endpoint = new UriBuilder(endpoint) { Scheme = "icaps" }.Uri;
        Task<IcapServiceOptions> tlsQuery = new IcapResModClient(endpoint).GetServiceOptionsAsync(token);
        using var tlsPeer = await listener.AcceptTcpClientAsync(token);
        await using var tls = new SslStream(tlsPeer.GetStream());
        var options = new SslServerAuthenticationOptions { ServerCertificate = certificate, EnabledSslProtocols = SslProtocols.Tls12 };
        Task handshake = CompleteServerHandshakeAsync(tls, options, token);
        try
        {
            await tlsQuery;
            throw new InvalidOperationException("Expected rejection of the untrusted loopback certificate.");
        }
        catch (IcapExchangeException ex) when (ex.Kind == IcapFailureKind.Tls)
        {
            Console.WriteLine("ICAPS rejected the untrusted loopback certificate.");
        }
        finally
        {
            await handshake;
        }
    }
    private static async Task CompleteServerHandshakeAsync(SslStream tls, SslServerAuthenticationOptions options,
        CancellationToken token)
    {
        try
        {
            await tls.AuthenticateAsServerAsync(options, token);
        }
        catch (Exception ex) when (ex is AuthenticationException or IOException)
        {
            await tls.DisposeAsync();
        }
    }
}
