using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.RecordCreation;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 023 (FR-06, FR-14; design §5.5.5): the status rules' pure logic. The lifecycle and the ST.27 state and
/// stage are derived from the stage row (the state of a Closed right from the closed-reason row); a close needs a closed reason; a
/// write that names the lifecycle is refused; a move to Approved to file stamps what the caller gave none of. Domain-logic tests
/// (ADR-038): no mocks, no I/O; the reads are plain reader delegates and the cores run with no caller.
/// </summary>
public class IpStatusRulesTests
{
    // The global choices (docs/data-model): lifecycle, ST.27 state and stage, IP type.
    private const long Planned = 659490000, Pending = 659490001, InForce = 659490002, Closed = 659490003;
    private const long Active = 659490000, NotActive = 659490001, Terminated = 659490002, Unspecified = 659490003;
    private const long StageFiling = 659490000, StageTermination = 659490005, StageUnspecified = 659490006;
    private const long Patent = 100000000, Trademark = 100000001;

    private static readonly Guid Filed = Guid.Parse("a0230000-0000-4000-8000-000000000001");
    private static readonly Guid Draft = Guid.Parse("a0230000-0000-4000-8000-000000000002");
    private static readonly Guid NationalPhase = Guid.Parse("a0230000-0000-4000-8000-000000000003");
    private static readonly Guid ClosedStage = Guid.Parse("a0230000-0000-4000-8000-000000000004");
    private static readonly Guid Granted = Guid.Parse("a0230000-0000-4000-8000-000000000005");
    private static readonly Guid TrademarkStage = Guid.Parse("a0230000-0000-4000-8000-000000000006");
    private static readonly Guid NoLifecycleStage = Guid.Parse("a0230000-0000-4000-8000-000000000007");
    private static readonly Guid NotFiled = Guid.Parse("a0230000-0000-4000-8000-0000000000a1");
    private static readonly Guid NationalPhaseFiled = Guid.Parse("a0230000-0000-4000-8000-0000000000a2");
    private static readonly Guid Abandoned = Guid.Parse("a0230000-0000-4000-8000-0000000000a3");
    private static readonly Guid StopProsecution = Guid.Parse("a0230000-0000-4000-8000-0000000000a4");
    private static readonly Guid Expired = Guid.Parse("a0230000-0000-4000-8000-0000000000a5");
    private static readonly Guid NoStateReason = Guid.Parse("a0230000-0000-4000-8000-0000000000a6");
    private static readonly Guid NoFlagReason = Guid.Parse("a0230000-0000-4000-8000-0000000000a7");
    private static readonly Guid NullFlagReason = Guid.Parse("a0230000-0000-4000-8000-0000000000a8");
    private static readonly Guid MaybeFlagReason = Guid.Parse("a0230000-0000-4000-8000-0000000000a9");
    private static readonly Guid Missing = Guid.Parse("a0230000-0000-4000-8000-0000000000ff");

    private static Entity Stage(string code, long ipType, long lifecycle, long? state, long? stage) => new("sprk_ipstage_ref")
    {
        ["sprk_code"] = code,
        ["sprk_iptype"] = ipType.ToString(),
        ["sprk_lifecycle"] = lifecycle.ToString(),
        ["sprk_st27state"] = state?.ToString(),
        ["sprk_st27stage"] = stage?.ToString(),
    };

    private static Entity Reason(string code, bool nonRoutine, long? state, bool continued = false) => new("sprk_ipclosedreason_ref")
    {
        ["sprk_code"] = code,
        ["sprk_nonroutine"] = nonRoutine ? "true" : "false",
        ["sprk_st27state"] = state?.ToString(),
        ["sprk_continuedinlaterfilings"] = continued ? "true" : "false",
    };

    /// <summary>
    /// A closed-reason row as the BFF's reader builds it (<c>OwnedChildWrite.CallerDisplayRecords</c>): every column asked is present,
    /// and a column the record has no value for is present with a <c>null</c> value. Task 029f review F3.
    /// </summary>
    private static Entity AskedReason(string code, string? nonRoutine) => new("sprk_ipclosedreason_ref")
    {
        ["sprk_code"] = code,
        ["sprk_nonroutine"] = nonRoutine,
        ["sprk_st27state"] = NotActive.ToString(),
        ["sprk_continuedinlaterfilings"] = null,
    };

