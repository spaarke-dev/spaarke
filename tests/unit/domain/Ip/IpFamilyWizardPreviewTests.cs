using System.Text.Json;
using FluentAssertions;
using Spaarke.Dataverse.Ip;
using Spaarke.Dataverse.Ip.Registration;
using Sprk.Bff.Api.Services.Ip;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 036 (FR-19, design §8 v0.4.2): the family-wizard preview's pure core (<see cref="IpFamilyWizardService.Compose"/>,
/// <see cref="IpWizardActionMap.Choose"/>, <see cref="IpFamilyWizardService.ShapeProblem"/>) on the REAL seeded filing types and offices
/// (<c>scripts/seed-data/reference/</c>) and the PCT fixture (<c>tests/fixtures/ip-module/pct-national-phase-20.json</c>), so the filing
/// type each member gets is what the production rules decide. No I/O beyond reading those files; no mocks.
/// </summary>
/// <remarks>
/// Scope (one justification line, per the task's test-scope criterion): the stated contract (filing types and parents, links and party
/// rows, run key, duplicate check, cannot create / cannot evaluate yet, the generic-shadow choice) and its negatives, plus the retry match
/// (already created: FR-19's "a retry of a partly failed commit creates only the missing members" depends on the preview telling them apart).
/// </remarks>
public class IpFamilyWizardPreviewTests
{
    private const long Patent = 659490000;
    private const long Closed = 659490003;
    private const string Run = "5b1e0a36-0000-4000-8000-000000000036";

    private static readonly Guid Family = Guid.Parse("a0360000-0000-4000-8000-000000000001");
    private static readonly Guid Pct = Guid.Parse("a0360000-0000-4000-8000-000000000002");
    private static readonly Guid Provisional = Guid.Parse("a0360000-0000-4000-8000-000000000003");
    private static readonly Guid PriorityLink = Guid.Parse("a0360000-0000-4000-8000-000000000004");
    private static readonly Guid FamilyInventorRow = Guid.Parse("a0360000-0000-4000-8000-000000000005");
    private static readonly Guid FamilyOwnerRow = Guid.Parse("a0360000-0000-4000-8000-000000000006");
    private static readonly Guid Inventor = Guid.Parse("a0360000-0000-4000-8000-000000000007");
    private static readonly Guid Organisation = Guid.Parse("a0360000-0000-4000-8000-000000000008");

    private static readonly Lazy<Reference> Seed = new(Reference.Load);

    // =====================================================================================
    // Filing types and parents (criteria 1, filing-type choice x2)
    // =====================================================================================

    [Fact]
    public void PctNationalPhase_AtUsEpCnJp_PreviewsUsPatNs_EpPatEpct_XxPatNp_XxPatNp_WithThePctAsParent()
    {
        var members = Compose(PctBasis(), "pct-national-phase", Members("US", "EP", "CN", "JP"));

        members.Select(m => m.FilingTypeCode).Should().Equal("US-PAT-NS", "EP-PAT-EPCT", "XX-PAT-NP", "XX-PAT-NP");
        members.Should().OnlyContain(m => m.ParentRightId == Pct && m.Status == IpWizardMemberStatus.Ready && m.ErrorCode == null);
        members.Select(m => m.Purpose).Should().Equal(new[] { "pct-national-entry", "pct-regional-entry", "pct-national-entry", "pct-national-entry" },
            "EP is the PCT's regional phase (route Regional phase of a PCT), the others its national phase");
    }

    [Fact]
    public void TheTwentyOfficeFixture_PreviewsEveryExpectedFilingType()
    {
        var fixture = Fixture();
        var expected = fixture.RootElement.GetProperty("expectedMembers").EnumerateArray()
            .Select(m => (Office: m.GetProperty("office").GetString()!, FilingType: m.GetProperty("filingType").GetString()!))
            .ToList();

        var members = Compose(PctBasis(), "pct-national-phase", Members(expected.Select(e => e.Office).ToArray()));

        members.Select(m => (m.Office, m.FilingTypeCode!)).Should().Equal(expected);
        members.Should().OnlyContain(m => m.Status == IpWizardMemberStatus.Ready && m.ParentRightId == Pct);
    }

