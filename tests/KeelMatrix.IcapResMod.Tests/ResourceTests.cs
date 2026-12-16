using System.Diagnostics;
using Xunit.Abstractions;

namespace KeelMatrix.IcapResMod.Tests;

[Collection("Resource measurements")]
public sealed class ResourceTests(ITestOutputHelper output)
{
    private const long MiB = 1024 * 1024;
    private const int Chunk = 64 * 1024;

    [Fact]
    public async Task LiveManagedMemoryDoesNotScaleWithStreamLength()
    {
        await TransferAsync(2 * MiB);
        await MeasureAsync(100 * MiB, 1, 8 * MiB);
        await MeasureAsync(1024 * MiB, 1, 8 * MiB);
        await MeasureAsync(100 * MiB, 4, 32 * MiB);
    }

    private async Task MeasureAsync(long size, int count, long maximum)
    {
        long baseline = GC.GetTotalMemory(forceFullCollection: true);
        long allocated = GC.GetTotalAllocatedBytes();
        long peak = baseline;
        var elapsed = Stopwatch.StartNew();
        Task work = Task.WhenAll(Enumerable.Range(0, count).Select(_ => TransferAsync(size)));
        while (!work.IsCompleted)
        {
            peak = Math.Max(peak, GC.GetTotalMemory(forceFullCollection: true));
            await Task.WhenAny(work, Task.Delay(40));
        }

        await work;
        long retained = GC.GetTotalMemory(forceFullCollection: true) - baseline;
        output.WriteLine("{0} x {1} MiB each direction in {2}. Peak live delta {3} bytes, retained delta {4}, total allocation {5}.",
            count, size / MiB, elapsed.Elapsed, peak - baseline, retained, GC.GetTotalAllocatedBytes() - allocated);
        Assert.InRange(peak - baseline, 0, maximum - 1);
    }

    private static async Task TransferAsync(long size)
    {
        using var peer = new LoopbackPeer(TimeSpan.FromMinutes(2));
        byte[] responseChunk = new byte[Chunk];
        Array.Fill(responseChunk, (byte)0x6b);
        byte[] chunkLine = "10000\r\n"u8.ToArray();
        byte[] chunkCrlf = "\r\n"u8.ToArray();
        using var input = new GeneratedInput(size);
        using var sink = new CountingDestination();
        Task server = peer.ServeAsync(async (stream, token) =>
        {
            // Body blocks are 64 KiB. Compare every byte without retaining the message.
            await LoopbackPeer.ReadBlockAsync(stream, token);
            await LoopbackPeer.ReadBlockAsync(stream, token);
            byte[] frame = new byte[chunkLine.Length + Chunk + chunkCrlf.Length];
            for (long offset = 0; offset < size; offset += Chunk)
            {
                await stream.ReadExactlyAsync(frame, token);
                Assert.True(frame.AsSpan(0, chunkLine.Length).SequenceEqual(chunkLine));
                Assert.Equal(-1, frame.AsSpan(chunkLine.Length, Chunk).IndexOfAnyExcept((byte)0x35));
                Assert.True(frame.AsSpan(chunkLine.Length + Chunk).SequenceEqual(chunkCrlf));
            }
            var terminator = new byte[5];
            await stream.ReadExactlyAsync(terminator, token);
            Assert.True(terminator.AsSpan().SequenceEqual("0\r\n\r\n"u8));
            await LoopbackPeer.ReplyAsync(stream, "ICAP/1.0 200 OK\r\nEncapsulated: res-body=0\r\n\r\n", token);
            for (long offset = 0; offset < size; offset += Chunk)
            {
                await stream.WriteAsync(chunkLine, token);
                await stream.WriteAsync(responseChunk, token);
                await stream.WriteAsync(chunkCrlf, token);
            }
            await stream.WriteAsync(terminator, token);
        });

        var client = new IcapResModClient(peer.Uri);
        var result = await client.AdaptAsync(IcapResModRequest.ForBinaryContent(size), input, sink, peer.Token);
        await server;
        Assert.Equal(size, sink.Count);
        Assert.Equal(size, result.InputBytesConsumed);
        Assert.Equal(size, result.AdaptedBodyBytesWritten);
    }

    private sealed class GeneratedInput(long left) : MemoryStream
    {
        private long remaining = left;
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int size = (int)Math.Min(remaining, buffer.Length);
            buffer.Span[..size].Fill(0x35);
            remaining -= size;
            return ValueTask.FromResult(size);
        }
    }

    private sealed class CountingDestination : MemoryStream
    {
        internal long Count { get; private set; }
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Assert.Equal(-1, buffer.Span.IndexOfAnyExcept((byte)0x6b));
            Count += buffer.Length;
            return ValueTask.CompletedTask;
        }
    }
}

[CollectionDefinition("Resource measurements", DisableParallelization = true)]
public sealed class ResourceGroup;
