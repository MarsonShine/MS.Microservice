using Microsoft.Extensions.Localization;
using MS.Microservice.AspNetCore;
using MS.Microservice.Localization.AspNetCore;
using MS.Microservice.Reference.Web.Localization.Orders;
using MS.Microservice.Reference.Application;
using MS.Microservice.Reference.Web.HttpIdempotency;

namespace MS.Microservice.Reference.Web;

internal static class OrderEndpoints
{
    public static void Map(IEndpointRouteBuilder app)
    {
        var orders = app.MapGroup("/orders").RequireAuthorization();
        orders.MapPost("", async (CreateOrder request, OrderService service, HttpContext http,
            ExternalIdentityOptions identity, IStringLocalizer<OrderResource> resources, CancellationToken token) =>
        {
            var result = await service.CreateWithReasonAsync(request, ReferenceActor.From(http.User, identity), token);
            return result.Match<IResult>(
                failure => LocalizedErrorResults.ToProblem(failure.Error, resources,
                    OrderResource.KeyFor(failure.Reason), failure.Arguments),
                order => Results.Created($"/api/v1/orders/{order.Id}", order));
        }).RequireHttpIdempotency("orders.create");
        orders.MapGet("/{id:guid}", async (Guid id, IOrderRepository repository, HttpContext http,
            ExternalIdentityOptions identity, CancellationToken token) =>
            await repository.GetAsync(id, ReferenceActor.From(http.User, identity), token) is { } order
                ? Results.Ok(OrderView.From(order)) : Results.NotFound());
    }
}
