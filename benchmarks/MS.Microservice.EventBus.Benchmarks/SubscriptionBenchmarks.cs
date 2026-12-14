using BenchmarkDotNet.Attributes;
using MS.Microservice.EventBus;
using MS.Microservice.EventBus.Abstractions;
using MS.Microservice.EventBus.Events;

[MemoryDiagnoser]
public class SubscriptionBenchmarks
{
    private const int Writes = 4_096;
    private const int Lookups = 65_536;
    private const int Workers = 4;
    private readonly ParallelOptions _parallel = new() { MaxDegreeOfParallelism = Workers };
    private readonly InMemoryEventBusSubscriptionsManager _empty = new();
    private readonly InMemoryEventBusSubscriptionsManager _resident = new();
    private readonly InMemoryEventBusSubscriptionsManager _several = new();
    private readonly string _hitKey = new(nameof(OrderPlaced).AsSpan());
    private readonly string _missKey = new(nameof(OrderShipped).AsSpan());
    private readonly (Type Type, string Key, Action<InMemoryEventBusSubscriptionsManager> Register)[] _events =
    [
        EventName<OrderPlaced>(),
        EventName<OrderShipped>(),
        EventName<OrderPaid>(),
        EventName<OrderCancelled>(),
        EventName<OrderInvoiced>(),
        EventName<OrderPacked>(),
        EventName<OrderDelivered>(),
        EventName<OrderRefunded>()
    ];
    private Action[] _churn = [];

    private static (Type, string, Action<InMemoryEventBusSubscriptionsManager>) EventName<TEvent>()
        where TEvent : IntegrationEvent
        => (typeof(TEvent), new string(typeof(TEvent).Name.AsSpan()), manager => manager.AddSubscription<TEvent, AnyOrderHandler>());

    [GlobalSetup]
    public void PrepareAndCheck()
    {
        _resident.AddSubscription<OrderPlaced, OrderHandler<int>>();
        foreach (var entry in _events)
        {
            entry.Register(_several);
        }
        _churn = [Churn<byte>, Churn<short>, Churn<int>, Churn<long>];

        Check(NewManager().GetEventTypeByName(_hitKey) is null);
        Check(NewManagerAndFirstSubscription().GetEventTypeByName(_hitKey) == typeof(OrderPlaced));
        var pair = NewManagerAndTwoSubscriptions();
        pair.RemoveSubscription<OrderPlaced, OrderHandler<int>>();
        Check(pair.GetEventTypeByName(_hitKey) == typeof(OrderPlaced));
        Check(GenericKey() == Lookups);
        AddRemoveOne();
        Check(_empty.GetEventTypeByName(_hitKey) is null);
        ChurnSecondHandler();
        Check(_resident.GetEventTypeByName(_hitKey) == typeof(OrderPlaced));
        AddRemoveTwo();
        Check(_empty.GetEventTypeByName(_hitKey) is null);
        AddRemoveEight();
        Check(_empty.GetEventTypeByName(_hitKey) is null);
        RegisterEightNamesAndClear();
        Check(_events.All(entry => _empty.GetEventTypeByName(entry.Key) is null));
        Check(LookupHit() == Lookups && LookupMiss() == Lookups);
        Check(FourReaders() == Workers * Lookups);
        Check(ThreeReadersAndWriter() == 3 * Lookups && _resident.GetEventTypeByName(_missKey) is null);
        Check(FourReadersEightNames() == Workers * Lookups);
        FourWriters();
        _several.RemoveSubscription<OrderPlaced, AnyOrderHandler>();
        Check(_several.GetEventTypeByName(_hitKey) is null);
        _several.AddSubscription<OrderPlaced, AnyOrderHandler>();
    }

    private static void Check(bool valid, [System.Runtime.CompilerServices.CallerArgumentExpression(nameof(valid))] string? expression = null)
    {
        if (!valid)
        {
            throw new InvalidOperationException(expression);
        }
    }

