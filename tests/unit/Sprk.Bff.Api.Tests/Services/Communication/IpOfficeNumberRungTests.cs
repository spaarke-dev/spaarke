using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Communication.Engine;
using Sprk.Bff.Api.Services.Communication.Engine.Rungs;
using Sprk.Bff.Api.Services.Communication.Models;
using Sprk.Bff.Api.Services.Ip;
using Xunit;
using DataverseEntity = Microsoft.Xrm.Sdk.Entity;

namespace Sprk.Bff.Api.Tests.Services.Communication;

/// <summary>
/// spaarke-ip-module-r1 task 033 (FR-18): the inbound office-mail rung. The REAL extractor, matcher, normaliser, rung, mapper and
/// resolver run over one boundary double: an in-memory set of offices and rights that answers the matcher's real query (so the
/// columns and forms it asks for are what is tested). ADR-038: contract and negatives only.
/// </summary>
public class IpOfficeNumberRungTests
{
    private static readonly Guid UsOffice = Guid.NewGuid();
    private static readonly Guid EpOffice = Guid.NewGuid();
    private static readonly Guid WoOffice = Guid.NewGuid();
    private static readonly Guid CnOffice = Guid.NewGuid();
    private static readonly Guid FamilyId = Guid.NewGuid();
    private static readonly Guid CommunicationId = Guid.NewGuid();
    private const string InventionTitle = "Quantum widget for harvesting moonlight";

    private readonly Mock<IDataverseService> _dv = new();
    private readonly List<FakeRight> _rights = [];
    private readonly List<string> _queriedTables = [];
    private readonly HashSet<Guid> _secureFamilies = [];
    private readonly CapturingLogger<IncomingAssociationResolver> _resolverLog = new();
    private readonly CapturingLogger<IpRightNumberMatcher> _matcherLog = new();
    private readonly CapturingLogger<IpOfficeNumberRung> _rungLog = new();

    private sealed record FakeRight(
        Guid Id, Guid Office, string? App = null, string? Intl = null, string? Reg = null,
        bool Secure = false, bool Active = true, Guid? Family = null)
    {
        public string? Identity => App ?? Intl;
    }

