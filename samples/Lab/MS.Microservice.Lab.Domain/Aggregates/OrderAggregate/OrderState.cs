using System.Collections.Immutable;

namespace MS.Microservice.Domain.Aggregates.OrderAggregate
{
    public sealed record OrderLineState(string ProductId, decimal UnitPrice, int Quantity)
    {
        public decimal Amount => UnitPrice * Quantity;
    }

    public sealed record OrderState(
        bool Exists,
        bool IsConfirmed,
        bool IsCancelled,
        string? CustomerId,
        string? Currency,
        ImmutableDictionary<string, OrderLineState> Lines,
        decimal TotalAmount,
        int Version)
    {
        /// <summary>记录创建订单的本地账号。旧事件和旧快照没有归属，只有订单管理员可访问。</summary>
        public int? OwnerId
        {
            get; init;
        }

        public static OrderState Initial => new(
            false,
            false,
            false,
            null,
            null,
            ImmutableDictionary<string, OrderLineState>.Empty,
            0m,
            0);
    }
}
