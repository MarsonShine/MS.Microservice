using MS.Microservice.Reference.Domain;

namespace MS.Microservice.Reference.Web.Localization.Orders;

internal sealed class OrderResource
{
    internal static string? KeyFor(string? reason) => reason switch
    {
        OrderValidationException.SkuLength => "SkuLength",
        OrderValidationException.Quantity => "Quantity",
        OrderValidationException.Owner => "Owner",
        OrderValidationException.CreationTime => "CreationTime",
        _ => null
    };
}
