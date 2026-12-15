namespace ValueObjectExamples;

public sealed partial class ByteRange
{
    public int Start
    {
        get;
    }
    public static int MaximumEnd => int.MaxValue;
}
