using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Invariants;

namespace Sprk.Onboarding.Job.Stages.Rows;

/// <summary>The field-mapping rules from one table to another, as a run uses them.</summary>
/// <param name="Target">The table whose rows are filled.</param>
/// <param name="Source">The table the values come from.</param>
/// <param name="Plan">The rules; <see cref="MappingPlanState.Undetermined"/> when they could not be read.</param>
internal sealed record FieldMappingPair(string Target, string Source, MappingPlan Plan);

/// <summary>
/// The field-mapping rules a load can use, read through the run's own <see cref="MappingPlanSource"/>, and their hash. The validation report
/// holds the hash; the load and the check after it compare it with the hash of the rules they use.
/// </summary>
/// <remarks>
/// <para><b>Which pairs.</b> Each table of the batch that is mapped from a filing parent, with each table that
/// <see cref="FieldMappingFromFilingParentDerivation"/> takes a source of. The job names no table.</para>
/// <para><b>One read.</b> The plans come from the loader the record rules use, which keeps every answer for the run, so the hash is of the rules
/// by which the rows are judged.</para>
/// <para>Component justification (CLAUDE.md section 11): Existing: <see cref="MappingPlanLoader"/>, which answers for the rows of a chunk.
/// Extension: a rule that no row uses yet is not asked for, and the shared project reports nothing. Cost of doing nothing: rules that change
/// after the approval are applied without anyone seeing it.</para>
/// </remarks>
internal static class FieldMappingRules
{
    private const string Form = "field-mapping-rules/1";

    /// <summary>What fills the rows of each table that is mapped from a filing parent, by table.</summary>
    public static IReadOnlyDictionary<string, FieldMappingFromFilingParentDerivation> Derivations { get; } = RecordInvariants.Entries
        .Where(entry => entry.Invariant is FieldMappingFromFilingParentDerivation)
        .ToDictionary(entry => entry.TableLogicalName, entry => (FieldMappingFromFilingParentDerivation)entry.Invariant, StringComparer.Ordinal);

    /// <summary>The rules of every pair that a load of <paramref name="tables"/> can use, in ordinal order of the target and then the source.</summary>
    /// <param name="tables">The tables of the batch.</param>
    /// <param name="loaders">The loaders of the run's record rules.</param>
    /// <param name="context">The context the rows are judged in.</param>
    /// <param name="ct">Cancels the read.</param>
    public static async Task<IReadOnlyList<FieldMappingPair>> ReadAsync(
        IEnumerable<string> tables, IReadOnlyList<IReferenceFactLoader> loaders, InvariantWriteContext context, CancellationToken ct)
    {
        List<(string Target, string Source)> pairs = [.. tables.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)
            .Where(Derivations.ContainsKey).SelectMany(table => Derivations[table].SourceTables.Select(source => (table, source)))];
        var snapshot = new ReferenceSnapshot.Builder();
        foreach (var loader in loaders.Where(loader => loader.Kind == MappingPlan.Fact))
        {
            await loader.LoadIntoAsync([.. pairs.Select(pair => (object)MappingPlanKey.OfTable(pair.Target, pair.Source))], context, snapshot, ct).ConfigureAwait(false);
        }

        var read = snapshot.Build();
        return [.. pairs.Select(pair => new FieldMappingPair(
            pair.Target, pair.Source,
            read.Lookup(MappingPlan.Fact, MappingPlanKey.OfTable(pair.Target, pair.Source)).TryGetValue(out var plan) ? plan : MappingPlan.Undetermined))];
    }

    /// <summary>
    /// The hash of the rules, in lower-case hex; null when the rules of a pair are not told, or a pair has more than one active profile.
    /// </summary>
    /// <remarks>Of each pair, in ordinal order: both tables, the profile or that there is none, and the active rules in the order they apply, each
    /// with its id, source and target column, both types, mapping type, default value, expression and execution order. Every part is written
    /// with its length, so two parts cannot read as one. Whether a column is field-secured is not in it.</remarks>
    public static string? HashOf(IEnumerable<FieldMappingPair> pairs)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        Add(Form);
        foreach (var (target, source, plan) in pairs.OrderBy(pair => pair.Target, StringComparer.Ordinal).ThenBy(pair => pair.Source, StringComparer.Ordinal))
        {
            var isTold = plan.State is MappingPlanState.NoProfile || (plan.State is MappingPlanState.Found && plan.ProfileId is not null);
            if (!isTold)
            {
                return null;
            }

            Add(target);
            Add(source);
            Add(plan.ProfileId?.ToString("D")); // null: no profile
            Number(plan.Rules.Length);
            foreach (var rule in plan.Rules)
            {
                Add(rule.Id.ToString("D"));
                Add(rule.SourceField);
                Add(rule.TargetField);
                Number(rule.SourceFieldType);
                Number(rule.TargetFieldType);
                Number(rule.MappingType);
                Add(rule.DefaultValue);
                Add(rule.Expression);
                Number(rule.ExecutionOrder);
            }
        }

        return Convert.ToHexStringLower(hash.GetHashAndReset());

        void Number(int value) => Add(value.ToString(CultureInfo.InvariantCulture));

        void Add(string? part)
        {
            var bytes = Encoding.UTF8.GetBytes(part ?? string.Empty);
            hash.AppendData(Encoding.ASCII.GetBytes(part is null ? "-;" : string.Create(CultureInfo.InvariantCulture, $"{bytes.Length}:")));
            hash.AppendData(bytes);
        }
    }
}
