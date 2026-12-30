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
using Spaarke.Dataverse.Onboarding;
using Sprk.Bff.Api.Api.Filters;
using Sprk.Bff.Api.Services.Onboarding;
using Sprk.Bff.Api.Tests.Api.Platform;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.Contract.Api.Onboarding;

/// <summary>
/// <c>POST /api/onboarding/batches/{batchId}/person-answers</c> (data-onboarding task 035): the request it accepts, the shape it answers
/// with, what it logs, and that the real host serves it. Who may call it is <c>PersonAnswersRouteAuthTests</c>; what it answers is
/// <see cref="PersonAnswersDecisionTests"/>.
/// </summary>
public sealed class PersonAnswersEndpointContractTests
{
    private const string A = "03500000-0000-4000-8000-00000000000a";
    private const string Upn = "quill@example.test";

    private readonly PersonAnswersWorld _world = new();

    [Fact]
    public async Task TheAnswers_ComeInTheOrderAsked_WithIdsAndCodesOnly_AndAreNeverCached()
    {
        var contact = _world.Contact();
        var user = _world.User(Upn, contact);
        var none = _world.User("none@example.test");
        var keyed = _world.Contact("P-1");
        _world.Contact("P-2", state: null);
        _world.Row(keyed)["sprk_externalaccessremovedon"] = DateTime.UtcNow;
        await using var host = await _world.StartAsync();
        var ids = Enumerable.Range(0, 5).Select(_ => Guid.NewGuid()).ToArray();

        var response = await host.AskAsync(new
        {
            entries = new object[]
            {
                new { id = ids[0], sourceKey = "P-1" },
                new { id = ids[1], upn = Upn },
                new { id = ids[2], upn = "none@example.test" },
                new { id = ids[3], sourceKey = "P-2" },
                new { id = ids[4], sourceKey = "P-9" },
            },
        });

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Headers.CacheControl!.NoStore.Should().BeTrue();
        (await response.Content.ReadAsStringAsync()).Should().Be(
            $$"""{"batchStatus":"loading","answers":[{"id":"{{ids[0]}}","state":"resolved","contactId":"{{keyed}}","externalAccessRemoved":true},"""
            + $$"""{"id":"{{ids[1]}}","state":"resolved","contactId":"{{contact}}","userId":"{{user.Id}}","externalAccessRemoved":false},"""
            + $$"""{"id":"{{ids[2]}}","state":"refused","userId":"{{none.Id}}","code":"user-without-contact"},"""
            + $$"""{"id":"{{ids[3]}}","state":"undecided","cause":"record-incomplete"},"""
            + $$"""{"id":"{{ids[4]}}","state":"refused","code":"contact-not-found"}]}""");
    }

    [Fact]
    public async Task EntriesAboutMatches_AreAnsweredBesideTheOthers_InTheOrderAsked()
    {
        var contact = _world.Contact("P-1");
        var pair = Guid.NewGuid();
        _world.ConfirmedPairs.Add(pair);
        await using var host = await _world.StartAsync();
        var ids = Enumerable.Range(0, 3).Select(_ => Guid.NewGuid()).ToArray();

        var response = await host.AskAsync(new { entries = new object[] { Match(ids[0], pair), new { id = ids[1], sourceKey = "P-1" }, Match(ids[2], Guid.NewGuid()) } });

        (await response.Content.ReadAsStringAsync()).Should().Be(
            $$"""{"batchStatus":"loading","answers":[{"id":"{{ids[0]}}","state":"resolved","matchConfirmed":true},"""
            + $$"""{"id":"{{ids[1]}}","state":"resolved","contactId":"{{contact}}","externalAccessRemoved":false},"""
            + $$"""{"id":"{{ids[2]}}","state":"resolved","matchConfirmed":false}]}""");

        static object Match(Guid id, Guid pair) => new
        {
            id,
            match = new
            {
                mapRunId = Guid.NewGuid(),
                mappingVersion = 1,
                mappingHash = new string('a', 64),
                kinds = new[] { "moved" },
                table = "sprk_matter",
                pairId = pair,
                hash = new string('b', 64),
            },
        };
    }