    [Fact]
    public void AUsNationalStage_IsUsPatNs_NeverTheGenericXxPatNp_WhichTheClassificationRefusesAsShadowedAtUs()
    {
        var reference = Seed.Value;
        var us = reference.Office("US");
        var generic = reference.FilingType("XX-PAT-NP");

        var choice = IpWizardActionMap.Choose(IpWizardActionMap.Actions["pct-national-phase"], reference.FilingType("WO-PAT-PCT"),
            reference.Office("WO").Id, Patent, us, reference.Live);

        choice.FilingType!.Code.Should().Be("US-PAT-NS");
        generic.IsValidAt(us).Should().BeTrue("US is a PCT national office, so only the shadow rule keeps the generic code out");
        IpClassification.GenericShadowed(generic, us, reference.Live)!.Code.Should().Be(IpRefusalCodes.FilingTypeGenericShadowed,
            "task 022 refuses XX-PAT-NP at US (R4c-1), so the preview must not propose it");
    }

    [Fact]
    public void WhenAGenericAndAnOfficeSpecificFilingTypeAreBothValid_TheOfficeSpecificOneIsProposed()
    {
        var reference = Seed.Value;
        // The US national stage with another filing kind: the generic XX-PAT-NP is then not shadowed at US, so both are valid there.
        var live = reference.Live.Select(f => f.Code == "US-PAT-NS" ? f with { FilingKind = 659490009 } : f).ToList();

        var choice = IpWizardActionMap.Choose(IpWizardActionMap.Actions["pct-national-phase"], reference.FilingType("WO-PAT-PCT"),
            reference.Office("WO").Id, Patent, reference.Office("US"), live);

        IpClassification.GenericShadowed(reference.FilingType("XX-PAT-NP"), reference.Office("US"), live).Should().BeNull();
        choice.FilingType!.Code.Should().Be("US-PAT-NS");
    }

    [Fact]
    public void AnOfficeWhereTheActionsFilingTypeIsNotValid_IsCannotCreate_AndAnUnknownOfficeToo()
    {
        var members = Compose(PctBasis(), "pct-national-phase", Members("WO", "ZZ", "CN"));

        members[0].Should().Match<IpFamilyWizardMemberPreview>(m => m.Status == IpWizardMemberStatus.CannotCreate
            && m.ErrorCode == IpRefusalCodes.FilingTypeInvalidAtOffice && m.FilingTypeCode == null && m.RunKey == null);
        members[1].Should().Match<IpFamilyWizardMemberPreview>(m => m.Status == IpWizardMemberStatus.CannotCreate
            && m.ErrorCode == IpRefusalCodes.RecordNotFound && m.OfficeId == null);
        members[2].Status.Should().Be(IpWizardMemberStatus.Ready, "one invalid office does not stop the others");
    }

    // =====================================================================================
    // Links, parties, run key (criteria 2, 4)
    // =====================================================================================

    [Fact]
    public void EachMember_ListsItsLinks_InheritedInventorAndOwnershipRows_AndItsRunKey()
    {
        var basis = PctBasis(links:
        [
            new IpFamilyWizardService.BasisLink(PriorityLink, Provisional, Seed.Value.LinkType("PRIORITY").Id, null, null, null, Claimed: true),
            new IpFamilyWizardService.BasisLink(Guid.NewGuid(), null, Seed.Value.LinkType("PRIORITY").Id, null, "GB2400001.1", "2023-12-20", Claimed: false),
            new IpFamilyWizardService.BasisLink(Guid.NewGuid(), Provisional, Seed.Value.LinkType("RELATED_SUBJECT_MATTER").Id, null, null, null, Claimed: true),
        ]);

        var us = Compose(basis, "pct-national-phase", Members("US")).Single();

        us.Links.Should().ContainSingle("only the basis's CLAIMED priority claims are carried").Which.Should().Be(
            new IpWizardLinkPreview(Seed.Value.LinkType("PRIORITY").Id, "PRIORITY", Provisional, null, null, null, true, PriorityLink));
        us.Inventors.Should().Equal(new IpWizardInventorPreview(FamilyInventorRow, Inventor, 1, null));
        us.Owners.Should().Equal(new IpWizardOwnerPreview(FamilyOwnerRow, Organisation, null, 659490000, 100m, "2025-01-15", null));
        us.MemberKey.Should().Be($"{Pct:N}|pct-national-entry|US");
        us.RunKey.Should().Be($"{Run}|{Pct:N}|pct-national-entry|US", "run id + parent + purpose + office");
    }

