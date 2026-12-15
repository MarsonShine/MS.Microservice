using System.Buffers;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using MS.Microservice.Core.IO;

namespace MS.Microservice.Notifications.Inbox;

/// <summary>A durable local inbox in a trusted application-owned directory; callers authorize each owner.</summary>
public sealed class LocalNotificationInbox
{
    private readonly string _directory;
    private readonly LocalNotificationInboxOptions _options;
    private readonly TimeProvider _time;
    private static readonly Encoding StrictUtf8 = new UTF8Encoding(false, true);
    private static readonly IComparer<InboxNotification> OldestFirst = Comparer<InboxNotification>.Create(
        (left, right) => ComparePosition(left, right.CreatedAtUtc, right.Id));

    private static int ComparePosition(InboxNotification item, DateTimeOffset time, string id)
    {
        int byTime = item.CreatedAtUtc.CompareTo(time);
        return byTime != 0 ? byTime : string.CompareOrdinal(item.Id, id);
    }

    public LocalNotificationInbox(string directory, LocalNotificationInboxOptions? options = null, TimeProvider? timeProvider = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        _directory = Path.GetFullPath(directory);
        _options = options ?? new();
        _time = timeProvider ?? TimeProvider.System;
        if (_options.MaximumNotificationBytes < 1 || _options.MaximumScanEntries < 1
            || _options.MaximumScanBytes < 1 || _options.MaximumPageSize < 1)
        {
            throw new ArgumentException("Inbox budgets must be positive.", nameof(options));
        }
    }

    public async Task<InboxNotification> PublishAsync(string owner, string subject, string body, string? actionPath = null,
        CancellationToken cancellationToken = default)
    {
        var directory = OwnerDirectory(owner);
        ValidateContent(subject, body, actionPath);
        cancellationToken.ThrowIfCancellationRequested();
        var notification = new InboxNotification(StoredFileKey.Create(".json"), _time.GetUtcNow().ToUniversalTime(), subject, body, actionPath);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(notification, InboxJsonContext.Default.InboxNotification);
        if (bytes.Length > _options.MaximumNotificationBytes)
        {
            throw new InvalidDataException("The notification exceeds its encoded byte budget.");
        }

        using var content = new MemoryStream(bytes, writable: false);
        await new LocalFileStorage(directory).WriteNewAsync(notification.Id, content, cancellationToken).ConfigureAwait(false);
        return notification;
    }

    public async Task<InboxPage> ListAsync(string owner, int skip = 0, int take = 50, CancellationToken cancellationToken = default)
    {
        var result = await ScanPageAsync(OwnerDirectory(owner), skip, take, null, cancellationToken).ConfigureAwait(false);
        return result.Page;
    }

    /// <summary>Lists notifications strictly older than the previous page's tail. Omit the cursor for the first page.</summary>
    public async Task<InboxCursorPage> ListByCursorAsync(string owner, string? cursor = null, int take = 50,
        CancellationToken cancellationToken = default)
    {
        var directory = OwnerDirectory(owner);
        var ownerHash = Path.GetFileName(directory);
        CursorPosition? before = cursor is null ? null : ParseCursor(cursor, ownerHash);
        var (page, hasMore) = await ScanPageAsync(directory, 0, take, before, cancellationToken).ConfigureAwait(false);
        var nextCursor = hasMore ? CreateCursor(ownerHash, page.Items[^1]) : null;
        return new(page.Items, page.TotalCount, page.UnreadCount, nextCursor);
    }

