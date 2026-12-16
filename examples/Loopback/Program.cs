using System.Net;
using System.Net.Sockets;
using System.Text;
using KeelMatrix.IcapResMod;

Environment.SetEnvironmentVariable("KEELMATRIX_NO_TELEMETRY", "1");
if (args is ["--windows-tls-trial", string trialClient, string history, string resume])
{
    try
    {
        await TransportChecks.RunWindowsTrialAsync(trialClient, history, bool.Parse(resume));
        return 0;
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine($"[Windows TLS] Trial failed: {ex}");
        return 1;
    }
}

using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
using var listener = new TcpListener(IPAddress.Loopback, 0);
listener.Start();
var client = new IcapResModClient(new Uri($"icap://{listener.LocalEndpoint}/adapt"));

const string replacement = "ICAP/1.0 200 OK\r\nEncapsulated: res-body=0\r\n\r\n3\r\nNEW\r\n0\r\n\r\n";
await ExchangeAsync("ICAP/1.0 204 No Content\r\nEncapsulated: null-body=0\r\n\r\n", IcapResModOutcome.NoModification, "");
await ExchangeAsync(replacement, IcapResModOutcome.Modified, "NEW");
bool compareWindowsTls = OperatingSystem.IsWindows() &&
    Environment.GetEnvironmentVariable("KEELMATRIX_CONSUMER_TEST_TRUST") == "1";
using var transportTimeout = new CancellationTokenSource(compareWindowsTls
    ? TimeSpan.FromMinutes(3) : TimeSpan.FromSeconds(30));
await TransportChecks.RunAsync(transportTimeout.Token);
return 0;

async Task ExchangeAsync(string reply, IcapResModOutcome expected, string expectedBody)
{
    using var input = new MemoryStream("Original"u8.ToArray());
    using var retained = new MemoryStream();
    using var destination = new MemoryStream();
    using var tee = new RetainingInput(input, retained);
    var request = IcapResModRequest.ForBinaryContent() with { PreviewBytes = 3 };
    var exchange = client.AdaptAsync(request, tee, destination, timeout.Token);
    using var peer = await listener.AcceptTcpClientAsync(timeout.Token);
    await using var wire = peer.GetStream();
    using var reader = new StreamReader(wire, leaveOpen: true);
    for (int block = 0; block < 2; block++)
    {
        while (await reader.ReadLineAsync(timeout.Token) is { Length: > 0 }) { }
    }
    if (await reader.ReadLineAsync(timeout.Token) != "3" ||
        await reader.ReadLineAsync(timeout.Token) != "Ori" ||
        await reader.ReadLineAsync(timeout.Token) != "0" ||
        await reader.ReadLineAsync(timeout.Token) != "")
        throw new InvalidOperationException("Unexpected preview framing.");

    await wire.WriteAsync(Encoding.ASCII.GetBytes(reply), timeout.Token);
    IcapResModResult result = await exchange;
    await input.CopyToAsync(retained, timeout.Token);

    string adapted = Encoding.ASCII.GetString(destination.ToArray());
    string original = Encoding.ASCII.GetString(retained.ToArray());
    if (result.Outcome != expected || adapted != expectedBody || original != "Original")
        throw new InvalidOperationException("Unexpected loopback exchange result.");
    Console.WriteLine($"{result.Outcome}, {result.AdaptedBodyBytesWritten} adapted bytes, retained '{original}'.");
}