    [Fact]
    public void AParisFiling_HasNoParent_AndClaimsTheBasissPriority()
    {
        var basis = Basis("US-PAT-PROV", "US", Provisional);

        var member = Compose(basis, "paris-filing", [new IpFamilyWizardMemberRequest("CN")]).Single();

        member.FilingTypeCode.Should().Be("XX-PAT-APP");
        member.ParentRightId.Should().BeNull();
        member.Links.Should().ContainSingle().Which.Should().Match<IpWizardLinkPreview>(l => l.LinkTypeCode == "PRIORITY" && l.ToRightId == Provisional
            && l.Claimed && l.SourceLinkId == null);
        member.MemberKey.Should().Be("-|paris-filing|CN");
    }

    // =====================================================================================
    // Cannot evaluate yet (criterion 5)
    // =====================================================================================

    [Fact]
    public void AMemberMissingARequiredFact_IsCannotEvaluateYet_AndCanBeCreatedPlanned_AndWithTheFactItIsReady()
    {
        var basis = Basis("US-PAT-PROV", "US", Provisional);

        var missing = Compose(basis, "paris-filing", [new IpFamilyWizardMemberRequest("US")]).Single();
        var given = Compose(basis, "paris-filing", [new IpFamilyWizardMemberRequest("US", new Dictionary<string, string?> { ["entitySize"] = "large" })]).Single();

        missing.FilingTypeCode.Should().Be("US-PAT-UTIL", "US-PAT-UTIL requires entitySize (seed)");
        missing.Should().Match<IpFamilyWizardMemberPreview>(m => m.Status == IpWizardMemberStatus.CannotEvaluateYet
            && m.ErrorCode == IpRefusalCodes.RequiredFactMissing && m.CanCreatePlanned && m.RunKey != null);
        given.Should().Match<IpFamilyWizardMemberPreview>(m => m.Status == IpWizardMemberStatus.Ready && !m.CanCreatePlanned && m.ErrorCode == null);
    }

    // =====================================================================================
    // Duplicate check (criterion 3)
    // =====================================================================================

    [Fact]
    public void ASecondUsNationalStageInTheRun_IsCannotCreate_WithMemberDuplicateOpen()
    {
        var members = Compose(PctBasis(), "pct-national-phase", Members("US", "US"));

        members[0].Status.Should().Be(IpWizardMemberStatus.Ready);
        members[1].Should().Match<IpFamilyWizardMemberPreview>(m => m.Status == IpWizardMemberStatus.CannotCreate
            && m.ErrorCode == IpRefusalCodes.MemberDuplicateOpen && m.Duplicate!.Refused && m.Duplicate.RunMemberIndex == 0);
    }

    [Fact]
    public void AnOpenUsNationalStageFromThePct_MakesTheUsMemberCannotCreate_AndAClosedOneRaisesNothing()
    {
        var reference = Seed.Value;
        var open = Guid.NewGuid();
        var openRight = new IpFamilyWizardService.ExistingRight(open, Pct, reference.Office("US").Id, reference.FilingType("US-PAT-NS").Id, 659490001, null, null);
        var closedRight = openRight with { Id = Guid.NewGuid(), Lifecycle = Closed };

        var withOpen = Compose(PctBasis(rights: [openRight]), "pct-national-phase", Members("US")).Single();
        var withClosed = Compose(PctBasis(rights: [closedRight]), "pct-national-phase", Members("US")).Single();

        withOpen.Should().Match<IpFamilyWizardMemberPreview>(m => m.Status == IpWizardMemberStatus.CannotCreate
            && m.ErrorCode == IpRefusalCodes.MemberDuplicateOpen && m.Duplicate!.ExistingRightId == open);
        withClosed.Should().Match<IpFamilyWizardMemberPreview>(m => m.Status == IpWizardMemberStatus.Ready && m.Duplicate == null
            && !m.ConfirmationRequired);
    }

