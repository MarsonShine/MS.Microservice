using System.Collections.Immutable;

namespace MS.Microservice.Core.EventBus
{
    [Obsolete("Register AddInMemoryEventBus() and resolve MS.Microservice.EventBus.Abstractions.IEventBus.")]
    public class EventBusManager : IEventBus
    {
        private readonly Lock _gate = new();
        private readonly Dictionary<Type, ImmutableList<object>> _eventHandlers = [];

        public async Task PublishAsync<TEvent>(TEvent evt)
            where TEvent : IEvent
        {
            foreach (var handler in GetEventHandlers<TEvent>())
            {
                var eventHandler = (IEventHandler<TEvent>)handler;
                await eventHandler.Handle(evt);
            }
        }

        public void Subscribe<TEvent, TEventHandler>(IEventHandler<TEvent> handler)
            where TEvent : IEvent
            where TEventHandler : IEventHandler<TEvent>
        {
            ArgumentNullException.ThrowIfNull(handler);
            var eventType = typeof(TEvent);
            lock (_gate)
            {
                var handlers = _eventHandlers.GetValueOrDefault(eventType) ?? ImmutableList<object>.Empty;
                _eventHandlers[eventType] = handlers.Add(handler);
            }
        }

        public void UnSubscribe<TEvent, THandler>(IEventHandler<TEvent> handler)
            where THandler : IEventHandler<TEvent>
            where TEvent : IEvent
        {
            var eventType = typeof(TEvent);
            lock (_gate)
            {
                if (_eventHandlers.TryGetValue(eventType, out var handlers))
                {
                    _eventHandlers[eventType] = handlers.Remove(handler);
                }
            }
        }

        public IReadOnlyCollection<object> GetEventHandlers<TEvent>() where TEvent : IEvent
        {
            lock (_gate)
            {
                return _eventHandlers.GetValueOrDefault(typeof(TEvent)) ?? ImmutableList<object>.Empty;
            }
        }
    }
}
