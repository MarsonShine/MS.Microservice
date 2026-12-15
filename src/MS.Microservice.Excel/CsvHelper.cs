using System.Buffers;
using System.Runtime.CompilerServices;
using System.Text;

namespace MS.Microservice.Infrastructure.Utils;

/// <summary>A logical CSV record; row numbering starts at one and includes blank records.</summary>
public sealed record CsvRow(long RowNumber, IReadOnlyList<string> Fields);

/// <summary>A CSV syntax or size error with one-based logical record and field positions.</summary>
public sealed class CsvFormatException(string message, long rowNumber, int columnNumber)
    : FormatException($"CSV row {rowNumber}, column {columnNumber}: {message}")
{
    public long RowNumber { get; } = rowNumber;
    public int ColumnNumber { get; } = columnNumber;
}

/// <summary>Bounded, asynchronous CSV record reading and writing on caller-owned streams.</summary>
public static class CsvHelper
{
    private const int WriteBlockSize = 4096;
    private const int MinCharsPerSparseQuote = 16;
    private static readonly SearchValues<char> CommaSyntax = SearchValues.Create(",\"\r\n");
    // Bound retained tables even when callers supply arbitrary Unicode delimiters.
    private static readonly SearchValues<char>?[] CustomSyntax = new SearchValues<char>?[16];

