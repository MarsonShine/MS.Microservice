using MS.Microservice.ValueObjects;

namespace MS.Microservice.Reference.Domain;

[ValueObject(nameof(Sku), nameof(Quantity))]
internal sealed partial class OrderLineSpec
{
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
        if (sku.Length is 0 or > 64)
        {
            return "SKU must contain 1..64 characters.";
        }

        return quantity < 1 ? "Quantity must be positive." : null;
    }
}
