using MS.Microservice.Core.Functional;
using MS.Microservice.Messaging;
using MS.Microservice.Reference.Domain;
using static MS.Microservice.Core.Functional.F;

namespace MS.Microservice.Reference.Application;

public sealed class OrderService(IOrderRepository orders, IUnitOfWork unit, TimeProvider clock)
{
    public Task<Either<Error, OrderView>> CreateAsync(CreateOrder request, AuditActor actor,
        CancellationToken cancellationToken = default)
        => CreateWithReasonAsync(request, actor, cancellationToken).MapLeft(failure => failure.Error);

    /// <summary>创建订单，校验失败时返回规则标识和可公开的格式参数。</summary>
    public async Task<Either<ReferenceError, OrderView>> CreateWithReasonAsync(CreateOrder request, AuditActor actor,
        CancellationToken cancellationToken = default)
    {
        try
        {
            var order = Order.Create(request.Sku, request.Quantity, actor.Issuer, actor.Subject, clock.GetUtcNow());
            var result = await unit.ExecuteAsync<Outcome<OrderView>>(_ =>
            {
                orders.Add(order);
                return Task.FromResult<Outcome<OrderView>>(OrderView.From(order));
            }, cancellationToken);
            return result.ToEither("An order operation returned no result.");
        }
        catch (OrderValidationException exception)
        {
            return Left(new ReferenceError(Error.Validation(exception.Message), exception.Reason)
            {
                Arguments = exception.Arguments
            });
        }
    }
}
