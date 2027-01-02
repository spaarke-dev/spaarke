using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Ip;
using Spaarke.Rules.Model;
using Spaarke.Scheduling;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Services.Rules.Closures;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Ip;
using Sprk.Bff.Api.Tests.Services.Rules.Execution.Outcomes.Events;
using Sprk.Bff.Api.Tests.Services.Rules.Execution.Outcomes.Ip;
using Sprk.Bff.Api.Tests.TestInfrastructure;

namespace Sprk.Bff.Api.Tests.Services.Rules.Closures;

/// <summary>
/// spaarke-rules-engine-r1 task 405b part 1: <see cref="ClosureTestRig"/> with IP's side of a renewal attached. The REAL
/// <see cref="IpRenewalDecisionWriter"/> (W5) runs over an in-memory renewal row and asks the REAL <see cref="EngineRenewalTaskConfirmation"/>, which reads
/// the rig's Tasks and closure records; the close's own read of IP's renewal row answers from the same row. So a close is recorded at IP only when every
/// trust check between the two really passes.
/// </summary>
internal sealed class RenewalClosureTestRig
{
    internal const int Period = 3;
    internal const string Due = "period:3/due";
    internal const string Grace = "period:3/grace";
    internal const string Instruction = "period:3/instruction";
    internal static readonly Guid DueTask = Guid.Parse("40500000-0000-4000-8000-0000000000a1");
    internal static readonly Guid GraceTask = Guid.Parse("40500000-0000-4000-8000-0000000000a2");
    internal static readonly Guid InstructionTask = Guid.Parse("40500000-0000-4000-8000-0000000000a3");
    internal static readonly Guid OtherPerson = Guid.Parse("40500000-0000-4000-8000-000000000002");
    internal static readonly Guid Renewal = IpRenewalRowId.RowIdOf(ClosureTestRig.Right, null, Period);
    internal static readonly string Outcome = nameof(ContentCompletionOutcome.Completed);

    private readonly Mock<IGenericEntityService> _ip = new(MockBehavior.Strict);
    private readonly IScheduledJobLease _lease = new ProcessLocalScheduledJobLease();

