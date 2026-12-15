using BenchmarkDotNet.Attributes;
using MS.Microservice.Threading;

[MemoryDiagnoser]
public class BatchBenchmarks
{
    [Params(0, 1, 512)]
    public int Size
    {
        get; set;
    }
    private int[] _items = [];

    [GlobalSetup]
    public void PrepareAndCheck()
    {
        _items = Enumerable.Range(0, Size).ToArray();
        Verify(CollectReady(), Size);
    }

    [Benchmark]
    public IReadOnlyList<BatchItemResult<int>> CollectReady()
        => BatchProcessing.CollectAsync<int, int>(_items, static (item, _) => ValueTask.FromResult(item * 2), 4)
            .GetAwaiter().GetResult();

    internal static void Verify(IReadOnlyList<BatchItemResult<int>> results, int count)
    {
        if (results.Count != count)
        {
            throw new InvalidOperationException("Incorrect batch length.");
        }
        for (int i = 0; i < count; i++)
        {
            var item = results[i];
            if (item.Index != i || !item.IsSuccess || item.Value != i * 2)
            {
                throw new InvalidOperationException($"Incorrect result at index {i}.");
            }
        }
    }
}

[MemoryDiagnoser]
public class YieldingBatchBenchmarks
{
    private readonly int[] _items = Enumerable.Range(0, 64).ToArray();

    [GlobalSetup]
    public void Check() => BatchBenchmarks.Verify(CollectYielding(), _items.Length);

    [Benchmark]
    public IReadOnlyList<BatchItemResult<int>> CollectYielding()
        => BatchProcessing.CollectAsync<int, int>(_items, static async (item, _) =>
        {
            await Task.Yield();
            return item * 2;
        }, 4).GetAwaiter().GetResult();
}

[MemoryDiagnoser]
public class SingleflightBenchmarks
{
    private static readonly Task<int> Ready = Task.FromResult(42);
    private static readonly Func<Task<int>> Completed = () => Ready;
    private readonly SingleflightManager _manager = new();
    private readonly CancellationTokenSource _callerLifetime = new();

    [GlobalSetup]
    public void Check()
    {
        if (ReadyOwner() != 42 || !ShareFollowers() || !ShareCancellableFollowers() || !CancelOneFollower())
        {
            throw new InvalidOperationException("Singleflight returned an unexpected result.");
        }
    }

    [GlobalCleanup]
    public void DisposeCallerLifetime() => _callerLifetime.Dispose();

    [Benchmark]
    public int ReadyOwner() => _manager.ExecuteOnceAsync("key", Completed).GetAwaiter().GetResult();

    [Benchmark]
    public bool ShareFollowers() => Share(cancelWaiter: false);

    [Benchmark]
    public bool ShareCancellableFollowers() => Share(cancelWaiter: false, _callerLifetime.Token);

    [Benchmark]
    public bool CancelOneFollower() => Share(cancelWaiter: true);

    private bool Share(bool cancelWaiter, CancellationToken followerToken = default)
    {
        var gate = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var owner = _manager.ExecuteOnceAsync("key", () => gate.Task);
        using var cancellation = cancelWaiter ? new CancellationTokenSource() : null;
        var followers = new Task<int>[64];
        for (int i = 0; i < followers.Length; i++)
        {
            var token = i == 0 && cancellation is not null ? cancellation.Token : followerToken;
            followers[i] = _manager.ExecuteOnceAsync<int>("key", static () => throw new InvalidOperationException("Duplicate factory."), token);
        }
        if (cancellation is not null)
        {
            cancellation.Cancel();
            ((Task)followers[0]).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing).GetAwaiter().GetResult();
        }
        gate.SetResult(42);
        bool correct = owner.GetAwaiter().GetResult() == 42;
        for (int i = 0; i < followers.Length; i++)
        {
            if (i == 0 && cancelWaiter)
            {
                correct &= followers[i].IsCanceled;
            }
            else
            {
                correct &= followers[i].GetAwaiter().GetResult() == 42;
            }
        }
        return correct;
    }
}