    /// <summary>
    /// Reads from the current position using the specified encoding, preserving field text and embedded newlines.
    /// Accepts CRLF/LF/CR and one initial encoding marker, keeping the caller stream open.
    /// </summary>
    public static async IAsyncEnumerable<CsvRow> ReadAsync(
        Stream source, CsvOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (!source.CanRead)
        {
            throw new ArgumentException("The stream must be readable.", nameof(source));
        }

        options ??= new CsvOptions();
        options.Validate();
        cancellationToken.ThrowIfCancellationRequested();

        using var reader = new StreamReader(source, options.Encoding, detectEncodingFromByteOrderMarks: false, bufferSize: 4096, leaveOpen: true);
        var buffer = new char[4096];
        var field = new StringBuilder();
        var fields = new List<string>();
        var state = FieldState.Start;
        long rowNumber = 1;
        long recordChars = 0;
        var hasRecord = false;
        // StreamReader consumes the configured preamble even with encoding detection disabled.
        var firstCharacter = options.Encoding.GetPreamble().Length == 0;
        var skipLineFeed = false;

        int read;
        while ((read = await reader.ReadAsync(buffer.AsMemory(), cancellationToken).ConfigureAwait(false)) != 0)
        {
            for (var index = 0; index < read; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var character = buffer[index];
                if (firstCharacter)
                {
                    firstCharacter = false;
                    if (character == '\uFEFF')
                    {
                        continue;
                    }
                }
                if (skipLineFeed)
                {
                    skipLineFeed = false;
                    if (character == '\n')
                    {
                        continue;
                    }
                }

                if (state != FieldState.Quoted && character is '\r' or '\n')
                {
                    AddField();
                    yield return new CsvRow(rowNumber++, fields.AsReadOnly());
                    fields = [];
                    state = FieldState.Start;
                    recordChars = 0;
                    hasRecord = false;
                    skipLineFeed = character == '\r';
                    continue;
                }

                if (++recordChars > options.MaxRecordChars)
                {
                    throw Error("The record exceeds MaxRecordChars.");
                }

                hasRecord = true;
                switch (state)
                {
                    case FieldState.Start:
                        if (character == '"')
                        {
                            state = FieldState.Quoted;
                        }
                        else if (character == options.Delimiter)
                        {
                            AddField();
                        }
                        else
                        {
                            field.Append(character);
                            state = FieldState.Unquoted;
                        }
                        break;
                    case FieldState.Unquoted:
                        if (character == options.Delimiter)
                        {
                            AddField();
                            state = FieldState.Start;
                        }
                        else if (character == '"')
                        {
                            throw Error("A quote must start at the beginning of a field.");
                        }
                        else
                        {
                            field.Append(character);
                        }

                        break;
                    case FieldState.Quoted:
                        if (character == '"')
                        {
                            state = FieldState.AfterQuote;
                        }
                        else
                        {
                            field.Append(character);
                        }

                        break;
                    case FieldState.AfterQuote:
                        if (character == '"')
                        {
                            field.Append('"');
                            state = FieldState.Quoted;
                        }
                        else if (character == options.Delimiter)
                        {
                            AddField();
                            state = FieldState.Start;
                        }
                        else
                        {
                            throw Error("Only a delimiter or record ending may follow a closing quote.");
                        }

                        break;
                }
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (state == FieldState.Quoted)
        {
            throw Error("The quoted field has no closing quote.");
        }

        if (hasRecord)
        {
            AddField();
            yield return new CsvRow(rowNumber, fields.AsReadOnly());
        }

        void AddField()
        {
            if (fields.Count >= options.MaxColumns)
            {
                throw Error("The record exceeds MaxColumns.");
            }

            fields.Add(field.ToString());
            field.Clear();
        }

        CsvFormatException Error(string message) => new(message, rowNumber, fields.Count + 1);
    }

    /// <summary>
    /// Writes records lazily with CSV quoting; null fields become empty and zero-field records are rejected.
    /// Uses the configured encoding marker and keeps the stream open; failed or cancelled output may be partial.
    /// </summary>
    public static Task WriteAsync(
        Stream destination, IEnumerable<IReadOnlyList<string?>> rows, CsvOptions? options = null, CancellationToken cancellationToken = default)
        => WriteCoreAsync(destination, rows, null, options, cancellationToken);

    /// <summary>Writes records from an asynchronous source using the same formatting and limits as WriteAsync.</summary>
    public static Task WriteRowsAsync(
        Stream destination, IAsyncEnumerable<IReadOnlyList<string?>> rows, CsvOptions? options = null,
        CancellationToken cancellationToken = default)
        => WriteCoreAsync(destination, null, rows, options, cancellationToken);

    private static async Task WriteCoreAsync(Stream destination, IEnumerable<IReadOnlyList<string?>>? rows,
        IAsyncEnumerable<IReadOnlyList<string?>>? asyncRows, CsvOptions? options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(destination);
        if (rows is null)
        {
            ArgumentNullException.ThrowIfNull(asyncRows, nameof(rows));
        }
        if (!destination.CanWrite)
        {
            throw new ArgumentException("The stream must be writable.", nameof(destination));
        }

        options ??= new CsvOptions();
        options.Validate();
        cancellationToken.ThrowIfCancellationRequested();

        var writer = new StreamWriter(destination, options.Encoding, bufferSize: 4096, leaveOpen: true);
        var delimiter = options.Delimiter;
        var syntax = delimiter == ',' ? CommaSyntax : GetCustomSyntax(delimiter);
        var block = ArrayPool<char>.Shared.Rent(WriteBlockSize);
        int used = 0;
        int maximumUsed = 0;
        long rowNumber = 0;
        IEnumerator<IReadOnlyList<string?>>? enumerator = null;
        IAsyncEnumerator<IReadOnlyList<string?>>? asyncEnumerator = null;
        try
        {
            if (rows is not null)
            {
                enumerator = rows.GetEnumerator();
            }
            else
            {
                asyncEnumerator = asyncRows!.GetAsyncEnumerator(cancellationToken);
            }

            while (enumerator is not null ? enumerator.MoveNext() : await asyncEnumerator!.MoveNextAsync().ConfigureAwait(false))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var row = enumerator is not null ? enumerator.Current : asyncEnumerator!.Current;
                rowNumber++;
                if (row is null || row.Count == 0)
                {
                    throw new CsvFormatException("A record must contain at least one field.", rowNumber, 1);
                }

                if (row.Count > options.MaxColumns)
                {
                    throw new CsvFormatException("The record exceeds MaxColumns.", rowNumber, options.MaxColumns + 1);
                }

                long recordChars = 0;
                for (var column = 0; column < row.Count; column++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var value = row[column] ?? string.Empty;
                    recordChars += (long)value.Length + (column == 0 ? 0 : 1);
                    if (recordChars > options.MaxRecordChars)
                    {
                        throw new CsvFormatException("The record exceeds MaxRecordChars.", rowNumber, column + 1);
                    }

                    var quote = value.StartsWith('\uFEFF');
                    int quotes = 0;
                    for (int offset = 0; offset < value.Length;)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        var part = value.AsSpan(offset, Math.Min(value.Length - offset, WriteBlockSize));
                        quote = quote || part.ContainsAny(syntax);
                        if (quote)
                        {
                            quotes += part.Count('"');
                        }

                        offset += part.Length;
                    }
                    if (quote)
                    {
                        recordChars += (long)quotes + 2;
                    }

                    if (recordChars > options.MaxRecordChars)
                    {
                        throw new CsvFormatException("The record exceeds MaxRecordChars.", rowNumber, column + 1);
                    }

                    if (WriteBlockSize - used < 2)
                    {
                        await WriteBlockAsync().ConfigureAwait(false);
                    }

                    if (column != 0)
                    {
                        block[used++] = delimiter;
                    }

                    if (quote)
                    {
                        block[used++] = '"';
                    }

                    if (quotes == 0)
                    {
                        if (value.Length > WriteBlockSize - used)
                        {
                            await WriteBlockAsync().ConfigureAwait(false);
                        }

                        if (value.Length > WriteBlockSize)
                        {
                            await writer.WriteAsync(value.AsMemory(), cancellationToken).ConfigureAwait(false);
                        }
                        else
                        {
                            value.CopyTo(0, block, used, value.Length);
                            used += value.Length;
                        }
                    }
                    else
                    {
                        for (int offset = 0; offset < value.Length;)
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            // Even an all-quote piece fits once every quote has been doubled.
                            int count = Math.Min(value.Length - offset, WriteBlockSize / 2);
                            if (2 * count > WriteBlockSize - used)
                            {
                                await WriteBlockAsync().ConfigureAwait(false);
                            }

                            var part = value.AsSpan(offset, count);
                            var destinationPart = block.AsSpan(used);
                            used += quotes <= value.Length / MinCharsPerSparseQuote
                                ? CopySparseQuotes(part, destinationPart)
                                : CopyDenseQuotes(part, destinationPart);
                            offset += count;
                        }
                    }
                    if (quote)
                    {
                        if (used == WriteBlockSize)
                        {
                            await WriteBlockAsync().ConfigureAwait(false);
                        }

                        block[used++] = '"';
                    }
                }

                if (options.NewLine.Length > WriteBlockSize - used)
                {
                    await WriteBlockAsync().ConfigureAwait(false);
                }

                options.NewLine.CopyTo(0, block, used, options.NewLine.Length);
                used += options.NewLine.Length;
                if (used == WriteBlockSize)
                {
                    await WriteBlockAsync().ConfigureAwait(false);
                }

                cancellationToken.ThrowIfCancellationRequested();
            }

            await WriteBlockAsync().ConfigureAwait(false);
            var completedEnumerator = enumerator;
            var completedAsyncEnumerator = asyncEnumerator;
            enumerator = null;
            asyncEnumerator = null;
            completedEnumerator?.Dispose();
            if (completedAsyncEnumerator is not null)
            {
                await completedAsyncEnumerator.DisposeAsync().ConfigureAwait(false);
            }
            await writer.FlushAsync(cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
        }
        catch
        {
            try
            {
                enumerator?.Dispose();
                if (asyncEnumerator is not null)
                {
                    await asyncEnumerator.DisposeAsync().ConfigureAwait(false);
                }
            }
            catch
            {
                // Preserve the processing failure if source cleanup also fails.
            }
            try
            {
                await writer.DisposeAsync().ConfigureAwait(false);
            }
            catch
            {
                // Preserve the processing failure if cleanup also fails.
            }
            throw;
        }
        finally
        {
            // Include data from earlier submissions and a partially filled block on failure.
            block.AsSpan(0, Math.Max(used, maximumUsed)).Clear();
            ArrayPool<char>.Shared.Return(block);
        }

        await writer.DisposeAsync().ConfigureAwait(false);

        Task WriteBlockAsync()
        {
            if (used == 0)
            {
                return Task.CompletedTask;
            }

            int count = used;
            maximumUsed = Math.Max(maximumUsed, count);
            used = 0;
            return writer.WriteAsync(block.AsMemory(0, count), cancellationToken);
        }
    }