    [Benchmark(OperationsPerInvoke = Writes)]
    public InMemoryEventBusSubscriptionsManager NewManager()
    {
        InMemoryEventBusSubscriptionsManager manager;
        int i = 0;
        do
        {
            manager = new();
            GC.KeepAlive(manager);
        }
        while (++i < Writes);
        return manager;
    }

    [Benchmark(OperationsPerInvoke = Writes)]
    public InMemoryEventBusSubscriptionsManager NewManagerAndFirstSubscription()
    {
        InMemoryEventBusSubscriptionsManager manager;
        int i = 0;
        do
        {
            manager = new();
            manager.AddSubscription<OrderPlaced, OrderHandler<int>>();
        }
        while (++i < Writes);
        return manager;
    }

    [Benchmark(OperationsPerInvoke = Writes)]
    public InMemoryEventBusSubscriptionsManager NewManagerAndTwoSubscriptions()
    {
        InMemoryEventBusSubscriptionsManager manager;
        int i = 0;
        do
        {
            manager = new();
            manager.AddSubscription<OrderPlaced, OrderHandler<int>>();
            manager.AddSubscription<OrderPlaced, OrderHandler<long>>();
        }
        while (++i < Writes);
        return manager;
    }

    [Benchmark(OperationsPerInvoke = Lookups)]
    public int GenericKey()
    {
        int matches = 0;
        for (int i = 0; i < Lookups; i++)
        {
            if (_empty.GetEventKey<OrderPlaced>() == nameof(OrderPlaced))
            {
                matches++;
            }
        }
        return matches;
    }

    [Benchmark(OperationsPerInvoke = Writes)]
    public void AddRemoveOne()
    {
        for (int i = 0; i < Writes; i++)
        {
            _empty.AddSubscription<OrderPlaced, OrderHandler<int>>();
            _empty.RemoveSubscription<OrderPlaced, OrderHandler<int>>();
        }
    }

    [Benchmark(OperationsPerInvoke = Writes)]
    public void ChurnSecondHandler()
    {
        for (int i = 0; i < Writes; i++)
        {
            _resident.AddSubscription<OrderPlaced, OrderHandler<long>>();
            _resident.RemoveSubscription<OrderPlaced, OrderHandler<long>>();
        }
    }

    [Benchmark(OperationsPerInvoke = Writes)]
    public void AddRemoveTwo()
    {
        for (int i = 0; i < Writes; i++)
        {
            _empty.AddSubscription<OrderPlaced, OrderHandler<int>>();
            _empty.AddSubscription<OrderPlaced, OrderHandler<long>>();
            _empty.RemoveSubscription<OrderPlaced, OrderHandler<int>>();
            _empty.RemoveSubscription<OrderPlaced, OrderHandler<long>>();
        }
    }

    [Benchmark(OperationsPerInvoke = Writes)]
    public void AddRemoveEight()
    {
        for (int i = 0; i < Writes; i++)
        {
            _empty.AddSubscription<OrderPlaced, OrderHandler<byte>>();
            _empty.AddSubscription<OrderPlaced, OrderHandler<short>>();
            _empty.AddSubscription<OrderPlaced, OrderHandler<int>>();
            _empty.AddSubscription<OrderPlaced, OrderHandler<long>>();
            _empty.AddSubscription<OrderPlaced, OrderHandler<float>>();
            _empty.AddSubscription<OrderPlaced, OrderHandler<double>>();
            _empty.AddSubscription<OrderPlaced, OrderHandler<decimal>>();
            _empty.AddSubscription<OrderPlaced, OrderHandler<string>>();
            _empty.RemoveSubscription<OrderPlaced, OrderHandler<byte>>();
            _empty.RemoveSubscription<OrderPlaced, OrderHandler<short>>();
            _empty.RemoveSubscription<OrderPlaced, OrderHandler<int>>();
            _empty.RemoveSubscription<OrderPlaced, OrderHandler<long>>();
            _empty.RemoveSubscription<OrderPlaced, OrderHandler<float>>();
            _empty.RemoveSubscription<OrderPlaced, OrderHandler<double>>();
            _empty.RemoveSubscription<OrderPlaced, OrderHandler<decimal>>();
            _empty.RemoveSubscription<OrderPlaced, OrderHandler<string>>();
        }
    }

