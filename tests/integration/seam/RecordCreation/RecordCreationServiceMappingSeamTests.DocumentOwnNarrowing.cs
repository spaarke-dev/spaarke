using System.Globalization;
using System.Text.Json;
using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.RecordCreation;
using Xunit;

namespace Sprk.Bff.Api.Tests.Seam.RecordCreation;

/// <summary>
/// #4315 (round 87; uac-r2's condition 2026-12-15) — a new document's own Access Permission, through the REAL service: a Limited
/// or Restricted the CALLER sends is recorded as the document's own narrowing, even when it equals what its filing parent gives,
/// so it stays the floor when the parent later loosens. A value this request's field mapping filled, unchanged, is inherited and
/// follows the parent. The caller never names the record itself. Only the create is decided here: no stored row is rewritten.
/// </summary>
/// <remarks>
/// "Later loosens" is the one document decision the refresh and the reconciler run
/// (<see cref="InheritedAccessPermission.DecideDocument"/>), asked with the record the create wrote and the parent at Standard.
/// </remarks>
public sealed partial class RecordCreationServiceMappingSeamTests
{
    private static IReadOnlyCollection<(string Table, Guid Id)> UnderTheRestrictedMatter => [("sprk_matter", RestrictedMatter)];

    /// <summary>The access record the one create wrote, parsed.</summary>
    private AccessInheritance TheCreatedRecord()
    {
        var fields = _creates.Should().ContainSingle().Subject.Fields;
        var text = fields.Should().ContainKey(AccessInheritance.Column).WhoseValue.Should().BeOfType<string>().Subject;
        var (record, unreadable) = AccessInheritance.Parse(text);
        unreadable.Should().BeFalse();
        return record!;
    }

    /// <summary>What the document holds once its parent loosens to Standard, from the value and record the create wrote.</summary>
    private static int? AfterTheParentLoosens(int stored, AccessInheritance record) =>
        InheritedAccessPermission.DecideDocument(
            stored, record.Serialize(), UnderTheRestrictedMatter, InheritedAccessPermission.Standard).Target;

    private RecordCreationRequest ADocumentUnderTheRestrictedMatter(int? ownLevel, bool mapping = true)
    {
        var body = new Dictionary<string, object?>
        {
            ["sprk_documentname"] = "Brief.docx",
            ["sprk_Matter@odata.bind"] = $"/sprk_matters({RestrictedMatter:D})",
        };
        if (ownLevel is { } level)
            body[InheritedAccessPermission.Column] = level;
        return Request("sprk_document", body, mapping);
    }

    // ── Must fire: the caller's own value is its own ─────────────────────────────────────────────────────────────────

    [Fact]
    public async Task OwnNarrowing_ACallersRestricted_UnderARestrictedMatter_IsRecordedAsItsOwn_AndStaysWhenTheMatterLoosens()
    {
        TheRestrictedMatter();

        var outcome = await Service().CreateAsync(
            ADocumentUnderTheRestrictedMatter(InheritedAccessPermission.Restricted), AsCaller(), CancellationToken.None);

        outcome.Succeeded.Should().BeTrue(outcome.Refusal?.Detail);
        var record = TheCreatedRecord();
        record.OwnPermission.Should().Be(InheritedAccessPermission.Restricted,
            "the caller chose Restricted; equal to the parent's value, it is still the document's own");
        record.FloorPermission.Should().Be(InheritedAccessPermission.Restricted, "the record holds what the parent gave");
        AfterTheParentLoosens(InheritedAccessPermission.Restricted, record).Should().Be(InheritedAccessPermission.Restricted,
            "an own narrowing is never widened (round 87)");
    }

    [Fact]
    public async Task OwnNarrowing_ACallersRestricted_EqualToTheParent_StaysItsOwn_EvenWhereAMappingRuleWouldFillTheSameValue()
    {
        // uac-r2's condition: a value that arrives in the payload is the caller's (a wizard pre-fill the user kept included),
        // so it is own. Mapping is fill-only, so the rule fills nothing here.
        TheRestrictedMatter();
        Profile("sprk_matter", "sprk_document", Rule("sprk_accesspermission", "sprk_accesspermission", OptionSet));

        var outcome = await Service().CreateAsync(
            ADocumentUnderTheRestrictedMatter(InheritedAccessPermission.Restricted), AsCaller(), CancellationToken.None);

        outcome.Succeeded.Should().BeTrue(outcome.Refusal?.Detail);
        TheCreatedRecord().OwnPermission.Should().Be(InheritedAccessPermission.Restricted);
    }

