// Compiled fixtures of the task 063 runner-core guards (RunnerCoreDependencyDirectionTests, OnBehalfOfProducerGuardTests,
// RunnerCoreConsumerCensusTests). They live in the TEST assembly, never a scanned one; each guard reads them as its planted
// must-fire and must-not-fire cases. Block namespaces, so they sit in their own file.

// =================================================================================================
// Fixtures, compiled into THIS assembly (never a scanned one). Their namespace stands in for the core's.
// =================================================================================================

#pragma warning disable CA1822, CS0169, IDE0051, IDE0052 // fixtures exist to be read as IL
namespace Spaarke.ArchTests.RunnerCoreFixtures.Runner
{
    using Sprk.Bff.Api.Services.Intake;

    /// <summary>A core type that depends on intake every way the compiled scan reads: a field, a call, a field load and a cast.</summary>
    internal sealed class PlantedIntakeDependentCore
    {
        private IntakeRunSnapshot? _snapshot;

        internal Guid RunId(Guid request) => IntakeRunStore.RunIdFor(request, "pass");

        internal TimeSpan Heartbeat() => IntakeRunStore.MaxClaimHeartbeat;

        internal bool IsSnapshot(object value) => value is IntakeRunSnapshot;
    }

    /// <summary>A generic core type whose base names an intake type as a generic argument.</summary>
    internal class PlantedIntakeGenericCore : List<IntakeRunClaim>
    {
    }

    /// <summary>Control: a core type that references only generic types.</summary>
    internal sealed class CleanCore
    {
        internal Guid Id { get; } = Guid.NewGuid();
    }
}
#pragma warning restore CA1822, CS0169, IDE0051, IDE0052

// =================================================================================================
// Compiled fixtures (never in a scanned assembly).
// =================================================================================================

#pragma warning disable CA1822 // fixtures exist to be read as IL
namespace Spaarke.ArchTests.RunnerCoreFixtures.OnBehalfOf
{
    using Sprk.Bff.Api.Services.Ai;
    using Sprk.Bff.Api.Services.Ai.PlaybookRuns;
    using Sprk.Bff.Api.Services.Ai.PublicContracts;

    internal sealed class PlantedProducer
    {
        internal RunIdentity TargetTyped(Guid a, Guid b)
        {
            RunIdentity identity = new(a, b);
            return identity;
        }

        internal RunIdentity WithExpression(RunIdentity identity, Guid b) => identity with { OnBehalfOf = b };

        internal PlaybookRunRecord Record(Guid b) =>
            new() { RunId = Guid.NewGuid(), State = PlaybookRunState.Running, StartedAt = DateTimeOffset.UnixEpoch, OnBehalfOf = b };

        internal async Task<PlaybookRunRecord> RecordAsync(Guid b)
        {
            await Task.Yield();
            return new() { RunId = Guid.NewGuid(), State = PlaybookRunState.Running, StartedAt = DateTimeOffset.UnixEpoch, OnBehalfOf = b };
        }

        internal bool Compare(PlaybookRunRecord run, Guid b) => run.OnBehalfOf == b;
    }

    // uac-r2 review of #4117: raw writes of the on-behalf-of column outside the run-record store (the literal, and the store's constant,
    // which the compiler folds into the same ldstr).
    internal sealed class PlantedColumnWriter
    {
        internal void ByLiteral(Microsoft.Xrm.Sdk.Entity row, Guid user) =>
            row["sprk_onbehalfofuser"] = new Microsoft.Xrm.Sdk.EntityReference("systemuser", user);

        internal void ByConstant(Microsoft.Xrm.Sdk.Entity row, Guid user) =>
            row[PlaybookRunRecordStore.OnBehalfOfColumn] = new Microsoft.Xrm.Sdk.EntityReference("systemuser", user);

        internal async Task ByConstantAsync(Microsoft.Xrm.Sdk.Entity row, Guid user)
        {
            await Task.Yield();
            row[PlaybookRunRecordStore.OnBehalfOfColumn] = new Microsoft.Xrm.Sdk.EntityReference("systemuser", user);
        }
    }
}
#pragma warning restore CA1822

