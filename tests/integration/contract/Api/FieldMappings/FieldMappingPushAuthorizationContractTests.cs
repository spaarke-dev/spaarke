using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.RateLimiting;
using FluentAssertions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api.FieldMappings;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;

namespace Sprk.Bff.Api.Tests.Api.FieldMappings;

/// <summary>
/// <c>POST /api/v1/field-mappings/push</c> through the REAL <c>MapFieldMappingEndpoints</c>
/// (unified-access-control-r2 task 166, sweep finding S-67).
/// </summary>
/// <remarks>
/// <para><b>What was wrong.</b> The route read the source's mapped fields app-only, queried up to 500 children
/// app-only, and PATCHed every one app-only — for any source id any signed-in caller named. It was latent only because
/// the child query wrapped <c>_…_value</c> twice and Dataverse answered 400; fixing that bug alone would have turned it
/// into a mass write over children of records the caller cannot see. The gate and the fix land together.</para>
/// <para><b>What is real and what is substituted.</b> The mapper, the handler, the mapping engine and the problem
/// shapes are production code. Substituted at module boundaries only: <see cref="CallerRecordAccessProbe"/> (its
/// virtual rights + WhoAmI seams), <see cref="IFieldMappingDataverseService"/>, <see cref="IImpersonatedCommunicationQuery"/>
/// (records the entity set, query string and impersonated user) and <see cref="IGenericEntityService"/> (the entity-set
/// lookup). No HTTP handler is mocked (ADR-038).</para>
/// </remarks>
public partial class FieldMappingPushAuthorizationContractTests
{
    private static readonly Guid MatterId = Guid.Parse("16616616-1111-4000-8000-000000000166");
    private static readonly Guid CallerSystemUserId = Guid.Parse("16616616-2222-4000-8000-000000000166");
    private static readonly Guid ChildA = Guid.Parse("16616616-3333-4000-8000-000000000166");
    private static readonly Guid ChildB = Guid.Parse("16616616-4444-4000-8000-000000000166");

    private static object PushBody(string sourceEntity = "sprk_matter", Guid? sourceId = null, string targetEntity = "sprk_event") =>
        new { sourceEntity, sourceRecordId = sourceId ?? MatterId, targetEntity };

    // =========================================================================================
    // The child query string — the double `_…_value` wrap must not come back
    // =========================================================================================

    [Fact]
    public void BuildChildRecordQuery_WrapsTheLookupExactlyOnce()
    {
        var query = FieldMappingEndpoints.BuildChildRecordQuery("sprk_regardingmatter", MatterId, "sprk_event", 501);

        query.Should().Be($"$filter=_sprk_regardingmatter_value eq {MatterId:D}&$select=sprk_eventid&$top=501");
        query.Should().NotContain("__sprk_", "the old path produced __sprk_regardingmatter_value_value and always 400ed");
    }

    // =========================================================================================
    // The source gate — one 404, and nothing read or written before it
    // =========================================================================================

    public static TheoryData<string> RefusedSourceShapes => new()
    {
        "no-read", "rights-without-read", "probe-throws", "no-token", "caller-unresolvable", "unmapped-source-type",
    };

    [Theory]
    [MemberData(nameof(RefusedSourceShapes))]
    public async Task Push_WhenTheSourceCannotBeAuthorizedAsTheCaller_IsTheUniform404_AndNothingIsReadOrWritten(string shape)
    {
        await using var host = await PushHost.StartAsync();
        host.ArrangeHappyPathData();
        switch (shape)
        {
            case "no-read": break; // nothing granted
            case "rights-without-read": host.Probe.Rights = AccessRights.Write | AccessRights.AppendTo; break;
            case "probe-throws": host.Probe.Rights = AccessRights.Read; host.Probe.Fault = new HttpRequestException("RetrievePrincipalAccess unavailable"); break;
            case "no-token": host.Probe.Rights = AccessRights.Read; break;
            case "caller-unresolvable": host.Probe.Rights = AccessRights.Read; host.Probe.SystemUserId = null; break;
            case "unmapped-source-type": host.Probe.Rights = AccessRights.Read; break;
        }

        var request = Authenticated(shape == "unmapped-source-type" ? PushBody("sprk_unmappedthing") : PushBody());
        if (shape == "no-token")
        {
            request.Headers.Authorization = null;
        }

        var response = await host.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        var body = await response.Content.ReadAsStringAsync();
        Normalize(body).Should().Be(Normalize(await UnknownSourceBodyAsync()),
            "an unreadable, unmapped or unidentifiable source answers exactly as a source that does not exist");
        body.Should().NotContain(MatterId.ToString());
        host.VerifyNothingReadOrWritten();
    }

    private static async Task<string> UnknownSourceBodyAsync()
    {
        await using var host = await PushHost.StartAsync();
        var response = await host.SendAsync(Authenticated(PushBody(sourceId: Guid.NewGuid())));
        return await response.Content.ReadAsStringAsync();
    }

    // =========================================================================================
    // The authorized push — children read and written AS THE CALLER
    // =========================================================================================

    [Fact]
    public async Task Push_ForAReadableSource_QueriesAndWritesTheChildrenImpersonatingTheCaller()
    {
        await using var host = await PushHost.StartAsync();
        host.Probe.Rights = AccessRights.Read;
        host.ArrangeHappyPathData();

        var response = await host.SendAsync(Authenticated(PushBody()));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var json = JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
        json["updatedCount"]!.GetValue<int>().Should().Be(2);

        host.ProbedSources.Should().Equal(new[] { ("sprk_matters", MatterId) }, "the SOURCE is asked as the caller, by its entity set");
        host.ChildQueries.Should().ContainSingle().Which.Should().Be(
            ("sprk_events", $"$filter=_sprk_regardingmatter_value eq {MatterId:D}&$select=sprk_eventid&$top=501", CallerSystemUserId));
        host.FieldMappings.Verify(f => f.UpdateExistingRecordFieldsAsync(
            "sprk_event", ChildA, It.IsAny<Dictionary<string, object?>>(), CallerSystemUserId, It.IsAny<CancellationToken>()), Times.Once);
        host.FieldMappings.Verify(f => f.UpdateExistingRecordFieldsAsync(
            "sprk_event", ChildB, It.IsAny<Dictionary<string, object?>>(), CallerSystemUserId, It.IsAny<CancellationToken>()), Times.Once);
        host.FieldMappings.Verify(f => f.UpdateExistingRecordFieldsAsync(
            It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<Dictionary<string, object?>>(), null, It.IsAny<CancellationToken>()),
            Times.Never, "no app-only child write remains on this route");
        host.FieldMappings.Verify(f => f.QueryChildRecordIdsAsync(
            It.IsAny<string>(), It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()),
            Times.Never, "the app-only child query (and its double-prefix bug) is no longer on this path");
    }

