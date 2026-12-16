using System.Net;
using System.Net.Sockets;
using System.Text;

namespace KeelMatrix.IcapResMod.Tests;

public sealed class OptionsTests
{
    [Fact]
    public async Task ExplicitOptionsReturnsCapabilities()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var endpoint = new Uri($"icap://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/adapt?q=a%2Fb");
        var result = new IcapResModClient(endpoint).GetServiceOptionsAsync(timeout.Token);
        using var peer = await listener.AcceptTcpClientAsync(timeout.Token);
        using var reader = new StreamReader(peer.GetStream(), leaveOpen: true);
        Assert.Equal($"OPTIONS {endpoint.AbsoluteUri} ICAP/1.0", await reader.ReadLineAsync(timeout.Token));
        while (await reader.ReadLineAsync(timeout.Token) is { Length: > 0 }) { }
        await peer.GetStream().WriteAsync(Encoding.ASCII.GetBytes(
            "ICAP/1.0 200 OK\r\nMethods: RESPMOD\r\nPreview: 64\r\nAllow: 204\r\nISTag: \"v1\"\r\nEncapsulated: null-body=0\r\n\r\n"), timeout.Token);
        var options = await result;
        Assert.Equal(["RESPMOD"], options.Methods);
        Assert.Equal(64, options.Preview);
        Assert.True(options.AllowsNoModification);
        Assert.Equal("\"v1\"", options.ISTag);
    }

    [Theory]
    [InlineData("Encapsulated: null-body=0\r\n", "")]
    [InlineData("Encapsulated: opt-body=0\r\n", "0\r\n\r\n")]
    [InlineData("encapsulated: OPT-BODY=0\r\nopt-body-type: Sample-1.0\r\n", "2\r\nab\r\n1\r\nc\r\n0\r\nX-End: yes\r\n\r\n")]
    public async Task OptionsReturnsCapabilitiesAfterCompleteFraming(string fields, string body)
    {
        using var peer = new LoopbackPeer();
        Task server = ReplyToOptionsAsync(peer, fields, body);
        var result = await new IcapResModClient(peer.Uri).GetServiceOptionsAsync(peer.Token);
        Assert.Equal(["RESPMOD"], result.Methods);
        await server;
    }

    [Theory]
    [InlineData("", "", IcapExchangeStage.ReadHeaders)]
    [InlineData("Opt-Body-Type: Sample\r\n", "", IcapExchangeStage.ReadHeaders)]
    [InlineData("Encapsulated: null-body=0\r\nOpt-Body-Type: Sample\r\n", "", IcapExchangeStage.ReadHeaders)]
    [InlineData("Encapsulated: null-body=0\r\nencapsulated: null-body=0\r\n", "", IcapExchangeStage.ReadHeaders)]
    [InlineData("Encapsulated: null-body=0, opt-body=0\r\n", "", IcapExchangeStage.ReadHeaders)]
    [InlineData("Encapsulated: opt-body=0\r\nEncapsulated: null-body=0\r\n", "", IcapExchangeStage.ReadHeaders)]
    [InlineData("Encapsulated: opt-body=0\r\nOpt-Body-Type: A\r\nopt-body-type: B\r\n", "", IcapExchangeStage.ReadHeaders)]
    [InlineData("Encapsulated: opt-body=0\r\nOpt-Body-Type: A, B\r\n", "", IcapExchangeStage.ReadHeaders)]
    [InlineData("Encapsulated: opt-body=0\r\nOpt-Body-Type: \r\n", "", IcapExchangeStage.ReadHeaders)]
    [InlineData("Encapsulated: null-body=1\r\n", "", IcapExchangeStage.ReadHeaders)]
    [InlineData("Encapsulated: opt-body=1\r\n", "", IcapExchangeStage.ReadHeaders)]
    [InlineData("Encapsulated: res-body=0\r\n", "", IcapExchangeStage.ReadHeaders)]
    [InlineData("Encapsulated: opt-body=0\r\n", "", IcapExchangeStage.ReadBody)]
    [InlineData("Encapsulated: opt-body=0\r\n", "3\r\nab", IcapExchangeStage.ReadBody)]
    [InlineData("Encapsulated: opt-body=0\r\n", "2\r\nab\r", IcapExchangeStage.ReadBody)]
    [InlineData("Encapsulated: opt-body=0\r\n", "2\r\nab\r\n", IcapExchangeStage.ReadBody)]
    [InlineData("Encapsulated: opt-body=0\r\n", "0\r\nX-End: yes\r\n", IcapExchangeStage.ReadBody)]
    public async Task OptionsRejectsMissingConflictingOrIncompleteFraming(string fields, string body, IcapExchangeStage stage)
    {
        using var peer = new LoopbackPeer();
        Task server = ReplyToOptionsAsync(peer, fields, body);
        var error = await Assert.ThrowsAsync<IcapExchangeException>(
            () => new IcapResModClient(peer.Uri).GetServiceOptionsAsync(peer.Token));
        Assert.Equal(IcapFailureKind.Protocol, error.Kind);
        Assert.Equal(stage, error.Stage);
        Assert.Equal(200, error.IcapStatusCode);
        await server;
    }

    private static Task ReplyToOptionsAsync(LoopbackPeer peer, string fields, string body) =>
        peer.ServeAsync(async (stream, token) =>
        {
            await LoopbackPeer.ReadBlockAsync(stream, token);
            await LoopbackPeer.ReplyAsync(stream, $"ICAP/1.0 200 OK\r\nMethods: RESPMOD\r\n{fields}\r\n{body}", token);
        });
}