    /// <summary>DEF-40 (c): a lifecycle the caller may not read is null in their read. It counts as open (only a readable Closed is not a duplicate), so
    /// the member is refused on a one-per-office route and needs a confirmation on the others, whatever is stored.</summary>
    [Fact]
    public void ARightWhoseLifecycleCannotBeRead_CountsAsOpen_InTheDuplicateCheck()
    {
        var reference = Seed.Value;
        var national = new IpFamilyWizardService.ExistingRight(Guid.NewGuid(), Pct, reference.Office("US").Id, reference.FilingType("US-PAT-NS").Id, null, null, null);
        var divisional = new IpFamilyWizardService.ExistingRight(
            Guid.NewGuid(), Provisional, reference.Office("CN").Id, reference.FilingType("XX-PAT-DIV").Id, null, null, null);

        Compose(PctBasis(rights: [national]), "pct-national-phase", Members("US")).Single()
            .Should().Match<IpFamilyWizardMemberPreview>(m => m.Status == IpWizardMemberStatus.CannotCreate
                && m.ErrorCode == IpRefusalCodes.MemberDuplicateOpen && m.Duplicate!.ExistingRightId == national.Id);
        Compose(Basis("XX-PAT-NP", "CN", Provisional, rights: [divisional]), "divisional", Members("CN")).Single()
            .Should().Match<IpFamilyWizardMemberPreview>(m => m.Status == IpWizardMemberStatus.NeedsConfirmation && m.ConfirmationRequired
                && m.Duplicate!.ExistingRightId == divisional.Id);
    }

    [Fact]
    public void ASecondDivisionalFromOneParentAtOneOffice_IsCreatable_WithAPossibleDuplicateWarning_ThatNeedsConfirmation()
    {
        var basis = Basis("XX-PAT-NP", "CN", Provisional);

        var unconfirmed = Compose(basis, "divisional", Members("CN", "CN"));
        var confirmed = Compose(basis, "divisional", [new IpFamilyWizardMemberRequest("CN"), new IpFamilyWizardMemberRequest("CN", ConfirmPossibleDuplicate: true)]);

        unconfirmed[0].Should().Match<IpFamilyWizardMemberPreview>(m => m.Status == IpWizardMemberStatus.Ready && m.FilingTypeCode == "XX-PAT-DIV");
        unconfirmed[1].Should().Match<IpFamilyWizardMemberPreview>(m => m.Status == IpWizardMemberStatus.NeedsConfirmation
            && m.ErrorCode == null && m.ConfirmationRequired && !m.Confirmed && m.Duplicate!.Code == IpRefusalCodes.MemberPossibleDuplicate
            && !m.Duplicate.Refused && m.Ordinal == 2 && m.MemberKey == $"{Provisional:N}|divisional|CN|2");
        confirmed[1].Should().Match<IpFamilyWizardMemberPreview>(m => m.Status == IpWizardMemberStatus.Ready && m.ConfirmationRequired && m.Confirmed);
        Compose(basis, "divisional", [new IpFamilyWizardMemberRequest("CN", ConfirmPossibleDuplicate: true)]).Single()
            .Should().Match<IpFamilyWizardMemberPreview>(m => !m.ConfirmationRequired && !m.Confirmed, "there is nothing to confirm, so nothing is confirmed");
        unconfirmed[0].RunKey.Should().NotBe(unconfirmed[1].RunKey, "the ordinal keeps the two run keys apart");
    }

