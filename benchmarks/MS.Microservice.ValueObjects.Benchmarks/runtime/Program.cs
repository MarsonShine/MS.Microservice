using System.Diagnostics;
using System.Reflection;
using MS.Microservice.ValueObjects;
using ValueObjectExamples;

internal static class Program
{
    private static UtcTimeWindow? escapedWindow;

    private static void Main(string[] args)
    {
        var start = DateTimeOffset.UnixEpoch.ToOffset(TimeSpan.FromHours(8));
        var end = start.AddHours(1);
        var window = UtcTimeWindow.Create(start, end);
        var equal = UtcTimeWindow.Create(start, end);
        var different = UtcTimeWindow.Create(start, end.AddDays(1));
        var keys = new Dictionary<UtcTimeWindow, int> { [window] = 1 };
        Measure("Create", 300_000, () =>
        {
            escapedWindow = UtcTimeWindow.Create(start, end);
            return 1;
        });
        Measure("TryCreate", 300_000, () => UtcTimeWindow.TryCreate(start, end, out escapedWindow, out _) ? 1 : 0);
        Measure("TryCreate invalid", 300_000, () => UtcTimeWindow.TryCreate(end, start, out _, out _) ? 1 : 0);
        Measure("TryCreate null", 300_000, () => TextKey.TryCreate(null!, "b", "c", "d", out _, out _) ? 1 : 0);
        Measure("Create invalid (throw)", 8_000, () =>
        {
            try
            {
                escapedWindow = UtcTimeWindow.Create(end, start);
                return 0;
            }
            catch (ArgumentException)
            {
                return 1;
            }
        });
        Measure("Equals same instance", 2_000_000, () => window.Equals(window) ? 1 : 0);
        Measure("Equals equal instance", 2_000_000, () => window.Equals(equal) ? 1 : 0);
        Measure("Equals unequal instance", 2_000_000, () => window.Equals(different) ? 1 : 0);
        Measure("operator == equal", 2_000_000, () => window == equal ? 1 : 0);
        Measure("GetHashCode", 1_000_000, window.GetHashCode);
        Measure("Dictionary lookup", 500_000, () => keys[equal]);

        var textKey = TextKey.Create("north", "west", "residential", "primary");
        var sameText = TextKey.Create(new string("north"), new string("west"), new string("residential"), new string("primary"));
        Measure("4 strings Equals same", 2_000_000, () => textKey.Equals(textKey) ? 1 : 0);
        Measure("4 strings Equals equal", 2_000_000, () => textKey.Equals(sameText) ? 1 : 0);

        // Resolve once so timed iterations measure Render plus a fixed delegate invocation.
        var assembly = Assembly.LoadFrom(Path.GetFullPath(args[0]));
        const string ns = "MS.Microservice.ValueObjects.Generator.";
        var component = assembly.GetType(ns + "Component", true)!;
        var render = assembly.GetType(ns + "ValueObjectSource", true)!
            .GetMethod("Render", BindingFlags.Static | BindingFlags.NonPublic)!;
        var invoke = MethodInvoker.Create(render);
        foreach (var count in new[] { 2, 4 })
        {
            var fields = Array.CreateInstance(component, count);
            for (var i = 0; i < count; i++)
            {
                var field = Activator.CreateInstance(component, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
                    null, ["Field" + i, "field" + i, count == 4 ? "string" : "global::System.DateTimeOffset", count == 4], null);
                fields.SetValue(field, i);
            }
            Measure($"Render {count} components", 2_000, () => ((string)invoke.Invoke(null, "Example", "Key", fields)!).Length);

            string[] names = ["First", "Second", new string('X', 512)];
            var expected = names.Select(name => (string)invoke.Invoke(null, "Example", name, fields)!).ToArray();
            Parallel.For(0, 256, i =>
            {
                var index = i % names.Length;
                var rendered = (string)invoke.Invoke(null, "Example", names[index], fields)!;
                if (rendered != expected[index])
                {
                    throw new InvalidOperationException("Concurrent output differed from serial output.");
                }
            });
        }
    }

    private static void Measure(string label, int iterations, Func<int> operation)
    {
        var nanos = new double[7];
        var bytes = new double[7];
        var checksum = 0;
        for (var run = -2; run < nanos.Length; run++)
        {
            var allocated = GC.GetAllocatedBytesForCurrentThread();
            var started = Stopwatch.GetTimestamp();
            for (var i = 0; i < iterations; i++)
            {
                checksum ^= operation();
            }
            var elapsed = Stopwatch.GetTimestamp() - started;
            allocated = GC.GetAllocatedBytesForCurrentThread() - allocated;
            if (run >= 0)
            {
                nanos[run] = elapsed * (1e9 / Stopwatch.Frequency) / iterations;
                bytes[run] = (double)allocated / iterations;
            }
        }
        Array.Sort(nanos);
        Array.Sort(bytes);
        Console.WriteLine($"{label,-25} {nanos[3],9:F2} ns/op {bytes[3],9:F2} B/op");
        GC.KeepAlive(checksum);
    }
}

[ValueObject(nameof(A), nameof(B), nameof(C), nameof(D))]
internal sealed partial class TextKey
{
    public string A
    {
        get;
    }
    public string B
    {
        get;
    }
    public string C
    {
        get;
    }
    public string D
    {
        get;
    }

    private static string? NormalizeAndValidate(ref string a, ref string b, ref string c, ref string d) => null;
}
