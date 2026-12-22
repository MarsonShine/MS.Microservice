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
        (await ReadFileAsync(PathFor(key), token).ConfigureAwait(false))?.State;

    public async ValueTask<ImmutableArray<RunEvent>> ReadEventsAsync(RunKey key, long throughVersion, CancellationToken token)
    {
        var file = await ReadFileAsync(PathFor(key), token).ConfigureAwait(false);
        return file is null ? [] : [.. file.Events.Where(entry => entry.Version <= throughVersion)];
    }

    public async ValueTask<bool> TryCommitAsync(RunKey key, long expectedVersion, StoredRun next,
        RunEvent entry, CancellationToken token)
    {
        if (next.Version != checked(expectedVersion + 1) || entry.Version != next.Version)
        {
            throw new ArgumentException("快照与事件必须同时递增一个版本。");
        }

        var path = PathFor(key);
        await using var lease = await LockAsync(path + ".lock", token).ConfigureAwait(false);
        var previous = await ReadFileAsync(path, token).ConfigureAwait(false);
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
        File.Move(temp, path, overwrite: true);
        return true;
    }

    private string PathFor(RunKey key) => Path.Combine(directory, key.StorageId() + ".json");

    private static async ValueTask<RunFile?> ReadFileAsync(string path, CancellationToken token)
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
