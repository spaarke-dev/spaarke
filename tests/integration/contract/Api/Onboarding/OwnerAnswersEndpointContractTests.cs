using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse.Invariants;
using Spaarke.Dataverse.Onboarding;
using Sprk.Bff.Api.Api.Filters;
using Sprk.Bff.Api.Services.Onboarding;
using Sprk.Bff.Api.Tests.Api.Platform;
using Xunit;
using World = Sprk.Bff.Api.Tests.Integration.Contract.Api.Onboarding.OwnerAnswersWorld;

namespace Sprk.Bff.Api.Tests.Integration.Contract.Api.Onboarding;

/// <summary>
/// <c>POST /api/onboarding/batches/{batchId}/owner-answers</c> (data-onboarding task 015 slice 4e-2): the request it accepts, the shape
/// it answers with, and that the real host serves it. Who may call it is <c>OwnerAnswersRouteAuthTests</c>.
/// </summary>
public sealed class OwnerAnswersEndpointContractTests
{
    private static readonly string A = Guid.Parse("4e2a0000-0000-4000-8000-000000000001").ToString("D");
    private static readonly string Matter = World.Matter.ToString("D");
    private static readonly string Zero = Guid.Empty.ToString("D");

    private readonly World _world = new();

    [Fact]
    public async Task TheAnswers_ComeInTheOrderAsked_AndAreNeverCached()
    {
        await using var host = await _world.StartAsync();
        var ids = Enumerable.Range(0, 4).Select(_ => Guid.NewGuid()).ToArray();

        var response = await host.AskAsync(new
        {
            questions = new object[]
            {
                new { id = ids[0], table = "sprk_event", parents = new[] { new { column = "sprk_regardingmatter", id = World.SecureMatter } } },
                new { id = ids[1], table = "sprk_event", parents = new[] { new { column = "sprk_regardingmatter", id = World.Matter } } },
                new { id = ids[2], table = "sprk_matter", parents = Array.Empty<object>() },
                new { id = ids[3], table = "sprk_event", parents = new[] { new { column = "sprk_regardingmatter", id = World.Matter } } },
            },
        });

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Headers.CacheControl!.NoStore.Should().BeTrue();
        var team = OwnershipTeam();
        var conferring = JsonSerializer.Serialize(new Dictionary<string, string[]>
        {
            ["sprk_event"] =
            [
                "sprk_assignedattorney1", "sprk_assignedattorney2", "sprk_assignedlawfirm1", "sprk_assignedlawfirm2", "sprk_assignedparalegal1",
                "sprk_assignedparalegal2", "sprk_assignedto", "sprk_assignedto1", "sprk_assignedto2", "sprk_assignedtoexternal",
                "sprk_assignedtointernal",
            ],
            ["sprk_matter"] =
            [
                "sprk_assignedattorney1", "sprk_assignedattorney2", "sprk_assignedlawfirm1", "sprk_assignedlawfirm2", "sprk_assignedparalegal1",
                "sprk_assignedparalegal2", "sprk_assignedtoexternal", "sprk_assignedtointernal",
            ],
        });
        (await response.Content.ReadAsStringAsync()).Should().Be(
            $$"""{"batchStatus":"loading","answers":[{"id":"{{ids[0]}}","state":"secure","parents":[{"table":"sprk_matter","id":"{{World.SecureMatter}}"}]},"""
            + $$"""{"id":"{{ids[1]}}","state":"owned","teamId":"{{team}}","parents":[{"table":"sprk_matter","id":"{{Matter}}"}]},"""
            + $$"""{"id":"{{ids[2]}}","state":"refused","code":"record_owner_no_source","parents":[]},"""
            + $$"""{"id":"{{ids[3]}}","state":"owned","teamId":"{{team}}","parents":[{"table":"sprk_matter","id":"{{Matter}}"}]}],"conferringColumns":{{conferring}}}""");
    }

    private static async Task<OwnerAnswersResponse> AnswerAsync(OwnerAnswersHost host, params string[] tables)
    {
        var response = await host.AskAsync(new
        {
            questions = tables.Select(table => new { id = Guid.NewGuid(), table, parents = Array.Empty<object>() }).ToArray(),
        });
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        return (await response.Content.ReadFromJsonAsync<OwnerAnswersResponse>())!;
    }