    [Fact]
    public async Task OwnNarrowing_ACallersLimited_UnderARestrictedMatter_IsRecordedAsItsOwn_AndTheDocumentEndsLimitedWhenTheMatterLoosens()
    {
        TheRestrictedMatter();

        var outcome = await Service().CreateAsync(
            ADocumentUnderTheRestrictedMatter(InheritedAccessPermission.Limited), AsCaller(), CancellationToken.None);

        outcome.Succeeded.Should().BeTrue(outcome.Refusal?.Detail);
        var fields = _creates.Should().ContainSingle().Subject.Fields;
        ServerInt(fields, InheritedAccessPermission.Column).Should().Be(InheritedAccessPermission.Restricted,
            "max(own, what the parent gives)");
        var record = TheCreatedRecord();
        record.OwnPermission.Should().Be(InheritedAccessPermission.Limited);
        AfterTheParentLoosens(InheritedAccessPermission.Restricted, record).Should().Be(InheritedAccessPermission.Limited);
    }

    // ── Must not fire: no own value, or a value the server's mapping filled ──────────────────────────────────────────

    [Fact]
    public async Task OwnNarrowing_Control_NoOwnValue_UnderARestrictedMatter_IsInherited_AndFollowsTheMatterToStandard()
    {
        TheRestrictedMatter();

        var outcome = await Service().CreateAsync(ADocumentUnderTheRestrictedMatter(null), AsCaller(), CancellationToken.None);

        outcome.Succeeded.Should().BeTrue(outcome.Refusal?.Detail);
        var record = TheCreatedRecord();
        record.OwnPermission.Should().BeNull();
        AfterTheParentLoosens(InheritedAccessPermission.Restricted, record).Should().Be(InheritedAccessPermission.Standard);
    }

    [Fact]
    public async Task OwnNarrowing_AStandardTheCallerSends_IsNoNarrowing_AndFollowsTheMatter()
    {
        TheRestrictedMatter();

        var outcome = await Service().CreateAsync(
            ADocumentUnderTheRestrictedMatter(InheritedAccessPermission.Standard), AsCaller(), CancellationToken.None);

        outcome.Succeeded.Should().BeTrue(outcome.Refusal?.Detail);
        var record = TheCreatedRecord();
        record.OwnPermission.Should().BeNull("Standard narrows nothing");
        AfterTheParentLoosens(InheritedAccessPermission.Restricted, record).Should().Be(InheritedAccessPermission.Standard);
    }

    [Fact]
    public async Task OwnNarrowing_ARestrictedTheServersMappingCopiedFromTheMatter_IsInherited_AndFollowsTheMatterToStandard()
    {
        TheRestrictedMatter();
        Profile("sprk_matter", "sprk_document", Rule("sprk_accesspermission", "sprk_accesspermission", OptionSet));

        var outcome = await Service().CreateAsync(ADocumentUnderTheRestrictedMatter(null), AsCaller(), CancellationToken.None);

        outcome.Succeeded.Should().BeTrue(outcome.Refusal?.Detail);
        var fields = _creates.Should().ContainSingle().Subject.Fields;
        // The rule's value is the item's (a JSON value); a value the create decided itself would be bound as a number instead.
        ((JsonElement)fields[InheritedAccessPermission.Column]!).GetInt32().Should().Be(InheritedAccessPermission.Restricted,
            "the rule filled the column (the case under test)");
        var record = TheCreatedRecord();
        record.OwnPermission.Should().BeNull("a value the server's own mapping filled is inherited, not the caller's choice");
        AfterTheParentLoosens(InheritedAccessPermission.Restricted, record).Should().Be(InheritedAccessPermission.Standard);
    }

    // ── uac-r2's ruling: only a Copy rule from the filing parent is inherited ───────────────────────────────────────────

    [Fact]
    public async Task OwnNarrowing_ARestrictedADefaultRuleSets_IsTheDocumentsOwn()
    {
        TheRestrictedMatter();
        Profile("sprk_matter", "sprk_document",
            Rule(null, "sprk_accesspermission", OptionSet, Default, InheritedAccessPermission.Restricted.ToString(CultureInfo.InvariantCulture)));

        var outcome = await Service().CreateAsync(ADocumentUnderTheRestrictedMatter(null), AsCaller(), CancellationToken.None);

        outcome.Succeeded.Should().BeTrue(outcome.Refusal?.Detail);
        var fields = _creates.Should().ContainSingle().Subject.Fields;
        ((JsonElement)fields[InheritedAccessPermission.Column]!).GetInt32().Should().Be(InheritedAccessPermission.Restricted,
            "the Default rule filled the column (the case under test)");
        TheCreatedRecord().OwnPermission.Should().Be(InheritedAccessPermission.Restricted,
            "a constant is a choice, not what the parent gives, so it holds whatever the parent later becomes");
    }

