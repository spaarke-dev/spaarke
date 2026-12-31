using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Microsoft.Xrm.Sdk;
using Moq;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Signals;
using Sprk.Bff.Api.Services.Signals.Actions;
using Sprk.Bff.Api.Tests.Services.Signals;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Signals;

/// <summary>
/// spaarke-ip-module-r1 task 037a (owner 2026-12-11, decision 1): the Decision Record of a committed family wizard run, a writer kind with no
/// Signal (as task 023's non-routine close). <see cref="DecisionRecordWriter.WriteIpFamilyWizardDecisionAsync"/> files it under the FAMILY (its
/// own core), derives its id from the run alone (a retry finds it), names the caller as decider and requester, and lists the created rights (the
/// step's written rows) and the refused members. The writer's Dataverse doubles are <see cref="DecisionRecordWriterTests.Harness"/>'s, with the
/// billing lookups (the <c>sprk_actioncode In</c> condition is evaluated). KEEP path: tests/integration/data-mutation (ADR-038).
/// </summary>
public sealed class DecisionRecordWriterIpFamilyWizardTests
{
    private static readonly Guid RunId = Guid.Parse("037a0000-0000-4000-8000-0000000000a1");
    private static readonly Guid FamilyId = Guid.Parse("037a0000-0000-4000-8000-0000000000f1");
    private static readonly Guid OtherFamilyId = Guid.Parse("037a0000-0000-4000-8000-0000000000f2");
    private static readonly Guid BasisId = Guid.Parse("037a0000-0000-4000-8000-0000000000b0");
    private static readonly Guid CreatedA = Guid.Parse("037a0000-0000-4000-8000-0000000000c1");
    private static readonly Guid CreatedB = Guid.Parse("037a0000-0000-4000-8000-0000000000c2");
    private static readonly Guid Caller = Guid.Parse("037a0000-0000-4000-8000-0000000000e1");
    private static readonly Guid FamilyType = Guid.Parse("037a0000-0000-4000-8000-0000000000d1");

    // A member key as IpFamilyWizardService builds it: parent (N format), purpose, office.
    private static readonly string RefusedKey = $"{BasisId:N}|pct-national-entry|JP";

    /// <summary>The writer over the harness, with the family in the record-type catalog. Also used by the run-completion job's tests (task 037b
    /// b3b), which call the writer through the job.</summary>
    internal static (DecisionRecordWriterTests.Harness H, DecisionRecordWriter Writer) World()
    {
        var h = DecisionRecordWriterTests.WithBillingLookups(new DecisionRecordWriterTests.Harness());
        // The real resolver stamps the person who asked (RecordOwnershipResolver: context.RequestedBy -> CreatedByPerson, written as
        // sprk_createdbyperson); echoed here as task 023's test does, so the requester column proves what the writer handed over.
        h.Ownership.Setup(r => r.ResolveOwnerAsync(It.IsAny<RecordOwnershipContext>(), It.IsAny<CancellationToken>()))
            .Callback<RecordOwnershipContext, CancellationToken>((c, _) => h.OwnerAsks.Add(c))
            .ReturnsAsync((RecordOwnershipContext c, CancellationToken _) =>
                RecordOwnerResolution.Owned(Guid.NewGuid()) with { CreatedByPerson = c.RequestedBy?.SystemUserId });
        var catalog = new Dictionary<string, Guid>(RecordTypeCatalogStub.SpaarkeDev1, StringComparer.Ordinal) { ["sprk_ipfamily"] = FamilyType };
        var coreAncestors = new CoreAncestorResolver(
            h.Entities.Object,
            (_, _) => Task.FromResult<IReadOnlySet<string>>(new HashSet<string>(
                CoreAncestorResolver.CoreAncestorLookups.Select(l => l.LookupAttribute)
                    .Concat(CoreAncestorResolver.IntermediateRootColumns.Values.SelectMany(c => c.Select(x => x.Column))),
                StringComparer.OrdinalIgnoreCase)),
            NullLogger<CoreAncestorResolver>.Instance);
        var writer = new DecisionRecordWriter(
            new OntologyWriterDataverseClient(() => h.Org.Object, NullLogger<OntologyWriterDataverseClient>.Instance),
            h.Ownership.Object, coreAncestors, h.Entities.Object, new RecordTypeCatalogStub(catalog),
            new FakeTimeProvider(new DateTimeOffset(2026, 12, 11, 12, 0, 0, TimeSpan.Zero)), h.Log, new GateSharingWorld().Sharing, new Sprk.Bff.Api.Tests.Integration.DataMutation.CoreAncestorStamping.StampWorld().AfterWriteRestamp);
        return (h, writer);
    }

