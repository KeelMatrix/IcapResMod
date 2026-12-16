using System.Net;
using System.Net.Sockets;
using System.Text;

namespace KeelMatrix.IcapResMod.Tests;

public sealed class AdaptationTests
{
    [Fact]
    public async Task PreviewFinalLeavesTheUnreadSuffixAndDestinationAlone()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var client = new IcapResModClient(new Uri($"icap://{listener.LocalEndpoint}/adapt"));
        using var input = new MemoryStream([1, 2, 3, 4, 5]);
        using var output = new MemoryStream([97]);
        var request = IcapResModRequest.ForBinaryContent() with { PreviewBytes = 2, AllowNoModification = false };
        Task<IcapResModResult> result = client.AdaptAsync(request, input, output, timeout.Token);
        using var peer = await listener.AcceptTcpClientAsync(timeout.Token);
        using var reader = new StreamReader(peer.GetStream(), Encoding.Latin1, leaveOpen: true);
        var fields = await ReadBlockAsync(reader, timeout.Token);
        Assert.Contains("Preview: 2", fields);
        Assert.DoesNotContain(fields, field => field.StartsWith("Allow:", StringComparison.OrdinalIgnoreCase));
        await ReadBlockAsync(reader, timeout.Token);
        Assert.Equal("2", await reader.ReadLineAsync(timeout.Token));
        Assert.Equal("\u0001\u0002", await reader.ReadLineAsync(timeout.Token));
        Assert.Equal("0", await reader.ReadLineAsync(timeout.Token));
        Assert.Equal("", await reader.ReadLineAsync(timeout.Token));
        await peer.GetStream().WriteAsync("ICAP/1.0 204 No Content\r\n\r\n"u8.ToArray(), timeout.Token);
        var outcome = await result;
        Assert.Equal(IcapResModOutcome.NoModification, outcome.Outcome);
        Assert.Equal(2, outcome.InputBytesConsumed);
        Assert.Equal(2, input.Position);
        Assert.Equal(0, output.Position);
        Assert.Equal([97], output.ToArray());
    }

    private static async Task<List<string>> ReadBlockAsync(StreamReader reader, CancellationToken token)
    {
        var lines = new List<string>();
        while (true)
        {
            string? line = await reader.ReadLineAsync(token);
            Assert.NotNull(line);
            if (line.Length == 0)
                return lines;
            lines.Add(line);
        }
    }
}
