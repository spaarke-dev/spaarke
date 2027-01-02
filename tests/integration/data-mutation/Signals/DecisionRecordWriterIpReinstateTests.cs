using System.ServiceModel;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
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
/// spaarke-ip-module-r1 task 064 slice R1a: the Decision Record of a reinstatement (<see cref="DecisionRecordWriter.BuildIpReinstateDecisionAsync"/>)
/// and its one transaction (<see cref="DecisionRecordWriter.CommitIpReinstateAsync"/>). The commit is as strict as the close's and only opens; the
/// close's commit only closes; no other way of recording a decision takes the code. KEEP path: tests/integration/data-mutation (ADR-038).
/// </summary>
public sealed partial class DecisionRecordWriterIpReinstateTests(Xunit.Abstractions.ITestOutputHelper refusals)
{
    private static readonly Guid RightId = Guid.Parse("064c4000-0000-4000-8000-0000000000a1");
    private static readonly Guid FamilyId = Guid.Parse("064c4000-0000-4000-8000-0000000000f1");
    private static readonly Guid StageId = Guid.Parse("064c4000-0000-4000-8000-0000000000d1");
    private static readonly Guid ReasonId = Guid.Parse("064c4000-0000-4000-8000-0000000000c1");
    private static readonly Guid Person = Guid.Parse("064c4000-0000-4000-8000-0000000000e1");
    private static readonly Guid FamilyType = Guid.Parse("064c4000-0000-4000-8000-0000000000b1");
    private static readonly Guid RightType = Guid.Parse("064c4000-0000-4000-8000-0000000000b2");
    private static readonly DateTimeOffset Now = new(2026, 12, 9, 12, 0, 0, TimeSpan.Zero);
    private const string Version = "1234567";
    private const int Planned = 659490000, Active = 659490002, Closed = 659490003;

