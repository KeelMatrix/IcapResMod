using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace KeelMatrix.IcapResMod.Tests;

internal sealed class LoopbackPeer : IDisposable
{
    private readonly TcpListener listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource timeout;
    internal LoopbackPeer(TimeSpan? timeBudget = null)
    {
        timeout = new CancellationTokenSource(timeBudget ?? TimeSpan.FromSeconds(8));
        listener.Start();
    }

    internal Uri Uri => new($"icap://{listener.LocalEndpoint}/adapt");
    internal CancellationToken Token => timeout.Token;

    internal async Task ServeAsync(Func<NetworkStream, CancellationToken, Task> action)
    {
        using TcpClient tcp = await listener.AcceptTcpClientAsync(Token);
        tcp.NoDelay = true;
        using NetworkStream stream = tcp.GetStream();
        await action(stream, Token);
    }

    internal static async Task<string> ReadBlockAsync(Stream stream, CancellationToken token)
    {
        var result = new StringBuilder();
        while (true)
        {
            string line = await ReadLineAsync(stream, token);
            if (line.Length == 0)
                return result.ToString();
            result.Append(line).Append("\r\n");
        }
    }

    internal static async Task<string> ReadLineAsync(Stream stream, CancellationToken token)
    {
        var result = new StringBuilder();
        var octet = new byte[1];
        while (result.Length < 65536)
        {
            await stream.ReadExactlyAsync(octet, token);
            if (octet[0] == 13)
            {
                await stream.ReadExactlyAsync(octet, token);
                Assert.Equal(10, octet[0]);
                return result.ToString();
            }
            result.Append((char)octet[0]);
        }
        throw new InvalidDataException("Fixture line is too long.");
    }

    internal static async Task<(byte[] Body, string Ending)> ReadChunkSeriesAsync(Stream stream, CancellationToken token)
    {
        using var body = new MemoryStream();
        while (true)
        {
            string line = await ReadLineAsync(stream, token);
            int count = int.Parse(line.Split(';')[0], NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            Assert.InRange(count, 0, 65536);
            if (count == 0)
            {
                Assert.Empty(await ReadLineAsync(stream, token));
                return (body.ToArray(), line);
            }
            byte[] data = new byte[count];
            await stream.ReadExactlyAsync(data, token);
            body.Write(data);
            Assert.Empty(await ReadLineAsync(stream, token));
        }
    }

    internal static Task ReplyAsync(Stream stream, string response, CancellationToken token) =>
        stream.WriteAsync(Encoding.Latin1.GetBytes(response), token).AsTask();

    public void Dispose()
    {
        timeout.Cancel();
        listener.Dispose();
        timeout.Dispose();
    }
}