    private async Task<(InboxPage Page, bool HasMore)> ScanPageAsync(string directory, int skip, int take,
        CursorPosition? before, CancellationToken cancellationToken)
    {
        if (skip < 0 || skip > _options.MaximumScanEntries)
        {
            throw new ArgumentOutOfRangeException(nameof(skip), "Choose a nonnegative offset within the scan limit.");
        }
        if (take < 1 || take > _options.MaximumPageSize)
        {
            throw new ArgumentOutOfRangeException(nameof(take), "Choose a positive page size within the page limit.");
        }
        cancellationToken.ThrowIfCancellationRequested();
        if (!Directory.Exists(directory))
        {
            return (new(Array.Empty<InboxNotification>(), 0, 0), false);
        }
        bool hasMore = false;
        var buffer = new ArrayBufferWriter<byte>();
        var newest = new PriorityQueue<InboxNotification, InboxNotification>(OldestFirst);
        long pageEnd = (long)skip + take;
        int total = 0;
        int unread = 0;
        long totalBytes = 0;
        foreach (var path in Directory.EnumerateFiles(directory, "*.json", SearchOption.TopDirectoryOnly))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (total >= _options.MaximumScanEntries)
            {
                throw new InvalidDataException("The inbox exceeds its scan entry budget.");
            }
            var key = Path.GetFileName(path);
            StoredFileKey.Validate(key);
            var (notification, bytes) = await ReadJsonAsync(path, InboxJsonContext.Default.InboxNotification, buffer,
                _options.MaximumScanBytes - totalBytes, cancellationToken).ConfigureAwait(false);
            totalBytes += bytes;
            if (notification is null)
            {
                throw new InvalidDataException("The stored notification contains JSON null.");
            }
            if (notification.Id != key || notification.CreatedAtUtc.Offset != TimeSpan.Zero || notification.ReadAtUtc is not null)
            {
                throw new InvalidDataException("Stored notification identity or timestamps are invalid.");
            }

            ValidateContent(notification.Subject, notification.Body, notification.ActionPath);
            var receipt = await ReadReceiptAsync(Path.Combine(directory, ReceiptKey(key)), buffer,
                _options.MaximumScanBytes - totalBytes, cancellationToken).ConfigureAwait(false);
            totalBytes += receipt.Bytes;
            total++;
            if (receipt.Time is { } readAt)
            {
                notification = notification with
                {
                    ReadAtUtc = readAt
                };
            }
            else
            {
                unread++;
            }
            if (before is { } boundary && ComparePosition(notification, boundary.CreatedAtUtc, boundary.Id) >= 0)
            {
                continue;
            }
            if (newest.Count < pageEnd)
            {
                newest.Enqueue(notification, notification);
            }
            else
            {
                hasMore = true;
                newest.EnqueueDequeue(notification, notification);
            }
        }
        // The oldest retained items belong to the requested page; the remaining newer ones are skipped.
        var items = new InboxNotification[Math.Max(0, newest.Count - skip)];
        for (int index = items.Length - 1; index >= 0; index--)
        {
            items[index] = newest.Dequeue();
        }
        return (new(Array.AsReadOnly(items), total, unread), hasMore);
    }

    public async Task<DateTimeOffset> MarkReadAsync(string owner, string id, CancellationToken cancellationToken = default)
    {
        var directory = OwnerDirectory(owner);
        var storage = new LocalFileStorage(directory);
        ValidateNotificationKey(id);
        cancellationToken.ThrowIfCancellationRequested();
        if (await storage.GetMetadataAsync(id, cancellationToken).ConfigureAwait(false) is null)
        {
            throw new FileNotFoundException("The notification does not exist for this owner.", id);
        }

        var receiptKey = ReceiptKey(id);
        var path = Path.Combine(directory, receiptKey);
        var buffer = new ArrayBufferWriter<byte>();
        var existing = await ReadReceiptAsync(path, buffer, _options.MaximumNotificationBytes, cancellationToken).ConfigureAwait(false);
        if (existing.Time is { } firstRead)
        {
            return firstRead;
        }
        var time = _time.GetUtcNow().ToUniversalTime();
        var bytes = JsonSerializer.SerializeToUtf8Bytes(time, InboxJsonContext.Default.DateTimeOffset);
        if (bytes.Length > _options.MaximumNotificationBytes)
        {
            throw new InvalidDataException("The read receipt exceeds its encoded byte budget.");
        }

        using var content = new MemoryStream(bytes, writable: false);
        try
        {
            await storage.WriteNewAsync(receiptKey, content, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            return time;
        }
        catch (IOException) when (File.Exists(path))
        {
            var winner = await ReadReceiptAsync(path, buffer, _options.MaximumNotificationBytes, cancellationToken).ConfigureAwait(false);
            return winner.Time ?? throw new InvalidDataException("The read receipt was not published.");
        }
    }

    private async ValueTask<(DateTimeOffset? Time, int Bytes)> ReadReceiptAsync(string path, ArrayBufferWriter<byte> buffer,
        long remainingBytes, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        // FileSystemInfo reports missing entries as -1 and propagates errors reading attributes.
        if (new FileInfo(path).Attributes == (FileAttributes)(-1))
        {
            return default;
        }
        try
        {
            var (time, bytes) = await ReadJsonAsync(path, InboxJsonContext.Default.DateTimeOffset, buffer,
                remainingBytes, cancellationToken).ConfigureAwait(false);
            if (time.Offset != TimeSpan.Zero)
            {
                throw new InvalidDataException("A read receipt must contain UTC time.");
            }
            return (time, bytes);
        }
        catch (FileNotFoundException)
        {
            return default;
        }
    }

    private async ValueTask<(T? Value, int Bytes)> ReadJsonAsync<T>(string path, JsonTypeInfo<T> typeInfo,
        ArrayBufferWriter<byte> buffer, long remainingBytes, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        buffer.ResetWrittenCount();
        await using (var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete,
            bufferSize: 1, FileOptions.Asynchronous | FileOptions.SequentialScan))
        {
            long length = input.Length;
            if (length > Math.Min(_options.MaximumNotificationBytes, remainingBytes))
            {
                throw new InvalidDataException("Inbox data exceeds its encoded byte budget.");
            }
            var memory = buffer.GetMemory(Math.Max(1, (int)length));
            var data = memory[..(int)length];
            await input.ReadExactlyAsync(data, cancellationToken).ConfigureAwait(false);
            // Published files are immutable. EOF leaves data intact; any extra byte invalidates this read.
            if (await input.ReadAsync(memory[..1], cancellationToken).ConfigureAwait(false) != 0)
            {
                throw new InvalidDataException("The published inbox file changed while being read.");
            }
            buffer.Advance(data.Length);
        }
        return (JsonSerializer.Deserialize(buffer.WrittenSpan, typeInfo), buffer.WrittenCount);
    }

    private string OwnerDirectory(string owner)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(owner);
        if (owner.Length > 256)
        {
            throw new ArgumentException("The owner identifier is too long.", nameof(owner));
        }

        return Path.Combine(_directory, Convert.ToHexStringLower(SHA256.HashData(StrictUtf8.GetBytes(owner))));
    }

    private static void ValidateNotificationKey(string id)
    {
        StoredFileKey.Validate(id);
        if (!id.EndsWith(".json", StringComparison.Ordinal))
        {
            throw new ArgumentException("Use a notification JSON key.", nameof(id));
        }
    }

    private readonly record struct CursorPosition(DateTimeOffset CreatedAtUtc, string Id);

    private static string CreateCursor(string ownerHash, InboxNotification last)
        => $"1-{ownerHash}-{last.CreatedAtUtc.UtcTicks:x16}-{last.Id}";

    private static CursorPosition ParseCursor(string cursor, string ownerHash)
    {
        // A version 1 cursor is ASCII and shorter than 128 characters, regardless of the owner name.
        if (cursor.Length > 128)
        {
            throw new ArgumentException("Invalid inbox cursor.", nameof(cursor));
        }
        var fields = cursor.Split('-', 4);
        if (fields.Length != 4 || fields[0] != "1" || fields[1] != ownerHash || fields[2].Length != 16
            || !long.TryParse(fields[2], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out long ticks)
            || ticks < DateTime.MinValue.Ticks || ticks > DateTime.MaxValue.Ticks)
        {
            throw new ArgumentException("Invalid inbox cursor for this owner.", nameof(cursor));
        }
        ValidateNotificationKey(fields[3]);
        return new(new DateTimeOffset(ticks, TimeSpan.Zero), fields[3]);
    }

    private static string ReceiptKey(string id) => id[..32] + ".read";

    private static void ValidateContent(string subject, string body, string? actionPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(subject);
        ArgumentNullException.ThrowIfNull(body);
        if (subject.Length > 200 || body.Length > 16_000 || subject.Any(char.IsControl)
            || actionPath is not null && (actionPath.Length > 2048 || !actionPath.StartsWith('/')
                || actionPath.StartsWith("//", StringComparison.Ordinal) || actionPath.Contains('\\') || actionPath.Any(char.IsControl)))
        {
            throw new ArgumentException("Use a bounded plain-text subject/body and optional application-absolute action path.");
        }

        StrictUtf8.GetByteCount(subject);
        StrictUtf8.GetByteCount(body);
        if (actionPath is not null)
        {
            StrictUtf8.GetByteCount(actionPath);
        }
    }
}

[JsonSerializable(typeof(InboxNotification))]
[JsonSerializable(typeof(DateTimeOffset))]
internal sealed partial class InboxJsonContext : JsonSerializerContext;
