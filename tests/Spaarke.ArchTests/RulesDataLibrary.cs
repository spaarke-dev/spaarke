using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;

namespace Spaarke.ArchTests;

/// <summary>Where the library <c>Spaarke.Rules.Data</c> is, for every guard whose rule holds for its code as well as for the BFF's: one place, so a guard
/// cannot look in a folder that is no longer there.</summary>
internal static class RulesDataLibrary
{
    internal const string Name = "Spaarke.Rules.Data";

    /// <summary>The library's folder, relative to the repository, forward slashes.</summary>
    internal const string Folder = "src/server/shared/Spaarke.Rules.Data/";

    internal static Assembly Assembly => typeof(IpRenewalHistory).Assembly;

    /// <summary>Every type of the library, compiler-made ones included.</summary>
    internal static IReadOnlyList<Type> Types => Assembly.GetTypes();

    /// <summary>
    /// Every member of <paramref name="types"/> besides a parameter that a caller can put a value in: a property with a <c>set</c> or an <c>init</c> that is not
    /// private, and a field that is neither private nor a constant ("Type.Member"). A readonly field counts: what it holds can be open to change. Left out: the
    /// compiler's own types, and a positional property (its constructor has a parameter of the same name and type, so it is read there).
    /// </summary>
    internal static IEnumerable<(string Name, string Member, Type Type)> SettableMembers(IEnumerable<Type> types)
    {
        const BindingFlags Declared = BindingFlags.DeclaredOnly | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
        foreach (var type in types.Where(t => !t.FullName!.Contains('<', StringComparison.Ordinal)))
        {
            var positional = type.GetConstructors(Declared).SelectMany(c => c.GetParameters()).Where(p => !p.IsOut).Select(p => (p.Name!, p.ParameterType)).ToHashSet();
            var members = type.GetProperties(Declared).Where(p => p.SetMethod is { IsPrivate: false } && !positional.Contains((p.Name, p.PropertyType)))
                .Select(p => (p.Name, p.PropertyType))
                .Concat(type.GetFields(Declared).Where(f => !f.IsPrivate && !f.IsLiteral).Select(f => (f.Name, f.FieldType)));
            foreach (var (name, of) in members)
                yield return ($"{type.Name.Split('`')[0]}.{name}", name, of);
        }
    }

    /// <summary>The library's source files (full paths, build output left out). None found throws: the folder was moved.</summary>
    internal static IReadOnlyList<string> SourceFiles()
    {
        var files = SourceScan.ServerSourceFiles().Where(IsSource).ToList();
        return files.Count > 0 ? files : throw new InvalidOperationException($"No source file under {Folder}: was the library moved? Update RulesDataLibrary.");
    }

    /// <summary>Whether <paramref name="path"/> (full or relative) is a file of the library.</summary>
    internal static bool IsSource(string path) => ("/" + path.Replace('\\', '/')).Contains("/" + Folder, StringComparison.Ordinal);
}

/// <summary>
/// What an assembly references, directly and through what it references: the one walker of the guards that hold a dependency rule through every step.
/// Read from the assembly files beside the tests, so nothing is loaded. An assembly with no file there (the shared framework) is named and not followed.
/// </summary>
internal static class AssemblyReferenceWalk
{
    /// <summary>Each assembly that <paramref name="root"/> reaches → the way to it ("A → B → C"). <paramref name="referencesOf"/> replaces the files in a control.</summary>
    internal static IReadOnlyDictionary<string, string> From(string root, Func<string, IReadOnlyList<string>>? referencesOf = null)
    {
        referencesOf ??= ReferencesOf;
        var reached = new Dictionary<string, string>(StringComparer.Ordinal);
        var pending = new Queue<(string Name, string Way)>([(root, root)]);
        while (pending.TryDequeue(out var next))
        {
            foreach (var reference in referencesOf(next.Name))
            {
                if (reference != root && reached.TryAdd(reference, $"{next.Way} → {reference}"))
                    pending.Enqueue((reference, reached[reference]));
            }
        }

        return reached;
    }

    /// <summary>The assemblies the file of <paramref name="name"/> references; none when there is no such file.</summary>
    internal static IReadOnlyList<string> ReferencesOf(string name)
    {
        var path = Path.Combine(AppContext.BaseDirectory, name + ".dll");
        if (!File.Exists(path))
            return [];
        using var stream = File.OpenRead(path);
        using var pe = new PEReader(stream);
        if (!pe.HasMetadata)
            return [];
        var reader = pe.GetMetadataReader();
        return reader.AssemblyReferences.Select(h => reader.GetString(reader.GetAssemblyReference(h).Name)).ToList();
    }

    /// <summary>The ways to every reached assembly that <paramref name="banned"/> holds for.</summary>
    internal static List<string> Problems(IReadOnlyDictionary<string, string> reached, Func<string, bool> banned) =>
        reached.Where(r => banned(r.Key)).Select(r => r.Value).Order(StringComparer.Ordinal).ToList();
}