    [Fact]
    public async Task TheConferringColumns_AreTheCanonicalAndTheEnvironmentsTogether_ForTheTablesAskedAbout()
    {
        _world.BoundConferringColumns = new()
        {
            ["sprk_event"] = ["sprk_ownextra", " sprk_AssignedTo ", " ", null],
            ["sprk_communication"] = ["sprk_ownreader"],
            ["sprk_matter"] = ["sprk_notasked"],
        };
        await using var host = await _world.StartAsync();

        var response = await AnswerAsync(host, "sprk_event", "sprk_document", "sprk_communication", "sprk_event");

        IReadOnlySet<string>? Read(string table) => OwnerAnswersContract.ReadConferringColumns(response, table, OwnerAnswerUse.Write);
        Read("sprk_event").Should().BeEquivalentTo(
            RecordColumnSets.AccessConferringColumns["sprk_event"].Select(c => c.Column).Append("sprk_ownextra"));
        Read("sprk_communication").Should().Equal("sprk_ownreader");
        Read("sprk_document").Should().NotBeNull("neither list names it, which is an answer").And.BeEmpty();
        Read("sprk_matter").Should().BeNull("nobody asked about it");
        response.ConferringColumns!["sprk_event"].Should().BeInAscendingOrder(StringComparer.Ordinal).And.OnlyHaveUniqueItems();
    }

