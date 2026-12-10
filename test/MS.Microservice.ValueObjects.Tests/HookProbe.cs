using System;
using MS.Microservice.ValueObjects;

namespace ValueObjectExamples;

[ValueObject(nameof(First), nameof(Second), nameof(Third), nameof(Fourth))]
internal sealed partial class HookProbe
{
    public string First { get; }
    public string Second { get; }
    public string Third { get; }
    public string Fourth { get; }

    private static string? NormalizeAndValidate(ref string first, ref string second, ref string third, ref string fourth)
    {
        if (first == "throw")
        {
            throw new InvalidOperationException("Hook failed.");
        }
        if (fourth == "clear")
        {
            fourth = null!;
        }
        return null;
    }
}
