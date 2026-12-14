using System.Threading.Tasks;

namespace MS.Microservice.Core.EventBus
{
    [Obsolete("Use MS.Microservice.EventBus.Abstractions.IEventBus from the MS.Microservice.EventBus package.")]
    public interface IEventBus
    {
        void Subscribe<TEvent, TEventHandler>(IEventHandler<TEvent> handler)
            where TEventHandler : IEventHandler<TEvent>
            where TEvent : IEvent;
        void UnSubscribe<TEvent, TEventHandler>(IEventHandler<TEvent> handler)
            where TEventHandler : IEventHandler<TEvent>
            where TEvent : IEvent;
        Task PublishAsync<TEvent>(TEvent evt) where TEvent : IEvent;
    }
}