    [Fact]
    public async Task ConferringColumnsThatCannotBeRead_AreLeftOut_AndTheOwnersAreStillAnswered()
    {
        _world.BoundConferringColumnsFault = true;
        await using var host = await _world.StartAsync();

        var response = await host.AskAsync();

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await response.Content.ReadAsStringAsync()).Should().Contain("\"state\":\"owned\"").And.NotContain("conferringColumns");
        _world.AnswersLog.Entries.Should().ContainSingle(e => e.Level == LogLevel.Error);
    }

    private static Guid OwnershipTeam() => TestInfrastructure.OwnershipDirectory.ChildTeam;

    private static string Question(string rest, string? id = null) => $$"""{"questions":[{"id":"{{id ?? A}}",{{rest}}}]}""";

    private static readonly Dictionary<string, string> InvalidBodies = new()
    {
        ["empty"] = "",
        ["not JSON"] = "{",
        ["null"] = "null",
        ["an array"] = "[]",
        ["no questions"] = "{}",
        ["null questions"] = """{"questions":null}""",
        ["zero questions"] = """{"questions":[]}""",
        ["a null question"] = """{"questions":[null]}""",
        ["201 questions"] = $$"""{"questions":[{{string.Join(",", Enumerable.Range(0, 201).Select(_ => $$"""{"id":"{{Guid.NewGuid()}}","table":"contact","parents":[]}"""))}}]}""",
        ["an unknown top-level property"] = $$"""{"questions":[{"id":"{{A}}","table":"contact","parents":[]}],"batchId":"{{A}}"}""",
        ["a repeated property"] = Question("""
            "table":"contact","table":"sprk_matter","parents":[]
            """),
        ["no id"] = """{"questions":[{"table":"contact","parents":[]}]}""",
        ["an all-zero id"] = Question("""
            "table":"contact","parents":[]
            """, Zero),
        ["an id that is no id"] = Question("""
            "table":"contact","parents":[]
            """, "x"),
        ["two questions with one id"] = $$"""{"questions":[{"id":"{{A}}","table":"contact","parents":[]},{"id":"{{A}}","table":"sprk_matter","parents":[]}]}""",
        ["no table"] = Question("\"parents\":[]"),
        ["a null table"] = Question("\"table\":null,\"parents\":[]"),
        ["a table no load writes"] = Question("\"table\":\"sprk_invoice\",\"parents\":[]"),
        ["no parents"] = Question("\"table\":\"contact\""),
        ["null parents"] = Question("\"table\":\"contact\",\"parents\":null"),
        ["a null parent"] = Question("\"table\":\"contact\",\"parents\":[null]"),
        ["an unknown column"] = Question($"\"table\":\"sprk_event\",\"parents\":[{{\"column\":\"sprk_relatedmatter\",\"id\":\"{Matter}\"}}]"),
        ["a message's thread"] = Question($"\"table\":\"sprk_communication\",\"parents\":[{{\"column\":\"sprk_communicationthread\",\"id\":\"{Matter}\"}}]"),
        ["a repeated column"] = Question(
            $"\"table\":\"sprk_event\",\"parents\":[{{\"column\":\"sprk_regardingmatter\",\"id\":\"{Matter}\"}},{{\"column\":\"SPRK_RegardingMatter\",\"id\":\"{A}\"}}]"),
        ["a parent's target table"] = Question(
            $"\"table\":\"sprk_event\",\"parents\":[{{\"column\":\"sprk_regardingmatter\",\"table\":\"sprk_matter\",\"id\":\"{Matter}\"}}]"),
        ["a parent with no id"] = Question("\"table\":\"sprk_event\",\"parents\":[{\"column\":\"sprk_regardingmatter\"}]"),
        ["a parent with an all-zero id"] = Question($"\"table\":\"sprk_event\",\"parents\":[{{\"column\":\"sprk_regardingmatter\",\"id\":\"{Zero}\"}}]"),
        ["a pair with no record"] = Question($"\"table\":\"sprk_event\",\"parents\":[],\"pairTypeId\":\"{A}\""),
        ["a pair with no type"] = Question($"\"table\":\"sprk_event\",\"parents\":[],\"pairRecordId\":\"{A}\""),
        ["a pair with an all-zero record"] = Question($"\"table\":\"sprk_event\",\"parents\":[],\"pairTypeId\":\"{A}\",\"pairRecordId\":\"{Zero}\""),
        ["a pair on a table that holds none"] = Question($"\"table\":\"sprk_document\",\"parents\":[],\"pairTypeId\":\"{A}\",\"pairRecordId\":\"{Matter}\""),
        ["an all-zero acting user"] = Question($"\"table\":\"sprk_event\",\"parents\":[],\"actingUserId\":\"{Zero}\""),
        ["an acting user beside a parent that decides the owner"] = Question(
            $"\"table\":\"sprk_event\",\"parents\":[{{\"column\":\"sprk_regardingmatter\",\"id\":\"{Matter}\"}}],\"actingUserId\":\"{A}\""),
        ["a question of the resolver's own"] = Question("\"table\":\"sprk_event\",\"parents\":[],\"procedureTemplate\":true"),
        ["a valid question beside one that is not"] =
            $$"""{"questions":[{"id":"{{Matter}}","table":"contact","parents":[]},{"id":"{{A}}","table":"nothing","parents":[]}]}""",
    };

    public static TheoryData<string> InvalidNames() => new(InvalidBodies.Keys);

    [Theory]
    [MemberData(nameof(InvalidNames))]
    public async Task ABodyWithOneThingTheRouteDoesNotKnow_IsRefusedWhole(string name)
    {
        await using var host = await _world.StartAsync();

        var response = await PostAsync(host, InvalidBodies[name]);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await OwnerAnswersHost.CodeAsync(response)).Should().Be("ONBOARDING_OWNER_ANSWERS_INVALID_REQUEST");
        (await response.Content.ReadAsStringAsync()).Should().NotContain(A).And.NotContain(Matter, "a refusal never repeats a value");
        _world.Directory.QueriedEntities.Should().BeEmpty("nothing is answered");
    }

    [Fact]
    public async Task ABodyOverTheBound_Is413_WhateverLengthItDeclares()
    {
        await using var host = await _world.StartAsync();
        var large = new string(' ', OwnerAnswersRequestReader.MaxBodyBytes) + "{}";

        foreach (var chunked in new[] { false, true })
        {
            var response = await PostAsync(host, large, chunked);
            response.StatusCode.Should().Be(HttpStatusCode.RequestEntityTooLarge);
            (await OwnerAnswersHost.CodeAsync(response)).Should().Be("ONBOARDING_OWNER_ANSWERS_TOO_LARGE");
        }
    }

    [Fact]
    public async Task TheMostQuestions_WithEveryLookup_FitTheBound()
    {
        var columns = Spaarke.Dataverse.Invariants.OwnershipLookups.ByTable["sprk_document"].Select(l => new { column = l.Column, id = World.Matter }).ToArray();
        var body = JsonSerializer.SerializeToUtf8Bytes(new
        {
            questions = Enumerable.Range(0, 200).Select(_ => new { id = Guid.NewGuid(), table = "sprk_document", parents = columns }).ToArray(),
        });

        body.Length.Should().BeLessThan(OwnerAnswersRequestReader.MaxBodyBytes);
        OwnerAnswersRequestReader.Read(body).Questions.Should().HaveCount(200);
        await Task.CompletedTask;
    }

    [Fact]
    public async Task ABatchTheCallerMayNotAskAbout_IsNotFound_WhateverTheBody()
    {
        _world.BatchRow = World.BatchIn(ImportBatchStatus.Released, null);
        await using var host = await _world.StartAsync();

        (await PostAsync(host, "{")).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    private static Task<HttpResponseMessage> PostAsync(OwnerAnswersHost host, string body, bool chunked = false)
    {
        var client = host.Client();
        HttpContent content = chunked
            ? new StreamContent(new Unseekable(Encoding.UTF8.GetBytes(body)))
            : new StringContent(body, Encoding.UTF8, "application/json");
        return client.PostAsync(string.Format(World.Path, World.Batch), content);
    }

    /// <summary>A body whose length the client does not declare.</summary>
    private sealed class Unseekable(byte[] bytes) : MemoryStream(bytes)
    {
        public override bool CanSeek => false;
    }
}