    /// <summary>Task 037b b3b pass 1 (F2): the writer's Dataverse honours a cancelled token, as the real client does: the owner question of the
    /// record's create (asked under the writer's token) throws <see cref="OperationCanceledException"/> once that token is cancelled. Otherwise
    /// as <see cref="World"/> answers it.</summary>
    internal static void HonourCancellation(DecisionRecordWriterTests.Harness h) =>
        h.Ownership.Setup(r => r.ResolveOwnerAsync(It.IsAny<RecordOwnershipContext>(), It.IsAny<CancellationToken>()))
            .Callback<RecordOwnershipContext, CancellationToken>((c, _) => h.OwnerAsks.Add(c))
            .Returns((RecordOwnershipContext c, CancellationToken token) =>
            {
                token.ThrowIfCancellationRequested();
                return Task.FromResult(RecordOwnerResolution.Owned(Guid.NewGuid()) with { CreatedByPerson = c.RequestedBy?.SystemUserId });
            });

    private static IpFamilyWizardDecisionRecordRequest Run(
        Guid? family = null, Guid? basis = null, string action = "pct-national-phase", Guid? caller = null,
        IReadOnlyList<Guid>? created = null, IReadOnlyList<IpFamilyWizardRefusedMember>? refused = null,
        IpWizardRunStatus status = IpWizardRunStatus.Completed, Guid? completer = null) =>
        new(RunId, family ?? FamilyId, basis ?? BasisId, action, caller ?? Caller,
            created ?? [CreatedA, CreatedB],
            refused ?? [new IpFamilyWizardRefusedMember(2, RefusedKey, "ip_member_duplicate_open"), new IpFamilyWizardRefusedMember(3, null, "ip_record_not_found")],
            status, completer);

    private static JsonElement Steps(Entity row) => JsonDocument.Parse(row.GetAttributeValue<string>("sprk_steps")).RootElement;

    private static JsonElement Facts(Entity row) => JsonDocument.Parse(row.GetAttributeValue<string>("sprk_factsnapshot")).RootElement.GetProperty("facts");

    private static Guid ExpectedId(IpWizardRunStatus status = IpWizardRunStatus.Completed) =>
        DecisionRecordWriter.DecisionRecordIdOf(IpFamilyWizardDecisionKey.IdOf(RunId, status));

    private static readonly Guid Completer = Guid.Parse("037a0000-0000-4000-8000-0000000000e2");

    // ── The record: filed under the family, its own core, attributed, keyed by the run, listing created and refused ─────────────────

    [Fact]
    public async Task AWizardRun_IsRecordedOnce_FiledUnderTheFamilyAsItsOwnCore_AttributedToTheCaller_ListingCreatedAndRefused()
    {
        var (h, writer) = World();

        var result = await writer.WriteIpFamilyWizardDecisionAsync(Run(), default);

        var row = h.Row;
        row.LogicalName.Should().Be("sprk_decisionrecord");
        row.Id.Should().Be(ExpectedId(), "the record's id is derived from the run alone");
        result.RecordId.Should().Be(ExpectedId());
        result.AlreadyRecorded.Should().BeFalse();
        row.GetAttributeValue<EntityReference>("sprk_regardingipfamily").Should().Be(new EntityReference("sprk_ipfamily", FamilyId));
        row.Contains("sprk_regardingipright").Should().BeFalse("the record is filed under the family, not under a right");
        row.Contains("sprk_regardingcommunication").Should().BeFalse();
        row.GetAttributeValue<string>("sprk_corerecordid").Should().Be(FamilyId.ToString("D"));
        row.GetAttributeValue<EntityReference>("sprk_corerecordtype").Id.Should().Be(FamilyType);
        row.GetAttributeValue<string>("sprk_actioncode").Should().Be(DecisionActionCatalog.IpFamilyWizardCommitCode);
        row.GetAttributeValue<OptionSetValue>("sprk_recordclass").Value.Should().Be((int)RecordedDecisionClass.Judgement);
        row.Contains("sprk_policyversion").Should().BeFalse("a wizard run has no policy version");
        // The caller is the decider and the requester (the column must be present, not just equal when present).
        row.GetAttributeValue<EntityReference>("sprk_confirmedby").Should().Be(new EntityReference("systemuser", Caller));
        row.GetAttributeValue<EntityReference>("sprk_createdbyperson").Should().NotBeNull("the requester column is written")
            .And.Subject.As<EntityReference>().Id.Should().Be(Caller);
        var ask = h.OwnerAsks.Should().ContainSingle().Subject;
        ask.RequestedBy!.SystemUserId.Should().Be(Caller);
        // The owner is asked about exactly the family (a secure family makes the record secure through uac-r2's resolver).
        (ask.TargetEntityLogicalName, ask.TargetRecordId).Should().Be(("sprk_ipfamily", (Guid?)FamilyId));
        ask.Parents.Should().NotBeEmpty().And.OnlyContain(p => p.EntityLogicalName == "sprk_ipfamily" && p.RecordId == FamilyId);

        var steps = Steps(row);
        steps.GetProperty("reviewId").GetGuid().Should().Be(IpFamilyWizardDecisionKey.IdOf(RunId, IpWizardRunStatus.Completed));
        steps.GetProperty("resolvedSignalIds").GetArrayLength().Should().Be(0, "a wizard run resolves no Signal");
        var step = steps.GetProperty("steps").EnumerateArray().Single();
        step.GetProperty("code").GetString().Should().Be(DecisionActionCatalog.IpFamilyWizardCommitCode);
        step.GetProperty("written").EnumerateArray().Select(w => (w.GetProperty("entity").GetString(), w.GetProperty("id").GetGuid()))
            .Should().Equal(("sprk_ipright", CreatedA), ("sprk_ipright", CreatedB));
        var values = step.GetProperty("values");
        values.GetProperty("basisRight").GetGuid().Should().Be(BasisId);
        values.GetProperty("action").GetString().Should().Be("pct-national-phase");
        values.GetProperty("refusedMembers").EnumerateArray()
            .Select(m => (m.GetProperty("index").GetInt32(), m.GetProperty("memberKey").ValueKind == JsonValueKind.Null ? null : m.GetProperty("memberKey").GetString(), m.GetProperty("code").GetString()))
            .Should().Equal((2, RefusedKey, "ip_member_duplicate_open"), (3, (string?)null, "ip_record_not_found"));
    }

