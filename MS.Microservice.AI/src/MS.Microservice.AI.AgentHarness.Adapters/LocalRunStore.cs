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

    /// <summary>按运行键独占文件，比较版本后用一次替换同时发布快照与事件。版本冲突返回 false。</summary>
    /// <remarks>仅用于共享同一目录的离线进程。目录须允许读写锁文件，等待超出重试次数时抛出 I/O 异常。</remarks>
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
            // 旧版读者可能仍持有允许删除的句柄。Windows 上用 Replace 发布新版本，让读者继续读完旧文件。
            File.Replace(temp, path, null);
        }

        return true;
    }

    private string PathFor(RunKey key) => Path.Combine(directory, key.StorageId() + ".json");

    private async ValueTask<RunFile?> ReadRunAsync(RunKey key, CancellationToken token)
    {
        var path = PathFor(key);
        // 同一运行的读者关闭快照后再让写者替换文件，其他运行使用各自的锁。
        await using var lease = await LockAsync(path + ".lock", token).ConfigureAwait(false);
        return await ReadLockedAsync(path, token).ConfigureAwait(false);
    }

    // 调用方已持有运行锁。提交时必须在同一把锁内读取并检查旧版本，不能重复申请。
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

    // 锁文件独立于会被替换的快照。同一运行的读写只在共享冲突时有限等待，取消和其他错误直接传给宿主。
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