// =================================================================================================
// Compiled fixtures (never in a scanned assembly).
// =================================================================================================

namespace Spaarke.ArchTests.RunnerCoreFixtures.JobTableCensus
{
    using Microsoft.Xrm.Sdk;
    using Spaarke.Dataverse;

    /// <summary>A handler that claims a job row with its own If-Match write: a third runner.</summary>
    internal sealed class PlantedClaimJobHandler(IGenericEntityService entities)
    {
        internal Task ClaimAsync(Guid runId, string version, CancellationToken ct) =>
            entities.UpdateIfRowVersionMatchesAsync("sprk_processingjob", runId, version,
                new Dictionary<string, object> { ["sprk_stagestatus"] = "{}" }, ct);
    }

    /// <summary>The runner core's row store, by name only (a stand-in for 063b's type).</summary>
    internal sealed class DurableRunRowStore<TState>
    {
        internal TState? State { get; set; }
    }

    /// <summary>A type that builds its own row store instead of going through the core's.</summary>
    internal sealed class PlantedRowStoreConsumer
    {
        internal object Build() => new DurableRunRowStore<string>();
    }

    /// <summary>Creates a durable run through the core's store.</summary>
    internal sealed class PlantedRunCreator(
        Sprk.Bff.Api.Services.Ai.DurableWorkflows.Runner.DurableRunRowStore<Sprk.Bff.Api.Services.Intake.IntakeRunState> runs)
    {
        internal async Task CreateAsync() => await runs.TryCreateRunAsync(null!, null!, CancellationToken.None);
    }

    /// <summary>Creates a run over documents through the core's store.</summary>
    internal sealed class PlantedDocumentRunCreator(Sprk.Bff.Api.Services.Ai.DurableWorkflows.Runner.DurableRunStore runs)
    {
        internal async Task CreateAsync() => await runs.TryCreateDocumentRunAsync(null!, null!, null!, CancellationToken.None);
    }

    /// <summary>The same, in a lambda.</summary>
    internal sealed class PlantedRunCreatorInALambda(
        Sprk.Bff.Api.Services.Ai.DurableWorkflows.Runner.DurableRunRowStore<Sprk.Bff.Api.Services.Intake.IntakeRunState> runs)
    {
        internal Func<Task> Create() => () => runs.TryCreateRunAsync(null!, null!, CancellationToken.None);
    }

    /// <summary>Control: reads a run through the core's store, and names the create without calling it.</summary>
    internal sealed class RunReader(
        Sprk.Bff.Api.Services.Ai.DurableWorkflows.Runner.DurableRunRowStore<Sprk.Bff.Api.Services.Intake.IntakeRunState> runs)
    {
        internal async Task<string> ReadAsync(Guid id) =>
            await runs.ReadRunAsync(id, CancellationToken.None) is null ? nameof(runs.TryCreateRunAsync) : "found";
    }

    /// <summary>A plain create of a job row: a table writer, not a claim writer.</summary>
    internal sealed class PlantedJobRowCreator(IGenericEntityService entities)
    {
        internal Task<Guid> CreateAsync(CancellationToken ct) => entities.CreateAsync(new Entity("sprk_processingjob"), ct);
    }

    /// <summary>An Office-style writer through the job service.</summary>
    internal sealed class PlantedOfficeJobWriter(IProcessingJobService jobs)
    {
        internal Task UpdateAsync(Guid id, CancellationToken ct) => jobs.UpdateProcessingJobAsync(id, new { Status = 2 }, ct);
    }

    /// <summary>Control: an If-Match write on another table.</summary>
    internal sealed class OtherTableClaimWriter(IGenericEntityService entities)
    {
        internal Task ClaimAsync(Guid id, string version, CancellationToken ct) =>
            entities.UpdateIfRowVersionMatchesAsync("sprk_document", id, version, new Dictionary<string, object>(), ct);
    }

    /// <summary>Control: reads the job table, writes nothing.</summary>
    internal sealed class JobTableReader(IGenericEntityService entities)
    {
        internal Task<Entity> ReadAsync(Guid id, CancellationToken ct) => entities.RetrieveAsync("sprk_processingjob", id, ["sprk_status"], ct);
    }
}
