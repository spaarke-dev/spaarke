using System.Collections;
using System.Reflection;
using System.Runtime.Loader;

namespace BffEdgeColumns;

/// <summary>One Dataverse column the BFF's family reader selects: a column (logical name) of a table (logical name).</summary>
public sealed record EdgeColumn(string Table, string Column);

/// <summary>A failure the deploy must stop on. <see cref="ExitCode"/> is what the tool exits with.</summary>
public sealed class EdgeColumnReadException(int exitCode, string message, Exception? inner = null) : Exception(message, inner)
{
    public int ExitCode { get; } = exitCode;
}

/// <summary>
/// Reads <c>RecordFamilyEdges.All</c> out of the <c>Sprk.Bff.Api.dll</c> in a publish folder, by reflection, in an
/// <see cref="AssemblyLoadContext"/> that resolves the BFF's dependencies from that folder. The BFF is NOT referenced, so
/// the list read is the one in the build being deployed, and the type is internal, so no InternalsVisibleTo is needed.
/// </summary>
/// <remarks>
/// Fails closed: a missing DLL, a missing type or member, an initialiser that throws, or an empty list all throw
/// <see cref="EdgeColumnReadException"/>. An empty answer is never returned, because an empty list would probe nothing.
/// For an <c>EdgeKind.Pair</c> edge the family reader reads both the pair id column (the edge's LookupColumn) and the pair
/// type column, so both are returned for that child table.
/// </remarks>
public static class EdgeColumnReader
{
    public const string AssemblyFileName = "Sprk.Bff.Api.dll";
    public const string EdgesTypeName = "Sprk.Bff.Api.Services.Dataverse.RecordFamilyEdges";

    public const int ExitFolderOrDllMissing = 3;
    public const int ExitTypeOrMemberMissing = 4;
    public const int ExitReadFault = 5;

    private const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;

    public static IReadOnlyList<EdgeColumn> Read(string publishFolder)
    {
        var folder = Path.GetFullPath(publishFolder);
        var dll = Path.Combine(folder, AssemblyFileName);
        if (!Directory.Exists(folder))
            throw new EdgeColumnReadException(ExitFolderOrDllMissing, $"Publish folder not found: {folder}");
        if (!File.Exists(dll))
            throw new EdgeColumnReadException(ExitFolderOrDllMissing, $"{AssemblyFileName} not found in {folder}");

        Assembly assembly;
        try
        {
            assembly = new FolderLoadContext(folder, dll).LoadFromAssemblyPath(dll);
        }
        catch (Exception e)
        {
            throw new EdgeColumnReadException(ExitReadFault, $"Could not load {dll}: {e.GetType().Name}: {e.Message}", e);
        }

        var edgesType = assembly.GetType(EdgesTypeName, throwOnError: false)
            ?? throw new EdgeColumnReadException(ExitTypeOrMemberMissing, $"Type {EdgesTypeName} not found in {dll}");
        var allMember = edgesType.GetField("All", Any)
            ?? throw new EdgeColumnReadException(ExitTypeOrMemberMissing, $"Static field {EdgesTypeName}.All not found in {dll}");

        object? all;
        try
        {
            all = allMember.GetValue(null);
        }
        catch (Exception e)
        {
            var root = e is TargetInvocationException or TypeInitializationException && e.InnerException is not null ? e.InnerException : e;
            throw new EdgeColumnReadException(ExitReadFault, $"{EdgesTypeName}.All could not be read: {root.GetType().Name}: {root.Message}", e);
        }

        if (all is not IEnumerable edges)
            throw new EdgeColumnReadException(ExitTypeOrMemberMissing, $"{EdgesTypeName}.All is not a list of edges in {dll}");

        var found = new List<EdgeColumn>();
        foreach (var edge in edges)
        {
            if (edge is null)
                continue;
            var edgeType = edge.GetType();
            var child = StringMember(edge, edgeType, "ChildTable");
            var lookup = StringMember(edge, edgeType, "LookupColumn");
            found.Add(new EdgeColumn(child, lookup));

            var kind = (edgeType.GetProperty("EdgeKind", Any) ?? throw Missing(edgeType, "EdgeKind")).GetValue(edge)?.ToString();
            if (string.Equals(kind, "Pair", StringComparison.Ordinal))
            {
                // The pair id column is the edge's own LookupColumn; the family reader also selects the type column.
                found.Add(new EdgeColumn(child, StringConst(edgesType, "PairIdColumn")));
                found.Add(new EdgeColumn(child, StringConst(edgesType, "PairTypeColumn")));
            }
        }

        var distinct = found
            .GroupBy(c => (c.Table.ToLowerInvariant(), c.Column.ToLowerInvariant()))
            .Select(g => g.First())
            .OrderBy(c => c.Table, StringComparer.Ordinal)
            .ThenBy(c => c.Column, StringComparer.Ordinal)
            .ToArray();

        if (distinct.Length == 0)
            throw new EdgeColumnReadException(ExitTypeOrMemberMissing, $"{EdgesTypeName}.All is empty in {dll}; an empty list would probe nothing.");
        return distinct;
    }

    private static EdgeColumnReadException Missing(Type type, string member) =>
        new(ExitTypeOrMemberMissing, $"Member {type.FullName}.{member} not found");

    private static string StringMember(object instance, Type type, string name)
    {
        var property = type.GetProperty(name, Any) ?? throw Missing(type, name);
        var value = property.GetValue(instance) as string;
        if (string.IsNullOrWhiteSpace(value))
            throw new EdgeColumnReadException(ExitReadFault, $"{type.FullName}.{name} is empty on an edge");
        return value;
    }

    private static string StringConst(Type type, string name)
    {
        var field = type.GetField(name, Any) ?? throw Missing(type, name);
        var value = (field.IsLiteral ? field.GetRawConstantValue() : field.GetValue(null)) as string;
        if (string.IsNullOrWhiteSpace(value))
            throw new EdgeColumnReadException(ExitReadFault, $"{type.FullName}.{name} is empty");
        return value;
    }

    /// <summary>Resolves the loaded BFF's dependencies from its publish folder (its deps.json first, then the folder).</summary>
    private sealed class FolderLoadContext : AssemblyLoadContext
    {
        private readonly string _folder;
        private readonly AssemblyDependencyResolver _resolver;

        public FolderLoadContext(string folder, string mainAssemblyPath) : base("bff-publish", isCollectible: false)
        {
            _folder = folder;
            _resolver = new AssemblyDependencyResolver(mainAssemblyPath);
        }

        protected override Assembly? Load(AssemblyName assemblyName)
        {
            var path = _resolver.ResolveAssemblyToPath(assemblyName);
            if (path is null && assemblyName.Name is { } simple)
            {
                var candidate = Path.Combine(_folder, simple + ".dll");
                if (File.Exists(candidate))
                    path = candidate;
            }
            return path is null ? null : LoadFromAssemblyPath(path);
        }
    }
}
