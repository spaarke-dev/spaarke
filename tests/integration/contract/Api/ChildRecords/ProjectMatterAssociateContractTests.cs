using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using Sprk.Bff.Api.Api;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Tests.Auth.ChildRecords;
using Xunit;

namespace Sprk.Bff.Api.Tests.Contract.Api.ChildRecords;

/// <summary>
/// spaarkeai-mcp-bff-api-r3 task 028 (FR-16): the contract of <c>PUT /api/v1/child-records/sprk_project/{projectId}/matters/{matterId}</c>
/// for a caller both record decisions allow, through the REAL <c>MapChildRecordEndpoints</c> (<see cref="ProjectMatterLinkHost"/>;
/// its authorization is <see cref="ProjectMatterAssociateAuthTests"/>).
/// </summary>
/// <remarks>
/// Pinned: the write is the caller's own <c>$ref</c> POST (the wizards' request, moved server-side) with an absolute <c>@odata.id</c>;
/// 204 when written and when the pair is already linked (idempotent: a retried wizard shows no warning); Dataverse's refusal and faults
/// in fixed ProblemDetails with a reason code (never Dataverse's text); no app-only client is used; logs carry ids, status and
/// correlation only.
/// </remarks>
public sealed class ProjectMatterAssociateContractTests
{
    private static readonly Guid ProjectId = ProjectMatterAssociateAuthTests.ProjectId;
    private static readonly Guid MatterId = ProjectMatterAssociateAuthTests.MatterId;

    /// <summary>A value Dataverse might echo (a record name in an error message): it must reach no log line and no response.</summary>
    private const string Sentinel = "SENTINEL-028 Acme v. Globex privileged";

    private static HttpRequestMessage Link() =>
        new(HttpMethod.Put, $"/api/v1/child-records/sprk_project/{ProjectId:D}/matters/{MatterId:D}");

    [Fact]
    public async Task Link_AllowedCaller_WritesTheRefAsTheCaller_Returns204()
    {
        await using var host = await ProjectMatterLinkHost.StartAsync();
        host.GrantBoth();

        var response = await host.SendAsync(Link());

        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        var write = host.User.Requests.Should().ContainSingle().Subject;
        write.Method.Should().Be("POST");
        write.Path.Should().Be($"/api/data/v9.2/sprk_projects({ProjectId:D})/sprk_Project_Matter_nn/$ref");
        JsonDocument.Parse(write.Body!).RootElement.GetProperty("@odata.id").GetString().Should().Be(
            $"{ProjectMatterLinkHost.EnvironmentUrl}/api/data/v9.2/sprk_matters({MatterId:D})",
            "Dataverse requires an absolute URL in a $ref's @odata.id");
        host.AppOnly.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Link_SecondIdenticalCall_AlreadyLinked_Returns204()
    {
        await using var host = await ProjectMatterLinkHost.StartAsync();
        host.GrantBoth();

        var first = await host.SendAsync(Link());
        // Dataverse answers a duplicate association with an error; the pair is linked.
        host.User.PostAnswer = DataverseUserResponse.Fail(400, DataverseUserClientErrorCodes.BadRequest, "Cannot insert duplicate key.");
        host.User.Linked = true;
        var second = await host.SendAsync(Link());

        first.StatusCode.Should().Be(HttpStatusCode.NoContent);
        second.StatusCode.Should().Be(HttpStatusCode.NoContent, "a retried wizard must not show a warning");
        host.User.Requests.Select(r => r.Method).Should().Equal("POST", "POST", "GET");
        host.User.Requests[2].Path.Should().Be(
            $"sprk_projects({ProjectId:D})/sprk_Project_Matter_nn?$select=sprk_matterid&$filter=sprk_matterid eq {MatterId:D}&$top=1",
            "the read-back is the caller's own read of the pair");
    }

    [Theory]
    [InlineData(500, DataverseUserClientErrorCodes.ServiceError)]
    [InlineData(429, DataverseUserClientErrorCodes.RateLimited)]
    [InlineData(400, DataverseUserClientErrorCodes.BadRequest)]
    [InlineData(0, DataverseUserClientErrorCodes.OboExchangeFailed)]
    public async Task Link_DataverseFault_NotLinked_Is503WithReasonCode_AndFixedText(int status, string code)
    {
        await using var host = await ProjectMatterLinkHost.StartAsync();
        host.GrantBoth();
        host.User.PostAnswer = DataverseUserResponse.Fail(status, code, Sentinel);

        var response = await host.SendAsync(Link());

        response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        var json = (await response.Content.ReadFromJsonAsync<JsonObject>())!;
        json["reasonCode"]!.GetValue<string>().Should().Be(ChildRecordEndpoints.LinkUnavailableCode);
        json["detail"]!.GetValue<string>().Should().Be(ChildRecordEndpoints.LinkUnavailableDetail);
        json.ToJsonString().Should().NotContain("SENTINEL-028", "never Dataverse's own text (ADR-019)");
    }

    [Fact]
    public async Task Link_ReadBackFails_TheWritesOwnFailureIsAnswered()
    {
        await using var host = await ProjectMatterLinkHost.StartAsync();
        host.GrantBoth();
        host.User.PostAnswer = DataverseUserResponse.Fail(503, DataverseUserClientErrorCodes.ServiceError, "down");
        host.User.ReadFailure = DataverseUserResponse.Fail(503, DataverseUserClientErrorCodes.ServiceError, "down");

        var response = await host.SendAsync(Link());

        response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable, "a failed read-back is never read as 'already linked'");
    }

