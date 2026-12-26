using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse.Invariants;
using Spaarke.Dataverse.Ip;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 029b (DEF-24, #4043; design-4043 §12 decision 1): the family, identity and classification cores in
/// <c>Spaarke.Dataverse</c> as onboarding's registry runs them: pure over a fixed snapshot, never accepting an undecidable row, and
/// carrying a caller read's state so a missing record stays not-found and an unreadable one stays <c>ip_check_failed</c>. The BFF's
/// use of the same cores is covered by the unchanged <see cref="IpClassificationRulesTests"/>, <see cref="IpWritePathFoundationTests"/>
/// and the seam tests.
/// </summary>
public class IpRightCoreTests
{
    private const string Right = IpNumbering.RightTable;
    private const long Patent = 659490000;

    private static readonly Guid TheFamily = Guid.Parse("a0290000-0000-4000-8000-0000000000c1");
    private static readonly Guid UsOffice = Guid.Parse("a0290000-0000-4000-8000-0000000000c2");
    private static readonly Guid FilingTypeId = Guid.Parse("a0290000-0000-4000-8000-0000000000c3");
    private static readonly Guid ParentId = Guid.Parse("a0290000-0000-4000-8000-0000000000c4");
    private static readonly Guid ParentFilingTypeId = Guid.Parse("a0290000-0000-4000-8000-0000000000c5");
    private static readonly Guid StageId = Guid.Parse("a0290000-0000-4000-8000-0000000000c6");

    private static readonly InvariantWriteContext Migration = new(
        new InvariantPrincipal.Migration("ip-import", Guid.Parse("a0290000-0000-4000-8000-0000000000b1"),
            Guid.Parse("a0290000-0000-4000-8000-0000000000a1"), "v1"), "corr-029b");

    private static readonly IpOffice Us = new(UsOffice, "US", IpOffice.NationalKind, Pct: true, Epc: false, Madrid: false, Hague: false, Eu: false);

    private static IpFilingType FilingType(
        string code = "US-PAT-CON", IpParentRule parentRule = IpParentRule.Optional, string[]? allowedParents = null,
        string[]? requiredLinks = null, string[]? requiredFacts = null, long? route = null, long? kind = null) =>
        new(FilingTypeId, code, Patent, code.StartsWith("XX-", StringComparison.Ordinal) ? [] : ["US"], IpTreatyGroup.None, parentRule,
            allowedParents ?? [], ParentSameOffice: false, requiredLinks ?? [], requiredFacts ?? [], route, kind);

    private static ReferenceSnapshot.Builder Fact<T>(
        ReferenceSnapshot.Builder builder, ReferenceFactKind<Guid, IpCallerRead<T>> kind, Guid key, IpCallerRead<T>? value)
        where T : class =>
        builder.AddLoaded(kind, [key], value is null
            ? new Dictionary<Guid, IpCallerRead<T>>()
            : new Dictionary<Guid, IpCallerRead<T>> { [key] = value });

    private static InvariantRow RightRow(params (string Column, object? Value)[] values)
    {
        var entity = new Entity(Right);
        foreach (var (column, value) in values)
            entity[column] = value;
        return new InvariantRow(entity, InvariantOperation.Create);
    }

    // ── Decision 1: the read state travels with the fact ──────────────────────────────────────────────────────────────

    [Fact]
    public void AFactRead_IsPendingWhenNotLoaded_NotFoundWhenAbsent_AndCheckFailedWhenUnreadable()
    {
        var row = new IpIdentityRow(FilingTypeId: null, UsOffice, "16/123,456", null);

        IpIdentityRules.Plan(row, ReferenceSnapshot.Empty).Should().BeOfType<IpRuleStep.Pending>()
            .Which.Facts.Should().Equal(IpRuleFacts.Office.For(UsOffice));

        var absent = IpIdentityRules.Plan(row, Fact(new ReferenceSnapshot.Builder(), IpRuleFacts.Office, UsOffice, null).Build());
        absent.Should().BeOfType<IpRuleStep.Decided>().Which.Finding!.Kind.Should().Be(IpFindingKind.NotFound,
            "a record that does not exist is the uniform not-found, as before the move");

        var unreadable = IpIdentityRules.Plan(row,
            Fact(new ReferenceSnapshot.Builder(), IpRuleFacts.Office, UsOffice, IpCallerRead<IpOffice>.Unreadable).Build());
        unreadable.Should().BeEquivalentTo(new IpRuleStep.Decided(IpFinding.Undecided(IpRefusalCodes.CheckFailed,
            "the right's office could not be read, so its identity could not be decided")), "an unreadable office is never not-loaded or admitted");
    }

    // ── Identity (FR-10, DEF-27) ────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void IdentityPlan_ReadsTheFilingTypeThenTheOffice_AndDerivesTheOfficeCanonicalIdentity()
    {
        var row = new IpIdentityRow(FilingTypeId, UsOffice, "16/123,456", "PCT/US2020/012345");
        var all = Fact(Fact(new ReferenceSnapshot.Builder(), IpRuleFacts.FilingTypeDiscriminator, FilingTypeId,
                IpCallerRead<IpRecordText>.Of(new IpRecordText(" up "))),
            IpRuleFacts.Office, UsOffice, IpCallerRead<IpOffice>.Of(Us)).Build();
        var revealing = new Revealing(all);

        var asked = new List<ReferenceFactRequest>();
        IpRuleStep step;
        while ((step = IpIdentityRules.Plan(row, revealing)) is IpRuleStep.Pending pending)
        {
            asked.AddRange(pending.Facts);
            revealing.Reveal(pending.Facts);
        }

        asked.Should().Equal(IpRuleFacts.FilingTypeDiscriminator.For(FilingTypeId), IpRuleFacts.Office.For(UsOffice));
        asked.Should().BeEquivalentTo(IpIdentityRules.FactsFor(row), "a fixed-snapshot host asks for every fact up front");
        step.Should().BeOfType<IpRuleStep.Derived>().Which.Values.Should().Be(new IpIdentityValues(
            IpNumberNormalizer.Normalise("16/123,456"), IpNumberNormalizer.Normalise("PCT/US2020/012345"),
            IpNumberNormalizer.IdentityNumber("US", "16/123,456"), "UP"));
    }

    [Fact]
    public void IdentityDerivation_ProposesUnsuppliedColumns_RefusesADifferentSuppliedOne_AndNeverAcceptsUndecided()
    {
        var refs = Fact(new ReferenceSnapshot.Builder(), IpRuleFacts.Office, UsOffice, IpCallerRead<IpOffice>.Of(Us)).Build();
        var expected = IpIdentityRules.Derive("US", "16/123,456", null, null);
        var office = (IpNumbering.OfficeColumn, (object?)new EntityReference(IpNumbering.OfficeTable, UsOffice));
        var number = (IpIdentityRules.ApplicationNumberColumn, (object?)"16/123,456");

        var proposed = IpIdentityDerivation.Instance.Derive(RightRow(office, number), Migration, refs);
        proposed.Proposed.Should().Contain(IpIdentityRules.IdentityNumberColumn, expected.IdentityNumber)
            .And.Contain(IpIdentityRules.DiscriminatorColumn, IpIdentityRules.BaseDiscriminator);

        var same = IpIdentityDerivation.Instance.Derive(
            RightRow(office, number, (IpIdentityRules.IdentityNumberColumn, expected.IdentityNumber)), Migration, refs);
        same.Proposed.Should().NotContainKey(IpIdentityRules.IdentityNumberColumn, "a supplied value that matches is kept, not proposed");

        var other = IpIdentityDerivation.Instance.Derive(
            RightRow(office, number, (IpIdentityRules.IdentityNumberColumn, "SOMETHING-ELSE")), Migration, refs);
        other.Code.Should().Be(IpRefusalCodes.IdentityInvalid);

        IpIdentityDerivation.Instance.Derive(RightRow(office, number), Migration, ReferenceSnapshot.Empty)
            .Code.Should().Be(IpRefusalCodes.IdentityUndecided, "a fact that was not loaded never derives an identity");
        IpIdentityDerivation.Instance.FactsNeeded(RightRow(office, number), Migration).Should().Equal(IpRuleFacts.Office.For(UsOffice));
    }

    // ── Family (FR-09) ──────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void FamilyCheck_RefusesARightWithNoFamily_AndAdmitsOneWithAFamilyOrAnotherTable()
    {
        var refused = IpFamilyRequiredCheck.Instance.Check(RightRow(), Migration, ReferenceSnapshot.Empty);
        refused.Code.Should().Be(IpRefusalCodes.FamilyMissing);
        refused.Column.Should().Be(IpFamilyRules.FamilyColumn);

        IpFamilyRequiredCheck.Instance.Check(
                RightRow((IpFamilyRules.FamilyColumn, new EntityReference(IpNumbering.FamilyTable, TheFamily))), Migration, ReferenceSnapshot.Empty)
            .IsAccepted.Should().BeTrue();
        IpFamilyRequiredCheck.Instance.Check(
                new InvariantRow(new Entity(IpNumbering.FamilyTable), InvariantOperation.Create), Migration, ReferenceSnapshot.Empty)
            .IsAccepted.Should().BeTrue();
    }

    // ── Classification (FR-08) ──────────────────────────────────────────────────────────────────────────────────────────

    private static InvariantRow ClassifiedRow(bool withParent = true) => withParent
        ? RightRow(
            (IpNumbering.FilingTypeColumn, new EntityReference(IpNumbering.FilingTypeTable, FilingTypeId)),
            (IpNumbering.OfficeColumn, new EntityReference(IpNumbering.OfficeTable, UsOffice)),
            (IpNumbering.IpTypeColumn, new OptionSetValue((int)Patent)),
            (IpClassification.ParentColumn, new EntityReference(Right, ParentId)),
            (IpClassification.StageColumn, new EntityReference("sprk_ipstage_ref", StageId)),
            ("sprk_entitysize", "small"))
        : RightRow(
            (IpNumbering.FilingTypeColumn, new EntityReference(IpNumbering.FilingTypeTable, FilingTypeId)),
            (IpNumbering.OfficeColumn, new EntityReference(IpNumbering.OfficeTable, UsOffice)),
            (IpNumbering.IpTypeColumn, new OptionSetValue((int)Patent)));

    private static ReferenceSnapshot.Builder Classified(IpFilingType filingType, IpCallerRead<IpParentFacts>? parent = null) =>
        Fact(Fact(Fact(Fact(Fact(new ReferenceSnapshot.Builder(),
                            IpRuleFacts.FilingType, FilingTypeId, IpCallerRead<IpFilingType>.Of(filingType)),
                        IpRuleFacts.Office, UsOffice, IpCallerRead<IpOffice>.Of(Us)),
                    IpRuleFacts.FilingTypeSiblings, FilingTypeId, IpCallerRead<IReadOnlyList<IpFilingType>>.Of([])),
                IpRuleFacts.ParentRight, ParentId,
                parent ?? IpCallerRead<IpParentFacts>.Of(new IpParentFacts(ParentFilingTypeId, UsOffice, IpCallerRead<string>.Of("US-PAT-UTIL")))),
            IpRuleFacts.Stage, StageId, IpCallerRead<IpStageLifecycle>.Of(new IpStageLifecycle(IsPlanned: false)));

    [Fact]
    public void ClassificationCheck_AsksUpFrontForEveryFactThePlanReads()
    {
        // A generic filing type with a parent rule and a required fact: the plan reads every fact kind.
        var generic = FilingType("XX-PAT-CON", allowedParents: ["US-PAT-UTIL"], requiredFacts: ["entitySize"], route: 1, kind: 2);
        var revealing = new Revealing(Classified(generic).Build());
        var row = ClassifiedRow();
        var asked = IpClassificationCheck.Instance.FactsNeeded(row, Migration).ToHashSet();

        var read = new List<ReferenceFactRequest>();
        var input = new IpClassificationRow(FilingTypeId, UsOffice, Patent, ParentId, StageId, ["entitySize"], null,
            IpClassificationScope.LinksFromFacts);
        IpRuleStep step;
        while ((step = IpClassification.Plan(input, revealing)) is IpRuleStep.Pending pending)
        {
            read.AddRange(pending.Facts);
            revealing.Reveal(pending.Facts);
        }

        read.Should().Equal(IpRuleFacts.FilingType.For(FilingTypeId), IpRuleFacts.Office.For(UsOffice),
            IpRuleFacts.FilingTypeSiblings.For(FilingTypeId), IpRuleFacts.ParentRight.For(ParentId), IpRuleFacts.Stage.For(StageId));
        read.Should().OnlyContain(r => asked.Contains(r), "a fixed-snapshot host asks for every fact up front");
        step.Should().Be(IpRuleStep.Admit);
        IpClassificationCheck.Instance.Check(row, Migration, Classified(generic).Build()).IsAccepted.Should().BeTrue();
    }

    [Fact]
    public void ClassificationCheck_KeepsTodaysCodesForAMissingOrUnreadableRecord_AndNeverAcceptsNotLoaded()
    {
        var parentTaking = FilingType(allowedParents: ["US-PAT-UTIL"]);

        var unreadableParent = IpClassificationCheck.Instance.Check(ClassifiedRow(), Migration,
            Classified(parentTaking, IpCallerRead<IpParentFacts>.Unreadable).Build());
        unreadableParent.Code.Should().Be(IpRefusalCodes.CheckFailed);
        unreadableParent.Reason.Should().Be("the right's parent could not be read, so its classification could not be decided");

        var unreadableCode = IpClassificationCheck.Instance.Check(ClassifiedRow(), Migration, Classified(parentTaking,
            IpCallerRead<IpParentFacts>.Of(new IpParentFacts(ParentFilingTypeId, UsOffice, IpCallerRead<string>.Unreadable))).Build());
        unreadableCode.Reason.Should().Be("the parent's filing type could not be read, so its classification could not be decided");

        var missingOffice = Fact(new ReferenceSnapshot.Builder(), IpRuleFacts.FilingType, FilingTypeId, IpCallerRead<IpFilingType>.Of(parentTaking));
        IpClassificationCheck.Instance.Check(ClassifiedRow(withParent: false), Migration,
                Fact(missingOffice, IpRuleFacts.Office, UsOffice, null).Build())
            .Code.Should().Be(IpRefusalCodes.RecordNotFound);

        IpClassificationCheck.Instance.Check(ClassifiedRow(), Migration, ReferenceSnapshot.Empty)
            .Code.Should().Be(IpRefusalCodes.ClassificationUndecided);
    }

    [Fact]
    public void ClassificationCheck_FindsRequiredLinksAmongExistingPlusStagedLinks_AndNeverAcceptsUndecided()
    {
        // Task 029c closes 029b's limit: the registry classification checks required links over the right's stored links plus
        // the links its batch stages (facts the host supplies; the core never reads staged rows).
        var needsLink = FilingType(requiredLinks: ["PRIORITY"]);
        var rightId = Guid.Parse("a0290000-0000-4000-8000-0000000000c7");
        var row = new InvariantRow(new Entity(Right, rightId)
        {
            [IpNumbering.FilingTypeColumn] = new EntityReference(IpNumbering.FilingTypeTable, FilingTypeId),
            [IpNumbering.OfficeColumn] = new EntityReference(IpNumbering.OfficeTable, UsOffice),
            [IpNumbering.IpTypeColumn] = new OptionSetValue((int)Patent),
        }, InvariantOperation.Create);

        IpClassificationCheck.Instance.FactsNeeded(row, Migration).Should()
            .Contain(IpRuleFacts.ExistingLinkTypes.For(rightId)).And.Contain(IpRuleFacts.StagedLinkTypes.For(rightId));

        ReferenceSnapshot Links(IpCallerRead<IpLinkCodes>? existing, IpLinkCodes? staged) =>
            Fact(Classified(needsLink), IpRuleFacts.ExistingLinkTypes, rightId, existing)
                .AddLoaded(IpRuleFacts.StagedLinkTypes, [rightId], staged is null
                    ? new Dictionary<Guid, IpLinkCodes>()
                    : new Dictionary<Guid, IpLinkCodes> { [rightId] = staged })
                .Build();

        IpClassificationCheck.Instance.Check(row, Migration, Links(IpCallerRead<IpLinkCodes>.Of(new IpLinkCodes([])), new IpLinkCodes(["PRIORITY"])))
            .IsAccepted.Should().BeTrue("a link staged in the batch counts");
        IpClassificationCheck.Instance.Check(row, Migration, Links(IpCallerRead<IpLinkCodes>.Of(new IpLinkCodes(["PRIORITY"])), null))
            .IsAccepted.Should().BeTrue("a stored link counts");
        IpClassificationCheck.Instance.Check(row, Migration, Links(null, null))
            .Code.Should().Be(IpRefusalCodes.RequiredLinkMissing);

        var unreadable = IpClassificationCheck.Instance.Check(row, Migration, Links(IpCallerRead<IpLinkCodes>.Unreadable, null));
        unreadable.Code.Should().Be(IpRefusalCodes.CheckFailed);
        unreadable.Reason.Should().Be("the right's links could not be read, so its classification could not be decided");

        IpClassificationCheck.Instance.Check(row, Migration, Classified(needsLink).Build())
            .Code.Should().Be(IpRefusalCodes.ClassificationUndecided, "links that were not loaded never pass");

        // The BFF passes the links it holds; a create holds none, as before.
        var bff = IpClassification.Plan(new IpClassificationRow(FilingTypeId, UsOffice, Patent, null, null, [], null), Classified(needsLink).Build());
        bff.Should().BeOfType<IpRuleStep.Decided>().Which.Finding!.Code.Should().Be(IpRefusalCodes.RequiredLinkMissing);
    }

    private sealed class Revealing(IReferenceSnapshot all) : IReferenceSnapshot
    {
        private readonly HashSet<ReferenceFactRequest> _revealed = [];

        public void Reveal(IEnumerable<ReferenceFactRequest> facts) => _revealed.UnionWith(facts);

        public FactLookup<TValue> Lookup<TKey, TValue>(ReferenceFactKind<TKey, TValue> kind, TKey key)
            where TKey : notnull =>
            _revealed.Contains(kind.For(key)) ? all.Lookup(kind, key) : FactLookup<TValue>.NotLoaded;
    }
}
