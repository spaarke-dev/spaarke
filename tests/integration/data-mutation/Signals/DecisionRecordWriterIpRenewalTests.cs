using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse.Ip;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Ip.Renewals;
using Sprk.Bff.Api.Services.Signals;
using Sprk.Bff.Api.Services.Signals.Actions;
using Sprk.Bff.Api.Tests.Services.Signals;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Signals;

/// <summary>
/// spaarke-ip-module-r1 task 064a (uac-r2 ruling on the 064a stop point, option (b); U3, U7): the Decision Record of a standing renewal
/// instruction, <see cref="DecisionRecordWriter.WriteIpRenewalDecisionAsync"/>. It is written alone, first, filed under the RIGHT with the family
/// as core, with NO person (no confirmed-by, no requester, an automated decider), at the id <see cref="IpRenewalDecisionKey.StandingRecordIdOf"/>
/// derives, carrying the period's due date and grace end; a second call finds it. The writer's Dataverse doubles are
/// <see cref="DecisionRecordWriterTests.Harness"/>'s, with the keyed lookups evaluated. KEEP path: tests/integration/data-mutation (ADR-038).
/// </summary>
public sealed class DecisionRecordWriterIpRenewalTests
{
    private static readonly Guid RightId = Guid.Parse("064a4000-0000-4000-8000-0000000000a1");
    private static readonly Guid FamilyId = Guid.Parse("064a4000-0000-4000-8000-0000000000f1");
    private static readonly Guid FamilyType = Guid.Parse("064a4000-0000-4000-8000-0000000000b1");
    private static readonly Guid RightType = Guid.Parse("064a4000-0000-4000-8000-0000000000b2");
    private static readonly Guid RenewalId = IpRenewalRowId.RowIdOf(RightId, null, 4);
    private static readonly DateTimeOffset At = new(2026, 12, 20, 9, 0, 0, TimeSpan.Zero);

