using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Spaarke.Dataverse.Bulk;
using Spaarke.Dataverse.Invariants;

namespace Sprk.Onboarding.Job.Registry;

/// <summary>One descriptor file: its name, which every refusal states, and its JSON.</summary>
public sealed record TableDescriptorFile(string Name, string Json)
{
    private const string ResourceFolder = ".Registry.Descriptors.";

    /// <summary>The descriptor files built into the job (<c>Registry/Descriptors/*.json</c>), in name order.</summary>
    public static IReadOnlyList<TableDescriptorFile> Embedded()
    {
        var assembly = typeof(TableDescriptorFile).Assembly;
        return [.. assembly.GetManifestResourceNames()
            .Where(name => name.Contains(ResourceFolder, StringComparison.Ordinal))
            .Order(StringComparer.Ordinal)
            .Select(name => new TableDescriptorFile(name[(name.IndexOf(ResourceFolder, StringComparison.Ordinal) + ResourceFolder.Length)..], Read(assembly, name)))];
    }

    private static string Read(Assembly assembly, string resource)
    {
        using var reader = new StreamReader(assembly.GetManifestResourceStream(resource)!);
        return reader.ReadToEnd();
    }
}

/// <summary>A descriptor set the job cannot start with. Each failure names the file and the reason.</summary>
public sealed class TableDescriptorException(IReadOnlyList<string> failures)
    : InvalidOperationException($"The table descriptors are invalid. {string.Join(" | ", failures)}")
{
    /// <summary>Every failure found, each "file: reason".</summary>
    public IReadOnlyList<string> Failures { get; } = failures;
}

