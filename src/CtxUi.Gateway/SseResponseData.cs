namespace CtxUi.Gateway;

internal sealed class SseResponseData(RpcToolResponses responses) : IDisposable
{
    private readonly MemoryStream _line = new();
    private readonly MemoryStream _data = new();
    private bool _skipLf;
    private bool _firstLine = true;
    private bool _discardEvent;
    private bool _longLine;

    public void Append(ReadOnlySpan<byte> bytes)
    {
        while (!bytes.IsEmpty && responses.HasPending)
        {
            if (_skipLf)
            {
                _skipLf = false;
                if (bytes[0] == '\n')
                {
                    bytes = bytes[1..];
                    continue;
                }
            }

            var end = bytes.IndexOfAny((byte)'\r', (byte)'\n');
            AppendLine(end < 0 ? bytes : bytes[..end]);
            if (end < 0)
                return;

            _skipLf = bytes[end] == '\r';
            bytes = bytes[(end + 1)..];
            FinishLine();
        }
    }

    private void AppendLine(ReadOnlySpan<byte> bytes)
    {
        if (_line.Length + bytes.Length > RpcToolResponses.MaxMessageBytes)
        {
            _longLine = true;
            return;
        }

        if (!_longLine)
            _line.Write(bytes);
    }

    private void FinishLine()
    {
        var line = _line.GetBuffer().AsSpan(0, (int)_line.Length);
        if (_firstLine && line.StartsWith("\uFEFF"u8))
            line = line[3..];

        if (_longLine)
            _discardEvent = true;
        else if (line.IsEmpty)
        {
            if (!_discardEvent && _data.Length > 0)
                responses.Observe(_data.GetBuffer().AsMemory(0, (int)_data.Length - 1));
            _data.SetLength(0);
            _discardEvent = false;
        }
        else if (!_discardEvent)
            ReadField(line);

        _line.SetLength(0);
        _longLine = false;
        _firstLine = false;
    }

    private void ReadField(ReadOnlySpan<byte> line)
    {
        var colon = line.IndexOf((byte)':');
        var field = colon < 0 ? line : line[..colon];
        if (!field.SequenceEqual("data"u8))
            return;

        var value = colon < 0 ? [] : line[(colon + 1)..];
        if (!value.IsEmpty && value[0] == ' ')
            value = value[1..];

        if (_data.Length + value.Length + 1 > RpcToolResponses.MaxMessageBytes)
        {
            _discardEvent = true;
            return;
        }

        _data.Write(value);
        _data.WriteByte((byte)'\n');
    }

    public void Dispose()
    {
        _line.Dispose();
        _data.Dispose();
    }
}
