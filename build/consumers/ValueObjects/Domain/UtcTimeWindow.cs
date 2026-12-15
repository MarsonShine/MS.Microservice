using System;
using MS.Microservice.ValueObjects;

namespace ValueObjectExamples;

[ValueObject(nameof(Start), nameof(End))]
public sealed partial class UtcTimeWindow
{
    public DateTimeOffset Start
    {
        get;
    }
    public DateTimeOffset End
    {
        get;
    }
    public TimeSpan Duration => End - Start;

    private static string? NormalizeAndValidate(ref DateTimeOffset start, ref DateTimeOffset end)
    {
        start = start.ToUniversalTime();
        end = end.ToUniversalTime();
        return start < end ? null : "Start must be earlier than End.";
    }
}