    [Fact]
    public async Task OwnNarrowing_ARestrictedCopiedFromASourceThatIsNotTheFilingParent_IsTheDocumentsOwn()
    {
        TheRestrictedMatter();
        // The filing parent is Restricted too, so only where the value came from decides own vs inherited.
        _stamps.Set("sprk_matter", OrdinaryMatter, InheritedAccessPermission.Column, new OptionSetValue(InheritedAccessPermission.Restricted));
        Profile("sprk_matter", "sprk_document", Rule("sprk_accesspermission", "sprk_accesspermission", OptionSet));

        var outcome = await Service().CreateAsync(
            Request("sprk_document", new Dictionary<string, object?>
            {
                ["sprk_documentname"] = "Brief.docx",
                ["sprk_Matter@odata.bind"] = $"/sprk_matters({OrdinaryMatter:D})",
            }, mappingSource: ("sprk_matter", RestrictedMatter)), AsCaller(), CancellationToken.None);

        outcome.Succeeded.Should().BeTrue(outcome.Refusal?.Detail);
        var fields = _creates.Should().ContainSingle().Subject.Fields;
        ((JsonElement)fields[InheritedAccessPermission.Column]!).GetInt32().Should().Be(InheritedAccessPermission.Restricted,
            "the Copy rule filled the column from the named source (the case under test)");
        TheCreatedRecord().OwnPermission.Should().Be(InheritedAccessPermission.Restricted,
            "only the filing parent's value is inherited; one copied from any other record is the document's own");
    }

    [Fact]
    public async Task OwnNarrowing_ARestrictedCopiedFromAnotherColumnOfTheFilingParent_IsTheDocumentsOwn()
    {
        // uac-r2 pass 2 (K1): only the parent's own Access Permission, passed down, is inherited.
        TheRestrictedMatter();
        _sources[("sprk_matter", RestrictedMatter)]["sprk_confidentiality"] = new OptionSetValue(InheritedAccessPermission.Restricted);
        Profile("sprk_matter", "sprk_document", Rule("sprk_confidentiality", "sprk_accesspermission", OptionSet));

        var outcome = await Service().CreateAsync(ADocumentUnderTheRestrictedMatter(null), AsCaller(), CancellationToken.None);

        outcome.Succeeded.Should().BeTrue(outcome.Refusal?.Detail);
        var fields = _creates.Should().ContainSingle().Subject.Fields;
        ((JsonElement)fields[InheritedAccessPermission.Column]!).GetInt32().Should().Be(InheritedAccessPermission.Restricted,
            "the Copy rule filled the column from the parent's other column (the case under test)");
        TheCreatedRecord().OwnPermission.Should().Be(InheritedAccessPermission.Restricted);
    }

    [Fact]
    public async Task OwnNarrowing_ARestrictedAnAdapterDefaultSets_IsTheDocumentsOwn()
    {
        TheRestrictedMatter();

        var outcome = await Service().CreateAsync(
            ADocumentUnderTheRestrictedMatter(null) with
            {
                PostMappingDefaults = new Dictionary<string, object?> { [InheritedAccessPermission.Column] = new OptionSetValue(InheritedAccessPermission.Restricted) },
            }, AsCaller(), CancellationToken.None);

        outcome.Succeeded.Should().BeTrue(outcome.Refusal?.Detail);
        var fields = _creates.Should().ContainSingle().Subject.Fields;
        fields[InheritedAccessPermission.Column].Should().BeOfType<JsonElement>(
            "the adapter's default filled the column (the case under test); warnings: "
            + string.Join(" | ", outcome.MappingWarnings.Select(w => $"{w.Code} {w.Column} {w.Detail}")));
        TheCreatedRecord().OwnPermission.Should().Be(InheritedAccessPermission.Restricted, "an adapter's default is the server's choice for the row");
    }

    // ── uac-r2 review F1: a decision that cannot be made keeps the caller's own narrowing ───────────────────────────────

