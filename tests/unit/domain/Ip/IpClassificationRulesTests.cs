using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse.Ip;
using Spaarke.Dataverse.Ip.Registration;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.RecordCreation;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 022 (FR-08; design §5.5.2): the classification of a right. The rules run on the real seeded filing
/// types (<c>scripts/seed-data/reference/sprk_ipfilingtype_ref.json</c>) and offices (<c>sprk_countryregion_ref.json</c>) and on the
/// shared worked-example fixtures (<c>tests/fixtures/ip-module/</c>). Domain-logic tests (ADR-038): no mocks, no I/O beyond reading the
/// files; the write-path core runs over a plain reader delegate.
/// </summary>
/// <remarks>
/// Scope (one justification line, per the task's acceptance criterion 9): one positive and the negatives the task names per rule; the
/// extra cases are the office-set shapes the seed uses (code list, treaty group, any national office), the same-office parent rule,
/// and the fail-closed reads, because each is a distinct branch of the rule or a security property (ADR-002).
/// </remarks>
public class IpClassificationRulesTests
{
    private const long Patent = 659490000;
    private const long UtilityModel = 659490001;
    private const long Design = 659490002;
    private const long Trademark = 659490003;
    private const long Spc = 659490004;

    private static readonly Dictionary<string, long> IpTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        ["patent"] = Patent,
        ["utilityModel"] = UtilityModel,
        ["design"] = Design,
        ["trademark"] = Trademark,
        ["spc"] = Spc,
    };

    private static readonly Lazy<World> Seed = new(() => World.Load());

    private static IpClassificationRules.Input InputFor(
        string filingType, string office, long ipType, string? parentFilingType = null, string? parentOffice = null,
        bool planned = false, string[]? links = null, string[]? facts = null)
    {
        var world = Seed.Value;
        return new IpClassificationRules.Input(
            world.FilingTypes[filingType], world.Office(office), ipType, parentFilingType is not null,
            parentFilingType is null ? null : new IpClassificationRules.ParentInput(parentFilingType, world.Office(parentOffice ?? office).Id),
            planned, links, facts ?? [], world.FilingTypes.Values.ToList());
    }

    // =====================================================================================
    // Worked examples: every right in the fixtures is admitted (acceptance criterion 1)
    // =====================================================================================

    [Fact]
    public void Evaluate_EveryWorkedExampleRight_IsAdmitted()
    {
        var world = Seed.Value;
        var checkedRights = 0;
        foreach (var file in Directory.GetFiles(world.FixtureDirectory, "*.json").Where(f => !f.EndsWith("negative-cases.json", StringComparison.Ordinal)))
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(file));
            if (!doc.RootElement.TryGetProperty("rights", out var rights))
                continue;

            var context = new FixtureContext(world, doc.RootElement);
            foreach (var right in rights.EnumerateArray())
            {
                var finding = IpClassificationRules.Evaluate(context.InputOf(right, rights));
                finding.Should().BeNull("{0}: right {1} ({2}) is a worked example", Path.GetFileName(file), right.GetProperty("key").GetString(),
                    right.GetProperty("filingType").GetString());
                checkedRights++;
            }
        }

        checkedRights.Should().BeGreaterThan(140, "the worked examples hold 147 rights");
    }

    // =====================================================================================
    // Negative cases from negative-cases.json (one positive and the negatives per rule)
    // =====================================================================================

    [Theory]
    [InlineData("neg-office-invalid")]
    [InlineData("neg-generic-shadowed")]
    [InlineData("neg-iptype-mismatch")]
    [InlineData("neg-parent-missing")]
    [InlineData("neg-parent-wrong-filing-type")]
    [InlineData("neg-parent-wrong-iptype")]
    [InlineData("neg-required-link-missing")]
    [InlineData("neg-required-fact-missing")]
    [InlineData("pos-required-fact-planned")]
    public void Evaluate_TheNegativeCasesFixture_GivesEachCaseItsExpectedCode(string caseKey)
    {
        var world = Seed.Value;
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(world.FixtureDirectory, "negative-cases.json")));
        var testCase = doc.RootElement.GetProperty("cases").EnumerateArray().Single(c => c.GetProperty("key").GetString() == caseKey);
        var rights = testCase.GetProperty("input").GetProperty("rights");
        var under = rights.EnumerateArray().Single(r => r.GetProperty("key").GetString() == "x");
        var context = new FixtureContext(world, testCase.GetProperty("input"));

        var finding = IpClassificationRules.Evaluate(context.InputOf(under, rights));

        if (testCase.GetProperty("expect").GetString() == "accepted")
        {
            finding.Should().BeNull();
        }
        else
        {
            finding.Should().NotBeNull();
            finding!.Code.Should().Be(testCase.GetProperty("expectedErrorCode").GetString());
            finding.Undecided.Should().BeFalse("what the row names wrong is a 400");
        }
    }

    [Fact]
    public void ErrorCodes_AreTheOnesTheFixtureNames()
    {
        // The fixture's codes are final (task 021): the rules answer with the IpErrorCodes constants.
        IpErrorCodes.FilingTypeInvalidAtOffice.Should().Be("ip_filingtype_office_invalid");
        IpErrorCodes.FilingTypeGenericShadowed.Should().Be("ip_filingtype_generic_shadowed");
        IpErrorCodes.IpTypeMismatch.Should().Be("ip_filingtype_iptype_mismatch");
        IpErrorCodes.ParentMissing.Should().Be("ip_parent_missing");
        IpErrorCodes.ParentNotAllowed.Should().Be("ip_parent_not_allowed");
        IpErrorCodes.ParentNotPossible.Should().Be("ip_parent_not_possible");
        IpErrorCodes.FirstFilingOfFamily.Should().Be("ip_first_filing_of_family");
        IpErrorCodes.FirstFilingOtherFamily.Should().Be("ip_first_filing_other_family");
        IpErrorCodes.RequiredLinkMissing.Should().Be("ip_required_link_missing");
        IpErrorCodes.RequiredFactMissing.Should().Be("ip_required_fact_missing");
    }

    // =====================================================================================
    // Rule 1: the office (a code list, a treaty group, any national office)
    // =====================================================================================

    [Fact]
    public void Office_ACodeListFilingType_IsValidOnlyAtItsListedOffices()
    {
        IpClassificationRules.Evaluate(InputFor("US-PAT-UTIL", "US", Patent, facts: ["entitySize"])).Should().BeNull();
        IpClassificationRules.Evaluate(InputFor("US-PAT-UTIL", "EP", Patent, facts: ["entitySize"]))!.Code
            .Should().Be(IpErrorCodes.FilingTypeInvalidAtOffice);
    }

    [Fact]
    public void Office_ATreatyGroupFilingType_IsValidWhereTheOfficesFlagIsYes_AndOnlyAtNationalOffices()
    {
        // XX-DES-HD: group Any Hague member plus the list BX, EM, OA. IN is not a Hague member in the seed; JP is; EM is listed.
        IpClassificationRules.Evaluate(InputFor("XX-DES-HD", "JP", Design, "WO-DES-IR", "WO")).Should().BeNull("a Hague member by flag");
        IpClassificationRules.Evaluate(InputFor("XX-DES-HD", "EM", Design, "WO-DES-IR", "WO")).Should().BeNull("a regional office named in the list");
        IpClassificationRules.Evaluate(InputFor("XX-DES-HD", "IN", Design, "WO-DES-IR", "WO"))!.Code
            .Should().Be(IpErrorCodes.FilingTypeInvalidAtOffice, "the office's Hague flag is No");

        // XX-PAT-NP: group Any PCT office, no list. EP carries the PCT flag but is a regional office, so only a list could name it.
        IpClassificationRules.Evaluate(InputFor("XX-PAT-NP", "CN", Patent, "WO-PAT-PCT", "WO")).Should().BeNull();
        IpClassificationRules.Evaluate(InputFor("XX-PAT-NP", "EP", Patent, "WO-PAT-PCT", "WO"))!.Code
            .Should().Be(IpErrorCodes.FilingTypeInvalidAtOffice, "a treaty group matches national offices only");
    }

    [Fact]
    public void Office_GroupNoneWithAnEmptyList_IsAnyNationalOffice_AndNoOther()
    {
        IpClassificationRules.Evaluate(InputFor("XX-PAT-APP", "FR", Patent)).Should().BeNull();
        IpClassificationRules.Evaluate(InputFor("XX-PAT-APP", "WO", Patent))!.Code.Should().Be(IpErrorCodes.FilingTypeInvalidAtOffice);
        IpClassificationRules.Evaluate(InputFor("XX-PAT-APP", "EP", Patent))!.Code.Should().Be(IpErrorCodes.FilingTypeInvalidAtOffice);
    }

    [Fact]
    public void Office_ARightNamingNoOffice_IsRefused()
    {
        var input = InputFor("XX-PAT-APP", "FR", Patent) with { Office = null };

        IpClassificationRules.Evaluate(input)!.Code.Should().Be(IpErrorCodes.FilingTypeInvalidAtOffice);
    }

    // =====================================================================================
    // Rule 2: the IP type
    // =====================================================================================

    [Fact]
    public void IpType_ADifferentTypeThanTheFilingTypes_IsRefused_AndNoTypeIsRefused()
    {
        IpClassificationRules.Evaluate(InputFor("US-TM-APP", "US", Patent))!.Code.Should().Be(IpErrorCodes.IpTypeMismatch);
        IpClassificationRules.Evaluate(InputFor("US-TM-APP", "US", Trademark)).Should().BeNull();
        (IpClassificationRules.Evaluate(InputFor("US-TM-APP", "US", Trademark) with { RightIpType = null })!.Code)
            .Should().Be(IpErrorCodes.IpTypeMismatch, "a right that names no IP type matches no filing type");
    }

    // =====================================================================================
    // Rule 3: the parent
    // =====================================================================================

    [Fact]
    public void Parent_ARequiredParentThatIsMissing_IsRefused_AndOneThatIsAllowedIsAdmitted()
    {
        IpClassificationRules.Evaluate(InputFor("US-PAT-CON", "US", Patent))!.Code.Should().Be(IpErrorCodes.ParentMissing);
        IpClassificationRules.Evaluate(InputFor("US-PAT-CON", "US", Patent, "US-PAT-UTIL")).Should().BeNull();
    }

    [Fact]
    public void Parent_AParentOfAFilingTypeTheRuleDoesNotAllow_IsRefused()
    {
        IpClassificationRules.Evaluate(InputFor("US-PAT-CON", "US", Patent, "US-PAT-PROV"))!.Code.Should().Be(IpErrorCodes.ParentNotAllowed);
        IpClassificationRules.Evaluate(InputFor("US-PAT-CON", "US", Patent, parentFilingType: null) with
        {
            ParentNamed = true,
            Parent = new IpClassificationRules.ParentInput(null, Seed.Value.Office("US").Id),
        })!.Code.Should().Be(IpErrorCodes.ParentNotAllowed, "a parent with no filing type is not an allowed one");
    }

    [Fact]
    public void Parent_WhenTheRuleNeedsTheSameOffice_AParentAtAnotherOfficeIsRefused()
    {
        // US-PAT-CON: the parent must be at the same office. A US-PAT-UTIL parent at CN is an allowed filing type at the wrong office.
        IpClassificationRules.Evaluate(InputFor("US-PAT-CON", "US", Patent, "US-PAT-UTIL", "CN"))!.Code.Should().Be(IpErrorCodes.ParentNotAllowed);

        // XX-PAT-NP: the parent is the PCT at WO, another office, and that is the rule.
        IpClassificationRules.Evaluate(InputFor("XX-PAT-NP", "CN", Patent, "WO-PAT-PCT", "WO")).Should().BeNull();
    }

    [Fact]
    public void Parent_AFilingTypeThatTakesNoParent_RefusesOne()
    {
        IpClassificationRules.Evaluate(InputFor("US-PAT-PROV", "US", Patent, "US-PAT-UTIL"))!.Code.Should().Be(IpErrorCodes.ParentNotAllowed);
    }

    [Fact]
    public void Parent_ANamedParentThatWasNotResolved_IsUndecided_NeverAdmitted()
    {
        var finding = IpClassificationRules.Evaluate(InputFor("US-PAT-CON", "US", Patent, "US-PAT-UTIL") with { Parent = null });

        finding!.Code.Should().Be(IpErrorCodes.CheckFailed);
        finding.Undecided.Should().BeTrue();
    }

    // =====================================================================================
    // Rule 4: the required links
    // =====================================================================================

    [Fact]
    public void Links_AMissingRequiredLink_IsRefused_AndAPresentOneIsAdmitted_WhateverTheCase()
    {
        IpClassificationRules.Evaluate(InputFor("WO-TM-IR", "WO", Trademark))!.Code.Should().Be(IpErrorCodes.RequiredLinkMissing);
        IpClassificationRules.Evaluate(InputFor("WO-TM-IR", "WO", Trademark, links: ["PRIORITY"]))!.Code
            .Should().Be(IpErrorCodes.RequiredLinkMissing, "a link of another type is not the required one");
        IpClassificationRules.Evaluate(InputFor("WO-TM-IR", "WO", Trademark, links: ["madrid_basic"])).Should().BeNull();
    }

    [Fact]
    public void Links_APlannedRightMayLackItsRequiredLink()
    {
        IpClassificationRules.Evaluate(InputFor("WO-TM-IR", "WO", Trademark, planned: true)).Should().BeNull();
    }

    // =====================================================================================
    // Rule 5: the required facts (not on a Planned right)
    // =====================================================================================

    [Fact]
    public void Facts_AMissingRequiredFact_IsRefusedOnAPendingRight_AndAdmittedOnAPlannedOne()
    {
        IpClassificationRules.Evaluate(InputFor("US-PAT-UTIL", "US", Patent))!.Code.Should().Be(IpErrorCodes.RequiredFactMissing);
        IpClassificationRules.Evaluate(InputFor("US-PAT-UTIL", "US", Patent, planned: true)).Should().BeNull();
        IpClassificationRules.Evaluate(InputFor("US-PAT-UTIL", "US", Patent, facts: ["entitysize"])).Should().BeNull();
    }

    [Fact]
    public void Facts_APlannedRightStillNeedsItsRequiredParent()
    {
        IpClassificationRules.Evaluate(InputFor("US-PAT-CON", "US", Patent, planned: true))!.Code.Should().Be(IpErrorCodes.ParentMissing);
    }

    [Fact]
    public void Facts_AFactCodeTheModuleHasNoColumnFor_IsUndecided_NotAdmitted()
    {
        var ft = Seed.Value.FilingTypes["US-PAT-UTIL"] with { RequiredFacts = ["somethingNew"] };
        var input = InputFor("US-PAT-UTIL", "US", Patent) with { FilingType = ft };

        var finding = IpClassificationRules.Evaluate(input);

        finding!.Code.Should().Be(IpErrorCodes.CheckFailed);
        finding.Undecided.Should().BeTrue();
    }

    [Fact]
    public void FactColumns_NameTheRightsColumnsOfTheFixtureFacts()
    {
        IpClassificationRules.FactColumns.Should().BeEquivalentTo(new Dictionary<string, string>
        {
            ["entitySize"] = "sprk_entitysize",
            ["markForm"] = "sprk_markform",
            ["kindOfMark"] = "sprk_kindofmark",
            ["register"] = "sprk_register",
        });
        // Task 023 (DEF-8): the parent and the facts are key fields (changed through the key-field change, which runs the classification);
        // the stage is read as context. Between them the key-field change reads every column the rules read.
        IpKeyFieldChange.KeyColumns(IpFamilyInvariant.RightTable).Should().Contain(IpClassificationRules.FactColumns.Values)
            .And.Contain(IpClassificationRules.ParentColumn,
                "the key-field change reads every column the rules read, or a key change would see a fact as missing");
        IpKeyFieldChange.RuleContext.Select(c => c.Column).Should().Contain(IpClassificationRules.StageColumn);
    }

    // =====================================================================================
    // The write-path core: the same rules on a row, reading the records it names (create and key-field change)
    // =====================================================================================

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CheckAsync_AValidRow_IsAdmitted_WhetherTheReaderReturnsTextOrTypedValues(bool typedValues)
    {
        var scene = new Scene(Seed.Value, typedValues);
        var row = scene.Right("US-PAT-CON", "US", Patent, parent: scene.ParentRight("US-PAT-UTIL", "US"));

        var result = await IpClassificationRules.CheckAsync(row, scene.Reader, CancellationToken.None);

        result.Refusal.Should().BeNull();
    }

    [Fact]
    public async Task CheckAsync_AFilingTypeNotValidAtTheRightsOffice_IsRefused_OnCreateAndOnAnUpdateThatMovesTheOffice()
    {
        var scene = new Scene(Seed.Value, typedValues: false);
        var create = scene.Right("US-PAT-UTIL", "EP", Patent, facts: true);

        var refused = await IpClassificationRules.CheckAsync(create, scene.Reader, CancellationToken.None);

        refused.Refusal!.Code.Should().Be(IpErrorCodes.FilingTypeInvalidAtOffice);
        refused.Refusal.IsUndecided.Should().BeFalse();

        // The key-field change runs this same core on the stored row merged with the change: the right moved from US to EP.
        var stored = scene.Right("US-PAT-UTIL", "US", Patent, facts: true);
        (await IpClassificationRules.CheckAsync(stored, scene.Reader, CancellationToken.None)).Refusal.Should().BeNull();
        var moved = new IpRuleRow(stored.Table, new Dictionary<string, object?>(stored.Values, StringComparer.OrdinalIgnoreCase)
        {
            [IpIdentity.OfficeColumn] = scene.OfficeId("EP"),
        });
        (await IpClassificationRules.CheckAsync(moved, scene.Reader, CancellationToken.None)).Refusal!.Code
            .Should().Be(IpErrorCodes.FilingTypeInvalidAtOffice);
    }

    [Fact]
    public async Task CheckAsync_TheIpTypeParentLinksAndFacts_AreReadFromTheRow()
    {
        var scene = new Scene(Seed.Value, typedValues: false);

        (await IpClassificationRules.CheckAsync(scene.Right("US-TM-APP", "US", Patent), scene.Reader, CancellationToken.None))
            .Refusal!.Code.Should().Be(IpErrorCodes.IpTypeMismatch);
        (await IpClassificationRules.CheckAsync(scene.Right("US-PAT-CON", "US", Patent), scene.Reader, CancellationToken.None))
            .Refusal!.Code.Should().Be(IpErrorCodes.ParentMissing);
        (await IpClassificationRules.CheckAsync(
                scene.Right("US-PAT-CON", "US", Patent, parent: scene.ParentRight("US-PAT-PROV", "US")), scene.Reader, CancellationToken.None))
            .Refusal!.Code.Should().Be(IpErrorCodes.ParentNotAllowed);
        (await IpClassificationRules.CheckAsync(
                scene.Right("US-PAT-CON", "US", Patent, parent: scene.ParentRight("US-PAT-UTIL", "CN")), scene.Reader, CancellationToken.None))
            .Refusal!.Code.Should().Be(IpErrorCodes.ParentNotAllowed, "the same-office rule reads the parent's office");
    }

    [Fact]
    public async Task CheckAsync_RequiredFactsAndLinks_AreAskedOfAPendingRight_NotOfAPlannedOne()
    {
        var scene = new Scene(Seed.Value, typedValues: false);

        var pending = scene.Right("US-PAT-UTIL", "US", Patent, stage: scene.Stage(planned: false));
        (await IpClassificationRules.CheckAsync(pending, scene.Reader, CancellationToken.None)).Refusal!.Code
            .Should().Be(IpErrorCodes.RequiredFactMissing);

        var planned = scene.Right("US-PAT-UTIL", "US", Patent, stage: scene.Stage(planned: true));
        (await IpClassificationRules.CheckAsync(planned, scene.Reader, CancellationToken.None)).Refusal.Should().BeNull();

        var withFact = scene.Right("US-PAT-UTIL", "US", Patent, stage: scene.Stage(planned: false), facts: true);
        (await IpClassificationRules.CheckAsync(withFact, scene.Reader, CancellationToken.None)).Refusal.Should().BeNull();

        var noStage = scene.Right("US-PAT-UTIL", "US", Patent);
        (await IpClassificationRules.CheckAsync(noStage, scene.Reader, CancellationToken.None)).Refusal!.Code
            .Should().Be(IpErrorCodes.RequiredFactMissing, "a right whose stage is not named is not known to be Planned");

        var madrid = scene.Right("WO-TM-IR", "WO", Trademark, stage: scene.Stage(planned: false));
        (await IpClassificationRules.CheckAsync(madrid, scene.Reader, CancellationToken.None)).Refusal!.Code
            .Should().Be(IpErrorCodes.RequiredLinkMissing);
        (await IpClassificationRules.CheckAsync(madrid with { LinkTypeCodes = ["MADRID_BASIC"] }, scene.Reader, CancellationToken.None))
            .Refusal.Should().BeNull();
    }

    [Fact]
    public async Task CheckAsync_WhenTheFilingTypeCannotBeRead_TheWriteIsRefusedUndecided_NeverAdmitted()
    {
        var scene = new Scene(Seed.Value, typedValues: false);
        var row = scene.Right("XX-PAT-APP", "FR", Patent);

        // No reader at all.
        var noReader = await IpClassificationRules.CheckAsync(row, read: null, CancellationToken.None);
        noReader.Refusal!.IsUndecided.Should().BeTrue();
        noReader.Refusal.Code.Should().Be(IpErrorCodes.CheckFailed);

        // A caller who may not read the row gets a row with no columns.
        InvoiceFamilyCoreRecordGuard.RecordLookup hidden = (table, id, _, _) => Task.FromResult<Entity?>(new Entity(table, id));
        (await IpClassificationRules.CheckAsync(row, hidden, CancellationToken.None)).Refusal!.IsUndecided.Should().BeTrue();

        // A filing type row with no rule in it (no treaty group, no parent rule) is never "valid anywhere".
        var broken = new Scene(Seed.Value, typedValues: false);
        broken.Replace(broken.FilingTypeId("XX-PAT-APP"), e => { e["sprk_treatygroup"] = null; return e; });
        var brokenRow = broken.Right("XX-PAT-APP", "FR", Patent);
        (await IpClassificationRules.CheckAsync(brokenRow, broken.Reader, CancellationToken.None)).Refusal!.IsUndecided.Should().BeTrue();

        // A reader that faults propagates: the create path refuses a faulted check and the key-field change answers ip_check_failed.
        InvoiceFamilyCoreRecordGuard.RecordLookup faulted = (_, _, _, _) => throw new InvalidOperationException("scripted");
        var fault = async () => await IpClassificationRules.CheckAsync(row, faulted, CancellationToken.None);
        await fault.Should().ThrowAsync<InvalidOperationException>();
    }

    [Fact]
    public async Task CheckAsync_AnOfficeOrStageOrParentThatCannotBeRead_IsUndecided_AndOneThatDoesNotExistIsNotFound()
    {
        var scene = new Scene(Seed.Value, typedValues: false);

        var gone = scene.Right("XX-PAT-APP", "FR", Patent);
        gone = new IpRuleRow(gone.Table, new Dictionary<string, object?>(gone.Values, StringComparer.OrdinalIgnoreCase)
        {
            [IpIdentity.FilingTypeColumn] = Guid.NewGuid(),
        });
        (await IpClassificationRules.CheckAsync(gone, scene.Reader, CancellationToken.None)).Refusal!.ParentUnavailable
            .Should().BeTrue("a filing type that does not exist is the uniform not-found");

        var noOfficeCode = new Scene(Seed.Value, typedValues: false);
        noOfficeCode.Replace(noOfficeCode.OfficeId("FR"), e => { e["sprk_st3code"] = null; return e; });
        var noOfficeRefusal = (await IpClassificationRules.CheckAsync(noOfficeCode.Right("XX-PAT-APP", "FR", Patent), noOfficeCode.Reader,
            CancellationToken.None)).Refusal!;
        noOfficeRefusal.IsUndecided.Should().BeFalse("a country that is not an IP office is a bad choice (400), not a failed check");
        noOfficeRefusal.Code.Should().Be(IpErrorCodes.FilingTypeInvalidAtOffice);

        var badStage = new Scene(Seed.Value, typedValues: false);
        var stage = badStage.Stage(planned: true);
        badStage.Replace(stage, e => { e["sprk_lifecycle"] = null; return e; });
        (await IpClassificationRules.CheckAsync(badStage.Right("US-PAT-UTIL", "US", Patent, stage: stage), badStage.Reader, CancellationToken.None))
            .Refusal!.IsUndecided.Should().BeTrue("a lifecycle that cannot be read is not Planned");

        var parentScene = new Scene(Seed.Value, typedValues: false);
        var parent = parentScene.ParentRight("US-PAT-UTIL", "US");
        parentScene.Remove(parent);
        (await IpClassificationRules.CheckAsync(parentScene.Right("US-PAT-CON", "US", Patent, parent: parent), parentScene.Reader,
                CancellationToken.None)).Refusal!.ParentUnavailable.Should().BeTrue();
    }

    [Fact]
    public async Task CheckAsync_ARightNamingNoFilingType_AndEveryOtherTable_AreAdmittedWithoutAnyRead()
    {
        var noType = new IpRuleRow("sprk_ipright", new Dictionary<string, object?> { ["sprk_name"] = "Widget" });
        (await IpClassificationRules.CheckAsync(noType, read: null, CancellationToken.None)).Refusal.Should().BeNull();

        var family = new IpRuleRow("sprk_ipfamily", new Dictionary<string, object?> { [IpIdentity.FilingTypeColumn] = Guid.NewGuid() });
        (await IpClassificationRules.CheckAsync(family, read: null, CancellationToken.None)).Refusal.Should().BeNull();
    }

    [Fact]
    public async Task CheckAsync_ReadsOnlyWhatTheRulesNeed()
    {
        var scene = new Scene(Seed.Value, typedValues: false);
        var reads = new List<string>();
        var counting = scene.Counting(reads);

        // A refusal on the office reads the filing type and the office, and nothing for the parent, stage or links.
        await IpClassificationRules.CheckAsync(scene.Right("US-PAT-UTIL", "EP", Patent), counting, CancellationToken.None);
        reads.Should().Equal("sprk_ipfilingtype_ref", "sprk_countryregion_ref");

        // A filing type with no required links or facts reads no stage.
        reads.Clear();
        await IpClassificationRules.CheckAsync(scene.Right("XX-PAT-APP", "FR", Patent, stage: scene.Stage(planned: false)), counting, CancellationToken.None);
        reads.Should().Equal("sprk_ipfilingtype_ref", "sprk_countryregion_ref");
    }

    // =====================================================================================
    // Rule 1b (coordinator, 2026-12-08): a generic filing type where the office has its own
    // =====================================================================================

    [Theory]
    [InlineData("XX-PAT-APP", Patent, "US-PAT-UTIL")]
    [InlineData("XX-PAT-NP", Patent, "US-PAT-NS")]
    [InlineData("XX-TM-APP", Trademark, "US-TM-APP")]
    [InlineData("XX-DES-APP", Design, "US-DES-APP")]
    public async Task GenericShadowed_AGenericFilingTypeAtUs_IsRefusedAndNamesTheOfficesOwn(string generic, long ipType, string own)
    {
        foreach (var typed in new[] { false, true })
        {
            var scene = new Scene(Seed.Value, typed);
            var refusal = (await IpClassificationRules.CheckAsync(scene.Right(generic, "US", ipType), scene.Reader, CancellationToken.None)).Refusal!;
            refusal.IsUndecided.Should().BeFalse("what the row names is a bad choice (400), not a failed check");
            refusal.Code.Should().Be(IpErrorCodes.FilingTypeGenericShadowed);
            refusal.Detail.Should().Contain(generic).And.Contain(own);
        }

        var finding = IpClassificationRules.Evaluate(InputFor(generic, "US", ipType));
        finding!.Code.Should().Be(IpErrorCodes.FilingTypeGenericShadowed);
        finding.Undecided.Should().BeFalse();
        finding.Detail.Should().Contain(own, "the refusal names the code to use instead");
    }

    [Theory]
    [InlineData("XX-DES-HD", "US", Design)]
    [InlineData("XX-TM-TRANS", "US", Trademark)]
    [InlineData("XX-TM-MD", "US", Trademark)]
    [InlineData("XX-PAT-NP", "CN", Patent)]
    [InlineData("XX-PAT-APP", "FR", Patent)]
    public async Task GenericShadowed_WhereTheOfficeHasNoOwnFilingTypeForIt_DoesNotFire(string generic, string office, long ipType)
    {
        var world = Seed.Value;
        IpClassificationRules.GenericShadowed(world.FilingTypes[generic], world.Office(office), world.FilingTypes.Values.ToList())
            .Should().BeNull();

        // Through the write-path core: whatever else the row lacks (a parent, a link), it is not this rule that refuses it.
        var scene = new Scene(world, typedValues: false);
        var refusal = (await IpClassificationRules.CheckAsync(scene.Right(generic, office, ipType), scene.Reader, CancellationToken.None)).Refusal;
        refusal?.Code.Should().NotBe(IpErrorCodes.FilingTypeGenericShadowed);
    }

    [Theory]
    [InlineData("sprk_ishidden", "true", false)]
    [InlineData("statecode", "1", false)]
    [InlineData("sprk_ishidden", "false", true)]
    [InlineData("statecode", "0", true)]
    public async Task GenericShadowed_AnOwnFilingTypeThatIsHiddenOrInactive_DoesNotCount(string column, string value, bool stillRefused)
    {
        var scene = new Scene(Seed.Value, typedValues: false);
        scene.Replace(scene.FilingTypeId("US-PAT-UTIL"), e => { e[column] = value; return e; });

        var refusal = (await IpClassificationRules.CheckAsync(scene.Right("XX-PAT-APP", "US", Patent), scene.Reader, CancellationToken.None)).Refusal;
        if (stillRefused)
            refusal!.Code.Should().Be(IpErrorCodes.FilingTypeGenericShadowed);
        else
            refusal.Should().BeNull("the office's own filing type is not one the firm can pick");
    }

    [Fact]
    public async Task GenericShadowed_TheOwnFilingTypeMustHaveTheSameKindAndSubtype_AGenericWithNoSubtypeMatchesAny()
    {
        var scene = new Scene(Seed.Value, typedValues: false);

        // A different filing kind (original -> provisional) is another filing, not a replacement.
        scene.Replace(scene.FilingTypeId("US-PAT-UTIL"), e => { e["sprk_filingkind"] = "659490001"; return e; });
        (await IpClassificationRules.CheckAsync(scene.Right("XX-PAT-APP", "US", Patent), scene.Reader, CancellationToken.None)).Refusal
            .Should().BeNull("the office's row is a provisional, not the same filing");
        scene.Replace(scene.FilingTypeId("US-PAT-UTIL"), e => { e["sprk_filingkind"] = "659490000"; e["sprk_route"] = "659490001"; return e; });
        (await IpClassificationRules.CheckAsync(scene.Right("XX-PAT-APP", "US", Patent), scene.Reader, CancellationToken.None)).Refusal
            .Should().BeNull("the office's row is another route");

        // Another subtype is not a replacement when the generic names one; an empty subtype on the generic matches any.
        var subtype = new Scene(Seed.Value, typedValues: false);
        subtype.Replace(subtype.FilingTypeId("US-PAT-UTIL"), e => { e["sprk_subtype"] = "659490001"; return e; });
        (await IpClassificationRules.CheckAsync(subtype.Right("XX-PAT-APP", "US", Patent), subtype.Reader, CancellationToken.None)).Refusal
            .Should().BeNull("XX-PAT-APP is the utility subtype and the office's row is another");
        subtype.Replace(subtype.FilingTypeId("XX-PAT-APP"), e => { e["sprk_subtype"] = null; return e; });
        (await IpClassificationRules.CheckAsync(subtype.Right("XX-PAT-APP", "US", Patent), subtype.Reader, CancellationToken.None)).Refusal!.Code
            .Should().Be(IpErrorCodes.FilingTypeGenericShadowed, "a generic with no subtype matches any subtype");
    }

    [Fact]
    public async Task GenericShadowed_WhenTheListCannotBeReadOrParsed_IsUndecided_FailClosed()
    {
        static void Undecided(PreWriteResult result) =>
            result.Refusal!.IsUndecided.Should().BeTrue("a comparison that cannot be made is never an admission");

        var failed = new Scene(Seed.Value, typedValues: false);
        failed.SiblingsReader = (_, _, _, _) => Task.FromResult<IReadOnlyList<Entity>?>(null);
        Undecided(await IpClassificationRules.CheckAsync(failed.Right("XX-PAT-APP", "FR", Patent), failed.Reader, CancellationToken.None));

        var none = new Scene(Seed.Value, typedValues: false);
        none.SiblingsReader = null;
        var noReader = await IpClassificationRules.CheckAsync(none.Right("XX-PAT-APP", "FR", Patent), none.Reader, CancellationToken.None);
        Undecided(noReader);
        noReader.Refusal!.Code.Should().Be(IpErrorCodes.CheckFailed);

        // A live row the rules cannot parse is a reference-data fault; a hidden one is skipped before it is parsed.
        var broken = new Scene(Seed.Value, typedValues: false);
        broken.Replace(broken.FilingTypeId("US-PAT-UTIL"), e => { e["sprk_treatygroup"] = null; return e; });
        Undecided(await IpClassificationRules.CheckAsync(broken.Right("XX-PAT-APP", "FR", Patent), broken.Reader, CancellationToken.None));
        broken.Replace(broken.FilingTypeId("US-PAT-UTIL"), e => { e["sprk_ishidden"] = "true"; return e; });
        (await IpClassificationRules.CheckAsync(broken.Right("XX-PAT-APP", "FR", Patent), broken.Reader, CancellationToken.None)).Refusal
            .Should().BeNull();

        // A generic filing type with no route or kind cannot be compared at all.
        var noRoute = new Scene(Seed.Value, typedValues: false);
        noRoute.Replace(noRoute.FilingTypeId("XX-PAT-APP"), e => { e["sprk_route"] = null; return e; });
        Undecided(await IpClassificationRules.CheckAsync(noRoute.Right("XX-PAT-APP", "FR", Patent), noRoute.Reader, CancellationToken.None));

        // The pure core, given no filing types to look in, does not admit a generic one either.
        IpClassificationRules.Evaluate(InputFor("XX-PAT-APP", "US", Patent) with { FilingTypes = null })!.Undecided.Should().BeTrue();
    }

    [Fact]
    public async Task GenericShadowed_ASpecificFilingType_NeverAsksForTheList()
    {
        var scene = new Scene(Seed.Value, typedValues: false);
        scene.SiblingsReader = (_, _, _, _) => throw new InvalidOperationException("the list is read only for a generic filing type");

        (await IpClassificationRules.CheckAsync(scene.Right("US-PAT-UTIL", "US", Patent, facts: true), scene.Reader, CancellationToken.None)).Refusal
            .Should().BeNull();
    }

    // =====================================================================================
    // The pure filing-type parsing and the office rule
    // =====================================================================================

    [Fact]
    public void IsValidAt_AnOfficeInTheListOrOnTheGroupsFlag_IsValid()
    {
        var world = Seed.Value;
        var madridDesignation = world.FilingTypes["XX-TM-MD"];
        madridDesignation.IsValidAt(world.Office("JP")).Should().BeTrue("a Madrid member by flag");
        madridDesignation.IsValidAt(world.Office("EM")).Should().BeTrue("named in the list");
        madridDesignation.IsValidAt(world.Office("WO")).Should().BeFalse("the international office is neither");
    }

    // =====================================================================================
    // Scaffolding
    // =====================================================================================

    /// <summary>The seeded filing types and offices, and the fixture directory.</summary>
    private sealed class World
    {
        private World(string root, Dictionary<string, (Entity Row, IpFilingType Parsed)> filingTypes, Dictionary<string, IpOffice> offices)
        {
            Root = root;
            FilingTypeRows = filingTypes;
            FilingTypes = filingTypes.ToDictionary(f => f.Key, f => f.Value.Parsed, StringComparer.OrdinalIgnoreCase);
            Offices = offices;
        }

        public string Root { get; }
        public string FixtureDirectory => Path.Combine(Root, "tests", "fixtures", "ip-module");
        public Dictionary<string, (Entity Row, IpFilingType Parsed)> FilingTypeRows { get; }
        public Dictionary<string, IpFilingType> FilingTypes { get; }
        public Dictionary<string, IpOffice> Offices { get; }

        public IpOffice Office(string code) => Offices[code];

        public static World Load()
        {
            var root = FindRoot();
            var reference = Path.Combine(root, "scripts", "seed-data", "reference");

            var filingTypes = new Dictionary<string, (Entity, IpFilingType)>(StringComparer.OrdinalIgnoreCase);
            using (var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(reference, "sprk_ipfilingtype_ref.json"))))
            {
                foreach (var row in doc.RootElement.GetProperty("rows").EnumerateArray())
                {
                    var entity = ToEntity("sprk_ipfilingtype_ref", row, "sprk_ipfilingtype_refid", callerForm: false);
                    var parsed = IpFilingTypeReader.ParseFilingType(entity) ?? throw new InvalidOperationException("an unparsable seed filing type");
                    filingTypes[parsed.Code] = (entity, parsed);
                }
            }

            var offices = new Dictionary<string, IpOffice>(StringComparer.OrdinalIgnoreCase);
            using (var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(reference, "sprk_countryregion_ref.json"))))
            {
                foreach (var row in doc.RootElement.GetProperty("rows").EnumerateArray())
                {
                    var office = IpFilingTypeReader.ParseOffice(ToEntity("sprk_countryregion_ref", row, "sprk_countryregion_refid", callerForm: false));
                    offices[office.Code] = office;
                }
            }

            // Offices the worked examples use that the seed does not hold (task 016 notes, "Open issue found"): the fixtures' own test
            // offices (kind national, with their flags), and the PCT scale file's national offices, taken as PCT offices.
            foreach (var file in Directory.GetFiles(Path.Combine(root, "tests", "fixtures", "ip-module"), "*.json"))
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(file));
                if (doc.RootElement.TryGetProperty("testOffices", out var testOffices))
                {
                    foreach (var test in testOffices.EnumerateArray())
                    {
                        var code = test.GetProperty("code").GetString()!;
                        offices.TryAdd(code, new IpOffice(IdOf(code), code, IpOffice.NationalKind, false, false,
                            Flag(test, "madrid"), Flag(test, "hague"), false));
                    }
                }

                if (doc.RootElement.TryGetProperty("offices", out var used))
                {
                    foreach (var code in used.EnumerateArray().Select(o => o.GetString()!))
                        offices.TryAdd(code, new IpOffice(IdOf(code), code, IpOffice.NationalKind, true, false, false, false, false));
                }
            }

            return new World(root, filingTypes, offices);
        }

        public static Guid IdOf(string text) => new(MD5.HashData(Encoding.UTF8.GetBytes(text)));

        private static bool Flag(JsonElement element, string name) =>
            element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;

        /// <summary>A reference row as an <see cref="Entity"/>: the caller's text form (numbers and flags as text) or the SDK's typed form.</summary>
        public static Entity ToEntity(string table, JsonElement row, string idColumn, bool callerForm)
        {
            var entity = new Entity(table, Guid.Parse(row.GetProperty(idColumn).GetString()!));
            foreach (var property in row.EnumerateObject().Where(p => p.Name != idColumn))
            {
                entity[property.Name] = property.Value.ValueKind switch
                {
                    JsonValueKind.String => property.Value.GetString(),
                    JsonValueKind.Number => callerForm ? property.Value.GetRawText() : new OptionSetValue(property.Value.GetInt32()),
                    JsonValueKind.True => callerForm ? "true" : true,
                    JsonValueKind.False => callerForm ? "false" : false,
                    _ => null,
                };
            }

            return entity;
        }

        private static string FindRoot()
        {
            for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            {
                if (Directory.Exists(Path.Combine(dir.FullName, "tests", "fixtures", "ip-module"))
                    && Directory.Exists(Path.Combine(dir.FullName, "scripts", "seed-data", "reference")))
                {
                    return dir.FullName;
                }
            }

            throw new DirectoryNotFoundException("tests/fixtures/ip-module not found above " + AppContext.BaseDirectory);
        }
    }

    /// <summary>One fixture file (or one negative case): its rights, links and the worked-example facts as the rules take them.</summary>
    private sealed class FixtureContext
    {
        private readonly World _world;
        private readonly JsonElement _file;

        public FixtureContext(World world, JsonElement file)
        {
            _world = world;
            _file = file;
        }

        public IpClassificationRules.Input InputOf(JsonElement right, JsonElement rights)
        {
            var filingType = _world.FilingTypes[right.GetProperty("filingType").GetString()!];
            var office = _world.Office(right.GetProperty("office").GetString()!);

            IpClassificationRules.ParentInput? parent = null;
            var parentKey = right.TryGetProperty("parent", out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() : null;
            if (parentKey is not null)
            {
                var parentRight = rights.EnumerateArray().Single(r => r.GetProperty("key").GetString() == parentKey);
                parent = new IpClassificationRules.ParentInput(parentRight.GetProperty("filingType").GetString(),
                    _world.Office(parentRight.GetProperty("office").GetString()!).Id);
            }

            var links = _file.TryGetProperty("links", out var all)
                ? all.EnumerateArray().Where(l => l.GetProperty("from").GetString() == right.GetProperty("key").GetString())
                    .Select(l => l.GetProperty("type").GetString()!).ToArray()
                : [];
            var facts = right.GetProperty("facts").EnumerateObject().Where(f => f.Value.ValueKind != JsonValueKind.Null).Select(f => f.Name).ToArray();

            return new IpClassificationRules.Input(filingType, office, IpTypes[right.GetProperty("ipType").GetString()!], parentKey is not null,
                parent, right.GetProperty("expectedLifecycle").GetString() == "Planned", links, facts, _world.FilingTypes.Values.ToList());
        }
    }

    /// <summary>
    /// A small world a row names, behind a plain reader delegate: the seeded filing types and offices, stages and parent rights added on
    /// demand. <paramref name="typedValues"/> picks the reader's form: the caller's text form, or the SDK's typed values.
    /// </summary>
    private sealed class Scene
    {
        private readonly World _world;
        private readonly bool _typed;
        private readonly Dictionary<Guid, Entity> _rows = new();

        public Scene(World world, bool typedValues)
        {
            _world = world;
            _typed = typedValues;
            foreach (var (_, (row, parsed)) in world.FilingTypeRows)
                _rows[parsed.Id] = Rebuild(row);
            foreach (var office in world.Offices.Values)
                _rows[office.Id] = OfficeRow(office);
            SiblingsReader = DefaultSiblings;
        }

        public InvoiceFamilyCoreRecordGuard.RecordLookup Reader => (table, id, _, _) =>
            Task.FromResult<Entity?>(_rows.TryGetValue(id, out var row) && row.LogicalName == table ? Clone(row) : null);

        public InvoiceFamilyCoreRecordGuard.RecordLookup Counting(List<string> reads) => async (table, id, columns, ct) =>
        {
            reads.Add(table);
            return await Reader(table, id, columns, ct);
        };

        /// <summary>
        /// The list read the rule uses for a generic filing type: the scene's filing types with the asked IP type, route and kind and a
        /// code that is not generic. Replace it (before <see cref="Right"/>) to script a failed read.
        /// </summary>
        public IpFilingTypeReader.FilingTypeSiblings? SiblingsReader { get; set; }

        private IpFilingTypeReader.FilingTypeSiblings DefaultSiblings => (ipType, route, kind, _) =>
            Task.FromResult<IReadOnlyList<Entity>?>(_rows.Values
                .Where(r => r.LogicalName == IpIdentity.FilingTypeTable && NumberIn(r, "sprk_iptype") == ipType && NumberIn(r, "sprk_route") == route
                            && NumberIn(r, "sprk_filingkind") == kind && !((string?)r["sprk_code"] ?? "").StartsWith("XX-", StringComparison.OrdinalIgnoreCase))
                .Select(Clone).ToList());

        private static long? NumberIn(Entity row, string column) => row.Attributes.TryGetValue(column, out var value)
            ? value switch
            {
                OptionSetValue option => option.Value,
                string text when long.TryParse(text, out var parsed) => parsed,
                _ => null,
            }
            : null;

        public Guid FilingTypeId(string code) => _world.FilingTypes[code].Id;

        public Guid OfficeId(string code) => _world.Office(code).Id;

        public void Replace(Guid id, Func<Entity, Entity> change) => _rows[id] = change(_rows[id]);

        public void Remove(Guid id) => _rows.Remove(id);

        /// <summary>A stage row (the lifecycle: Planned = 659490000, Pending = 659490001).</summary>
        public Guid Stage(bool planned)
        {
            var id = Guid.NewGuid();
            var row = new Entity(IpFilingTypeReader.StageTable, id);
            row["sprk_lifecycle"] = Number(planned ? 659490000 : 659490001);
            _rows[id] = row;
            return id;
        }

        /// <summary>A parent right row: its filing type and office as lookups.</summary>
        public Guid ParentRight(string filingType, string office)
        {
            var id = Guid.NewGuid();
            var row = new Entity(IpFamilyInvariant.RightTable, id);
            if (_typed)
            {
                row[IpIdentity.FilingTypeColumn] = new EntityReference(IpIdentity.FilingTypeTable, FilingTypeId(filingType));
                row[IpIdentity.OfficeColumn] = new EntityReference(IpFilingTypeReader.OfficeTable, OfficeId(office));
            }
            else
            {
                row[IpFilingTypeReader.LookupSelect(IpIdentity.FilingTypeColumn)] = FilingTypeId(filingType).ToString("D");
                row[IpFilingTypeReader.LookupSelect(IpIdentity.OfficeColumn)] = OfficeId(office).ToString("D");
            }

            _rows[id] = row;
            return id;
        }

        public IpRuleRow Right(string filingType, string office, long ipType, Guid? parent = null, Guid? stage = null, bool facts = false)
        {
            var values = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
            {
                ["sprk_name"] = "Widget",
                [IpIdentity.FilingTypeColumn] = FilingTypeId(filingType),
                [IpIdentity.OfficeColumn] = OfficeId(office),
                [IpIdentity.IpTypeColumn] = ipType,
            };
            if (parent is { } p)
                values[IpClassificationRules.ParentColumn] = p;
            if (stage is { } s)
                values[IpClassificationRules.StageColumn] = s;
            if (facts)
                values["sprk_entitysize"] = 100000001L;
            return new IpRuleRow(IpFamilyInvariant.RightTable, values) { FilingTypeSiblings = SiblingsReader };
        }

        private object Number(int value) => _typed ? new OptionSetValue(value) : value.ToString(System.Globalization.CultureInfo.InvariantCulture);

        private Entity Rebuild(Entity source)
        {
            var row = new Entity(source.LogicalName, source.Id);
            foreach (var (key, value) in source.Attributes)
            {
                row[key] = value switch
                {
                    OptionSetValue option when !_typed => option.Value.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    bool flag when !_typed => flag ? "true" : "false",
                    _ => value,
                };
            }

            return row;
        }

        private Entity OfficeRow(IpOffice office)
        {
            var row = new Entity(IpFilingTypeReader.OfficeTable, office.Id);
            row["sprk_st3code"] = office.Code;
            row["sprk_officekind"] = Number((int)office.Kind);
            row["sprk_treatypct"] = Flag(office.Pct);
            row["sprk_treatyepc"] = Flag(office.Epc);
            row["sprk_treatymadrid"] = Flag(office.Madrid);
            row["sprk_treatyhague"] = Flag(office.Hague);
            row["sprk_treatyeu"] = Flag(office.Eu);
            return row;
        }

        private object Flag(bool value) => _typed ? value : value ? "true" : "false";

        private static Entity Clone(Entity row)
        {
            var copy = new Entity(row.LogicalName, row.Id);
            foreach (var (key, value) in row.Attributes)
                copy[key] = value;
            return copy;
        }
    }
}