    private static SearchValues<char> GetCustomSyntax(char delimiter)
    {
        // Validation excludes the three fixed syntax characters as delimiters.
        ref var slot = ref CustomSyntax[delimiter % CustomSyntax.Length];
        var syntax = Volatile.Read(ref slot);
        if (syntax is null || !syntax.Contains(delimiter))
        {
            syntax = SearchValues.Create([delimiter, '"', '\r', '\n']);
            Volatile.Write(ref slot, syntax);
        }
        return syntax;
    }

    private static int CopyDenseQuotes(ReadOnlySpan<char> source, Span<char> destination)
    {
        int written = 0;
        foreach (char c in source)
        {
            destination[written++] = c;
            if (c == '"')
            {
                destination[written++] = c;
            }
        }
        return written;
    }

    private static int CopySparseQuotes(ReadOnlySpan<char> source, Span<char> destination)
    {
        int written = 0;
        int quote;
        while ((quote = source.IndexOf('"')) >= 0)
        {
            source[..(quote + 1)].CopyTo(destination[written..]);
            written += quote + 1;
            destination[written++] = '"';
            source = source[(quote + 1)..];
        }
        source.CopyTo(destination[written..]);
        return written + source.Length;
    }

    private enum FieldState
    {
        Start, Unquoted, Quoted, AfterQuote
    }
}
