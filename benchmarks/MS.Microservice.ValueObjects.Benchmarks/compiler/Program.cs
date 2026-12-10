using System.Diagnostics;
using System.Runtime.Loader;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

if (args is ["--retention", var retentionPath])
{
    Retention.Run(retentionPath);
    return;
}

const int count = 64;
var refs = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
    .Select(path => MetadataReference.CreateFromFile(path)).ToArray();
var options = new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary,
    allowUnsafe: true, concurrentBuild: false, nullableContextOptions: NullableContextOptions.Enable);
CSharpCompilation Compilation(IEnumerable<SyntaxTree> trees) => CSharpCompilation.Create("Consumer", trees, refs, options);
if (args.Length != 2)
{
    throw new ArgumentException("Pass the baseline and candidate generator assembly paths.");
}
var generators = args.Select(path =>
{
    var assembly = new AssemblyLoadContext(Path.GetFullPath(path)).LoadFromAssemblyPath(Path.GetFullPath(path));
    var generator = (IIncrementalGenerator)Activator.CreateInstance(assembly.GetType(
        "MS.Microservice.ValueObjects.Generator.ValueObjectGenerator", true)!)!;
    return generator.AsSourceGenerator();
}).ToArray();

static SyntaxTree Key(int index, bool change = false)
{
    var scalar = change ? "long" : "int";
    return CSharpSyntaxTree.ParseText($$"""
        using MS.Microservice.ValueObjects;
        namespace Example;
        [ValueObject(nameof(Label), nameof(When), nameof(Index), nameof(Value))]
        public sealed partial class Key{{index}}
        {
            public string Label { get; }
            public System.DateTimeOffset When { get; }
            public int Index { get; }
            public {{scalar}} Value { get; }
            private static string? NormalizeAndValidate(ref string label, ref System.DateTimeOffset when, ref int index, ref {{scalar}} value) => null;
        }
        """);
}

var keys = Enumerable.Range(0, count).Select(i => Key(i)).ToArray();
var unrelated = CSharpSyntaxTree.ParseText("class Other { public int Value => 1; }");
var original = Compilation(keys.Append(unrelated));
var unrelatedEdit = original.ReplaceSyntaxTree(unrelated, CSharpSyntaxTree.ParseText("class Other { public int Value => 2; }"));
var componentEdit = original.ReplaceSyntaxTree(keys[0], Key(0, true));
var drivers = generators.Select(generator => (GeneratorDriver)CSharpGeneratorDriver.Create(generator)).ToArray();
foreach (var generator in generators)
{
    var tracked = CSharpGeneratorDriver.Create([generator],
        driverOptions: new GeneratorDriverOptions(IncrementalGeneratorOutputKind.None, true)).RunGenerators(original);
    foreach (var (edit, expectedCached) in new[] { (unrelatedEdit, count), (componentEdit, count - 1) })
    {
        var output = tracked.RunGenerators(edit).GetRunResult().Results.Single();
        var reasons = output.TrackedOutputSteps.SelectMany(group => group.Value)
            .SelectMany(step => step.Outputs).Select(entry => entry.Reason).ToArray();
        var cached = reasons.Count(reason => reason == IncrementalStepRunReason.Cached);
        if (reasons.Length != count || cached != expectedCached)
        {
            throw new InvalidOperationException($"Expected {expectedCached} cached outputs of {count}, got {string.Join(',', reasons)}.");
        }
    }
    Console.WriteLine($"Verified {count} cached outputs after an unrelated edit and {count - 1} after a component edit.");
}

var warm = drivers.Select(driver => driver.RunGenerators(original)).ToArray();
var samples = new Dictionary<(int, string), List<(double Ms, long Bytes)>>();
for (var round = -3; round < 15; round++)
{
    foreach (var variant in Enumerable.Range(0, drivers.Length).OrderBy(i => (round + 9 + i) % drivers.Length))
    {
        Measure("fresh-driver", drivers[variant], original);
        Measure("unrelated-edit", warm[variant], unrelatedEdit);
        Measure("component-edit", warm[variant], componentEdit);
        void Measure(string name, GeneratorDriver driver, Compilation input)
        {
            var bytes = GC.GetAllocatedBytesForCurrentThread();
            var start = Stopwatch.GetTimestamp();
            var next = driver.RunGenerators(input);
            var ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            bytes = GC.GetAllocatedBytesForCurrentThread() - bytes;
            var result = next.GetRunResult().Results.Single();
            if (!result.Diagnostics.IsEmpty || result.GeneratedSources.Length != count + 1)
            {
                throw new InvalidOperationException(string.Join(", ", result.Diagnostics));
            }
            if (round >= 0)
            {
                var key = (variant, name);
                if (!samples.TryGetValue(key, out var results))
                {
                    samples[key] = results = [];
                }
                results.Add((ms, bytes));
            }
        }
    }
}
foreach (var (key, runs) in samples.OrderBy(k => k.Key))
{
    Console.WriteLine($"variant {key.Item1} {key.Item2} n={runs.Count} types={count}: {runs.OrderBy(r => r.Ms).ElementAt(runs.Count / 2).Ms:F3} ms, {runs.OrderBy(r => r.Bytes).ElementAt(runs.Count / 2).Bytes} B");
}
