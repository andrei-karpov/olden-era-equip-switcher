using System.Collections.Immutable;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace OldenEraLoadoutPatcher;

internal static class PluginCompiler
{
    internal static void Build(string game, string package, Profile profile, GamePair pair, string output)
    {
        var trees = new List<SyntaxTree>();
        int replacedNative = 0, replacedMetadata = 0;
        foreach (string name in profile.Sources.Keys.Order(StringComparer.Ordinal))
        {
            string source = File.ReadAllText(Path.Combine(package, "data", "source", name));
            int Count(string value) => (source.Length - source.Replace(value, "").Length) / value.Length;
            replacedNative += Count(Program.NativeBaseline);
            replacedMetadata += Count(Program.MetadataBaseline);
            source = source.Replace(Program.NativeBaseline, pair.NativeSha256).Replace(Program.MetadataBaseline, pair.MetadataSha256);
            trees.Add(CSharpSyntaxTree.ParseText(source, new CSharpParseOptions(LanguageVersion.CSharp12), name, Encoding.UTF8));
        }
        if (replacedNative != 1 || replacedMetadata != 1) throw new InvalidDataException("В исходниках не найдена точная пара защитных контрольных сумм.");
        string generated = "global using System; global using System.Collections.Generic; global using System.IO; " +
            "global using System.Linq; global using System.Threading; global using System.Threading.Tasks;\n" +
            "[assembly:System.Reflection.AssemblyVersion(\"0.6.1.0\")]\n" +
            "[assembly:System.Reflection.AssemblyFileVersion(\"0.6.1.0\")]\n" +
            "[assembly:System.Reflection.AssemblyInformationalVersion(\"0.6.1-patched\")]\n" +
            "[assembly:System.Runtime.Versioning.TargetFramework(\".NETCoreApp,Version=v6.0\")]";
        trees.Add(CSharpSyntaxTree.ParseText(generated, new CSharpParseOptions(LanguageVersion.CSharp12), "PatcherBuild.g.cs", Encoding.UTF8));
        var references = new List<MetadataReference>();
        foreach (string name in profile.References.Keys.Order(StringComparer.Ordinal))
            references.Add(MetadataReference.CreateFromFile(Path.Combine(package, "data", "refs", name)));
        foreach (string name in Compatibility.CoreFiles)
            references.Add(MetadataReference.CreateFromFile(Path.Combine(game, "BepInEx", "core", name)));
        foreach (string name in Compatibility.InteropFiles)
        {
            var properties = name.StartsWith("Unity", StringComparison.Ordinal)
                ? MetadataReferenceProperties.Assembly.WithAliases(ImmutableArray.Create("Unity"))
                : MetadataReferenceProperties.Assembly;
            references.Add(MetadataReference.CreateFromFile(Path.Combine(game, "BepInEx", "interop", name), properties));
        }
        var compilation = CSharpCompilation.Create("ArtifactLoadoutPrototype", trees, references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, optimizationLevel: OptimizationLevel.Release,
                allowUnsafe: true, nullableContextOptions: NullableContextOptions.Enable, deterministic: true));
        using var stream = File.Create(output);
        var result = compilation.Emit(stream);
        var diagnostics = result.Diagnostics.Where(d => d.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning)
            .Select(d => d.ToString()).ToArray();
        File.WriteAllLines(Path.Combine(Path.GetDirectoryName(output)!, "compiler.log"), diagnostics, Encoding.UTF8);
        if (!result.Success) throw new InvalidOperationException("Пересборка не выполнена: " + string.Join("\n", diagnostics.Take(12)));
    }
}
