using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Microsoft.Xrm.Sdk;
using IpFilingType = Spaarke.Dataverse.Ip.IpFilingType;
using Spaarke.Dataverse.Ip.Registration;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.RecordCreation;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 025 (FR-05, FR-11; design §6): the link rules. They run on the real seeded link types
/// (<c>scripts/seed-data/reference/sprk_iplinktype_ref.json</c>) and filing types and on the shared worked-example fixtures
/// (<c>tests/fixtures/ip-module/</c>). Domain-logic tests (ADR-038): no mocks, no I/O beyond reading the files; the write-path cores run
/// over a plain reader delegate.
/// </summary>
/// <remarks>
/// Scope (one justification line, per the task's acceptance criterion 5): the contract (several priority claims, an outside target, a
/// cross-type link, the normalised outside number) and the named negatives (type not applicable, no or incomplete target, self link, second
/// parent, a required link deleted or retyped); the extra cases are the fail-closed reads (ADR-002), the lock on the rule columns (E1) and
/// the multi-select parsing, because each is a distinct branch of the rule or a security property.
/// </remarks>
public class IpLinkRulesTests
{
    private const long Patent = 659490000;
    private const long UtilityModel = 659490001;
    private const long Design = 659490002;
    private const long Trademark = 659490003;

    private static readonly Dictionary<string, long> IpTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        ["patent"] = Patent,
        ["utilityModel"] = UtilityModel,
        ["design"] = Design,
        ["trademark"] = Trademark,
        ["spc"] = 659490004,
    };

    private static readonly Lazy<World> Seed = new(World.Load);

    // =====================================================================================
    // The contract (acceptance criterion 1): several priority claims, an outside target, a cross-type link
    // =====================================================================================

    [Fact]
    public async Task CheckAsync_EveryLinkOfTheWorkedExamples_IsAdmitted()
    {
        var world = Seed.Value;
        var admitted = 0;
        var outside = 0;
        foreach (var file in Directory.GetFiles(world.FixtureDirectory, "*.json").Where(f => !f.EndsWith("negative-cases.json", StringComparison.Ordinal)))
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(file));
            if (!doc.RootElement.TryGetProperty("links", out var links))
                continue;

            var scene = new Scene(world);
            foreach (var link in links.EnumerateArray())
            {
                var row = scene.LinkOf(doc.RootElement.GetProperty("rights"), link);
                var result = await IpLinkRules.CheckAsync(row, scene.Reader, CancellationToken.None);

                result.Refusal.Should().BeNull("{0}: link {1} is a worked example", Path.GetFileName(file), link.GetProperty("key").GetString());
                admitted++;
                if (link.GetProperty("outside").ValueKind == JsonValueKind.Object)
                {
                    outside++;
                    var expected = link.GetProperty("outside").GetProperty("number").GetProperty("normalised").GetString();
                    result.AdditionalColumns[IpLinkRules.OutsideNumberNormColumn].Should().Be(expected, "the fixture's normalised form is the shared function's");
                }
            }
        }

        admitted.Should().BeGreaterThanOrEqualTo(12, "the worked examples hold 12 links");
        outside.Should().BeGreaterThanOrEqualTo(1, "and one of them is an outside-target priority claim");
    }

    [Fact]
    public async Task CheckAsync_TwoPriorityClaimsOnOneRight_AreBothAdmitted()
    {
        var scene = new Scene(Seed.Value);
        var from = scene.Right(Patent);
        var firstTarget = scene.Right(Patent);
        var secondTarget = scene.Right(Patent);

        (await IpLinkRules.CheckAsync(scene.Link("PRIORITY", from, to: firstTarget), scene.Reader, CancellationToken.None)).Refusal.Should().BeNull();
        (await IpLinkRules.CheckAsync(scene.Link("PRIORITY", from, to: secondTarget), scene.Reader, CancellationToken.None)).Refusal.Should().BeNull();
    }

    [Fact]
    public async Task CheckAsync_AnOutsideTargetPriorityClaim_NeedsNoToRight_AndNormalisesTheNumber()
    {
        var scene = new Scene(Seed.Value);
        var from = scene.Right(Patent);

        var result = await IpLinkRules.CheckAsync(
            scene.Link("PRIORITY", from, outsideNumber: "US 62/123,456", outsideDate: "2024-01-15"), scene.Reader, CancellationToken.None);

        result.Refusal.Should().BeNull();
        result.AdditionalColumns[IpLinkRules.OutsideNumberNormColumn].Should().Be(IpNumberNormalizer.Normalise("US 62/123,456"));
        result.AdditionalColumns[IpLinkRules.OutsideNumberNormColumn].Should().Be("62123456", "the shared function drops the US label and the separators");
    }

    [Fact]
    public async Task CheckAsync_ACrossTypeLink_ADesignClaimingPriorityFromAUtilityModel_IsAdmitted()
    {
        var scene = new Scene(Seed.Value);
        var design = scene.Right(Design);
        var utilityModel = scene.Right(UtilityModel);

        (await IpLinkRules.CheckAsync(scene.Link("PRIORITY", design, to: utilityModel), scene.Reader, CancellationToken.None)).Refusal.Should().BeNull();
        // The to-right's type is never read: the link type applies to the right the link STARTS at.
        var reads = new List<string>();
        await IpLinkRules.CheckAsync(scene.Link("PRIORITY", design, to: utilityModel), scene.Counting(reads), CancellationToken.None);
        reads.Should().Equal(IpFamilyInvariant.RightTable, IpLinkRules.LinkTypeTable);
    }

    [Fact]
    public async Task CheckAsync_ANumberTheCallerSentAsNormalised_IsReplaced_AndNoNumberClearsIt()
    {
        var scene = new Scene(Seed.Value);
        var from = scene.Right(Patent);

        var replaced = await IpLinkRules.CheckAsync(
            scene.Link("PRIORITY", from, outsideNumber: "GB2400001.1", outsideDate: "2023-12-20", extra: (IpLinkRules.OutsideNumberNormColumn, "WRONG")),
            scene.Reader, CancellationToken.None);
        replaced.AdditionalColumns[IpLinkRules.OutsideNumberNormColumn].Should().Be("GB24000011");

        var cleared = await IpLinkRules.CheckAsync(
            scene.Link("PRIORITY", from, to: scene.Right(Patent), extra: (IpLinkRules.OutsideNumberNormColumn, "STALE")), scene.Reader, CancellationToken.None);
        cleared.AdditionalColumns.Should().ContainKey(IpLinkRules.OutsideNumberNormColumn).WhoseValue.Should().BeNull();
    }

    // =====================================================================================
    // Type applicability (acceptance criterion 2)
    // =====================================================================================

    [Theory]
    [InlineData("neg-link-type-not-applicable-tm")]
    [InlineData("neg-link-type-not-applicable-patent")]
    public async Task CheckAsync_ALinkTypeThatDoesNotApplyToTheFromRight_IsRefused_PerTheFixture(string caseKey)
    {
        var world = Seed.Value;
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(world.FixtureDirectory, "negative-cases.json")));
        var testCase = doc.RootElement.GetProperty("cases").EnumerateArray().Single(c => c.GetProperty("key").GetString() == caseKey);
        var input = testCase.GetProperty("input");
        var scene = new Scene(world);

        var link = input.GetProperty("links").EnumerateArray().Single();
        var result = await IpLinkRules.CheckAsync(scene.LinkOf(input.GetProperty("rights"), link), scene.Reader, CancellationToken.None);

        result.Refusal.Should().NotBeNull();
        result.Refusal!.Code.Should().Be(testCase.GetProperty("expectedErrorCode").GetString());
        result.Refusal.IsUndecided.Should().BeFalse("what the row names wrong is a 400");
    }

    [Fact]
    public void ErrorCodes_AreTheOnesTheFixtureNames()
    {
        // The task brief spells the first as ip_linktype_not_applicable; the constant (task 021) and the fixture are ip_link_type_not_applicable.
        IpErrorCodes.LinkTypeNotApplicable.Should().Be("ip_link_type_not_applicable");
        IpErrorCodes.LinkTargetIncomplete.Should().Be("ip_link_target_incomplete");
        IpErrorCodes.SelfLink.Should().Be("ip_self_link");
        IpErrorCodes.SecondParent.Should().Be("ip_second_parent");
    }

    [Fact]
    public async Task CheckAsync_EverySeededLinkType_IsAppliedToItsOwnRightTypesOnly()
    {
        var world = Seed.Value;
        var scene = new Scene(world);
        foreach (var (code, applicable) in world.LinkTypes)
        {
            foreach (var ipType in IpTypes.Values)
            {
                var result = await IpLinkRules.CheckAsync(
                    scene.Link(code, scene.Right(ipType), to: scene.Right(ipType)), scene.Reader, CancellationToken.None);
                if (applicable.Contains(ipType))
                    result.Refusal.Should().BeNull("{0} applies to {1}", code, ipType);
                else
                    result.Refusal!.Code.Should().Be(IpErrorCodes.LinkTypeNotApplicable, "{0} does not apply to {1}", code, ipType);
            }
        }
    }

    [Fact]
    public void ParseApplicable_TakesTheWebApiTextTheSdkCollectionAndASingleOption_AndNothingElse()
    {
        static Entity Row(object? value)
        {
            var e = new Entity(IpLinkRules.LinkTypeTable, Guid.NewGuid());
            e[IpLinkRules.ApplicableTypesColumn] = value;
            return e;
        }

        IpFilingTypeReader.ParseLinkApplicable(Row("659490000,659490003")).Should().Equal(Patent, Trademark);
        IpFilingTypeReader.ParseLinkApplicable(Row("659490002")).Should().Equal(Design);
        IpFilingTypeReader.ParseLinkApplicable(Row(new OptionSetValueCollection([new OptionSetValue(659490001), new OptionSetValue(659490002)])))
            .Should().Equal(UtilityModel, Design);
        IpFilingTypeReader.ParseLinkApplicable(Row(new OptionSetValue(659490003))).Should().Equal(Trademark);

        // A reference-data fault is never "applies to nothing": it is not read.
        IpFilingTypeReader.ParseLinkApplicable(Row(null)).Should().BeNull();
        IpFilingTypeReader.ParseLinkApplicable(Row("")).Should().BeNull();
        IpFilingTypeReader.ParseLinkApplicable(Row("659490000,abc")).Should().BeNull();
        IpFilingTypeReader.ParseLinkApplicable(Row(new OptionSetValueCollection())).Should().BeNull();
        IpFilingTypeReader.ParseLinkApplicable(new Entity(IpLinkRules.LinkTypeTable, Guid.NewGuid())).Should().BeNull("the column is absent");
    }

    // =====================================================================================
    // The target (acceptance criterion 3)
    // =====================================================================================

    [Fact]
    public async Task CheckAsync_ALinkWithNeitherARightNorAnOutsideTarget_IsRefused()
    {
        var scene = new Scene(Seed.Value);
        var from = scene.Right(Patent);

        var result = await IpLinkRules.CheckAsync(scene.Link("PRIORITY", from), scene.Reader, CancellationToken.None);

        result.Refusal!.Code.Should().Be(IpErrorCodes.LinkTargetIncomplete);
        result.Refusal.IsUndecided.Should().BeFalse();
    }

    [Theory]
    [InlineData("no-office", false, "GB2400001.1", "2023-12-20")]
    [InlineData("no-number", true, null, "2023-12-20")]
    [InlineData("separators-only-number", true, " / - ", "2023-12-20")]
    [InlineData("no-date", true, "GB2400001.1", null)]
    [InlineData("date-is-not-a-date", true, "GB2400001.1", "yesterday")]
    public async Task CheckAsync_AnOutsideTargetMissingAnyOfOfficeNumberDate_IsRefused(string label, bool withOffice, string? number, string? date)
    {
        var scene = new Scene(Seed.Value);
        var from = scene.Right(Patent);

        var result = await IpLinkRules.CheckAsync(
            scene.Link("PRIORITY", from, outsideOffice: withOffice, outsideNumber: number, outsideDate: date), scene.Reader, CancellationToken.None);

        result.Refusal.Should().NotBeNull(label);
        result.Refusal!.Code.Should().Be(IpErrorCodes.LinkTargetIncomplete, label);
    }

    [Fact]
    public async Task CheckAsync_ASelfLink_IsRefused_BeforeAnyRead()
    {
        var scene = new Scene(Seed.Value);
        var right = scene.Right(Patent);

        var reads = new List<string>();
        var result = await IpLinkRules.CheckAsync(scene.Link("PRIORITY", right, to: right), scene.Counting(reads), CancellationToken.None);

        result.Refusal!.Code.Should().Be(IpErrorCodes.SelfLink);
        reads.Should().BeEmpty("the shape rules decide before any read");
    }

    [Fact]
    public async Task CheckAsync_ALinkNamingNoFromRightOrNoType_IsRefused_NotAdmitted()
    {
        var scene = new Scene(Seed.Value);
        var target = scene.Right(Patent);

        var noFrom = new IpRuleRow(IpLinkRules.LinkTable, new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
        {
            [IpLinkRules.LinkTypeColumn] = scene.LinkTypeId("PRIORITY"),
            [IpLinkRules.ToRightColumn] = target,
        });
        (await IpLinkRules.CheckAsync(noFrom, scene.Reader, CancellationToken.None)).Refusal!.Code.Should().Be(IpErrorCodes.LinkTargetIncomplete);

        var noType = new IpRuleRow(IpLinkRules.LinkTable, new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
        {
            [IpLinkRules.FromRightColumn] = scene.Right(Patent),
            [IpLinkRules.ToRightColumn] = target,
        });
        (await IpLinkRules.CheckAsync(noType, scene.Reader, CancellationToken.None)).Refusal!.Code.Should().Be(IpErrorCodes.LinkTypeNotApplicable);
    }

    [Fact]
    public async Task CheckAsync_ARowOfAnotherTable_IsAdmitted_WithNoRead()
    {
        var row = new IpRuleRow(IpFamilyInvariant.RightTable, new Dictionary<string, object?>());

        var result = await IpLinkRules.CheckAsync(row, read: null, CancellationToken.None);

        result.Refusal.Should().BeNull();
        result.AdditionalColumns.Should().BeEmpty();
    }

    // =====================================================================================
    // Fail closed (ADR-002)
    // =====================================================================================

    [Fact]
    public async Task CheckAsync_WithNoReader_IsUndecided_NeverAdmitted()
    {
        var scene = new Scene(Seed.Value);
        var link = scene.Link("PRIORITY", scene.Right(Patent), to: scene.Right(Patent));

        var result = await IpLinkRules.CheckAsync(link, read: null, CancellationToken.None);

        result.Refusal!.IsUndecided.Should().BeTrue();
        result.Refusal.Code.Should().Be(IpErrorCodes.CheckFailed);
    }

    [Fact]
    public async Task CheckAsync_ARecordThatDoesNotExist_IsTheUniformNotFound()
    {
        var scene = new Scene(Seed.Value);
        var link = scene.Link("PRIORITY", scene.Right(Patent), to: scene.Right(Patent));
        var missingFrom = link with
        {
            Values = new Dictionary<string, object?>(link.Values, StringComparer.OrdinalIgnoreCase) { [IpLinkRules.FromRightColumn] = Guid.NewGuid() },
        };
        var missingType = link with
        {
            Values = new Dictionary<string, object?>(link.Values, StringComparer.OrdinalIgnoreCase) { [IpLinkRules.LinkTypeColumn] = Guid.NewGuid() },
        };

        (await IpLinkRules.CheckAsync(missingFrom, scene.Reader, CancellationToken.None)).Refusal!.ParentUnavailable.Should().BeTrue();
        (await IpLinkRules.CheckAsync(missingType, scene.Reader, CancellationToken.None)).Refusal!.ParentUnavailable.Should().BeTrue();
    }

    [Fact]
    public async Task CheckAsync_ARightOrTypeTheRulesCannotRead_IsUndecided()
    {
        var scene = new Scene(Seed.Value);
        var from = scene.Right(Patent);
        var link = scene.Link("PRIORITY", from, to: scene.Right(Patent));

        // A caller who may not read the record gets a row with no columns.
        scene.Replace(from, _ => new Entity(IpFamilyInvariant.RightTable, from));
        (await IpLinkRules.CheckAsync(link, scene.Reader, CancellationToken.None)).Refusal!.IsUndecided.Should().BeTrue("no columns at all");

        // A right with no IP type cannot be matched to the link type.
        scene.Replace(from, _ => { var e = new Entity(IpFamilyInvariant.RightTable, from); e[IpIdentity.IpTypeColumn] = null; return e; });
        (await IpLinkRules.CheckAsync(link, scene.Reader, CancellationToken.None)).Refusal!.IsUndecided.Should().BeTrue("no IP type");

        // A link type with no applicable right types is a reference-data fault, never "applies to nothing".
        var fresh = new Scene(Seed.Value);
        var from2 = fresh.Right(Patent);
        var link2 = fresh.Link("PRIORITY", from2, to: fresh.Right(Patent));
        fresh.Replace(fresh.LinkTypeId("PRIORITY"), e => { e[IpLinkRules.ApplicableTypesColumn] = null; return e; });
        var broken = await IpLinkRules.CheckAsync(link2, fresh.Reader, CancellationToken.None);
        broken.Refusal!.IsUndecided.Should().BeTrue();
        broken.Refusal.Code.Should().Be(IpErrorCodes.CheckFailed);
    }

    // =====================================================================================
    // One procedural parent (acceptance criterion 4)
    // =====================================================================================

    [Fact]
    public async Task CheckParentAsync_ABodyThatBindsTheParentToTwoRights_IsRefusedSecondParent_PerTheFixture()
    {
        var item = new DataverseWriteItemMapper.MappedItem("{}", [IpClassificationRules.ParentColumn])
        {
            Lookups =
            [
                new DataverseWriteItemMapper.MappedLookup(IpClassificationRules.ParentColumn, IpFamilyInvariant.RightTable, "sprk_iprights", World.IdOf("p1")),
                new DataverseWriteItemMapper.MappedLookup("SPRK_PARENTRIGHTID", IpFamilyInvariant.RightTable, "sprk_iprights", World.IdOf("p2")),
            ],
        };

        // Through the registered create rule, exactly as the create path runs it.
        var result = await IpLinkRules.ParentRule.Check(new PreWriteRow(null!, IpFamilyInvariant.RightTable, item), CancellationToken.None);

        result.Refusal!.Code.Should().Be(IpErrorCodes.SecondParent);
        result.Refusal.IsUndecided.Should().BeFalse();
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(Seed.Value.FixtureDirectory, "negative-cases.json")));
        doc.RootElement.GetProperty("cases").EnumerateArray().Single(c => c.GetProperty("key").GetString() == "neg-second-parent")
            .GetProperty("expectedErrorCode").GetString().Should().Be(IpErrorCodes.SecondParent);
    }

    [Fact]
    public async Task CheckParentAsync_OneParent_TheSameParentTwice_NoParentAndOtherTables_AreAdmitted()
    {
        var parent = World.IdOf("p1");
        DataverseWriteItemMapper.MappedLookup Bind(Guid id) =>
            new(IpClassificationRules.ParentColumn, IpFamilyInvariant.RightTable, "sprk_iprights", id);

        foreach (var lookups in new DataverseWriteItemMapper.MappedLookup[][] { [Bind(parent)], [Bind(parent), Bind(parent)], [] })
        {
            var item = new DataverseWriteItemMapper.MappedItem("{}", []) { Lookups = lookups };
            (await IpLinkRules.ParentRule.Check(new PreWriteRow(null!, IpFamilyInvariant.RightTable, item), CancellationToken.None)).Refusal
                .Should().BeNull();
        }

        // Another table that binds a column of that name twice is not a right's parent.
        var other = new DataverseWriteItemMapper.MappedItem("{}", []) { Lookups = [Bind(parent), Bind(World.IdOf("p2"))] };
        (await IpLinkRules.ParentRule.Check(new PreWriteRow(null!, "sprk_ipfamily", other), CancellationToken.None)).Refusal.Should().BeNull();

        // A row built by hand names its parent once.
        var byHand = new IpRuleRow(IpFamilyInvariant.RightTable, new Dictionary<string, object?> { [IpClassificationRules.ParentColumn] = parent });
        (await IpLinkRules.CheckParentAsync(byHand, null, CancellationToken.None)).Refusal.Should().BeNull();
    }

    [Fact]
    public void CheckParentChange_ADifferentParentOnARightThatHasOne_IsRefusedUnlessItIsTheExplicitParentChange()
    {
        var stored = World.IdOf("old");
        var other = World.IdOf("new");

        // A payload that sets another parent as a side effect.
        IpLinkRules.CheckParentChange(stored, [other], explicitParentChange: false)!.Code.Should().Be(IpErrorCodes.SecondParent);
        // The explicit parent change replaces the one parent: still one parent.
        IpLinkRules.CheckParentChange(stored, [other], explicitParentChange: true).Should().BeNull();
        // Two parents are never one change, explicit or not.
        IpLinkRules.CheckParentChange(stored, [other, World.IdOf("third")], explicitParentChange: true)!.Code.Should().Be(IpErrorCodes.SecondParent);
        IpLinkRules.CheckParentChange(null, [other, World.IdOf("third")], explicitParentChange: false)!.Code.Should().Be(IpErrorCodes.SecondParent);
        // Naming the stored parent again, a first parent, or none: nothing to refuse.
        IpLinkRules.CheckParentChange(stored, [stored, stored], explicitParentChange: false).Should().BeNull();
        IpLinkRules.CheckParentChange(null, [other], explicitParentChange: false).Should().BeNull();
        IpLinkRules.CheckParentChange(stored, [], explicitParentChange: false).Should().BeNull();
    }

    [Fact]
    public void TheParent_IsOneLookupColumn_AndEveryOtherRelationIsALinkRow()
    {
        // One by construction: the right has ONE parent lookup column and the link table's columns name rights as from/to, never as a parent.
        IpClassificationRules.ParentColumn.Should().Be("sprk_parentrightid");
        IpLinkRules.RuleColumns.Should().NotContain(IpClassificationRules.ParentColumn);
        RecordTableRules.Get("sprk_ipright").PreWriteRules.Should().Contain(IpLinkRules.ParentRule, "the create runs the second-parent refusal");
        IpRightChecks.All.Select(c => c.Rule).Should().Contain(IpLinkRules.ParentRule, "and so does the key-field change");
    }

    // =====================================================================================
    // A required link is not deleted or retyped away (acceptance criterion 7; task 022 DEF-8)
    // =====================================================================================

    [Fact]
    public async Task CheckLinkChangeAsync_DeletingTheLinkTheFilingTypeRequires_IsRefusedWithTheClassificationCode()
    {
        var scene = new Scene(Seed.Value);
        var right = scene.PendingRight("WO-TM-IR");

        var result = await IpLinkRules.CheckLinkChangeAsync(right, ["MADRID_BASIC"], "MADRID_BASIC", replacementCode: null, scene.Reader, CancellationToken.None);

        result.Refusal!.Code.Should().Be(IpErrorCodes.RequiredLinkMissing);
        result.Refusal.Code.Should().Be(IpClassificationRules.RequiredLinks(Seed.Value.FilingTypeRows["WO-TM-IR"].Parsed, isPlanned: false, [])!.Code,
            "the same code the classification gives a right that lacks the link");
        result.Refusal.IsUndecided.Should().BeFalse();
    }

    [Fact]
    public async Task CheckLinkChangeAsync_RetypingTheRequiredLinkToAnotherType_IsRefused_AndToTheSameTypeIsNot()
    {
        var scene = new Scene(Seed.Value);
        var right = scene.PendingRight("WO-TM-IR");

        var retyped = await IpLinkRules.CheckLinkChangeAsync(right, ["MADRID_BASIC"], "MADRID_BASIC", "PRIORITY", scene.Reader, CancellationToken.None);
        retyped.Refusal!.Code.Should().Be(IpErrorCodes.RequiredLinkMissing);

        var sameType = await IpLinkRules.CheckLinkChangeAsync(right, ["MADRID_BASIC"], "MADRID_BASIC", "MADRID_BASIC", scene.Reader, CancellationToken.None);
        sameType.Refusal.Should().BeNull("the right still has its required link");
    }

    [Fact]
    public async Task CheckLinkChangeAsync_ThePositiveControls_AreAdmitted()
    {
        var scene = new Scene(Seed.Value);
        var pending = scene.PendingRight("WO-TM-IR");

        // Another link of the same required type remains.
        (await IpLinkRules.CheckLinkChangeAsync(pending, ["MADRID_BASIC", "MADRID_BASIC"], "MADRID_BASIC", null, scene.Reader, CancellationToken.None))
            .Refusal.Should().BeNull();
        // A link the filing type does not require.
        (await IpLinkRules.CheckLinkChangeAsync(pending, ["MADRID_BASIC", "PRIORITY"], "PRIORITY", null, scene.Reader, CancellationToken.None))
            .Refusal.Should().BeNull();
        // A Planned right is not held to its required links.
        var planned = scene.PlannedRight("WO-TM-IR");
        (await IpLinkRules.CheckLinkChangeAsync(planned, ["MADRID_BASIC"], "MADRID_BASIC", null, scene.Reader, CancellationToken.None))
            .Refusal.Should().BeNull();
        // A filing type that requires no link: nothing to lose, and the stage is never read.
        var reads = new List<string>();
        var free = scene.PendingRight("US-TM-APP");
        (await IpLinkRules.CheckLinkChangeAsync(free, ["PRIORITY"], "PRIORITY", null, scene.Counting(reads), CancellationToken.None)).Refusal.Should().BeNull();
        reads.Should().Equal(IpIdentity.FilingTypeTable);
        // A right that names no filing type has nothing to classify.
        (await IpLinkRules.CheckLinkChangeAsync(new IpRuleRow(IpFamilyInvariant.RightTable, new Dictionary<string, object?>()), ["PRIORITY"],
            "PRIORITY", null, null, CancellationToken.None)).Refusal.Should().BeNull();
    }

    [Fact]
    public async Task CheckLinkChangeAsync_ARequiredLinkTheRightAlreadyLacked_IsNotThisChangesFault()
    {
        var scene = new Scene(Seed.Value);
        var right = scene.PendingRight("WO-TM-IR");

        // The right has no MADRID_BASIC link already (a legacy row); deleting an unrelated link does not refuse the change.
        (await IpLinkRules.CheckLinkChangeAsync(right, ["PRIORITY"], "PRIORITY", null, scene.Reader, CancellationToken.None)).Refusal.Should().BeNull();
    }

    [Fact]
    public async Task CheckLinkChangeAsync_WhenTheFilingTypeOrStageCannotBeRead_IsUndecided_AndAMissingOneIsNotFound()
    {
        var scene = new Scene(Seed.Value);
        var right = scene.PendingRight("WO-TM-IR");

        var noReader = await IpLinkRules.CheckLinkChangeAsync(right, ["MADRID_BASIC"], "MADRID_BASIC", null, read: null, CancellationToken.None);
        noReader.Refusal!.IsUndecided.Should().BeTrue();
        noReader.Refusal.Code.Should().Be(IpErrorCodes.CheckFailed);

        var noStage = right with
        {
            Values = new Dictionary<string, object?>(right.Values, StringComparer.OrdinalIgnoreCase) { [IpClassificationRules.StageColumn] = Guid.NewGuid() },
        };
        (await IpLinkRules.CheckLinkChangeAsync(noStage, ["MADRID_BASIC"], "MADRID_BASIC", null, scene.Reader, CancellationToken.None))
            .Refusal!.ParentUnavailable.Should().BeTrue("a stage that does not exist is the uniform not-found");

        var noFilingType = right with
        {
            Values = new Dictionary<string, object?>(right.Values, StringComparer.OrdinalIgnoreCase) { [IpIdentity.FilingTypeColumn] = Guid.NewGuid() },
        };
        (await IpLinkRules.CheckLinkChangeAsync(noFilingType, ["MADRID_BASIC"], "MADRID_BASIC", null, scene.Reader, CancellationToken.None))
            .Refusal!.ParentUnavailable.Should().BeTrue();
    }

    [Fact]
    public void LinkTypesAfter_RemovesOneLinkOfTheType_AndAddsTheReplacement()
    {
        IpLinkRules.LinkTypesAfter(["A", "B", "A"], "a", null).Should().Equal("B", "A");
        IpLinkRules.LinkTypesAfter(["A", "B"], "A", "C").Should().Equal("B", "C");
        IpLinkRules.LinkTypesAfter(["B"], "A", null).Should().Equal("B");
    }

    // =====================================================================================
    // The lock (E1): the columns the rules decide on are fixed after create
    // =====================================================================================

    [Fact]
    public void Registry_TheLinkRuleColumns_AreFixedAfterCreate_AndTheNameAndClaimedFlagAreNot()
    {
        foreach (var column in IpLinkRules.RuleColumns)
            RecordTableRules.RefuseFixedAfterCreateColumns("sprk_iprightlink", [column]).Should().NotBeNull($"a generic update may not change {column}");
        RecordTableRules.RefuseFixedAfterCreateColumns("sprk_iprightlink", ["sprk_name", "sprk_claimed"]).Should().BeNull();

        RecordTableRules.Get("sprk_iprightlink").PreWriteRules.Should().Equal(IpLinkRules.Rule);
        RecordTableRules.Get("sprk_iprightlink").MappingProtectedColumns.Should().Contain(IpLinkRules.OutsideNumberNormColumn);
        RecordTableRules.Get("sprk_iprightlink").TableServerOwnedColumns.Should().NotContain(IpLinkRules.OutsideNumberNormColumn,
            "a caller's value is replaced, as on a right's derived identity columns, not refused");
    }

    // =====================================================================================
    // Scaffolding
    // =====================================================================================

    /// <summary>The seeded link types and filing types, and the fixture directory.</summary>
    private sealed class World
    {
        private World(string root, Dictionary<string, (Entity Row, IReadOnlyList<long> Applicable)> linkTypes,
            Dictionary<string, (Entity Row, IpFilingType Parsed)> filingTypes)
        {
            Root = root;
            LinkTypeRows = linkTypes;
            LinkTypes = linkTypes.ToDictionary(l => l.Key, l => l.Value.Applicable, StringComparer.OrdinalIgnoreCase);
            FilingTypeRows = filingTypes;
        }

        public string Root { get; }
        public string FixtureDirectory => Path.Combine(Root, "tests", "fixtures", "ip-module");
        public Dictionary<string, (Entity Row, IReadOnlyList<long> Applicable)> LinkTypeRows { get; }
        public Dictionary<string, IReadOnlyList<long>> LinkTypes { get; }
        public Dictionary<string, (Entity Row, IpFilingType Parsed)> FilingTypeRows { get; }

        public static Guid IdOf(string text) => new(MD5.HashData(Encoding.UTF8.GetBytes(text)));

        public static World Load()
        {
            var root = FindRoot();
            var reference = Path.Combine(root, "scripts", "seed-data", "reference");

            var linkTypes = new Dictionary<string, (Entity, IReadOnlyList<long>)>(StringComparer.OrdinalIgnoreCase);
            using (var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(reference, "sprk_iplinktype_ref.json"))))
            {
                foreach (var row in doc.RootElement.GetProperty("rows").EnumerateArray())
                {
                    var entity = ToEntity("sprk_iplinktype_ref", row, "sprk_iplinktype_refid");
                    var applicable = IpFilingTypeReader.ParseLinkApplicable(entity) ?? throw new InvalidOperationException("a seed link type with no applicable types");
                    linkTypes[(string)entity["sprk_code"]] = (entity, applicable);
                }
            }

            var filingTypes = new Dictionary<string, (Entity, IpFilingType)>(StringComparer.OrdinalIgnoreCase);
            using (var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(reference, "sprk_ipfilingtype_ref.json"))))
            {
                foreach (var row in doc.RootElement.GetProperty("rows").EnumerateArray())
                {
                    var entity = ToEntity("sprk_ipfilingtype_ref", row, "sprk_ipfilingtype_refid");
                    var parsed = IpFilingTypeReader.ParseFilingType(entity) ?? throw new InvalidOperationException("an unparsable seed filing type");
                    filingTypes[parsed.Code] = (entity, parsed);
                }
            }

            return new World(root, linkTypes, filingTypes);
        }

        /// <summary>A reference row as an <see cref="Entity"/> in the caller reader's text form (numbers and flags as text).</summary>
        private static Entity ToEntity(string table, JsonElement row, string idColumn)
        {
            var entity = new Entity(table, Guid.Parse(row.GetProperty(idColumn).GetString()!));
            foreach (var property in row.EnumerateObject().Where(p => p.Name != idColumn))
            {
                entity[property.Name] = property.Value.ValueKind switch
                {
                    JsonValueKind.String => property.Value.GetString(),
                    JsonValueKind.Number => property.Value.GetRawText(),
                    JsonValueKind.True => "true",
                    JsonValueKind.False => "false",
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

    /// <summary>A small world a row names, behind a plain reader delegate: rights added on demand, and the seeded link and filing types.</summary>
    private sealed class Scene
    {
        private readonly World _world;
        private readonly Dictionary<Guid, Entity> _rows = new();
        private readonly Dictionary<string, Guid> _rightsByKey = new();
        private readonly Guid _outsideOffice = Guid.NewGuid();

        public Scene(World world)
        {
            _world = world;
            foreach (var (_, (row, _)) in world.LinkTypeRows)
                _rows[row.Id] = Clone(row);
            foreach (var (_, (row, _)) in world.FilingTypeRows)
                _rows[row.Id] = Clone(row);
        }

        public InvoiceFamilyCoreRecordGuard.RecordLookup Reader => (table, id, _, _) =>
            Task.FromResult<Entity?>(_rows.TryGetValue(id, out var row) && row.LogicalName == table ? Clone(row) : null);

        public InvoiceFamilyCoreRecordGuard.RecordLookup Counting(List<string> reads) => async (table, id, columns, ct) =>
        {
            reads.Add(table);
            return await Reader(table, id, columns, ct);
        };

        public void Replace(Guid id, Func<Entity, Entity> change) => _rows[id] = change(_rows[id]);

        public Guid LinkTypeId(string code) => _world.LinkTypeRows[code].Row.Id;

        /// <summary>A right the reader can return: its IP type as the caller reader's text.</summary>
        public Guid Right(long ipType)
        {
            var id = Guid.NewGuid();
            var row = new Entity(IpFamilyInvariant.RightTable, id);
            row[IpIdentity.IpTypeColumn] = ipType.ToString(System.Globalization.CultureInfo.InvariantCulture);
            _rows[id] = row;
            return id;
        }

        /// <summary>The link row a caller's create names (ids as lookups, the outside columns as text).</summary>
        public IpRuleRow Link(
            string typeCode, Guid from, Guid? to = null, bool outsideOffice = true, string? outsideNumber = null, string? outsideDate = null,
            (string Column, object? Value)? extra = null)
        {
            var values = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
            {
                [IpLinkRules.FromRightColumn] = from,
                [IpLinkRules.LinkTypeColumn] = LinkTypeId(typeCode),
            };
            if (to is { } target)
                values[IpLinkRules.ToRightColumn] = target;
            if (outsideNumber is not null || outsideDate is not null)
            {
                if (outsideOffice)
                    values[IpLinkRules.OutsideOfficeColumn] = _outsideOffice;
                if (outsideNumber is not null)
                    values[IpLinkRules.OutsideNumberColumn] = outsideNumber;
                if (outsideDate is not null)
                    values[IpLinkRules.OutsideDateColumn] = outsideDate;
            }

            if (extra is { } e)
                values[e.Column] = e.Value;
            return new IpRuleRow(IpLinkRules.LinkTable, values);
        }

        /// <summary>The link row of a fixture link: its rights are made on first use, by key and IP type.</summary>
        public IpRuleRow LinkOf(JsonElement rights, JsonElement link)
        {
            Guid RightOf(string key)
            {
                if (_rightsByKey.TryGetValue(key, out var existing))
                    return existing;
                var right = rights.EnumerateArray().Single(r => r.GetProperty("key").GetString() == key);
                return _rightsByKey[key] = Right(IpTypes[right.GetProperty("ipType").GetString()!]);
            }

            var from = RightOf(link.GetProperty("from").GetString()!);
            var type = link.GetProperty("type").GetString()!;
            if (link.GetProperty("to").ValueKind == JsonValueKind.String)
                return Link(type, from, to: RightOf(link.GetProperty("to").GetString()!));

            var outside = link.GetProperty("outside");
            return Link(type, from, outsideNumber: outside.GetProperty("number").GetProperty("printed").GetString(),
                outsideDate: outside.GetProperty("date").GetString());
        }

        /// <summary>A stored right of <paramref name="filingType"/> as a row (filing type and stage lookups), past Planned.</summary>
        public IpRuleRow PendingRight(string filingType) => StoredRight(filingType, planned: false);

        /// <summary>A stored right of <paramref name="filingType"/> as a row, at a Planned stage.</summary>
        public IpRuleRow PlannedRight(string filingType) => StoredRight(filingType, planned: true);

        private IpRuleRow StoredRight(string filingType, bool planned)
        {
            var stage = Guid.NewGuid();
            var stageRow = new Entity(IpFilingTypeReader.StageTable, stage);
            stageRow["sprk_lifecycle"] = (planned ? 659490000 : 659490001).ToString(System.Globalization.CultureInfo.InvariantCulture);
            _rows[stage] = stageRow;
            return new IpRuleRow(IpFamilyInvariant.RightTable, new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
            {
                [IpIdentity.FilingTypeColumn] = _world.FilingTypeRows[filingType].Parsed.Id,
                [IpClassificationRules.StageColumn] = stage,
            });
        }

        private static Entity Clone(Entity row)
        {
            var copy = new Entity(row.LogicalName, row.Id);
            foreach (var (key, value) in row.Attributes)
                copy[key] = value;
            return copy;
        }
    }
}