    public RenewalClosureTestRig(bool enabled = true)
    {
        Enabled = enabled;
        Mistakes = new MistakeRecords(() => RenewalRow is { } row ? [row] : []);
        Rig.OtherTables = query =>
        {
            if (query.EntityName != IpRenewalPeriodWriter.Table)
                return new EntityCollection();
            StateReads.Add(((Guid)query.Criteria.Conditions.Single().Values.Single(), Rig.Writes.Count, Rig.ConfirmRuns.Count));
            OnStateRead?.Invoke();
            if (FailStateReads)
                throw new TimeoutException("secret-77: the renewal state read timed out");
            return new EntityCollection(RenewalRow is { } row && StateReads[^1].Row == row.Id ? [row.To(query.ColumnSet)] : []);
        };
        foreach (var (id, member) in new[] { (DueTask, Due), (GraceTask, Grace), (InstructionTask, Instruction) })
        {
            Rig.Rows[id] = ClosureTestRig.RenewalTask(id, member);
            Rig.LoneRules[(EventOutcomeTestData.RuleKey, 3, member)] = new ClosureLoneRule(ContentCloseMode.Quick, ContentTaskClass.Recommended);
        }

        Rig.CatalogOverride = EventOutcomeTestData.Catalog(
            """{ "outcome": "Abandoned", "completionAction": "US.TM.RENEWAL.FILED" }, { "outcome": "Waived" }, { "outcome": "Extended" }""");
        RenewalRow = RowOf(Period);

        _ip.Setup(e => e.GetCurrentIdentityIdAsync(It.IsAny<CancellationToken>())).ReturnsAsync(ClosureTestRig.Engine);
        _ip.Setup(e => e.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .Returns(async (QueryExpression q, CancellationToken ct) =>
            {
                OnIpRead?.Invoke();
                ct.ThrowIfCancellationRequested();
                IpReads++;
                if (HangIp)
                    await Task.Delay(Timeout.Infinite, ct);
                if (FailIpReads)
                    throw new TimeoutException("the renewal read timed out");
                var id = (Guid)q.Criteria.Conditions.Single().Values.Single();
                Entity? found = q.EntityName switch
                {
                    IpRenewalPeriodWriter.Table when id == RenewalRow?.Id => RenewalRow,
                    IpRenewalPeriodWriter.RightTable when id == ClosureTestRig.Right =>
                        new Entity(IpRenewalPeriodWriter.RightTable, id) { ["statecode"] = new OptionSetValue(0) },
                    _ => null,
                };
                return new EntityCollection(found is null ? [] : [found.To(q.ColumnSet)]);
            });
        _ip.Setup(e => e.ExecuteTransactionAsync(It.IsAny<IReadOnlyList<OrganizationRequest>>(), It.IsAny<CancellationToken>()))
            .Returns((IReadOnlyList<OrganizationRequest> requests, CancellationToken ct) =>
            {
                ct.ThrowIfCancellationRequested();
                var update = requests.Should().ContainSingle().Which.Should().BeOfType<UpdateRequest>().Subject.Target;
                update.Id.Should().Be(RenewalRow!.Id);
                OnIpWrite?.Invoke();
                IpWrites++;
                foreach (var (column, value) in update.Attributes)
                    RenewalRow![column] = value;
                RenewalRow!.RowVersion = (long.Parse(RenewalRow.RowVersion) + 1).ToString();
                return Task.CompletedTask;
            });

        Rig.Register = services => services
            .AddSingleton<IOptions<IpRenewalsOptions>>(_ => Switch)
            .AddSingleton<TimeProvider>(Clock)
            .AddSingleton(_ => Mistakes.Statements())
            .AddTransient(_ => // transient, so that each ask of one close is counted
            {
                WriterAsked++;
                return Writer();
            });
    }

    public ClosureTestRig Rig { get; } = new();

    /// <summary>Task 405ad: what people stated about the period (nothing, unless the test states it).</summary>
    public MistakeRecords Mistakes { get; }

    private readonly IpRenewalsOptions _switch = new();

    /// <summary>The switch, as the one options instance everything reads, so a test can also turn it off during a close.</summary>
    public bool Enabled
    {
        get => _switch.Enabled;
        set => _switch.Enabled = value;
    }

    public IOptions<IpRenewalsOptions> Switch => Options.Create(_switch);

    public FakeTimeProvider Clock { get; } = new(new DateTimeOffset(2027, 1, 20, 12, 0, 0, TimeSpan.Zero));

    /// <summary>IP's renewal row of the period (null: IP has none).</summary>
    public Entity? RenewalRow { get; set; }

    /// <summary>How many times W5 wrote, and how many reads it made.</summary>
    public int IpWrites { get; private set; }

    public int IpReads { get; private set; }

    /// <summary>How many times a close asked for W5 at all.</summary>
    public int WriterAsked { get; private set; }

    public bool FailIpReads { get; set; }

    /// <summary>While set, W5's read never answers; it ends only with its token.</summary>
    public bool HangIp { get; set; }

    /// <summary>The close's own reads of IP's renewal row: the row asked for, and how many closes and records had been written by then.</summary>
    public List<(Guid Row, int Writes, int Records)> StateReads { get; } = [];

    public bool FailStateReads { get; set; }

    /// <summary>Runs as the close reads IP's renewal row.</summary>
    public Action? OnStateRead { get; set; }

    /// <summary>Runs as W5 reads, before the read looks at its own token.</summary>
    public Action? OnIpRead { get; set; }

    /// <summary>Runs just before W5's write lands.</summary>
    public Action? OnIpWrite { get; set; }

    public bool PaidAtIp => RenewalRow?.GetAttributeValue<OptionSetValue>("sprk_outcome")?.Value == (int)IpFactCodes.OutcomePaid;

    public DateTime? PaidOnAtIp => RenewalRow?.GetAttributeValue<DateTime?>("sprk_paidon");

    /// <summary>IP recorded the period paid itself (another channel, or its own raise).</summary>
    public void PaidByAnotherChannel()
    {
        RenewalRow!["sprk_outcome"] = new OptionSetValue((int)IpFactCodes.OutcomePaid);
        RenewalRow["sprk_paidon"] = new DateTime(2027, 1, 10);
    }

    /// <summary>IP's row of a period, not paid.</summary>
    private static Entity RowOf(int period) => new(IpRenewalPeriodWriter.Table, IpRenewalRowId.RowIdOf(ClosureTestRig.Right, null, period))
    {
        ["createdby"] = new EntityReference("systemuser", ClosureTestRig.Engine),
        ["sprk_rightid"] = new EntityReference("sprk_ipright", ClosureTestRig.Right),
        ["sprk_periodnumber"] = period,
        ["sprk_duedate"] = new DateTime(2027, 3, 1),
        ["sprk_graceperiodend"] = new DateTime(2027, 9, 1),
        RowVersion = "1",
    };

    /// <summary>Makes the due Task and IP's row those of another period, or of one whose keys have a mark.</summary>
    public void UsePeriod(int period, string? mark = null)
    {
        var member = Spaarke.Rules.Evaluation.Cycles.CycleMemberKeys.Of(period, "due", mark);
        Rig.Rows[DueTask] = ClosureTestRig.RenewalTask(DueTask, member);
        Rig.LoneRules[(EventOutcomeTestData.RuleKey, 3, member)] = new ClosureLoneRule(ContentCloseMode.Quick, ContentTaskClass.Recommended);
        RenewalRow = RowOf(period);
    }

    /// <summary>The key of the period's one completion Action, for whichever side records it.</summary>
    public static string ActionKey => KeyOf(Period);

    public static string KeyOf(int period) => CompletionActionKey.For(ClosureTestRig.Right, EventOutcomeTestData.RenewalFiled, period);

    /// <summary>The Task's one closure record, whatever it is closed as.</summary>
    public static Guid RecordId(Guid task) =>
        RunRecorder.RunIdFor(ClosureTestRig.SourceAction, ClosureTestRig.Right, RunRecorder.ClosurePassKey(task));

    public RulesRunState? Record(Guid task) =>
        Rig.ConfirmRuns.TryGetValue(RecordId(task), out var row) ? RulesRunState.TryParse(row.GetAttributeValue<string>(RunRecorder.ResultColumn)) : null;

    public EngineRenewalTaskConfirmation Confirmation() =>
        new(Rig.Dataverse.Object, Rig.Runs(), Switch, NullLogger<EngineRenewalTaskConfirmation>.Instance);

    public IpRenewalDecisionWriter Writer() => new(_ip.Object, _lease, Confirmation(),
        _ => throw new InvalidOperationException("the outcome entry reads no decision record"),
        (_, _) => throw new InvalidOperationException("the outcome entry writes no decision record"),
        Shared.Ip.IpPeriodCloseSamples.NoDecisionChange, Clock, Shared.Ip.IpReinstatementSamples.NoneReader(), Shared.Ip.IpPeriodCloseSamples.NoStatements(), NullLogger<IpRenewalDecisionWriter>.Instance);

    /// <summary>
    /// Closes <paramref name="task"/>. A first close as Completed names a date, as it must (<see cref="CloseWithoutADateAsync"/> names none); today unless the
    /// test gives one. A repeat names one only when the test does.
    /// </summary>
    public Task<ClosureResult> CloseAsync(
        Guid task, string outcome = nameof(ContentCompletionOutcome.Completed), DateOnly? on = null, Guid? by = null, CancellationToken ct = default) =>
        SendAsync(task, outcome, on ?? (outcome == Outcome && Rig.Status(task) == EventStatusCode.Open ? ClosureTestRig.Today : null), by, ct);

    /// <summary>The same close with no completion date in the request.</summary>
    public Task<ClosureResult> CloseWithoutADateAsync(Guid task, string outcome = nameof(ContentCompletionOutcome.Completed)) =>
        SendAsync(task, outcome, on: null, by: null, CancellationToken.None);

    private Task<ClosureResult> SendAsync(Guid task, string outcome, DateOnly? on, Guid? by, CancellationToken ct) =>
        Rig.Service()
.CloseAsync(task, ClosureTestRig.Request(outcome, on),
            by is { } person ? Rig.Caller() with { SystemUserId = person } : Rig.Caller(), bulk: false, "corr-405b", ct);
}
