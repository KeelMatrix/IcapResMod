using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;

namespace KeelMatrix.IcapResMod;

/// <summary>A reusable client for a trusted ICAP RESPMOD service. Each operation owns a fresh connection.</summary>
public sealed partial class IcapResModClient
{
    private readonly Endpoint endpoint;
    private readonly IcapResModClientOptions options;
    private readonly Action completed;
    private readonly Func<TcpClient> createTcpClient;

    /// <summary>Validates the endpoint and options without connecting.</summary>
    public IcapResModClient(Uri endpoint, IcapResModClientOptions? options = null)
        : this(endpoint, options, AdaptationTelemetry.Completed)
    {
    }

    internal IcapResModClient(Uri endpoint, IcapResModClientOptions? options, Action completed,
        Func<TcpClient>? createTcpClient = null)
    {
        this.completed = completed;
        this.createTcpClient = createTcpClient ?? (static () => new TcpClient());
        this.options = options ?? new IcapResModClientOptions();
        this.options.Validate();
        this.endpoint = new Endpoint(endpoint, this.options.Limits);
        if (this.options.ClientCertificate is not null && !this.endpoint.UseTls)
            throw new ArgumentException("A client certificate requires an ICAPS endpoint.", nameof(options));
    }

    /// <summary>Performs an explicit OPTIONS exchange without caching or applying its results.</summary>
    public Task<IcapServiceOptions> GetServiceOptionsAsync(CancellationToken cancellationToken = default)
    {
        byte[] request = RequestFraming.Options(endpoint, options.Limits);
        return RunAsync(async (stream, reader, framing, progress, token) =>
        {
            progress.Stage = IcapExchangeStage.SendHeaders;
            await WriteAsync(stream, request, progress.Stage, token).ConfigureAwait(false);
            progress.Stage = IcapExchangeStage.ReadHeaders;
            ResponseHead head = await framing.ReadHeadAsync(token).ConfigureAwait(false);
            framing.RequireSupportedStatus(head, allow204: false);

            string[] methods = framing.Tokens(head.Fields, "Methods", required: true);
            bool allow = framing.Tokens(head.Fields, "Allow", required: false).Contains("204", StringComparer.Ordinal);
            string? tag = framing.Single(head.Fields, "ISTag");
            string? preview = framing.Single(head.Fields, "Preview");
            int? previewSize = null;
            if (preview is not null)
            {
                if (!WireSyntax.TryDecimal(preview, out long size) || size > int.MaxValue)
                    throw reader.Fail();
                previewSize = (int)size;
            }

            if (framing.ReadOptionsLayout(head.Encapsulated))
            {
                progress.Stage = IcapExchangeStage.ReadBody;
                await framing.ReadChunksAsync(null, 64 * 1024, token).ConfigureAwait(false);
            }

            return new IcapServiceOptions(methods, previewSize, allow, tag, head.Fields);
        }, cancellationToken);
    }

    private async Task<T> RunAsync<T>(
        Func<Stream, WireReader, ResponseFraming, Progress, CancellationToken, Task<T>> exchange,
        CancellationToken callerToken)
    {
        var progress = new Progress();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(callerToken);
        deadline.CancelAfter(options.OperationTimeout);
        try
        {
            deadline.Token.ThrowIfCancellationRequested();
            using var tcp = createTcpClient();
            tcp.Client.NoDelay = true;
            using var abort = deadline.Token.Register(static state => ((TcpClient)state!).Dispose(), tcp);
            using Stream stream = await ConnectAsync(tcp, progress, deadline.Token).ConfigureAwait(false);
            var reader = new WireReader(stream, options.Limits);
            var framing = new ResponseFraming(reader, options.Limits, progress);
            T result = await exchange(stream, reader, framing, progress, deadline.Token).ConfigureAwait(false);
            deadline.Token.ThrowIfCancellationRequested();
            return result;
        }
        catch (Exception ex) when (ex is ExchangeFault or OperationCanceledException or SocketException or ObjectDisposedException)
        {
            var fault = ex as ExchangeFault;
            IcapExchangeStage stage = fault?.Stage ?? progress.Stage;
            if (callerToken.IsCancellationRequested)
                throw new IcapExchangeCanceledException(stage, progress, callerToken);
            if (deadline.IsCancellationRequested)
                throw new IcapExchangeException(IcapFailureKind.Timeout, stage, progress, null);
            throw new IcapExchangeException(fault?.Kind ?? IcapFailureKind.Transport, stage, progress,
                fault?.InnerException ?? (fault is null ? ex : null));
        }
    }

    private async ValueTask<Stream> ConnectAsync(TcpClient tcp, Progress progress, CancellationToken token)
    {
        using var connect = CancellationTokenSource.CreateLinkedTokenSource(token);
        connect.CancelAfter(options.ConnectTimeout);
        using var abort = connect.Token.Register(static state => ((TcpClient)state!).Dispose(), tcp);

        try
        {
            connect.Token.ThrowIfCancellationRequested();
            await tcp.ConnectAsync(endpoint.Host, endpoint.Port, connect.Token).ConfigureAwait(false);
            NetworkStream network = tcp.GetStream();
            if (!endpoint.UseTls)
                return network;

            progress.Stage = IcapExchangeStage.Tls;
            var tls = new SslStream(network, leaveInnerStreamOpen: false);
            try
            {
                var authentication = new SslClientAuthenticationOptions
                {
                    TargetHost = endpoint.Host,
                    EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                    ClientCertificates = options.ClientCertificate is { } certificate
                        ? new X509CertificateCollection { certificate }
                        : null
                };
                await tls.AuthenticateAsClientAsync(authentication, connect.Token).ConfigureAwait(false);
                return tls;
            }
            catch
            {
                tls.Dispose();
                throw;
            }
        }
        catch (Exception ex) when (ex is SocketException or IOException or ObjectDisposedException
                                  or AuthenticationException or OperationCanceledException)
        {
            var kind = connect.IsCancellationRequested ? IcapFailureKind.Timeout :
                progress.Stage == IcapExchangeStage.Tls ? IcapFailureKind.Tls : IcapFailureKind.Transport;
            throw new ExchangeFault(kind, progress.Stage, ex);
        }
    }

    private static async ValueTask WriteAsync(Stream stream, ReadOnlyMemory<byte> data, IcapExchangeStage stage,
        CancellationToken token)
    {
        try
        {
            await stream.WriteAsync(data, token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            throw new ExchangeFault(IcapFailureKind.Transport, stage, ex);
        }
    }
}