    [Fact]
    public async Task OnASecureFamily_TheRecordIsOwnedByTheSecureTeam_AndItsOwnerIsReadBack()
    {
        var (h, writer) = World();
        var secureTeam = Guid.NewGuid();
        h.ReadBackTeam = secureTeam;
        h.Ownership.Setup(r => r.ResolveOwnerAsync(It.IsAny<RecordOwnershipContext>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((RecordOwnershipContext c, CancellationToken _) =>
                RecordOwnerResolution.Owned(secureTeam) with { IsSecureOwner = true, CreatedByPerson = c.RequestedBy?.SystemUserId });

        var result = await writer.WriteIpFamilyWizardDecisionAsync(Run(), default);

        result.SecureOwnerTeamId.Should().Be(secureTeam);
        h.Row.GetAttributeValue<EntityReference>("ownerid").Should().Be(new EntityReference("team", secureTeam));
        h.Org.Verify(o => o.RetrieveAsync("sprk_decisionrecord", ExpectedId(), It.IsAny<Microsoft.Xrm.Sdk.Query.ColumnSet>(), It.IsAny<CancellationToken>()),
            Times.Once, "the secure owner is read back after the create");
    }

    [Fact]
    public async Task TheStoredSteps_MatchTheDecidedSetsNoSignalPattern_SoTheSignalBackedReadSkipsIt()
    {
        // SignalReadService.DecidedRecordsFetch lists only records whose sprk_steps is NOT LIKE NoResolvedSignalsLike; the gate read needs a
        // communication; no SignalLessKind holds the code (SignalReadRouteTests.IpFamilyWizard pins that half).
        var (h, writer) = World();

        await writer.WriteIpFamilyWizardDecisionAsync(Run(), default);

        SignalReadService.NoResolvedSignalsLike.Should().Be("%\"resolvedSignalIds\":_]%", "the pattern this test reproduces");
        h.Row.GetAttributeValue<string>("sprk_steps").Should().Contain("\"resolvedSignalIds\":[]");
    }

    // ── Idempotency: the run is the key ──────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task ARetryOfTheSameRun_FindsTheFirstRecord_EvenWithOtherLists_AndWritesNothing()
    {
        var (h, writer) = World();
        var first = await writer.WriteIpFamilyWizardDecisionAsync(Run(), default);

        var retry = await writer.WriteIpFamilyWizardDecisionAsync(Run(created: [CreatedA], refused: []), default);

        retry.AlreadyRecorded.Should().BeTrue();
        retry.RecordId.Should().Be(first.RecordId);
        retry.ConfirmedByUserId.Should().Be(Caller);
        h.Created.Should().ContainSingle();
    }

    public static TheoryData<string> OtherContent() => new() { "basis", "action", "caller", "completer" };

    [Theory]
    [MemberData(nameof(OtherContent))]
    public async Task TheSameRunWithAnotherBasisActionOrPerson_IsRefused_AndWritesNothing(string what)
    {
        var (h, writer) = World();
        await writer.WriteIpFamilyWizardDecisionAsync(Run(), default);
        var other = what switch
        {
            "basis" => Run(basis: Guid.NewGuid()),
            "action" => Run(action: "ep-validation"),
            "completer" => Run(completer: Completer),
            _ => Run(caller: Guid.NewGuid()),
        };

        var ex = (await writer.Invoking(w => w.WriteIpFamilyWizardDecisionAsync(other, default)).Should()
            .ThrowAsync<DecisionRecordRefusedException>()).Which;

        ex.Reason.Should().Be(DecisionRecordRefusalReason.ReviewInvalid);
        ex.Message.Should().Be(DecisionRecordWriter.IpFamilyWizardOtherContentRefusal);
        h.Created.Should().ContainSingle();
    }

    [Fact]
    public async Task TheSameRunNamingAnotherFamily_CannotWriteASecondRecord_TheIdIsTaken_AndItIsRefusedAsPermanent()
    {
        var (h, writer) = World();
        await writer.WriteIpFamilyWizardDecisionAsync(Run(), default);

        var ex = (await writer.Invoking(w => w.WriteIpFamilyWizardDecisionAsync(Run(family: OtherFamilyId), default)).Should()
            .ThrowAsync<DecisionRecordRefusedException>()).Which;

        // Review finding 3: the holder is this writer's own wizard record (on the first family), so a retry can never succeed.
        ex.Reason.Should().Be(DecisionRecordRefusalReason.ReviewInvalid);
        ex.Message.Should().Contain("another family");
        h.DuplicateRefusals.Should().Be(1, "the second create met the run's derived id");
        h.Created.Should().ContainSingle();
    }

    [Fact]
    public async Task TheRunsIdHeldByARowAPersonCreated_IsALookupFailure_NotAPermanentRefusal()
    {
        // must-not-fire control of the permanent refusal above: a row at the derived id that the writer did not create (a person's Deep Create)
        // is not the writer's record, so it stays the retryable lookup failure (the derivable-id known limit).
        var (h, writer) = World();
        h.Seeded.Add(new Entity("sprk_decisionrecord", ExpectedId())
        {
            ["sprk_actioncode"] = DecisionActionCatalog.IpFamilyWizardCommitCode,
            ["createdby"] = new EntityReference("systemuser", Guid.NewGuid()),
        });

        (await writer.Invoking(w => w.WriteIpFamilyWizardDecisionAsync(Run(), default)).Should()
            .ThrowAsync<DecisionRecordRefusedException>()).Which.Reason.Should().Be(DecisionRecordRefusalReason.IpFamilyWizardLookupFailed);
        h.Created.Should().BeEmpty();
    }

    [Fact]
    public async Task TwoConcurrentAttemptsOfOneRun_BothPassTheLookup_GiveOneCreateAndOneAlreadyRecorded()
    {
        var (h, writer) = World();
        h.HoldKeyedLookupsUntil(2);

        var results = await Task.WhenAll(
            Task.Run(() => writer.WriteIpFamilyWizardDecisionAsync(Run(), default)),
            Task.Run(() => writer.WriteIpFamilyWizardDecisionAsync(Run(), default)));

        h.Created.Should().ContainSingle();
        h.DuplicateRefusals.Should().Be(1);
        results.Count(r => r.AlreadyRecorded).Should().Be(1);
        results.Select(r => r.RecordId).Distinct().Should().Equal(ExpectedId());
    }

    [Fact]
    public async Task ALookupFault_IsRefusedAsLookupFailed_AndWritesNothing()
    {
        var (h, writer) = World();
        h.LookupFault = new InvalidOperationException("Dataverse unavailable");

        (await writer.Invoking(w => w.WriteIpFamilyWizardDecisionAsync(Run(), default)).Should()
            .ThrowAsync<DecisionRecordRefusedException>()).Which.Reason.Should().Be(DecisionRecordRefusalReason.IpFamilyWizardLookupFailed);
        h.Created.Should().BeEmpty();
    }

    [Fact]
    public async Task TheLookup_IsUnderTheFamily_TheRunsKey_TheWizardCodeOnly()
    {
        var (h, writer) = World();

        await writer.WriteIpFamilyWizardDecisionAsync(Run(), default);

        var lookup = h.Lookups.First(q => q.EntityName == "sprk_decisionrecord");
        lookup.Criteria.Conditions.Should().Contain(c => c.AttributeName == "sprk_regardingipfamily" && Equals(c.Values.Single(), FamilyId));
        lookup.Criteria.Conditions.Should().Contain(c => c.AttributeName == "sprk_actioncode"
            && c.Values.Cast<string>().SequenceEqual(new[] { DecisionActionCatalog.IpFamilyWizardCommitCode }));
        lookup.Criteria.Conditions.Should().Contain(c => c.AttributeName == "sprk_steps"
            && ((string)c.Values.Single()).Contains(IpFamilyWizardDecisionKey.IdOf(RunId, IpWizardRunStatus.Completed).ToString("D"), StringComparison.Ordinal));
    }

    // ── Refused before any read ──────────────────────────────────────────────────────────────────────────────────────────────────────

    public static TheoryData<string> InvalidRequests() => new()
    {
        "no-run", "no-family", "no-basis", "no-caller", "unknown-action", "action-case", "no-lists", "no-members", "too-many", "empty-created",
        "duplicate-created", "basis-created", "free-text-key", "bad-code", "negative-index", "duplicate-index",
        // Task 037b b3b: only a final run is recorded; a Failed run names no completer; a completer is another person.
        "status-unknown", "status-started", "status-completing", "status-undefined", "failed-completer", "empty-completer", "completer-is-decider",
        "negative-drops",
    };

    [Theory]
    [MemberData(nameof(InvalidRequests))]
    public async Task AnInvalidRun_IsRefused_BeforeAnyRead(string what)
    {
        var (h, writer) = World();
        var valid = Run();
        var request = what switch
        {
            "no-run" => valid with { RunId = Guid.Empty },
            "no-family" => valid with { FamilyId = Guid.Empty },
            "no-basis" => valid with { BasisRightId = Guid.Empty },
            "no-caller" => valid with { ConfirmedByUserId = Guid.Empty },
            "unknown-action" => valid with { WizardAction = "file-everywhere" },
            "action-case" => valid with { WizardAction = "PCT-National-Phase" },
            "no-lists" => valid with { CreatedRightIds = null!, RefusedMembers = null! },
            "no-members" => valid with { CreatedRightIds = [], RefusedMembers = [] },
            "too-many" => valid with { CreatedRightIds = Enumerable.Range(0, 201).Select(_ => Guid.NewGuid()).ToList(), RefusedMembers = [] },
            "empty-created" => valid with { CreatedRightIds = [CreatedA, Guid.Empty] },
            "duplicate-created" => valid with { CreatedRightIds = [CreatedA, CreatedA] },
            "basis-created" => valid with { CreatedRightIds = [CreatedA, BasisId] },
            "free-text-key" => valid with { RefusedMembers = [new(0, "-|paris-filing|Smith widget patent", "ip_record_not_found")] },
            "bad-code" => valid with { RefusedMembers = [new(0, null, "Office rejected the Smith filing")] },
            "negative-index" => valid with { RefusedMembers = [new(-1, null, "ip_record_not_found")] },
            "status-unknown" => valid with { FinalStatus = IpWizardRunStatus.Unknown },
            "status-started" => valid with { FinalStatus = IpWizardRunStatus.Started },
            "status-completing" => valid with { FinalStatus = IpWizardRunStatus.Completing },
            "status-undefined" => valid with { FinalStatus = (IpWizardRunStatus)7 },
            "failed-completer" => valid with { FinalStatus = IpWizardRunStatus.Failed, CompletedByUserId = Completer },
            "empty-completer" => valid with { CompletedByUserId = Guid.Empty },
            "completer-is-decider" => valid with { CompletedByUserId = Caller },
            "negative-drops" => valid with { LinkDropCount = -1 },
            _ => valid with { RefusedMembers = [new(1, null, "ip_record_not_found"), new(1, null, "ip_record_not_found")] },
        };

        (await writer.Invoking(w => w.WriteIpFamilyWizardDecisionAsync(request, default)).Should()
            .ThrowAsync<DecisionRecordRefusedException>()).Which.Reason.Should().Be(DecisionRecordRefusalReason.ReviewInvalid);
        h.Entities.Invocations.Should().BeEmpty("validation needs no read");
        h.OwnerAsks.Should().BeEmpty();
        h.Created.Should().BeEmpty();
    }

    [Fact(DisplayName = "037b b3b K7 ruling must-not-fire: a Completed run whose every member was dropped is recorded: nothing created, the drops counted")]
    public async Task ACompletedRunWithNoMemberButDrops_IsRecorded_NothingCreated_TheDropsCounted()
    {
        var (h, writer) = World();

        var result = await writer.WriteIpFamilyWizardDecisionAsync(Run(created: [], refused: []) with { LinkDropCount = 2 }, default);

        result.AlreadyRecorded.Should().BeFalse();
        var row = h.Created.Should().ContainSingle().Subject;
        row.Id.Should().Be(ExpectedId());
        var step = Steps(row).GetProperty("steps").EnumerateArray().Single();
        step.GetProperty("written").EnumerateArray().Should().BeEmpty("nothing was created");
        step.GetProperty("values").GetProperty("refusedMembers").EnumerateArray().Should().BeEmpty("a dropped member is not refused");
        Facts(row).GetProperty(DecisionRecordWriter.IpFamilyWizardLinkDropsFact).GetInt32().Should().Be(2);
        Facts(row).GetProperty(DecisionRecordWriter.IpFamilyWizardFinalStatusFact).GetString().Should().Be("completed");
    }

    [Theory(DisplayName = "037b b3b K7 ruling must-fire: a record with no member is refused unless it is Completed with drops")]
    [InlineData("completed, no drops")]
    [InlineData("failed, with drops")]
    public async Task ARunWithNoMember_IsRefused_UnlessCompletedWithDrops(string what)
    {
        var (h, writer) = World();
        var request = what == "completed, no drops"
            ? Run(created: [], refused: []) with { LinkDropCount = 0 }
            : Run(created: [], refused: [], status: IpWizardRunStatus.Failed) with { LinkDropCount = 2 };

        (await writer.Invoking(w => w.WriteIpFamilyWizardDecisionAsync(request, default)).Should()
            .ThrowAsync<DecisionRecordRefusedException>()).Which.Reason.Should().Be(DecisionRecordRefusalReason.ReviewInvalid, what);
        h.Entities.Invocations.Should().BeEmpty("validation needs no read");
        h.Created.Should().BeEmpty();
    }

    [Theory]
    [InlineData("-|paris-filing|US")]
    [InlineData("-|paris-filing|US|2")]
    [InlineData("037a00000000400080000000000000b0|pct-national-entry|JP")]
    [InlineData("037a00000000400080000000000000b0|ep-validation|DE|C09|2")] // task 053's class part
    public async Task AMemberKeyOfTheWizardsShape_IsAccepted_ANewKeyPartIncluded(string memberKey)
    {
        var (h, writer) = World();

        await writer.WriteIpFamilyWizardDecisionAsync(Run(refused: [new(0, memberKey, "ip_member_duplicate_open")]), default);

        h.Created.Should().ContainSingle();
    }

    // ── uac-r2 condition on 037a: the stored refusal codes tell a family reader no more than the caller saw ──────────────────────────────

    /// <summary>The storable codes, pinned exactly: adding one needs uac-r2 review.</summary>
    private static readonly string[] PinnedStorableCodes =
    [
        "ip_member_duplicate_open", "ip_member_possible_duplicate", "ip_identity_duplicate", "ip_member_filingtype_ambiguous",
        "ip_filingtype_office_invalid", "ip_filingtype_generic_shadowed", "ip_filingtype_iptype_mismatch", "ip_parent_missing",
        "ip_parent_not_allowed", "ip_second_parent", "ip_required_link_missing", "ip_required_fact_missing", "ip_link_type_not_applicable",
        "ip_link_target_incomplete", "ip_self_link", "ip_single_class_exceeded", "ip_single_design_exceeded", "ip_number_collision",
        "ip_number_invalid", "ip_number_setting_unusable", "ip_number_unavailable", "ip_number_undecided", "ip_identity_undecided",
        "ip_identity_invalid", "ip_classification_undecided", "ip_link_undecided", "ip_outside_number_invalid", "ip_check_failed",
        "ip_record_not_found",
    ];

    [Fact]
    public void TheStorableRefusalCodes_AreAPinnedAllowList_OfIpRefusalCodes_WithNoWalledHiddenOrAccessCode()
    {
        var storable = DecisionRecordWriter.IpFamilyWizardStorableRefusalCodes;

        storable.Should().BeEquivalentTo(PinnedStorableCodes, "the list is closed; adding a code needs uac-r2 review");

        var declared = typeof(Spaarke.Dataverse.Ip.IpRefusalCodes)
            .GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)
            .Where(f => f.IsLiteral && f.Name != nameof(Spaarke.Dataverse.Ip.IpRefusalCodes.Prefix))
            .Select(f => (string)f.GetRawConstantValue()!)
            .ToHashSet(StringComparer.Ordinal);
        storable.Should().OnlyContain(c => declared.Contains(c), "every storable code is a declared IP refusal code");

        storable.Should().NotContain(c => c.Contains("wall", StringComparison.Ordinal) || c.Contains("hidden", StringComparison.Ordinal)
            || c.Contains("secure", StringComparison.Ordinal) || c.Contains("access", StringComparison.Ordinal)
            || c.Contains("invisible", StringComparison.Ordinal) || c.Contains("unverified", StringComparison.Ordinal));

        // A duplicate found as the application or behind a wall uses one of the caller-visible duplicate codes; a missing row is the uniform 404.
        storable.Should().Contain([
            Spaarke.Dataverse.Ip.IpRefusalCodes.MemberDuplicateOpen,
            Spaarke.Dataverse.Ip.IpRefusalCodes.MemberPossibleDuplicate,
            Spaarke.Dataverse.Ip.IpRefusalCodes.IdentityDuplicate,
            Spaarke.Dataverse.Ip.IpRefusalCodes.RecordNotFound,
        ]);
    }

    [Fact]
    public void ARefusedMember_HasNoFieldForTheOtherRowsId_OnlyItsPositionKeyAndCode()
    {
        typeof(IpFamilyWizardRefusedMember).GetProperties().Select(p => p.Name)
            .Should().BeEquivalentTo([nameof(IpFamilyWizardRefusedMember.Index), nameof(IpFamilyWizardRefusedMember.MemberKey), nameof(IpFamilyWizardRefusedMember.Code)]);
    }

    [Theory]
    [InlineData("ip_member_duplicate_walled")] // a walled-specific code
    [InlineData("ip_member_duplicate_hidden")] // a hidden-specific code
    [InlineData("ip_close_access_unverified")] // an access-specific code, not on the list
    [InlineData("ip_party_row_target_invalid")] // a declared IP code the wizard never stores (no party rows)
    public async Task ARefusalCodeOffTheAllowList_IsRefused_BeforeAnyRead(string code)
    {
        var (h, writer) = World();

        (await writer.Invoking(w => w.WriteIpFamilyWizardDecisionAsync(Run(refused: [new(0, null, code)]), default)).Should()
            .ThrowAsync<DecisionRecordRefusedException>()).Which.Reason.Should().Be(DecisionRecordRefusalReason.ReviewInvalid);
        h.Lookups.Should().BeEmpty();
        h.Created.Should().BeEmpty();
    }

    // ── Task 037b b3b: keyed on the run and its final status; the completer apart from the decider ─────────────────────────────────────

    [Fact]
    public async Task ACompletedRecord_NamesTheCompleterApartFromTheDecider_AsThePersonWhoCompletedTheRun()
    {
        var (h, writer) = World();

        var result = await writer.WriteIpFamilyWizardDecisionAsync(Run(completer: Completer), default);

        var row = h.Row;
        row.Id.Should().Be(ExpectedId(IpWizardRunStatus.Completed));
        result.ConfirmedByUserId.Should().Be(Caller, "the decider stays the run's requester (A)");
        row.GetAttributeValue<EntityReference>("sprk_confirmedby").Id.Should().Be(Caller);
        row.GetAttributeValue<EntityReference>("sprk_createdbyperson").Id.Should().Be(Caller, "the requester column is the decider, never the completer");
        h.OwnerAsks.Should().ContainSingle().Which.RequestedBy!.SystemUserId.Should().Be(Caller);
        var facts = Facts(row);
        facts.GetProperty(DecisionRecordWriter.IpFamilyWizardCompletedTheRunFact).GetString().Should().Be(Completer.ToString("D"));
        facts.GetProperty(DecisionRecordWriter.IpFamilyWizardFinalStatusFact).GetString().Should().Be("completed");
        row.Attributes.Where(a => a.Key != "sprk_factsnapshot")
            .Where(a => (a.Value is EntityReference r && r.Id == Completer) || (a.Value is string t && t.Contains(Completer.ToString("D"), StringComparison.OrdinalIgnoreCase)))
            .Should().BeEmpty("the completer is recorded only as the fact, in no column");
    }

    [Fact]
    public async Task AStartersOwnCompletion_GivesARecordWithNoSeparateCompleter()
    {
        var (h, writer) = World();

        await writer.WriteIpFamilyWizardDecisionAsync(Run(), default);

        Facts(h.Row).GetProperty(DecisionRecordWriter.IpFamilyWizardCompletedTheRunFact).ValueKind.Should().Be(JsonValueKind.Null);
        h.Row.GetAttributeValue<EntityReference>("sprk_confirmedby").Id.Should().Be(Caller);
    }

    [Fact]
    public async Task AFailedRecord_IsKeyedOnFailed_AndNamesNoCompleter()
    {
        var (h, writer) = World();

        var result = await writer.WriteIpFamilyWizardDecisionAsync(Run(status: IpWizardRunStatus.Failed), default);

        result.RecordId.Should().Be(ExpectedId(IpWizardRunStatus.Failed));
        var facts = Facts(h.Row);
        facts.GetProperty(DecisionRecordWriter.IpFamilyWizardFinalStatusFact).GetString().Should().Be("failed");
        facts.GetProperty(DecisionRecordWriter.IpFamilyWizardCompletedTheRunFact).ValueKind.Should().Be(JsonValueKind.Null);
        Steps(h.Row).GetProperty("reviewId").GetGuid().Should().Be(IpFamilyWizardDecisionKey.IdOf(RunId, IpWizardRunStatus.Failed));
    }

    [Fact]
    public async Task AFailedRunReDrivenToCompleted_HoldsTwoRecords_TheFailedOneAndTheCompletedOne()
    {
        var (h, writer) = World();

        var failed = await writer.WriteIpFamilyWizardDecisionAsync(Run(status: IpWizardRunStatus.Failed), default);
        var completed = await writer.WriteIpFamilyWizardDecisionAsync(Run(completer: Completer), default);
        var again = await writer.WriteIpFamilyWizardDecisionAsync(Run(completer: Completer), default);

        failed.AlreadyRecorded.Should().BeFalse();
        completed.AlreadyRecorded.Should().BeFalse("records are append-only: the Completed record is a second record");
        again.AlreadyRecorded.Should().BeTrue();
        h.Created.Select(c => c.Id).Should().Equal(ExpectedId(IpWizardRunStatus.Failed), ExpectedId(IpWizardRunStatus.Completed));
    }

    [Fact]
    public async Task ARecordCannotBeCreatedUnderAnotherStatussId()
    {
        // The ids differ by status, and no other status has one.
        IpFamilyWizardDecisionKey.IdOf(RunId, IpWizardRunStatus.Failed).Should().NotBe(IpFamilyWizardDecisionKey.IdOf(RunId, IpWizardRunStatus.Completed));
        foreach (var other in new[] { IpWizardRunStatus.Unknown, IpWizardRunStatus.Started, IpWizardRunStatus.Completing })
            FluentActions.Invoking(() => IpFamilyWizardDecisionKey.IdOf(RunId, other)).Should().Throw<ArgumentOutOfRangeException>();

        // A writer row at the Completed id (and key) that holds the Failed decision is never answered as the Completed record.
        var (source, sourceWriter) = World();
        await sourceWriter.WriteIpFamilyWizardDecisionAsync(Run(status: IpWizardRunStatus.Failed), default);
        var (h, writer) = World();
        var planted = new Entity("sprk_decisionrecord", ExpectedId(IpWizardRunStatus.Completed));
        foreach (var a in source.Row.Attributes)
            planted[a.Key] = a.Value;
        planted["sprk_steps"] = source.Row.GetAttributeValue<string>("sprk_steps").Replace(
            IpFamilyWizardDecisionKey.IdOf(RunId, IpWizardRunStatus.Failed).ToString("D"), IpFamilyWizardDecisionKey.IdOf(RunId, IpWizardRunStatus.Completed).ToString("D"),
            StringComparison.Ordinal);
        planted["createdby"] = new EntityReference("systemuser", DecisionRecordWriterTests.WriterUser);
        h.Seeded.Add(planted);

        var ex = (await writer.Invoking(w => w.WriteIpFamilyWizardDecisionAsync(Run(), default)).Should()
            .ThrowAsync<DecisionRecordRefusedException>()).Which;

        ex.Reason.Should().Be(DecisionRecordRefusalReason.ReviewInvalid);
        ex.Message.Should().Be(DecisionRecordWriter.IpFamilyWizardOtherContentRefusal, "the final status is in the hash");
        h.Created.Should().BeEmpty();
    }

    [Fact]
    public void TheHash_CoversTheFinalStatusAndTheCompleter()
    {
        var completed = DecisionRecordWriter.IpFamilyWizardDecisionHash(Run());

        DecisionRecordWriter.IpFamilyWizardDecisionHash(Run(status: IpWizardRunStatus.Failed)).Should().NotBe(completed);
        DecisionRecordWriter.IpFamilyWizardDecisionHash(Run(completer: Completer)).Should().NotBe(completed);
        DecisionRecordWriter.IpFamilyWizardDecisionHash(Run() with { LinkDropCount = 3 }).Should().Be(completed, "the drop count is a list detail, not the decision");
    }

    // ── The catalog: a closed set of its own ─────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void TheWizardCode_IsAcceptedByTheWizardSetOnly_AndHasTheDeclaredShape()
    {
        var code = DecisionActionCatalog.IpFamilyWizardCommitCode;
        DecisionActionCatalog.IpFamilyWizardActions.Select(a => a.Code).Should().Equal(code);
        DecisionActionCatalog.TryGetIpFamilyWizard(code, out var definition).Should().BeTrue();
        DecisionActionCatalog.TryGet(code, out _).Should().BeFalse();
        DecisionActionCatalog.TryGetBilling(code, out _).Should().BeFalse();
        DecisionActionCatalog.TryGetRecordProcedure(code, out _).Should().BeFalse();
        DecisionActionCatalog.TryGetIpClose(code, out _).Should().BeFalse();
        DecisionActionCatalog.TryGetIpFamilyWizard("IP-FAMILY-WIZARD-COMMIT", out _).Should().BeFalse("codes are case-sensitive");

        definition.RecordClass.Should().Be(DecisionRecordClass.Judgement);
        definition.Parameters.Select(p => (p.Code, p.Kind, p.Required)).Should().Equal(
            ("basisRight", DecisionParameterKind.Lookup, true), ("action", DecisionParameterKind.Text, true));
        definition.Gate.Should().NotBeNull();
    }
}
