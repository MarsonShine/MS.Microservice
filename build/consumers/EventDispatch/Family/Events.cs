using MS.Microservice.EventDispatch;

namespace @event.变更;

[EventFamily(typeof(First), typeof(Second), typeof(Third), typeof(Fourth), typeof(Fifth))]
public abstract record Event;

public sealed record First : Event;
public sealed record Second : Event;
public sealed record Third : Event;
public sealed record Fourth : Event;
public sealed record Fifth : Event;
public sealed record Sixth : Event;
