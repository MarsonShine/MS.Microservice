using System;
using System.Collections.Generic;
using ValueObjectExamples;

var start = DateTimeOffset.UnixEpoch.ToOffset(TimeSpan.FromHours(8));
var end = start.AddHours(1);
if (!UtcTimeWindow.TryCreate(start, end, out var window, out var error))
{
    throw new InvalidOperationException(error);
}
var keys = new HashSet<UtcTimeWindow> { window };
if (window.Start.Offset != TimeSpan.Zero || !keys.Contains(UtcTimeWindow.Create(start.ToUniversalTime(), end)))
{
    throw new InvalidOperationException("The packed domain type lost its normalized value or hash semantics.");
}
if (UtcTimeWindow.TryCreate(end, start, out var invalid, out error) || invalid is not null || error.Length == 0)
{
    throw new InvalidOperationException("The packed domain type accepted a reversed interval.");
}
Console.WriteLine("UtcTimeWindow factories and value equality passed across assemblies.");

var range = ByteRange.Create(2, 10);
if (range.Start != 2 || range.End != 10 || range != ByteRange.Create(2, 10))
{
    throw new InvalidOperationException("Inferred components did not retain declaration order or equality.");
}
if (ByteRange.TryCreate(10, 2, out _, out _))
{
    throw new InvalidOperationException("The inferred factory accepted a reversed range.");
}
Console.WriteLine("ByteRange inferred component order and validation passed across assemblies.");
