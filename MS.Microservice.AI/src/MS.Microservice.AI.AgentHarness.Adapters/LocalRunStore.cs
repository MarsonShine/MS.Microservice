using System.Collections.Immutable;
using System.Text.Json;
using MS.Microservice.AI.AgentHarness.Abstractions;

namespace MS.Microservice.AI.AgentHarness.Adapters;

/// <summary>供离线示例使用。每个运行单独占用一个文件，目录应只允许当前宿主访问。多机部署请使用数据库存储。</summary>
public sealed class LocalRunStore : IRunStore
{
    private const int UnableToRemoveReplacedHResult = unchecked((int)0x80070497);
    private static readonly int[] ReplaceDelaysMs = [20, 50, 100];
    private readonly string directory;
    private readonly Action<string, string> replace;

    public LocalRunStore(string directory) : this(directory, static (temp, path) => File.Replace(temp, path, null))
    {
    }

    internal LocalRunStore(string directory, Action<string, string> replace)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        this.replace = replace;
        this.directory = Directory.CreateDirectory(directory).FullName;
    }

    public async ValueTask<StoredRun?> ReadAsync(RunKey key, CancellationToken token) =>
        (await ReadRunAsync(key, token).ConfigureAwait(false))?.State;

    public async ValueTask<ImmutableArray<RunEvent>> ReadEventsAsync(RunKey key, long throughVersion, CancellationToken token)
    {
        var file = await ReadRunAsync(key, token).ConfigureAwait(false);
        return file is null ? [] : [.. file.Events.Where(entry => entry.Version <= throughVersion)];
    }

    /// <summary>在版本匹配时，将快照和事件一起写入该任务的文件。</summary>
    /// <remarks>版本冲突时返回 false。目录必须允许读写锁文件。Windows 暂时无法删除旧快照时最多重试三次。
    /// 等待锁或重试替换后仍未成功时，抛出最后一次的 <see cref="IOException"/>。</remarks>
    public async ValueTask<bool> TryCommitAsync(RunKey key, long expectedVersion, StoredRun next,
        RunEvent entry, CancellationToken token)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(next.WorkflowVersion);
        if (next.Version != checked(expectedVersion + 1) || entry.Version != next.Version)
        {
            throw new ArgumentException("快照与事件必须同时递增一个版本。");
        }

        var path = PathFor(key);
        await using var lease = await LockAsync(path + ".lock", token).ConfigureAwait(false);
        var previous = await ReadLockedAsync(path, token).ConfigureAwait(false);
        if ((previous?.State.Version ?? 0) != expectedVersion ||
            previous is not null && previous.State.WorkflowVersion != next.WorkflowVersion)
        {
            return false;
        }

        var file = new RunFile(next, (previous?.Events ?? []).Add(entry));
        // 先在同一目录写完临时文件，避免序列化失败或取消时截断旧快照。
        var temp = path + ".tmp";
        await using (var output = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            await JsonSerializer.SerializeAsync(output, file, cancellationToken: token).ConfigureAwait(false);
            output.Flush(flushToDisk: true);
        }

        token.ThrowIfCancellationRequested();
        if (previous is null)
        {
            File.Move(temp, path);
        }
        else
        {
            // 旧版读者可能还开着文件。用 File.Replace 让它继续读完旧快照。
            await ReplaceSnapshotAsync(temp, path, next.Version, token).ConfigureAwait(false);
        }

        return true;
    }

    // Windows 错误 1175 表示旧文件未能删除，两个文件仍在原位。持锁等待，避免其他提交改写临时文件。
    // 1176、1177 等错误可能已经改变文件名，不能用原路径再试。
    private async Task ReplaceSnapshotAsync(string temp, string path, long version, CancellationToken token)
    {
        for (var attempt = 0; ; attempt++)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                replace(temp, path);
                return;
            }
            catch (IOException error)
            {
                if (error.HResult != UnableToRemoveReplacedHResult || attempt >= ReplaceDelaysMs.Length)
                {
                    error.Data["SnapshotVersion"] = version;
                    error.Data["ReplaceAttempts"] = attempt + 1;
                    throw;
                }

                await Task.Delay(ReplaceDelaysMs[attempt], token).ConfigureAwait(false);
            }
        }
    }

    private string PathFor(RunKey key) => Path.Combine(directory, key.StorageId() + ".json");

    private async ValueTask<RunFile?> ReadRunAsync(RunKey key, CancellationToken token)
    {
        var path = PathFor(key);
        // Windows 可能拒绝替换尚未读完的文件。同一任务的读写共用一把锁，其他任务不受影响。
        await using var lease = await LockAsync(path + ".lock", token).ConfigureAwait(false);
        return await ReadLockedAsync(path, token).ConfigureAwait(false);
    }

    // 提交时已经持有这把锁。这里若再申请一次，就会等自己释放锁。
    private static async ValueTask<RunFile?> ReadLockedAsync(string path, CancellationToken token)
    {
        try
        {
            await using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            return await JsonSerializer.DeserializeAsync<RunFile>(input, cancellationToken: token).ConfigureAwait(false)
                ?? throw new InvalidDataException("运行文件缺少快照。");
        }
        catch (FileNotFoundException)
        {
            return null;
        }
    }

    // 快照会被整个替换，所以锁要放在单独的文件里。只有文件被占用时才重试，取消或其他错误直接交给调用方处理。
    private static async ValueTask<FileStream> LockAsync(string path, CancellationToken token)
    {
        for (var attempt = 0; ; attempt++)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                return new FileStream(path, FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
            }
            catch (IOException ex) when (attempt < 100 && (ex.HResult & 0xffff) is 32 or 11)
            {
                await Task.Delay(20, token).ConfigureAwait(false);
            }
        }
    }

    private sealed record RunFile(StoredRun State, ImmutableArray<RunEvent> Events);
}