    /// <summary>The reference rows of the seed these tests need (task 017's mapping), and how often each table was read.</summary>
    private sealed class Reference
    {
        private readonly Dictionary<Guid, Entity> _rows = new()
        {
            [Filed] = Stage("FILED", Patent, Pending, Active, StageFiling),
            [Draft] = Stage("DRAFT", Patent, Planned, Unspecified, StageUnspecified),
            [NationalPhase] = Stage("NATIONAL_PHASE", Patent, Pending, Active, StageFiling),
            [ClosedStage] = Stage("CLOSED", Patent, Closed, Unspecified, StageTermination),
            [Granted] = Stage("GRANTED", Patent, InForce, Active, 659490003),
            [TrademarkStage] = Stage("PUBLISHED_FOR_OPPOSITION", Trademark, Pending, Active, 659490002),
            [NoLifecycleStage] = new Entity("sprk_ipstage_ref") { ["sprk_code"] = "BROKEN", ["sprk_iptype"] = Patent.ToString() },
            [NotFiled] = Reason("NOT_FILED", false, Unspecified),
            [NationalPhaseFiled] = Reason("NATIONAL_PHASE_FILED", false, Terminated, continued: true),
            [Abandoned] = Reason("ABANDONED", true, NotActive),
            [StopProsecution] = Reason("STOP_PROSECUTION", true, NotActive),
            [Expired] = Reason("EXPIRED", false, Terminated),
            [NoStateReason] = Reason("BROKEN", false, null),
            [NoFlagReason] = new Entity("sprk_ipclosedreason_ref") { ["sprk_code"] = "NOFLAG", ["sprk_st27state"] = NotActive.ToString() },
            [NullFlagReason] = AskedReason("NULLFLAG", null),
            [MaybeFlagReason] = AskedReason("MAYBEFLAG", "maybe"),
        };

        public List<(string Table, Guid Id)> Reads { get; } = [];

        public InvoiceFamilyCoreRecordGuard.RecordLookup Reader => (table, id, columns, _) =>
        {
            Reads.Add((table, id));
            return Task.FromResult<Entity?>(_rows.TryGetValue(id, out var row) && row.LogicalName == table ? row : null);
        };
    }