    [Fact]
    public async Task OwnNarrowing_WhenTheParentCannotBeRead_TheCallersRestrictedIsStillRecordedAsItsOwn()
    {
        TheRestrictedMatter();
        _stamps.FailScan("sprk_matter");

        var outcome = await Service().CreateAsync(
            ADocumentUnderTheRestrictedMatter(InheritedAccessPermission.Restricted, mapping: false), AsCaller(), CancellationToken.None);

        outcome.Succeeded.Should().BeTrue(outcome.Refusal?.Detail);
        var fields = _creates.Should().ContainSingle().Subject.Fields;
        ServerInt(fields, InheritedAccessPermission.Column).Should().BeNull("nothing was decided, so the create writes no value of its own");
        TheCreatedRecord().OwnPermission.Should().Be(InheritedAccessPermission.Restricted,
            "the staged record goes into the create, so the refresh and the reconciler keep the value as the document's own");
    }

    [Fact]
    public async Task OwnNarrowing_Control_WhenTheParentCannotBeRead_NoOwnValue_WritesNoRecord()
    {
        TheRestrictedMatter();
        _stamps.FailScan("sprk_matter");

        var outcome = await Service().CreateAsync(
            ADocumentUnderTheRestrictedMatter(null, mapping: false), AsCaller(), CancellationToken.None);

        outcome.Succeeded.Should().BeTrue(outcome.Refusal?.Detail);
        _creates.Should().ContainSingle().Subject.Fields.Should().NotContainKey(AccessInheritance.Column);
    }

    [Fact]
    public async Task OwnNarrowing_WhereThisEnvironmentHasNoRecordColumn_NoRecordIsWritten()
    {
        TheRestrictedMatter();
        _stamps.WithoutColumn("sprk_document", AccessInheritance.Column);
        _stamps.FailScan("sprk_matter");

        var outcome = await Service().CreateAsync(
            ADocumentUnderTheRestrictedMatter(InheritedAccessPermission.Restricted, mapping: false), AsCaller(), CancellationToken.None);

        outcome.Succeeded.Should().BeTrue(outcome.Refusal?.Detail);
        _creates.Should().ContainSingle().Subject.Fields.Should().NotContainKey(AccessInheritance.Column,
            "a column this environment does not have is never written");
    }

    // ── Unchanged: a parentless document, the caller's record, and stored rows ───────────────────────────────────────

    [Fact]
    public async Task OwnNarrowing_AParentlessDocumentsRestricted_IsStillRecordedAsItsOwn()
    {
        TheRestrictedMatter(); // the document's columns in this environment; the document is filed under nothing
        var outcome = await Service().CreateAsync(
            Request("sprk_document", new Dictionary<string, object?>
            {
                ["sprk_documentname"] = "Brief.docx",
                [InheritedAccessPermission.Column] = InheritedAccessPermission.Restricted,
            }, mapping: false), AsCaller(), CancellationToken.None);

        outcome.Succeeded.Should().BeTrue(outcome.Refusal?.Detail);
        var record = TheCreatedRecord();
        record.OwnPermission.Should().Be(InheritedAccessPermission.Restricted);
        record.Parents.Should().BeEmpty();
    }

    [Fact]
    public async Task OwnNarrowing_ACallerWhoNamesTheAccessRecord_IsRefused_AndNothingIsCreated()
    {
        TheRestrictedMatter();
        var body = new Dictionary<string, object?>
        {
            ["sprk_documentname"] = "Brief.docx",
            ["sprk_Matter@odata.bind"] = $"/sprk_matters({RestrictedMatter:D})",
            [InheritedAccessPermission.Column] = InheritedAccessPermission.Restricted,
            [AccessInheritance.Column] = AccessInheritance.OwnNarrowing(InheritedAccessPermission.Restricted).Serialize(),
        };

        var outcome = await Service().CreateAsync(Request("sprk_document", body), AsCaller(), CancellationToken.None);

        outcome.Succeeded.Should().BeFalse();
        outcome.Refusal!.Code.Should().Be(RecordCreationRefusal.BlockedColumnCode,
            "the record is a server-owned column of the document (TableServerOwnedColumns)");
        _creates.Should().BeEmpty();
    }

    [Fact]
    public async Task OwnNarrowing_TheCreate_RewritesNoStoredRow()
    {
        TheRestrictedMatter();

        var outcome = await Service().CreateAsync(
            ADocumentUnderTheRestrictedMatter(InheritedAccessPermission.Restricted), AsCaller(), CancellationToken.None);

        outcome.Succeeded.Should().BeTrue(outcome.Refusal?.Detail);
        var created = _creates.Should().ContainSingle().Subject.Id;
        _stamps.Patches.Should().OnlyContain(p => p.Entity == "sprk_document" && p.Id == created,
            "the fix decides the new row in its own create; the matter and every stored row are left as they are");
    }

