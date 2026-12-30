using FluentAssertions;
using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.RecordCreation;
using Xunit;

namespace Sprk.Bff.Api.Tests.Seam.RecordCreation;

/// <summary>
/// #4311 follow-up (uac-r2): the #4315 rule for a new COMMUNICATION, through the REAL service. #4311 made
/// <c>sprk_communication</c> record its own narrowing (<see cref="InheritedAccessPermission.RecordsOwnNarrowing"/>), so a Limited or
/// Restricted the caller sends on create is the message's own, and stays the floor when its filing parent later loosens. With no
/// value of its own the message inherits and follows its parent. Only the create is decided here.
/// </summary>
public sealed partial class RecordCreationServiceMappingSeamTests
{
    private RecordCreationRequest ACommunicationUnderTheRestrictedMatter(int? ownLevel)
    {
        // The environment has the record column on sprk_communication (Set-AccessInheritanceSchema.ps1 -Apply, #4311).
        _stamps.WithColumn("sprk_communication", AccessInheritance.Column);
        _user.Columns["sprk_communication"] = new()
        {
            ["sprk_subject"] = ("String", true),
            ["sprk_regardingmatter"] = ("Lookup", true),
        };
        var body = new Dictionary<string, object?>
        {
            ["sprk_subject"] = "Status",
            ["sprk_RegardingMatter@odata.bind"] = $"/sprk_matters({RestrictedMatter:D})",
        };
        if (ownLevel is { } level)
            body[InheritedAccessPermission.Column] = level;
        return Request("sprk_communication", body);
    }

    [Fact]
    public void CommunicationOwnNarrowing_TheTableRecordsItsOwnNarrowing()
    {
        InheritedAccessPermission.RecordsOwnNarrowing("sprk_communication").Should().BeTrue(
            "#4311: a communication keeps a hand-set narrowing, so the #4315 create rule covers it");
    }

    [Fact]
    public async Task CommunicationOwnNarrowing_ACallersRestricted_UnderARestrictedMatter_IsItsOwn_AndStaysWhenTheMatterLoosens()
    {
        TheRestrictedMatter();

        var outcome = await Service().CreateAsync(
            ACommunicationUnderTheRestrictedMatter(InheritedAccessPermission.Restricted), AsCaller(), CancellationToken.None);

        outcome.Succeeded.Should().BeTrue(outcome.Refusal?.Detail);
        var record = TheCreatedRecord();
        record.OwnPermission.Should().Be(InheritedAccessPermission.Restricted,
            "the caller chose Restricted; equal to the parent's value, it is still the message's own");
        AfterTheParentLoosens(InheritedAccessPermission.Restricted, record).Should().Be(InheritedAccessPermission.Restricted,
            "an own narrowing is never widened");
    }

    [Fact]
    public async Task CommunicationOwnNarrowing_ACallersLimited_UnderARestrictedMatter_IsStoredRestricted_AndEndsLimitedWhenTheMatterLoosens()
    {
        TheRestrictedMatter();

        var outcome = await Service().CreateAsync(
            ACommunicationUnderTheRestrictedMatter(InheritedAccessPermission.Limited), AsCaller(), CancellationToken.None);

        outcome.Succeeded.Should().BeTrue(outcome.Refusal?.Detail);
        var fields = _creates.Should().ContainSingle().Subject.Fields;
        ServerInt(fields, InheritedAccessPermission.Column).Should().Be(InheritedAccessPermission.Restricted,
            "max(own, what the parent gives)");
        var record = TheCreatedRecord();
        record.OwnPermission.Should().Be(InheritedAccessPermission.Limited);
        AfterTheParentLoosens(InheritedAccessPermission.Restricted, record).Should().Be(InheritedAccessPermission.Limited);
    }

    [Fact]
    public async Task CommunicationOwnNarrowing_Control_NoOwnValue_IsInherited_AndFollowsTheMatterToStandard()
    {
        TheRestrictedMatter();

        var outcome = await Service().CreateAsync(ACommunicationUnderTheRestrictedMatter(null), AsCaller(), CancellationToken.None);

        outcome.Succeeded.Should().BeTrue(outcome.Refusal?.Detail);
        var record = TheCreatedRecord();
        record.OwnPermission.Should().BeNull();
        AfterTheParentLoosens(InheritedAccessPermission.Restricted, record).Should().Be(InheritedAccessPermission.Standard);
    }
}