    [Theory]
    [InlineData(403)]
    [InlineData(401)]
    public async Task Link_DataverseRefusesTheCaller_Is403WithTheFiltersBody(int status)
    {
        await using var host = await ProjectMatterLinkHost.StartAsync();
        host.GrantBoth();
        host.User.PostAnswer = DataverseUserResponse.Fail(status, DataverseUserClientErrorCodes.AccessDenied, Sentinel);

        var response = await host.SendAsync(Link());

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var json = (await response.Content.ReadFromJsonAsync<JsonObject>())!;
        json["reasonCode"]!.GetValue<string>().Should().Be("sdap.access.deny.insufficient_rights");
        json.ToJsonString().Should().NotContain("SENTINEL-028");
    }

    [Fact]
    public async Task Link_DataverseRefuses_ButPairAlreadyLinked_Returns204()
    {
        // Dataverse refuses the write (the caller lacks the right to re-create it) yet the caller's own read finds the pair
        // linked: the link the caller asked for exists, so the answer is 204 and not a 403 the wizard would show as a failure.
        await using var host = await ProjectMatterLinkHost.StartAsync();
        host.GrantBoth();
        host.User.PostAnswer = DataverseUserResponse.Fail(403, DataverseUserClientErrorCodes.AccessDenied, Sentinel);
        host.User.Linked = true;

        var response = await host.SendAsync(Link());

        response.StatusCode.Should().Be(HttpStatusCode.NoContent, "the pair is already linked, whatever Dataverse said to the write");
        host.User.Requests.Select(r => r.Method).Should().Equal("POST", "GET");
    }

    [Fact]
    public async Task Link_DataverseRefuses_AndPairNotLinked_Returns403()
    {
        await using var host = await ProjectMatterLinkHost.StartAsync();
        host.GrantBoth();
        host.User.PostAnswer = DataverseUserResponse.Fail(403, DataverseUserClientErrorCodes.AccessDenied, Sentinel);
        host.User.Linked = false;

        var response = await host.SendAsync(Link());

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden, "the read-back finds no link, so the refusal stands");
        host.User.Requests.Select(r => r.Method).Should().Equal("POST", "GET");
    }

    [Fact]
    public async Task Link_DataverseAnswers404_IsTheUniform404()
    {
        await using var host = await ProjectMatterLinkHost.StartAsync();
        host.GrantBoth();
        host.User.PostAnswer = DataverseUserResponse.Fail(404, DataverseUserClientErrorCodes.NotFound, Sentinel);

        var response = await host.SendAsync(Link());

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        var json = (await response.Content.ReadFromJsonAsync<JsonObject>())!;
        json["reasonCode"]!.GetValue<string>().Should().Be("sdap.access.deny.record_unavailable");
        json.ToJsonString().Should().NotContain("SENTINEL-028");
    }

    [Fact]
    public async Task Link_EveryOutcome_LogsIdsStatusAndCorrelationOnly_NeverDataversesText()
    {
        await using var host = await ProjectMatterLinkHost.StartAsync();
        host.GrantBoth();

        await host.SendAsync(Link()); // written
        host.User.PostAnswer = DataverseUserResponse.Fail(500, DataverseUserClientErrorCodes.ServiceError, Sentinel);
        await host.SendAsync(Link()); // refused
        host.User.Linked = true;
        await host.SendAsync(Link()); // already linked

        var linkLines = host.Logs.Entries.Where(e => e.Message.Contains("[CHILD-RECORD]", StringComparison.Ordinal)).ToList();
        linkLines.Should().HaveCount(3, "one line per outcome: linked, refused, already linked");
        linkLines.Should().OnlyContain(e => e.Message.Contains(ProjectId.ToString("D")) && e.Message.Contains(MatterId.ToString("D")));
        host.Logs.Entries.Should().NotContain(e => e.Message.Contains("SENTINEL-028"),
            "no log line carries a record name or Dataverse's text (NFR-05)");
        host.Logs.Entries.SelectMany(e => e.Properties.Values).OfType<string>().Should().NotContain(v => v.Contains("SENTINEL-028"));
    }
}