    /// <summary>These answers name no team, so a batch whose team is not proven is answered here; the owner-answers route is unavailable.</summary>
    [Fact]
    public async Task ABatchWhoseFallbackTeamIsNotProven_IsAnswered()
    {
        _world.Base.ReadGrants.RemoveAll(g => ImportBatchSecuredColumns.FallbackTeam.Contains(g.Column));
        await using var host = await _world.StartAsync();

        (await host.AskAsync()).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task ABatchWithoutASourceSystem_IsAnswered_WithItsKeysUndecided()
    {
        _world.Contact("P-1");
        _world.Base.BatchRow!.Attributes.Remove(ImportBatchStore.SourceSystemColumn);
        await using var host = await _world.StartAsync();

        var response = await host.AskAsync();

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await response.Content.ReadAsStringAsync()).Should().Contain("\"state\":\"undecided\",\"cause\":\"configuration\"");
    }

    [Theory]
    [InlineData("answered")]
    [InlineData("a failed read")]
    [InlineData("no customer unit")]
    [InlineData("no proof")]
    [InlineData("a wrong entry")]
    [InlineData("another identity's batch")]
    public async Task LogsAndRefusals_NameNoPersonAndNoKeyAndNoId(string call)
    {
        var oid = Guid.NewGuid();
        var contact = _world.Contact(boundTo: oid);
        var user = _world.User(Upn, contact, oid: oid);
        var keyed = _world.Contact("KEY-77");
        switch (call)
        {
            case "a failed read":
                _world.Fault = (_, _, _) => new InvalidOperationException($"{Upn} KEY-77 {contact} {user.Id}");
                break;
            case "no customer unit": _world.Base.Directory.CustomerBusinessUnitSetting = null; break;
            case "no proof": _world.Base.ReadGrants.Clear(); break;
            case "another identity's batch":
                _world.Base.BatchRow = OwnerAnswersWorld.BatchIn(
                    ImportBatchStatus.Loading, new EntityReference("systemuser", OwnerAnswersWorld.OtherLoader));
                break;
        }

        await using var host = await _world.StartAsync();
        var response = await host.AskAsync(new
        {
            entries = new object[]
            {
                new { id = Guid.NewGuid(), upn = Upn },
                new { id = Guid.NewGuid(), sourceKey = call == "a wrong entry" ? "KEY-77/" : "KEY-77" },
            },
        });

        string[] personal = ["quill", "KEY-77", $"{contact}", $"{user.Id}", $"{keyed}", $"{oid}"];
        var lines = _world.Base.Log.Written;
        if (call != "a wrong entry")
            lines.Should().NotBeEmpty();
        lines.Where(line => personal.Any(value => line.Contains(value, StringComparison.OrdinalIgnoreCase))).Should().BeEmpty();
        if (!response.IsSuccessStatusCode)
        {
            var body = await response.Content.ReadAsStringAsync();
            personal.Should().OnlyContain(value => !body.Contains(value, StringComparison.OrdinalIgnoreCase));
        }

        if (call == "answered")
        {
            _world.Base.Log.Messages.Should()
                .Contain(line => line.EndsWith("(loading): 2 resolved, 0 undecided (), 0 refused ()", StringComparison.Ordinal));
        }
    }

    [Theory]
    [InlineData("a failed read", "read-failed: 3")]
    [InlineData("no proof", "read-unproven: 2")]
    [InlineData("no customer unit", "configuration: 2")]
    [InlineData("a user without a unit and a missing setting of the batch", "configuration: 1, record-incomplete: 1")]
    public async Task TheLog_CountsTheUndecidedAnswersPerCause(string call, string counts)
    {
        _world.User(Upn, _world.Contact());
        _world.User("none@example.test");
        switch (call)
        {
            case "a failed read": _world.Fault = (_, _, _) => new TimeoutException(); break;
            case "no customer unit": _world.Base.Directory.CustomerBusinessUnitSetting = null; break;
            case "no proof": _world.Base.ReadGrants.RemoveAll(grant => grant.Table == "systemuser"); break;
            default:
                _world.UserNamed(Upn).Attributes.Remove("businessunitid");
                _world.Base.BatchRow!.Attributes.Remove(ImportBatchStore.SourceSystemColumn);
                break;
        }

        await using var host = await _world.StartAsync();
        await host.AskAsync(new
        {
            entries = new object[]
            {
                new { id = Guid.NewGuid(), upn = Upn }, new { id = Guid.NewGuid(), upn = "none@example.test" }, new { id = Guid.NewGuid(), sourceKey = "P-1" },
            },
        });

        _world.Base.Log.Messages.Should().Contain(line => line.Contains($" undecided ({counts}), ", StringComparison.Ordinal));
    }

