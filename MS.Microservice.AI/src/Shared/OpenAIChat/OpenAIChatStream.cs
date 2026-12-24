using System.Text;
using MS.Microservice.AI.Core;

namespace MS.Microservice.AI.OpenAI;

// 在 SDK 读取 SSE 前限制行长。Chat Completions 以单行交付，Responses 按事件累计 data 长度。
/// <summary>逐个检查 SSE 事件，再把通过检查的数据作为字节流交给 SDK。</summary>
internal sealed class OpenAIChatStream : Stream
{
    private const string DataPrefix = "data:";
    private const string EventEnd = "\n\n";
    private readonly StreamReader _reader;
    private readonly AIResponseReader.BoundedLineReader _lines;
    private readonly OpenAITransport _transport;
    private readonly int _limit;
    private ReadOnlyMemory<byte> _pending;

    internal OpenAIChatStream(Stream stream, int maximumLineCharacters, OpenAITransport transport)
    {
        _reader = new StreamReader(stream, leaveOpen: true);
        _lines = new AIResponseReader.BoundedLineReader(_reader, maximumLineCharacters);
        _transport = transport;
        _limit = maximumLineCharacters;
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
                line = await ReadDataAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (HttpRequestException error) when (error.HttpRequestError == HttpRequestError.ConfigurationLimitExceeded)
            {
                throw _transport.LineLimitExceeded(error);
            }
            if (line is null)
            {
                return 0;
            }
            var frame = Encoding.UTF8.GetBytes($"{DataPrefix}{line}{EventEnd}");
            _transport.Inspect(frame.AsMemory()[DataPrefix.Length..^EventEnd.Length]);
            // Inspect 需要合并后的 JSON。交给 SDK 时要还原每行的 data: 前缀，否则它会忽略续行。
            if (line.Contains('\n'))
            {
                frame = Encoding.UTF8.GetBytes($"{DataPrefix}{line.Replace("\n", "\ndata:")}{EventEnd}");
            }
            _pending = frame;
        }

        // 只返回当前帧已有的字节。若为填满缓冲区而等下一帧，调用方就无法及时读到首段文本。
        var count = Math.Min(_pending.Length, buffer.Length);
        _pending[..count].CopyTo(buffer);
        _pending = _pending[count..];
        return count;
    }

    private async ValueTask<string?> ReadDataAsync(CancellationToken token)
    {
        StringBuilder? data = null;
        while (await _lines.ReadLineAsync(token).ConfigureAwait(false) is { } line)
        {
            if (line.Length == 0 && data is not null)
            {
                break;
            }
            if (!line.StartsWith(DataPrefix, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            if (!_transport.MultilineEvents)
            {
                return line[DataPrefix.Length..].Trim();
            }

            var start = line.Length > DataPrefix.Length && line[DataPrefix.Length] == ' ' ? DataPrefix.Length + 1 : DataPrefix.Length;
            if (data is null)
            {
                data = new StringBuilder();
            }
            else
            {
                if (data.Length >= _limit - (line.Length - start))
                {
                    throw new HttpRequestException(HttpRequestError.ConfigurationLimitExceeded, "Streaming event exceeds the character limit.");
                }
                data.Append('\n');
            }
            data.Append(line, start, line.Length - start);
        }
        return data?.ToString();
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