    [Theory(DisplayName = "rules-engine 405b: a push that would set a renewal Task to Completed is refused for that child by the route itself while renewals are on; while they are off it is written as before. Each child's stamps are read once in both positions, for whether it is a notice on a right (task 405d)")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Push_CompletingARenewalTask_FollowsTheSwitch(bool renewalsOn)
    {
        var stamps = new Sprk.Bff.Api.Tests.TestInfrastructure.RenewalStampReads { RenewalsOn = renewalsOn };
        stamps.MemberKeys[ChildA] = Sprk.Bff.Api.Tests.TestInfrastructure.RenewalStampReads.RenewalDue;
        await using var host = await PushHost.StartAsync(configure: services => services.AddSingleton(stamps.Renewals));
        stamps.On(host.Entities);
        host.Probe.Rights = AccessRights.Read;
        host.ExtraSourceAttributes.Add("statuscode");
        host.ArrangeHappyPathData(
            rules: [PushHost.Rule("statuscode", FieldMappingFieldType.OptionSet, "statuscode", FieldMappingFieldType.OptionSet)],
            extraSourceColumns: new() { ["statuscode"] = JsonSerializer.SerializeToElement(EventStatusCode.Completed) });

        var response = await host.SendAsync(Authenticated(PushBody()));
        var text = await response.Content.ReadAsStringAsync();

        response.StatusCode.Should().Be(HttpStatusCode.OK, text);
        JsonNode.Parse(text)!["updatedCount"]!.GetValue<int>().Should().Be(renewalsOn ? 1 : 2, text);
        host.UpdateOnlyWrites.Select(w => w.Id).Should().BeEquivalentTo(renewalsOn ? [ChildB] : new[] { ChildA, ChildB });
        text.Contains("rules.close.use_closure_route", StringComparison.Ordinal).Should().Be(renewalsOn);
        stamps.Asked.Should().HaveCount(2);
    }

    [Theory(DisplayName = "#4428: a push that would complete an engine Task whose type records an Action is refused for that child by the route itself, in both positions of the renewals switch, and the other child is written; the host's own release in force decides")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Push_CompletingATaskThatRecordsAnAction_IsRefusedForThatChild(bool renewalsOn)
    {
        var stamps = new Sprk.Bff.Api.Tests.TestInfrastructure.RenewalStampReads { RenewalsOn = renewalsOn };
        stamps.MemberKeys[ChildA] = stamps.MemberKeys[ChildB] = Sprk.Bff.Api.Tests.TestInfrastructure.RenewalStampReads.BlockMember;
        stamps.TypeCodes[ChildA] = Sprk.Bff.Api.Tests.TestInfrastructure.RenewalStampReads.RecordsAnAction;
        await using var host = await PushHost.StartAsync(configure: services => services.AddSingleton(stamps.Renewals).AddSingleton(stamps.Releases));
        stamps.On(host.Entities);
        host.Probe.Rights = AccessRights.Read;
        host.ExtraSourceAttributes.Add("statuscode");
        host.ArrangeHappyPathData(
            rules: [PushHost.Rule("statuscode", FieldMappingFieldType.OptionSet, "statuscode", FieldMappingFieldType.OptionSet)],
            extraSourceColumns: new() { ["statuscode"] = JsonSerializer.SerializeToElement(EventStatusCode.Completed) });

        var response = await host.SendAsync(Authenticated(PushBody()));
        var text = await response.Content.ReadAsStringAsync();

        response.StatusCode.Should().Be(HttpStatusCode.OK, text);
        JsonNode.Parse(text)!["updatedCount"]!.GetValue<int>().Should().Be(1, text);
        host.UpdateOnlyWrites.Select(w => w.Id).Should().Equal(ChildB);
        text.Should().NotContain(Sprk.Bff.Api.Tests.TestInfrastructure.RenewalStampReads.TheAction);
        var refused = JsonNode.Parse(text)!["errors"]!.AsArray().Should().ContainSingle().Subject!;
        refused["error"]!.GetValue<string>().Should().Be("Not written: this task is completed in the docket task list with Close, so that its next steps are started.");
        refused["reasonCode"]!.GetValue<string>().Should().Be("rules.close.use_closure_route");
        stamps.ReleaseReads.Should().Be(2);
    }

    [Fact]
    public async Task Push_ChildrenTheCallerCannotSee_NeverEnterTheResult()
    {
        // Dataverse, impersonating the caller, returns only the children they may read. The route must report on
        // exactly that set — no count, error or field result for a hidden child.
        await using var host = await PushHost.StartAsync();
        host.Probe.Rights = AccessRights.Read;
        host.ArrangeHappyPathData(visibleChildren: new[] { ChildA });

        var response = await host.SendAsync(Authenticated(PushBody()));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var text = await response.Content.ReadAsStringAsync();
        JsonNode.Parse(text)!["totalRecords"]!.GetValue<int>().Should().Be(1);
        text.Should().NotContain(ChildB.ToString());
        host.FieldMappings.Verify(f => f.UpdateExistingRecordFieldsAsync(
            It.IsAny<string>(), ChildB, It.IsAny<Dictionary<string, object?>>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    // =========================================================================================
    // #2253 fix round 3 (F1): the push end to end through the REAL impersonated seam and Web API service
    // =========================================================================================

    [Fact]
    public async Task Push_ThroughTheRealImpersonatedSeam_ReadsTheMetadataPaths_AndWritesTheChildren()
    {
        // The strict IImpersonatedCommunicationQuery mock hid #2253 round 1's regression: the URL guard refused the
        // push's own metadata paths, and every push answered 500. Here only Dataverse itself is stood in for.
        var dataverse = new FakeDataverse(request =>
        {
            var path = Uri.UnescapeDataString(request.RequestUri!.AbsolutePath);
            if (path.EndsWith("EntityDefinitions(LogicalName='sprk_matter')/Attributes", StringComparison.Ordinal))
            {
                return Rows(
                    new { LogicalName = "sprk_matterid", AttributeType = "Uniqueidentifier", IsValidODataAttribute = true, IsSecured = false },
                    new { LogicalName = "sprk_clientreference", AttributeType = "String", IsValidODataAttribute = true, IsSecured = false });
            }

            if (path.EndsWith("EntityDefinitions(LogicalName='sprk_event')/ManyToOneRelationships", StringComparison.Ordinal))
            {
                return Rows(new
                {
                    ReferencingAttribute = "sprk_regardingmatter",
                    ReferencedEntity = "sprk_matter",
                    ReferencingEntityNavigationPropertyName = "sprk_regardingmatter",
                });
            }

            if (path.EndsWith("/sprk_matters", StringComparison.Ordinal))
            {
                return Rows(new { sprk_matterid = MatterId, sprk_clientreference = "REF-166" });
            }

            if (path.EndsWith("/sprk_events", StringComparison.Ordinal))
            {
                return Rows(new { sprk_eventid = ChildA }, new { sprk_eventid = ChildB });
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        await using var host = await PushHost.StartAsync(dataverse);
        host.Probe.Rights = AccessRights.Read;
        host.ArrangeHappyPathData();

        var response = await host.SendAsync(Authenticated(PushBody()));
        var text = await response.Content.ReadAsStringAsync();

        response.StatusCode.Should().Be(HttpStatusCode.OK, text);
        JsonNode.Parse(text)!["updatedCount"]!.GetValue<int>().Should().Be(2);

        dataverse.Requests.Select(r => Uri.UnescapeDataString(r.Uri.AbsolutePath)).Should().BeEquivalentTo(new[]
        {
            "/api/data/v9.2/EntityDefinitions(LogicalName='sprk_matter')/Attributes",
            "/api/data/v9.2/sprk_matters",
            "/api/data/v9.2/sprk_matters",
            "/api/data/v9.2/EntityDefinitions(LogicalName='sprk_event')/ManyToOneRelationships",
            "/api/data/v9.2/sprk_events",
        });
        // Task 067: sprk_regardingmatter is a listed Filing edge, so after the caller's own read of the source the same one row is
        // read app-only for exactly its mapped column; every other read, metadata included, impersonates the caller.
        var appOnly = dataverse.Requests.Should().ContainSingle(r => r.CallerId == null).Subject;
        Uri.UnescapeDataString(appOnly.Uri.Query).Should()
            .Be($"?$select=sprk_clientreference,sprk_matterid&$filter=sprk_matterid eq {MatterId:D}&$top=1");
        dataverse.Requests.Where(r => r != appOnly).Should().OnlyContain(r => r.CallerId == CallerSystemUserId.ToString(),
            "every other read on the push, metadata included, impersonates the caller");
        host.FieldMappings.Verify(f => f.UpdateExistingRecordFieldsAsync(
            "sprk_event", ChildA, It.IsAny<Dictionary<string, object?>>(), CallerSystemUserId, It.IsAny<CancellationToken>()), Times.Once);
        host.FieldMappings.Verify(f => f.UpdateExistingRecordFieldsAsync(
            "sprk_event", ChildB, It.IsAny<Dictionary<string, object?>>(), CallerSystemUserId, It.IsAny<CancellationToken>()), Times.Once);
    }

    private static HttpResponseMessage Rows(params object[] rows) => new(HttpStatusCode.OK)
    {
        // Default options, not JsonContent's web (camelCase) ones: Dataverse's property names are as written.
        Content = JsonContent.Create(new { value = rows }, options: new JsonSerializerOptions()),
    };

    /// <summary>Stands in for Dataverse; records each request's URI and impersonated caller.</summary>
    private sealed class FakeDataverse(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<(Uri Uri, string? CallerId)> Requests { get; } = new();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add((request.RequestUri!,
                request.Headers.TryGetValues(DataverseImpersonation.CallerIdHeader, out var values) ? values.Single() : null));
            return Task.FromResult(respond(request));
        }
    }

    // =========================================================================================
    // Task 166 r2: the SOURCE's mapped fields are read AS THE CALLER (field-level security applies)
    // =========================================================================================

    [Fact]
    public void BuildSourceRecordQuery_SelectsTheMappedFieldsOfExactlyTheAuthorizedRow()
    {
        var query = FieldMappingEndpoints.BuildSourceRecordQuery(
            "sprk_matter", MatterId, ["sprk_clientreference", "bad field')", "sprk_name"]);

        query.Should().Be(
            $"$select=sprk_clientreference,sprk_name,sprk_matterid&$filter=sprk_matterid eq {MatterId:D}&$top=1",
            "a rule field that is not a logical name is never interpolated into the caller's query");
    }

    /// <summary>Task 067 C2 (must not fire): through a lookup that is not a listed Filing edge, the source is read only as the
    /// caller.</summary>
    [Fact]
    public async Task Push_ThroughALookupThatIsNotAFilingEdge_ReadsTheSourceFieldsAsTheCaller_NeverAppOnly()
    {
        await using var host = await PushHost.StartAsync();
        host.Probe.Rights = AccessRights.Read;
        host.ArrangeHappyPathData(lookupsToSource: [NonFilingLookup]);

        var response = await host.SendAsync(Authenticated(PushBody()));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        host.SourceReads.Should().Equal(new[]
        {
            ("sprk_matters", (string?)$"$select=sprk_clientreference,sprk_matterid&$filter=sprk_matterid eq {MatterId:D}&$top=1",
             CallerSystemUserId),
        }, "the source row is read through the impersonated seam, as the caller");
        host.FieldMappings.Verify(f => f.RetrieveRecordFieldsAsync(
            It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()), Times.Never,
            "no app-only source read remains on this route");
        host.AppOnly.Reads.Should().BeEmpty("task 067: only a Filing-edge push reads the source's mapped columns app-only");
    }

    // A column under field-level security that the caller cannot read comes back NULL from an impersonated read. Through a
    // lookup that is not a Filing edge, the push must not copy it into children the caller CAN read (task 067 C2).
    [Fact]
    public async Task Push_ThroughALookupThatIsNotAFilingEdge_ASourceColumnTheCallerCannotRead_IsNeverCopiedIntoAChild()
    {
        await using var host = await PushHost.StartAsync();
        host.Probe.Rights = AccessRights.Read;
        host.ArrangeHappyPathData(sourceValue: null, lookupsToSource: [NonFilingLookup]);
        host.AppOnly.ExtraColumns["sprk_clientreference"] = JsonSerializer.SerializeToElement("REF-SECURED");

        var response = await host.SendAsync(Authenticated(PushBody()));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        host.FieldMappings.Verify(f => f.UpdateExistingRecordFieldsAsync(
            It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<Dictionary<string, object?>>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()),
            Times.Never, "a value the caller cannot read is never written anywhere");
        var json = JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
        json["skippedCount"]!.GetValue<int>().Should().Be(2);
        (await response.Content.ReadAsStringAsync()).Should().NotContain("REF-166").And.NotContain("REF-SECURED");
        host.AppOnly.Reads.Should().BeEmpty();
    }

    [Fact]
    public async Task Push_WhenTheCallersSourceReadReturnsNoRow_IsTheUniform404_AndNoChildIsReadOrWritten()
    {
        await using var host = await PushHost.StartAsync();
        host.Probe.Rights = AccessRights.Read;
        host.ArrangeHappyPathData(sourceRowVisible: false);

        var response = await host.SendAsync(Authenticated(PushBody()));

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        Normalize(await response.Content.ReadAsStringAsync()).Should().Be(Normalize(await UnknownSourceBodyAsync()));
        host.ChildQueries.Should().BeEmpty();
        host.FieldMappings.Verify(f => f.UpdateExistingRecordFieldsAsync(
            It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<Dictionary<string, object?>>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()),
            Times.Never);
        host.AppOnly.Reads.Should().BeEmpty("task 067 (C1): a source the caller's own read does not return is never read app-only");
    }

    // =========================================================================================
    // Task 166 r1 (owner round 21 item 3): the parent lookup comes from RELATIONSHIP METADATA
    // =========================================================================================

    [Fact]
    public async Task Push_ToATargetWhoseLookupIsNotTheRegardingConvention_FindsItFromMetadata_MatterToInvoice()
    {
        await using var host = await PushHost.StartAsync();
        host.Probe.Rights = AccessRights.Read;
        host.ArrangeHappyPathData(targetEntity: "sprk_invoice", targetSet: "sprk_invoices", lookupsToSource: ["sprk_matter"]);

        var response = await host.SendAsync(Authenticated(PushBody(targetEntity: "sprk_invoice")));

        response.StatusCode.Should().Be(HttpStatusCode.OK,
            "the live 'Matter to Invoice (Attorney Matrix)' profile works: sprk_invoice names its matter in sprk_matter");
        host.MetadataQueries.Should().Equal(new[]
        {
            // Task 065: the parent lookup is resolved first (it decides the field-secured-source rule); sprk_invoice.sprk_matter
            // is a Filing edge, so the source catalog is read without IsSecured.
            ("EntityDefinitions(LogicalName='sprk_invoice')/ManyToOneRelationships",
             (string?)"$select=ReferencingAttribute,ReferencedEntity,ReferencingEntityNavigationPropertyName", CallerSystemUserId),
            ("EntityDefinitions(LogicalName='sprk_matter')/Attributes",
             (string?)"$select=LogicalName,AttributeType,IsValidODataAttribute", CallerSystemUserId),
        }, "the metadata is read through the same impersonated seam, as the caller; with no lookup rule the source's "
           + "relationships are not read");
        host.ChildQueries.Should().ContainSingle().Which.Should().Be(
            ("sprk_invoices", $"$filter=_sprk_matter_value eq {MatterId:D}&$select=sprk_invoiceid&$top=501", CallerSystemUserId));
    }

    [Fact]
    public async Task Push_ToTheConventionalTarget_ResolvesTheSameLookupFromMetadata()
    {
        await using var host = await PushHost.StartAsync();
        host.Probe.Rights = AccessRights.Read;
        host.ArrangeHappyPathData(lookupsToSource: ["sprk_regardingmatter"]);

        var response = await host.SendAsync(Authenticated(PushBody()));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        host.ChildQueries.Should().ContainSingle().Which.Query.Should().StartWith("$filter=_sprk_regardingmatter_value eq ");
    }

    [Theory]
    [InlineData(0, FieldMappingEndpoints.ParentLookupMissingReasonCode)]
    [InlineData(2, FieldMappingEndpoints.ParentLookupAmbiguousReasonCode)]
    public async Task Push_WhenMetadataNamesNoneOrSeveralLookupsToTheSource_Is409_AndReadsAndWritesNoChild(
        int lookups, string reasonCode)
    {
        await using var host = await PushHost.StartAsync();
        host.Probe.Rights = AccessRights.Read;
        host.ArrangeHappyPathData(lookupsToSource: lookups == 0 ? [] : ["sprk_regardingmatter", "sprk_secondmatter"]);

        var response = await host.SendAsync(Authenticated(PushBody()));

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        JsonNode.Parse(await response.Content.ReadAsStringAsync())!["reasonCode"]!.GetValue<string>().Should().Be(reasonCode);
        host.ChildQueries.Should().BeEmpty("the route never guesses which lookup names the parent");
        host.FieldMappings.Verify(f => f.UpdateExistingRecordFieldsAsync(
            It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<Dictionary<string, object?>>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    /// <summary>
    /// field-mapping-server-write-path-r1 task 043 review round 2 (F1, iv; must-not-fire): only a DOCUMENT source is resolved by the
    /// target's ownership primary order. A matter source whose target has two lookups to it is still the existing 409, with the
    /// same reason code and wording, even where that order (sprk_analysis: sprk_regardingmatter is declared) would name one.
    /// </summary>
    [Fact]
    public async Task Push_FromANonDocumentSource_WithTwoLookupsOnTheTarget_IsStillTheAmbiguous409()
    {
        await using var host = await PushHost.StartAsync();
        host.Probe.Rights = AccessRights.Read;
        host.ArrangeHappyPathData(
            targetEntity: "sprk_analysis", targetSet: "sprk_analysises", lookupsToSource: ["sprk_regardingmatter", "sprk_secondmatter"]);

        var response = await host.SendAsync(Authenticated(PushBody(targetEntity: "sprk_analysis")));

        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.Conflict, body);
        var problem = JsonNode.Parse(body)!;
        problem["reasonCode"]!.GetValue<string>().Should().Be(FieldMappingEndpoints.ParentLookupAmbiguousReasonCode);
        problem["detail"]!.GetValue<string>().Should().Be(
            "'sprk_analysis' has 2 lookups to 'sprk_matter', so which one names the parent is ambiguous. Nothing was updated.");
        host.ChildQueries.Should().BeEmpty("the route never guesses which lookup names the parent");
        host.FieldMappings.Verify(f => f.UpdateExistingRecordFieldsAsync(
            It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<Dictionary<string, object?>>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Theory]
    [InlineData("sprk_event')/x?$filter=('")]
    [InlineData("sprk event")]
    public async Task Push_WithANonLogicalNameEntity_Is400_AndNothingIsAsked(string targetEntity)
    {
        await using var host = await PushHost.StartAsync();
        host.Probe.Rights = AccessRights.Read;
        host.ArrangeHappyPathData();

        var response = await host.SendAsync(Authenticated(PushBody(targetEntity: targetEntity)));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest, "an entity name is interpolated into OData and metadata paths");
        host.ProbedSources.Should().BeEmpty();
        host.VerifyNothingReadOrWritten();
        host.MetadataQueries.Should().BeEmpty();
    }

    // field-mapping-server-write-path-r1 task 048 (owner decision 2026-11-04, D-204 extended to updates): a Signal, a Decision
    // Record and a Budget Revision are changed only by their writers. A push aimed at one is refused on the request, with the one
    // message of RecordTableRules.RefuseWriterOnlyTableUpdate, before the source is authorized or anything is read or written.

    [Theory]
    [InlineData("sprk_signal")]
    [InlineData("sprk_decisionrecord")]
    [InlineData("sprk_budgetrevision")]
    [InlineData("sprk_invoicecorrection")]
    [InlineData("sprk_processingjob")]
    [InlineData("sprk_rulesimulation")]
    [InlineData("sprk_docketreminder")]
    [InlineData("sprk_renewalcheck")]
    [InlineData("sprk_notificationoutbox")]
    public async Task Push_ToATableOnlyItsWriterChanges_Is400_AndNothingIsAsked(string targetEntity)
    {
        await using var host = await PushHost.StartAsync();
        host.Probe.Rights = AccessRights.Read;
        host.ArrangeHappyPathData();

        var response = await host.SendAsync(Authenticated(PushBody(targetEntity: targetEntity)));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var problem = JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
        problem["errors"]!["targetEntity"]![0]!.GetValue<string>()
            .Should().Be(Sprk.Bff.Api.Services.RecordCreation.RecordTableRules.ChangedOnlyByItsWriterMessage(targetEntity));
        host.ProbedSources.Should().BeEmpty();
        host.VerifyNothingReadOrWritten();
        host.MetadataQueries.Should().BeEmpty();
    }

    public static TheoryData<string> ImportBatchSecured => ImportBatchSecuredColumnCases.All();

    /// <summary>spaarke-data-onboarding-r1 task 049 (uac-r2 DEF-45): a push whose profile maps onto a column that decides whether an import
    /// batch may load is refused on the request, for each such column, before the profile is read.</summary>
    [Theory]
    [MemberData(nameof(ImportBatchSecured))]
    public async Task Push_ARuleOntoAnImportBatchSecuredColumn_Is400_AndNothingIsAsked(string column)
    {
        const string table = ImportBatchSecuredColumnCases.Table;
        await using var host = await PushHost.StartAsync();
        host.Probe.Rights = AccessRights.Read | AccessRights.Write;
        host.ArrangeHappyPathData(targetEntity: table, targetSet: "sprk_importbatches", lookupsToSource: ["sprk_matter"],
            rules: [PushHost.Rule("sprk_clientreference", 0, column, 0)]);

        var response = await host.SendAsync(Authenticated(PushBody(targetEntity: table)));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        JsonNode.Parse(await response.Content.ReadAsStringAsync())!["errors"]!["targetEntity"]![0]!.GetValue<string>()
            .Should().Be(Sprk.Bff.Api.Services.RecordCreation.RecordTableRules.ChangedOnlyByItsWriterMessage(table));
        host.ProbedSources.Should().BeEmpty();
        host.VerifyNothingReadOrWritten();
    }

    // =========================================================================================
    // 2026-10-06 (dev, class (a)): LOOKUP rules -- read as `_x_value`, written as `{nav}@odata.bind`
    // =========================================================================================
    //
    // Every "Attorney Matrix" profile 500ed: a lookup source field went into $select by its logical name and Dataverse
    // rejected the whole read (400 0x80060888 "Could not find a property named 'sprk_assignedattorney1'"). The write was
    // equally impossible: a lookup cannot be PATCHed by logical name with a raw id.

    private static readonly Guid AttorneyId = Guid.Parse("16616616-5555-4000-8000-000000000166");

    private static Dictionary<string, JsonElement> AttorneyColumns(Guid? attorney, string? name = "Alex Attorney")
    {
        var columns = new Dictionary<string, JsonElement>
        {
            ["_sprk_assignedattorney1_value"] = JsonSerializer.SerializeToElement(attorney?.ToString()),
        };
        if (attorney is not null && name is not null)
        {
            columns["_sprk_assignedattorney1_value" + FieldMappingPushLookups.FormattedValueAnnotation] =
                JsonSerializer.SerializeToElement(name);
        }

        return columns;
    }

    [Fact]
    public void BuildSourceRecordQuery_SelectsALookupAsItsValueProperty_AndEveryOtherFieldByName_AndAnUnknownFieldNotAtAll()
    {
        var attributes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["sprk_assignedattorney1"] = "Lookup",
            ["sprk_client"] = "Customer",
            ["ownerid"] = "Owner",
            ["sprk_clientreference"] = "String",
            ["sprk_status"] = "Picklist",
        };

        var columns = FieldMappingPushLookups.SourceSelectColumns(
            ["sprk_assignedattorney1", "sprk_clientreference", "sprk_client", "ownerid", "sprk_status", "sprk_typo", "bad field')"],
            attributes);
        var query = FieldMappingEndpoints.BuildSourceRecordQuery("sprk_matter", MatterId, columns);

        query.Should().Be(
            "$select=_sprk_assignedattorney1_value,sprk_clientreference,_sprk_client_value,_ownerid_value,sprk_status,sprk_matterid"
            + $"&$filter=sprk_matterid eq {MatterId:D}&$top=1",
            "a lookup's Web API property is _x_value; a field the source does not have must not 400 the whole read");
    }

    [Fact]
    public void ReadableAttributes_ExcludesAColumnThatIsNotAWebApiProperty()
    {
        var rows = new List<Dictionary<string, JsonElement>>
        {
            new() { ["LogicalName"] = JsonSerializer.SerializeToElement("sprk_assignedattorney1"), ["AttributeType"] = JsonSerializer.SerializeToElement("Lookup"), ["IsValidODataAttribute"] = JsonSerializer.SerializeToElement(true) },
            new() { ["LogicalName"] = JsonSerializer.SerializeToElement("sprk_assignedattorney1name"), ["AttributeType"] = JsonSerializer.SerializeToElement("String"), ["IsValidODataAttribute"] = JsonSerializer.SerializeToElement(false) },
        };

        FieldMappingPushLookups.ReadableAttributes(rows).Keys.Should().Equal("sprk_assignedattorney1");
    }

    [Fact]
    public async Task Push_ALookupRule_ReadsTheValueProperty_AndWritesTheTargetsNavigationPropertyBind()
    {
        await using var host = await PushHost.StartAsync();
        // Task 032b-1: this ran Matter to Invoice until the invoice's attorney columns became display copies, which a push never
        // writes (Push_ADisplayCopyRule_IsNeverWritten_MatterToInvoice). The lookup-bind proof is unchanged on the event target,
        // where sprk_assignedtoattorney1 is plain data; the host gives every target the same schema-cased navigation property.
        // The request still opts in (with Write on the source), as before.
        host.Probe.Rights = AccessRights.Read | AccessRights.Write;
        host.ArrangeHappyPathData(
            rules:
            [
                PushHost.Rule("sprk_assignedattorney1", 1, "sprk_assignedtoattorney1", 1),
                PushHost.Rule("sprk_clientreference", 0, "sprk_clientreference", 0),
            ],
            extraSourceColumns: AttorneyColumns(AttorneyId));

        var response = await host.SendAsync(Authenticated(
            new { sourceEntity = "sprk_matter", sourceRecordId = MatterId, targetEntity = "sprk_event", includeAssignedTo = true }));

        response.StatusCode.Should().Be(HttpStatusCode.OK, "a lookup rule's push 500ed here (first seen on the live Matter to Invoice profile)");
        host.SourceReads.Should().ContainSingle().Which.Should().Be(
            ("sprk_matters", (string?)$"$select=_sprk_assignedattorney1_value,sprk_clientreference,sprk_matterid&$filter=sprk_matterid eq {MatterId:D}&$top=1",
             CallerSystemUserId),
            "still read AS THE CALLER (field-level security), now with the lookup's Web API property");
        host.MetadataQueries.Should().Contain(
            ("EntityDefinitions(LogicalName='sprk_matter')/ManyToOneRelationships",
             (string?)FieldMappingPushLookups.RelationshipMetadataQuery, CallerSystemUserId),
            "the referenced table of the source lookup comes from its relationship metadata, read as the caller");
        host.Writes.Should().HaveCount(2);
        host.UpdateOnlyWrites.Should().HaveCount(2).And.OnlyContain(w => w.Table == "sprk_event" && w.ImpersonatedAs == CallerSystemUserId,
            "a child is pushed update-only (a deleted child is never re-created) and still AS THE CALLER");
        host.Writes.Should().AllSatisfy(w => w.Payload.Should().BeEquivalentTo(new Dictionary<string, object?>
        {
            ["sprk_AssignedToAttorney1@odata.bind"] = $"/contacts({AttorneyId:D})",
            ["sprk_clientreference"] = "REF-166",
        }, "a lookup binds through the target's navigation property; the text rule is unchanged"));
    }

    /// <summary>
    /// Task 032b-1 (U3 (c)): the invoice's attorney and paralegal columns are display copies. A push never writes one — not at
    /// Manual Refresh, not when the request opts in to the Assigned-To rules — and the response counts it as a skipped rule. The
    /// plain rule of the same profile is still written.
    /// </summary>
    [Fact]
    public async Task Push_ADisplayCopyRule_IsNeverWritten_MatterToInvoice()
    {
        await using var host = await PushHost.StartAsync();
        host.Probe.Rights = AccessRights.Read | AccessRights.Write;
        host.ArrangeHappyPathData(
            targetEntity: "sprk_invoice", targetSet: "sprk_invoices", lookupsToSource: ["sprk_matter"],
            rules:
            [
                PushHost.Rule("sprk_assignedattorney1", 1, "sprk_assignedtoattorney1", 1),
                PushHost.Rule("sprk_clientreference", 0, "sprk_clientreference", 0),
            ],
            extraSourceColumns: AttorneyColumns(AttorneyId));

        var response = await host.SendAsync(Authenticated(
            new { sourceEntity = "sprk_matter", sourceRecordId = MatterId, targetEntity = "sprk_invoice", includeAssignedTo = true }));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        host.UpdateOnlyWrites.Should().HaveCount(2).And.OnlyContain(w => w.Table == "sprk_invoice" && w.ImpersonatedAs == CallerSystemUserId);
        host.Writes.Should().AllSatisfy(w => w.Payload.Should().BeEquivalentTo(
            new Dictionary<string, object?> { ["sprk_clientreference"] = "REF-166" },
            "the display copy is written by the create only; a push never re-maps it"));
        JsonNode.Parse(await response.Content.ReadAsStringAsync())!["skippedRuleCount"]!.GetValue<int>().Should().Be(1);
    }

    [Fact]
    public async Task Push_AnEmptySourceLookup_IsSkipped_AndTheOtherRulesStillWrite()
    {
        await using var host = await PushHost.StartAsync();
        host.Probe.Rights = AccessRights.Read;
        host.ArrangeHappyPathData(
            rules:
            [
                PushHost.Rule("sprk_assignedattorney1", 1, "sprk_assignedtoattorney1", 1),
                PushHost.Rule("sprk_clientreference", 0, "sprk_clientreference", 0),
            ],
            extraSourceColumns: AttorneyColumns(null));

        var response = await host.SendAsync(Authenticated(PushBody()));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        host.Writes.Should().AllSatisfy(w => w.Payload.Should().BeEquivalentTo(
            new Dictionary<string, object?> { ["sprk_clientreference"] = "REF-166" }));
    }

    [Fact]
    public async Task Push_ALookupThatCanReferenceSeveralTables_IsRefusedOnItsOwn_NeverA500()
    {
        await using var host = await PushHost.StartAsync();
        host.Probe.Rights = AccessRights.Read;
        host.ArrangeHappyPathData(
            rules:
            [
                PushHost.Rule("sprk_client", 1, "sprk_assignedtoattorney1", 1),
                PushHost.Rule("sprk_clientreference", 0, "sprk_clientreference", 0),
            ],
            extraSourceColumns: new Dictionary<string, JsonElement>
            {
                ["_sprk_client_value"] = JsonSerializer.SerializeToElement(AttorneyId.ToString()),
            });

        var response = await host.SendAsync(Authenticated(PushBody()));

        response.StatusCode.Should().Be(HttpStatusCode.OK, "one unresolvable lookup must not fail the whole push");
        host.Writes.Should().HaveCount(2).And.AllSatisfy(w => w.Payload.Should().BeEquivalentTo(
            new Dictionary<string, object?> { ["sprk_clientreference"] = "REF-166" },
            "without the record's own annotation, which table a Customer value is in cannot be known -- never guessed"));
        var results = JsonNode.Parse(await response.Content.ReadAsStringAsync())!["fieldResults"]!.AsArray();
        results.Where(r => r!["sourceField"]!.GetValue<string>() == "sprk_client")
            .Should().NotBeEmpty().And.OnlyContain(r => r!["errorMessage"]!.GetValue<string>().Contains("more than one table"));
    }

    [Fact]
    public async Task Push_ALookupCopiedIntoATextField_WritesTheDisplayName_NotTheId()
    {
        await using var host = await PushHost.StartAsync();
        host.Probe.Rights = AccessRights.Read;
        host.ArrangeHappyPathData(
            rules: [PushHost.Rule("sprk_assignedattorney1", 1, "sprk_description", 0)],
            extraSourceColumns: AttorneyColumns(AttorneyId, "Alex Attorney"));

        var response = await host.SendAsync(Authenticated(PushBody()));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        host.Writes.Should().HaveCount(2).And.AllSatisfy(w => w.Payload.Should().BeEquivalentTo(
            new Dictionary<string, object?> { ["sprk_description"] = "Alex Attorney" }));
    }

    [Fact]
    public async Task Push_ARuleNamingAFieldTheSourceDoesNotHave_DoesNotPoisonTheRead()
    {
        await using var host = await PushHost.StartAsync();
        host.Probe.Rights = AccessRights.Read;
        host.ArrangeHappyPathData(
            rules:
            [
                PushHost.Rule("sprk_assignedattorney1name", 0, "sprk_description", 0),
                PushHost.Rule("sprk_typo", 0, "sprk_description", 0),
                PushHost.Rule("sprk_clientreference", 0, "sprk_clientreference", 0),
            ]);

        var response = await host.SendAsync(Authenticated(PushBody()));

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        host.SourceReads.Should().ContainSingle().Which.Query.Should().Be(
            $"$select=sprk_clientreference,sprk_matterid&$filter=sprk_matterid eq {MatterId:D}&$top=1",
            "an unknown field, or one that is not a Web API property, would 400 the whole read (FAILURE-MODES G-13)");
        host.Writes.Should().HaveCount(2).And.AllSatisfy(w => w.Payload.Should().BeEquivalentTo(
            new Dictionary<string, object?> { ["sprk_clientreference"] = "REF-166" }));
    }

    // =========================================================================================
    // Helpers
    // =========================================================================================

    private static HttpRequestMessage Authenticated(object body)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/field-mappings/push")
        {
            Content = JsonContent.Create(body),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "caller-token");
        request.Headers.Add(PushAuthzTestAuthHandler.CallerHeader, "present");
        return request;
    }

    private static string Normalize(string problemJson)
    {
        var node = JsonNode.Parse(problemJson)!.AsObject();
        node.Remove("traceId");
        node.Remove("correlationId");
        return node.ToJsonString();
    }

    /// <summary><see cref="CallerRecordAccessProbe"/> at its two virtual seams. Like the real probe, no caller token
    /// answers <see cref="AccessRights.None"/> and no systemuserid.</summary>
    internal sealed class SeamProbe : CallerRecordAccessProbe
    {
        private readonly List<(string, Guid)> _probed;

        public SeamProbe(List<(string, Guid)> probed)
            : base(new HttpClient(), new ConfigurationBuilder().Build(), NullLogger<CallerRecordAccessProbe>.Instance)
            => _probed = probed;

        public AccessRights Rights { get; set; } = AccessRights.None;

        public Guid? SystemUserId { get; set; } = CallerSystemUserId;

        public Exception? Fault { get; set; }

        /// <summary>The one source record <see cref="Rights"/> applies to (task 043: a document source sets its own).</summary>
        public Guid RightsOn { get; set; } = MatterId;

        public override Task<AccessRights> GetCallerRightsAsync(
            string? callerBearerToken, string entitySet, Guid recordId, CancellationToken ct = default)
        {
            _probed.Add((entitySet, recordId));
            if (Fault is not null)
            {
                return Task.FromException<AccessRights>(Fault);
            }

            return Task.FromResult(!string.IsNullOrEmpty(callerBearerToken) && recordId == RightsOn ? Rights : AccessRights.None);
        }

        public override Task<Guid?> GetCallerSystemUserIdAsync(string? callerBearerToken, CancellationToken ct = default)
            => Task.FromResult(string.IsNullOrEmpty(callerBearerToken) ? null : SystemUserId);
    }

    /// <summary>A minimal host over the REAL field-mapping mapper.</summary>
    internal sealed class PushHost : IAsyncDisposable
    {
        private WebApplication? _app;
        private HttpClient? _client;

        public List<(string Set, Guid Id)> ProbedSources { get; } = new();

        public List<(string EntitySet, string? Query, Guid Caller)> ChildQueries { get; } = new();

        /// <summary>Every SOURCE-row read (task 166 r2), with the caller it impersonated.</summary>
        public List<(string EntitySet, string? Query, Guid Caller)> SourceReads { get; } = new();

        /// <summary>Every relationship-metadata read (task 166 r1), with the caller it impersonated.</summary>
        public List<(string Path, string? Query, Guid Caller)> MetadataQueries { get; } = new();

        public SeamProbe Probe { get; }

        public Mock<IFieldMappingDataverseService> FieldMappings { get; } = new(MockBehavior.Loose);

        public Mock<IImpersonatedCommunicationQuery> Impersonated { get; } = new(MockBehavior.Strict);

        public Mock<IGenericEntityService> Entities { get; } = new(MockBehavior.Loose);

        /// <summary>Task 067: the app-only read of a Filing-edge push's one source row.</summary>
        public AppOnlySourceRead AppOnly { get; }

        /// <summary>#2253 fix round 3 (F1): when set, the impersonated seam is the REAL
        /// <see cref="DataverseImpersonatedCommunicationQuery"/> over the REAL <see cref="DataverseWebApiService"/>,
        /// and this handler stands in for Dataverse, so a URL guard on that path is exercised, not mocked away.</summary>
        private readonly HttpMessageHandler? _dataverse;

        private PushHost(HttpMessageHandler? dataverse = null)
        {
            Probe = new SeamProbe(ProbedSources);
            _dataverse = dataverse;
            AppOnly = new AppOnlySourceRead(this);
        }

        /// <param name="dataverse">A stand-in for Dataverse behind the REAL impersonated seam (#2253 fix round 3).</param>
        /// <param name="configure">Task 043: registrations added last (e.g. the stated caller for the external document narrowing).</param>
        public static async Task<PushHost> StartAsync(HttpMessageHandler? dataverse = null, Action<IServiceCollection>? configure = null)
        {
            var host = new PushHost(dataverse);
            await host.InitializeAsync(configure);
            return host;
        }

        /// <summary>A one-rule matter→target profile, a source row, the target's lookups to sprk_matter in relationship
        /// metadata (task 166 r1; default: the one sprk_regardingmatter), and the children the CALLER can see.</summary>
        public void ArrangeHappyPathData(
            Guid[]? visibleChildren = null,
            string targetEntity = "sprk_event",
            string targetSet = "sprk_events",
            string[]? lookupsToSource = null,
            string? sourceValue = "REF-166",
            bool sourceRowVisible = true,
            FieldMappingRuleEntity[]? rules = null,
            Dictionary<string, JsonElement>? extraSourceColumns = null)
        {
            FieldMappings
                .Setup(f => f.GetFieldMappingProfileWithRulesAsync("sprk_matter", targetEntity, true, It.IsAny<CancellationToken>()))
                .ReturnsAsync(new FieldMappingProfileEntity
                {
                    Id = Guid.NewGuid(),
                    Name = "Matter to " + targetEntity,
                    SourceEntity = "sprk_matter",
                    TargetEntity = targetEntity,
                    IsActive = true,
                    Rules = rules is null ? [Rule("sprk_clientreference", 0, "sprk_clientreference", 0)] : [.. rules],
                });
            Entities.Setup(e => e.GetEntitySetNameAsync(targetEntity, It.IsAny<CancellationToken>())).ReturnsAsync(targetSet);
            Entities.Setup(e => e.GetEntitySetNameAsync("sprk_matter", It.IsAny<CancellationToken>())).ReturnsAsync("sprk_matters");
            Entities.Setup(e => e.GetEntitySetNameAsync("contact", It.IsAny<CancellationToken>())).ReturnsAsync("contacts");
            // ebilling-r1 #2081: the invoice-family guard reads each pushed child's stored row (app-only) and refuses a missing
            // one, so the children the caller's query found exist here too (no core lookups stored).
            Entities.Setup(e => e.RetrieveAsync(targetEntity, It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((string table, Guid id, string[] _, CancellationToken _) => new Microsoft.Xrm.Sdk.Entity(table, id));
            ArrangeSourceGateRead("sprk_matter");
            FieldMappings
                .Setup(f => f.UpdateExistingRecordFieldsAsync(
                    It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<Dictionary<string, object?>>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
                .Callback((string _, Guid id, Dictionary<string, object?> payload, Guid? _, CancellationToken _) =>
                    Writes.Add((id, new Dictionary<string, object?>(payload))))
                .Returns(Task.CompletedTask);
            // ebilling-r1 #2081: an invoice or line is pushed UPDATE-ONLY (If-Match: *), still as the caller.
            FieldMappings
                .Setup(f => f.UpdateExistingRecordFieldsAsync(
                    It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<Dictionary<string, object?>>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
                .Callback((string table, Guid id, Dictionary<string, object?> payload, Guid? caller, CancellationToken _) =>
                {
                    Writes.Add((id, new Dictionary<string, object?>(payload)));
                    UpdateOnlyWrites.Add((table, id, caller));
                })
                .Returns(Task.CompletedTask);

            // The SOURCE row, as the caller reads it (task 166 r2): a field-secured column the caller cannot read comes
            // back null; a source the caller cannot read comes back as no row.
            Impersonated
                .Setup(q => q.QueryAsync("sprk_matters", It.IsAny<string?>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((string set, string? query, Guid caller, CancellationToken _) =>
                {
                    SourceReads.Add((set, query, caller));
                    if (!sourceRowVisible)
                    {
                        return new List<Dictionary<string, JsonElement>>();
                    }

                    var row = new Dictionary<string, JsonElement>
                    {
                        ["sprk_matterid"] = JsonSerializer.SerializeToElement(MatterId.ToString()),
                        ["sprk_clientreference"] = JsonSerializer.SerializeToElement(sourceValue),
                    };
                    foreach (var (column, value) in extraSourceColumns ?? new Dictionary<string, JsonElement>())
                    {
                        row[column] = value;
                    }

                    return new List<Dictionary<string, JsonElement>> { row };
                });

            var children = visibleChildren ?? new[] { ChildA, ChildB };
            Impersonated
                .Setup(q => q.QueryAsync(
                    It.Is<string>(set => !set.StartsWith("EntityDefinitions", StringComparison.Ordinal) && set != "sprk_matters"),
                    It.IsAny<string?>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((string set, string? query, Guid caller, CancellationToken _) =>
                {
                    ChildQueries.Add((set, query, caller));
                    return children
                        .Select(id => new Dictionary<string, JsonElement> { [$"{targetEntity}id"] = JsonSerializer.SerializeToElement(id.ToString()) })
                        .ToList();
                });

            // Relationship metadata: the target's lookups to sprk_matter, plus unrelated lookups that the parent-lookup
            // match must ignore — one of which a lookup rule binds through (its navigation property is schema-cased).
            var targetRelationships = (lookupsToSource ?? ["sprk_regardingmatter"])
                .Select(attribute => Relationship(attribute, "sprk_matter"))
                .Append(Relationship("sprk_assignedto", "contact"))
                .Append(Relationship("sprk_assignedtoattorney1", "contact", "sprk_AssignedToAttorney1"))
                .ToList();

            // The SOURCE's relationships: a single-table lookup to contact, and a Customer lookup (account OR contact).
            var sourceRelationships = new List<Dictionary<string, JsonElement>>
            {
                Relationship("sprk_assignedattorney1", "contact"),
                Relationship("sprk_assignedattorney2", "contact"),
                Relationship("sprk_client", "account"),
                Relationship("sprk_client", "contact"),
            };

            // The SOURCE's attribute catalog (live shape, 2026-10-06): a lookup's `...name` shadow is not a Web API property.
            // DI-051: each column's IsSecured as SourceColumnSecurity states it (absent: explicitly not secured).
            bool? SecurityOf(string column) => SourceColumnSecurity.TryGetValue(column, out var state) ? state : false;
            List<Dictionary<string, JsonElement>> SourceAttributes() =>
            [
                Attribute("sprk_matterid", "Uniqueidentifier", secured: SecurityOf("sprk_matterid")),
                Attribute("sprk_clientreference", "String", secured: SecurityOf("sprk_clientreference")),
                Attribute("sprk_assignedattorney1", "Lookup", secured: SecurityOf("sprk_assignedattorney1")),
                Attribute("sprk_assignedattorney2", "Lookup", secured: SecurityOf("sprk_assignedattorney2")),
                Attribute("sprk_assignedattorney1name", "String", validOData: false, secured: SecurityOf("sprk_assignedattorney1name")),
                Attribute("sprk_client", "Customer", secured: SecurityOf("sprk_client")),
                .. ExtraSourceAttributes.Select(column => Attribute(column, "String", secured: SecurityOf(column))),
            ];

            Impersonated
                .Setup(q => q.QueryAsync(
                    It.Is<string>(set => set.StartsWith("EntityDefinitions", StringComparison.Ordinal)),
                    It.IsAny<string?>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((string path, string? query, Guid caller, CancellationToken _) =>
                {
                    MetadataQueries.Add((path, query, caller));
                    return path switch
                    {
                        "EntityDefinitions(LogicalName='sprk_matter')/Attributes" => SourceAttributes(),
                        "EntityDefinitions(LogicalName='sprk_matter')/ManyToOneRelationships" => sourceRelationships,
                        _ => targetRelationships,
                    };
                });
        }

        /// <summary>
        /// Task 022 fix round 4 (the mapping-source rule): the source's gate columns as the app-only read returns them — its
        /// owner, and the secure flag on a root. By default an ordinary source: owned by a user, flag explicitly off.
        /// </summary>
        public void ArrangeSourceGateRead(string sourceTable, Microsoft.Xrm.Sdk.EntityReference? owner = null, bool? secureFlag = false)
        {
            Entities.Setup(e => e.RetrieveAsync(sourceTable, It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((string table, Guid id, string[] _, CancellationToken _) =>
                {
                    var row = new Microsoft.Xrm.Sdk.Entity(table, id)
                    {
                        ["ownerid"] = owner ?? new Microsoft.Xrm.Sdk.EntityReference("systemuser", SourceOwnerUserId),
                    };
                    if (secureFlag is { } flag)
                        row["sprk_issecure"] = flag;
                    return row;
                });
        }

        /// <summary>
        /// DI-051: the <c>IsSecured</c> the source catalog states for a column, by logical name: true or false, or null to leave the
        /// property out. A column not listed is explicitly not secured.
        /// </summary>
        public Dictionary<string, bool?> SourceColumnSecurity { get; } = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>The user who owns the source in <see cref="ArrangeSourceGateRead"/> by default.</summary>
        public static readonly Guid SourceOwnerUserId = Guid.Parse("02200000-0000-4000-8000-0000000000a1");

        /// <summary>Every child PATCH, with a copy of its payload.</summary>
        public List<(Guid Id, Dictionary<string, object?> Payload)> Writes { get; } = new();

        /// <summary>The writes that went through the update-only overload (<c>If-Match: *</c>), with the user they acted as.</summary>
        public List<(string Table, Guid Id, Guid? ImpersonatedAs)> UpdateOnlyWrites { get; } = new();

        internal static FieldMappingRuleEntity Rule(string sourceField, int sourceType, string targetField, int targetType) => new()
        {
            Id = Guid.NewGuid(),
            Name = $"{sourceField}->{targetField}",
            SourceField = sourceField,
            SourceFieldType = sourceType,
            TargetField = targetField,
            TargetFieldType = targetType,
            MappingType = 0,
            ExecutionOrder = 1,
            IsActive = true,
            // Task 040 (FR-23): a push applies Copy rules set to Manual Refresh; a rule left at One Time is not pushed.
            SyncMode = Spaarke.Dataverse.SyncMode.ManualRefresh,
        };

        private static Dictionary<string, JsonElement> Relationship(
            string referencingAttribute, string referencedEntity, string? navigationProperty = null) => new()
            {
                ["ReferencingAttribute"] = JsonSerializer.SerializeToElement(referencingAttribute),
                ["ReferencedEntity"] = JsonSerializer.SerializeToElement(referencedEntity),
                ["ReferencingEntityNavigationPropertyName"] = JsonSerializer.SerializeToElement(navigationProperty ?? referencingAttribute),
            };

        /// <summary>A source catalog row. DI-051: <paramref name="secured"/> is the column's <c>IsSecured</c>; null leaves the
        /// property out (its security cannot be told).</summary>
        internal static Dictionary<string, JsonElement> Attribute(string logicalName, string type, bool validOData = true, bool? secured = false)
        {
            var row = new Dictionary<string, JsonElement>
            {
                ["LogicalName"] = JsonSerializer.SerializeToElement(logicalName),
                ["AttributeType"] = JsonSerializer.SerializeToElement(type),
                ["IsValidODataAttribute"] = JsonSerializer.SerializeToElement(validOData),
            };
            if (secured is { } isSecured)
                row["IsSecured"] = JsonSerializer.SerializeToElement(isSecured);
            return row;
        }

        public void VerifyNothingReadOrWritten()
        {
            FieldMappings.Verify(f => f.GetFieldMappingProfileWithRulesAsync(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()), Times.Never);
            FieldMappings.Verify(f => f.RetrieveRecordFieldsAsync(
                It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()), Times.Never);
            FieldMappings.Verify(f => f.UpdateExistingRecordFieldsAsync(
                It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<Dictionary<string, object?>>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()), Times.Never);
            ChildQueries.Should().BeEmpty("no child query — as the caller or app-only — before the source is authorized");
            SourceReads.Should().BeEmpty("no source read — as the caller or app-only — before the source is authorized");
            AppOnly.Reads.Should().BeEmpty("task 067 (C1): no app-only read of the source's mapped columns before the source is authorized");
        }

        /// <summary>Task 067 (C7): every line the host logged, level and formatted message.</summary>
        public List<(LogLevel Level, string Message)> Logs { get; } = new();

        /// <summary>Task 067: further String columns the source catalog lists (e.g. an access-model column a rule reads).</summary>
        public List<string> ExtraSourceAttributes { get; } = new();

        private sealed class LogCapture(List<(LogLevel Level, string Message)> lines) : ILoggerProvider, ILogger
        {
            public ILogger CreateLogger(string categoryName) => this;

            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            {
                lock (lines)
                    lines.Add((logLevel, formatter(state, exception)));
            }

            public void Dispose()
            {
            }
        }

        /// <summary>
        /// Task 067: the app-only source read (<see cref="IAppOnlyCommunicationQuery"/>). By default it answers what the caller's
        /// own source read answers for the same set and query (so an ordinary test sees one view), plus <see cref="ExtraColumns"/>:
        /// the values the app-only read returns that the caller's read does not (a column under field security). It records every
        /// read; the replayed caller read is not added to <see cref="SourceReads"/>.
        /// </summary>
        internal sealed class AppOnlySourceRead(PushHost host) : IAppOnlyCommunicationQuery
        {
            public List<(string EntitySet, string? Query)> Reads { get; } = new();

            public Dictionary<string, JsonElement> ExtraColumns { get; } = new(StringComparer.OrdinalIgnoreCase);

            /// <summary>When set, the app-only read returns no row (the record is gone app-only).</summary>
            public bool ReturnsNoRow { get; set; }

            public async Task<IReadOnlyList<Dictionary<string, JsonElement>>> QueryAsync(string entitySetName, string? odataQuery, CancellationToken ct)
            {
                Reads.Add((entitySetName, odataQuery));
                if (ReturnsNoRow)
                    return [];

                var before = host.SourceReads.Count;
                var rows = await host.Impersonated.Object.QueryAsync(entitySetName, odataQuery, CallerSystemUserId, ct);
                if (host.SourceReads.Count > before)
                    host.SourceReads.RemoveAt(host.SourceReads.Count - 1);

                if (rows.Count == 0)
                {
                    // The caller's view hides the row; the app-only read still sees it (ordinary tests never reach here: the
                    // caller's empty read already answered 404).
                    rows = [new Dictionary<string, JsonElement>()];
                }

                var row = new Dictionary<string, JsonElement>(rows[0], StringComparer.OrdinalIgnoreCase);
                foreach (var (column, value) in ExtraColumns)
                    row[column] = value;
                return [row];
            }
        }

        private async Task InitializeAsync(Action<IServiceCollection>? configure)
        {
            var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
            builder.Logging.ClearProviders();
            builder.Logging.AddProvider(new LogCapture(Logs));
            builder.Services
                .AddAuthentication(o =>
                {
                    o.DefaultAuthenticateScheme = PushAuthzTestAuthHandler.SchemeName;
                    o.DefaultChallengeScheme = PushAuthzTestAuthHandler.SchemeName;
                })
                .AddScheme<AuthenticationSchemeOptions, PushAuthzTestAuthHandler>(PushAuthzTestAuthHandler.SchemeName, _ => { });
            builder.Services.AddAuthorization();
            builder.Services.AddRateLimiter(opt =>
                opt.AddPolicy("dataverse-query", _ => RateLimitPartition.GetNoLimiter("dataverse-query-test")));
            builder.Services.AddSingleton<CallerRecordAccessProbe>(Probe);
            builder.Services.AddSingleton(FieldMappings.Object);
            builder.Services.AddSingleton<IImpersonatedCommunicationQuery>(_dataverse is null
                ? Impersonated.Object
                : new DataverseImpersonatedCommunicationQuery(new OfflineWebApiService(_dataverse)));
            builder.Services.AddSingleton(Entities.Object);
            builder.Services.AddSingleton<IAppOnlyCommunicationQuery>(_dataverse is null
                ? AppOnly
                : new DataverseAppOnlyCommunicationQuery(new OfflineWebApiService(_dataverse)));
            // Batch-4 integration (task 156): the push re-stamps each written child's descendants after its own write —
            // a module boundary here (no child in these tests has descendants); the restamp is not this file's subject.
            builder.Services.AddSingleton(
                new Sprk.Bff.Api.Tests.Integration.DataMutation.CoreAncestorStamping.StampWorld().Restamper);
            // Batch-4 integration (task 158): a push that files a work assignment or project under a secure record secures
            // it; no record in these tests is secure (a module boundary here).
            builder.Services.AddSingleton(Sprk.Bff.Api.Tests.TestInfrastructure.SecureRootFilingGateFixtures.NothingSecure());
            // Task 040 fix round 1: the push's required services, REAL. The Assigned-To classifier reads the bound registry, seeded
            // by the same post-configure the BFF registers (MembershipModule); the family reader runs over the caller-scoped seam;
            // the participation service answers every flag read as unreadable (its Dataverse refuses), so a preview never
            // under-reports a policy.
            builder.Services.AddOptions<Sprk.Bff.Api.Services.Ai.Membership.MembershipOptions>();
            builder.Services.AddSingleton<Microsoft.Extensions.Options.IPostConfigureOptions<Sprk.Bff.Api.Services.Ai.Membership.MembershipOptions>,
                Sprk.Bff.Api.Services.Ai.Membership.MembershipOptionsDefaults>();
            builder.Services.AddSingleton(sp => new Sprk.Bff.Api.Services.Dataverse.RecordFamilyReader(
                sp.GetRequiredService<IImpersonatedCommunicationQuery>(),
                new Microsoft.AspNetCore.DataProtection.EphemeralDataProtectionProvider(),
                Sprk.Bff.Api.Tests.TestInfrastructure.TestLandingColumns.AllPresent(),
                Microsoft.Extensions.Logging.Abstractions.NullLogger<Sprk.Bff.Api.Services.Dataverse.RecordFamilyReader>.Instance));
            builder.Services.AddSingleton(_ => RefusingParticipations());
            configure?.Invoke(builder.Services);

            builder.WebHost.UseTestServer();
            _app = builder.Build();
            _app.UseRouting();
            _app.UseAuthentication();
            _app.UseAuthorization();
            _app.UseRateLimiter();
            _app.MapFieldMappingEndpoints();

            await _app.StartAsync();
            _client = _app.GetTestClient();
        }

        public Task<HttpResponseMessage> SendAsync(HttpRequestMessage request) => _client!.SendAsync(request);

        /// <summary>The REAL participation service over a Dataverse that refuses every read (503): every flag reads unreadable.</summary>
        private static ExternalParticipationService RefusingParticipations()
        {
            var configuration = new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?> { ["Dataverse:ServiceUrl"] = "https://test.crm.dynamics.com" })
                .Build();
            var accessor = new Mock<Microsoft.AspNetCore.Http.IHttpContextAccessor>();
            return new ExternalParticipationService(
                new HttpClient(new RefusingDataverse()) { BaseAddress = new Uri("https://test.crm.dynamics.com/api/data/v9.2/") },
                Mock.Of<Sprk.Bff.Api.Infrastructure.Cache.ITenantCache>(), configuration, new OfflineWebApiService.StaticToken(), accessor.Object,
                NullLogger<ExternalParticipationService>.Instance,
                Sprk.Bff.Api.Tests.Infrastructure.ExternalAccess.AccessibleRecordSetTestFactory.NoFilingEntities());
        }

        /// <summary>A Dataverse that answers every request 503.</summary>
        private sealed class RefusingDataverse : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
                => Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        }

        public async ValueTask DisposeAsync()
        {
            _client?.Dispose();
            if (_app is not null)
            {
                await _app.StopAsync();
                await _app.DisposeAsync();
            }
        }
    }
}

/// <summary>The production <see cref="DataverseWebApiService"/>, built through its protected test constructor with a
/// static token, over a stand-in for Dataverse (#2253 fix round 3, F1).</summary>
internal sealed class OfflineWebApiService(HttpMessageHandler handler) : DataverseWebApiService(
    new HttpClient(handler),
    new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
    {
        ["Dataverse:ServiceUrl"] = "https://test.crm.dynamics.com",
    }).Build(),
    NullLogger<DataverseWebApiService>.Instance,
    new Sprk.Bff.Api.Services.Ai.Membership.NullMembershipCacheInvalidator(
        NullLogger<Sprk.Bff.Api.Services.Ai.Membership.NullMembershipCacheInvalidator>.Instance),
    confidentialClients: null,
    credential: new OfflineWebApiService.StaticToken())
{
    internal sealed class StaticToken : Azure.Core.TokenCredential
    {
        private static readonly Azure.Core.AccessToken Token = new("test-token", DateTimeOffset.MaxValue);

        public override Azure.Core.AccessToken GetToken(Azure.Core.TokenRequestContext requestContext, CancellationToken cancellationToken)
            => Token;

        public override ValueTask<Azure.Core.AccessToken> GetTokenAsync(
            Azure.Core.TokenRequestContext requestContext, CancellationToken cancellationToken) => new(Token);
    }
}

/// <summary>Authenticates a request carrying <see cref="CallerHeader"/> as a caller with an Entra oid.</summary>
public sealed class PushAuthzTestAuthHandler : AuthenticationHandler<AuthenticationSchemeOptions>
{
    public const string SchemeName = "PushAuthzTest";
    public const string CallerHeader = "X-Test-Caller";

    public PushAuthzTestAuthHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : base(options, logger, encoder)
    {
    }

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (!Request.Headers.ContainsKey(CallerHeader))
        {
            return Task.FromResult(AuthenticateResult.NoResult());
        }

        var identity = new ClaimsIdentity(new[] { new Claim("oid", "6f0c1a52-0000-4000-8000-0000000f0166") }, SchemeName);
        return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName)));
    }
}
