using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Monitoring;
using Xunit;
using Directory = Sprk.Bff.Api.Tests.TestInfrastructure.OwnershipDirectory;

namespace Sprk.Bff.Api.Tests.Services.Monitoring;

/// <summary>
/// spaarke-data-onboarding-r1 task 043: who may set and clear Don't Monitor. The real team resolution over <see cref="Directory"/>; only the
/// Dataverse reads are doubled.
/// </summary>
public sealed class MonitoringAdministratorsTests
{
    private const string TeamName = "Monitoring administrators";

    private static readonly Guid Team = Guid.Parse("0043a000-0000-4000-8000-0000000000e1");
    private static readonly Guid Member = Guid.Parse("0043a000-0000-4000-8000-0000000000a1");
    private static readonly Guid MemberOfAnotherTeam = Guid.Parse("0043a000-0000-4000-8000-0000000000a9");

    private readonly Directory _directory = Directory.Standard();
    private readonly HashSet<(Guid Team, Guid User)> _members = [(Team, Member)];
    private readonly List<string> _reads = [];
    private readonly LogLines _log = new();
    private Func<string, Exception?> _fault = _ => null;

    public MonitoringAdministratorsTests()
    {
        _directory.CustomerBusinessUnitSetting = Directory.ChildBu.ToString();
        _directory.ExtraSettings[MonitoringAdminOptions.TeamIdKey] = Team.ToString();
    }

    private void TheTeam(Guid? unit = null, bool isDefault = false, int type = 0) =>
        _directory.WithTeam(Team, unit ?? Directory.ChildBu, isDefault, type, TeamName);

    private MonitoringAdministrators Administrators()
    {
        var dataverse = new Mock<IGenericEntityService>(MockBehavior.Strict);
        dataverse.Setup(d => d.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .Returns((QueryExpression query, CancellationToken ct) =>
            {
                _reads.Add(query.EntityName);
                if (_fault(query.EntityName) is { } fault)
                    return Task.FromException<EntityCollection>(fault);
                if (ct.IsCancellationRequested)
                    return Task.FromCanceled<EntityCollection>(ct);
                if (query.EntityName != "teammembership")
                    return Task.FromResult(_directory.Answer(query));

                Guid Value(string column) => (Guid)query.Criteria.Conditions.Single(c => c.AttributeName == column).Values.Single();
                var isMember = _members.Contains((Value("teamid"), Value("systemuserid")));
                return Task.FromResult(new EntityCollection(isMember ? [new Entity("teammembership", Guid.NewGuid())] : []));
            });
        var settings = new Dictionary<string, string?>(_directory.ExtraSettings)
        {
            ["ExternalAccess:CustomerBusinessUnitId"] = _directory.CustomerBusinessUnitSetting,
        };
        return new MonitoringAdministrators(
            dataverse.Object, new ConfigurationBuilder().AddInMemoryCollection(settings).Build(), _log);
    }

    [Theory(DisplayName = "043 must-not-fire: a member of the one configured owner team is a monitoring administrator")]
    [InlineData(false)]
    [InlineData(true)] // the name and the unit beside the id
    public async Task AMember_IsAnAdministrator(bool withNameAndUnit)
    {
        TheTeam();
        if (withNameAndUnit)
        {
            _directory.ExtraSettings[MonitoringAdminOptions.TeamNameKey] = TeamName;
            _directory.ExtraSettings[MonitoringAdminOptions.BusinessUnitIdKey] = Directory.ChildBu.ToString();
        }

        (await Administrators().IsMemberAsync(Member, CancellationToken.None)).Should().BeTrue(_log.ToString());
    }

    [Fact(DisplayName = "043 must-fire: a user who is not in the team is refused, a member of another team included")]
    public async Task ANonMember_IsRefused()
    {
        TheTeam();
        var other = Guid.NewGuid();
        _directory.WithTeam(other, Directory.ChildBu, isDefault: false, teamType: 0, "Another team");
        _members.Add((other, MemberOfAnotherTeam));

        (await Administrators().IsMemberAsync(MemberOfAnotherTeam, CancellationToken.None)).Should().BeFalse();
        _reads.Should().Contain("teammembership");
        _log.ToString().Should().Contain("not_a_member");
    }

    [Fact(DisplayName = "043 must-fire: an empty user id is refused and nothing is read")]
    public async Task AnEmptyUserId_IsRefused()
    {
        TheTeam();
        _members.Add((Team, Guid.Empty));

        (await Administrators().IsMemberAsync(Guid.Empty, CancellationToken.None)).Should().BeFalse();
        _reads.Should().BeEmpty();
    }

    [Theory(DisplayName = "043 must-fire: a team that is not the one usable owner team refuses its own member, and no membership is read")]
    [InlineData("nothing configured", "team_id_not_configured")]
    [InlineData("name and unit without the id", "team_id_not_configured")]
    [InlineData("malformed id", "team_id_not_configured")]
    [InlineData("empty id", "team_id_not_configured")]
    [InlineData("malformed unit beside the id", "Misconfigured")]
    [InlineData("the batch approver team", "team_is_the_batch_approver_team")]
    [InlineData("missing", "NotFound")]
    [InlineData("another name than the configured one", "NotFound")]
    [InlineData("two teams", "Ambiguous")]
    [InlineData("access team", "NotFound")]
    [InlineData("Entra security group team", "NotFound")]
    [InlineData("Entra office group team", "NotFound")]
    [InlineData("default team", "NotFound")]
    [InlineData("root unit", "OutsideCustomerUnit")]
    [InlineData("Secure Record unit", "OutsideCustomerUnit")]
    [InlineData("customer unit not configured", "CustomerUnitUnresolved")]
    public async Task AnUnusableTeam_IsRefused(string shape, string reason)
    {
        var settings = _directory.ExtraSettings;
        switch (shape)
        {
            case "nothing configured":
                TheTeam();
                settings.Clear();
                break;
            case "name and unit without the id":
                TheTeam();
                settings.Remove(MonitoringAdminOptions.TeamIdKey);
                settings[MonitoringAdminOptions.TeamNameKey] = TeamName;
                settings[MonitoringAdminOptions.BusinessUnitIdKey] = Directory.ChildBu.ToString();
                break;
            case "the batch approver team":
                TheTeam();
                settings[ConfiguredOwnerTeamReference.ImportBatchApproverTeamIdKey] = settings[MonitoringAdminOptions.TeamIdKey]!.ToUpperInvariant();
                break;
            case "malformed id":
                TheTeam();
                settings[MonitoringAdminOptions.TeamIdKey] = "not-a-guid";
                break;
            case "empty id":
                TheTeam();
                settings[MonitoringAdminOptions.TeamIdKey] = Guid.Empty.ToString();
                break;
            case "malformed unit beside the id":
                TheTeam();
                settings[MonitoringAdminOptions.BusinessUnitIdKey] = "not-a-guid";
                break;
            case "missing":
                break;
            case "another name than the configured one":
                TheTeam();
                settings[MonitoringAdminOptions.TeamNameKey] = "Another name";
                break;
            case "two teams":
                TheTeam();
                TheTeam();
                break;
            case "access team":
                TheTeam(type: 1);
                break;
            case "Entra security group team":
                TheTeam(type: 2);
                break;
            case "Entra office group team":
                TheTeam(type: 3);
                break;
            case "default team":
                TheTeam(isDefault: true);
                break;
            case "root unit":
                TheTeam(Directory.GeneralBu);
                break;
            case "Secure Record unit":
                TheTeam(Directory.SecureBu);
                break;
            case "customer unit not configured":
                TheTeam();
                _directory.CustomerBusinessUnitSetting = null;
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(shape), shape, null);
        }

        (await Administrators().IsMemberAsync(Member, CancellationToken.None)).Should().BeFalse();
        _reads.Should().NotContain("teammembership");
        _log.ToString().Should().Contain(reason);
    }

