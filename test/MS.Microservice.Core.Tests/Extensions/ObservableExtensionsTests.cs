using System.Reactive.Linq;
using System.Reactive.Subjects;
using MS.Microservice.Core.Extension;
using Xunit;

namespace MS.Microservice.Core.Tests.Extensions;

public sealed class ObservableExtensionsTests
{
    [Fact]
    public void ColdSourceIsSubscribedOncePerObserverAndStartsFresh()
    {
        var subscriptions = 0;
        var pairs = Observable.Defer(() =>
        {
            subscriptions++;
            return Observable.Range(1, 3);
        }).PairWithPrevious();

        for (int i = 1; i <= 2; i++)
        {
            var values = new List<(int, int)>();
            using var subscription = pairs.Subscribe(pair =>
            {
                Assert.Equal(pair.Current, pair.Curent);
                values.Add((pair.Previous, pair.Current));
            });
            Assert.Equal([(1, 2), (2, 3)], values);
            Assert.Equal(i, subscriptions);
        }
    }

    [Fact]
    public void HotSourcePreservesNullsAndForwardsErrorsWithoutAnExtraPair()
    {
        using var source = new Subject<string?>();
        var values = new List<(string?, string?)>();
        Exception? error = null;
        using var subscription = source.PairWithPrevious().Subscribe(values.Add, e => error = e);
        source.OnNext(null);
        Assert.Empty(values);
        source.OnNext("next");
        var failure = new InvalidOperationException();
        source.OnError(failure);
        Assert.Equal((null, "next"), Assert.Single(values));
        Assert.Same(failure, error);
    }
}
