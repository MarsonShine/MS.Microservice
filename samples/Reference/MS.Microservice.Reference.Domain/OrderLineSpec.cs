using MS.Microservice.ValueObjects;

namespace MS.Microservice.Reference.Domain;

[ValueObject(nameof(Sku), nameof(Quantity))]
internal sealed partial class OrderLineSpec
{
    internal const int MaxSkuLength = 64;

    public string Sku
    {
        get;
    }
    public int Quantity
    {
        get;
    }

    private static string? NormalizeAndValidate(ref string sku, ref int quantity)
    {
        sku = sku.Trim();
        if (sku.Length is 0 or > MaxSkuLength)
        {
            return OrderValidationException.SkuLength;
        }

        return quantity < 1 ? OrderValidationException.Quantity : null;
    }
}