/// <summary>The route in the REAL host: mapped, authorized, registered, and answering through the real services.</summary>
[Trait("category", "authorization")]
public sealed class OwnerAnswersHostedRouteTests(KeylessProofHost host) : IClassFixture<KeylessProofHost>
{
    [Fact]
    public async Task TheRealHost_ServesTheRoute_BehindItsFilter()
    {
        var path = string.Format(World.Path, World.Batch);
        var world = new World { BatchRow = World.BatchIn(ImportBatchStatus.Staged, null) };
        var entities = world.Entities();
        host.Dataverse.Setup(d => d.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .Returns((QueryExpression query, CancellationToken ct) => entities.RetrieveMultipleAsync(query, ct));
        host.Dataverse.Setup(d => d.RetrieveAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .Returns((string table, Guid id, string[] columns, CancellationToken ct) => entities.RetrieveAsync(table, id, columns, ct));

        (await host.CreateClient().PostAsJsonAsync(path, OwnerAnswersHost.ValidBody)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await host.Caller(roles: "SystemAdmin").PostAsJsonAsync(path, OwnerAnswersHost.ValidBody)).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var response = await host.Caller(roles: OwnerAnswersAuthorizationFilter.AppRoleValue).PostAsJsonAsync(
            path, new { questions = new[] { new { id = Guid.NewGuid(), table = "sprk_matter", parents = Array.Empty<object>() } } });

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        (await response.Content.ReadAsStringAsync()).Should().Contain("\"batchStatus\":\"staged\"").And.Contain("record_owner_no_source");
        host.Dataverse.Verify(d => d.UpdateAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>()), Times.Never);
        host.Dataverse.Verify(d => d.CreateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public void TheRoute_CarriesItsSizeLimit() =>
        TheRoute().Metadata.GetMetadata<IRequestSizeLimitMetadata>()!.MaxRequestBodySize.Should().Be(OwnerAnswersRequestReader.MaxBodyBytes);

    [Fact]
    public void TheRoute_IsRateLimited_AndSaysSo()
    {
        var route = TheRoute();

        route.Metadata.GetMetadata<EnableRateLimitingAttribute>()!.PolicyName.Should().Be("job-submission");
        route.Metadata.GetMetadata<DisableRateLimitingAttribute>().Should().BeNull();
        route.Metadata.GetOrderedMetadata<IProducesResponseTypeMetadata>().Select(m => m.StatusCode)
            .Should().BeEquivalentTo([200, 400, 401, 403, 404, 413, 429, 503]);
    }

    private Endpoint TheRoute() => host.Services.GetServices<EndpointDataSource>().SelectMany(s => s.Endpoints)
        .Where(e => e.Metadata.GetMetadata<IEndpointNameMetadata>()?.EndpointName == "AnswerImportBatchOwners").Distinct().Single();
}
