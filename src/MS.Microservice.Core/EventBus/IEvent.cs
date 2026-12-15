namespace MS.Microservice.Core.EventBus
{
    /// <summary>
    /// Legacy Core EventBus alias. New contracts should implement
    /// <see cref="Messaging.IIntegrationEvent" /> directly.
    /// </summary>
    [Obsolete("Use MS.Microservice.Core.Messaging.IIntegrationEvent as a marker, or derive from MS.Microservice.EventBus.Events.IntegrationEvent for in-process dispatch.")]
    public interface IEvent : Messaging.IIntegrationEvent
    {
    }
}
