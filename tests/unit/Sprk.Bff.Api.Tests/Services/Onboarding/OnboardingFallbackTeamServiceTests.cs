using System.Data;
using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse.Onboarding;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Onboarding;
using Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;
using Directory = Sprk.Bff.Api.Tests.TestInfrastructure.OwnershipDirectory;
using World = Sprk.Bff.Api.Tests.Integration.Contract.Api.Onboarding.OwnerAnswersWorld;

namespace Sprk.Bff.Api.Tests.Services.Onboarding;

/// <summary>
/// The choice of a batch's fallback team (data-onboarding task 035): <see cref="OnboardingBatchCreateService.SetFallbackTeamAsync"/> over the
/// REAL store and the REAL check, with Dataverse as the double, and the parsing of the route's body.
/// </summary>
public sealed class OnboardingFallbackTeamServiceTests
{
    private static readonly Guid Caller = Guid.Parse("03550000-0000-4000-8000-0000000000a1");
    private static readonly Guid Earlier = Guid.Parse("03550000-0000-4000-8000-0000000000a2");
    private static readonly Guid UnknownTeam = Guid.Parse("03550000-0000-4000-8000-0000000000b1");
    private const string RowVersion = "7001";

    private readonly World _world = new();
    private readonly List<(string Version, Dictionary<string, object> Fields)> _updates = [];
    private readonly CapturingLog<OnboardingBatchCreateService> _log = new();
    private Exception? _updateFault;

    public OnboardingFallbackTeamServiceTests() => Hold(ImportBatchStatus.Staged, chosen: null, by: null);

    private void Hold(ImportBatchStatus status, Guid? chosen, Guid? by)
    {
        _world.BatchRow = World.BatchIn(status, null);
        _world.BatchRow.RowVersion = RowVersion;
        _world.HoldTeam(chosen, approved: null);
        if (by is { } person)
            _world.BatchRow[ImportBatchStore.FallbackTeamByColumn] = new EntityReference("systemuser", person);
    }

    private OnboardingBatchCreateService Service()
    {
        var entities = _world.Entities();
        Mock.Get(entities)
            .Setup(e => e.UpdateIfRowVersionMatchesAsync(
                ImportBatchStore.EntityName, World.Batch, It.IsAny<string>(), It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>()))
            .Returns((string _, Guid _, string version, Dictionary<string, object> fields, CancellationToken _) =>
            {
                if (_updateFault is { } fault) return Task.FromException(fault);
                _updates.Add((version, fields));
                return Task.CompletedTask;
            });
        return new OnboardingBatchCreateService(entities, new Mock<IRecordOwnershipResolver>(MockBehavior.Strict).Object,
            new ImportBatchStore(entities, TimeProvider.System, NullLogger<ImportBatchStore>.Instance), _world.Configuration, _world.DirectTeam, _log);
    }

    private Task<OnboardingFallbackTeamResult> SetAsync(Guid? team) =>
        Service().SetFallbackTeamAsync(World.Batch, team, Caller, CancellationToken.None);

    private void ShouldBeRefused(OnboardingFallbackTeamResult result, OnboardingFallbackTeamOutcome outcome)
    {
        result.Outcome.Should().Be(outcome);
        result.TeamId.Should().BeNull("a refusal states no team");
        result.TeamName.Should().BeNull();
        result.EnabledPeople.Should().BeNull();
        _updates.Should().BeEmpty();
    }

    [Fact(DisplayName = "035: a choice is stored with the caller, in one update on the version read, and answers the team's name and people")]
    public async Task AChoice_IsStored()
    {
        var result = await SetAsync(World.FallbackTeam);

        result.Should().Be(new OnboardingFallbackTeamResult(
            OnboardingFallbackTeamOutcome.Stored, ImportBatchStatus.Staged, World.FallbackTeam, World.FallbackTeamName, 2));
        var (version, fields) = _updates.Should().ContainSingle().Subject;
        version.Should().Be(RowVersion);
        fields.Should().HaveCount(2);
        fields[ImportBatchStore.FallbackTeamColumn].Should().Be(new EntityReference("team", World.FallbackTeam));
        fields[ImportBatchStore.FallbackTeamByColumn].Should().Be(new EntityReference("systemuser", Caller));
    }