    // ── The pure step ───────────────────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(InheritedAccessPermission.Limited, false, true)]
    [InlineData(InheritedAccessPermission.Restricted, false, true)]
    [InlineData(InheritedAccessPermission.Restricted, true, false)]
    [InlineData(InheritedAccessPermission.Standard, false, false)]
    [InlineData(999, false, false)]
    public void OwnNarrowing_TheStagedRecord_IsForACallersLimitedOrRestrictedOnly(int own, bool mapped, bool staged)
    {
        var record = RecordCreationService.OwnNarrowingToStage(own, mapped);

        if (!staged)
        {
            record.Should().BeNull();
            return;
        }

        AccessInheritance.Parse(record).Value!.OwnPermission.Should().Be(own);
    }

    [Fact]
    public void OwnNarrowing_CopiedOnly_LeavesOutAColumnAnyOtherKindOfRuleAlsoTargets()
    {
        var rules = new[]
        {
            Rule("sprk_accesspermission", " SPRK_AccessPermission ", OptionSet),
            Rule("sprk_matterdescription", "sprk_documentdescription", Memo),
            Rule(null, "sprk_documentdescription", Memo, Default, "x"),
            Rule("sprk_location", "sprk_location", Text),
            Rule("sprk_confidentiality", "sprk_level", OptionSet),
        };

        RecordCreationService.CopiedOnly(rules, ["sprk_accesspermission", "sprk_documentdescription", "sprk_level", "sprk_other"])
            .Should().BeEquivalentTo(["sprk_accesspermission"],
                "a Copy of the same column counts (any case and spacing); a column a Default rule also targets, a Copy from "
                + "another column, or a column no rule targets does not");
    }

    // ── The two guards behind the copied-set gate (uac-r2 pass 2, F4-2) ──────────────────────────────────────────────

    private static DataverseWriteItemMapper.MappedItem ItemCarrying(int level) =>
        new(JsonSerializer.Serialize(new Dictionary<string, object> { [InheritedAccessPermission.Column] = level }),
            [InheritedAccessPermission.Column]);

    private static IReadOnlyDictionary<string, JsonElement> Mapped(int level) =>
        new Dictionary<string, JsonElement> { [InheritedAccessPermission.Column] = JsonSerializer.SerializeToElement(level) };

    private static readonly IReadOnlySet<string> Copied =
        new HashSet<string>(StringComparer.OrdinalIgnoreCase) { InheritedAccessPermission.Column };

    private static readonly IReadOnlySet<string> NoColumns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

    [Fact]
    public void OwnNarrowing_Mapped_ACopyFromTheFilingParentStillCarried_IsInherited() =>
        RecordCreationService.OwnAccessPermissionMapped(
            ItemCarrying(InheritedAccessPermission.Restricted), Mapped(InheritedAccessPermission.Restricted), NoColumns, Copied)
            .Should().BeTrue();

    [Fact]
    public void OwnNarrowing_Mapped_AColumnAnAdapterDefaultNowFills_IsOwn_EvenThoughACopyFilledItFirst()
    {
        // The strip removed the copied value and the displaced adapter default filled the column again (DI-024).
        var defaults = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { InheritedAccessPermission.Column };

        RecordCreationService.OwnAccessPermissionMapped(
            ItemCarrying(InheritedAccessPermission.Restricted), Mapped(InheritedAccessPermission.Restricted), defaults, Copied)
            .Should().BeFalse();
    }

    [Fact]
    public void OwnNarrowing_Mapped_AValueThatDiffersFromTheCopy_IsOwn()
    {
        RecordCreationService.OwnAccessPermissionMapped(
            ItemCarrying(InheritedAccessPermission.Limited), Mapped(InheritedAccessPermission.Restricted), NoColumns, Copied)
            .Should().BeFalse();
    }

    [Fact]
    public void OwnNarrowing_Mapped_NotInTheCopiedSet_IsOwn() =>
        RecordCreationService.OwnAccessPermissionMapped(
            ItemCarrying(InheritedAccessPermission.Restricted), Mapped(InheritedAccessPermission.Restricted), NoColumns, NoColumns)
            .Should().BeFalse();

    [Fact]
    public void OwnNarrowing_NoOwnValue_StagesNothing() =>
        RecordCreationService.OwnNarrowingToStage(null, ownMapped: false).Should().BeNull();
}
