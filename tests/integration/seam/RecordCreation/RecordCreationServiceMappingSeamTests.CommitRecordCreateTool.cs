using System.Security.Claims;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Sprk.Bff.Api.Api;
using Sprk.Bff.Api.Api.Mcp.LegalOperations.Records;
using Sprk.Bff.Api.Infrastructure.Cache;
using Sprk.Bff.Api.Services.Documents;
using Sprk.Bff.Api.Services.RecordCreation;
using Sprk.Bff.Api.Services.Records;
using Xunit;

namespace Sprk.Bff.Api.Tests.Seam.RecordCreation;

/// <summary>
/// spaarkeai-mcp-bff-api-r3 task 026 (FR-06): the Copilot create (<see cref="CommitRecordCreateTool"/>) maps fields exactly as the
/// child-records route does. Over this harness's REAL resolver, probe and mapping engine (the inferred-source world of
/// ChildRecordMatterProjectCreateSeamTests), the same project payload filed under a matter is created once through the route and once
/// through the tool from a staged draft; the written rows, the inferred mapped value included, are equal.
/// </summary>
public sealed partial class RecordCreationServiceMappingSeamTests
{
    private const string CommitTenant = "26a00000-0000-4000-8000-0000000000aa";
    private const string CommitCallerOid = "26b00000-0000-4000-8000-0000000000bb";

    [Fact]
    public async Task CommitRecordCreate_AProjectFiledUnderAMatter_InfersAndMapsTheSameFieldsAsTheChildRecordsRoute()
    {
        TheGeneralMatter();
        MatterToProjectProfile();
        _onCreate = (created, id, _) =>
        {
            if (RecordTableRules.Find(created)?.AutonumberColumn is { } number)
                _sources[(created, id)] = new Microsoft.Xrm.Sdk.Entity(created, id) { [number] = "N-000001" };
        };
        var payload = JsonSerializer.SerializeToElement(AProjectFiledUnder(GeneralMatter));

        var route = await ChildRecordEndpoints.CreateAsync(
            "sprk_project", payload, _user, Service(), CommitHttp(), NullLogger<Program>.Instance, CancellationToken.None);

        var drafts = new RecordDraftStore(
            new TenantCache(new MemoryDistributedCache(Options.Create(new MemoryDistributedCacheOptions())), NullLogger<TenantCache>.Instance),
            NullLogger<RecordDraftStore>.Instance, TimeProvider.System);
        var owner = RecordDraftOwner.TryCreate(CommitTenant, CommitCallerOid)!;
        var draft = (await drafts.CreateAsync(owner, new RecordDraftNew(RecordDraftKind.Create, "project", new Dictionary<string, string>(), []))).Value!;
        var http = CommitHttp();
        var tool = await CommitRecordCreateTool.RunAsync(
            new Dictionary<string, JsonElement>
            {
                ["draftId"] = JsonSerializer.SerializeToElement(CreateRecordTool.WireIdOf(draft.DraftId)),
                ["payload"] = payload,
            },
            http, http.RequestServices.GetRequiredService<ITenantCache>(), Service(), drafts,
            (_, _, _) => Task.FromResult(new StagedDocumentSaveResult(null, null)), _user, null, NullLogger.Instance, CancellationToken.None);

        ((IStatusCodeHttpResult)route).StatusCode.Should().Be(StatusCodes.Status201Created, DetailOf(route));
        tool.IsError.Should().NotBe(true, JsonSerializer.Serialize(tool.StructuredContent));
        _creates.Should().HaveCount(2, "the route's create and the tool's");
        StringOf(_creates[0].Fields, "sprk_description").Should().Be("From the matter", "the route maps from the inferred source");
        StringOf(_creates[1].Fields, "sprk_description").Should().Be("From the matter", "the tool maps from the same inferred source");
        Canonical(_creates[1].Fields).Should().Be(Canonical(_creates[0].Fields), "the same payload and caller write the same row on both paths");
    }

    /// <summary>One signed-in caller's request, as the route and the MCP host give it (bearer token, tid, oid, the probe service).</summary>
    private HttpContext CommitHttp()
    {
        var services = new ServiceCollection()
            .AddSingleton<Sprk.Bff.Api.Infrastructure.ExternalAccess.CallerRecordAccessProbe>(_probe)
            .AddSingleton<ITenantCache>(new TenantCache(
                new MemoryDistributedCache(Options.Create(new MemoryDistributedCacheOptions())), NullLogger<TenantCache>.Instance))
            .BuildServiceProvider();
        var http = new DefaultHttpContext
        {
            TraceIdentifier = FixedCorrelation,
            RequestServices = services,
            User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("oid", CommitCallerOid), new Claim("tid", CommitTenant)], "Test")),
        };
        http.Request.Headers.Authorization = $"Bearer {CallerToken}";
        return http;
    }

    private static string Canonical(Dictionary<string, object?> fields) =>
        JsonSerializer.Serialize(fields.OrderBy(f => f.Key, StringComparer.Ordinal).ToDictionary(f => f.Key, f => f.Value?.ToString()));
}