    [Fact]
    public void ARetryOfTheRun_ShowsAMemberTheRunAlreadyCreated_AsAlreadyCreated_AndNotAsADuplicate()
    {
        var reference = Seed.Value;
        var created = Guid.NewGuid();
        var right = new IpFamilyWizardService.ExistingRight(created, Pct, reference.Office("US").Id, reference.FilingType("US-PAT-NS").Id,
            659490000, Run, $"{Pct:N}|pct-national-entry|US");

        var members = Compose(PctBasis(rights: [right]), "pct-national-phase", Members("US", "CN"));

        members[0].Should().Match<IpFamilyWizardMemberPreview>(m => m.Status == IpWizardMemberStatus.AlreadyCreated && m.ExistingRightId == created
            && m.Duplicate == null);
        members[1].Status.Should().Be(IpWizardMemberStatus.Ready);
    }

    // =====================================================================================
    // Request shape (criterion: unknown action is 400)
    // =====================================================================================

    [Theory]
    [InlineData("madrid-designation", null, "action must be one of")]
    [InlineData("pct-national-phase", "not-a-guid", "runId must be")]
    public void AMalformedRequest_HasAShapeProblem(string action, string? runId, string expected)
    {
        IpFamilyWizardService.ShapeProblem(new IpFamilyWizardRequest(Pct, action, Members("US"), runId)).Should().Contain(expected);
    }

    [Fact]
    public void AMemberWithTwoApprovers_AnUnknownFact_OrAFactNamedTwice_HasAShapeProblem_AndAGoodRequestHasNone()
    {
        IpFamilyWizardService.ShapeProblem(new IpFamilyWizardRequest(Pct, "divisional",
            [new IpFamilyWizardMemberRequest("US", ApprovedByUserId: Guid.NewGuid(), ApprovedByContactId: Guid.NewGuid())])).Should().Contain("two approvers");
        IpFamilyWizardService.ShapeProblem(new IpFamilyWizardRequest(Pct, "divisional",
            [new IpFamilyWizardMemberRequest("US", new Dictionary<string, string?> { ["title"] = "x" })])).Should().Contain("unknown fact");
        IpFamilyWizardService.ShapeProblem(new IpFamilyWizardRequest(Pct, "divisional",
            [new IpFamilyWizardMemberRequest("US", new Dictionary<string, string?> { ["entitySize"] = "large", ["EntitySize"] = "small" })]))
            .Should().Contain("one fact twice", "two names equal ignoring case would otherwise reach Compose's case-insensitive map and throw");
        IpFamilyWizardService.ShapeProblem(new IpFamilyWizardRequest(Pct, " PCT-National-Phase ", Members("US"), Run)).Should().BeNull();
    }

    // =====================================================================================
    // Helpers
    // =====================================================================================

    private static IpFamilyWizardMemberRequest[] Members(params string[] offices) =>
        offices.Select(o => new IpFamilyWizardMemberRequest(o)).ToArray();

    private sealed record Scenario(
        IpFamilyWizardService.WizardBasis Basis, IReadOnlyList<IpFamilyWizardService.ExistingRight> Rights,
        IReadOnlyList<IpFamilyWizardService.BasisLink> Links);

    private static Scenario PctBasis(
        IReadOnlyList<IpFamilyWizardService.ExistingRight>? rights = null, IReadOnlyList<IpFamilyWizardService.BasisLink>? links = null) =>
        Basis("WO-PAT-PCT", "WO", Pct, rights, links);

    private static Scenario Basis(
        string filingType, string office, Guid id, IReadOnlyList<IpFamilyWizardService.ExistingRight>? rights = null,
        IReadOnlyList<IpFamilyWizardService.BasisLink>? links = null) =>
        new(new IpFamilyWizardService.WizardBasis(id, Family, Seed.Value.FilingType(filingType), Seed.Value.Office(office).Id, Patent),
            rights ?? [], links ?? []);

