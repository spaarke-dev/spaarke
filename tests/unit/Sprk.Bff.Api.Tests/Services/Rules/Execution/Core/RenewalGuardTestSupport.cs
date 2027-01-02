using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using NodaTime;
using Spaarke.Dataverse;
using Spaarke.Rules.Bundles;
using Spaarke.Rules.Evaluation;
using Spaarke.Rules.Evaluation.Cycles;
using Spaarke.Rules.Plans;
using Spaarke.Scheduling;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Sprk.Bff.Api.Services.Rules.Execution.Core;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Ip;
using Sprk.Bff.Api.Services.Rules.Facts;
using Sprk.Bff.Api.Services.Rules.Store;
using Sprk.Bff.Api.Tests.TestInfrastructure;

namespace Sprk.Bff.Api.Tests.Services.Rules.Execution.Core;

/// <summary>
/// The renewal guards of a plan executor under test (task 405n): the real guard and proof over a rows service and a lease, with inputs that are
/// <see cref="Now"/> until a test changes them. <see cref="InputsOf"/> gives a request the inputs that are equal to it. It refuses the callers the real reader
/// refuses: that check is the reader's own (<see cref="RenewalInputsReader.ReadAsync"/>).
/// </summary>
internal sealed class RenewalInputsDouble : RenewalInputsReader
{
    private readonly IGenericEntityService _rows;

    public RenewalInputsDouble(IGenericEntityService rows, bool switchedOn = true)
        : base(rows, new ServiceCollection().BuildServiceProvider(), TimeProvider.System, RenewalGuards.Switch(switchedOn), NullLogger<RenewalInputsReader>.Instance) => _rows = rows;

    /// <summary>Every fact that counts, unknown.</summary>
    public static Spaarke.Rules.Evaluation.FactSnapshot Facts(params (string Name, FactValue Value)[] known) => Spaarke.Rules.Evaluation.FactSnapshot.Create(
        RenewalInputsFingerprint.Facts.Where(f => f.Value.IsInput)
            .Select(f => KeyValuePair.Create(f.Key, known.Where(k => k.Name == f.Key).Select(k => k.Value).DefaultIfEmpty(FactValue.Null).First())));

    /// <summary>The inputs of a test's world, its renewal rows aside.</summary>
    public static RenewalInputsRead Now(Guid rightId) =>
        new("ASSET.GRANT.RECORDED", new LocalDate(2026, 1, 1), rightId, "sha256:" + new string('9', 64), Facts(), []);

    /// <summary>The inputs that are equal to <see cref="Now"/> for every renewal part of <paramref name="plan"/>; null when it has none.</summary>
    public static RenewalInputs? InputsOf(OutcomePlan plan, Guid rightId, Func<RenewalInputsRead, RenewalInputsRead>? with = null) =>
        HasRenewalPart(plan) ? Of(plan, null, (with ?? (n => n))(Now(rightId)), _ => "RENEWAL", (_, _) => null) : null;

    /// <summary>What a test changes about the inputs as they are read; null: the Action is gone.</summary>
    public Func<RenewalInputsRead, RenewalInputsRead?> With { get; set; } = n => n;

    /// <summary>Runs at the start of every read: a fault, or another writer.</summary>
    public Action? BeforeRead { get; set; }

    public int Reads { get; private set; }

    /// <summary>The run's Action is about the run's right: what the real reader makes of an Action is <see cref="RenewalWorld"/>'s and <see cref="MovedActionTests"/>' subject.</summary>
    public override Task<RunActionNow> ReadRunActionAsync(PlanExecutionRequest request, CancellationToken ct) => Task.FromResult(new RunActionNow(null, request.RightId, null));

    protected override async Task<RenewalInputsRead?> ReadAsAsync(PlanExecutionRequest request, FactCaller caller, RunActionNow? action, CancellationToken ct)
    {
        Reads++;
        BeforeRead?.Invoke();
        return With(Now(request.RightId) with { Rows = await IpRenewalRowReader.ReadRightAsync(_rows, request.RightId, ct) });
    }

