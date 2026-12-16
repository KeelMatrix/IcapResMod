/// <summary>Copies each successfully read byte to a caller-owned retention destination.</summary>
internal sealed class RetainingInput(Stream source, Stream retained) : Stream
{
    public override bool CanRead => source.CanRead;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        int count = await source.ReadAsync(buffer, cancellationToken);
        if (count != 0)
        {
            try
            {
                await retained.WriteAsync(buffer[..count], cancellationToken);
            }
            catch (OperationCanceledException ex)
            {
                // The source has already advanced. A failed retention write invalidates the copy.
                throw new IOException("Retaining the original bytes was interrupted.", ex);
            }
        }
        return count;
    }

    public override void Flush() => throw new NotSupportedException();
    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