    private static (DecisionRecordWriterTests.Harness H, DecisionRecordWriter Writer) World(
        CoreAncestorAfterWriteRestamp? restamp = null, TimeProvider? clock = null)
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
            clock ?? new FakeTimeProvider(Now), h.Log, new GateSharingWorld().Sharing,
            restamp ?? new Sprk.Bff.Api.Tests.Integration.DataMutation.CoreAncestorStamping.StampWorld().AfterWriteRestamp);
        return (h, writer);
    }

    private static IpReinstatementFacts Facts(string version = Version) => new(RightId, version, "LAPSED", "GRANTED",
        new IpReinstatementAnswers(StageId, new DateOnly(2026, 12, 1), "PAID", new DateOnly(2026, 11, 20), null, 5), LapsedPeriodOpen: false, HasDesignItemRows: true);

    /// <summary>The right's update as the reinstatement builds it.</summary>
    private static UpdateRequest Opening(string? version = Version) => new()
    {
        Target = new Entity("sprk_ipright", RightId)
        {
            RowVersion = version,
            ["sprk_stageid"] = new EntityReference("sprk_ipstage_ref", StageId),
            ["sprk_lifecycle"] = new OptionSetValue(Active),
            ["sprk_closedreasonid"] = null,
        },
        ConcurrencyBehavior = ConcurrencyBehavior.IfRowVersionMatches,
    };

    private static async Task<(DecisionRecordWriterTests.Harness H, DecisionRecordWriter Writer, IpReinstateDecisionRecord Record)> Built()
    {
        var (h, writer) = World();
        return (h, writer, await writer.BuildIpReinstateDecisionAsync(Facts(), Person, Now, default));
    }

    private static async Task<string> RefusalOf(Func<Task> act)
    {
        var ex = (await act.Should().ThrowAsync<DecisionRecordRefusedException>()).Which;
        ex.Reason.Should().Be(DecisionRecordRefusalReason.ReviewInvalid);
        return ex.Message;
    }

    private static void NothingSent(DecisionRecordWriterTests.Harness h)
    {
        h.Org.Verify(o => o.ExecuteAsync(It.IsAny<ExecuteTransactionRequest>(), It.IsAny<CancellationToken>()), Times.Never);
        h.Created.Should().BeEmpty();
    }

    // ── Build ────────────────────────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task TheRecord_IsBuiltFiledUnderTheRight_StampedWithItsFamily_WithEveryFact_AndNotCreated()
    {
        var (h, _, record) = await Built();

        var row = record.Create;
        row.LogicalName.Should().Be("sprk_decisionrecord");
        row.Id.Should().Be(record.RecordId).And.Be(DecisionRecordWriter.DecisionRecordIdOf(IpReinstateDecisionKey.IdOf(RightId, Version)));
        row.GetAttributeValue<string>("sprk_actioncode").Should().Be("ip-reinstate");
        row.GetAttributeValue<OptionSetValue>("sprk_recordclass").Value.Should().Be((int)RecordedDecisionClass.Judgement);
        row.GetAttributeValue<EntityReference>("sprk_regardingipright").Id.Should().Be(RightId);
        row.GetAttributeValue<EntityReference>("sprk_regardingipfamily").Id.Should().Be(FamilyId);
        row.GetAttributeValue<EntityReference>("sprk_confirmedby").Id.Should().Be(Person);
        row.GetAttributeValue<EntityReference>("sprk_createdbyperson").Id.Should().Be(Person);

        var facts = System.Text.Json.JsonDocument.Parse(row.GetAttributeValue<string>("sprk_factsnapshot")).RootElement.GetProperty("facts");
        facts.EnumerateObject().Select(f => (f.Name, f.Value.ToString())).Should().BeEquivalentTo(new[]
        {
            ("rightId", RightId.ToString("D")), ("rowVersion", Version), ("closedReasonBefore", "LAPSED"), ("stage", "GRANTED"), ("stageId", StageId.ToString("D")),
            ("reinstatedOn", "2026-12-01"), ("fee", "PAID"), ("feeDate", "2026-11-20"), ("feeDateKind", ""), ("lapsedPeriod", "5"), ("lapsedPeriodOpen", "False"),
            ("hasDesignItemRows", "True"),
        });
        NothingSent(h);
    }

    [Fact]
    public async Task TheId_ComesFromTheRightAndItsVersion_AndIsNeverAClosesId()
    {
        IpReinstateDecisionKey.RecordIdOf(RightId, Version).Should().NotBe(IpReinstateDecisionKey.RecordIdOf(RightId, "1234999"));
        IpReinstateDecisionKey.RecordIdOf(RightId, Version).Should().NotBe(DecisionRecordWriter.DecisionRecordIdOf(IpCloseDecisionKey.IdOf(RightId, Version)));
        var (_, writer) = World();
        (await writer.BuildIpReinstateDecisionAsync(Facts(), Guid.NewGuid(), Now, default)).RecordId
            .Should().Be(IpReinstateDecisionKey.RecordIdOf(RightId, Version), "the person is not in the key");
    }

    [Fact]
    public async Task FactsThatAreNotComplete_OrNoPerson_AreRefused_BeforeAnyRead()
    {
        var (h, writer) = World();
        foreach (var facts in new[]
                 {
                     Facts() with { ClosedReasonBefore = "ABANDONED" }, Facts() with { RowVersion = "" }, Facts() with { StageCode = "" },
                     Facts() with { LapsedPeriodOpen = null }, Facts() with { Answers = Facts().Answers with { FeeDate = null } },
                 })
        {
            await RefusalOf(() => writer.BuildIpReinstateDecisionAsync(facts, Person, Now, default));
        }

        await RefusalOf(() => writer.BuildIpReinstateDecisionAsync(Facts(), Guid.Empty, Now, default));
        h.Entities.Invocations.Should().BeEmpty();
    }

    // ── Commit: one transaction, and only an opening ─────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Commit_SendsTheRightsUpdateAndTheRecordsCreate_InOneTransaction()
    {
        var (h, writer, record) = await Built();
        ExecuteTransactionRequest? sent = null;
        h.Org.Setup(o => o.ExecuteAsync(It.IsAny<ExecuteTransactionRequest>(), It.IsAny<CancellationToken>()))
            .Callback<OrganizationRequest, CancellationToken>((r, _) => sent = (ExecuteTransactionRequest)r)
            .ReturnsAsync(new ExecuteTransactionResponse());

        await writer.CommitIpReinstateAsync(record, Opening(), default);

        sent!.Requests.Should().HaveCount(2);
        sent.Requests[0].Should().BeOfType<UpdateRequest>().Which.Target.Id.Should().Be(RightId);
        sent.Requests[1].Should().BeOfType<CreateRequest>().Which.Target.Id.Should().Be(record.RecordId);
        h.Created.Should().BeEmpty();
    }

    /// <summary>The record's owner is the resolver's answer, in the create as it is sent; a Secure Record Owners team is read back once it is written.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Commit_CreatesTheRecordWithTheResolversOwner_AndReadsASecureTeamBack(bool secure)
    {
        var (h, writer) = World();
        var team = Guid.NewGuid();
        h.ReadBackTeam = team;
        h.Ownership.Setup(r => r.ResolveOwnerAsync(It.IsAny<RecordOwnershipContext>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(RecordOwnerResolution.Owned(team) with { IsSecureOwner = secure });
        ExecuteTransactionRequest? sent = null;
        h.Org.Setup(o => o.ExecuteAsync(It.IsAny<ExecuteTransactionRequest>(), It.IsAny<CancellationToken>()))
            .Callback<OrganizationRequest, CancellationToken>((r, _) => sent = (ExecuteTransactionRequest)r)
            .ReturnsAsync(new ExecuteTransactionResponse());

        var record = await writer.BuildIpReinstateDecisionAsync(Facts(), Person, Now, default);
        await writer.CommitIpReinstateAsync(record, Opening(), default);

        sent!.Requests.OfType<CreateRequest>().Should().ContainSingle().Which.Target
            .GetAttributeValue<EntityReference>("ownerid").Should().Be(new EntityReference("team", team));
        h.Org.Verify(o => o.RetrieveAsync("sprk_decisionrecord", record.RecordId, It.Is<Microsoft.Xrm.Sdk.Query.ColumnSet>(c => c.Columns.Contains("owningteam")),
            It.IsAny<CancellationToken>()), secure ? Times.Once() : Times.Never());
        h.Log.Entries.Should().NotContain(e => e.EventId == DecisionRecordEvents.SecureOwnerMismatch);
    }

    [Fact]
    public async Task AnOwnerThatIsRefused_StopsTheBuild_AndNothingIsSent()
    {
        var (h, writer) = World();
        h.Ownership.Setup(r => r.ResolveOwnerAsync(It.IsAny<RecordOwnershipContext>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(RecordOwnerResolution.Refused(RecordOwnerRefusal.SecureOwnerTeamUnresolved, "scripted"));

        (await writer.Invoking(w => w.BuildIpReinstateDecisionAsync(Facts(), Person, Now, default)).Should().ThrowAsync<DecisionRecordRefusedException>())
            .Which.Reason.Should().Be(DecisionRecordRefusalReason.OwnerRefused);
        NothingSent(h);
    }

    [Theory]
    [InlineData(unchecked((int)0x80040237), DecisionRecordRefusalReason.IpReinstateAlreadyRecorded)]
    [InlineData(unchecked((int)0x80060882), DecisionRecordRefusalReason.IpReinstateRightChanged)]
    [InlineData(unchecked((int)0x80040220), DecisionRecordRefusalReason.DataverseAccessDenied)]
    [InlineData(unchecked((int)0x80040265), DecisionRecordRefusalReason.CreateFailed)]
    public async Task Commit_AFaultInEitherRequest_IsRefusedWithItsReason_AndNothingElseIsWritten(int fault, string reason)
    {
        var (h, writer, record) = await Built();
        h.Org.Setup(o => o.ExecuteAsync(It.IsAny<ExecuteTransactionRequest>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new FaultException<OrganizationServiceFault>(new OrganizationServiceFault { ErrorCode = fault }, "Test fault"));

        (await writer.Invoking(w => w.CommitIpReinstateAsync(record, Opening(), default)).Should().ThrowAsync<DecisionRecordRefusedException>())
            .Which.Reason.Should().Be(reason);
        h.Created.Should().BeEmpty();
        h.Log.Entries.Count(e => e.EventId == DecisionRecordEvents.WriteRefused).Should().Be(
            reason is DecisionRecordRefusalReason.IpReinstateAlreadyRecorded or DecisionRecordRefusalReason.IpReinstateRightChanged ? 0 : 1,
            "the caller logs the two whose record can be stored");
    }

    [Theory]
    [InlineData("closes")]
    [InlineData("goes back to Planned")]
    [InlineData("names no lifecycle")]
    [InlineData("names no stage")]
    [InlineData("keeps the closed reason")]
    [InlineData("does not clear the closed reason")]
    public async Task Commit_RefusesAnUpdateThatDoesNotOpenTheRight(string how)
    {
        var (h, writer, record) = await Built();
        var update = Opening();
        switch (how)
        {
            case "closes": update.Target["sprk_lifecycle"] = new OptionSetValue(Closed); break;
            case "goes back to Planned": update.Target["sprk_lifecycle"] = new OptionSetValue(Planned); break;
            case "names no lifecycle": update.Target.Attributes.Remove("sprk_lifecycle"); break;
            case "names no stage": update.Target["sprk_stageid"] = null; break;
            case "keeps the closed reason": update.Target.Attributes.Remove("sprk_closedreasonid"); break;
            default: update.Target["sprk_closedreasonid"] = new EntityReference("sprk_ipclosedreason_ref", ReasonId); break;
        }

        (await RefusalOf(() => writer.CommitIpReinstateAsync(record, update, default))).Should().Contain("active lifecycle");
        NothingSent(h);
    }

    public static TheoryData<string> StrictnessCases() => new()
    {
        "no version", "not conditional", "another table", "no right", "a column outside the status columns", "another right's key", "a related record",
        "a key attribute", "an extra parameter", "another request name", "a related record on the create", "another right", "another version", "another record id",
    };

    [Theory]
    [MemberData(nameof(StrictnessCases))]
    public async Task Commit_IsAsStrictAsTheCloses(string how)
    {
        var (h, writer, record) = await Built();
        var update = Opening();
        var related = new EntityCollection(new List<Entity> { new("sprk_ipfamily", Guid.NewGuid()) });
        switch (how)
        {
            case "no version": update.Target.RowVersion = null; break;
            case "not conditional": update.ConcurrencyBehavior = ConcurrencyBehavior.Default; break;
            case "another table": update.Target.LogicalName = "sprk_ipfamily"; break;
            case "no right": update.Target.Id = Guid.Empty; break;
            case "a column outside the status columns": update.Target["sprk_familyid"] = new EntityReference("sprk_ipfamily", Guid.NewGuid()); break;
            case "another right's key": update.Target["sprk_iprightid"] = Guid.NewGuid(); break;
            case "a related record": update.Target.RelatedEntities.Add(new Relationship("x"), related); break;
            case "a key attribute": update.Target.KeyAttributes["sprk_name"] = "x"; break;
            case "an extra parameter": update.Parameters["SuppressDuplicateDetection"] = true; break;
            case "another request name": update.RequestName = "Upsert"; break;
            case "a related record on the create": record.Create.RelatedEntities.Add(new Relationship("x"), related); break;
            case "another right": update.Target.Id = Guid.NewGuid(); break;
            case "another version": update.Target.RowVersion = "1234999"; break;
            default: record.Create.Id = Guid.NewGuid(); break;
        }

        await RefusalOf(() => writer.CommitIpReinstateAsync(record, update, default));
        NothingSent(h);
    }

    /// <summary>The close's commit takes no opening: the pair of <see cref="Commit_RefusesAnUpdateThatDoesNotOpenTheRight"/>.</summary>
    [Fact]
    public async Task TheClosesCommit_RefusesToOpenARight()
    {
        var (h, writer) = World();
        var close = await writer.BuildIpCloseDecisionAsync(
            new IpCloseDecisionRecordRequest(RightId, Version, ReasonId, "ABANDONED", StageId, "CLOSED", Person), default);

        (await RefusalOf(() => writer.CommitIpCloseAsync(close, Opening(), default))).Should().Contain("Closed");
        NothingSent(h);
    }

    // ── The code belongs to this entry only ──────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void TheReinstateCode_IsInNoOtherCatalogSet()
    {
        const string code = DecisionActionCatalog.IpReinstateCode;
        DecisionActionCatalog.IpReinstateActions.Select(a => a.Code).Should().Equal("ip-reinstate").And.Equal(code);
        DecisionActionCatalog.TryGetIpReinstate(code, out var definition).Should().BeTrue();
        definition.RecordClass.Should().Be(DecisionRecordClass.Judgement);
        DecisionActionCatalog.TryGet(code, out _).Should().BeFalse();
        DecisionActionCatalog.TryGetBilling(code, out _).Should().BeFalse();
        DecisionActionCatalog.TryGetRecordProcedure(code, out _).Should().BeFalse();
        DecisionActionCatalog.TryGetIpClose(code, out _).Should().BeFalse();
        DecisionActionCatalog.TryGetIpFamilyWizard(code, out _).Should().BeFalse();
        DecisionActionCatalog.TryGetIpRenewal(code, out _).Should().BeFalse();
    }

    public static TheoryData<string, string> EachWayWithEachCode()
    {
        var data = new TheoryData<string, string>();
        foreach (var code in new[]
                 {
                     DecisionActionCatalog.IpReinstateCode, DecisionActionCatalog.IpRenewalLapsedCode, " IP-Reinstate ", "IP-Renewal-Lapsed",
                     DecisionActionCatalog.IpRightClosedCode, DecisionActionCatalog.IpRightReopenedCode, " IP-Right-Closed ", "IP-RIGHT-REOPENED",
                 })
        {
            foreach (var way in new[]
                     {
                         "a Signal's decision",
                         "a follow-on",
                         "a billing decision",
                         "a Procedure's decision",
                         "a gate's decision",
                         "a close",
                         "a standing renewal instruction",
                     })
            {
                data.Add(way, code);
            }
        }

        return data;
    }

    /// <summary>Every general way of recording a decision, each with everything else in order. The codes of the reinstatement, of the system's lapse,
    /// and of a right's routine close and reopening are refused.</summary>
    [Theory]
    [MemberData(nameof(EachWayWithEachCode))]
    public async Task EveryGeneralWayOfRecordingADecision_RefusesACodeOfItsOwnEntry(string way, string code)
    {
        var (h, writer) = World();
        var right = new DecisionRecordRef("sprk_ipright", RightId);
        var values = new Dictionary<string, object?> { ["stage"] = StageId, ["reinstatedOn"] = "2026-12-01", ["fee"] = "PAID" };
        var step = new DecisionRecordStep(code, Taken: true, values, "Reinstated", [right]);
        var facts = new Dictionary<string, object?> { ["fact"] = "value" };
        var good = new DecisionRecordStep("mark-complete", Taken: true, new Dictionary<string, object?> { ["completedOn"] = "2026-12-01" }, "Completed", [right]);
        DecisionRecordRequest Decision(IReadOnlyList<DecisionRecordStep> steps, IReadOnlyList<DecisionRecordFollowOn> followOns) => new(
            Guid.NewGuid(), Guid.NewGuid(), new DecisionRecordCore("sprk_ipfamily", FamilyId, FamilyType), right, Person, Now, steps, followOns, "2b", [Guid.NewGuid()],
            facts, "attorney", null, null);

        Func<Task> act = way switch
        {
            "a Signal's decision" => () => writer.WriteAsync(Decision([step], [])),
            "a follow-on" => () => writer.WriteAsync(Decision([good], [new DecisionRecordFollowOn(code, "sprk_ipright", RightId)])),
            "a billing decision" => () => writer.WriteBillingDecisionAsync(new BillingDecisionRecordRequest(
                Guid.NewGuid(), code, right, Person, "attorney", values, "Reinstated", facts, null, null)),
            "a Procedure's decision" => () => writer.WriteRecordProcedureDecisionAsync(new RecordProcedureDecisionRecordRequest(
                Guid.NewGuid(), code, right, Person, "attorney", values, "Reinstated", facts, null)),
            "a gate's decision" => () => writer.WriteGateDecisionAsync(new GateDecisionRecordRequest(
                Guid.NewGuid(), Guid.NewGuid(), Authorize: true, "reason", code, "Reinstate", facts)),
            "a close" => () => writer.BuildIpCloseDecisionAsync(new IpCloseDecisionRecordRequest(RightId, Version, ReasonId, code, StageId, "CLOSED", Person), default),
            _ => () => writer.WriteIpRenewalDecisionAsync(new IpRenewalDecisionRecordRequest(
                Guid.NewGuid(), RightId, 5, code, "RIGHT", new DateOnly(2026, 3, 31), null, Now), default),
        };

        var refusal = (await act.Should().ThrowAsync<DecisionRecordRefusedException>()).Which;
        refusal.Reason.Should().BeOneOf([DecisionRecordRefusalReason.RecordClassUnderivable, DecisionRecordRefusalReason.ReviewInvalid], refusal.Message);
        refusals.WriteLine($"{way}: {refusal.Reason}: {refusal.Message}");
        NothingSent(h);
    }

    [Fact]
    public void TheBuiltRecord_HasOnlyAPrivateConstructor() =>
        typeof(IpReinstateDecisionRecord).GetConstructors(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public
                                                          | System.Reflection.BindingFlags.NonPublic).Should().OnlyContain(c => c.IsPrivate);
}
