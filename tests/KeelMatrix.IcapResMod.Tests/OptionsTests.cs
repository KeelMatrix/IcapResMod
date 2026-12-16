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
            "ICAP/1.0 200 OK\r\nMethods: RESPMOD\r\nPreview: 64\r\nAllow: 204\r\nISTag: \"v1\"\r\n\r\n"), timeout.Token);
        var options = await result;
        Assert.Equal(["RESPMOD"], options.Methods);
        Assert.Equal(64, options.Preview);
        Assert.True(options.AllowsNoModification);
        Assert.Equal("\"v1\"", options.ISTag);
    }
}