    [Benchmark(OperationsPerInvoke = Writes)]
    public void RegisterEightNamesAndClear()
    {
        for (int i = 0; i < Writes; i++)
        {
            foreach (var entry in _events)
            {
                entry.Register(_empty);
            }
            _empty.Clear();
        }
    }

    [Benchmark(OperationsPerInvoke = Lookups)]
    public int LookupHit() => CountMatches(_hitKey, typeof(OrderPlaced));

    [Benchmark(OperationsPerInvoke = Lookups)]
    public int LookupMiss() => CountMatches(_missKey, null);

    private int CountMatches(string key, Type? expected)
    {
        int matches = 0;
        for (int i = 0; i < Lookups; i++)
        {
            if (_resident.GetEventTypeByName(key) == expected)
            {
                matches++;
            }
        }
        return matches;
    }

    [Benchmark(OperationsPerInvoke = Workers * Lookups)]
    public int FourReaders()
    {
        int hits = 0;
        Parallel.For(0, Workers, _parallel, _ => Interlocked.Add(ref hits, CountMatches(_hitKey, typeof(OrderPlaced))));
        return hits;
    }

    [Benchmark(OperationsPerInvoke = 3 * Lookups + 2 * Writes)]
    public int ThreeReadersAndWriter()
    {
        int hits = 0;
        Parallel.For(0, Workers, _parallel, worker =>
        {
            if (worker == 0)
            {
                for (int i = 0; i < Writes; i++)
                {
                    _resident.AddSubscription<OrderShipped, ShippingHandler>();
                    _resident.RemoveSubscription<OrderShipped, ShippingHandler>();
                }
            }
            else
            {
                Interlocked.Add(ref hits, CountMatches(_hitKey, typeof(OrderPlaced)));
            }
        });
        return hits;
    }

    [Benchmark(OperationsPerInvoke = Workers * Lookups)]
    public int FourReadersEightNames()
    {
        int matches = 0;
        Parallel.For(0, Workers, _parallel, worker =>
        {
            int local = 0;
            for (int i = 0; i < Lookups; i++)
            {
                var entry = _events[(i + worker) % _events.Length];
                if (_several.GetEventTypeByName(entry.Key) == entry.Type)
                {
                    local++;
                }
            }
            Interlocked.Add(ref matches, local);
        });
        return matches;
    }

    [Benchmark(OperationsPerInvoke = Workers * Writes * 2)]
    public void FourWriters() => Parallel.For(0, Workers, _parallel, worker => _churn[worker]());

    private void Churn<T>()
    {
        for (int i = 0; i < Writes; i++)
        {
            _several.AddSubscription<OrderPlaced, OrderHandler<T>>();
            _several.RemoveSubscription<OrderPlaced, OrderHandler<T>>();
        }
    }

    private sealed class OrderPlaced : IntegrationEvent;
    private sealed class OrderShipped : IntegrationEvent;
    private sealed class OrderPaid : IntegrationEvent;
    private sealed class OrderCancelled : IntegrationEvent;
    private sealed class OrderInvoiced : IntegrationEvent;
    private sealed class OrderPacked : IntegrationEvent;
    private sealed class OrderDelivered : IntegrationEvent;
    private sealed class OrderRefunded : IntegrationEvent;

    private sealed class AnyOrderHandler : IIntegrationEventHandler<IntegrationEvent>
    {
        public Task Handle(IntegrationEvent @event) => Task.CompletedTask;
    }

    private sealed class OrderHandler<T> : IIntegrationEventHandler<OrderPlaced>
    {
        public Task Handle(OrderPlaced @event) => Task.CompletedTask;
    }

    private sealed class ShippingHandler : IIntegrationEventHandler<OrderShipped>
    {
        public Task Handle(OrderShipped @event) => Task.CompletedTask;
    }
}
