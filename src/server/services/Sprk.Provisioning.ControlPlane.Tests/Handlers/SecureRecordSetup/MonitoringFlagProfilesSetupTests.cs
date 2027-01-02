using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Sprk.Provisioning.ControlPlane.Handlers;
using Sprk.Provisioning.ControlPlane.Handlers.SecureRecordSetup;
using Xunit;

namespace Sprk.Provisioning.ControlPlane.Tests.Handlers.SecureRecordSetup;

/// <summary>
/// H7b S32 — the memberships of the monitoring-flag profiles, through the whole procedure: who is added, what is refused
/// before the first write, and that nothing is ever removed. The fake holds the profiles by the names and rights the
/// package ships, as literals.
/// </summary>
public sealed class MonitoringFlagProfilesSetupTests
{
    private const string Reader = "Spaarke Monitoring Flag Reader";
    private const string Writer = "Spaarke Monitoring Flag Writer";
    private const string Stamp = "Spaarke Onboarding Monitoring Flag Stamp";
    private const string Column = MonitoringFlagProfilesSetup.Column;

    private static readonly SecureRecordOwnerRoleSet Set = SecureRecordOwnerRoleSet.Embedded;
    private static readonly SecureRecordSetupTarget Target = new("https://spaarke-acme.crm.dynamics.com/", "tenant", "bff-app");

    private static Task<SecureRecordSetupOutcome> RunAsync(
        FakeSecureRecordSetupDataverse dv, bool dryRun = false, Dictionary<Guid, Guid>? applicationIds = null)
        => new SecureRecordSetupProcedure(dv, NullLogger.Instance)
            .RunAsync(new SecureRecordSetupRequest(Target, Set, [dv.BffAppUser, dv.MiAppUser], dv.MiAppUser, dv.WriterAppUser,
                dv.CustomerUnitId, dv.WriterUnitId, dryRun)
            { ApplicationIds = applicationIds ?? dv.ApplicationIds }, CancellationToken.None);

    private static FakeSecureRecordSetupDataverse NewEnv() => FakeSecureRecordSetupDataverse.NewEnvironment(Set);

    private static async Task<string> RefusesWithoutWritingAsync(FakeSecureRecordSetupDataverse dv, string code, FailureClass failureClass)
    {
        var refused = (await RunAsync(dv)).Should().BeOfType<SecureRecordSetupOutcome.Refused>().Subject;
        refused.RejectionCode.Should().Be(code);
        refused.Class.Should().Be(failureClass);
        refused.Diagnostic.Should().EndWith("Nothing was written.");
        dv.Writes.Should().BeEmpty();
        return refused.Diagnostic;
    }

    [Fact]
    public async Task ANewEnvironment_GetsExactlyTheExpectedMembers_AndTheStampStaysEmpty()
    {
        var dv = NewEnv();

        var applied = (await RunAsync(dv)).Should().BeOfType<SecureRecordSetupOutcome.Applied>().Subject;

        dv.ProfileUsers[dv.MonitoringReaderProfileId].Should().BeEquivalentTo(new[] { dv.BffAppUser, dv.MiAppUser, dv.WriterAppUser });
        dv.ProfileUsers[dv.MonitoringWriterProfileId].Should().BeEquivalentTo(new[] { dv.BffAppUser, dv.MiAppUser });
        dv.ProfileUsers[dv.MonitoringStampProfileId].Should().BeEmpty();
        foreach (var profile in new[] { dv.MonitoringReaderProfileId, dv.MonitoringWriterProfileId, dv.MonitoringStampProfileId })
        {
            dv.ProfileTeams[profile].Should().BeEmpty("no default team joins these profiles");
        }
        applied.Actions.Where(a => a.Contains("Monitoring Flag", StringComparison.Ordinal)).Should().HaveCount(5);
    }

    [Fact]
    public async Task ASecondRun_ChangesNothing()
    {
        var dv = NewEnv();
        await RunAsync(dv);
        dv.Writes.Clear();

        (await RunAsync(dv)).Should().BeOfType<SecureRecordSetupOutcome.Applied>().Which.Actions.Should().BeEmpty();

        dv.Writes.Should().BeEmpty();
    }

