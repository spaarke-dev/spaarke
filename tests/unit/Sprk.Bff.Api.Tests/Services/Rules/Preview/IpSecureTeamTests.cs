using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Spaarke.Rules.Data;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Tests.DataMutation.ExternalAccess;
using Sprk.Bff.Api.Tests.Shared.Ip;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.PreviewRun;

/// <summary><see cref="IpSecureTeam"/>: the team, "none" in the one case it is an answer, and a run that ends in every other.</summary>
public class IpSecureTeamTests
{
    private static readonly Guid Unit = SecureChildShareWorld.SecureBu;
    private static readonly Guid OwnerTeam = SecureChildShareWorld.SecureTeam;
    private const string UnitName = SecureChildShareWorld.SecureBuName;
    private const string TeamName = SecureChildShareWorld.SecureOwnerTeamName;

    private static readonly IpSecureTeamStatement Stated = new IpSecureTeamStatement.Team(Unit, UnitName, OwnerTeam, TeamName);
    private static readonly IpSecureTeamStatement NoneStated = new IpSecureTeamStatement.None(SecureRecordOwnerTeam.DefaultBusinessUnitName, bffHadSecureSettings: false);

    private static async Task<Guid?> FindAsync(SecureChildShareWorld world, IpSecureTeamStatement statement) =>
        await IpSecureTeam.FindAsync(await IpFactProofWorld.OverAsync(SecureChildShareWorld.EntitiesOver(() => world)), statement, CancellationToken.None);

    private static async Task<string> CodeOfAsync(Func<Task> find) => (await find.Should().ThrowAsync<IpRunCannotStartException>()).Which.Code;

    // ── The two answers ─────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task TheStatedTeam_IsAnswered_WhenItIsTheOneFound() =>
        (await FindAsync(SecureChildShareWorld.Standard(), Stated)).Should().Be(OwnerTeam);

    [Fact]
    public async Task None_IsAnswered_WhenItIsStated_TheBffHadNoSettings_AndNoUnitOfTheNameIsThere() =>
        (await FindAsync(SecureChildShareWorld.WithoutSecureBusinessUnit(), NoneStated)).Should().BeNull();

    // ── The run ends ────────────────────────────────────────────────────────────────────────────

    /// <summary>What is changed in the standard rows, what is stated, and the code.</summary>
    public static TheoryData<string, string, string> Refusals => new()
    {
        { "standard", "other unit", IpSecureTeam.OtherUnitCode },
        { "standard", "other team", IpSecureTeam.OtherTeamCode },
        { "standard", "default team's name", IpSecureTeam.TeamNotFoundCode },
        { "standard", "none", IpSecureTeam.NoneButFoundCode },
        { "standard", "none with settings", IpSecureTeam.NoneButSettingsCode },
        { "second unit", "team", IpSecureTeam.SeveralUnitsCode },
        { "second unit", "none", IpSecureTeam.NoneButFoundCode },
        { "second team", "team", IpSecureTeam.SeveralTeamsCode },
        { "no team", "team", IpSecureTeam.TeamNotFoundCode },
        { "no team", "none", IpSecureTeam.NoneButFoundCode },
        { "team is an access team", "team", IpSecureTeam.TeamNotFoundCode },
        { "team is the default team", "team", IpSecureTeam.TeamNotFoundCode },
        { "team is in another unit", "team", IpSecureTeam.TeamNotFoundCode },
        { "no unit", "team", IpSecureTeam.UnitNotFoundCode },
        { "no unit", "none with settings", IpSecureTeam.NoneButSettingsCode },
        { "units fail", "team", IpSecureTeam.NotAnsweredCode },
        { "units fail", "none", IpSecureTeam.NotAnsweredCode },
        { "teams fail", "team", IpSecureTeam.NotAnsweredCode },
    };

    [Theory]
    [MemberData(nameof(Refusals))]
    public async Task EverythingElse_EndsTheRun(string rows, string statement, string code) =>
        (await CodeOfAsync(() => FindAsync(World(rows), Statement(statement)))).Should().Be(code);

    private static IpSecureTeamStatement Statement(string statement) => statement switch
    {
        "team" => Stated,
        "other unit" => new IpSecureTeamStatement.Team(Guid.NewGuid(), UnitName, OwnerTeam, TeamName),
        "other team" => new IpSecureTeamStatement.Team(Unit, UnitName, Guid.NewGuid(), TeamName),
        "default team's name" => new IpSecureTeamStatement.Team(Unit, UnitName, SecureChildShareWorld.SecureDefaultTeam, UnitName),
        "none" => NoneStated,
        "none with settings" => new IpSecureTeamStatement.None(UnitName, bffHadSecureSettings: true),
        _ => throw new ArgumentOutOfRangeException(nameof(statement)),
    };

    private static SecureChildShareWorld World(string rows)
    {
        var world = SecureChildShareWorld.Standard();
        switch (rows)
        {
            case "standard":
                break;
            case "second unit":
                world.Add("businessunit", Guid.NewGuid(), ("name", UnitName));
                break;
            case "second team":
                world.Team(Guid.NewGuid(), Unit, TeamName, isDefault: false, teamType: 0);
                break;
            case "no team":
                world.Remove("team", OwnerTeam);
                break;
            case "team is an access team":
                world.Set("team", OwnerTeam, "teamtype", new OptionSetValue(1));
                break;
            case "team is the default team":
                world.Set("team", OwnerTeam, "isdefault", true);
                break;
            case "team is in another unit":
                world.Set("team", OwnerTeam, "businessunitid", new EntityReference("businessunit", SecureChildShareWorld.GeneralBu));
                break;
            case "no unit":
                return SecureChildShareWorld.WithoutSecureBusinessUnit();
            case "units fail":
                world.FailingQueriesOf("businessunit");
                break;
            case "teams fail":
                world.FailingQueriesOf("team");
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(rows));
        }

