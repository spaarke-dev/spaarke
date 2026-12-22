// ebilling-r1 ISS-080 (#4432, uac-r2 ruling 2026-12-22): a Procedure and a Procedure Version are owned by the customer's restricted-content
// owner team, never the caller's business-unit default team: default teams may hold no Read on either table (EB-D-168), so Dataverse
// refuses them as owner. The root refusal is the hard-deny rows' own; a caller in
// the Secure Record unit is refused too, where a hard-deny row would take that unit's named team. The REAL resolver over the shared
// ownership directory.

using FluentAssertions;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Dataverse;
using Xunit;
using FakeDirectory = Sprk.Bff.Api.Tests.TestInfrastructure.OwnershipDirectory;

namespace Sprk.Bff.Api.Tests.Domain.Dataverse;

public class ProcedureOwnerTests
{
    private static readonly Guid User = Guid.Parse("eb080000-0000-4000-8000-0000000000a1");
    private static readonly Guid UserOid = Guid.Parse("eb080000-0000-4000-8000-0000000000a2");

    private static FakeDirectory CallerIn(Guid businessUnit, bool withTeam = true) =>
        FakeDirectory.Standard(withRestrictedContentTeam: withTeam).WithUser(User, UserOid, businessUnit);

    private static Task<RecordOwnerResolution> AskAsync(FakeDirectory directory, RecordOwnershipContext context) =>
        directory.Resolver().ResolveOwnerAsync(context, CancellationToken.None);

    private static void ShouldRefuse(RecordOwnerResolution resolution)
    {
        resolution.IsRefused.Should().BeTrue();
        resolution.OwningTeamId.Should().BeNull("a refusal never falls back to a default team");
        resolution.RefusalCode.Should().Be(RecordOwnerRefusal.RestrictedContentOwnerTeamUnresolved);
    }

    public static TheoryData<string> Tables => new() { "sprk_procedure", "sprk_procedureversion" };

    [Theory(DisplayName = "ISS-080 must fire: a caller in or below the customer's top unit gets the restricted-content owner team")]
    [MemberData(nameof(Tables))]
    public async Task ACustomerUnitCaller_GetsTheRestrictedContentTeam(string table)
    {
        foreach (var (unit, defaultTeam) in new[] { (FakeDirectory.ChildBu, FakeDirectory.ChildTeam), (FakeDirectory.CustomerChildBu, FakeDirectory.CustomerChildTeam) })
        {
            var resolution = await AskAsync(CallerIn(unit), RecordOwnershipContext.ForProcedure(table, UserOid));

            resolution.OwningTeamId.Should().Be(FakeDirectory.RestrictedContentTeam);
            resolution.InPlaceOfDefaultTeamId.Should().Be(defaultTeam, "the default team it replaced is recorded");
            resolution.IsSecureOwner.Should().BeFalse();
        }
    }

    [Theory(DisplayName = "ISS-080 fail closed: a caller in the root is refused")]
    [MemberData(nameof(Tables))]
    public async Task ACallerInTheRoot_IsRefused(string table)
    {
        var resolution = await AskAsync(CallerIn(FakeDirectory.GeneralBu), RecordOwnershipContext.ForProcedure(table, UserOid));

        ShouldRefuse(resolution);
        resolution.Reason.Should().Contain(nameof(RestrictedContentOwnerTeamStatus.AnswerIsRootBusinessUnit));
    }

    [Theory(DisplayName = "ISS-080 fail closed: no restricted-content team in the customer's unit is a refusal, never the default team")]
    [MemberData(nameof(Tables))]
    public async Task AMissingTeam_IsRefused(string table) =>
        ShouldRefuse(await AskAsync(CallerIn(FakeDirectory.CustomerChildBu, withTeam: false), RecordOwnershipContext.ForProcedure(table, UserOid)));

    [Theory(DisplayName = "ISS-080 fail closed: a caller in the Secure Record unit is refused, never given the Secure Record owner team")]
    [MemberData(nameof(Tables))]
    public async Task ACallerInTheSecureRecordUnit_IsRefused(string table)
    {
        var resolution = await AskAsync(CallerIn(FakeDirectory.SecureBu), RecordOwnershipContext.ForProcedure(table, UserOid));

        ShouldRefuse(resolution);
        resolution.IsSecureOwner.Should().BeFalse();
        resolution.Reason.Should().Be("a Procedure cannot be created by a user in the Secure Record business unit");
    }

    [Fact(DisplayName = "ISS-080 must not fire: a hard-deny row asked for a Secure Record unit caller still gets that unit's named team")]
    public async Task AHardDenyRow_ForASecureRecordUnitCaller_IsUnchanged()
    {
        var resolution = await AskAsync(CallerIn(FakeDirectory.SecureBu), RecordOwnershipContext.ForRow("sprk_ruleset", [], callerObjectId: UserOid));

        resolution.OwningTeamId.Should().Be(FakeDirectory.SecureNamedTeam);
        resolution.IsSecureOwner.Should().BeTrue();
    }

    [Theory(DisplayName = "ISS-080 must not fire: the plain row question still answers with the default team (the tables are not hard-deny)")]
    [MemberData(nameof(Tables))]
    public async Task ThePlainRowQuestion_IsUnchanged(string table)
    {
        RecordOwnershipResolver.IsRestrictedContentTable(table).Should().BeFalse();

        var resolution = await AskAsync(CallerIn(FakeDirectory.CustomerChildBu), RecordOwnershipContext.ForRow(table, [], callerObjectId: UserOid));

        resolution.OwningTeamId.Should().Be(FakeDirectory.CustomerChildTeam);
    }

    [Fact(DisplayName = "ISS-080 fail closed: a Procedure question changed after it was built is refused")]
    public async Task AChangedQuestion_IsRefused()
    {
        var question = RecordOwnershipContext.ForProcedure("sprk_procedure", UserOid);
        var directory = CallerIn(FakeDirectory.CustomerChildBu);
        var changed = new[]
        {
            question with { ChildEntityLogicalName = "sprk_event" },
            question with { Parents = new[] { new RecordOwnershipParent("sprk_matter", Guid.NewGuid()) } },
            question with { WhenUnfiled = UnfiledOwnership.KeepCreator },
            question with { KeepCreatorUnlessTargetIsTeamOwned = true },
            question with { TargetEntityLogicalName = "sprk_matter", TargetRecordId = Guid.NewGuid() },
            question with { SecureOnlyParents = new[] { new RecordOwnershipParent("sprk_document", Guid.NewGuid()) } },
            question with { UnfiledFrom = UnfiledCommunicationFacts.Keep(Guid.NewGuid(), "a reason") },
            question with { UnsecuringRoot = new RecordOwnershipParent("sprk_matter", Guid.NewGuid()) },
            question with { PlannedOwningTeams = new Dictionary<RecordOwnershipParent, Guid>() },
        };

        using var everyClause = new FluentAssertions.Execution.AssertionScope();
        foreach (var context in changed)
        {
            var resolution = await AskAsync(directory, context);

            ShouldRefuse(resolution);
            resolution.Reason.Should().Be("a Procedure row is owned only through the Procedure service's own question", "refused as a changed question, not further on");
        }
    }

    [Theory]
    [InlineData("sprk_ruleset")]
    [InlineData("sprk_matter")]
    public void AnyOtherTable_Throws(string table)
    {
        var act = () => RecordOwnershipContext.ForProcedure(table, UserOid);

        act.Should().Throw<ArgumentException>();
        RecordOwnershipResolver.ProcedureTables.Should().BeEquivalentTo("sprk_procedure", "sprk_procedureversion");
    }
}