    [Fact]
    public async Task OnlyTheMissingMembership_IsAdded()
    {
        var dv = NewEnv();
        await RunAsync(dv);
        dv.ProfileUsers[dv.MonitoringReaderProfileId].Remove(dv.WriterAppUser);
        dv.Writes.Clear();

        (await RunAsync(dv)).Should().BeOfType<SecureRecordSetupOutcome.Applied>();

        dv.Writes.Should().Equal($"AssociateProfileUser {dv.MonitoringReaderProfileId} {dv.WriterAppUser}");
    }

    [Fact]
    public async Task ADryRun_PlansTheMemberships_AndWritesNothing()
    {
        var dv = NewEnv();

        (await RunAsync(dv, dryRun: true)).Should().BeOfType<SecureRecordSetupOutcome.Planned>()
            .Which.Actions.Should().Contain($"add application user {dv.WriterAppUser} to '{Reader}'")
            .And.Contain($"add application user {dv.MiAppUser} to '{Writer}'");

        dv.Writes.Should().BeEmpty();
    }

    // ---- members that are not expected ----

    [Theory]
    [InlineData("migration application user")]
    [InlineData("interactive user")]
    [InlineData("BFF application user")]
    [InlineData("ontology writer")]
    [InlineData("team")]
    public async Task AnyMemberOfTheStampProfile_IsRefusedBeforeTheFirstWrite_AndStays(string member)
    {
        var dv = NewEnv();
        var id = member switch
        {
            "BFF application user" => dv.BffAppUser,
            "ontology writer" => dv.WriterAppUser,
            _ => Guid.NewGuid(),
        };
        if (member == "migration application user")
        {
            dv.UserApplicationId[id] = Guid.NewGuid();
        }
        var members = member == "team" ? dv.ProfileTeams[dv.MonitoringStampProfileId] : dv.ProfileUsers[dv.MonitoringStampProfileId];
        members.Add(id);

        var diagnostic = await RefusesWithoutWritingAsync(dv, SecureRecordSetupRejectionCodes.MonitoringFlagStampHasMember, FailureClass.Resumable);

        diagnostic.Should().Contain(id.ToString()).And.Contain("import window seems to be open").And.Contain("own closing step");
        members.Should().Contain(id);
    }

    [Theory]
    [InlineData(Reader, "application user")]
    [InlineData(Reader, "interactive user")]
    [InlineData(Reader, "team")]
    [InlineData(Writer, "application user")]
    [InlineData(Writer, "interactive user")]
    [InlineData(Writer, "team")]
    [InlineData(Writer, "ontology writer")]
    public async Task AnyOtherMemberOfReaderOrWriter_IsQuarantinedBeforeTheFirstWrite_AndStays(string profileName, string member)
    {
        var dv = NewEnv();
        var profile = dv.Profiles[profileName].Single();
        var id = member == "ontology writer" ? dv.WriterAppUser : Guid.NewGuid();
        if (member == "application user")
        {
            dv.UserApplicationId[id] = Guid.NewGuid();
        }
        var members = member == "team" ? dv.ProfileTeams[profile] : dv.ProfileUsers[profile];
        members.Add(id);

        var diagnostic = await RefusesWithoutWritingAsync(dv, SecureRecordSetupRejectionCodes.MonitoringFlagProfileHasOtherMember, FailureClass.QuarantineRequired);

        diagnostic.Should().Contain($"'{profileName}'").And.Contain(id.ToString());
        members.Should().Contain(id);
    }

    // ---- expected users, by application id ----

