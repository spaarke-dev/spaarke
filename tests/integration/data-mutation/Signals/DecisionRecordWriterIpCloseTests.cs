using System.ServiceModel;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Signals;
using Sprk.Bff.Api.Services.Signals.Actions;
using Sprk.Bff.Api.Tests.Services.Signals;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Signals;

/// <summary>
/// spaarke-ip-module-r1 task 023 criterion 4, slice A (owner option a, 2026-12-09): the Decision Record side of a non-routine IP close.
/// <see cref="DecisionRecordWriter.BuildIpCloseDecisionAsync"/> builds the record WITHOUT creating it (filed under the right, stamped with
/// the family, the family as core, owned by the resolver's answer, the acting person attributed, a derived id from the right and the version
/// read); <see cref="DecisionRecordWriter.CommitIpCloseAsync"/> creates it in ONE transaction with the right's version-conditional update.
/// The writer's Dataverse doubles are <see cref="DecisionRecordWriterTests.Harness"/>'s. KEEP path: tests/integration/data-mutation (ADR-038).
/// </summary>
public sealed partial class DecisionRecordWriterIpCloseTests
{
    private static readonly Guid RightId = Guid.Parse("023c4000-0000-4000-8000-0000000000a1");
    private static readonly Guid FamilyId = Guid.Parse("023c4000-0000-4000-8000-0000000000f1");
    private static readonly Guid ReasonId = Guid.Parse("023c4000-0000-4000-8000-0000000000c1");
    private static readonly Guid StageId = Guid.Parse("023c4000-0000-4000-8000-0000000000d1");
    private static readonly Guid Caller = Guid.Parse("023c4000-0000-4000-8000-0000000000e1");
    private static readonly Guid FamilyType = Guid.Parse("023c4000-0000-4000-8000-0000000000b1");
    private static readonly Guid RightType = Guid.Parse("023c4000-0000-4000-8000-0000000000b2");
    private const string Version = "1234567";

