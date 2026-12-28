using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Ip;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Tests.Shared.Ip;
using Xunit;

namespace Sprk.Bff.Api.Tests.Auth.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 036, uac-r2 conditions §1 and §3c (<c>notes/engine-identity-uac-r2-conditions-2026-12.md</c>): the family-wizard
/// preview reads everything as the caller, so a record the caller cannot read (a walled right, party row or link) is ABSENT from it: not
/// listed, not counted, not hinted at. Each case runs the same family twice, as an insider who can read everything and as an outsider
/// behind the wall (the caller's Dataverse client leaves the walled rows out, as Dataverse does), and the outsider's preview must be the
/// insider's minus the walled items.
/// </summary>
/// <remarks>
/// Scope (one justification line, per the task's test-scope criterion): the two stated access criteria, each with its must-fire (insider sees
/// the item) and must-not-fire (outsider does not, and nothing in the answer names it) halves.
/// </remarks>
public class IpFamilyWizardWalledItemsTests
{
    private static readonly Guid Family = Guid.Parse("a0360000-0000-4000-8000-0000000000a1");
    private static readonly Guid Pct = Guid.Parse("a0360000-0000-4000-8000-0000000000a2");
    private static readonly Guid Provisional = Guid.Parse("a0360000-0000-4000-8000-0000000000a3");
    private static readonly Guid WalledProvisional = Guid.Parse("a0360000-0000-4000-8000-0000000000a4");
    private static readonly Guid OpenInventor = Guid.Parse("a0360000-0000-4000-8000-0000000000b1");
    private static readonly Guid WalledInventor = Guid.Parse("a0360000-0000-4000-8000-0000000000b2");
    private static readonly Guid OpenOwner = Guid.Parse("a0360000-0000-4000-8000-0000000000b3");
    private static readonly Guid WalledOwner = Guid.Parse("a0360000-0000-4000-8000-0000000000b4");
    private static readonly Guid OpenClaim = Guid.Parse("a0360000-0000-4000-8000-0000000000c1");
    private static readonly Guid WalledClaim = Guid.Parse("a0360000-0000-4000-8000-0000000000c2");
    private static readonly Guid ClaimToWalledRight = Guid.Parse("a0360000-0000-4000-8000-0000000000c3");
    private static readonly Guid WalledStage = Guid.Parse("a0360000-0000-4000-8000-0000000000d1");

    private static readonly Guid[] Walled = [WalledProvisional, WalledInventor, WalledOwner, WalledClaim, WalledStage];

    [Fact]
    public async Task WalledPartyRowsAndLinks_AreInTheInsidersPreview_AndAbsentFromTheOutsiders_WhichIsTheInsidersMinusThem()
    {
        var insider = await PreviewAsync(walled: false, "CN", "JP");
        var outsider = await PreviewAsync(walled: true, "CN", "JP");

        // Must fire: the insider's preview carries every walled item.
        insider.Members.Should().OnlyContain(m =>
            m.Inventors.Any(i => i.SourceRowId == WalledInventor) && m.Owners.Any(o => o.SourceRowId == WalledOwner)
            && m.Links.Any(l => l.SourceLinkId == WalledClaim) && m.Links.Any(l => l.SourceLinkId == ClaimToWalledRight));

        // Must not fire: the outsider's is exactly the insider's minus the walled items.
        var expected = insider.Members.Select(m => m with
        {
            Inventors = m.Inventors.Where(i => i.SourceRowId != WalledInventor).ToList(),
            Owners = m.Owners.Where(o => o.SourceRowId != WalledOwner).ToList(),
            Links = m.Links.Where(l => l.SourceLinkId != WalledClaim && l.SourceLinkId != ClaimToWalledRight).ToList(),
        }).ToList();
        Normalised(outsider.Members).Should().Be(Normalised(expected));
        Normalised(outsider.Warnings).Should().Be(Normalised(insider.Warnings), "nothing tells the outsider something was left out");
        AbsentEverywhere(outsider);
    }

    [Fact]
    public async Task AWalledOpenNationalStage_IsTheInsidersDuplicate_AndTheOutsiderNeitherSeesNorCountsIt()
    {
        var insider = await PreviewAsync(walled: false, "US");
        var outsider = await PreviewAsync(walled: true, "US");

        // Must fire: the insider is told the US national stage already exists.
        insider.Members.Single().Should().Match<IpFamilyWizardMemberPreview>(m => m.Status == IpWizardMemberStatus.CannotCreate
            && m.ErrorCode == IpRefusalCodes.MemberDuplicateOpen && m.Duplicate!.ExistingRightId == WalledStage);

        // Must not fire: the outsider's member carries no duplicate, no hint and no count (a commit refuses it then: task 037's limit).
        outsider.Members.Single().Should().Match<IpFamilyWizardMemberPreview>(m => m.Status == IpWizardMemberStatus.Ready
            && m.Duplicate == null && m.ExistingRightId == null && m.ErrorCode == null && !m.ConfirmationRequired);
        AbsentEverywhere(outsider);
    }