    [Theory]
    [InlineData("missing")]
    [InlineData("twice")]
    [InlineData("another user")]
    [InlineData("application id unknown")]
    public async Task AnExpectedUserNotFoundExactlyOnceByItsApplicationId_IsRefused_AndNothingIsWritten(string defect)
    {
        var dv = NewEnv();
        var ids = dv.ApplicationIds;
        switch (defect)
        {
            case "missing": ids[dv.WriterAppUser] = Guid.NewGuid(); break;
            case "twice": dv.SecondUserWithApplicationId[ids[dv.MiAppUser]] = Guid.NewGuid(); break;
            case "another user": ids[dv.BffAppUser] = ids[dv.WriterAppUser]; break;
            default: ids.Remove(dv.MiAppUser); break;
        }

        var refused = (await RunAsync(dv, applicationIds: ids)).Should().BeOfType<SecureRecordSetupOutcome.Refused>().Subject;

        refused.RejectionCode.Should().Be(SecureRecordSetupRejectionCodes.MonitoringFlagUserUnresolved);
        refused.Class.Should().Be(FailureClass.Resumable);
        dv.Writes.Should().BeEmpty();
    }

    // ---- S24: the Reader profile is the one more profile the ontology writer may be in ----

    [Fact]
    public async Task TheOntologyWriterInTheReaderProfile_IsAccepted()
    {
        var dv = NewEnv();
        dv.ProfileUsers[dv.MonitoringReaderProfileId].Add(dv.WriterAppUser);

        (await RunAsync(dv)).Should().BeOfType<SecureRecordSetupOutcome.Applied>();
    }

    public static TheoryData<string, SecureSetupProfileFieldPermission> MoreThanTheReaderMayGrant() => new()
    {
        { "Read on another column", new("sprk_matter", "sprk_issecure", 4, 0, 0, 0) },
        { "the column on another table", new("contact", Column, 4, 0, 0, 0) },
        { "Create on the column", new("sprk_matter", Column, 4, 4, 0, 0) },
        { "Update on the column", new("sprk_matter", Column, 4, 0, 4, 0) },
        { "Read unmasked", new("sprk_matter", Column, 4, 0, 0, 1) },
    };

    [Theory]
    [MemberData(nameof(MoreThanTheReaderMayGrant))]
    public async Task AReaderProfileThatGrantsMore_IsQuarantined_AndNothingIsWritten(string because, SecureSetupProfileFieldPermission more)
    {
        var dv = NewEnv();
        dv.ExtraProfilePermissions.Add((dv.MonitoringReaderProfileId, more));

        var diagnostic = await RefusesWithoutWritingAsync(dv, SecureRecordSetupRejectionCodes.MonitoringFlagProfileGrantsMore, FailureClass.QuarantineRequired);

        diagnostic.Should().Contain($"'{Reader}'", because).And.Contain($"{more.EntityName}.{more.AttributeName}");
    }

    [Fact]
    public async Task APermissionRowThatGrantsNothing_IsNotMore()
    {
        var dv = NewEnv();
        dv.ExtraProfilePermissions.Add((dv.MonitoringStampProfileId, new("sprk_todo", Column, 0, 0, 0, 0)));

        (await RunAsync(dv)).Should().BeOfType<SecureRecordSetupOutcome.Applied>();
    }

    [Fact]
    public async Task AStampProfileThatMayUpdate_IsQuarantined()
    {
        var dv = NewEnv();
        dv.ExtraProfilePermissions.Add((dv.MonitoringStampProfileId, new("sprk_matter", Column, 4, 4, 4, 0)));

        (await RefusesWithoutWritingAsync(dv, SecureRecordSetupRejectionCodes.MonitoringFlagProfileGrantsMore, FailureClass.QuarantineRequired))
            .Should().Contain($"'{Stamp}'");
    }

    [Fact]
    public async Task AnotherProfileThatMayUpdateTheColumn_IsQuarantined()
    {
        var dv = NewEnv();
        dv.ColumnPermissions(Column).Add(new SecureSetupFieldPermission(dv.WriterProfileId, "sprk_matter", 4, 0, 4));

        (await RefusesWithoutWritingAsync(dv, SecureRecordSetupRejectionCodes.MonitoringFlagProfileGrantsMore, FailureClass.QuarantineRequired))
            .Should().Contain(dv.WriterProfileId.ToString());
    }

    // ---- the package is not there, or not whole ----

