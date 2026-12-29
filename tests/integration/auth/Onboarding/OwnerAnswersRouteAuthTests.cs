// KEEP path classification (ADR-038 §2 + tests/CLAUDE.md):
//   - Category: `auth`
//   - Path:     `tests/integration/auth/Onboarding/**`
//   - Justification: spaarke-data-onboarding-r1 task 015 slice 4e-2 (ADR-008, ADR-028) — who may ask the owner-answers route, and
//     about which batch: an app-only token of this tenant for this API with the route's own app role, whose identity is one enabled
//     application user, and a batch that identity may ask about in its present status.

using System.Net;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Xrm.Sdk;
using Spaarke.Contracts.Provisioning;
using Spaarke.Dataverse.Onboarding;
using Sprk.Bff.Api.Api.Filters;
using Sprk.Bff.Api.Tests.Integration.Contract.Api.Onboarding;
using Xunit;
using World = Sprk.Bff.Api.Tests.Integration.Contract.Api.Onboarding.OwnerAnswersWorld;

namespace Sprk.Bff.Api.Tests.Integration.Auth.Onboarding;

public sealed class OwnerAnswersRouteAuthTests
{
    private const string Role = OwnerAnswersAuthorizationFilter.AppRoleValue;

    private readonly World _world = new();

    // ── The token ─────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task TheLoadingIdentity_IsAnswered()
    {
        await using var host = await _world.StartAsync();

        (await host.AskAsync()).StatusCode.Should().Be(HttpStatusCode.OK);
        _world.Reads.Should().Equal("caller", "batch", "proof");
    }

    [Fact]
    public async Task NoToken_Is401_AndNothingIsRead()
    {
        await using var host = await _world.StartAsync();

        (await host.AskAsync(client: host.Client(authenticated: false))).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        _world.Reads.Should().BeEmpty();
    }