    public override Task<RenewalInputs?> RecordAsync(
        OutcomePlan plan, ReleaseBundleContent content, string releaseContentHash, Sprk.Bff.Api.Services.Rules.Facts.FactSnapshot facts, string actionTypeCode,
        LocalDate actionBaseDate, Guid rightId, CancellationToken ct) => Task.FromResult(InputsOf(plan, rightId));
}

/// <summary>Builds the guards, and an executor with them, for a test.</summary>
internal static class RenewalGuards
{
    /// <summary>The renewal switch (<c>Rules:IpRenewals:Enabled</c>), on or off.</summary>
    public static IOptions<IpRenewalsOptions> Switch(bool on) => Options.Create(new IpRenewalsOptions { Enabled = on });

    /// <summary>The calendars of a test plan's release, with their zones: a renewal is raised only when they could be read.</summary>
    public static IReadOnlyDictionary<string, string> Zones { get; } = new Dictionary<string, string>(StringComparer.Ordinal) { ["USPTO"] = "America/New_York" };

    /// <summary>The application over an environment that holds no row the guards ask for.</summary>
    public static IGenericEntityService NoRows()
    {
        var entities = new Mock<IGenericEntityService>(MockBehavior.Strict);
        entities.Setup(e => e.GetCurrentIdentityIdAsync(It.IsAny<CancellationToken>())).ReturnsAsync(Guid.Parse("0405a000-0000-4000-8000-0000000000aa"));
        entities.Setup(e => e.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>())).ReturnsAsync(() => new EntityCollection());
        NoRuns(entities);
        return entities.Object;
    }

    /// <summary>No run row is there, as Dataverse says it: nobody left out a Task (task 408b-2).</summary>
    public static void NoRuns(Mock<IGenericEntityService> entities) =>
        entities.Setup(e => e.RetrieveAsync(RunRecorder.RunEntity, It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .Returns(() => Task.FromException<Entity>(new System.ServiceModel.FaultException<OrganizationServiceFault>(
                new OrganizationServiceFault { ErrorCode = -2147220969, Message = "Does Not Exist" })));

    /// <summary>IP's reader of the reinstatements <paramref name="records"/> gives at each read; a fault it throws is a query that failed.</summary>
    public static IpReinstatementReader Reinstatements(Func<IReadOnlyList<Entity>> records)
    {
        var entities = new Mock<IGenericEntityService>(MockBehavior.Strict);
        entities.Setup(e => e.RetrieveMultipleAsync(It.Is<QueryExpression>(q => Shared.Ip.IpReinstatementSamples.IsSearch(q)), It.IsAny<CancellationToken>()))
            .Returns(() => Task.FromResult(new EntityCollection([.. records()])));
        return Shared.Ip.IpReinstatementSamples.Reader(entities.Object);
    }

    /// <summary><paramref name="facts"/> with what the fact document says of the right's reinstatements in <paramref name="records"/>, by IP's own reader: nothing
    /// without one (task 405d).</summary>
    public static Spaarke.Rules.Evaluation.FactSnapshot WithReinstatement(
        Spaarke.Rules.Evaluation.FactSnapshot facts, Guid rightId, IReadOnlyList<Entity> records)
    {
        var reader = Reinstatements(() => records);
        IReadOnlyList<KeyValuePair<string, FactValue>> said = reader.ReadAsync([rightId], reader.NewIdentities(), IpReinstatementReader.EveryRecord, CancellationToken.None).GetAwaiter().GetResult()[rightId] switch
        {
            IpLastingReinstatement.Found found =>
            [
                new("asset.renewal.reinstatement.skippedThroughPeriod", found.Limit is { } limit ? FactValue.OfInteger(limit) : FactValue.Null),
                new("asset.renewal.reinstatement.reinstatedOn", FactValue.OfDate(LocalDate.FromDateOnly(found.Facts.Answers.ReinstatedOn))),
                new("asset.renewal.reinstatement.hasDesignItemRows", FactValue.OfBoolean(found.Facts.HasDesignItemRows)),
            ],
            IpLastingReinstatement.NotTrusted => [new("asset.unavailableFacts", FactValue.OfCodes(["renewal.reinstatement"]))],
            _ => [],
        };
        return Spaarke.Rules.Evaluation.FactSnapshot.Create(
            facts.Names.Select(n => KeyValuePair.Create(n, facts.TryGet(n, out var value) ? value : FactValue.Null)).Concat(said));
    }

    /// <summary>The real W3 over <paramref name="entities"/>, for its state read only.</summary>
    public static IpRenewalPeriodWriter StateReader(IGenericEntityService entities)
    {
        var lease = new ProcessLocalScheduledJobLease();
        return new IpRenewalPeriodWriter(entities, new RecordOwnershipResolverDouble(), lease,
            new IpRenewalDecisionWriter(entities, lease, new NoEngineRenewalTaskConfirmation(), _ => throw new InvalidOperationException("reads only"),
                (_, _) => throw new InvalidOperationException("reads only"), Shared.Ip.IpPeriodCloseSamples.NoDecisionChange, TimeProvider.System, Shared.Ip.IpReinstatementSamples.NoneReader(), Shared.Ip.IpPeriodCloseSamples.NoStatements(), NullLogger<IpRenewalDecisionWriter>.Instance),
            Shared.Ip.IpReinstatementSamples.NoneReader(), new Integration.DataMutation.CoreAncestorStamping.StampWorld().Restamper,
            NullLogger<IpRenewalPeriodWriter>.Instance);
    }

    public static RenewalRightGuard Guard(IGenericEntityService? entities = null, RenewalInputsReader? inputs = null, IScheduledJobLease? lease = null, IpReinstatementReader? reinstatements = null)
    {
        var rows = entities ?? NoRows();
        return new RenewalRightGuard(lease ?? new ProcessLocalScheduledJobLease(), StateReader(rows), inputs ?? new RenewalInputsDouble(rows), rows,
            reinstatements ?? Shared.Ip.IpReinstatementSamples.NoneReader(), NullLogger<RenewalRightGuard>.Instance);
    }

    /// <summary>A plan executor with the guards over <paramref name="entities"/> (none: an environment with no rows).</summary>
    public static PlanExecutor Executor(
        OutcomeHandlerRegistry handlers, IEngineEventCreator creator, GateSettings? settings = null, ILogger<PlanExecutor>? logger = null,
        IGenericEntityService? entities = null, RenewalInputsReader? inputs = null, IScheduledJobLease? lease = null, IGenericEntityService? tasks = null,
        IpReinstatementReader? reinstatements = null, RunRecorder? runs = null) =>
        new(handlers, creator, settings ?? GateSettings.None, Guard(entities, inputs, lease, reinstatements), new RenewalPeriodTaskGuard(tasks ?? NoRows(), NullLogger<RenewalPeriodTaskGuard>.Instance),
            Events(tasks ?? NoRows()), runs ?? new RunRecorder(tasks ?? NoRows(), new RecordOwnershipResolverDouble(), TimeProvider.System, NullLogger<RunRecorder>.Instance),
            logger ?? NullLogger<PlanExecutor>.Instance);

    /// <summary>The engine's Event writer over <paramref name="entities"/>.</summary>
    public static EngineEventWriter Events(IGenericEntityService entities) =>
        new(entities, FailClosedManualValueGuard.Instance, NullLogger<EngineEventWriter>.Instance);

    /// <summary>Raises the context's period as the executor does: one pass through the guard, then the handler with its proof.</summary>
    public static async Task<OutcomeApplyResult> RaiseAsync(
        IRenewalOutcomeHandler handler, OutcomeContext context, IGenericEntityService entities, CancellationToken ct = default)
    {
        // The comparison is the guard's own subject (RenewalGuardTests, RenewalExecutorGuardTests): here the plan is always the one of now.
        var inputs = new RenewalInputsDouble(entities) { With = n => n with { Rows = [] } };
        await using var session = Guard(entities, inputs).Begin(context.Request);
        var pass = await session.PassAsync(context.Intent.Rule.RuleKey, ((RaiseRenewalIntent)context.Intent).PeriodNumber, [], raises: true, ct);
        return await handler.RaiseAsync(context, pass.Proof!, ct);
    }
}
