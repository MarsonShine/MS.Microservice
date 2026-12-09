using System.Diagnostics;
using System.Runtime.InteropServices;
using MS.Microservice.Search;
using NetEscapades.EnumGenerators;

[assembly: EnumExtensions<SearchChangeKind>(IsInternal = true)]

internal static class EnumFormattingCases
{
    public static void Run()
    {
        SearchChangeKind[] named = [SearchChangeKind.Upsert, SearchChangeKind.Delete];
        SearchChangeKind[] unnamed = [(SearchChangeKind)42, (SearchChangeKind)(-1)];
        Console.WriteLine($"{RuntimeInformation.FrameworkDescription} {RuntimeInformation.ProcessArchitecture}");
        Measure("ToString", static value => value.ToString());
        Measure("GetName + fallback", static value => Enum.GetName(value) ?? value.ToString());
        Measure("ToStringFast", static value => value.ToStringFast());

        void Measure(string method, Func<SearchChangeKind, string> format)
        {
            foreach (var value in named.Concat(unnamed))
            {
                if (format(value) != value.ToString())
                {
                    throw new InvalidDataException($"{method} changed the fingerprint text for {(int)value}.");
                }
            }
            Sample(method + " / named", named, format);
            Sample(method + " / unnamed", unnamed, format);
        }
    }

    private static void Sample(string name, SearchChangeKind[] values, Func<SearchChangeKind, string> format)
    {
        const int iterations = 1_000_000;
        var times = new double[7];
        var bytes = new double[times.Length];
        for (int round = -1; round < times.Length; round++)
        {
            long allocated = GC.GetAllocatedBytesForCurrentThread();
            long started = Stopwatch.GetTimestamp();
            int checksum = 0;
            for (int i = 0; i < iterations; i++)
            {
                checksum += format(values[i & 1])[0];
            }
            var elapsed = Stopwatch.GetElapsedTime(started);
            long allocatedBytes = GC.GetAllocatedBytesForCurrentThread() - allocated;
            if (checksum != (values[0].ToString()[0] + values[1].ToString()[0]) * (iterations / 2))
            {
                throw new InvalidDataException(name);
            }
            if (round >= 0)
            {
                times[round] = elapsed.TotalNanoseconds / iterations;
                bytes[round] = (double)allocatedBytes / iterations;
            }
        }

        Array.Sort(times);
        Array.Sort(bytes);
        Console.WriteLine($"{name,-27} {times[3],6:F2} ns/op  {bytes[3],5:F1} B/op");
    }
}