    private static void AbsentEverywhere(IpFamilyWizardPreview preview)
    {
        var json = JsonSerializer.Serialize(preview);
        // The walled rows, and the inventor and organisation only a walled row names.
        foreach (var id in Walled.Append(PartyOf(WalledInventor)).Append(PartyOf(WalledOwner)))
        {
            json.Should().NotContainEquivalentOf(id.ToString("D")).And.NotContainEquivalentOf(id.ToString("N"));
        }
    }

    private static string Normalised<T>(T value) => JsonSerializer.Serialize(value);

    private static async Task<IpFamilyWizardPreview> PreviewAsync(bool walled, params string[] offices)
    {
        var user = Family_();
        if (walled)
        {
            foreach (var id in Walled)
                user.Hidden.Add(id);
        }

        var mappings = new Mock<IFieldMappingDataverseService>();
        mappings.Setup(m => m.GetFieldMappingProfilesForPurposeWithRulesAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), true, It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);
        var service = new IpFamilyWizardService(user, user.AsApp(), mappings.Object, new NoEngineTasksPreview(),
            new IpWizardRunTokenProtector(new Microsoft.AspNetCore.DataProtection.EphemeralDataProtectionProvider(), TimeProvider.System),
            null!, null!, null!, null!, null!, null!, NullLogger<IpFamilyWizardService>.Instance);
        var result = await service.PreviewAsync(new IpFamilyWizardRequest(Pct, "pct-national-phase",
            offices.Select(o => new IpFamilyWizardMemberRequest(o)).ToList(), "5b1e0a36-0000-4000-8000-0000000000a0"), "trace-036", default);
        user.Writes.Should().BeEmpty();
        var preview = result.Should().BeOfType<Ok<IpFamilyWizardPreview>>().Subject.Value!;
        // Task 037b b2a: every preview mints its own run id (a client run id is not read), so the run id is taken out of the run keys;
        // the comparison is about what the members show.
        return preview with { Members = preview.Members.Select(m => m with { RunKey = m.RunKey is { } k ? k[(k.IndexOf('|') + 1)..] : null }).ToList() };
    }

    /// <summary>
    /// The PCT's family: two family inventor rows, two ownership rows, three claimed priority links on the PCT (to an open provisional,
    /// to a walled provisional outside the family, and one walled link row), and an open US national stage (walled).
    /// </summary>
    private static IpWizardDataverse Family_()
    {
        var user = IpWizardDataverse.WithSeed();
        user.AddRight(Family, "WO-PAT-PCT", "WO", id: Pct);
        user.AddRight(Guid.NewGuid(), "US-PAT-PROV", "US", id: Provisional);
        user.AddRight(Guid.NewGuid(), "US-PAT-PROV", "US", id: WalledProvisional);
        user.AddRight(Family, "US-PAT-NS", "US", parentId: Pct, id: WalledStage);

        foreach (var (row, order) in new[] { (OpenInventor, 1), (WalledInventor, 2) })
        {
            user.Add("sprk_ipinventorlinks", new JsonObject
            {
                ["sprk_ipinventorlinkid"] = row.ToString(),
                ["_sprk_familyid_value"] = Family.ToString(),
                ["_sprk_rightid_value"] = null,
                ["_sprk_inventorid_value"] = PartyOf(row).ToString(),
                ["sprk_sortorder"] = order,
            });
        }

        foreach (var row in new[] { OpenOwner, WalledOwner })
        {
            user.Add("sprk_ipownerships", new JsonObject
            {
                ["sprk_ipownershipid"] = row.ToString(),
                ["_sprk_familyid_value"] = Family.ToString(),
                ["_sprk_rightid_value"] = null,
                ["_sprk_organizationid_value"] = PartyOf(row).ToString(),
                ["sprk_ownershiprole"] = 659490000,
                ["sprk_sharepercent"] = 50,
            });
        }

        var priority = user.IdOf("sprk_iplinktype_refs", "sprk_code", "PRIORITY");
        foreach (var (row, to) in new[] { (OpenClaim, Provisional), (WalledClaim, Provisional), (ClaimToWalledRight, WalledProvisional) })
        {
            user.Add("sprk_iprightlinks", new JsonObject
            {
                ["sprk_iprightlinkid"] = row.ToString(),
                ["_sprk_fromrightid_value"] = Pct.ToString(),
                ["_sprk_torightid_value"] = to.ToString(),
                ["_sprk_linktypeid_value"] = priority.ToString(),
                ["sprk_claimed"] = true,
            });
        }

        return user;
    }

    /// <summary>A fixed party (inventor or organisation) per row, so the two runs build the same family.</summary>
    private static Guid PartyOf(Guid row) => Guid.Parse("e" + row.ToString("D")[1..]);
}