    private static (DecisionRecordWriterTests.Harness H, DecisionRecordWriter Writer) World(CoreAncestorAfterWriteRestamp? restamp = null)
    {
        var h = new DecisionRecordWriterTests.Harness();
        // The real resolver stamps the person who asked (RecordOwnershipResolver.ResolveOwnerAsync: context.RequestedBy -> CreatedByPerson, which
        // ApplyTo writes as sprk_createdbyperson). The harness's default answer carries no person, so it is echoed here the way the real one does:
        // the attribution assertion below then proves the column is written from the requester the writer handed over (uac-r2 review item 6).
        h.Ownership.Setup(r => r.ResolveOwnerAsync(It.IsAny<RecordOwnershipContext>(), It.IsAny<CancellationToken>()))
            .Callback<RecordOwnershipContext, CancellationToken>((c, _) => h.OwnerAsks.Add(c))
            .ReturnsAsync((RecordOwnershipContext c, CancellationToken _) =>
                RecordOwnerResolution.Owned(Guid.NewGuid()) with { CreatedByPerson = c.RequestedBy?.SystemUserId });
        h.Rows[("sprk_ipright", RightId)] = new Entity("sprk_ipright", RightId)
        {
            ["sprk_familyid"] = new EntityReference("sprk_ipfamily", FamilyId),
            ["sprk_regardingipfamily"] = new EntityReference("sprk_ipfamily", FamilyId),
        };
        var catalog = new Dictionary<string, Guid>(RecordTypeCatalogStub.SpaarkeDev1, StringComparer.Ordinal)
        {
            ["sprk_ipfamily"] = FamilyType,
            ["sprk_ipright"] = RightType,
        };
        // The writer's read of its own record after a refused transaction: nothing is stored unless a test says so.
        h.Entities.Setup(o => o.RetrieveMultipleAsync(It.Is<QueryExpression>(q => q.EntityName == "sprk_decisionrecord"), It.IsAny<CancellationToken>())).ReturnsAsync(new EntityCollection());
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
            new FakeTimeProvider(new DateTimeOffset(2026, 12, 9, 12, 0, 0, TimeSpan.Zero)), h.Log, new GateSharingWorld().Sharing,
            restamp ?? new Sprk.Bff.Api.Tests.Integration.DataMutation.CoreAncestorStamping.StampWorld().AfterWriteRestamp);
        return (h, writer);
    }

    private static IpCloseDecisionRecordRequest Close(string reason = "ABANDONED", string version = Version, Guid? caller = null) =>
        new(RightId, version, ReasonId, reason, StageId, "CLOSED", caller ?? Caller);

    private static UpdateRequest RightUpdate(string? version = Version) => new()
    {
        Target = new Entity("sprk_ipright", RightId)
        {
            RowVersion = version,
            ["sprk_stageid"] = new EntityReference("sprk_ipstage_ref", Guid.Parse("023c4000-0000-4000-8000-00000000c5e1")),
            ["sprk_lifecycle"] = new OptionSetValue(659490003),
            ["sprk_closedreasonid"] = new EntityReference("sprk_ipclosedreason_ref", Guid.Parse("023c4000-0000-4000-8000-00000000c5e2")),
        },
        ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches,
    };

    // ── Build: filed, stamped, attributed, keyed; nothing created ───────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("ABANDONED", "ip-close-abandoned")]
    [InlineData("WITHDRAWN", "ip-close-withdrawn")]
    [InlineData("SURRENDERED", "ip-close-surrendered")]
    [InlineData("STOP_PROSECUTION", "ip-close-stop-prosecution")]
    public async Task ANonRoutineClose_IsBuiltFiledUnderTheRight_StampedWithItsFamily_AttributedToTheCaller_AndNotCreated(string reason, string code)
    {
        var (h, writer) = World();

        var record = await writer.BuildIpCloseDecisionAsync(Close(reason), default);

        var row = record.Create;
        row.LogicalName.Should().Be("sprk_decisionrecord");
        row.GetAttributeValue<EntityReference>("sprk_regardingipright").Should().Be(new EntityReference("sprk_ipright", RightId));
        row.GetAttributeValue<EntityReference>("sprk_regardingipfamily").Should().Be(new EntityReference("sprk_ipfamily", FamilyId),
            "the family stamp (CoreAncestorLookups) makes the record follow the family's access");
        row.GetAttributeValue<string>("sprk_corerecordid").Should().Be(FamilyId.ToString("D"));
        row.GetAttributeValue<EntityReference>("sprk_corerecordtype").Id.Should().Be(FamilyType);
        row.GetAttributeValue<string>("sprk_actioncode").Should().Be(code);
        row.GetAttributeValue<OptionSetValue>("sprk_recordclass").Value.Should().Be((int)RecordedDecisionClass.Judgement);
        // Attribution (uac-r2 condition 6): the acting person resolved server-side, outside the key.
        row.GetAttributeValue<EntityReference>("sprk_confirmedby").Should().Be(new EntityReference("systemuser", Caller));
        // uac-r2 review item 6: the column must be THERE (a null-conditional would skip the check when it is absent).
        row.GetAttributeValue<EntityReference>("sprk_createdbyperson").Should().NotBeNull("the requester column is written")
            .And.Subject.As<EntityReference>().Id.Should().Be(Caller);
        record.RecordId.Should().Be(DecisionRecordWriter.DecisionRecordIdOf(IpCloseDecisionKey.IdOf(RightId, Version)));
        row.Id.Should().Be(record.RecordId);
        h.Created.Should().BeEmpty("the record is built for the caller's transaction, never created here");
        h.OwnerAsks.Should().ContainSingle("the owner comes from uac-r2's resolver, asked once");
    }

    [Fact]
    public async Task TheKey_IsTheRightAndTheVersionRead_NotTheCaller_SoARetryOfOneChangeDerivesOneId_AndAnotherChangeAnother()
    {
        var (_, writer) = World();

        var first = await writer.BuildIpCloseDecisionAsync(Close(), default);
        var retryByAnother = await writer.BuildIpCloseDecisionAsync(Close(caller: Guid.NewGuid()), default);
        var laterChange = await writer.BuildIpCloseDecisionAsync(Close(version: "1234999"), default);

        retryByAnother.RecordId.Should().Be(first.RecordId);
        laterChange.RecordId.Should().NotBe(first.RecordId);
    }

    [Theory]
    [InlineData("EXPIRED")]           // routine: no Decision Record
    [InlineData("NOT_FILED")]         // routine
    [InlineData("FIRM_ADDED_REASON")] // a reason the catalog does not map (fail closed, never a guessed code)
    [InlineData("abandoned")]         // codes are case-sensitive
    public async Task AReasonWithNoIpCloseCode_IsRefused_BeforeAnyRead(string reason)
    {
        var (h, writer) = World();

        var ex = (await writer.Invoking(w => w.BuildIpCloseDecisionAsync(Close(reason), default)).Should()
            .ThrowAsync<DecisionRecordRefusedException>()).Which;

        ex.Reason.Should().Be(DecisionRecordRefusalReason.RecordClassUnderivable);
        h.OwnerAsks.Should().BeEmpty();
        h.Entities.Invocations.Should().BeEmpty();
    }

    [Fact]
    public async Task ARightWithNoFamily_IsRefusedAsUnfileable()
    {
        var (h, writer) = World();
        h.Rows[("sprk_ipright", RightId)] = new Entity("sprk_ipright", RightId);

        var ex = (await writer.Invoking(w => w.BuildIpCloseDecisionAsync(Close(), default)).Should()
            .ThrowAsync<DecisionRecordRefusedException>()).Which;

        ex.Reason.Should().BeOneOf(DecisionRecordRefusalReason.SubjectUnfileable, DecisionRecordRefusalReason.FilingFailed);
        h.Created.Should().BeEmpty();
    }

    // ── Commit: one transaction, both or neither ─────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Commit_SendsTheRightsUpdateAndTheRecordsCreate_InOneTransaction_OnTheWritersConnection()
    {
        var (h, writer) = World();
        ExecuteTransactionRequest? sent = null;
        h.Org.Setup(o => o.ExecuteAsync(It.IsAny<ExecuteTransactionRequest>(), It.IsAny<CancellationToken>()))
            .Callback<OrganizationRequest, CancellationToken>((r, _) => sent = (ExecuteTransactionRequest)r)
            .ReturnsAsync(new ExecuteTransactionResponse());
        var record = await writer.BuildIpCloseDecisionAsync(Close(), default);

        await writer.CommitIpCloseAsync(record, RightUpdate(), default);

        sent.Should().NotBeNull();
        sent!.Requests.Should().HaveCount(2);
        sent.Requests[0].Should().BeOfType<UpdateRequest>().Which.ConcurrencyBehavior.Should().Be(ConcurrencyBehavior.IfRowVersionMatches);
        sent.Requests[1].Should().BeOfType<CreateRequest>().Which.Target.Id.Should().Be(record.RecordId);
        h.Created.Should().BeEmpty("the record is created only inside the transaction");
    }

    public static TheoryData<int, string> TransactionFaults() => new()
    {
        { unchecked((int)0x80040237), DecisionRecordRefusalReason.IpCloseAlreadyRecorded }, // retry: the derived id is taken
        { unchecked((int)0x80060882), DecisionRecordRefusalReason.IpCloseRightChanged },    // the right's version moved
        { unchecked((int)0x80040220), DecisionRecordRefusalReason.DataverseAccessDenied },
        { unchecked((int)0x80040265), DecisionRecordRefusalReason.CreateFailed },
    };

    [Theory]
    [MemberData(nameof(TransactionFaults))]
    public async Task Commit_AFaultInEitherRequest_RollsBackBoth_AndIsRefusedWithItsTypedReason(int faultCode, string reason)
    {
        var (h, writer) = World();
        h.Org.Setup(o => o.ExecuteAsync(It.IsAny<ExecuteTransactionRequest>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new FaultException<OrganizationServiceFault>(new OrganizationServiceFault { ErrorCode = faultCode }, "Test fault"));
        var record = await writer.BuildIpCloseDecisionAsync(Close(), default);

        var ex = (await writer.Invoking(w => w.CommitIpCloseAsync(record, RightUpdate(), default)).Should()
            .ThrowAsync<DecisionRecordRefusedException>()).Which;

        ex.Reason.Should().Be(reason);
        h.Created.Should().BeEmpty("a transaction that faults writes neither the right's close nor the record");
    }

    // ── #4980: after a duplicate or a moved version, this close's stored record decides ───────────────────────────────────────────

    private const int VersionMoved = unchecked((int)0x80060882), RecordIdTaken = unchecked((int)0x80040237);

    private static FaultException<OrganizationServiceFault> Fault(int code) => new(new OrganizationServiceFault { ErrorCode = code }, "Test fault");

    [Theory]
    [InlineData("sprk_confirmedby", RecordIdTaken, DecisionRecordRefusalReason.IpCloseAlreadyRecorded)]
    [InlineData("sprk_actioncode", VersionMoved, DecisionRecordRefusalReason.IpCloseRightChanged)]
    public async Task Commit_ARecordThatNamesNoDeciderOrNoAction_IsNeverProvenStored(string column, int fault, string reason)
    {
        var (h, writer) = World();
        var record = await writer.BuildIpCloseDecisionAsync(Close(), default);
        record.Create.Attributes.Remove(column);
        h.Org.Setup(o => o.ExecuteAsync(It.IsAny<ExecuteTransactionRequest>(), It.IsAny<CancellationToken>())).ThrowsAsync(Fault(fault));
        // A read without the missing condition would find a row.
        h.Entities.Setup(o => o.RetrieveMultipleAsync(It.Is<QueryExpression>(q => q.EntityName == "sprk_decisionrecord"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new EntityCollection(new List<Entity> { new("sprk_decisionrecord", record.RecordId) }));

        (await writer.Invoking(w => w.CommitIpCloseAsync(record, RightUpdate(), default)).Should()
            .ThrowAsync<DecisionRecordRefusedException>()).Which.Reason.Should().Be(reason);
        h.Entities.Verify(o => o.RetrieveMultipleAsync(It.Is<QueryExpression>(q => q.EntityName == "sprk_decisionrecord"), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Commit_TheStoredRecordIsReadWithoutTheRequestsToken()
    {
        var (h, writer) = World();
        var record = await writer.BuildIpCloseDecisionAsync(Close(), default);
        using var request = new CancellationTokenSource();
        h.Org.Setup(o => o.ExecuteAsync(It.IsAny<ExecuteTransactionRequest>(), It.IsAny<CancellationToken>()))
            .Callback<OrganizationRequest, CancellationToken>((_, _) => request.Cancel())
            .ThrowsAsync(Fault(VersionMoved));
        h.Entities.Setup(o => o.RetrieveMultipleAsync(It.Is<QueryExpression>(q => q.EntityName == "sprk_decisionrecord"), It.IsAny<CancellationToken>()))
            .Returns((QueryExpression _, CancellationToken token) =>
            {
                token.ThrowIfCancellationRequested();
                return Task.FromResult(new EntityCollection(new List<Entity> { new("sprk_decisionrecord", record.RecordId) }));
            });

        await writer.Awaiting(_ => writer.CommitIpCloseAsync(record, RightUpdate(), request.Token)).Should().NotThrowAsync();
    }

    [Theory]
    [InlineData(false, Version)]
    [InlineData(true, null)]
    public async Task Commit_RefusesAnUpdateThatIsNotVersionConditional_BeforeAnyWrite(bool conditional, string? version)
    {
        var (h, writer) = World();
        var record = await writer.BuildIpCloseDecisionAsync(Close(), default);
        var update = RightUpdate(version);
        if (!conditional)
            update.ConcurrencyBehavior = ConcurrencyBehavior.Default;

        (await writer.Invoking(w => w.CommitIpCloseAsync(record, update, default)).Should()
            .ThrowAsync<DecisionRecordRefusedException>()).Which.Reason.Should().Be(DecisionRecordRefusalReason.ReviewInvalid);
        h.Org.Verify(o => o.ExecuteAsync(It.IsAny<ExecuteTransactionRequest>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    // ── uac-r2 review items 1 and 3: Commit sends only the close's columns and only THIS change's Decision Record ──────────────────

    public static TheoryData<string, object> StrayColumns() => new()
    {
        { "sprk_familyid", new EntityReference("sprk_ipfamily", Guid.NewGuid()) }, // a move across a family (and its secure boundary)
        { "ownerid", new EntityReference("team", Guid.NewGuid()) },
        { "sprk_issecure", true },
        { "sprk_approvedbyuserid", new EntityReference("systemuser", Guid.NewGuid()) }, // a stage-change column, but not a close column
        { "sprk_iprightid", Guid.NewGuid() },                                            // the primary key naming ANOTHER right
    };

    [Theory]
    [MemberData(nameof(StrayColumns))]
    public async Task Commit_RefusesAnyColumnOutsideTheCloseColumns_AndSendsNothing(string column, object value)
    {
        var (h, writer) = World();
        var record = await writer.BuildIpCloseDecisionAsync(Close(), default);
        var update = RightUpdate();
        update.Target[column] = value;

        var ex = (await writer.Invoking(w => w.CommitIpCloseAsync(record, update, default)).Should()
            .ThrowAsync<DecisionRecordRefusedException>()).Which;

        ex.Reason.Should().Be(DecisionRecordRefusalReason.ReviewInvalid);
        ex.Message.Should().Contain(column);
        h.Org.Verify(o => o.ExecuteAsync(It.IsAny<OrganizationRequest>(), It.IsAny<CancellationToken>()), Times.Never);
        h.Created.Should().BeEmpty();
    }

    [Fact]
    public async Task Commit_AcceptsEveryCloseColumn_AndTheRightsOwnPrimaryKey()
    {
        var (h, writer) = World();
        h.Org.Setup(o => o.ExecuteAsync(It.IsAny<ExecuteTransactionRequest>(), It.IsAny<CancellationToken>())).ReturnsAsync(new ExecuteTransactionResponse());
        var record = await writer.BuildIpCloseDecisionAsync(Close(), default);
        var update = RightUpdate();
        foreach (var column in Sprk.Bff.Api.Services.Ip.IpStageChange.NonRoutineCloseColumns.Where(c => !update.Target.Contains(c)))
            update.Target[column] = null;
        update.Target["sprk_iprightid"] = RightId;

        await writer.CommitIpCloseAsync(record, update, default);

        h.Org.Verify(o => o.ExecuteAsync(It.IsAny<ExecuteTransactionRequest>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    // ── uac-r2 round 3 F4: nothing else rides on either request (related records are written under the writer's Global grant) ──────

    private static async Task AssertCommitRefusedAndNothingSent(
        (DecisionRecordWriterTests.Harness H, DecisionRecordWriter Writer) world, IpCloseDecisionRecord record, UpdateRequest update, string mentions)
    {
        var ex = (await world.Writer.Invoking(w => w.CommitIpCloseAsync(record, update, default)).Should()
            .ThrowAsync<DecisionRecordRefusedException>()).Which;

        ex.Reason.Should().Be(DecisionRecordRefusalReason.ReviewInvalid);
        ex.Message.Should().Contain(mentions);
        world.H.Org.Verify(o => o.ExecuteAsync(It.IsAny<OrganizationRequest>(), It.IsAny<CancellationToken>()), Times.Never);
        world.H.Created.Should().BeEmpty();
    }

    private static EntityCollection RelatedRows() => new(new List<Entity> { new("sprk_ipfamily", Guid.NewGuid()) });

    [Fact]
    public async Task Commit_RefusesRelatedRecordsOnTheRightsUpdate_AndSendsNothing()
    {
        var world = World();
        var record = await world.Writer.BuildIpCloseDecisionAsync(Close(), default);
        var update = RightUpdate();
        update.Target.RelatedEntities.Add(new Relationship("sprk_ipfamily_sprk_ipright"), RelatedRows());

        await AssertCommitRefusedAndNothingSent(world, record, update, "related");
    }

    [Fact]
    public async Task Commit_RefusesRelatedRecordsOnTheDecisionRecordsCreate_AndSendsNothing()
    {
        var world = World();
        var record = await world.Writer.BuildIpCloseDecisionAsync(Close(), default);
        record.Create.RelatedEntities.Add(new Relationship("sprk_decisionrecord_sprk_ipfamily"), RelatedRows());

        await AssertCommitRefusedAndNothingSent(world, record, RightUpdate(), "related");
    }

    [Fact]
    public async Task Commit_RefusesKeyAttributesOnTheRightsUpdate_AndSendsNothing()
    {
        var world = World();
        var record = await world.Writer.BuildIpCloseDecisionAsync(Close(), default);
        var update = RightUpdate();
        update.Target.KeyAttributes["sprk_name"] = "another right addressed by key"; // the right is addressed by its Id, never by an alternate key

        await AssertCommitRefusedAndNothingSent(world, record, update, "key");
    }

    [Fact]
    public async Task Commit_RefusesKeyAttributesOnTheDecisionRecordsCreate_AndSendsNothing()
    {
        var world = World();
        var record = await world.Writer.BuildIpCloseDecisionAsync(Close(), default);
        record.Create.KeyAttributes["sprk_name"] = "another record addressed by key";

        await AssertCommitRefusedAndNothingSent(world, record, RightUpdate(), "key");
    }

    [Fact]
    public async Task Commit_RefusesAnExtraParameterOnTheRightsUpdate_AndSendsNothing()
    {
        var world = World();
        var record = await world.Writer.BuildIpCloseDecisionAsync(Close(), default);
        var update = RightUpdate();
        update.Parameters["SuppressDuplicateDetection"] = true;

        await AssertCommitRefusedAndNothingSent(world, record, update, "SuppressDuplicateDetection");
    }

    [Fact]
    public async Task Commit_RefusesARightsUpdateWhoseRequestNameIsNotUpdate_AndSendsNothing()
    {
        // RequestName is settable: a Delete renamed into an UpdateRequest object must never reach the transaction.
        var world = World();
        var record = await world.Writer.BuildIpCloseDecisionAsync(Close(), default);
        var update = RightUpdate();
        update.RequestName = "Delete";

        await AssertCommitRefusedAndNothingSent(world, record, update, "version-conditional update");
    }

    [Fact]
    public async Task Commit_AcceptsTheUpdateAsTheStageChangeBuildsIt_WithOnlyTargetAndConcurrencyBehavior()
    {
        // must-not-fire: the update the stage route really builds carries exactly these two parameters, no related records, no keys.
        var (h, writer) = World();
        h.Org.Setup(o => o.ExecuteAsync(It.IsAny<ExecuteTransactionRequest>(), It.IsAny<CancellationToken>())).ReturnsAsync(new ExecuteTransactionResponse());
        var record = await writer.BuildIpCloseDecisionAsync(Close(), default);
        var update = RightUpdate();

        update.Parameters.Keys.Should().BeEquivalentTo("Target", "ConcurrencyBehavior");
        await writer.CommitIpCloseAsync(record, update, default);

        h.Org.Verify(o => o.ExecuteAsync(It.IsAny<ExecuteTransactionRequest>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Commit_RefusesARecordWhoseCreateIsNotTheDecisionRecordTable()
    {
        var (h, writer) = World();
        var record = await writer.BuildIpCloseDecisionAsync(Close(), default);
        record.Create.LogicalName = "sprk_ipright"; // the entity is mutable: a caller could point the create at another table

        (await writer.Invoking(w => w.CommitIpCloseAsync(record, RightUpdate(), default)).Should()
            .ThrowAsync<DecisionRecordRefusedException>()).Which.Reason.Should().Be(DecisionRecordRefusalReason.ReviewInvalid);
        h.Org.Verify(o => o.ExecuteAsync(It.IsAny<OrganizationRequest>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Commit_RefusesARecordWhoseIdIsNotTheOneDerivedFromTheUpdatesRightAndVersion()
    {
        var (h, writer) = World();

        // Built for another version than the update is conditional on: another change's record.
        var otherChange = await writer.BuildIpCloseDecisionAsync(Close(version: "999"), default);
        (await writer.Invoking(w => w.CommitIpCloseAsync(otherChange, RightUpdate(), default)).Should()
            .ThrowAsync<DecisionRecordRefusedException>()).Which.Reason.Should().Be(DecisionRecordRefusalReason.ReviewInvalid);

        // The create's id re-pointed after the build.
        var repointed = await writer.BuildIpCloseDecisionAsync(Close(), default);
        repointed.Create.Id = Guid.NewGuid();
        (await writer.Invoking(w => w.CommitIpCloseAsync(repointed, RightUpdate(), default)).Should()
            .ThrowAsync<DecisionRecordRefusedException>()).Which.Reason.Should().Be(DecisionRecordRefusalReason.ReviewInvalid);

        h.Org.Verify(o => o.ExecuteAsync(It.IsAny<OrganizationRequest>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public void TheBuiltRecord_HasNoPublicOrInternalConstructor_SoOnlyItsFactoryMakesOne()
    {
        typeof(IpCloseDecisionRecord).GetConstructors(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public
                                                      | System.Reflection.BindingFlags.NonPublic)
            .Should().OnlyContain(c => c.IsPrivate, "uac-r2 review item 1: only IpCloseDecisionRecord.Of (IL-pinned to the build) makes one");
    }

    // ── The catalog ──────────────────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void EveryNonRoutineSeedReason_HasAnIpCloseCode_AndTheCodesAreAcceptedByNoOtherEntry()
    {
        var seed = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(RepoRoot(), "scripts", "seed-data", "reference",
            "sprk_ipclosedreason_ref.json")));
        var rows = seed.RootElement.GetProperty("rows").EnumerateArray();
        var nonRoutine = rows.Where(r => r.GetProperty("sprk_nonroutine").GetBoolean()).Select(r => r.GetProperty("sprk_code").GetString()!).ToList();

        nonRoutine.Should().BeEquivalentTo(["ABANDONED", "WITHDRAWN", "SURRENDERED", "STOP_PROSECUTION"]);
        DecisionActionCatalog.IpCloseActionCodeByClosedReason.Keys.Should().BeEquivalentTo(nonRoutine);
        foreach (var code in DecisionActionCatalog.IpCloseActionCodeByClosedReason.Values)
        {
            DecisionActionCatalog.TryGetIpClose(code, out _).Should().BeTrue(code);
            DecisionActionCatalog.TryGet(code, out _).Should().BeFalse(code);
            DecisionActionCatalog.TryGetBilling(code, out _).Should().BeFalse(code);
            DecisionActionCatalog.TryGetRecordProcedure(code, out _).Should().BeFalse(code);
        }
    }

    /// <summary>The reason of a lapse after an unanswered office letter is a reason of its own, with the data of the fee's lapse: it is never read as that one.</summary>
    [Fact]
    public void TheLapseOfAnAnswer_IsASeedReasonOfItsOwn_WithTheDataOfTheLapseOfAFee()
    {
        using var seed = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(RepoRoot(), "scripts", "seed-data", "reference",
            "sprk_ipclosedreason_ref.json")));
        var rows = seed.RootElement.GetProperty("rows").EnumerateArray().ToList();
        System.Text.Json.JsonElement Row(string code) => rows.Single(r => r.GetProperty("sprk_code").GetString() == code);
        var (answer, fee) = (Row("LAPSED_ANSWER"), Row("LAPSED"));

        answer.GetProperty("sprk_name").GetString().Should().Be("Lapsed (answer to the office missed)");
        answer.GetProperty("sprk_nonroutine").GetBoolean().Should().BeFalse();
        string[] own = ["sprk_ipclosedreason_refid", "sprk_code", "sprk_name", "sprk_sourcenote"];
        IEnumerable<(string, string)> Rest(System.Text.Json.JsonElement row) =>
            row.EnumerateObject().Where(p => !own.Contains(p.Name)).Select(p => (p.Name, p.Value.GetRawText()));
        Rest(answer).Should().Equal(Rest(fee));
        rows.Select(r => r.GetProperty("sprk_ipclosedreason_refid").GetString()).Should().OnlyHaveUniqueItems();
        DecisionActionCatalog.IpCloseActionCodeByClosedReason.Should().NotContainKey("LAPSED_ANSWER");
    }

    /// <summary>The seeder of a new environment does not take the closed reasons, so this row reaches none by itself (release-order.md).</summary>
    [Fact]
    public void TheSeederOfANewEnvironment_DoesNotTakeTheClosedReasons()
    {
        var folder = Path.Combine(RepoRoot(), "src", "server", "services", "Sprk.Provisioning.ControlPlane.Core");
        var files = Directory.EnumerateFiles(folder, "*.cs", SearchOption.AllDirectories).Concat(Directory.EnumerateFiles(folder, "*.csproj"))
            .Where(f => !f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar)).Select(File.ReadAllText).ToList();

        files.Should().Contain(text => text.Contains("sprk_eventtype_ref", StringComparison.Ordinal), "the files that name the tables are looked at");
        files.Should().NotContain(text => text.Contains("sprk_ipclosedreason_ref", StringComparison.Ordinal));
    }

    private static string RepoRoot()
    {
        var dir = AppContext.BaseDirectory;
        while (dir is not null && !Directory.Exists(Path.Combine(dir, ".git")) && !File.Exists(Path.Combine(dir, ".git")))
            dir = Directory.GetParent(dir)?.FullName;
        return dir ?? throw new InvalidOperationException("Repository root not found.");
    }
}