    [Theory(DisplayName = "046 must-fire: a read that faults is not told, which is not the answer for a non-member, and the text of the fault is not logged")]
    [InlineData("team")]
    [InlineData("businessunit")]
    [InlineData("teammembership")]
    public async Task AFaultingRead_IsNotTold(string table)
    {
        TheTeam();
        _fault = read => read == table ? new TimeoutException("Jane Example") : null;

        (await Administrators().IsMemberAsync(Member, CancellationToken.None)).Should().BeNull();
        _log.ToString().Should().Contain(nameof(TimeoutException)).And.Contain(Member.ToString()).And.NotContain("Jane Example");
    }

    [Fact(DisplayName = "046 must-fire: a read that is cancelled by anything but the caller is not told")]
    public async Task ACancellationThatIsNotTheCallers_IsNotTold()
    {
        TheTeam();
        _fault = read => read == "teammembership" ? new OperationCanceledException() : null;

        (await Administrators().IsMemberAsync(Member, CancellationToken.None)).Should().BeNull();
    }

    [Fact(DisplayName = "043: the caller's own cancellation propagates")]
    public async Task TheCallersCancellation_Propagates()
    {
        TheTeam();
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        var ask = () => Administrators().IsMemberAsync(Member, cancelled.Token);

        await ask.Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact(DisplayName = "043: membership is read on every call: a removed member is refused at once")]
    public async Task Membership_IsNeverCached()
    {
        TheTeam();
        var administrators = Administrators();
        (await administrators.IsMemberAsync(Member, CancellationToken.None)).Should().BeTrue();

        _members.Clear();

        (await administrators.IsMemberAsync(Member, CancellationToken.None)).Should().BeFalse();
    }

    [Theory(DisplayName = "043: start-up accepts no team and a team by id, and refuses a malformed value and a team without its id")]
    [InlineData(null, null, null, null)]
    [InlineData(" ", "", " ", null)]
    [InlineData("0043a000-0000-4000-8000-0000000000e1", null, null, null)]
    [InlineData("0043a000-0000-4000-8000-0000000000e1", TeamName, "0043a000-0000-4000-8000-0000000000b1", null)]
    [InlineData("not-a-guid", null, null, "MonitoringAdmin:TeamId")]
    [InlineData("00000000-0000-0000-0000-000000000000", null, null, "MonitoringAdmin:TeamId")]
    [InlineData("0043a000-0000-4000-8000-0000000000e1", null, "not-a-guid", "MonitoringAdmin:BusinessUnitId")]
    [InlineData(null, TeamName, "0043a000-0000-4000-8000-0000000000b1", "MonitoringAdmin:TeamId")]
    [InlineData(null, null, "0043a000-0000-4000-8000-0000000000b1", "MonitoringAdmin:TeamId")]
    public void TheValidator_ChecksTheShape(string? teamId, string? teamName, string? unit, string? failingKey)
    {
        var result = new MonitoringAdminOptionsValidator().Validate(
            null, new MonitoringAdminOptions { TeamId = teamId, TeamName = teamName, BusinessUnitId = unit });

        result.Failed.Should().Be(failingKey is not null);
        if (failingKey is not null)
            result.Failures.Should().ContainSingle().Which.Should().StartWith(failingKey + " ");
    }

    private sealed class LogLines : ILogger<MonitoringAdministrators>
    {
        private readonly List<string> _lines = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            _lines.Add(formatter(state, exception) + exception);

        public override string ToString() => string.Join('\n', _lines);
    }
}
