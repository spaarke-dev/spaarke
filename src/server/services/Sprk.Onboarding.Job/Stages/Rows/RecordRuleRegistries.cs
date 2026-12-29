using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Invariants;
using Sprk.Onboarding.Job.Stages.Rows.Facts;

namespace Sprk.Onboarding.Job.Stages.Rows;

/// <summary>The record rules of one run.</summary>
/// <param name="Whole">Judges a row whose filing parents all have a record, or that has none.</param>
/// <param name="UnderBatchParent">Judges a row under a row of the batch: it knows no owner, so no row is accepted. Used under
/// <c>Stages/Validate</c> only.</param>
/// <param name="NumbersTaken">Which of the record numbers a record of Dataverse has. The rules ask it for events only.</param>
/// <param name="LoadingIdentity">The user that the job is.</param>
internal sealed record RecordRules(
    IRecordInvariantRegistry Whole, IRecordInvariantRegistry UnderBatchParent,
    Func<IReadOnlyCollection<RecordNumberKey>, InvariantWriteContext, CancellationToken, Task<IReadOnlySet<RecordNumberKey>>> NumbersTaken,
    Guid LoadingIdentity)
{
    /// <summary>The loaders of <see cref="Whole"/>.</summary>
    public IReadOnlyList<IReferenceFactLoader> Loaders { get; init; } = [];
}

/// <summary>
/// Builds the record rules of a run: the one module of the job that makes the registry and its fact loaders. Both registries hold
/// <see cref="RecordInvariants.Entries"/>; the second has the loaders of the first without the owner's answer and the owner's scope.
/// </summary>
/// <remarks>
/// <para>No loader fills <see cref="CoreAncestorStampCheck.IntermediateRow"/>, and <see cref="InheritedPermissionLoader"/> does no walk: both
/// have to be there before task 037 writes anything.</para>
/// <para>Component justification (CLAUDE.md section 11): Existing: <see cref="RecordInvariantRegistry"/>, which no host built. Extension: it
/// has no loader of its own. Cost of doing nothing: no row is judged before a person approves the import.</para>
/// </remarks>
internal class RecordRuleRegistries(IGenericEntityService dataverse, IOptions<ReservedUnitOptions> units, ILoggerFactory loggers)
{
    /// <summary>The rules of one run, over what Dataverse has now.</summary>
    /// <param name="owners">Answers who owns a row; the answers live as long as this run.</param>
    /// <param name="conferringColumns">The columns of a table that give somebody access, or null when they are not known.</param>
    /// <param name="ct">Cancels the reads.</param>
    /// <exception cref="StageRefusedException">A reserved unit is not exactly one, or the job stands in a unit that may not load.</exception>
    public virtual async Task<RecordRules> OfRunAsync(
        Func<IReadOnlyCollection<OwnerQuestion>, CancellationToken, Task<IReadOnlyDictionary<OwnerQuestion, OwnerAnswer>>> owners,
        Func<string, IReadOnlySet<string>?> conferringColumns, CancellationToken ct)
    {
        var scopes = await BusinessUnitScopes.ReadAsync(dataverse, units.Value, ct).ConfigureAwait(false);
        var plans = new MappingPlanSource(dataverse, (table, _) => Task.FromResult(conferringColumns(table)), loggers.CreateLogger<MappingPlanSource>());
        var recordTypes = new RecordTypeTableLoader(plans);
        IReferenceFactLoader numbers = new RecordNumberTakenLoader(dataverse);
        IReferenceFactLoader[] loaders =
        [
            new OwnerAnswerLoader(owners),
            new OwnerTeamScopeLoader(dataverse, scopes),
            numbers,
            new InheritedPermissionLoader(dataverse, recordTypes),
            recordTypes,
            new MappingPlanLoader(plans),
            new MappingParentLoader(dataverse, plans, _ => Task.FromResult(scopes.SecureOwnerTeam), loggers.CreateLogger<MappingParentLoader>()),
        ];
        return new RecordRules(RegistryOf(loaders), RegistryOf(WithoutOwner(loaders)), TakenAsync, scopes.LoadingIdentity) { Loaders = loaders };

        async Task<IReadOnlySet<RecordNumberKey>> TakenAsync(
            IReadOnlyCollection<RecordNumberKey> asked, InvariantWriteContext context, CancellationToken token)
        {
            var keys = asked.ToHashSet(RecordNumberKey.Comparer);
            var snapshot = new ReferenceSnapshot.Builder();
            await numbers.LoadIntoAsync([.. keys.Cast<object>()], context, snapshot, token).ConfigureAwait(false);
            var found = snapshot.Build();
            keys.RemoveWhere(key => found.Lookup(RecordNumberCheck.RecordNumberTaken, key).State == FactState.Absent);
            return keys;
        }
    }

    /// <summary>The loaders of the second registry: all but those of the owner's answer and the owner's scope.</summary>
    internal static IReadOnlyList<IReferenceFactLoader> WithoutOwner(IEnumerable<IReferenceFactLoader> loaders) =>
        [.. loaders.Where(loader => loader is not (OwnerAnswerLoader or OwnerTeamScopeLoader))];

    private static RecordInvariantRegistry RegistryOf(IEnumerable<IReferenceFactLoader> loaders) => new RecordInvariantRegistry(RecordInvariants.Entries, loaders);
}
