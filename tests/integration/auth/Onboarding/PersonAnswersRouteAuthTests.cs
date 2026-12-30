// KEEP path classification (ADR-038 §2 + tests/CLAUDE.md):
//   - Category: `auth`
//   - Path:     `tests/integration/auth/Onboarding/**`
//   - Justification: spaarke-data-onboarding-r1 task 035 (ADR-008, ADR-028) — who may ask the person-answers route, and about which
//     batch. The rules are the owner-answers route's; that this route is behind the same ones is proven here, call by call.

using System.Net;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Xrm.Sdk;
using Spaarke.Contracts.Provisioning;
using Spaarke.Dataverse.Onboarding;
using Sprk.Bff.Api.Api.Filters;
using Sprk.Bff.Api.Tests.Integration.Contract.Api.Onboarding;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.Auth.Onboarding;

public sealed class PersonAnswersRouteAuthTests
{
    private const string Role = OwnerAnswersAuthorizationFilter.AppRoleValue;

    private static readonly EntityReference Self = new("systemuser", OwnerAnswersWorld.Loader);
    private static readonly EntityReference Other = new("systemuser", OwnerAnswersWorld.OtherLoader);

    private readonly PersonAnswersWorld _people = new();

    private OwnerAnswersWorld World => _people.Base;

    // ---- The token --------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task TheLoadingIdentity_IsAnswered()
    {
        await using var host = await _people.StartAsync();

        (await host.AskAsync()).StatusCode.Should().Be(HttpStatusCode.OK);
        World.Reads.Should().Equal("caller", "batch");
        _people.Reads.Should().ContainSingle();
    }