/// <summary>
/// The tables the job can load, by logical name (spec FR-11). Construction reads and checks the whole descriptor set and reports every
/// failure at once (<see cref="TableDescriptorException"/>); <c>JobRunner</c> constructs it before any stage runs, so a descriptor that
/// does not fit stops the job at start, never during a load.
/// </summary>
/// <remarks>
/// What needs the solution's metadata (does the column exist, is it field-secured) is checked by a unit test over the solution source,
/// not here: the job has no copy of the metadata.
/// </remarks>
public sealed partial class TableDescriptorRegistry
{
    private static readonly JsonSerializerOptions Strict = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectNullableAnnotations = true,
        AllowDuplicateProperties = false,
    };

    private readonly Dictionary<string, TableDescriptor> _byTable = new(StringComparer.Ordinal);

    /// <param name="files">The descriptor files.</param>
    /// <param name="invariants">The record invariants, as the invariant registry takes them (<see cref="RecordInvariants.Entries"/>).</param>
    /// <exception cref="TableDescriptorException">The set is refused.</exception>
    public TableDescriptorRegistry(IEnumerable<TableDescriptorFile> files, IEnumerable<InvariantEntry> invariants)
    {
        ArgumentNullException.ThrowIfNull(files);
        ArgumentNullException.ThrowIfNull(invariants);

        var failures = new List<string>();
        var read = new List<(string File, TableDescriptor Descriptor)>();
        var unread = new HashSet<string>(StringComparer.Ordinal); // the tables of the files that could not be read: a file is named after its table
        foreach (var file in files)
        {
            if (!TryRead(file, failures, out var descriptor))
            {
                unread.Add(Path.GetFileNameWithoutExtension(file.Name));
                continue;
            }

            if (_byTable.TryAdd(descriptor.Table, descriptor))
            {
                read.Add((file.Name, descriptor));
            }
            else
            {
                failures.Add($"{file.Name}: the table '{descriptor.Table}' already has a descriptor.");
            }
        }

        var registered = invariants.ToLookup(entry => entry.TableLogicalName, entry => entry.Invariant.Name, StringComparer.OrdinalIgnoreCase);
        foreach (var (file, descriptor) in read)
        {
            failures.AddRange(ColumnFailures(descriptor)
                .Concat(descriptor.NameColumns.Except(descriptor.Columns, StringComparer.Ordinal).Select(name => $"the name column '{name}' is not one of the columns."))
                .Concat(ParentFailures(descriptor, unread, registered.Contains(descriptor.Table)))
                .Concat(descriptor.Invariants
                    .Where(name => !registered[descriptor.Table].Contains(name, StringComparer.Ordinal))
                    .Select(name => $"no invariant '{name}' is registered for the table."))
                .Concat(descriptor.TriggerPolicy is { } policy ? TriggerPolicyFailures(descriptor, policy) : [])
                .Select(reason => $"{file}: {reason}"));
        }

        failures.AddRange(CycleFailures(read));
        if (failures.Count > 0)
        {
            throw new TableDescriptorException(failures);
        }

        Tables = [.. _byTable.Keys.Order(StringComparer.Ordinal)];
        All = [.. Tables.Select(table => _byTable[table])];
    }

    /// <summary>The tables with a descriptor, in ordinal order.</summary>
    public IReadOnlyList<string> Tables { get; }

    /// <summary>The descriptors, in the order of <see cref="Tables"/>.</summary>
    public IReadOnlyList<TableDescriptor> All { get; }

    /// <summary>The descriptor of <paramref name="table"/> (its exact logical name), or null when the table has none.</summary>
    public TableDescriptor? Find(string table) => _byTable.GetValueOrDefault(table);

    private static bool TryRead(TableDescriptorFile file, List<string> failures, [NotNullWhen(true)] out TableDescriptor? descriptor)
    {
        try
        {
            descriptor = JsonSerializer.Deserialize<TableDescriptor>(file.Json, Strict);
        }
        catch (JsonException ex)
        {
            failures.Add($"{file.Name}: not a table descriptor. {ex.Message}");
            descriptor = null;
            return false;
        }

        // Checked before the descriptor stands under its table, so no later check meets a null or a blank name.
        var malformed = descriptor is null ? [null] : NamesOf(descriptor).Where(name => name is null || !LogicalName().IsMatch(name)).ToList();
        if (malformed.Count > 0)
        {
            failures.Add($"{file.Name}: a name is missing, or is not a lower-case logical name: {string.Join(", ", malformed.Select(name => $"'{name}'"))}.");
            descriptor = null;
            return false;
        }

        return descriptor is not null;
    }

    private static IEnumerable<string?> NamesOf(TableDescriptor descriptor) =>
        new string?[] { descriptor.Table, descriptor.EntitySet, descriptor.PrimaryKey, descriptor.AlternateKeyName }
            .Concat(descriptor.Columns)
            .Concat(descriptor.NameColumns)
            .Concat(descriptor.ParentLookups.SelectMany(l =>
                l is null ? [null] : new string?[] { l.Column, l.TargetTable, l.TargetEntitySet, l.NavigationProperty.ToLowerInvariant() }));

    private static IEnumerable<string> ColumnFailures(TableDescriptor descriptor)
    {
        if (descriptor.Columns.Count == 0)
        {
            yield return "it lists no columns.";
        }

        var held = descriptor.Columns.Concat(descriptor.ParentLookups.Select(l => l.Column)).ToList();
        foreach (var column in Repeated(held))
        {
            yield return $"the column '{column}' is listed more than once.";
        }

        foreach (var column in held.Where(column => LandingColumns.WriterOwned.Contains(column) || DontMonitorStamp.Names(column)).Distinct(StringComparer.Ordinal))
        {
            yield return $"the column '{column}' is set by the bulk writer, never by a mapping.";
        }
    }

    private IEnumerable<string> ParentFailures(TableDescriptor descriptor, HashSet<string> unread, bool hasRecordRules)
    {
        foreach (var lookup in descriptor.ParentLookups)
        {
            var target = Find(lookup.TargetTable);
            if (lookup.Reference && lookup.Deferred)
            {
                yield return $"the lookup '{lookup.Column}' to a reference table is deferred; the rows of '{lookup.TargetTable}' are there before the load.";
            }

            if (lookup.Optional && !lookup.Deferred)
            {
                yield return $"the lookup '{lookup.Column}' is optional and not deferred; only a lookup of the second pass can be left out.";
            }

            if (lookup.Optional && FilingColumnsOf(descriptor.Table).Contains(lookup.Column, StringComparer.Ordinal))
            {
                yield return $"the lookup '{lookup.Column}' is optional and files the row; a row is not loaded without its filing.";
            }

            if (lookup.Optional && hasRecordRules)
            {
                yield return $"the lookup '{lookup.Column}' is optional and the table has record rules; they would judge a row with a parent it is loaded without.";
            }

            if (lookup.Optional == string.IsNullOrWhiteSpace(lookup.WithoutIt))
            {
                yield return $"the lookup '{lookup.Column}' needs 'withoutIt' when it is optional, and only then.";
            }

            if (lookup.Reference && target is not null)
            {
                yield return $"the lookup '{lookup.Column}' calls '{lookup.TargetTable}' a reference table, and that table has a descriptor.";
            }
            else if (!lookup.Reference && target is null && !unread.Contains(lookup.TargetTable))
            {
                yield return $"the lookup '{lookup.Column}' points at '{lookup.TargetTable}', which has no descriptor and is not marked as a reference table.";
            }
            else if (target is not null && !string.Equals(target.EntitySet, lookup.TargetEntitySet, StringComparison.Ordinal))
            {
                yield return $"the lookup '{lookup.Column}' gives '{lookup.TargetEntitySet}' as the entity set of '{lookup.TargetTable}'; its descriptor says '{target.EntitySet}'.";
            }
        }
    }

    private static IEnumerable<string> FilingColumnsOf(string table) =>
        (RecordFilingLookups.ByTable.GetValueOrDefault(table) ?? []).Select(lookup => lookup.Column)
            .Concat((OwnershipLookups.ByTable.GetValueOrDefault(table) ?? []).Select(lookup => lookup.Column));

    /// <summary>
    /// The cycles among the lookups that order the load, a lookup to the own table included. One failure for each set of tables that
    /// reach each other, with the files of those tables and every lookup between them.
    /// </summary>
    private static IEnumerable<string> CycleFailures(List<(string File, TableDescriptor Descriptor)> read)
    {
        var parents = read.ToDictionary(
            r => r.Descriptor.Table, r => r.Descriptor.ParentLookups.Where(l => l.OrdersTheLoad).Select(l => l.TargetTable).ToList(), StringComparer.Ordinal);
        var ancestors = parents.Keys.ToDictionary(table => table, AncestorsOf, StringComparer.Ordinal);

        foreach (var cycle in read.Where(r => ancestors[r.Descriptor.Table].Contains(r.Descriptor.Table)).GroupBy(r => string.Join(',', CycleOf(r.Descriptor.Table))))
        {
            var tables = CycleOf(cycle.First().Descriptor.Table);
            var lookups = cycle.SelectMany(r => r.Descriptor.ParentLookups
                .Where(l => l.OrdersTheLoad && tables.Contains(l.TargetTable, StringComparer.Ordinal))
                .Select(l => $"'{r.Descriptor.Table}.{l.Column}'"));
            yield return $"{string.Join(", ", cycle.Select(r => r.File))}: the lookups {string.Join(", ", lookups)} form a cycle, so none of the tables "
                + $"{string.Join(", ", tables.Select(table => $"'{table}'"))} can load first. Mark the lookup that closes it as deferred.";
        }

        HashSet<string> AncestorsOf(string table)
        {
            var found = new HashSet<string>(StringComparer.Ordinal);
            var open = new Stack<string>([table]);
            while (open.TryPop(out var next))
            {
                foreach (var parent in parents.GetValueOrDefault(next, []).Where(found.Add))
                {
                    open.Push(parent);
                }
            }

            return found;
        }

        // The tables that are both above and below this one: itself, and those in a cycle with it.
        List<string> CycleOf(string table) =>
            [.. ancestors[table].Where(other => ancestors.TryGetValue(other, out var above) && above.Contains(table)).Order(StringComparer.Ordinal)];
    }

    private static IEnumerable<string> TriggerPolicyFailures(TableDescriptor descriptor, TriggerPolicyFacts policy)
    {
        foreach (var column in policy.PolicyColumns.Where(c => !descriptor.Holds(c)).Distinct(StringComparer.Ordinal))
        {
            yield return $"triggerPolicy names the column '{column}', which the descriptor does not hold.";
        }

        foreach (var column in Repeated(policy.PolicyColumns))
        {
            yield return $"triggerPolicy names the column '{column}' more than once.";
        }

        if (policy.RecordDateColumn is { } date && !policy.DateColumns.Contains(date, StringComparer.Ordinal))
        {
            yield return $"triggerPolicy's record date column '{date}' is not one of its date columns.";
        }

        var codes = policy.ActiveStatusCodes.Concat(policy.InactiveStatusCodes).ToList();
        if (codes.Count > 0 && policy.StatusColumn is null)
        {
            yield return "triggerPolicy lists status codes and names no status column.";
        }

        foreach (var code in Repeated(codes))
        {
            yield return $"triggerPolicy lists the status code {code} more than once.";
        }
    }

    private static IEnumerable<T> Repeated<T>(IEnumerable<T> values) => values.GroupBy(v => v).Where(g => g.Count() > 1).Select(g => g.Key);

    [GeneratedRegex(@"^[a-z][a-z0-9_]*\z", RegexOptions.CultureInvariant)]
    private static partial Regex LogicalName();
}