    private static string Entry(string rest, string id = A) => $$"""{"entries":[{"id":"{{id}}"{{(rest.Length == 0 ? "" : "," + rest)}}}]}""";

    private static readonly Dictionary<string, (string Body, string Named)> InvalidBodies = new()
    {
        ["empty"] = ("", "body"),
        ["not JSON"] = ("{", "body"),
        ["null"] = ("null", "entries"),
        ["an array"] = ("[]", "body"),
        ["no entries"] = ("{}", "body"),
        ["null entries"] = ("""{"entries":null}""", "body"),
        ["zero entries"] = ("""{"entries":[]}""", "entries"),
        ["a null entry"] = ("""{"entries":[null]}""", "entries[0]"),
        ["201 entries"] = (
            $$"""{"entries":[{{string.Join(",", Enumerable.Range(0, 201).Select(n => $$"""{"id":"{{Guid.NewGuid()}}","sourceKey":"P-{{n}}"}"""))}}]}""", "entries"),
        ["an unknown top-level property"] = ($$"""{"entries":[{"id":"{{A}}","upn":"a@example.test"}],"batchId":"{{A}}"}""", "body"),
        ["a source system"] = (Entry("\"sourceKey\":\"P-1\",\"sourceSystem\":\"another-system\""), "body"),
        ["a repeated property"] = (Entry("\"upn\":\"a@example.test\",\"upn\":\"b@example.test\""), "body"),
        ["no id"] = ("""{"entries":[{"upn":"a@example.test"}]}""", "body"),
        ["an all-zero id"] = (Entry("\"upn\":\"a@example.test\"", Guid.Empty.ToString()), "entries[0].id"),
        ["an id that is no id"] = (Entry("\"upn\":\"a@example.test\"", "x"), "body"),
        ["two entries with one id"] = (
            $$"""{"entries":[{"id":"{{A}}","upn":"a@example.test"},{"id":"{{A}}","sourceKey":"P-1"}]}""", "entries[1].id"),
        ["neither a name nor a key"] = (Entry(""), "entries[0].upn"),
        ["a name and a key"] = (Entry("\"upn\":\"a@example.test\",\"sourceKey\":\"P-1\""), "entries[0].sourceKey"),
        ["an empty name"] = (Entry("\"upn\":\"\""), "entries[0].upn"),
        ["a name with white space around it"] = (Entry("\"upn\":\"a@example.test \""), "entries[0].upn"),
        ["a name with a control character"] = (Entry("\"upn\":\"a\\u0000@example.test\""), "entries[0].upn"),
        ["a name that is too long"] = (Entry($"\"upn\":\"{new string('a', 257)}\""), "entries[0].upn"),
        ["a name that is no text"] = (Entry("\"upn\":7"), "body"),
        ["an empty key"] = (Entry("\"sourceKey\":\"\""), "entries[0].sourceKey"),
        ["a key with a reserved character"] = (Entry("\"sourceKey\":\"P/1\""), "entries[0].sourceKey"),
        ["a key that is too long"] = (Entry($"\"sourceKey\":\"{new string('k', 101)}\""), "entries[0].sourceKey"),
    };

    public static TheoryData<string> InvalidBodyNames() => new(InvalidBodies.Keys);

