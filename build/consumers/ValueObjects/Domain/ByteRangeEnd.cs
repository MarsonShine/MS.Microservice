using MS.Microservice.ValueObjects;

namespace ValueObjectExamples;

[ValueObject]
public sealed partial class ByteRange
{
    public int End
    {
        get;
    }

    private static string? NormalizeAndValidate(ref int start, ref int end)
        => start >= 0 && end >= start ? null : "Start and end must be nonnegative and ordered.";
}
