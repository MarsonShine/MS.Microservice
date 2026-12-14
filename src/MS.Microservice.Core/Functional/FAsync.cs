namespace MS.Microservice.Core.Functional;

using MS.Microservice.Core.Common.Advance.Resilience;
using MS.Microservice.Core.Common.Advance.Resilience.RetryCondition;
using MS.Microservice.Core.Common.Advance.Resilience.RetryStrategy;

public static partial class F
{
    public static Task<T> Async<T>(T t) => Task.FromResult(t);

    #region Task<T> extensions
    extension<T>(Task<T> task)
    {
        public async Task<TResult> Map<TResult>(Func<T, TResult> f) => f(await task);

        public async Task<TResult> Bind<TResult>(Func<T, Task<TResult>> f) => await f(await task);

        public async Task<T> OrElse(Func<Task<T>> fallback)
        {
            try
            {
                return await task.ConfigureAwait(false);
            }
            catch when (task.IsFaulted)
            {
                return await fallback().ConfigureAwait(false);
            }
        }

        public Task<T> Recover(Func<Exception, T> fallback) =>
            task.Map(fallback, static value => value);

        /// <summary>
        /// 在成功和失败的情况下都会接受到一个函数来处理结果，成功时传入结果，失败时传入异常
        /// </summary>
        /// <param name="Faulted"></param>
        /// <param name="Completed"></param>
        /// <returns></returns>
        public async Task<TResult> Map<TResult>(Func<Exception, TResult> Faulted, Func<T, TResult> Completed)
        {
            T value;
            try
            {
                value = await task.ConfigureAwait(false);
            }
            catch when (task.IsFaulted)
            {
                // Preserve the full aggregate supplied to existing fault handlers.
                return Faulted(task.Exception!);
            }

            return Completed(value);
        }

        public Task<TResult> Select<TResult>(Func<T, TResult> map) =>
            task.Map(static error => throw error, map);
        public async Task<TResult> SelectMany<TResult>(Func<T, Task<TResult>> bind)
        {
            var value = await task.ConfigureAwait(false);
            return await bind(value).ConfigureAwait(false);
        }

        public async Task<TResult> SelectMany<TResult>(Func<Unit, Task<TResult>> bind)
        {
            await task.ConfigureAwait(false);
            return await bind(Unit.Default).ConfigureAwait(false);
        }
    }
    #endregion

    #region Task extensions
    extension(Task task)
    {
        public async Task<V> SelectMany<U, V>(
            Func<Unit, Task<U>> bind,
            Func<Unit, U, V> project)
        {
            await task.ConfigureAwait(false);
            var u = await bind(Unit.Default).ConfigureAwait(false);
            return project(Unit.Default, u);
        }

        public async Task<R> Select<R>(Func<Unit, R> map)
        {
            await task.ConfigureAwait(false);
            return map(Unit.Default);
        }
    }
    #endregion

    extension<T, R>(Task<Func<T, R>> f)
    {
        public async Task<R> Apply(Task<T> arg) => (await f)(await arg);
    }

    extension<T1, T2, R>(Task<Func<T1, T2, R>> f)
    {
        public Task<Func<T2, R>> Apply(Task<T1> arg) => f.Map(func => func.Curry()).Apply(arg);
    }

    public static async Task<T> Retry<T>(int retries, int delayMillis, Func<Task<T>> start)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(delayMillis);
        // Preserve the functional entry's uncapped, doubling delays rather than the strategy's default five-minute cap.
        var strategy = new ExponentialBackoffRetryStrategy(retries, TimeSpan.FromMilliseconds(delayMillis), maxDelay: TimeSpan.MaxValue);
        var executor = new RetryExecutor(strategy, new ExceptionTypeRetryCondition(typeof(Exception)));
        return await executor.ExecuteAsync(start).ConfigureAwait(false);
    }
}
