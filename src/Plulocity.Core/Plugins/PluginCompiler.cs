using System.Collections.Immutable;
using System.Globalization;
using System.Reflection;
using System.Runtime.Loader;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Emit;
using Microsoft.CodeAnalysis.Text;

namespace Plulocity.Core.Plugins;

/// <summary>Makes plugins from source files, and keeps the result, as players wait while the proxy restarts.</summary>
/// <param name="cache">Where to keep them. It is fine if that is not possible.</param>
internal sealed partial class PluginCompiler(string cache)
{
    // Several networks can want the same plugin at once. All but the first then find it done.
    private readonly Lock _lock = new();
    private readonly Dictionary<string, (string File, byte[] Image)> _latest = [];
    private readonly Lazy<ISourceGenerator[]> _generators = new(() => [.. Generators()]);
    private readonly Lazy<MetadataReference[]> _platform = new(() => [.. Platform().Select(f => MetadataReference.CreateFromFile(f))]);

    // What a class library starts with.
    private const string ImplicitUsings = """
        global using System; global using System.Collections.Generic; global using System.IO; global using System.Linq;
        global using System.Net.Http; global using System.Threading; global using System.Threading.Tasks;
        """;

    /// <param name="name">The assembly's.</param>
    /// <param name="sources">The files that make up the plugin.</param>
    /// <param name="libraries">Others it may use, besides .NET and the plugin API.</param>
    /// <returns>The assembly. Has what it takes to tell the line of an error.</returns>
    /// <exception cref="PluginSourceException">There are mistakes in it.</exception>
    public byte[] Compile(string name, IReadOnlyList<string> sources, IReadOnlyList<string> libraries)
    {
        var texts = sources.Select(File.ReadAllBytes).ToArray();
        var kept = Path.Combine(cache, $"{name}-{Fingerprint(sources, texts, libraries)}.dll");
        lock (_lock)
        {
            if (_latest.TryGetValue(name, out var latest) && latest.File == kept) return latest.Image;
            var isKept = File.Exists(kept);
            var image = isKept ? File.ReadAllBytes(kept) : Compile(name, sources, texts, libraries);
            if (!isKept) Keep(name, kept, image);
            _latest[name] = (kept, image);
            return image;
        }
    }