    public IpOfficeNumberRungTests()
    {
        var offices = new Dictionary<string, Guid> { ["US"] = UsOffice, ["EP"] = EpOffice, ["WO"] = WoOffice, ["CN"] = CnOffice };

        _dv.Setup(d => d.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((QueryExpression q, CancellationToken _) =>
            {
                _queriedTables.Add(q.EntityName);
                var rows = q.EntityName switch
                {
                    "sprk_countryregion_ref" => offices.Select(o => new DataverseEntity("sprk_countryregion_ref", o.Value) { ["sprk_st3code"] = o.Key }),
                    "sprk_ipright" => _rights.Where(r => Matches(r, q)).Select(r => new DataverseEntity("sprk_ipright", r.Id)),
                    _ => [],
                };
                return new EntityCollection(rows.ToList());
            });

        _dv.Setup(d => d.RetrieveAsync("sprk_ipright", It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string _, Guid id, string[] _, CancellationToken _) =>
            {
                var right = _rights.Single(r => r.Id == id);
                var row = new DataverseEntity("sprk_ipright", id)
                {
                    ["sprk_issecure"] = right.Secure,
                    ["sprk_name"] = InventionTitle,
                    ["sprk_referencenumber"] = "P2026-0001-US01",
                };
                if (right.Family is { } family)
                {
                    row["sprk_familyid"] = new EntityReference("sprk_ipfamily", family);
                }

                return row;
            });
        _dv.Setup(d => d.RetrieveAsync("sprk_ipfamily", It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string _, Guid id, string[] _, CancellationToken _) =>
                new DataverseEntity("sprk_ipfamily", id) { ["sprk_issecure"] = _secureFamilies.Contains(id) });
        _dv.Setup(d => d.QueryRecordTypeRefAsync("sprk_ipright", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new DataverseEntity("sprk_recordtype_ref", Guid.NewGuid())
            {
                ["sprk_recorddisplayname"] = "IP Right",
                ["sprk_regardingrecordnumberfield"] = "sprk_referencenumber",
            });
        _dv.Setup(d => d.UpdateAsync("sprk_communication", CommunicationId, It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
    }

    /// <summary>The query as Dataverse would answer it: active, at the office, one of the number columns equal to one of the forms.</summary>
    private static bool Matches(FakeRight right, QueryExpression query)
    {
        object? Value(string attribute) => attribute switch
        {
            "statecode" => right.Active ? 0 : 1,
            "sprk_officeid" => right.Office,
            "sprk_applicationnumbernorm" => right.App,
            "sprk_internationalnumbernorm" => right.Intl,
            "sprk_registrationnumbernorm" => right.Reg,
            "sprk_identitynumbernorm" => right.Identity,
            _ => throw new InvalidOperationException("the matcher asked for an unexpected column: " + attribute),
        };

        bool Condition(ConditionExpression c) => c.Operator switch
        {
            ConditionOperator.Equal => Equals(Value(c.AttributeName), c.Values[0]),
            ConditionOperator.In => c.Values.Any(v => Equals(Value(c.AttributeName), v)),
            _ => throw new InvalidOperationException("unexpected operator " + c.Operator),
        };

        bool Filter(FilterExpression f) =>
            f.FilterOperator == LogicalOperator.And
                ? f.Conditions.All(Condition) && f.Filters.All(Filter)
                : f.Conditions.Any(Condition) || f.Filters.Any(Filter);

        return Filter(query.Criteria);
    }

    private FakeRight AddRight(Guid office, string? app = null, string? intl = null, string? reg = null, bool secure = false, Guid? family = null)
    {
        var right = new FakeRight(Guid.NewGuid(), office, app, intl, reg, secure, Family: family ?? FamilyId);
        _rights.Add(right);
        return right;
    }

    private IpOfficeNumberRung NewRung()
    {
        var matcher = new IpRightNumberMatcher(_dv.Object, _matcherLog);
        return new IpOfficeNumberRung(matcher, _dv.Object, _rungLog);
    }

    private static NormalizedMessage Mail(string? body, string? subject = "Notice", string? from = "docketing@example.com") =>
        new() { Direction = CommunicationDirection.Incoming, Subject = subject, BodyText = body, From = from };

    private Task<IReadOnlyList<RungMatch>> Evaluate(NormalizedMessage message) =>
        NewRung().EvaluateAsync(message, new AssociationContext(), CancellationToken.None);

    // ── The stated contract ──────────────────────────────────────────────────────

    [Fact]
    public async Task AnEmailNamingUs17123456_AssociatesWithTheUsRightWhoseNormalisedNumberIs17123456()
    {
        var us = AddRight(UsOffice, app: "17123456");
        AddRight(EpOffice, app: "17123456"); // the same digits at another office is not this right

        var matches = await Evaluate(Mail("Please see the Office Action for US 17/123,456."));

        var match = matches.Should().ContainSingle().Subject;
        match.RegardingFieldName.Should().Be("sprk_regardingipright");
        match.Target!.LogicalName.Should().Be("sprk_ipright");
        match.Target.Id.Should().Be(us.Id);
        match.Rung.Should().Be(RungKind.IpOfficeNumber);
        match.Confidence.Should().Be(IpOfficeNumberRung.MatchConfidence);
    }

    [Fact]
    public async Task ARegistrationNumberAssociatesWithItsRight_AndAKindCodeIsNotPartOfTheNumber()
    {
        var us = AddRight(UsOffice, app: "17123456", reg: "11234567");

        var matches = await Evaluate(Mail("Issue notification for U.S. Pat. No. 11,234,567 B2."));

        matches.Should().ContainSingle().Which.Target!.Id.Should().Be(us.Id);
    }

    [Fact]
    public async Task APctNumberAndAMadridNumberAssociateWithTheirRights()
    {
        var pct = AddRight(WoOffice, app: "PCTUS2025000100", intl: "PCTUS2025000100");
        var madrid = AddRight(WoOffice, app: "1700001", intl: "1700001");

        var pctMatches = await Evaluate(Mail("Notification concerning PCT/US2025/000100."));
        var madridMatches = await Evaluate(Mail("International Registration No. 1700001 was recorded.", from: "madrid@wipo.int"));

        pctMatches.Should().ContainSingle().Which.Target!.Id.Should().Be(pct.Id);
        madridMatches.Should().ContainSingle().Which.Target!.Id.Should().Be(madrid.Id);
    }

    [Theory]
    [InlineData("EP250001007")]  // the form the fixtures store: the office prints the EP prefix
    [InlineData("250001007")]    // the same number stored without it
    public async Task BothStoredFormsOfAnEpNumberAreFound_WhateverFormTheMailPrints(string stored)
    {
        var ep = AddRight(EpOffice, app: stored);

        (await Evaluate(Mail("Communication under Rule 71(3) EPC for EP25000100.7"))).Should().ContainSingle().Which.Target!.Id.Should().Be(ep.Id);
        (await Evaluate(Mail("Communication for EP 25000100.7"))).Should().ContainSingle().Which.Target!.Id.Should().Be(ep.Id);
    }

    [Fact]
    public async Task ALabelledNumberFromAnOfficesOwnDomainTakesThatOffice()
    {
        var us = AddRight(UsOffice, app: "17123456");

        var fromOffice = await Evaluate(Mail("Application No. 17/123,456 is allowed.", from: "noreply@uspto.gov"));
        var fromElsewhere = await Evaluate(Mail("Application No. 17/123,456 is allowed.", from: "someone@example.com"));

        fromOffice.Should().ContainSingle().Which.Target!.Id.Should().Be(us.Id);
        fromElsewhere.Should().BeEmpty();
    }

    /// <summary>A number whose own office the text names is that office's only: the sender's office is for a number that names none.</summary>
    [Theory]
    [InlineData("US Patent No. 1,234,567 is cited.")]
    [InlineData("U.S. Pat. No. 1,234,567 B2 is cited.")]
    public async Task ANumberThatNamesItsOffice_IsNeverReadAsTheSendersOffice(string body)
    {
        var ep = AddRight(EpOffice, reg: "1234567");

        (await Evaluate(Mail(body, from: "examiner@epo.org"))).Should().BeEmpty("no US right has the number");

        var us = AddRight(UsOffice, reg: "1234567");
        (await Evaluate(Mail(body, from: "examiner@epo.org"))).Should().ContainSingle().Which.Target!.Id.Should().Be(us.Id);

        // Must not fire: a number that names no office, in the same mail, still takes the sender's.
        (await Evaluate(Mail(body + " See Patent No. 1,234,567.", from: "examiner@epo.org")))
            .Select(m => m.Target!.Id).Should().BeEquivalentTo([us.Id, ep.Id]);
    }

    // ── Negatives ────────────────────────────────────────────────────────────────

    [Fact]
    public async Task OneNumberOnTwoRights_ThatDifferOnlyByDiscriminator_IsAmbiguous_NotAutoAssociated()
    {
        // An EP application and its Unitary Patent share office, type and number (design 5.3 v0.4.2).
        var application = AddRight(EpOffice, app: "EP250001007");
        var unitary = AddRight(EpOffice, app: "EP250001007");

        var matches = await Evaluate(Mail("Unitary effect registered for EP25000100.7"));

        matches.Select(m => m.Target!.Id).Should().BeEquivalentTo([application.Id, unitary.Id]);
        matches.Should().OnlyContain(m => m.Confidence == IpOfficeNumberRung.AmbiguousConfidence && m.Provenance.Contains(IpRightNumberMatcher.AmbiguousCode));
    }

    [Fact]
    public async Task AnEmailNamingNoOfficeNumber_FallsThroughWithNoRightQuery()
    {
        AddRight(UsOffice, app: "17123456");

        var matches = await Evaluate(Mail("Hello, the figures for 2026 were 123456 and 17/123,456 units."));

        matches.Should().BeEmpty();
        _queriedTables.Should().NotContain("sprk_ipright");
    }

    [Theory]
    [InlineData("US 01/12/2023 was the date")]        // a date
    [InlineData("US 2023")]                            // too short
    [InlineData("let us 17123456 go")]                 // "us" is a word, not an office
    [InlineData("ZZ 17123456")]                        // not an office row
    public async Task ATextThatIsNoOfficeNumber_NamesNoRight(string body)
    {
        AddRight(UsOffice, app: "17123456");

        (await Evaluate(Mail(body))).Should().BeEmpty();
        _queriedTables.Should().NotContain("sprk_ipright");
    }

    [Fact]
    public async Task TheKindTheWordsNameNarrowsTheColumn_APatentNoDoesNotMatchAnApplicationNumber()
    {
        AddRight(UsOffice, app: "17123456");

        (await Evaluate(Mail("US Patent No. 17/123,456"))).Should().BeEmpty();
    }

    [Fact]
    public async Task ASecureFlagThatComesBackAbsent_IsTreatedAsSecure_NothingIsProposed()
    {
        // A masked column reads as absent. The storage resolver refuses it (secure_flag_unreadable), so a proposal would lose the mail.
        var maskedRight = AddRight(UsOffice, app: "17123456");
        _dv.Setup(d => d.RetrieveAsync("sprk_ipright", maskedRight.Id, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new DataverseEntity("sprk_ipright", maskedRight.Id) { ["sprk_familyid"] = new EntityReference("sprk_ipfamily", FamilyId) });
        var maskedFamilyRight = AddRight(UsOffice, app: "18200001");
        var maskedFamily = Guid.NewGuid();
        _dv.Setup(d => d.RetrieveAsync("sprk_ipfamily", maskedFamily, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new DataverseEntity("sprk_ipfamily", maskedFamily));
        _dv.Setup(d => d.RetrieveAsync("sprk_ipright", maskedFamilyRight.Id, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new DataverseEntity("sprk_ipright", maskedFamilyRight.Id)
            {
                ["sprk_issecure"] = false,
                ["sprk_familyid"] = new EntityReference("sprk_ipfamily", maskedFamily),
            });

        (await Evaluate(Mail("US 17/123,456"))).Should().BeEmpty();
        (await Evaluate(Mail("US 18/200,001"))).Should().BeEmpty();
    }

    [Theory]
    [InlineData("The examiner cited US 12,345,678 B2 against the claims.")]          // a granted patent is a registration number
    [InlineData("See also US 12,345,678 B1")]
    [InlineData("Published as US 12345678 A1 last year.")]                            // a publication number is stored by no right
    [InlineData("Prior art JP 2023-123456 A was cited.")]
    public async Task ACitedThirdPartyDocument_DoesNotFileToARightWithTheSameDigits(string body)
    {
        AddRight(UsOffice, app: "12345678");
        AddRight(new Guid("00000000-0000-0000-0000-0000000000aa"), app: "2023123456");

        (await Evaluate(Mail(body))).Should().BeEmpty();
    }

    [Fact]
    public async Task AnApplicationNumberPrintedWithItsSlash_AndAWordAfterIt_IsStillMatched()
    {
        var us = AddRight(UsOffice, app: "17123456");

        // "A copy" is a word, not an A kind code; the slash is what marks a US application number.
        (await Evaluate(Mail("Please see US 17/123,456 A copy of the action is attached."))).Should().ContainSingle().Which.Target!.Id.Should().Be(us.Id);
    }

    [Fact]
    public async Task AnAmbiguousPair_IsAmbiguous_AtAHighTenantThreshold()
    {
        // Each candidate alone is 0.90, below a 0.95 threshold: the pair must still reach it (1.0) or it would read as two weak suggestions.
        AddRight(EpOffice, app: "EP250001007");
        AddRight(EpOffice, app: "EP250001007");
        var resolver = new IncomingAssociationResolver(
            new IAssociationRung[] { NewRung() },
            _dv.Object, _dv.Object, AssociationTestSupport.Mapper(threshold: 0.95),
            Sprk.Bff.Api.Tests.TestInfrastructure.CoreAncestorResolverFixtures.Inert(),
            new Sprk.Bff.Api.Tests.TestInfrastructure.RecordOwnershipResolverDouble(),
            _resolverLog);

        await resolver.ResolveAsync(CommunicationId, Mail("EP25000100.7"), new AssociationContext(), CancellationToken.None);

        var fields = WrittenFields();
        ((OptionSetValue)fields["sprk_associationstatus"]).Value.Should().Be(AssociationStatusCodes.Ambiguous);
        fields.Should().NotContainKey("sprk_regardingipright");
    }

    [Fact]
    public async Task WhenTheOfficeListCannotBeRead_NothingIsProposed_AndItIsNotReadAgainForEveryEmail()
    {
        // A BFF deployed ahead of the IP schema (no sprk_st3code column) must not fault, or query, on every inbound email.
        var reads = 0;
        _dv.Setup(d => d.RetrieveMultipleAsync(It.Is<QueryExpression>(q => q.EntityName == "sprk_countryregion_ref"), It.IsAny<CancellationToken>()))
            .Callback(() => reads++)
            .ThrowsAsync(new InvalidOperationException("sprk_st3code does not exist"));
        AddRight(UsOffice, app: "17123456");
        var rung = NewRung();

        (await rung.EvaluateAsync(Mail("US 17/123,456"), new AssociationContext(), CancellationToken.None)).Should().BeEmpty();
        (await rung.EvaluateAsync(Mail("US 17/123,456"), new AssociationContext(), CancellationToken.None)).Should().BeEmpty();

        reads.Should().Be(1);
        _queriedTables.Should().NotContain("sprk_ipright");
    }

    [Fact]
    public async Task AnInactiveRightIsNotMatched()
    {
        _rights.Add(new FakeRight(Guid.NewGuid(), UsOffice, App: "17123456", Active: false, Family: FamilyId));

        (await Evaluate(Mail("US 17/123,456"))).Should().BeEmpty();
    }

    [Fact]
    public async Task TwoNumbersNamingTwoDifferentRights_AreProposedAtOne_SoTheLadderReportsAmbiguous()
    {
        var a = AddRight(UsOffice, app: "17123456");
        var b = AddRight(UsOffice, app: "18200001");

        var matches = await Evaluate(Mail("Re US 17/123,456 and US 18/200,001"));

        matches.Select(m => m.Target!.Id).Should().BeEquivalentTo([a.Id, b.Id]);
        matches.Should().OnlyContain(m => m.Confidence == 1.0);
    }

    [Fact]
    public async Task ASecureFamilysRight_IsNotProposed_AndNeitherIsASetThatHoldsOne()
    {
        var secureFamily = Guid.NewGuid();
        _secureFamilies.Add(secureFamily);
        AddRight(UsOffice, app: "17123456", family: secureFamily);
        AddRight(UsOffice, app: "18200001", secure: true);
        AddRight(UsOffice, app: "19300001");

        (await Evaluate(Mail("US 17/123,456"))).Should().BeEmpty();   // its family is secure
        (await Evaluate(Mail("US 18/200,001"))).Should().BeEmpty();   // the right itself is secure
        (await Evaluate(Mail("US 19/300,001 and US 18/200,001"))).Should().BeEmpty(); // one secure candidate hides none and decides none
        (await Evaluate(Mail("US 19/300,001"))).Should().ContainSingle();
    }

    // ── What the rung leaves out is reported (intake-pipeline-r1 task 040) ───────

    private static async Task<int> ReportsAsync(IpOfficeNumberRung rung, NormalizedMessage message)
    {
        var reports = 0;
        await rung.EvaluateAsync(message, new AssociationContext { ReportFailedLookup = () => reports++ }, CancellationToken.None);
        return reports;
    }

    [Fact]
    public async Task ARightThatIsNotProposed_IsReported_AndOneThatIsProposedIsNot()
    {
        var secureFamily = Guid.NewGuid();
        _secureFamilies.Add(secureFamily);
        AddRight(UsOffice, app: "17123456", family: secureFamily);
        AddRight(UsOffice, app: "18200001", secure: true);
        AddRight(UsOffice, app: "19300001");

        (await ReportsAsync(NewRung(), Mail("US 17/123,456"))).Should().Be(1);
        (await ReportsAsync(NewRung(), Mail("US 18/200,001"))).Should().Be(1);
        (await ReportsAsync(NewRung(), Mail("US 19/300,001 and US 18/200,001"))).Should().Be(1);
        (await ReportsAsync(NewRung(), Mail("US 19/300,001"))).Should().Be(0);
        (await ReportsAsync(NewRung(), Mail("US 19/999,999"))).Should().Be(0, "no right has the number");
    }

    [Fact]
    public async Task OfficesThatCannotBeRead_AreReportedForEveryEmail_AlsoWhileTheFailureIsRemembered()
    {
        var reads = 0;
        _dv.Setup(d => d.RetrieveMultipleAsync(It.Is<QueryExpression>(q => q.EntityName == "sprk_countryregion_ref"), It.IsAny<CancellationToken>()))
            .Callback(() => reads++)
            .ThrowsAsync(new TimeoutException());
        var rung = NewRung();

        (await ReportsAsync(rung, Mail("US 17/123,456"))).Should().Be(1);
        (await ReportsAsync(rung, Mail("US 17/123,456"))).Should().Be(1);

        reads.Should().Be(1);
    }

    [Theory]
    [InlineData(10, 0)]
    [InlineData(11, 1)]
    public async Task MoreRightsWithOneNumberThanAreReturned_AreReported(int rights, int reports)
    {
        // As Dataverse answers: no more rows than were asked for.
        _dv.Setup(d => d.RetrieveMultipleAsync(It.Is<QueryExpression>(q => q.EntityName == "sprk_ipright"), It.IsAny<CancellationToken>()))
            .ReturnsAsync((QueryExpression q, CancellationToken _) => new EntityCollection(_rights.Take(q.TopCount!.Value)
                .Select(r => new DataverseEntity("sprk_ipright", r.Id)).ToList()));
        for (var i = 0; i < rights; i++)
            AddRight(UsOffice, app: "17123456");

        (await ReportsAsync(NewRung(), Mail("US 17/123,456"))).Should().Be(reports);
        (await Evaluate(Mail("US 17/123,456"))).Should().HaveCount(10);
    }

    [Theory]
    [InlineData(8, 0)]
    [InlineData(9, 1)]
    public async Task MoreNumbersThanAreLookedUp_AreReported(int numbers, int reports)
    {
        var named = Enumerable.Range(1, numbers).Select(i => $"US 17/123,45{i}").ToList();

        (await ReportsAsync(NewRung(), Mail(string.Join("; ", named.Append(named[0]))))).Should().Be(reports, "a number that stands twice is one");
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(1, 1)]
    public async Task ATextLongerThanIsScanned_IsReported(int over, int reports)
    {
        AddRight(UsOffice, app: "17123456");
        const string number = "US 17/123,456 ";
        var body = number + new string('x', IpOfficeNumberExtractor.MaxScanLength - number.Length + over);

        (await ReportsAsync(NewRung(), Mail(body, subject: null))).Should().Be(reports);
        (await Evaluate(Mail(body, subject: null))).Should().ContainSingle("what is within the limit is still scanned");
    }

    [Fact]
    public async Task AScanThatTimedOut_IsReported()
    {
        var labels = string.Concat(Enumerable.Repeat("pat ", IpOfficeNumberExtractor.MaxScanLength / 4));

        (await ReportsAsync(NewRung(), Mail(labels, subject: null, from: "noreply@uspto.gov"))).Should().Be(1);
    }

    // ── Through the real ladder and the resolver ─────────────────────────────────

    private IncomingAssociationResolver NewResolver() => new(
        new IAssociationRung[] { NewRung() },
        _dv.Object,
        _dv.Object,
        AssociationTestSupport.Mapper(),
        Sprk.Bff.Api.Tests.TestInfrastructure.CoreAncestorResolverFixtures.WithAncestors(("sprk_regardingipfamily", FamilyId)),
        new Sprk.Bff.Api.Tests.TestInfrastructure.RecordOwnershipResolverDouble(),
        _resolverLog);

    private Dictionary<string, object> WrittenFields()
    {
        var written = new List<Dictionary<string, object>>();
        _dv.Invocations
            .Where(i => i.Method.Name == nameof(IGenericEntityService.UpdateAsync) && (Guid)i.Arguments[1] == CommunicationId)
            .ToList()
            .ForEach(i => written.Add((Dictionary<string, object>)i.Arguments[2]));
        return written.Should().ContainSingle().Subject;
    }

    [Fact]
    public async Task AUniqueMatch_IsResolved_WithTheTypedLookupTheFiveResolverFieldsAndTheFamilyStamp()
    {
        var us = AddRight(UsOffice, app: "17123456");

        await NewResolver().ResolveAsync(CommunicationId, Mail("US 17/123,456"), new AssociationContext(), CancellationToken.None);

        var fields = WrittenFields();
        ((EntityReference)fields["sprk_regardingipright"]).Id.Should().Be(us.Id);
        ((OptionSetValue)fields["sprk_associationstatus"]).Value.Should().Be(AssociationStatusCodes.Resolved);
        fields["sprk_regardingrecordid"].Should().Be(us.Id.ToString("D"));
        fields["sprk_regardingrecordname"].Should().Be(InventionTitle);
        fields["sprk_regardingrecordnumber"].Should().Be("P2026-0001-US01");
        ((string)fields["sprk_regardingrecordurl"]).Should().Contain("etn=sprk_ipright");
        fields.Should().ContainKey("sprk_regardingrecordtype");
        ((EntityReference)fields["sprk_regardingipfamily"]).Id.Should().Be(FamilyId);
    }

    [Fact]
    public async Task AnAmbiguousMatch_IsAmbiguous_AndNeitherRightIsWritten()
    {
        AddRight(EpOffice, app: "EP250001007");
        AddRight(EpOffice, app: "EP250001007");

        await NewResolver().ResolveAsync(CommunicationId, Mail("EP25000100.7"), new AssociationContext(), CancellationToken.None);

        var fields = WrittenFields();
        ((OptionSetValue)fields["sprk_associationstatus"]).Value.Should().Be(AssociationStatusCodes.Ambiguous);
        fields.Should().NotContainKey("sprk_regardingipright");
        fields.Should().NotContainKey("sprk_regardingrecordid");
        ((string)fields["sprk_associationprovenance"]).Should().Contain(IpRightNumberMatcher.AmbiguousCode);
    }

    [Fact]
    public async Task NoLogCarriesTheRightsTitleOrTheNumber()
    {
        AddRight(UsOffice, app: "17123456");

        await NewResolver().ResolveAsync(CommunicationId, Mail("US 17/123,456"), new AssociationContext(), CancellationToken.None);

        _resolverLog.Entries.Should().NotBeEmpty();
        var all = _resolverLog.Entries.Concat(_matcherLog.Entries).Concat(_rungLog.Entries).ToList();
        all.Should().NotContain(e => e.Message.Contains(InventionTitle) || e.Message.Contains("123,456") || e.Message.Contains("17123456")
            || e.Message.Contains("P2026-0001-US01"));
    }

    [Fact]
    public async Task ThePairPopulationLogsNoRecordName_ForAnyTarget()
    {
        // DEF-21 (#4023): the debug line of PopulateResolverFieldsAsync used to carry the target's NAME (for a right, the invention's
        // title; ADR-015). A matter is the target here: the line is the same for every type.
        var matterId = Guid.NewGuid();
        _dv.Setup(d => d.RetrieveAsync("sprk_matter", matterId, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new DataverseEntity("sprk_matter", matterId) { ["sprk_mattername"] = InventionTitle });
        var resolver = new IncomingAssociationResolver(
            new IAssociationRung[] { new FakeMatterRung(matterId) },
            _dv.Object, _dv.Object, AssociationTestSupport.Mapper(),
            Sprk.Bff.Api.Tests.TestInfrastructure.CoreAncestorResolverFixtures.Inert(),
            new Sprk.Bff.Api.Tests.TestInfrastructure.RecordOwnershipResolverDouble(),
            _resolverLog);

        await resolver.ResolveAsync(CommunicationId, Mail("nothing numeric here"), new AssociationContext(), CancellationToken.None);

        WrittenFields()["sprk_regardingrecordname"].Should().Be(InventionTitle);
        _resolverLog.Entries.Should().Contain(e => e.Message.Contains("Populated resolver fields"));
        _resolverLog.Entries.Should().NotContain(e => e.Message.Contains(InventionTitle));
    }

    [Fact]
    public async Task AnEmailWithNoOfficeNumber_IsDecidedByTheOtherRungsUnchanged()
    {
        var matterId = Guid.NewGuid();
        var other = new FakeMatterRung(matterId);
        var resolver = new IncomingAssociationResolver(
            new IAssociationRung[] { NewRung(), other },
            _dv.Object, _dv.Object, AssociationTestSupport.Mapper(),
            Sprk.Bff.Api.Tests.TestInfrastructure.CoreAncestorResolverFixtures.Inert(),
            new Sprk.Bff.Api.Tests.TestInfrastructure.RecordOwnershipResolverDouble(),
            Mock.Of<ILogger<IncomingAssociationResolver>>());

        await resolver.ResolveAsync(CommunicationId, Mail("nothing numeric here"), new AssociationContext(), CancellationToken.None);

        var fields = WrittenFields();
        ((EntityReference)fields["sprk_regardingmatter"]).Id.Should().Be(matterId);
        fields.Should().NotContainKey("sprk_regardingipright");
    }

    private sealed class FakeMatterRung(Guid matterId) : IAssociationRung
    {
        public RungKind Kind => RungKind.ExplicitReference;
        public int Order => 0;

        public Task<IReadOnlyList<RungMatch>> EvaluateAsync(NormalizedMessage message, AssociationContext context, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<RungMatch>>(
            [
                new RungMatch
                {
                    RegardingFieldName = "sprk_regardingmatter",
                    Target = new EntityReference("sprk_matter", matterId),
                    Confidence = 0.9,
                    Provenance = "test",
                    Rung = RungKind.ExplicitReference,
                },
            ]);
    }
}