        return world;
    }

    [Theory]
    [InlineData("no answer")]
    [InlineData("a row without an id")]
    [InlineData("no row and more to come")]
    public async Task AnAnswerThatIsNotWhole_IsNeverNone(string answer)
    {
        var entities = new Mock<IGenericEntityService>(MockBehavior.Strict);
        entities.Setup(e => e.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>())).ReturnsAsync(() => answer switch
        {
            "no answer" => null!,
            "a row without an id" => new EntityCollection([new Entity("businessunit")]),
            _ => new EntityCollection { MoreRecords = true },
        });

        var proof = await IpFactProofWorld.OverAsync(entities);
        foreach (var statement in new[] { Stated, NoneStated })
            (await CodeOfAsync(() => IpSecureTeam.FindAsync(proof, statement, CancellationToken.None))).Should().Be(IpSecureTeam.NotAnsweredCode);
    }

    [Fact]
    public async Task ATimeout_EndsTheRun_AndTheCallersOwnCancellationIsHandedOn()
    {
        using var stopped = new CancellationTokenSource();
        var entities = new Mock<IGenericEntityService>(MockBehavior.Strict);
        entities.Setup(e => e.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>())).ThrowsAsync(new TaskCanceledException());
        var proof = await IpFactProofWorld.OverAsync(entities);

        (await CodeOfAsync(() => IpSecureTeam.FindAsync(proof, NoneStated, stopped.Token))).Should().Be(IpSecureTeam.NotAnsweredCode);
        await stopped.CancelAsync();
        await ((Func<Task>)(() => IpSecureTeam.FindAsync(proof, NoneStated, stopped.Token))).Should().ThrowAsync<OperationCanceledException>();
    }

    // ── What can be stated ──────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task AStatementWithAPartLeftOut_CannotBeMade_AndNoStatementEndsTheRun()
    {
        Action[] incomplete =
        [
            () => _ = new IpSecureTeamStatement.Team(Guid.Empty, UnitName, OwnerTeam, TeamName),
            () => _ = new IpSecureTeamStatement.Team(Unit, null, OwnerTeam, TeamName),
            () => _ = new IpSecureTeamStatement.Team(Unit, " ", OwnerTeam, TeamName),
            () => _ = new IpSecureTeamStatement.Team(Unit, UnitName, Guid.Empty, TeamName),
            () => _ = new IpSecureTeamStatement.Team(Unit, UnitName, OwnerTeam, null),
            () => _ = new IpSecureTeamStatement.None(null, bffHadSecureSettings: false),
            () => _ = new IpSecureTeamStatement.None(UnitName, bffHadSecureSettings: null),
        ];

        foreach (var make in incomplete)
            make.Should().Throw<IpRunCannotStartException>().Which.Code.Should().Be(IpSecureTeam.NotStatedCode);
        (await CodeOfAsync(() => FindAsync(SecureChildShareWorld.WithoutSecureBusinessUnit(), null!))).Should().Be(IpSecureTeam.NotStatedCode);
    }

    // ── The same rule as the BFF's ──────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("standard")]
    [InlineData("second unit")]
    [InlineData("second team")]
    [InlineData("no team")]
    [InlineData("team is an access team")]
    [InlineData("team is the default team")]
    [InlineData("team is in another unit")]
    [InlineData("no unit")]
    [InlineData("units fail")]
    [InlineData("teams fail")]
    public async Task OverTheSameRows_TheAnswerIsTheBffs(string rows)
    {
        var (bffTeam, bffTold) = await BffAsync(World(rows), SecureChildShareWorld.Configuration());

        if (bffTold && bffTeam is { } team)
        {
            // The BFF would state what it found.
            (await FindAsync(World(rows), new IpSecureTeamStatement.Team(Unit, UnitName, team, TeamName))).Should().Be(team);
        }
        else
        {
            // With settings, the BFF without a team is no "none" either way.
            await CodeOfAsync(() => FindAsync(World(rows), Stated));
            await CodeOfAsync(() => FindAsync(World(rows), new IpSecureTeamStatement.None(UnitName, bffHadSecureSettings: true)));
        }

        // Without settings, "none" is the answer exactly where the BFF has it.
        var (defaultTeam, defaultTold) = await BffAsync(World(rows), new ConfigurationBuilder().Build());
        if (defaultTold && defaultTeam is null)
            (await FindAsync(World(rows), NoneStated)).Should().BeNull();
        else
            await CodeOfAsync(() => FindAsync(World(rows), NoneStated));
    }

    private static async Task<(Guid? Team, bool Told)> BffAsync(SecureChildShareWorld world, IConfiguration configuration)
    {
        try
        {
            var (team, refusal) = await SecureChildShareSynchronizer.ResolveSecureOwnerTeamForCopyGateAsync(
                SecureChildShareWorld.EntitiesOver(() => world).Object, configuration, CancellationToken.None);
            return (team, refusal is null);
        }
        catch (InvalidOperationException)
        {
            return (null, false);
        }
    }
}
