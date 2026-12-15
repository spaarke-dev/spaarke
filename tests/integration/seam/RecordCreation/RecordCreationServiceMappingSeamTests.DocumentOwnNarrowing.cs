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
        fields.Should().ContainKey(InheritedAccessPermission.Column, "the rule filled the column (the case under test)");
        var record = TheCreatedRecord();
        record.OwnPermission.Should().BeNull("a value the server's own mapping filled is inherited, not the caller's choice");
        AfterTheParentLoosens(InheritedAccessPermission.Restricted, record).Should().Be(InheritedAccessPermission.Standard);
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
    public void OwnNarrowing_NoOwnValue_StagesNothing() =>
        RecordCreationService.OwnNarrowingToStage(null, ownMapped: false).Should().BeNull();
}
