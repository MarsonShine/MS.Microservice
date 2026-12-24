using System.Text;
using MS.Microservice.AI.Core;

namespace MS.Microservice.AI.OpenAI;

// 在 SDK 合并 SSE 事件之前限制每一行。单行 data 在 CR、LF 或 EOF 处就可交付，不等待下一帧。
internal sealed class OpenAIChatStream : Stream
{
    private const string DataPrefix = "data:";
    private const string EventEnd = "\n\n";
    private readonly StreamReader _reader;
    private readonly AIResponseReader.BoundedLineReader _lines;
    private readonly OpenAIChatTransport _transport;
    private ReadOnlyMemory<byte> _pending;

    internal OpenAIChatStream(Stream stream, int maximumLineCharacters, OpenAIChatTransport transport)
    {
        _reader = new StreamReader(stream, leaveOpen: true);
        _lines = new AIResponseReader.BoundedLineReader(_reader, maximumLineCharacters);
        _transport = transport;
    }

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (buffer.IsEmpty)
        {
            return 0;
        }
        while (_pending.IsEmpty)
        {
            if (_transport.SawDone)
            {
                return 0;
            }
            string? line;
            try
            {
                line = await _lines.ReadLineAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (HttpRequestException error) when (error.HttpRequestError == HttpRequestError.ConfigurationLimitExceeded)
            {
                throw _transport.LineLimitExceeded(error);
            }
            if (line is null)
            {
                return 0;
            }
            if (!line.StartsWith(DataPrefix, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var payload = line.AsSpan(DataPrefix.Length).Trim();
            var frame = Encoding.UTF8.GetBytes($"{DataPrefix}{payload}{EventEnd}");
            _transport.Inspect(frame.AsMemory()[DataPrefix.Length..^EventEnd.Length]);
            _pending = frame;
        }

        var count = Math.Min(_pending.Length, buffer.Length);
        _pending[..count].CopyTo(buffer);
        _pending = _pending[count..];
        return count;
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _reader.Dispose();
        }
        base.Dispose(disposing);
    }

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    public override void Flush()
    {
    }
    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