    // Anything that could make the result another one. A new version of the proxy or of .NET included.
    private static string Fingerprint(IReadOnlyList<string> sources, byte[][] texts, IReadOnlyList<string> libraries)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        void Add(ReadOnlySpan<byte> part)
        {
            hash.AppendData(BitConverter.GetBytes(part.Length));
            hash.AppendData(part);
        }
        foreach (var type in (Type[])[typeof(object), typeof(Api.INetwork), typeof(PluginCompiler)]) Add(type.Module.ModuleVersionId.ToByteArray());
        foreach (var (file, text) in sources.Zip(texts)) { Add(Encoding.UTF8.GetBytes(file)); Add(text); }
        foreach (var library in libraries) { Add(Encoding.UTF8.GetBytes(library)); Add(File.ReadAllBytes(library)); }
        return Convert.ToHexStringLower(hash.GetHashAndReset())[..16];
    }

    private void Keep(string name, string file, byte[] image)
    {
        try
        {
            Directory.CreateDirectory(cache);
            foreach (var old in Directory.EnumerateFiles(cache, $"{name}-*.dll").Where(f => Path.GetFileName(f).Length == Path.GetFileName(file).Length)) File.Delete(old);
            // Not under its name until it is whole.
            File.WriteAllBytes(file + ".new", image);
            File.Move(file + ".new", file, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // compiled again next time
    }

    private byte[] Compile(string name, IReadOnlyList<string> sources, byte[][] texts, IReadOnlyList<string> libraries)
    {
        // Lines such as "#:package" are for editors and "dotnet run", which know what a file on its own needs by them.
        var options = CSharpParseOptions.Default.WithLanguageVersion(LanguageVersion.Latest).WithFeatures([new("FileBasedProgram", "true")]);
        var trees = sources.Zip(texts, (file, text) => CSharpSyntaxTree.ParseText(SourceText.From(text, text.Length, Encoding.UTF8, canBeEmbedded: true), options, file)).ToImmutableArray();
        CheckDirectives(trees, libraries);

        Compilation compilation = CSharpCompilation.Create(name,
            trees.Add(CSharpSyntaxTree.ParseText(ImplicitUsings, options, encoding: Encoding.UTF8)),
            _platform.Value.Concat(libraries.Select(f => MetadataReference.CreateFromFile(f))),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, optimizationLevel: OptimizationLevel.Release, nullableContextOptions: NullableContextOptions.Enable));

        CSharpGeneratorDriver.Create(_generators.Value, parseOptions: options).RunGeneratorsAndUpdateCompilation(compilation, out compilation, out var complaints);
        if (complaints.Any(d => d.Severity == DiagnosticSeverity.Error)) throw new PluginSourceException(complaints.Where(d => d.Severity == DiagnosticSeverity.Error).Select(Describe));

        using var image = new MemoryStream();
        var result = compilation.Emit(image, options: new EmitOptions(debugInformationFormat: DebugInformationFormat.Embedded));
        if (!result.Success) throw new PluginSourceException(result.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).Select(Describe));
        return image.ToArray();
    }

    private static string Describe(Diagnostic problem)
    {
        var place = problem.Location.GetLineSpan();
        var text = $"{problem.Id}: {problem.GetMessage(CultureInfo.InvariantCulture)}";
        return place.IsValid ? $"{Path.GetFileName(place.Path)}({place.StartLinePosition.Line + 1},{place.StartLinePosition.Character + 1}): {text}" : text;
    }

    // What writes the code behind attributes such as [GeneratedRegex] and [LoggerMessage]. The build puts them next to the proxy.
    private static IEnumerable<ISourceGenerator> Generators()
    {
        var folder = Path.Combine(AppContext.BaseDirectory, "generators");
        if (!Directory.Exists(folder)) return [];
        var loader = new GeneratorLoader(folder);
        return [.. Directory.EnumerateFiles(folder, "*.dll").Order(StringComparer.Ordinal).SelectMany(f => new AnalyzerFileReference(f, loader).GetGenerators(LanguageNames.CSharp))];
    }

    private sealed class GeneratorLoader(string folder) : AssemblyLoadContext("generators"), IAnalyzerAssemblyLoader
    {
        public void AddDependencyLocation(string fullPath) { }
        public Assembly LoadFromPath(string fullPath) => LoadFromAssemblyPath(fullPath);

        // They use each other. The compiler has to be the one that runs them.
        protected override Assembly? Load(AssemblyName assemblyName) =>
            Path.Combine(folder, assemblyName.Name + ".dll") is var file && File.Exists(file) ? LoadFromAssemblyPath(file) : null;
    }

    // Better said than left to the errors that follow from it.
    private static void CheckDirectives(IEnumerable<SyntaxTree> trees, IReadOnlyList<string> libraries)
    {
        var there = libraries.Concat(Platform()).Select(Path.GetFileNameWithoutExtension).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var here = trees.Select(t => Path.GetFileName(t.FilePath)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var outside = trees.SelectMany(t => IncludeLine.Matches(t.ToString())).Select(m => m.Groups[1].Value).Where(i => !i.Contains('*') && !here.Contains(i)).Distinct().ToArray();
        if (outside.Length > 0)
            throw new PluginSourceException(outside.Select(i => $"includes {i}. Files that belong together go in a folder with the plugin's name, where the proxy takes all of them"));
        var missing = trees.SelectMany(t => PackageLine.Matches(t.ToString())).Select(m => m.Groups[1].Value).Where(p => !there.Contains(p)).Distinct().ToArray();
        if (missing.Length > 0)
            throw new PluginSourceException(missing.Select(p => $"needs the package {p}, which the proxy does not download. Put its .dll in the plugin's folder, or build the plugin as a .dll"));
    }

    // What the proxy runs with, except for the proxy itself: plugins only get the API.
    private static IEnumerable<string> Platform() =>
        ((string?)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
        .Where(f => Path.GetFileNameWithoutExtension(f) is var assembly && (assembly == "Plulocity.Api" || !assembly.StartsWith("Plulocity.", StringComparison.Ordinal) && !assembly.StartsWith("Microsoft.CodeAnalysis", StringComparison.Ordinal)));

    [GeneratedRegex(@"^#:package[ \t]+([^\s@]+)", RegexOptions.Multiline)]
    private static partial Regex PackageLine { get; }

    [GeneratedRegex(@"^#:include[ \t]+(\S+)", RegexOptions.Multiline)]
    private static partial Regex IncludeLine { get; }
}

/// <summary>A plugin's source has mistakes in it.</summary>
internal sealed class PluginSourceException(IEnumerable<string> mistakes) : Exception(string.Join("\n", mistakes.Select(m => $"  {m}")));