    [Fact]
    public async Task NoToken_Is401_AndNothingIsRead()
    {
        await using var host = await _people.StartAsync();

        (await host.AskAsync(client: host.Owner.Client(authenticated: false))).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        ShouldHaveRead();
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
        await using var host = await _people.StartAsync();

        var response = await host.AskAsync(client: host.Owner.Client(roles, scope, idtyp, audience, tenantId));

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden, because);
        (await OwnerAnswersHost.CodeAsync(response, "reasonCode")).Should().Be("sdap.access.deny.owner_answers_role", because);
        ShouldHaveRead();
    }

    // ---- The identity -----------------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("none")]
    [InlineData("disabled")]
    [InlineData("person")]
    [InlineData("two, one disabled")]
    public async Task AnObjectIdThatIsNotOneEnabledApplicationUser_Is403_AndTheBatchIsNotRead(string users)
    {
        World.Users = users switch
        {
            "none" => [],
            "disabled" => [OwnerAnswersWorld.ApplicationUser(OwnerAnswersWorld.Loader, disabled: true)],
            "person" => [new Entity("systemuser", OwnerAnswersWorld.Loader) { ["isdisabled"] = false }],
            _ => [OwnerAnswersWorld.ApplicationUser(OwnerAnswersWorld.Loader), OwnerAnswersWorld.ApplicationUser(OwnerAnswersWorld.OtherLoader, disabled: true)],
        };
        await using var host = await _people.StartAsync();

        var response = await host.AskAsync();

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await OwnerAnswersHost.CodeAsync(response, "reasonCode")).Should().Be("sdap.access.deny.owner_answers_identity");
        ShouldHaveRead("caller");
    }

    [Fact]
    public async Task AnIdentityThatCannotBeRead_Is503_AndTheBatchIsNotRead()
    {
        World.UserReadFault = new TimeoutException();
        await using var host = await _people.StartAsync();

        await ShouldBeUnavailable(await host.AskAsync());
        ShouldHaveRead("caller");
    }

    // ---- The batch --------------------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(ImportBatchStatus.Loading, true, "loading")]
    [InlineData(ImportBatchStatus.Staged, true, "staged")]
    [InlineData(ImportBatchStatus.Staged, false, "staged")]
    public async Task ABatchTheCallerMayAskAbout_IsAnswered_WithTheStatusRead(ImportBatchStatus status, bool claimed, string said)
    {
        World.BatchRow = OwnerAnswersWorld.BatchIn(status, claimed ? Self : null);
        await using var host = await _people.StartAsync();

        var response = await host.AskAsync();

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await OwnerAnswersHost.CodeAsync(response, "batchStatus")).Should().Be(said);
        World.Reads.Should().Equal(claimed ? ["caller", "batch"] : ["caller", "batch", "proof"]);
    }

    public static TheoryData<string> OtherBatches()
    {
        var data = new TheoryData<string>
        {
            "no such batch", "loading, nobody claimed it", "loading, another identity", "staged, another identity", "loading, no approval",
            "loading, another fallback team", "loading, a team that was not approved",
        };
        foreach (var status in Enum.GetValues<ImportBatchStatus>().Except([ImportBatchStatus.Loading, ImportBatchStatus.Staged]))
            data.Add(status.ToString());
        return data;
    }

    [Theory]
    [MemberData(nameof(OtherBatches))]
    public async Task EveryOtherBatch_IsTheOwnerRoutesOne404_AndNobodyIsRead(string batch)
    {
        World.BatchRow = OtherBatch(batch);
        await using var host = await _people.StartAsync();

        var response = await host.AskAsync();

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        _people.Reads.Should().BeEmpty();
        World.Log.Entries.Should().ContainSingle(entry => !entry.Message.StartsWith("[FLS-READ]", StringComparison.Ordinal))
            .Which.Level.Should().Be(LogLevel.Information);

        // The reference: a batch that does not exist, asked of the owner-answers route.
        World.BatchRow = null;
        var none = await host.Owner.AskAsync();
        none.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await OwnerAnswersHost.BodyWithoutCorrelationAsync(response)).Should().Be(await OwnerAnswersHost.BodyWithoutCorrelationAsync(none));
        response.Headers.ToString().Should().Be(none.Headers.ToString());
    }

    private static Entity? OtherBatch(string batch)
    {
        if (Enum.TryParse<ImportBatchStatus>(batch, out var status))
            return OwnerAnswersWorld.BatchIn(status, Self);

        switch (batch)
        {
            case "no such batch": return null;
            case "loading, nobody claimed it": return OwnerAnswersWorld.BatchIn(ImportBatchStatus.Loading, null);
            case "loading, another identity": return OwnerAnswersWorld.BatchIn(ImportBatchStatus.Loading, Other);
            case "staged, another identity": return OwnerAnswersWorld.BatchIn(ImportBatchStatus.Staged, Other);
            case "loading, no approval":
                var row = OwnerAnswersWorld.LoadingBatch();
                row.Attributes.Remove(ImportBatchStore.ApprovalColumn);
                return row;
            case "loading, another fallback team": return LoadingWith(OwnerAnswersWorld.FallbackTeam, OwnerAnswersWorld.OtherLoader);
            case "loading, a team that was not approved": return LoadingWith(OwnerAnswersWorld.FallbackTeam, null);
            default: throw new ArgumentOutOfRangeException(nameof(batch), batch, null);
        }
    }

    /// <summary>The caller's Loading batch with this team as chosen and as approved; Dataverse leaves an empty column out.</summary>
    private static Entity LoadingWith(Guid? chosen, Guid? approved)
    {
        var row = OwnerAnswersWorld.LoadingBatch();
        if (chosen is { } team)
            row[ImportBatchStore.FallbackTeamColumn] = new EntityReference("team", team);
        if (approved is { } held)
            row[ImportBatchStore.ApprovedFallbackTeamColumn] = new EntityReference("team", held);
        return row;
    }

    /// <summary>The batch holds one of the two teams, and the BFF may not read the column of the other.</summary>
    [Theory]
    [InlineData(ImportBatchStore.FallbackTeamColumn)]
    [InlineData(ImportBatchStore.ApprovedFallbackTeamColumn)]
    public async Task ALoadingBatch_WithATeamTheBffMayNotRead_Is503_AndNobodyIsRead(string column)
    {
        World.BatchRow = column == ImportBatchStore.FallbackTeamColumn
            ? LoadingWith(null, OwnerAnswersWorld.FallbackTeam)
            : LoadingWith(OwnerAnswersWorld.FallbackTeam, null);
        World.ReadGrants.Remove((ImportBatchStore.EntityName, column));
        await using var host = await _people.StartAsync();

        await ShouldBeUnavailable(await host.AskAsync());
        ShouldHaveRead("caller", "batch", "proof");
    }

    [Fact]
    public async Task ALoadingBatch_WithATeamThatIsNoTeam_Is503_AndNobodyIsRead()
    {
        World.BatchRow = OwnerAnswersWorld.LoadingBatch();
        World.BatchRow[ImportBatchStore.FallbackTeamColumn] = World.BatchRow[ImportBatchStore.ApprovedFallbackTeamColumn] = Self;
        await using var host = await _people.StartAsync();

        await ShouldBeUnavailable(await host.AskAsync());
        ShouldHaveRead("caller", "batch");
    }

    [Theory]
    [InlineData("the loader is not proven empty")]
    [InlineData("the batch cannot be read")]
    [InlineData("the loader is no user")]
    public async Task ABatchThatCannotBeJudged_Is503_AndNobodyIsRead(string why)
    {
        World.BatchRow = OwnerAnswersWorld.BatchIn(ImportBatchStatus.Staged, null);
        switch (why)
        {
            case "the loader is not proven empty": World.ReadGrants.Remove((ImportBatchStore.EntityName, ImportBatchStore.LoadedByColumn)); break;
            case "the batch cannot be read": World.BatchReadFault = new TimeoutException(); break;
            default: World.BatchRow[ImportBatchStore.LoadedByColumn] = new EntityReference("team", OwnerAnswersWorld.Loader); break;
        }

        await using var host = await _people.StartAsync();

        await ShouldBeUnavailable(await host.AskAsync());
        _people.Reads.Should().BeEmpty();
    }

    private void ShouldHaveRead(params string[] reads)
    {
        World.Reads.Should().Equal(reads);
        _people.Reads.Should().BeEmpty();
    }

    private static async Task ShouldBeUnavailable(HttpResponseMessage response)
    {
        response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        response.Headers.RetryAfter.Should().NotBeNull();
        (await OwnerAnswersHost.CodeAsync(response)).Should().Be("ONBOARDING_OWNER_ANSWERS_UNAVAILABLE");
    }
}
