using MS.Microservice.Core.Extension;
using MS.Microservice.Core.Functional;
using Xunit;

namespace MS.Microservice.Core.Tests.Functional;

public class AsyncCancellationTests
{
    [Fact]
    public async Task WrappersPropagateCancellationWithOriginalToken()
    {
        using var stop = new CancellationTokenSource();
        stop.Cancel();
        var token = stop.Token;
        Task<int> Canceled() => Task.FromCanceled<int>(token);
        Task Throw() => throw new OperationCanceledException(token);

        Task[] operations =
        [
            EitherExtensions.TryAsync(Canceled), ExceptionalExtensions.TryAsync(Canceled), ResultExtensions.TryAsync(Canceled),
            EitherExtensions.TryAsync(Throw), ExceptionalExtensions.TryAsync(Throw), ResultExtensions.TryAsync(Throw)
        ];
        foreach (var operation in operations)
        {
            var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => operation);
            Assert.Equal(token, error.CancellationToken);
            Assert.True(operation.IsCanceled);
        }
    }
}
