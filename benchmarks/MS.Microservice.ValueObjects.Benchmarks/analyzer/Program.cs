using System.Diagnostics;
using System.Reflection;
using System.Runtime.Loader;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;

if (args.Length is < 1 or > 2)
{
    throw new ArgumentException("Pass a candidate analyzer DLL, or both baseline and candidate DLLs.");
}
var tools = args.Select(path => new AssemblyLoadContext(Path.GetFullPath(path))
    .LoadFromAssemblyPath(Path.GetFullPath(path))).ToArray();
var analyzers = tools.Select(assembly => Instantiate<DiagnosticAnalyzer>(assembly, "DirectConstructionAnalyzer")).ToArray();
var generator = Instantiate<IIncrementalGenerator>(tools[0], "ValueObjectGenerator");
var references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
    .Select(path => MetadataReference.CreateFromFile(path)).ToArray();
var options = new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary);
var analysisOptions = new CompilationWithAnalyzersOptions(new AnalyzerOptions([]), null, false, false, false);
const int typeCount = 48;
const int methodsPerType = 32;
const int warmups = 3;
const int samples = 9;
var methods = string.Join("\n", Enumerable.Range(0, methodsPerType)
    .Select(i => $"public object New{i}() => new System.Text.StringBuilder({i});"));
var ordinary = Enumerable.Range(0, typeCount)
    .Select(i => CSharpSyntaxTree.ParseText($"sealed class Ordinary{i} {{ {methods} }}", path: $"Plain{i}.cs")).ToArray();
var marked = CSharpSyntaxTree.ParseText("""
    #nullable enable
    using MS.Microservice.ValueObjects;
    [ValueObject(nameof(From), nameof(To))]
    public sealed partial class Interval
    {
        public int From { get; }
        public int To { get; }
        private static string? @NormalizeAndValidate(ref int from, ref int to) => from < to ? null : "invalid";
    }
    """, path: "Interval.cs");
var partial = CSharpSyntaxTree.ParseText("""
    public sealed partial class Interval
    {
        internal static Interval Direct() => new Interval(3, 1);
        internal static Interval Inferred() => new(3, 1);
        internal static Interval DynamicExplicit() => new Interval((dynamic)3, 1);
        internal static Interval DynamicInferred() => new((dynamic)3, 1);
        [System.CodeDom.Compiler.GeneratedCode("OtherTool", "1")]
        internal static Interval Generated() => new(3, 1);
        internal static class Nested
        {
            internal static Interval DirectNested() => new Interval(3, 1);
            internal static Interval DynamicNested() => new Interval((dynamic)3, 1);
        }
    }
    """, path: "Factories.cs");

Console.WriteLine($"Runtime {Environment.Version}, Roslyn {typeof(Compilation).Assembly.GetName().Version}; " +
    $"{typeCount * methodsPerType} ordinary constructions, {warmups} warmups and {samples} measured rounds.");
foreach (var mixed in new[] { false, true })
{
    var input = CSharpCompilation.Create("Example", mixed ? ordinary.Append(marked).Append(partial) : ordinary, references, options);
    CSharpGeneratorDriver.Create(generator).RunGeneratorsAndUpdateCompilation(input, out var generated, out var errors);
    var compilerErrors = generated.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).Concat(errors).ToArray();
    if (compilerErrors.Length != 0)
    {
        throw new Exception(string.Join("\n", compilerErrors.Select(d => d.ToString())));
    }
    foreach (var cold in new[] { true, false })
    {
        var times = analyzers.Select(_ => new List<double>()).ToArray();
        var bytes = analyzers.Select(_ => new List<long>()).ToArray();
        for (int round = 0; round < warmups + samples; round++)
        {
            for (int position = 0; position < analyzers.Length; position++)
            {
                var i = (position + round) % analyzers.Length;
                // Reparse identical generated and user sources to charge the first symbol lookup in the cold case.
                var compilation = cold
                    ? CSharpCompilation.Create("Example", generated.SyntaxTrees.Select(tree =>
                        CSharpSyntaxTree.ParseText(tree.GetText(), (CSharpParseOptions)tree.Options, tree.FilePath)), references, options)
                    : generated.Clone();
                var before = GC.GetTotalAllocatedBytes(true);
                var start = Stopwatch.GetTimestamp();
                var diagnostics = await compilation.WithAnalyzers([analyzers[i]], analysisOptions).GetAnalyzerDiagnosticsAsync();
                var elapsed = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                var allocated = GC.GetTotalAllocatedBytes(true) - before;
                var baseline = analyzers.Length == 2 && i == 0;
                int[] expected = !mixed ? [] : baseline ? [3, 4, 11] : [3, 4, 5, 6, 11, 12];
                if (diagnostics.Any(d => d.Id != "VO003" || d.Location.SourceTree?.FilePath != "Factories.cs")
                    || !diagnostics.Select(d => d.Location.GetLineSpan().StartLinePosition.Line + 1).Order().SequenceEqual(expected))
                {
                    throw new Exception($"Unexpected diagnostics: {string.Join(", ", diagnostics)}");
                }
                if (round >= warmups)
                {
                    times[i].Add(elapsed);
                    bytes[i].Add(allocated);
                }
            }
        }
        for (int i = 0; i < analyzers.Length; i++)
        {
            Console.WriteLine($"{args[i]}, mixed={mixed}, fresh={cold}, " +
                $"{times[i].Order().ElementAt(samples / 2):F2} ms, {bytes[i].Order().ElementAt(samples / 2)} B");
        }
    }
}

static T Instantiate<T>(Assembly assembly, string name)
    => (T)Activator.CreateInstance(assembly.GetType("MS.Microservice.ValueObjects.Generator." + name, true)!)!;