    [Fact(DisplayName = "035: clearing records the caller and needs no check of a team")]
    public async Task Clearing_IsStored()
    {
        Hold(ImportBatchStatus.Staged, World.FallbackTeam, Earlier);
        _world.Directory.CustomerBusinessUnitSetting = null;

        var result = await SetAsync(null);

        result.Should().Be(new OnboardingFallbackTeamResult(OnboardingFallbackTeamOutcome.Stored, ImportBatchStatus.Staged));
        var fields = _updates.Should().ContainSingle().Subject.Fields;
        fields[ImportBatchStore.FallbackTeamColumn].Should().Be(DBNull.Value);
        fields[ImportBatchStore.FallbackTeamByColumn].Should().Be(new EntityReference("systemuser", Caller));
        _world.Directory.QueriedEntities.Should().NotContain("team");
    }

    [Theory(DisplayName = "035: the choice the batch holds is Unchanged and writes nothing")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TheChoiceTheBatchHolds_IsUnchanged(bool chosen)
    {
        Guid? team = chosen ? World.FallbackTeam : null;
        Hold(ImportBatchStatus.Staged, team, Earlier);

        var result = await SetAsync(team);

        result.Outcome.Should().Be(OnboardingFallbackTeamOutcome.Unchanged);
        result.TeamId.Should().Be(team);
        result.TeamName.Should().Be(chosen ? World.FallbackTeamName : null);
        result.EnabledPeople.Should().Be(chosen ? 2 : null);
        _updates.Should().BeEmpty("the recorded person stays");
    }

    [Fact(DisplayName = "035: a lost race is Changed")]
    public async Task ALostRace_IsChanged()
    {
        _updateFault = new DBConcurrencyException();

        ShouldBeRefused(await SetAsync(World.FallbackTeam), OnboardingFallbackTeamOutcome.Changed);
    }

    [Fact(DisplayName = "035: a batch that vanished after the filter is NotFound")]
    public async Task ABatchThatIsGone_IsNotFound()
    {
        _world.BatchRow = null;

        ShouldBeRefused(await SetAsync(World.FallbackTeam), OnboardingFallbackTeamOutcome.NotFound);
    }

    public static TheoryData<ImportBatchStatus> EveryOtherStatus() => new(Enum.GetValues<ImportBatchStatus>().Except([ImportBatchStatus.Staged]));

    [Theory(DisplayName = "035: a batch that is not Staged is WrongState, before a team is read")]
    [MemberData(nameof(EveryOtherStatus))]
    public async Task ABatchThatIsNotStaged_IsWrongState(ImportBatchStatus status)
    {
        Hold(status, chosen: null, by: null);

        ShouldBeRefused(await SetAsync(UnknownTeam), OnboardingFallbackTeamOutcome.WrongState);
        ShouldBeRefused(await SetAsync(null), OnboardingFallbackTeamOutcome.WrongState);
        _world.Directory.QueriedEntities.Should().NotContain("team");
    }

    [Fact(DisplayName = "035: a team that is not allowed and a check that could not finish are two answers; neither writes")]
    public async Task ATeamThatDoesNotPass_IsNotStored()
    {
        ShouldBeRefused(await SetAsync(Directory.ChildTeam), OnboardingFallbackTeamOutcome.TeamNotAllowed);
        ShouldBeRefused(await SetAsync(UnknownTeam), OnboardingFallbackTeamOutcome.TeamNotAllowed);

        _world.Directory.CustomerBusinessUnitSetting = null;
        ShouldBeRefused(await SetAsync(World.FallbackTeam), OnboardingFallbackTeamOutcome.Unavailable);
    }

    [Theory(DisplayName = "035: a batch whose fallback team is not known is Unavailable, for a choice and for clearing; nothing is written")]
    [InlineData("the columns do not exist")]
    [InlineData("the batch read fails")]
    [InlineData("no read of the chosen team")]
    [InlineData("no read of the person")]
    [InlineData("no read of the approved team")]
    [InlineData("the proof fails")]
    [InlineData("the chosen team is a person")]
    public async Task ABatchWhoseTeamIsNotKnown_IsUnavailable(string why)
    {
        void NoRead(string column) => _world.ReadGrants.Remove((ImportBatchStore.EntityName, column));
        switch (why)
        {
            case "the columns do not exist": _world.FallbackTeamsExist = false; break;
            case "the batch read fails": _world.BatchReadFault = new TimeoutException(); break;
            case "no read of the chosen team": NoRead(ImportBatchStore.FallbackTeamColumn); break;
            case "no read of the person": NoRead(ImportBatchStore.FallbackTeamByColumn); break;
            case "no read of the approved team": NoRead(ImportBatchStore.ApprovedFallbackTeamColumn); break;
            case "the proof fails": _world.ProofFault = new TimeoutException(); break;
            default: _world.BatchRow![ImportBatchStore.FallbackTeamColumn] = new EntityReference("systemuser", World.Person); break;
        }

        ShouldBeRefused(await SetAsync(World.FallbackTeam), OnboardingFallbackTeamOutcome.Unavailable);
        ShouldBeRefused(await SetAsync(null), OnboardingFallbackTeamOutcome.Unavailable);
        _log.Entries.Should().Contain(e => e.Level == LogLevel.Error);
    }

    [Fact(DisplayName = "035: people that cannot be counted are not known; the choice is stored")]
    public async Task PeopleThatCannotBeCounted_AreNotKnown()
    {
        _world.Directory.WithUserState(World.Person, disabled: null);

        var result = await SetAsync(World.FallbackTeam);

        result.Outcome.Should().Be(OnboardingFallbackTeamOutcome.Stored);
        result.EnabledPeople.Should().BeNull();
    }

    [Fact(DisplayName = "035: no log line and no text of the result names the team")]
    public async Task NoLogNamesTheTeam()
    {
        var stored = await SetAsync(World.FallbackTeam);
        _world.DirectTeam = new DirectMessageOwnerTeamDouble().WithDirectTeam(World.FallbackTeam).Lookup();
        await SetAsync(World.FallbackTeam);
        _world.BatchReadFault = new InvalidOperationException(World.FallbackTeamName);
        await SetAsync(World.FallbackTeam);

        _log.Written.Should().HaveCountGreaterThanOrEqualTo(2);
        _log.Written.Append(stored.ToString()).Should().NotContain(line => line.Contains(World.FallbackTeamName, StringComparison.Ordinal));
    }

    // ── The body ──────────────────────────────────────────────────────────────────────────────────────────────────

    [Theory(DisplayName = "035: a body that does not say what to store is refused, naming the field")]
    [InlineData("""{}""", "teamId")]
    [InlineData("""{"teamId":""}""", "teamId")]
    [InlineData("""{"teamId":"x"}""", "teamId")]
    [InlineData("""{"teamId":7}""", "teamId")]
    [InlineData("""{"teamId":"00000000-0000-0000-0000-000000000000"}""", "teamId")]
    [InlineData("""{"TeamId":null}""", "body")]
    [InlineData("""{"teamId":null,"person":"x"}""", "body")]
    [InlineData("""{"teamId":null,"teamId":null}""", "body")]
    [InlineData("""[]""", "body")]
    [InlineData("""null""", "body")]
    public void ABodyThatDoesNotSayWhatToStore_IsRefused(string json, string field)
    {
        using var document = JsonDocument.Parse(json);

        var (team, refusal) = OnboardingBatchRequests.ParseFallbackTeam(document.RootElement);

        team.Should().BeNull();
        refusal!.Code.Should().Be(OnboardingBatchRequests.InvalidRequestCode);
        refusal.Field.Should().Be(field);
    }

    [Theory(DisplayName = "035: a team's id is read, and null clears")]
    [InlineData("""{"teamId":null}""", null)]
    [InlineData("""{"teamId":"03550000-0000-4000-8000-0000000000b1"}""", "03550000-0000-4000-8000-0000000000b1")]
    public void ATeamOrNull_IsRead(string json, string? expected)
    {
        using var document = JsonDocument.Parse(json);

        var (team, refusal) = OnboardingBatchRequests.ParseFallbackTeam(document.RootElement);

        refusal.Should().BeNull();
        team.Should().Be(expected is null ? null : Guid.Parse(expected));
    }
}