    private static (DecisionRecordWriterTests.Harness H, DecisionRecordWriter Writer) World()
    {
        var h = DecisionRecordWriterTests.WithBillingLookups(new DecisionRecordWriterTests.Harness());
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
            new FakeTimeProvider(At), h.Log, new GateSharingWorld().Sharing, new Sprk.Bff.Api.Tests.Integration.DataMutation.CoreAncestorStamping.StampWorld().AfterWriteRestamp);
        return (h, writer);
    }

    private static IpRenewalDecisionRecordRequest Standing(
        string decision = IpRenewalDecisionKey.PayAuto, string source = "RIGHT", DateOnly? due = null, DateOnly? grace = null) =>
        new(RenewalId, RightId, 4, decision, source, due ?? new DateOnly(2026, 6, 1), grace ?? new DateOnly(2026, 12, 1), At);

    private static JsonElement Facts(Entity row) => JsonDocument.Parse(row.GetAttributeValue<string>("sprk_factsnapshot")).RootElement.GetProperty("facts");

    [Theory]
    [InlineData(IpRenewalDecisionKey.PayAuto, DecisionActionCatalog.IpRenewalPayCode)]
    [InlineData(IpRenewalDecisionKey.DoNotRenew, DecisionActionCatalog.IpRenewalDoNotRenewCode)]
    public async Task AStandingDecision_IsRecordedAtTheKeyedId_UnderTheRight_WithNoPerson_CarryingTheDatesAsDecided(string decision, string code)
    {
        var (h, writer) = World();

        var result = await writer.WriteIpRenewalDecisionAsync(Standing(decision), default);

        var row = h.Row;
        row.LogicalName.Should().Be("sprk_decisionrecord");
        row.Id.Should().Be(IpRenewalDecisionKey.StandingRecordIdOf(RenewalId, null, null, decision), "the one key helper's id (uac-r2 O-2)");
        result.RecordId.Should().Be(row.Id);
        result.AlreadyRecorded.Should().BeFalse();
        row.GetAttributeValue<EntityReference>("sprk_regardingipright").Should().Be(new EntityReference("sprk_ipright", RightId), "U7: the right is the subject");
        row.GetAttributeValue<string>("sprk_corerecordid").Should().Be(FamilyId.ToString("D"));
        row.GetAttributeValue<string>("sprk_actioncode").Should().Be(code);
        row.GetAttributeValue<OptionSetValue>("sprk_recordclass").Value.Should().Be((int)RecordedDecisionClass.Routine);
        row.Contains("sprk_confirmedby").Should().BeFalse("U3: a standing instruction has no person");
        row.Contains("sprk_createdbyperson").Should().BeFalse("nobody asked");
        h.OwnerAsks.Should().ContainSingle().Which.RequestedBy.Should().BeNull();

        var facts = Facts(row);
        facts.GetProperty("renewalId").GetString().Should().Be(RenewalId.ToString("D"));
        facts.GetProperty("periodNumber").GetInt32().Should().Be(4);
        facts.GetProperty("standingDecision").GetString().Should().Be(decision);
        facts.GetProperty("instructionSource").GetString().Should().Be("RIGHT");
        facts.GetProperty("dueDate").GetString().Should().Be("2026-06-01");
        facts.GetProperty("graceEnd").GetString().Should().Be("2026-12-01");
    }

    [Fact]
    public async Task ASecondCall_FindsTheFirstRecord_EvenWithMovedDates_AndCreatesNothing()
    {
        var (h, writer) = World();
        var first = await writer.WriteIpRenewalDecisionAsync(Standing(), default);

        var again = await writer.WriteIpRenewalDecisionAsync(Standing(due: new DateOnly(2026, 7, 1)), default);

        again.AlreadyRecorded.Should().BeTrue();
        again.RecordId.Should().Be(first.RecordId);
        h.Created.Should().ContainSingle("a resume never writes a second record; the first stands as decided");
        h.DuplicateRefusals.Should().Be(0, "the keyed lookup finds the record before any create is tried");
    }

    [Fact]
    public async Task TwoConcurrentAttempts_BothPassTheLookup_OneCreates_TheTakenIdAnswersTheOtherAlreadyRecorded()
    {
        var (h, writer) = World();
        h.HoldKeyedLookupsUntil(2);

        var results = await Task.WhenAll(
            Task.Run(() => writer.WriteIpRenewalDecisionAsync(Standing(), default)),
            Task.Run(() => writer.WriteIpRenewalDecisionAsync(Standing(), default)));

        h.Created.Should().ContainSingle();
        h.DuplicateRefusals.Should().Be(1, "both attempts passed the lookup and reached the create");
        results.Select(r => r.RecordId).Distinct().Should().ContainSingle().Which.Should().Be(h.Created[0].Id);
        results.Count(r => r.AlreadyRecorded).Should().Be(1);
    }

    public static TheoryData<string> Invalid => new() { "a user decision", "an unknown source", "grace before due", "no period" };

    [Theory]
    [MemberData(nameof(Invalid))]
    public async Task AnInvalidRequest_IsRefused_AndNothingIsWritten(string invalid)
    {
        var (h, writer) = World();
        var request = invalid switch
        {
            "a user decision" => Standing(decision: IpRenewalDecisionKey.Pay),
            "an unknown source" => Standing(source: "DEFAULT"),
            "grace before due" => Standing(grace: new DateOnly(2026, 5, 1)),
            "no period" => Standing() with { PeriodNumber = 0 },
            _ => throw new ArgumentOutOfRangeException(nameof(invalid)),
        };

        var act = () => writer.WriteIpRenewalDecisionAsync(request, default);

        (await act.Should().ThrowAsync<DecisionRecordRefusedException>()).Which.Reason.Should().Be(DecisionRecordRefusalReason.ReviewInvalid);
        h.Created.Should().BeEmpty();
    }

    /// <summary>uac-r2's check of 5785d7d1fd, F3: the REAL writer keys the record on the prior and states it in the facts (W5's double computes
    /// the id itself, so only this test sees the writer's half). And the facts rebuild the id (one helper, both formats).</summary>
    [Fact]
    public async Task ARecordAfterAPriorDecision_IsKeyedOnIt_AndItsFactsStateIt_AndRebuildItsId()
    {
        var (h, writer) = World();
        var t = new DateTime(2026, 12, 1, 9, 30, 5, DateTimeKind.Utc);
        var request = Standing(IpRenewalDecisionKey.DoNotRenew) with
        {
            PriorDecision = IpRenewalDecisionRules.DecisionPay,
            PriorDecidedOn = t.AddMilliseconds(400),
        };

        var result = await writer.WriteIpRenewalDecisionAsync(request, default);

        var row = h.Row;
        var expected = IpRenewalDecisionKey.StandingRecordIdOf(RenewalId, IpRenewalDecisionRules.DecisionPay, t, IpRenewalDecisionKey.DoNotRenew);
        row.Id.Should().Be(expected).And.NotBe(IpRenewalDecisionKey.StandingRecordIdOf(RenewalId, null, null, IpRenewalDecisionKey.DoNotRenew));
        result.RecordId.Should().Be(expected);

        var facts = Facts(row);
        facts.GetProperty("renewalId").GetString().Should().Be(RenewalId.ToString("D"));
        facts.GetProperty("priorDecision").GetString().Should().Be("PAY");
        facts.GetProperty("priorDecidedOn").GetString().Should().Be("2026-12-01T09:30:05Z");
        IpRenewalDecisionKey.StandingRecordIdOfFacts(
                RenewalId, facts.GetProperty("priorDecision").GetString(), facts.GetProperty("priorDecidedOn").GetString(), IpRenewalDecisionKey.DoNotRenew)
            .Should().Be(row.Id, "facts -> key -> id round-trips");
        IpRenewalDecisionRules.TransitionFactsOf(row.GetAttributeValue<string>("sprk_factsnapshot"))
            .Should().Be(("PAY", "2026-12-01T09:30:05Z"), "W5 reads the same facts back");
        row.GetAttributeValue<DateTime>("sprk_decidedon").Should().Be(At.UtcDateTime, "the record's decided-on is the instant W5 passed");
    }

    [Fact]
    public async Task ARecordWithNoPrior_StatesNone_AndRebuildsItsId()
    {
        var (h, writer) = World();

        await writer.WriteIpRenewalDecisionAsync(Standing(IpRenewalDecisionKey.PayAuto), default);

        var facts = Facts(h.Row);
        facts.GetProperty("priorDecision").GetString().Should().Be("NONE");
        facts.GetProperty("priorDecidedOn").ValueKind.Should().Be(JsonValueKind.Null);
        IpRenewalDecisionKey.StandingRecordIdOfFacts(RenewalId, "NONE", null, IpRenewalDecisionKey.PayAuto).Should().Be(h.Row.Id);
    }

    /// <summary>uac-r2's check 3 on the catalog commit: the hash's formula is unchanged (the code, renewal, right, period and decision, in that
    /// canonical JSON); only the code a DO_NOT_RENEW record passes to it changed.</summary>
    [Fact]
    public void TheHash_IsTheCanonicalJsonOfCodeRenewalRightPeriodAndDecision()
    {
        var request = new IpRenewalDecisionRecordRequest(
            Guid.Parse("06400000-0000-4000-8000-000000000041"), Guid.Parse("06400000-0000-4000-8000-0000000000a1"), 4,
            IpRenewalDecisionKey.DoNotRenew, "FAMILY", new DateOnly(2026, 6, 1), null, DateTimeOffset.UnixEpoch)
        {
            PriorDecision = IpRenewalDecisionRules.DecisionPay,
            PriorDecidedOn = new DateTime(2026, 5, 3, 8, 15, 42, DateTimeKind.Utc),
        };
        const string canonical =
            "{\"code\":\"ip-renewal-do-not-renew\",\"renewalId\":\"06400000-0000-4000-8000-000000000041\","
            + "\"rightId\":\"06400000-0000-4000-8000-0000000000a1\",\"period\":4,\"decision\":\"DO_NOT_RENEW\"}";

        DecisionRecordWriter.IpRenewalDecisionHash(request, DecisionActionCatalog.IpRenewalDoNotRenewCode).Should().Be(
            Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(canonical))));
        DecisionRecordWriter.IpRenewalDecisionHash(request with { DueDate = new DateOnly(2027, 6, 1), PriorDecision = null }, DecisionActionCatalog.IpRenewalDoNotRenewCode)
            .Should().Be(DecisionRecordWriter.IpRenewalDecisionHash(request, DecisionActionCatalog.IpRenewalDoNotRenewCode),
                "the dates and the prior are in the key, not the hash");
    }

    /// <summary>uac-r2's check 2: the renewal codes are in no other catalog set (the catalog's own clash check also refuses one at load).</summary>
    [Fact]
    public void TheRenewalCodes_AreInNoOtherCatalogSet()
    {
        var renewal = DecisionActionCatalog.IpRenewalActions.Select(a => a.Code).ToHashSet(StringComparer.Ordinal);
        DecisionActionCatalog.All.Concat(DecisionActionCatalog.BillingActions).Concat(DecisionActionCatalog.RecordProcedureActions)
            .Concat(DecisionActionCatalog.IpCloseActions).Concat(DecisionActionCatalog.IpFamilyWizardActions)
            .Where(a => renewal.Contains(a.Code)).Should().BeEmpty();
        renewal.Where(c => !DecisionActionCatalog.TryGetIpRenewal(c, out _) || DecisionActionCatalog.TryGet(c, out _)).Should().BeEmpty();
    }

    [Fact]
    public void TheStandingCodes_AreAClosedSetOfTheirOwn()
    {
        DecisionActionCatalog.IpRenewalActions.Select(a => a.Code).Should().Equal(
            DecisionActionCatalog.IpRenewalPayCode, DecisionActionCatalog.IpRenewalAbandonCode, DecisionActionCatalog.IpRenewalHoldCode,
            DecisionActionCatalog.IpRenewalDoNotRenewCode, DecisionActionCatalog.IpRenewalStandingWithdrawnCode);
        new[] { "ip-renewal-pay", "ip-renewal-abandon", "ip-renewal-hold", "ip-renewal-do-not-renew", "ip-renewal-standing-withdrawn" }
            .Should().Equal(DecisionActionCatalog.IpRenewalActions.Select(a => a.Code), "the codes agreed with rules-engine-r1");
        DecisionActionCatalog.All.Should().NotContain(a => a.Code.StartsWith("ip-renewal-", StringComparison.Ordinal));
        IpRenewalDecisionKey.StandingDecisions.Select(IpRenewalDecisionKey.StandingActionCodeOf)
            .Should().OnlyContain(c => DecisionActionCatalog.IpRenewalActions.Any(a => a.Code == c))
            .And.NotContain(IpRenewalDecisionKey.WithdrawalActionCode(), "no decision has the code of a withdrawal");
    }

    // =====================================================================================
    // The withdrawal of a standing decision (task 064c-4)
    // =====================================================================================

    private static IpRenewalDecisionRecordRequest Withdrawal(
        long? prior = IpRenewalDecisionRules.DecisionAbandon, DateTime? priorOn = null, string endedBy = "PARENT") =>
        IpRenewalDecisionRecordRequest.Withdrawal(RenewalId, RightId, 4, endedBy, prior, priorOn ?? new DateTime(2026, 11, 2, 8, 0, 0, DateTimeKind.Utc), At);

    [Theory]
    [InlineData(IpRenewalDecisionRules.DecisionPay, "PAY", "PARENT")]
    [InlineData(IpRenewalDecisionRules.DecisionAbandon, "ABANDON", "OTHER")]
    public async Task AWithdrawal_IsRecordedAtItsOwnId_WithNoPerson_AndSaysOnlyTheEarlierDecisionAndTheKindOfLevel(long prior, string text, string endedBy)
    {
        var (h, writer) = World();

        var result = await writer.WriteIpRenewalDecisionAsync(Withdrawal(prior, endedBy: endedBy), CancellationToken.None);
        var again = await writer.WriteIpRenewalDecisionAsync(Withdrawal(prior, endedBy: endedBy), CancellationToken.None);

        var row = h.Created.Should().ContainSingle().Subject;
        row.Id.Should().Be(IpRenewalDecisionKey.WithdrawalRecordIdOf(RenewalId, prior, new DateTime(2026, 11, 2, 8, 0, 0, DateTimeKind.Utc)));
        (result.RecordId, again.RecordId, again.AlreadyRecorded).Should().Be((row.Id, row.Id, true));
        row.GetAttributeValue<EntityReference>("sprk_regardingipright").Should().Be(new EntityReference("sprk_ipright", RightId));
        row.GetAttributeValue<string>("sprk_actioncode").Should().Be("ip-renewal-standing-withdrawn");
        row.Contains("sprk_confirmedby").Should().BeFalse();
        row.Contains("sprk_createdbyperson").Should().BeFalse();
        Facts(row).EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetString()).Should().Equal(new Dictionary<string, string?>
        {
            ["renewalId"] = RenewalId.ToString("D"),
            ["priorDecision"] = text,
            ["priorDecidedOn"] = IpRenewalDecisionKey.PriorDecidedOnFact(new DateTime(2026, 11, 2, 8, 0, 0, DateTimeKind.Utc)),
            ["endedBy"] = endedBy,
        });
        IpRenewalDecisionKey.WithdrawalRecordIdOfFacts(RenewalId, text, Facts(row).GetProperty("priorDecidedOn").GetString()!).Should().Be(row.Id);
        row.Attributes.Values.OfType<string>().Should().NotContain(s => s.Contains("PAY_AUTO") || s.Contains("DO_NOT_RENEW") || s.Contains("fromPeriod"));
    }

    [Theory]
    [InlineData("no earlier decision")]
    [InlineData("an earlier hold")]
    [InlineData("no earlier decided-on")]
    [InlineData("another word for the level")]
    public async Task AWithdrawalOfNothing_OrWithAFreeWord_IsRefused_AndNothingIsWritten(string invalid)
    {
        var (h, writer) = World();
        var request = invalid switch
        {
            "no earlier decision" => Withdrawal(prior: null),
            "an earlier hold" => Withdrawal(IpRenewalDecisionRules.DecisionHold),
            "no earlier decided-on" => Withdrawal() with { PriorDecidedOn = null },
            _ => Withdrawal(endedBy: "Parent right EP 1234"),
        };

        (await writer.Invoking(w => w.WriteIpRenewalDecisionAsync(request, CancellationToken.None)).Should().ThrowAsync<DecisionRecordRefusedException>())
            .Which.Reason.Should().Be(DecisionRecordRefusalReason.ReviewInvalid);

        h.Created.Should().BeEmpty();
    }
}