    private static IReadOnlyList<IpFamilyWizardMemberPreview> Compose(Scenario scenario, string action, IReadOnlyList<IpFamilyWizardMemberRequest> members)
    {
        IpWizardActionMap.TryGet(action, out var wizardAction).Should().BeTrue();
        return IpFamilyWizardService.Compose(new IpFamilyWizardService.WizardInputs(
            wizardAction!, scenario.Basis, Run, new IpFamilyWizardRequest(scenario.Basis.Id, action, members, Run), Seed.Value.Live,
            Seed.Value.Offices, scenario.Rights, scenario.Links, Seed.Value.LinkTypes,
            [new IpFamilyWizardService.FamilyInventor(FamilyInventorRow, Inventor, 1, null)],
            [new IpFamilyWizardService.FamilyOwner(FamilyOwnerRow, Organisation, null, 659490000, 100m, "2025-01-15", null)]));
    }

    private static JsonDocument Fixture() =>
        JsonDocument.Parse(File.ReadAllText(Path.Combine(Root(), "tests", "fixtures", "ip-module", "pct-national-phase-20.json")));

    private static string Root()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (Directory.Exists(Path.Combine(dir.FullName, "scripts", "seed-data", "reference")))
                return dir.FullName;
        }

        throw new DirectoryNotFoundException("scripts/seed-data/reference not found above " + AppContext.BaseDirectory);
    }

    /// <summary>The seeded reference data, parsed by the BFF's own reader (<see cref="IpFilingTypeReader"/>).</summary>
    private sealed record Reference(
        IReadOnlyList<IpFilingType> Live, IReadOnlyList<IpOffice> Offices, IReadOnlyList<IpFamilyWizardService.LinkTypeRow> LinkTypes)
    {
        public IpFilingType FilingType(string code) => Live.Single(f => f.Code == code);

        public IpOffice Office(string code)
        {
            var known = Offices.SingleOrDefault(o => o.Code == code);
            return known ?? throw new InvalidOperationException($"office {code} is not seeded");
        }

        public IpFamilyWizardService.LinkTypeRow LinkType(string code) => LinkTypes.Single(t => t.Code == code);

        public static Reference Load()
        {
            var folder = Path.Combine(Root(), "scripts", "seed-data", "reference");
            var filingTypes = Rows(folder, "sprk_ipfilingtype_ref", "sprk_ipfilingtype_refid", IpFilingTypeReader.FilingTypeColumns)
                .Select(r => IpFilingTypeReader.ParseFilingType(r)!).ToList();
            var offices = Rows(folder, "sprk_countryregion_ref", "sprk_countryregion_refid", IpFilingTypeReader.OfficeColumns)
                .Select(IpFilingTypeReader.ParseOffice).ToList();
            // The 20-office fixture's offices the seed does not carry: national PCT members (fixture-local, README "testOffices").
            foreach (var code in new[] { "BR", "MX", "IL", "SG", "ZA", "NZ", "TR", "ID", "VN", "SA", "UA", "EG" })
            {
                if (offices.All(o => o.Code != code))
                    offices.Add(new IpOffice(Guid.NewGuid(), code, IpOffice.NationalKind, Pct: true, Epc: false, Madrid: false, Hague: false, Eu: false));
            }

            var linkTypes = Rows(folder, "sprk_iplinktype_ref", "sprk_iplinktype_refid", ["sprk_code", "sprk_applicablerighttypes"])
                .Select(r => new IpFamilyWizardService.LinkTypeRow(r.Id, IpFilingTypeReader.TextOf(r, "sprk_code")!,
                    IpFilingTypeReader.CodeList(IpFilingTypeReader.TextOf(r, "sprk_applicablerighttypes")).Select(long.Parse).ToList()))
                .ToList();
            return new Reference(filingTypes.Where(f => f.IsActive && !f.IsHidden).ToList(), offices, linkTypes);
        }

        private static List<Microsoft.Xrm.Sdk.Entity> Rows(string folder, string table, string idColumn, IEnumerable<string> columns)
        {
            using var document = JsonDocument.Parse(File.ReadAllText(Path.Combine(folder, table + ".json")));
            return IpCallerFilingTypeReads.ToEntities(document.RootElement.GetProperty("rows"), table, idColumn, columns)!;
        }
    }
}
