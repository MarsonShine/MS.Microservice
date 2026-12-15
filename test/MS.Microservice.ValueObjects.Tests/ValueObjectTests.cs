using ValueObjectExamples;
using Xunit;

namespace MS.Microservice.ValueObjects.Tests;

public sealed class ValueObjectTests
{
    [Fact]
    public void InfersComponentsAcrossDeclarationsInFileOrder()
    {
        var range = ByteRange.Create(2, 10);
        Assert.Equal((2, 10), (range.Start, range.End));
        Assert.Equal(range, ByteRange.Create(2, 10));
        Assert.NotEqual(range, ByteRange.Create(2, 11));
        Assert.NotEqual(range, ByteRange.Create(3, 10));
        Assert.False(ByteRange.TryCreate(10, 2, out var invalid, out _));
        Assert.Null(invalid);
    }

    [Fact]
    public void AdditionalEqualityInterfaceCoexistsWithValueEquality()
    {
        var day = new DateOnly(2026, 12, 10);
        var key = ScheduleKey.Create(day, null);
        Assert.True(((IEquatable<DateOnly>)key).Equals(day));
        Assert.Equal(key, ScheduleKey.Create(day, null));
        Assert.NotEqual(key, ScheduleKey.Create(day, TimeOnly.MinValue));
    }

    [Fact]
    public void EquivalentWindowsNormalizeAndMatchDictionaryKeys()
    {
        var start = DateTimeOffset.UnixEpoch.ToOffset(TimeSpan.FromHours(8));
        var end = start.AddHours(1);
        var window = UtcTimeWindow.Create(start, end);
        Assert.True(UtcTimeWindow.TryCreate(start.ToUniversalTime(), end.ToUniversalTime(), out var equivalent, out var error));
        Assert.Null(error);
        Assert.Equal(TimeSpan.Zero, window.Start.Offset);
        Assert.Equal(TimeSpan.Zero, window.End.Offset);
        Assert.Equal(TimeSpan.FromHours(1), window.Duration);
        Assert.True(window == equivalent);
        Assert.False(window != equivalent);
        Assert.True(window.Equals((object)equivalent));
        Assert.Equal(window.GetHashCode(), equivalent.GetHashCode());
        Assert.Equal(1, new Dictionary<UtcTimeWindow, int> { [window] = 1 }[equivalent]);
        Assert.NotEqual(window, UtcTimeWindow.Create(start.AddMinutes(1), end));
        Assert.NotEqual(window, UtcTimeWindow.Create(start, end.AddMinutes(1)));
        Assert.False(window == null);
        Assert.True((UtcTimeWindow?)null == null);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void BothFactoriesRejectIndividuallyValidEndpointsInInvalidOrder(int minutes)
    {
        var start = DateTimeOffset.UnixEpoch;
        var end = start.AddMinutes(minutes).ToOffset(TimeSpan.FromHours(2));
        Assert.False(UtcTimeWindow.TryCreate(start, end, out var window, out var error));
        Assert.Null(window);
        Assert.Equal("Start must be earlier than End.", error);
        Assert.Equal(error, Assert.Throws<ArgumentException>(() => UtcTimeWindow.Create(start, end)).Message);
    }

    [Fact]
    public void RequiredStringsAreCheckedBeforeAndAfterTheHook()
    {
        Assert.False(HookProbe.TryCreate("throw", null!, "c", "d", out var value, out var inputError));
        Assert.Null(value);
        Assert.False(string.IsNullOrEmpty(inputError));
        Assert.False(HookProbe.TryCreate("a", "b", "c", "clear", out value, out var outputError));
        Assert.Null(value);
        Assert.False(string.IsNullOrEmpty(outputError));
    }

    [Fact]
    public void UnexpectedHookExceptionsPropagate()
    {
        Assert.Throws<InvalidOperationException>(() => HookProbe.TryCreate("throw", "b", "c", "d", out _, out _));
        Assert.Throws<InvalidOperationException>(() => HookProbe.Create("throw", "b", "c", "d"));
    }
}

[ValueObject(nameof(Day), nameof(Time))]
internal sealed partial class ScheduleKey : IEquatable<DateOnly>
{
    public TimeOnly? Time
    {
        get;
    }
    public DateOnly Day
    {
        get;
    }

    bool IEquatable<DateOnly>.Equals(DateOnly other) => Day == other;

    private static string? NormalizeAndValidate(ref DateOnly day, ref TimeOnly? time) => null;
}
