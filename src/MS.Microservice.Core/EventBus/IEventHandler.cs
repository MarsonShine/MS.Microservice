using System.Threading.Tasks;

namespace MS.Microservice.Core.EventBus
{
    [Obsolete("Use MS.Microservice.EventBus.Abstractions.IIntegrationEventHandler<TEvent> from the MS.Microservice.EventBus package.")]
    public interface IEventHandler<TEvent> where TEvent : IEvent
    {
        Task Handle(TEvent evt);
    }
}
