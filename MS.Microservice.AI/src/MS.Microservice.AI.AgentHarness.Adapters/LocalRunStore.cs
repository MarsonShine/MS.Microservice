using System.Collections.Immutable;
using System.Text.Json;
using MS.Microservice.AI.AgentHarness.Abstractions;

namespace MS.Microservice.AI.AgentHarness.Adapters;

/// <summary>供离线示例使用。每个运行单独占用一个文件，目录应只允许当前宿主访问。多机部署请使用数据库存储。</summary>
public sealed class LocalRunStore : IRunStore
{
    private readonly string directory;

    public LocalRunStore(string directory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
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
    /// <remarks>版本冲突时返回 false。目录必须允许读写锁文件，多次尝试后仍拿不到锁会抛出 <see cref="IOException"/>。</remarks>
    public async ValueTask<bool> TryCommitAsync(RunKey key, long expectedVersion, StoredRun next,
        RunEvent entry, CancellationToken token)
    {
        if (next.Version != checked(expectedVersion + 1) || entry.Version != next.Version)
        {
            throw new ArgumentException("快照与事件必须同时递增一个版本。");
        }

        var path = PathFor(key);
        await using var lease = await LockAsync(path + ".lock", token).ConfigureAwait(false);
        var previous = await ReadLockedAsync(path, token).ConfigureAwait(false);
        if ((previous?.State.Version ?? 0) != expectedVersion)
        {
            return false;
        }

        var file = new RunFile(next, (previous?.Events ?? []).Add(entry));
        // 在同一目录写完再替换。进程中断后，读者只能看到上一次或这一次的完整版本。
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
            // 旧版进程可能还开着快照文件。即使它允许删除，Windows 也可能拒绝覆盖。
            // 用 File.Replace 替换后，已打开的句柄仍能读完旧内容。
            File.Replace(temp, path, null);
        }

        return true;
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
