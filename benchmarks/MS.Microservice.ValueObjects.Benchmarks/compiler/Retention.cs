using System.Reflection;
using System.Runtime.CompilerServices;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

internal static class Retention
{
    public static void Run(string assemblyPath)
    {
        var assembly = Assembly.LoadFrom(Path.GetFullPath(assemblyPath));
        var generator = (IIncrementalGenerator)Activator.CreateInstance(
            assembly.GetType("MS.Microservice.ValueObjects.Generator.ValueObjectGenerator", true)!)!;
        var refs = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
            .Select(path => MetadataReference.CreateFromFile(path));
        var workspace = new Workspace(CSharpCompilation.Create("Retention", references: refs,
            options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)),
            CSharpGeneratorDriver.Create(generator));
        var old = new List<WeakReference<SyntaxTree>>(256);
        for (var revision = 0; revision <= 256; revision++)
        {
            workspace = Edit(workspace, old, revision);
            if (revision is 32 or 128 or 256)
            {
                GC.Collect(2, GCCollectionMode.Forced, true, true);
                GC.WaitForPendingFinalizers();
                var bytes = GC.GetTotalMemory(true);
                var survivors = old.Count(item => item.TryGetTarget(out _));
                Console.WriteLine($"edits={revision}, live replaced syntax trees={survivors}/{old.Count}, managedHeap={bytes}");
            }
        }
        GC.KeepAlive(workspace);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static Workspace Edit(Workspace state, List<WeakReference<SyntaxTree>> history, int revision)
    {
        // Alternate successful declarations and VO006 in one tree to include diagnostic Locations.
        var invalid = revision % 2 != 0;
        var extra = invalid ? "private int extra;" : "";
        var source = "using MS.Microservice.ValueObjects;\n#nullable enable\n" + string.Join("\n", Enumerable.Range(0, 16).Select(i =>
            $$"""
            [ValueObject(nameof(A),nameof(B))]
            internal sealed partial class Key{{i}}
            {
                public int A { get; }
                public string B { get; }
                public int Revision => {{revision}};
                {{extra}}
                private static string? NormalizeAndValidate(ref int a, ref string b) => null;
            }
            """));
        var tree = CSharpSyntaxTree.ParseText(source, path: "Types.cs");
        var previous = state.Compilation.SyntaxTrees.SingleOrDefault();
        if (previous != null)
        {
            history.Add(new WeakReference<SyntaxTree>(previous));
        }
        var compilation = previous == null ? state.Compilation.AddSyntaxTrees(tree) : state.Compilation.ReplaceSyntaxTree(previous, tree);
        var driver = state.Driver.RunGenerators(compilation);
        var result = driver.GetRunResult();
        if (result.Diagnostics.Count(d => d.Id == "VO006") != (invalid ? 16 : 0)
            || result.GeneratedTrees.Length != (invalid ? 1 : 17))
        {
            throw new InvalidOperationException(string.Join("\n", result.Diagnostics));
        }
        return new Workspace(compilation, driver);
    }

    private sealed record Workspace(CSharpCompilation Compilation, GeneratorDriver Driver);
}
