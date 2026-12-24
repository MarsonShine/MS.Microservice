using System.Text;
using MS.Microservice.AI.Abstractions;

namespace MS.Microservice.AI.Core;

/// <summary>按实际字节数限制完整响应和错误正文，按字符数限制流式响应的每一行。</summary>
internal static class AIResponseReader
{
    public static async Task BufferAsync(HttpResponseMessage response, AIProviderRegistrationOptions options,
        string provider, AICapability capability, AIResolvedModel model, string? requestId,
        CancellationToken cancellationToken)
    {
        var maximum = response.IsSuccessStatusCode ? options.MaxResponseBytes : options.MaxErrorResponseBytes;
        try
        {
            await response.Content.LoadIntoBufferAsync(maximum, cancellationToken).ConfigureAwait(false);
            // LoadIntoBufferAsync skips the limit for content that a handler already buffered.
            // Copying that buffer to a counting sink verifies actual bytes without a second payload allocation.
            using var counter = new ByteLimitSink(maximum);
            await response.Content.CopyToAsync(counter, cancellationToken).ConfigureAwait(false);
        }
        catch (HttpRequestException exception) when (exception.HttpRequestError == HttpRequestError.ConfigurationLimitExceeded)
        {
            throw LimitExceeded(provider, capability, model, requestId, response,
                AIProviderErrors.GetProviderRequestId(response), "response byte", exception);
        }
    }

    public static AIProviderException LimitExceeded(string provider, AICapability capability, AIResolvedModel model,
        string? requestId, HttpResponseMessage response, string? providerRequestId, string budget, Exception exception)
        => new($"AI provider '{provider}' exceeded its configured {budget} limit.", AIErrorCodes.ResponseInvalid,
            capability, provider: provider, model: model.Model, scenario: model.Scenario, requestId: requestId,
            providerRequestId: providerRequestId, statusCode: (int)response.StatusCode,
            isTransient: false, innerException: exception);

    // 必须在拼接长行的过程中检查上限。先用 StreamReader.ReadLineAsync 读完整行再检查，无法限制无换行输入占用的内存。
    internal sealed class BoundedLineReader(StreamReader reader, int maximumCharacters)
    {
        private readonly char[] _buffer = new char[1024];
        private int _position;
        private int _length;
        private bool _skipLineFeed;

        public async ValueTask<string?> ReadLineAsync(CancellationToken cancellationToken)
        {
            StringBuilder? partial = null;
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (_position == _length)
                {
                    _length = await reader.ReadAsync(_buffer.AsMemory(), cancellationToken).ConfigureAwait(false);
                    _position = 0;
                    if (_length == 0)
                    {
                        return partial?.ToString();
                    }
                }

                if (_skipLineFeed)
                {
                    _skipLineFeed = false;
                    if (_buffer[_position] == '\n')
                    {
                        _position++;
                        continue;
                    }
                }

                var remaining = _buffer.AsSpan(_position, _length - _position);
                var end = remaining.IndexOfAny('\r', '\n');
                var count = end < 0 ? remaining.Length : end;
                if (count > maximumCharacters - (partial?.Length ?? 0))
                {
                    throw new HttpRequestException(HttpRequestError.ConfigurationLimitExceeded,
                        "The streaming response line exceeds its configured character limit.");
                }

                _position += count;
                if (end >= 0)
                {
                    // A lone CR ends the event immediately, even when LF is in the next read.
                    _skipLineFeed = _buffer[_position++] == '\r';
                    return partial is null ? new string(remaining[..count]) : partial.Append(remaining[..count]).ToString();
                }

                partial ??= new StringBuilder(count, maximumCharacters);
                partial.Append(remaining);
            }
        }
    }

    private sealed class ByteLimitSink(long maximumBytes) : Stream
    {
        private long _remaining = maximumBytes;
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => throw new NotSupportedException(); set => throw new NotSupportedException();
        }
        public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));
        public override void Write(ReadOnlySpan<byte> buffer)
        {
            if (buffer.Length > _remaining)
            {
                throw new HttpRequestException(HttpRequestError.ConfigurationLimitExceeded,
                                "The buffered response exceeds its configured byte limit.");
            }

            _remaining -= buffer.Length;
        }
        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Write(buffer, offset, count);
            return Task.CompletedTask;
        }
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Write(buffer.Span);
            return ValueTask.CompletedTask;
        }
        public override void Flush()
        {
        }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }
}