    [Theory]
    [InlineData(Reader)]
    [InlineData(Writer)]
    [InlineData(Stamp)]
    public async Task AProfileThatIsMissing_IsResumable_NamingTheRelease(string profile)
    {
        var dv = NewEnv();
        dv.Profiles.Remove(profile);

        (await RefusesWithoutWritingAsync(dv, SecureRecordSetupRejectionCodes.MonitoringFlagProfilesIncomplete, FailureClass.Resumable))
            .Should().Contain($"'{profile}': found 0").And.Contain(SecureRecordSetupProcedure.SpaarkeMasterImportScript,
                "a resume does not re-run a completed H6");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ATableWithoutTheSecuredColumn_IsResumable(bool absent)
    {
        var dv = NewEnv();
        dv.SecuredColumns[FakeSecureRecordSetupDataverse.ColumnKey("sprk_invoice", Column)] = absent ? null : false;

        (await RefusesWithoutWritingAsync(dv, SecureRecordSetupRejectionCodes.MonitoringFlagProfilesIncomplete, FailureClass.Resumable))
            .Should().Contain($"sprk_invoice.{Column}");
    }

    [Theory]
    [InlineData(Reader)]
    [InlineData(Writer)]
    [InlineData(Stamp)]
    public async Task AProfileThatLacksATable_IsResumable_NamingTheTable(string profileName)
    {
        var dv = NewEnv();
        var profile = dv.Profiles[profileName].Single();
        dv.ColumnPermissions(Column).RemoveAll(p => p.ProfileId == profile && p.EntityName == "sprk_event");

        (await RefusesWithoutWritingAsync(dv, SecureRecordSetupRejectionCodes.MonitoringFlagProfilesIncomplete, FailureClass.Resumable))
            .Should().Contain($"'{profileName}'").And.Contain("sprk_event");
    }

    // ---- after the writes ----

    [Fact]
    public async Task AMembershipThatDoesNotStick_FailsTheStep()
    {
        var dv = NewEnv();
        dv.ProfileAssociationsIgnored.Add(dv.MonitoringWriterProfileId);

        var refused = (await RunAsync(dv)).Should().BeOfType<SecureRecordSetupOutcome.Refused>().Subject;

        refused.RejectionCode.Should().Be(SecureRecordSetupRejectionCodes.MonitoringFlagNotConfigured);
        refused.Class.Should().Be(FailureClass.Resumable);
    }

    [Fact]
    public async Task AStrayMemberOfAnOntologyWriterProfile_IsReportedBeforeAMembershipNotYetVisible()
    {
        var dv = NewEnv();
        dv.ProfileAssociationsIgnored.Add(dv.MonitoringWriterProfileId);
        dv.OnWrite = _ => dv.ProfileUsers[dv.OntologyWriterFirmReasonProfileId].Add(Guid.Parse("77777777-0000-0000-0000-000000000001"));

        var refused = (await RunAsync(dv)).Should().BeOfType<SecureRecordSetupOutcome.Refused>().Subject;

        refused.RejectionCode.Should().Be(SecureRecordSetupRejectionCodes.OntologyWriterNotConfigured);
        refused.Class.Should().Be(FailureClass.QuarantineRequired);
    }

    [Fact]
    public async Task AStampMemberAddedDuringTheRun_IsRefusedAtTheReRead_AndStays()
    {
        var dv = NewEnv();
        var migration = Guid.NewGuid();
        dv.UserApplicationId[migration] = Guid.NewGuid();
        dv.OnWrite = _ => dv.ProfileUsers[dv.MonitoringStampProfileId].Add(migration);

        var refused = (await RunAsync(dv)).Should().BeOfType<SecureRecordSetupOutcome.Refused>().Subject;

        refused.RejectionCode.Should().Be(SecureRecordSetupRejectionCodes.MonitoringFlagStampHasMember);
        refused.Diagnostic.Should().EndWith("(Re-read after the writes.)");
        dv.ProfileUsers[dv.MonitoringStampProfileId].Should().Contain(migration);
    }
}