    [Theory]
    [MemberData(nameof(InvalidBodyNames))]
    public async Task ABodyWithOneThingTheRouteDoesNotKnow_IsRefusedWhole(string name)
    {
        await using var host = await _world.StartAsync();

        var response = await PostAsync(host, InvalidBodies[name].Body);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await OwnerAnswersHost.CodeAsync(response)).Should().Be("ONBOARDING_PERSON_ANSWERS_INVALID_REQUEST");
        (await OwnerAnswersHost.CodeAsync(response, "detail")).Should().Be($"The request's {InvalidBodies[name].Named} is missing or not valid.");
        _world.Reads.Should().BeEmpty();
    }

    [Fact]
    public async Task ABodyOverTheBound_Is413_WhateverLengthItDeclares()
    {
        await using var host = await _world.StartAsync();
        var large = Entry("\"sourceKey\":\"P-1\"") + new string(' ', PersonAnswersRequestReader.MaxBodyBytes);
        foreach (var chunked in new[] { false, true })
        {
            var response = await PostAsync(host, large, chunked);

            response.StatusCode.Should().Be(HttpStatusCode.RequestEntityTooLarge);
            (await OwnerAnswersHost.CodeAsync(response)).Should().Be("ONBOARDING_PERSON_ANSWERS_TOO_LARGE");
        }
    }

    [Fact]
    public void TheMostEntries_OfTheLongestNames_FitTheBound()
    {
        // Every character written as an escape.
        var body = JsonSerializer.SerializeToUtf8Bytes(new
        {
            entries = Enumerable.Range(0, 200).Select(_ => new { id = Guid.NewGuid(), upn = new string('\u00e9', 256) }).ToArray(),
        });

        body.Length.Should().BeGreaterThan(200 * 256 * 6).And.BeLessThan(PersonAnswersRequestReader.MaxBodyBytes);
        PersonAnswersRequestReader.Read(body).Entries.Should().HaveCount(200);
    }

    [Fact]
    public async Task ABatchTheCallerMayNotAskAbout_IsNotFound_WhateverTheBody()
    {
        _world.Base.BatchRow = OwnerAnswersWorld.BatchIn(ImportBatchStatus.Released, null);
        await using var host = await _world.StartAsync();

        (await PostAsync(host, "{")).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    private static Task<HttpResponseMessage> PostAsync(PersonAnswersHost host, string body, bool chunked = false)
    {
        HttpContent content = chunked
            ? new StreamContent(new Unseekable(Encoding.UTF8.GetBytes(body)))
            : new StringContent(body, Encoding.UTF8, "application/json");
        return host.Owner.Client().PostAsync(string.Format(PersonAnswersWorld.Path, OwnerAnswersWorld.Batch), content);
    }

    /// <summary>A body whose length the client does not declare.</summary>
    private sealed class Unseekable(byte[] bytes) : MemoryStream(bytes)
    {
        public override bool CanSeek => false;
    }
}

/// <summary>The route in the REAL host: mapped, authorized, registered, and answering through the real services.</summary>
[Trait("category", "authorization")]
public sealed class PersonAnswersHostedRouteTests(KeylessProofHost host) : IClassFixture<KeylessProofHost>
{
    [Fact]
    public async Task TheRealHost_ServesTheRoute_BehindItsFilter()
    {
        var path = string.Format(PersonAnswersWorld.Path, OwnerAnswersWorld.Batch);
        var world = new PersonAnswersWorld();
        world.Base.BatchRow![ImportBatchStore.StatusColumn] = new OptionSetValue((int)ImportBatchStatus.Staged);
        var contact = world.Contact("P-1");
        var entities = world.Entities();
        host.Dataverse.Setup(d => d.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .Returns((QueryExpression query, CancellationToken ct) => entities.RetrieveMultipleAsync(query, ct));
        host.Dataverse.Setup(d => d.RetrieveAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .Returns((string table, Guid id, string[] columns, CancellationToken ct) => entities.RetrieveAsync(table, id, columns, ct));

        (await host.CreateClient().PostAsJsonAsync(path, PersonAnswersHost.ValidBody)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await host.Caller(roles: "SystemAdmin").PostAsJsonAsync(path, PersonAnswersHost.ValidBody)).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var response = await host.Caller(roles: OwnerAnswersAuthorizationFilter.AppRoleValue).PostAsJsonAsync(path, PersonAnswersHost.ValidBody);

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        (await response.Content.ReadAsStringAsync()).Should().Contain("\"batchStatus\":\"staged\"").And.Contain($"\"contactId\":\"{contact}\"");
        host.Dataverse.Verify(d => d.UpdateAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>()), Times.Never);
        host.Dataverse.Verify(d => d.CreateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public void TheRoute_IsBoundedAndRateLimited_AndSaysSo()
    {
        var route = host.Services.GetServices<EndpointDataSource>().SelectMany(s => s.Endpoints)
            .Where(e => e.Metadata.GetMetadata<IEndpointNameMetadata>()?.EndpointName == "AnswerImportBatchPeople").Distinct().Single();

        route.Metadata.GetMetadata<IRequestSizeLimitMetadata>()!.MaxRequestBodySize.Should().Be(PersonAnswersRequestReader.MaxBodyBytes);
        route.Metadata.GetMetadata<EnableRateLimitingAttribute>()!.PolicyName.Should().Be("job-submission");
        route.Metadata.GetMetadata<DisableRateLimitingAttribute>().Should().BeNull();
        route.Metadata.GetOrderedMetadata<IProducesResponseTypeMetadata>().Select(m => m.StatusCode)
            .Should().BeEquivalentTo([200, 400, 401, 403, 404, 413, 429, 503]);
    }
}