    [Theory]
    [InlineData("another application, without the role", null, null, "app", null, null)]
    [InlineData("another application, with another role", KeylessProofContract.AppRoleValue, null, "app", null, null)]
    [InlineData("an administrator's role", "Admin,SystemAdmin", null, "app", null, null)]
    [InlineData("a person's token", null, "user_impersonation", null, null, null)]
    [InlineData("a delegated token that carries the role", Role, "user_impersonation", null, null, null)]
    [InlineData("a token of a user that carries the role", Role, null, "user", null, null)]
    [InlineData("a token of another tenant", Role, null, "app", null, "another-tenant")]
    [InlineData("a token for another API", Role, null, "app", "api://another-app", null)]
    public async Task AnyOtherToken_Is403_AndNothingIsRead(
        string because, string? roles, string? scope, string? idtyp, string? audience, string? tenantId)
    {
        await using var host = await _world.StartAsync();

        var response = await host.AskAsync(client: host.Client(roles, scope, idtyp, audience, tenantId));

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden, because);
        (await OwnerAnswersHost.CodeAsync(response, "reasonCode")).Should().Be("sdap.access.deny.owner_answers_role", because);
        _world.Reads.Should().BeEmpty(because);
    }

    // ── The identity ──────────────────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("none")]
    [InlineData("disabled")]
    [InlineData("person")]
    [InlineData("two")]
    [InlineData("two, one disabled")]
    public async Task AnObjectIdThatIsNotOneEnabledApplicationUser_Is403_AndTheBatchIsNotRead(string users)
    {
        _world.Users = users switch
        {
            "none" => [],
            "disabled" => [World.ApplicationUser(World.Loader, disabled: true)],
            "person" => [new Entity("systemuser", World.Loader) { ["isdisabled"] = false }],
            "two" => [World.ApplicationUser(World.Loader), World.ApplicationUser(World.OtherLoader)],
            _ => [World.ApplicationUser(World.Loader), World.ApplicationUser(World.OtherLoader, disabled: true)],
        };
        await using var host = await _world.StartAsync();

        var response = await host.AskAsync();

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await OwnerAnswersHost.CodeAsync(response, "reasonCode")).Should().Be("sdap.access.deny.owner_answers_identity");
        _world.Reads.Should().Equal("caller");
    }

    [Fact]
    public async Task AnIdentityThatCannotBeRead_Is503_AndTheBatchIsNotRead()
    {
        _world.UserReadFault = new TimeoutException();
        await using var host = await _world.StartAsync();

        await ShouldBeUnavailable(await host.AskAsync());
        _world.Reads.Should().Equal("caller");
    }

    // ── The batch ─────────────────────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(ImportBatchStatus.Loading, true, "loading")]
    [InlineData(ImportBatchStatus.Staged, true, "staged")]
    [InlineData(ImportBatchStatus.Staged, false, "staged")]
    public async Task ABatchTheCallerMayAskAbout_IsAnswered_WithTheStatusRead(ImportBatchStatus status, bool claimed, string said)
    {
        _world.BatchRow = World.BatchIn(status, claimed ? new EntityReference("systemuser", World.Loader) : null);
        await using var host = await _world.StartAsync();

        var response = await host.AskAsync();

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await OwnerAnswersHost.CodeAsync(response, "batchStatus")).Should().Be(said);
        _world.Reads.Should().Equal(
            claimed ? ["caller", "batch", "proof"] : ["caller", "batch", "proof", "proof"], "an empty loader is proven, then an empty team");
    }

    // ── An empty loader: the BFF's read of the secured column is proven first ─────────────────────────────────────

    [Theory]
    [InlineData(ImportBatchStatus.Staged, true)]
    [InlineData(ImportBatchStatus.Staged, false)]
    [InlineData(ImportBatchStatus.Loading, true)]
    [InlineData(ImportBatchStatus.Loading, false)]
    public async Task ALoaderTheBffMayNotRead_Is503_WhetherTheBatchIsClaimedOrNot(ImportBatchStatus status, bool claimed)
    {
        _world.BatchRow = World.BatchIn(status, claimed ? new EntityReference("systemuser", World.OtherLoader) : null);
        _world.LoadedByIsMasked = true;
        _world.ReadGrants.Clear();
        await using var host = await _world.StartAsync();

        await ShouldBeUnavailable(await host.AskAsync());
        _world.Reads.Should().Equal("caller", "batch", "proof");
    }

    [Theory]
    [InlineData(ImportBatchStatus.Staged, HttpStatusCode.OK)]
    [InlineData(ImportBatchStatus.Loading, HttpStatusCode.NotFound)]
    public async Task ALoaderProvenEmpty_MeansNobodyClaimedTheBatch(ImportBatchStatus status, HttpStatusCode answer)
    {
        _world.BatchRow = World.BatchIn(status, null);
        await using var host = await _world.StartAsync();

        (await host.AskAsync()).StatusCode.Should().Be(answer);
        _world.Reads.Should().Equal(answer == HttpStatusCode.OK ? ["caller", "batch", "proof", "proof"] : ["caller", "batch", "proof"]);
    }

    [Theory]
    [InlineData(ImportBatchStatus.Staged)]
    [InlineData(ImportBatchStatus.Loading)]
    public async Task AProofThatFaults_OrProvesAnotherColumn_Is503(ImportBatchStatus status)
    {
        _world.BatchRow = World.BatchIn(status, null);
        await using var host = await _world.StartAsync();

        _world.ReadGrants.Clear();
        _world.ReadGrants.Add((ImportBatchStore.EntityName, ImportBatchStore.StagedByColumn));
        _world.ReadGrants.Add(("sprk_storedfile", ImportBatchStore.LoadedByColumn));
        await ShouldBeUnavailable(await host.AskAsync());

        _world.ProofFault = new TimeoutException();
        await ShouldBeUnavailable(await host.AskAsync());
    }

    [Theory]
    [InlineData(ImportBatchStatus.Staged, true, HttpStatusCode.OK)]
    [InlineData(ImportBatchStatus.Loading, true, HttpStatusCode.OK)]
    [InlineData(ImportBatchStatus.Approved, false, HttpStatusCode.NotFound)]
    [InlineData(ImportBatchStatus.Released, false, HttpStatusCode.NotFound)]
    public async Task TheProof_IsNotAsked_ForALoaderThatHasAValue_OrAnotherStatus(ImportBatchStatus status, bool claimed, HttpStatusCode answer)
    {
        _world.BatchRow = World.BatchIn(status, claimed ? new EntityReference("systemuser", World.Loader) : null);
        _world.HoldTeam(World.FallbackTeam, World.FallbackTeam);
        _world.ReadGrants.Clear();
        await using var host = await _world.StartAsync();

        (await host.AskAsync()).StatusCode.Should().Be(answer);
        _world.Reads.Should().Equal("caller", "batch");
    }

    // ── The fallback team: an empty chosen or approved team is proven, and one that cannot be read is no answer ───────

    [Theory]
    [InlineData(ImportBatchStatus.Staged, ImportBatchStore.FallbackTeamColumn)]
    [InlineData(ImportBatchStatus.Staged, ImportBatchStore.ApprovedFallbackTeamColumn)]
    [InlineData(ImportBatchStatus.Loading, ImportBatchStore.FallbackTeamColumn)]
    [InlineData(ImportBatchStatus.Loading, ImportBatchStore.ApprovedFallbackTeamColumn)]
    public async Task AnEmptyTeamTheBffMayNotRead_Is503(ImportBatchStatus status, string column)
    {
        _world.BatchRow = World.BatchIn(status, new EntityReference("systemuser", World.Loader));
        _world.ReadGrants.Remove((ImportBatchStore.EntityName, column));
        await using var host = await _world.StartAsync();

        await ShouldBeUnavailable(await host.AskAsync());
        _world.Reads.Should().Equal("caller", "batch", "proof");
    }

    [Fact]
    public async Task AnEmptyTeam_WhoseProofFaults_Is503()
    {
        _world.ProofFault = new TimeoutException();
        await using var host = await _world.StartAsync();

        await ShouldBeUnavailable(await host.AskAsync());
    }

    [Theory]
    [InlineData(ImportBatchStatus.Staged, ImportBatchStore.FallbackTeamColumn)]
    [InlineData(ImportBatchStatus.Staged, ImportBatchStore.ApprovedFallbackTeamColumn)]
    [InlineData(ImportBatchStatus.Loading, ImportBatchStore.FallbackTeamColumn)]
    [InlineData(ImportBatchStatus.Loading, ImportBatchStore.ApprovedFallbackTeamColumn)]
    [InlineData(ImportBatchStatus.Loading, ImportBatchStore.FallbackTeamColumn, ImportBatchStore.ApprovedFallbackTeamColumn)]
    public async Task ATeamThatIsNoTeam_Is503(ImportBatchStatus status, params string[] columns)
    {
        _world.BatchRow = World.BatchIn(status, new EntityReference("systemuser", World.Loader));
        foreach (var column in columns)
            _world.BatchRow[column] = new EntityReference("systemuser", World.Person);
        await using var host = await _world.StartAsync();

        await ShouldBeUnavailable(await host.AskAsync());
        _world.Log.Entries.Should().NotContain(e => e.Message.Contains("refused to", StringComparison.Ordinal), "nothing is told of the approval");
    }

    /// <summary>The batch holds one of the two teams. The other comes back empty, which it is only while the BFF may read its column.</summary>
    [Theory]
    [InlineData(ImportBatchStore.FallbackTeamColumn)]
    [InlineData(ImportBatchStore.ApprovedFallbackTeamColumn)]
    public async Task ALoadingBatch_WithOneTeam_Is404_OnlyWhileTheOtherIsProvenEmpty(string empty)
    {
        _world.HoldTeam(
            chosen: empty == ImportBatchStore.FallbackTeamColumn ? null : World.FallbackTeam,
            approved: empty == ImportBatchStore.ApprovedFallbackTeamColumn ? null : World.FallbackTeam);
        await using var host = await _world.StartAsync();

        (await host.AskAsync()).StatusCode.Should().Be(HttpStatusCode.NotFound);
        _world.Reads.Should().Equal("caller", "batch", "proof");

        _world.ReadGrants.Remove((ImportBatchStore.EntityName, empty));
        await ShouldBeUnavailable(await host.AskAsync());
    }

    /// <summary>What another identity is told does not turn on the teams.</summary>
    [Fact]
    public async Task ALoadingBatch_OfAnotherIdentity_Is404_WithoutAProofOfItsTeams()
    {
        _world.BatchRow = World.BatchIn(ImportBatchStatus.Loading, new EntityReference("systemuser", World.OtherLoader));
        _world.HoldTeam(World.FallbackTeam, null);
        _world.ReadGrants.Clear();
        await using var host = await _world.StartAsync();

        (await host.AskAsync()).StatusCode.Should().Be(HttpStatusCode.NotFound);
        _world.Reads.Should().Equal("caller", "batch");
    }

    /// <summary>The route needs no more than the chosen and the approved team; who chose it is the approval's and the operator route's.</summary>
    [Fact]
    public async Task WhoChoseTheTeam_IsNotAskedFor()
    {
        _world.ReadGrants.Remove((ImportBatchStore.EntityName, ImportBatchStore.FallbackTeamByColumn));
        await using var host = await _world.StartAsync();

        (await host.AskAsync()).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task ALoadingBatch_WithTheTeamThatWasApproved_IsAnswered()
    {
        _world.BatchRow = World.LoadingBatch();
        _world.BatchRow[ImportBatchStore.FallbackTeamColumn] = _world.BatchRow[ImportBatchStore.ApprovedFallbackTeamColumn] =
            new EntityReference("team", World.OtherLoader);
        await using var host = await _world.StartAsync();

        (await host.AskAsync()).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task AStagedBatch_NeedsNoApproval()
    {
        _world.BatchRow = World.BatchIn(ImportBatchStatus.Staged, null);
        _world.BatchRow.Attributes.Remove(ImportBatchStore.ApprovalColumn);
        await using var host = await _world.StartAsync();

        (await host.AskAsync()).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    public static TheoryData<string> OtherBatches()
    {
        var data = new TheoryData<string>
        {
            "no such batch", "loading, nobody claimed it", "loading, another identity", "staged, another identity", "unknown status",
            "loading, no approval", "loading, another mapping version", "loading, another report", "loading, another policy",
            "loading, another fallback team", "loading, a team that was not approved",
        };
        foreach (var status in Enum.GetValues<ImportBatchStatus>().Except([ImportBatchStatus.Loading, ImportBatchStatus.Staged]))
            data.Add(status.ToString());
        return data;
    }

    [Theory]
    [MemberData(nameof(OtherBatches))]
    public async Task EveryOtherBatch_IsTheSame404_AtTheSameLogLevel(string batch)
    {
        _world.BatchRow = OtherBatch(batch);
        await using var host = await _world.StartAsync();

        var response = await host.AskAsync();

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        // The proof of an empty column logs its own line, about the column and not the batch.
        var logged = _world.Log.Entries.Should().ContainSingle(e => !e.Message.StartsWith("[FLS-READ]", StringComparison.Ordinal)).Subject;
        logged.Level.Should().Be(LogLevel.Information);
        logged.Message.Should().Contain(World.Batch.ToString("D")).And.Contain(World.Loader.ToString("D"));

        // The reference: a batch that does not exist.
        _world.BatchRow = null;
        var none = await host.AskAsync();
        (await OwnerAnswersHost.BodyWithoutCorrelationAsync(response)).Should().Be(await OwnerAnswersHost.BodyWithoutCorrelationAsync(none));
        response.Headers.ToString().Should().Be(none.Headers.ToString());
    }

    private static Entity? OtherBatch(string batch)
    {
        var self = new EntityReference("systemuser", World.Loader);
        var other = new EntityReference("systemuser", World.OtherLoader);
        if (Enum.TryParse<ImportBatchStatus>(batch, out var status))
            return World.BatchIn(status, self);

        var row = World.LoadingBatch();
        switch (batch)
        {
            case "no such batch": return null;
            case "loading, nobody claimed it": return World.BatchIn(ImportBatchStatus.Loading, null);
            case "loading, another identity": return World.BatchIn(ImportBatchStatus.Loading, other);
            case "staged, another identity": return World.BatchIn(ImportBatchStatus.Staged, other);
            case "unknown status": row[ImportBatchStore.StatusColumn] = new OptionSetValue(1); break;
            case "loading, no approval": row.Attributes.Remove(ImportBatchStore.ApprovalColumn); break;
            case "loading, another mapping version": row[ImportBatchStore.MappingVersionColumn] = 4; break;
            case "loading, another report": row[ImportBatchStore.ReportHashColumn] = "cd34"; break;
            case "loading, another policy": row[ImportBatchStore.TriggerPolicyColumn] = "{ }"; break;
            case "loading, another fallback team":
                row[ImportBatchStore.FallbackTeamColumn] = new EntityReference("team", World.OtherLoader);
                row[ImportBatchStore.ApprovedFallbackTeamColumn] = new EntityReference("team", World.Loader);
                break;
            case "loading, a team that was not approved": row[ImportBatchStore.FallbackTeamColumn] = new EntityReference("team", World.Loader); break;
            default: throw new ArgumentOutOfRangeException(nameof(batch), batch, null);
        }

        return row;
    }

    [Theory]
    [InlineData(ImportBatchStatus.Loading, "missing column")]
    [InlineData(ImportBatchStatus.Staged, "missing column")]
    [InlineData(ImportBatchStatus.Loading, "no fallback team columns")]
    [InlineData(ImportBatchStatus.Staged, "no fallback team columns")]
    [InlineData(ImportBatchStatus.Loading, "failed read")]
    [InlineData(ImportBatchStatus.Staged, "failed read")]
    [InlineData(ImportBatchStatus.Loading, "a team")]
    [InlineData(ImportBatchStatus.Staged, "a team")]
    [InlineData(ImportBatchStatus.Loading, "text")]
    [InlineData(ImportBatchStatus.Staged, "text")]
    [InlineData(ImportBatchStatus.Staged, "all zeros")]
    public async Task ALoaderThatCannotBeRead_Is503_AndNeverReadAsEmpty(ImportBatchStatus status, string fault)
    {
        // The row holds no loader, so a missing column read as an empty one would answer a Staged batch.
        _world.BatchRow = World.BatchIn(status, null);
        switch (fault)
        {
            case "missing column": _world.LoadedByExists = false; break;
            case "no fallback team columns": _world.FallbackTeamsExist = false; break;
            case "failed read": _world.BatchReadFault = new TimeoutException(); break;
            case "a team": _world.BatchRow[ImportBatchStore.LoadedByColumn] = new EntityReference("team", World.Loader); break;
            case "text": _world.BatchRow[ImportBatchStore.LoadedByColumn] = World.Loader.ToString("D"); break;
            default: _world.BatchRow[ImportBatchStore.LoadedByColumn] = new EntityReference("systemuser", Guid.Empty); break;
        }

        await using var host = await _world.StartAsync();

        await ShouldBeUnavailable(await host.AskAsync());
    }

    private static IEnumerable<ImportBatchStatus?> OtherStatuses() =>
        Enum.GetValues<ImportBatchStatus>().Except([ImportBatchStatus.Loading, ImportBatchStatus.Staged]).Cast<ImportBatchStatus?>().Append(null);

    public static TheoryData<ImportBatchStatus?> OtherStatusNames() => new(OtherStatuses());

    /// <summary>A batch in another status; null is a stored status that names none.</summary>
    private static Entity InAnotherStatus(ImportBatchStatus? status)
    {
        var row = World.BatchIn(status ?? ImportBatchStatus.Loading, null);
        if (status is null)
            row[ImportBatchStore.StatusColumn] = new OptionSetValue(1);
        return row;
    }

    [Theory]
    [MemberData(nameof(OtherStatusNames))]
    public async Task ABatchInAnotherStatus_IsNotFound_WhateverItsLoaderHolds(ImportBatchStatus? status)
    {
        await using var host = await _world.StartAsync();
        foreach (var value in new object[] { new EntityReference("team", World.Loader), "text", new EntityReference("systemuser", Guid.Empty) })
        {
            _world.BatchRow = InAnotherStatus(status);
            _world.BatchRow[ImportBatchStore.LoadedByColumn] = value;

            (await host.AskAsync()).StatusCode.Should().Be(HttpStatusCode.NotFound, value.ToString());
        }
    }

    [Theory]
    [MemberData(nameof(OtherStatusNames))]
    public async Task ABatchThatCouldNotBeRead_Is503_InAnotherStatusToo(ImportBatchStatus? status)
    {
        _world.BatchRow = InAnotherStatus(status);
        await using var host = await _world.StartAsync();

        _world.LoadedByExists = false;
        await ShouldBeUnavailable(await host.AskAsync());

        _world.BatchReadFault = new TimeoutException();
        await ShouldBeUnavailable(await host.AskAsync());
    }

    [Fact]
    public async Task EveryOtherReadOfABatch_LeavesTheLoaderColumnOut()
    {
        _world.LoadedByExists = false;
        var store = new ImportBatchStore(_world.Entities(), TimeProvider.System, new CapturingStoreLog());

        (await store.ReadAsync(World.Batch, null, CancellationToken.None))!.Status.Should().Be(ImportBatchStatus.Loading);
    }

    private sealed class CapturingStoreLog : ILogger<ImportBatchStore>
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => false;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
        }
    }

    private static async Task ShouldBeUnavailable(HttpResponseMessage response)
    {
        response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        response.Headers.RetryAfter.Should().NotBeNull();
        (await OwnerAnswersHost.CodeAsync(response)).Should().Be("ONBOARDING_OWNER_ANSWERS_UNAVAILABLE");
    }
}