    private static IpRuleRow Right(long ipType, Guid? stage, Guid? reason = null, params (string Column, object? Value)[] more)
    {
        var values = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase) { [IpIdentity.IpTypeColumn] = ipType };
        if (stage is { } s)
            values[IpClassificationRules.StageColumn] = s;
        if (reason is { } r)
            values[IpStatusRules.ClosedReasonColumn] = r;
        foreach (var (column, value) in more)
            values[column] = value;
        return new IpRuleRow("sprk_ipright", values);
    }

    private static async Task<IpStatusRules.Resolution> Resolve(IpRuleRow row, Reference? reference = null) =>
        await IpStatusRules.ResolveAsync(row, (reference ?? new Reference()).Reader, CancellationToken.None);

    // =====================================================================================
    // Lifecycle and ST.27 from the stage (acceptance 1, 5)
    // =====================================================================================

    [Fact]
    public async Task SettingStageFiled_OnAPatent_SetsLifecyclePending_AndTheStageRowsSt27State_AndStage()
    {
        var resolution = await Resolve(Right(Patent, Filed));

        resolution.Refusal.Should().BeNull();
        resolution.Derived.Should().Be(new IpStatusRules.Derived(Pending, Active, StageFiling));
    }

    [Fact]
    public async Task CheckAsync_OnAFiledPatent_AddsTheThreeDerivedColumns_AsChoiceNumbers()
    {
        var result = await IpStatusRules.CheckAsync(Right(Patent, Filed), new Reference().Reader, CancellationToken.None);

        result.Refusal.Should().BeNull();
        result.AdditionalColumns.Should().BeEquivalentTo(new Dictionary<string, object?>
        {
            ["sprk_lifecycle"] = Pending,
            ["sprk_st27state"] = Active,
            ["sprk_st27stage"] = StageFiling,
        });
    }

    [Fact]
    public async Task SettingStageNationalPhase_OnAWoPatPctRight_SetsLifecyclePending()
    {
        var resolution = await Resolve(Right(Patent, NationalPhase));

        resolution.Derived!.Lifecycle.Should().Be(Pending);
        resolution.Stage!.Code.Should().Be("NATIONAL_PHASE");
    }

    [Fact]
    public async Task APlannedStage_DerivesLifecyclePlanned_AndAnInForceStage_InForce()
    {
        (await Resolve(Right(Patent, Draft))).Derived!.Lifecycle.Should().Be(Planned);
        (await Resolve(Right(Patent, Granted))).Derived!.Lifecycle.Should().Be(InForce);
    }

    [Fact]
    public async Task ARightWithNoStage_DerivesNothing_AndIsAdmitted()
    {
        var result = await IpStatusRules.CheckAsync(Right(Patent, null), new Reference().Reader, CancellationToken.None);

        result.Refusal.Should().BeNull();
        result.AdditionalColumns.Should().BeEmpty();
    }

    [Fact]
    public async Task AnyTableButARight_IsAdmitted_WithNoRead()
    {
        var reference = new Reference();
        var result = await IpStatusRules.CheckAsync(new IpRuleRow("sprk_ipfamily", new Dictionary<string, object?>()), reference.Reader, CancellationToken.None);

        result.Refusal.Should().BeNull();
        reference.Reads.Should().BeEmpty();
    }

    // =====================================================================================
    // Closing (acceptance 3, 5)
    // =====================================================================================

    [Fact]
    public async Task ClosingAPlannedRight_WithNotFiled_SetsLifecycleClosed_AndSt27StateUnspecified()
    {
        var resolution = await Resolve(Right(Patent, ClosedStage, NotFiled));

        resolution.Refusal.Should().BeNull();
        resolution.Derived!.Lifecycle.Should().Be(Closed);
        resolution.Derived.St27State.Should().Be(Unspecified);
    }

    [Fact]
    public async Task ClosingAPct_WithNationalPhaseFiled_SetsSt27StateTerminated_FromTheClosedReasonRow()
    {
        var resolution = await Resolve(Right(Patent, ClosedStage, NationalPhaseFiled));

        resolution.Derived!.Should().Be(new IpStatusRules.Derived(Closed, Terminated, StageTermination),
            "the Closed stage row says Unspecified; the closed-reason row decides the state");
        resolution.ClosedReason!.ContinuedInLaterFilings.Should().BeTrue();
    }

    [Fact]
    public async Task ClosingWithAbandoned_ReadsNotActive_AndFlagsTheCloseNonRoutine()
    {
        var resolution = await Resolve(Right(Patent, ClosedStage, Abandoned));

        resolution.Derived!.St27State.Should().Be(NotActive);
        resolution.ClosedReason!.NonRoutine.Should().BeTrue();
        (await Resolve(Right(Patent, ClosedStage, StopProsecution))).ClosedReason!.NonRoutine.Should().BeTrue();
        (await Resolve(Right(Patent, ClosedStage, Expired))).ClosedReason!.NonRoutine.Should().BeFalse();
        (await Resolve(Right(Patent, ClosedStage, NotFiled))).ClosedReason!.NonRoutine.Should().BeFalse();
    }

    [Fact]
    public async Task TheCreatePathCore_RefusesANonRoutineClose_FailClosed_AndAdmitsARoutineOne()
    {
        var nonRoutine = await IpStatusRules.CheckAsync(Right(Patent, ClosedStage, Abandoned), new Reference().Reader, CancellationToken.None);
        nonRoutine.Refusal!.Code.Should().Be(IpErrorCodes.NonRoutineCloseNeedsStageChange, "task 023 c4 slice C: its own 400 code");
        nonRoutine.Refusal.IsUndecided.Should().BeFalse("a refusal the client acts on (create open, close via the stage route), not a 500");
        nonRoutine.Refusal.Detail.Should().Contain("PATCH /api/ip/rights/{id}/stage");
        nonRoutine.AdditionalColumns.Should().BeEmpty();

        var routine = await IpStatusRules.CheckAsync(Right(Patent, ClosedStage, Expired), new Reference().Reader, CancellationToken.None);
        routine.Refusal.Should().BeNull();
        routine.AdditionalColumns["sprk_lifecycle"].Should().Be(Closed);
    }

    [Fact]
    public async Task TheCore_OnAStoredStatus_AdmitsANonRoutineClose_TheStageRouteAlreadyRecorded_ButStillChecksIt()
    {
        // Task 023 c4 slice C: the key-field change reads the stored stage and closed reason and writes neither; a right the stage
        // route closed with its Decision Record keeps its key fields editable (as a routine close does).
        var stored = Right(Patent, ClosedStage, Abandoned) with { StatusIsStored = true };
        var result = await IpStatusRules.CheckAsync(stored, new Reference().Reader, CancellationToken.None);
        result.Refusal.Should().BeNull();

        // The other status rules still run on a stored row: a closing stage with no reason is still refused.
        var noReason = Right(Patent, ClosedStage) with { StatusIsStored = true };
        (await IpStatusRules.CheckAsync(noReason, new Reference().Reader, CancellationToken.None)).Refusal!.Code
            .Should().Be(IpErrorCodes.CloseWithoutReason);
    }

    [Fact]
    public async Task AClosedReasonThatDoesNotSayWhetherItIsNonRoutine_IsUnreadable_NeverTakenAsRoutine()
    {
        var resolution = await IpStatusRules.ResolveAsync(
            Right(Patent, ClosedStage, NoFlagReason), new Reference().Reader, CancellationToken.None);

        resolution.Refusal!.Code.Should().Be(IpErrorCodes.CheckFailed);
        resolution.Refusal.IsUndecided.Should().BeTrue();
    }

    [Fact]
    public async Task AClosedReason_WhoseNonRoutineColumnIsPresentButNull_IsUnreadable_NeverTakenAsRoutine()
    {
        var resolution = await IpStatusRules.ResolveAsync(
            Right(Patent, ClosedStage, NullFlagReason), new Reference().Reader, CancellationToken.None);

        resolution.Refusal!.Code.Should().Be(IpErrorCodes.CheckFailed);
        resolution.Refusal.IsUndecided.Should().BeTrue();
    }

    /// <summary>
    /// Task 029f review: before 029f any text in <c>sprk_nonroutine</c> read as routine on the BFF path; a text that is not a yes/no
    /// ("maybe") is now undecided there too. A fail-closed tightening of the BFF's behaviour.
    /// </summary>
    [Fact]
    public async Task AClosedReason_WhoseNonRoutineColumnIsATextThatIsNotAYesNo_IsUnreadable_OnTheBffPath()
    {
        var resolution = await IpStatusRules.ResolveAsync(
            Right(Patent, ClosedStage, MaybeFlagReason), new Reference().Reader, CancellationToken.None);

        resolution.Refusal!.Code.Should().Be(IpErrorCodes.CheckFailed);
        resolution.Refusal.IsUndecided.Should().BeTrue();
    }

    [Fact]
    public async Task ClosingWithoutAClosedReason_IsRefused_CloseWithoutReason_AndReadsNoReason()
    {
        var reference = new Reference();
        var resolution = await Resolve(Right(Patent, ClosedStage), reference);

        resolution.Refusal!.Code.Should().Be(IpErrorCodes.CloseWithoutReason);
        resolution.Refusal.IsUndecided.Should().BeFalse("what the row names wrong is a 400");
        reference.Reads.Should().OnlyContain(r => r.Table == "sprk_ipstage_ref");
    }

    [Fact]
    public async Task AClosedReason_OnAStageThatDoesNotClose_IsRefused_ClosedReasonWithoutClose_BeforeTheReasonIsRead()
    {
        var reference = new Reference();
        var resolution = await Resolve(Right(Patent, Filed, Abandoned), reference);

        resolution.Refusal!.Code.Should().Be(IpErrorCodes.ClosedReasonWithoutClose);
        reference.Reads.Should().OnlyContain(r => r.Table == "sprk_ipstage_ref");
    }

    [Fact]
    public async Task AClosedReason_OnARightWithNoStage_IsRefused()
    {
        (await Resolve(Right(Patent, null, Abandoned))).Refusal!.Code.Should().Be(IpErrorCodes.ClosedReasonWithoutClose);
    }

    // =====================================================================================
    // The lifecycle is never written directly (acceptance 2)
    // =====================================================================================

    [Fact]
    public async Task ALifecycleInconsistentWithTheStage_IsRefused_LifecycleWrittenDirectly()
    {
        var resolution = await Resolve(Right(Patent, Filed, null, ("sprk_lifecycle", InForce)));

        resolution.Refusal!.Code.Should().Be(IpErrorCodes.LifecycleWrittenDirectly);
    }

    [Fact]
    public async Task ALifecycleWithNoStage_AndAClearedLifecycle_AreRefused_LifecycleWrittenDirectly()
    {
        (await Resolve(Right(Patent, null, null, ("sprk_lifecycle", Pending)))).Refusal!.Code.Should().Be(IpErrorCodes.LifecycleWrittenDirectly);
        (await Resolve(Right(Patent, Filed, null, ("sprk_lifecycle", null)))).Refusal!.Code.Should().Be(IpErrorCodes.LifecycleWrittenDirectly);
    }

    [Fact]
    public async Task AStoredLifecycle_ThatMatchesTheStage_IsAdmitted_ThePositiveControl()
    {
        // The typed key-field change puts the stored lifecycle on the row it checks (acceptance 10).
        var resolution = await Resolve(Right(Patent, Filed, null, ("sprk_lifecycle", Pending)));

        resolution.Refusal.Should().BeNull();
        resolution.Derived!.Lifecycle.Should().Be(Pending);
    }

    // =====================================================================================
    // The stage is of the right's IP type
    // =====================================================================================

    [Fact]
    public async Task AStageOfAnotherIpType_IsRefused_StageIpTypeMismatch()
    {
        (await Resolve(Right(Patent, TrademarkStage))).Refusal!.Code.Should().Be(IpErrorCodes.StageIpTypeMismatch);
        (await Resolve(Right(Trademark, TrademarkStage))).Refusal.Should().BeNull();
    }

    // =====================================================================================
    // Fail closed (acceptance 7)
    // =====================================================================================

    [Fact]
    public async Task IfTheStageRowCannotBeRead_TheWriteIsRefused_Undecided()
    {
        var noReader = await IpStatusRules.CheckAsync(Right(Patent, Filed), read: null, CancellationToken.None);
        noReader.Refusal!.Code.Should().Be(IpErrorCodes.CheckFailed);
        noReader.Refusal.IsUndecided.Should().BeTrue();

        // A caller's read of a row they may not read comes back with no columns at all.
        InvoiceFamilyCoreRecordGuard.RecordLookup empty = (table, id, _, _) => Task.FromResult<Entity?>(new Entity(table, id));
        var noColumns = await IpStatusRules.CheckAsync(Right(Patent, Filed), empty, CancellationToken.None);
        noColumns.Refusal!.Code.Should().Be(IpErrorCodes.CheckFailed);
        noColumns.Refusal.IsUndecided.Should().BeTrue();

        // A stage row with no lifecycle cannot be derived from.
        (await Resolve(Right(Patent, NoLifecycleStage))).Refusal!.IsUndecided.Should().BeTrue();
    }

    [Fact]
    public async Task AStageThatDoesNotExist_IsTheUniformNotFound_NotACode()
    {
        var resolution = await Resolve(Right(Patent, Missing));

        resolution.Refusal!.ParentUnavailable.Should().BeTrue();
        resolution.Refusal.Code.Should().BeNull();
    }

    [Fact]
    public async Task AClosedReasonThatCannotBeRead_OrHasNoSt27State_IsUndecided_NeverAdmitted()
    {
        (await Resolve(Right(Patent, ClosedStage, Missing))).Refusal!.ParentUnavailable.Should().BeTrue();

        var noState = await Resolve(Right(Patent, ClosedStage, NoStateReason));
        noState.Refusal!.Code.Should().Be(IpErrorCodes.CheckFailed);
        noState.Refusal.IsUndecided.Should().BeTrue();
    }

    [Fact]
    public async Task AReaderThatFaults_PropagatesItsFault_SoTheCallerRefusesTheWrite()
    {
        InvoiceFamilyCoreRecordGuard.RecordLookup faulting = (_, _, _, _) => throw new InvalidOperationException("read failed");

        var act = () => IpStatusRules.CheckAsync(Right(Patent, Filed), faulting, CancellationToken.None);

        await act.Should().ThrowAsync<InvalidOperationException>();
    }

    // =====================================================================================
    // The approval stamp (acceptance 6)
    // =====================================================================================

    private static readonly Guid ActingUser = Guid.Parse("a0230000-0000-4000-8000-0000000000b1");
    private static readonly Guid OtherUser = Guid.Parse("a0230000-0000-4000-8000-0000000000b2");
    private static readonly Guid ClientContact = Guid.Parse("a0230000-0000-4000-8000-0000000000b3");
    private static readonly DateOnly Today = new(2026, 12, 9);

    [Fact]
    public void MovingToApprovedToFile_WithNoApprover_StampsTheActingUser_AndToday()
    {
        var stamped = IpStatusRules.StampApproval("APPROVED_TO_FILE", new IpStatusRules.Approval(null, null, null), ActingUser, Today);

        stamped.Should().Be(new IpStatusRules.Approval(ActingUser, null, Today));
    }

    [Fact]
    public void MovingToApprovedToFile_KeepsAnApproverContact_AndADate_TheCallerGave()
    {
        var given = new IpStatusRules.Approval(null, ClientContact, new DateOnly(2026, 12, 1));

        IpStatusRules.StampApproval("APPROVED_TO_FILE", given, ActingUser, Today).Should().Be(given);
    }

    [Fact]
    public void MovingToApprovedToFile_WithAnApproverUserOnly_StampsTodayButKeepsTheUser()
    {
        var stamped = IpStatusRules.StampApproval("approved_to_file", new IpStatusRules.Approval(OtherUser, null, null), ActingUser, Today);

        stamped.Should().Be(new IpStatusRules.Approval(OtherUser, null, Today));
    }

    [Fact]
    public void MovingToApprovedToFile_WithOnlyADate_StampsTheActingUserAsApprover_AndKeepsTheDate()
    {
        var stamped = IpStatusRules.StampApproval("APPROVED_TO_FILE", new IpStatusRules.Approval(null, null, new DateOnly(2026, 12, 2)), ActingUser, Today);

        stamped.Should().Be(new IpStatusRules.Approval(ActingUser, null, new DateOnly(2026, 12, 2)));
    }

    [Theory]
    [InlineData("FILED")]
    [InlineData("DRAFT")]
    [InlineData("CLOSED")]
    public void AnyOtherStage_StampsNothing(string stage)
    {
        var given = new IpStatusRules.Approval(null, null, null);

        IpStatusRules.StampApproval(stage, given, ActingUser, Today).Should().Be(given);
    }

    // =====================================================================================
    // The registry: who may write what
    // =====================================================================================

    [Fact]
    public void TheRegistry_LocksTheStatusColumns_OnGenericWrites()
    {
        var rule = RecordTableRules.Get("sprk_ipright");

        rule.WriterOnlyColumns.Should().Contain(["sprk_lifecycle", "sprk_st27state", "sprk_st27stage"]);
        rule.FixedAfterCreateColumns.Should().Contain(["sprk_stageid", "sprk_closedreasonid", "sprk_parentrightid",
            "sprk_entitysize", "sprk_markform", "sprk_kindofmark", "sprk_register"],
            "the stage and closed reason move through the typed stage change; the parent and facts through the typed key-field change");
        RecordTableRules.RefuseFixedAfterCreateColumns("sprk_ipright", ["sprk_stageid"]).Should().NotBeNull();
        RecordTableRules.RefuseWriterOnlyColumns("sprk_ipright", ["sprk_lifecycle"]).Should().NotBeNull();
    }

    [Fact]
    public void TheRight_StillRunsTheStatusCheck_OnCreate()
    {
        RecordTableRules.Get("sprk_ipright").PreWriteRules.Should().Contain(IpStatusRules.Rule);
    }
}
