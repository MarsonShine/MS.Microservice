using MS.Microservice.Domain.Aggregates.OrderAggregate;
using MS.Microservice.Domain.EventSourcing;
using System;

namespace MS.Microservice.Infrastructure.EventSourcing.Orders
{
    public static class OrderReadModelProjection
    {
        private static readonly ProjectionHandler Handler = new();

        public static OrderReadModel Apply(OrderReadModel? current, EventEnvelope<OrderEvent> envelope)
        {
            ArgumentNullException.ThrowIfNull(envelope);

            var readModel = current ?? new OrderReadModel
            {
                OrderId = envelope.Data.OrderId.ToString("D"),
            };

            readModel = OrderEventDispatch.Apply(readModel, envelope.Data, Handler);
            readModel.Version = envelope.Version;
            readModel.UpdatedAt = envelope.CreatedAt;
            return readModel;
        }

        private sealed class ProjectionHandler : IOrderEventHandler<OrderReadModel>
        {
            public OrderReadModel Apply(OrderReadModel model, OrderCreated created)
            {
                model.OrderId = created.OrderId.ToString("D");
                model.CustomerId = created.CustomerId;
                model.Currency = created.Currency;
                model.Status = "Draft";
                return model;
            }

            public OrderReadModel Apply(OrderReadModel model, OrderItemAdded added)
            {
                model.ItemCount += added.Quantity;
                model.TotalAmount += added.UnitPrice * added.Quantity;
                return model;
            }

            public OrderReadModel Apply(OrderReadModel model, OrderItemRemoved removed)
            {
                model.ItemCount = Math.Max(0, model.ItemCount - removed.Quantity);
                model.TotalAmount = Math.Max(0m, model.TotalAmount - (removed.UnitPrice * removed.Quantity));
                return model;
            }

            public OrderReadModel Apply(OrderReadModel model, OrderConfirmed confirmed)
            {
                model.Status = "Confirmed";
                return model;
            }

            public OrderReadModel Apply(OrderReadModel model, OrderCancelled cancelled)
            {
                model.Status = "Cancelled";
                return model;
            }
        }
    }
}
