namespace CtxUi.Gateway;

internal sealed class RpcResponseStream(Stream inner, RpcToolResponses responses, bool events) : Stream
{
    private readonly SseResponseData? _events = events ? new SseResponseData(responses) : null;
    private MemoryStream? _json = events ? null : new MemoryStream();

    public Stream Inner => inner;
    public override bool CanRead => false;
    public override bool CanSeek => false;
    public override bool CanWrite => inner.CanWrite;
    public override long Length => throw new NotSupportedException();

    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    public override void Flush() => inner.Flush();

    public override Task FlushAsync(CancellationToken cancellationToken) => inner.FlushAsync(cancellationToken);

    public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

    public override void Write(ReadOnlySpan<byte> buffer)
    {
        inner.Write(buffer);
        Observe(buffer);
    }

    public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
    {
        await inner.WriteAsync(buffer, cancellationToken);
        Observe(buffer.Span);
    }

    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    public void Finish()
    {
        if (_json is { } json)
            responses.Observe(json.GetBuffer().AsMemory(0, (int)json.Length));
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _events?.Dispose();
            _json?.Dispose();
        }
        base.Dispose(disposing);
    }

    private void Observe(ReadOnlySpan<byte> buffer)
    {
        if (_events is { } eventsData)
            eventsData.Append(buffer);
        else if (_json is { } json)
        {
            if (json.Length + buffer.Length <= RpcToolResponses.MaxMessageBytes)
                json.Write(buffer);
            else
            {
                json.Dispose();
                _json = null;
            }
        }
    }
}
