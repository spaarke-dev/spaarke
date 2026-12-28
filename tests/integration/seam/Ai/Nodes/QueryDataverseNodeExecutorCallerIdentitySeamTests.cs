// #4179 — the playbook QueryDataverse node evaluates its FetchXML as the run's user.
//
// The query goes through the shared impersonated read (IImpersonatedCommunicationQuery → DataverseWebApiService.
// RetrieveMultipleImpersonatedAsync, MSCRMCallerID = the run's Dataverse systemuserid), so Dataverse returns only the rows
// that user can read. The user comes from the run context alone; a run without one, a query Dataverse refuses to run as
// that user, and any other fault end in a failed, coded NodeOutput, and the node never queries under another identity.
// Spaarke.ArchTests (QueryDataverseNodeImpersonationGuardTests) pins that the executor reaches no app-only row read.

using System.Net;
using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Models.Ai;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Ai.Nodes;
using Xunit;

namespace Sprk.Bff.Api.Tests.Seam.Ai.Nodes;

[Trait("status", "issue-4179")]
public class QueryDataverseNodeExecutorCallerIdentitySeamTests
{
    private static readonly Guid RunUser = Guid.Parse("1d02f31c-1872-f011-b4cb-7c1e52671ad0");
    private static readonly Guid OtherUser = Guid.Parse("aa11bb22-cc33-dd44-ee55-ff6677889900");

    private const string MyEventsFetch =
        "<fetch top=\"50\"><entity name=\"sprk_event\"><attribute name=\"sprk_eventid\"/><attribute name=\"sprk_eventname\"/>"
        + "<attribute name=\"ownerid\"/><attribute name=\"statuscode\"/>"
        + "<filter><condition attribute=\"ownerid\" operator=\"eq-userid\"/>"
        + "<condition attribute=\"createdby\" operator=\"eq\" value=\"{{run.userId}}\"/></filter>"
        + "<link-entity name=\"sprk_matter\" from=\"sprk_matterid\" to=\"sprk_regardingmatter\" alias=\"m\">"
        + "<attribute name=\"sprk_mattername\"/><attribute name=\"sprk_matternumber\"/></link-entity></entity></fetch>";

    // ── must-fire ────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task TheQuery_GoesOut_AsTheRunUsersSystemUserId()
    {
        var (executor, query, entities) = Executor();

        var result = await executor.ExecuteAsync(Context(RunUser), CancellationToken.None);

        result.Success.Should().BeTrue(result.ErrorMessage);
        var call = query.Calls.Should().ContainSingle().Subject;
        call.Caller.Should().Be(RunUser, "the query is evaluated as the run's user");
        call.EntitySet.Should().Be("sprk_events", "the FetchXML root's entity set");
        call.FetchXml.Should().Contain($"operator=\"eq\" value=\"{RunUser}\"", "eq-userid is the run's user")
            .And.Contain($"value=\"{RunUser}\"/>", "{{run.userId}} is the run's user")
            .And.NotContain("eq-userid").And.NotContain("{{run.userId}}");
        entities.Verify(e => e.RetrieveMultipleAsync(It.IsAny<FetchExpression>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task NoContextUser_FailsCoded_WithNoDataverseCall()
    {
        var (executor, query, entities) = Executor();

        var result = await executor.ExecuteAsync(Context(userId: null), CancellationToken.None);

        result.Success.Should().BeFalse();
        result.ErrorCode.Should().Be(QueryDataverseNodeExecutor.NoRunUserCode);
        query.Calls.Should().BeEmpty();
        entities.Invocations.Should().BeEmpty("nothing reaches Dataverse without a run user, not even the time zone or metadata");
    }

    [Fact]
    public async Task APreviousOutputCarryingAUserId_IsNotARunUser()
    {
        var (executor, query, entities) = Executor();
        var previous = new Dictionary<string, NodeOutput>
        {
            ["lookup"] = NodeOutput.Ok(Guid.NewGuid(), "lookup", new { userId = OtherUser.ToString() }),
        };

        var result = await executor.ExecuteAsync(Context(userId: null, previous), CancellationToken.None);

        result.Success.Should().BeFalse("a userId in a previous node's output never becomes the identity the query runs as");
        result.ErrorCode.Should().Be(QueryDataverseNodeExecutor.NoRunUserCode);
        query.Calls.Should().BeEmpty();
        entities.Invocations.Should().BeEmpty();
    }

    [Fact]
    public async Task APreviousOutputCarryingAUserId_DoesNotReplaceTheRunUser()
    {
        var (executor, query, _) = Executor();
        var previous = new Dictionary<string, NodeOutput>
        {
            ["lookup"] = NodeOutput.Ok(Guid.NewGuid(), "lookup", new { userId = OtherUser.ToString() }),
        };

        var result = await executor.ExecuteAsync(Context(RunUser, previous), CancellationToken.None);

        result.Success.Should().BeTrue(result.ErrorMessage);
        var call = query.Calls.Should().ContainSingle().Subject;
        call.Caller.Should().Be(RunUser);
        call.FetchXml.Should().NotContain(OtherUser.ToString());
    }

    [Fact]
    public async Task AnUnmappedCaller_WithNoSystemUserId_FailsCoded_WithNoDataverseCall()
    {
        // The run routes map the caller to a systemuserid before the run starts; an oid with no systemuser (a contact, an
        // external caller, an unknown user) reaches the node as no user, or as the empty id.
        var (executor, query, entities) = Executor();

        var result = await executor.ExecuteAsync(Context(Guid.Empty), CancellationToken.None);

        result.Success.Should().BeFalse();
        result.ErrorCode.Should().Be(QueryDataverseNodeExecutor.NoRunUserCode);
        query.Calls.Should().BeEmpty();
        entities.Invocations.Should().BeEmpty();
    }

    [Fact]
    public async Task ImpersonationRefused_FailsCoded_AndIsNeverRetriedAppOnly()
    {
        var (executor, query, entities) = Executor();
        query.Fault = new DataverseForbiddenException("0x8004a110", "CannotActOnBehalfOfAnotherUser");

        var result = await executor.ExecuteAsync(Context(RunUser), CancellationToken.None);

        result.Success.Should().BeFalse();
        result.ErrorCode.Should().Be(QueryDataverseNodeExecutor.IdentityRefusedCode);
        result.ErrorMessage.Should().Contain("0x8004a110");
        query.Calls.Should().ContainSingle("the refused query is not retried");
        entities.Verify(e => e.RetrieveMultipleAsync(It.IsAny<FetchExpression>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound)]   // a systemuserid Dataverse does not know
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.InternalServerError)]
    public async Task AFaultOnTheImpersonatedQuery_FailsCoded_AndIsNeverRetriedAppOnly(HttpStatusCode status)
    {
        var (executor, query, entities) = Executor();
        query.Fault = new HttpRequestException("fault", inner: null, statusCode: status);

        var result = await executor.ExecuteAsync(Context(RunUser), CancellationToken.None);

        result.Success.Should().BeFalse();
        result.ErrorCode.Should().Be(QueryDataverseNodeExecutor.QueryFailedCode);
        query.Calls.Should().ContainSingle();
        entities.Verify(e => e.RetrieveMultipleAsync(It.IsAny<FetchExpression>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task NoReadAccess_FailsWithItsOwnCode_AndIsNeverRetriedAppOnly()
    {
        // Dataverse's access-check 403 for a user without Read on the table: a scheduled fan-out counts it as skipped.
        var (executor, query, entities) = Executor();
        query.Fault = ReadDenied(RunUser, "sprk_event");

        var result = await executor.ExecuteAsync(Context(RunUser), CancellationToken.None);

        result.Success.Should().BeFalse();
        result.ErrorCode.Should().Be(QueryDataverseNodeExecutor.NoReadAccessCode);
        query.Calls.Should().ContainSingle();
        entities.Verify(e => e.RetrieveMultipleAsync(It.IsAny<FetchExpression>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task AReadDenial_NamingAnotherPrincipal_IsARefusal_NotASkip()
    {
        // The application user (or anyone but the run's user) missing prvRead is not this user's answer.
        var (executor, query, _) = Executor();
        query.Fault = ReadDenied(OtherUser, "sprk_event");

        var result = await executor.ExecuteAsync(Context(RunUser), CancellationToken.None);

        result.ErrorCode.Should().Be(QueryDataverseNodeExecutor.IdentityRefusedCode);
    }

    [Fact]
    public async Task AReadDenial_NamingNoPrincipalUser_IsARefusal_NotASkip()
    {
        var (executor, query, _) = Executor();
        query.Fault = new DataverseForbiddenException(
            DataverseWebApiService.AccessCheckDeniedErrorCode,
            "Principal team (Id=" + RunUser + ", type=9) is missing prvReadsprk_event privilege (Id=y) on OTC=10001.");

        var result = await executor.ExecuteAsync(Context(RunUser), CancellationToken.None);

        result.ErrorCode.Should().Be(QueryDataverseNodeExecutor.IdentityRefusedCode);
    }

    [Fact]
    public async Task AReadDenial_OnATableTheQueryDoesNotRead_IsARefusal_NotASkip()
    {
        var (executor, query, _) = Executor();
        query.Fault = ReadDenied(RunUser, "sprk_invoice");

        var result = await executor.ExecuteAsync(Context(RunUser), CancellationToken.None);

        result.ErrorCode.Should().Be(QueryDataverseNodeExecutor.IdentityRefusedCode);
    }

    [Fact]
    public async Task AThrottledRead_IsLeftToTheOrchestratorsRetry_NotAQueryFailure()
    {
        var (executor, query, _) = Executor();
        query.Fault = new HttpRequestException("throttled", inner: null, statusCode: HttpStatusCode.TooManyRequests);

        var act = () => executor.ExecuteAsync(Context(RunUser), CancellationToken.None);

        (await act.Should().ThrowAsync<HttpRequestException>()).Which.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);
        query.Calls.Should().ContainSingle().Which.Caller.Should().Be(RunUser);
    }

    // ── must-not-fire ────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task ANormalRun_ReturnsTheMappedRows()
    {
        var (executor, query, _) = Executor();
        var eventId = Guid.NewGuid();
        query.Rows = new[]
        {
            RecordingFetchXmlQuery.Row($$"""
                {
                  "@odata.etag": "W/\"123\"",
                  "sprk_eventid": "{{eventId}}",
                  "sprk_eventname": "File the brief",
                  "_ownerid_value": "{{RunUser}}",
                  "_ownerid_value@Microsoft.Dynamics.CRM.lookuplogicalname": "systemuser",
                  "_ownerid_value@OData.Community.Display.V1.FormattedValue": "Run User",
                  "statuscode": 1,
                  "statuscode@OData.Community.Display.V1.FormattedValue": "Active",
                  "m.sprk_mattername": "Acme v. Beta",
                  "m_x002e_sprk_matternumber": "M-0042",
                  "sprk_amount": 12.5
                }
                """),
        };

        var result = await executor.ExecuteAsync(Context(RunUser), CancellationToken.None);

        result.Success.Should().BeTrue(result.ErrorMessage);
        var data = result.StructuredData!.Value;
        data.GetProperty("count").GetInt32().Should().Be(1);
        data.GetProperty("entityLogicalName").GetString().Should().Be("sprk_event");
        var item = data.GetProperty("items")[0];
        item.GetProperty("sprk_eventid").GetString().Should().Be(eventId.ToString());
        item.GetProperty("sprk_eventname").GetString().Should().Be("File the brief");
        item.GetProperty("ownerid").GetString().Should().Be(RunUser.ToString(), "a lookup is keyed by its column name, as before");
        item.GetProperty("statuscode").GetInt32().Should().Be(1, "an option set is its integer value");
        item.GetProperty("m.sprk_mattername").GetString().Should().Be("Acme v. Beta", "a link-entity column is alias.attribute");
        item.GetProperty("m.sprk_matternumber").GetString().Should().Be("M-0042");
        item.GetProperty("sprk_amount").GetDecimal().Should().Be(12.5m);
        item.EnumerateObject().Select(p => p.Name).Should().NotContain(n => n.Contains('@') || n.StartsWith('_'));
    }

    // ── value shapes: the Web API row maps to exactly the item the SDK path emitted ────────────

    [Fact]
    public async Task EachValue_KeepsTheShapeTheSdkPathEmitted()
    {
        var (executor, query, _) = Executor();
        var eventId = Guid.Parse("0e8c6f0a-1111-4222-8333-944455556666");

        // What the Web API returns for the row (Learn: Date Only is Edm.Date; User Local and Time Zone Independent are
        // UTC timestamps; a multi-select is a comma string; a lookup is _x_value; a null column is omitted or null).
        query.Rows = new[]
        {
            RecordingFetchXmlQuery.Row($$"""
                {
                  "@odata.etag": "W/\"9\"",
                  "sprk_eventid": "{{eventId}}",
                  "sprk_eventname": "File the brief",
                  "sprk_duedate": "2026-12-10",
                  "sprk_duedate@OData.Community.Display.V1.FormattedValue": "12/10/2026",
                  "modifiedon": "2026-12-10T14:03:22Z",
                  "sprk_plannedstart": "2026-12-10T09:30:00Z",
                  "sprk_tags": "1,3",
                  "sprk_amount": 12.5000,
                  "_ownerid_value": "{{RunUser}}",
                  "_ownerid_value@Microsoft.Dynamics.CRM.lookuplogicalname": "systemuser",
                  "statuscode": 1,
                  "sprk_description": null,
                  "m.sprk_mattername": "Acme v. Beta",
                  "m.sprk_opendate": "2026-11-01"
                }
                """),
        };

        // The same row as the SDK returned it (Date Only at midnight, kind Unspecified; User Local in UTC; Time Zone
        // Independent as the stored wall clock, kind Unspecified; a null column absent), converted by the SDK path's own code.
        var sdkRow = new Microsoft.Xrm.Sdk.Entity("sprk_event", eventId)
        {
            ["sprk_eventid"] = eventId,
            ["sprk_eventname"] = "File the brief",
            ["sprk_duedate"] = new DateTime(2026, 12, 10, 0, 0, 0, DateTimeKind.Unspecified),
            ["modifiedon"] = new DateTime(2026, 12, 10, 14, 3, 22, DateTimeKind.Utc),
            ["sprk_plannedstart"] = new DateTime(2026, 12, 10, 9, 30, 0, DateTimeKind.Unspecified),
            ["sprk_tags"] = new Microsoft.Xrm.Sdk.OptionSetValueCollection { new(1), new(3) },
            ["sprk_amount"] = new Microsoft.Xrm.Sdk.Money(12.5000m),
            ["ownerid"] = new Microsoft.Xrm.Sdk.EntityReference("systemuser", RunUser) { Name = "Run User" },
            ["statuscode"] = new Microsoft.Xrm.Sdk.OptionSetValue(1),
            ["m.sprk_mattername"] = new Microsoft.Xrm.Sdk.AliasedValue("sprk_matter", "sprk_mattername", "Acme v. Beta"),
            ["m.sprk_opendate"] = new Microsoft.Xrm.Sdk.AliasedValue(
                "sprk_matter", "sprk_opendate", new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Unspecified)),
        };

        var result = await executor.ExecuteAsync(Context(RunUser), CancellationToken.None);

        result.Success.Should().BeTrue(result.ErrorMessage);
        var item = result.StructuredData!.Value.GetProperty("items")[0];
        Sorted(item).Should().Be(Sorted(SdkPathItem(sdkRow)));
        item.GetProperty("sprk_duedate").GetString().Should().Be("2026-12-10T00:00:00.0000000", "Date Only");
        item.GetProperty("modifiedon").GetString().Should().Be("2026-12-10T14:03:22.0000000Z", "date and time (User Local)");
        item.GetProperty("sprk_plannedstart").GetString().Should().Be("2026-12-10T09:30:00.0000000", "Time Zone Independent");
        item.GetProperty("sprk_tags").GetRawText().Should().Be("[1,3]", "multi-select");
        item.GetProperty("sprk_amount").GetRawText().Should().Be("12.5000", "money");
        item.GetProperty("ownerid").GetString().Should().Be(RunUser.ToString(), "lookup");
        item.GetProperty("statuscode").GetRawText().Should().Be("1", "option set");
        item.GetProperty("m.sprk_opendate").GetString().Should().Be("2026-11-01T00:00:00.0000000", "a link-entity Date Only");
        item.TryGetProperty("sprk_description", out _).Should().BeFalse("the SDK omits a null column");
    }

    [Fact]
    public async Task ColumnMetadataUnavailable_FailsCoded_RatherThanChangeTheShape()
    {
        var entities = new Mock<IGenericEntityService>();
        entities.Setup(e => e.GetEntitySetNameAsync("sprk_event", It.IsAny<CancellationToken>())).ReturnsAsync("sprk_events");
        var query = new RecordingFetchXmlQuery { Rows = new[] { RecordingFetchXmlQuery.Row("""{ "sprk_duedate": "2026-12-10" }""") } };
        var executor = new QueryDataverseNodeExecutor(
            new TemplateEngine(NullLogger<TemplateEngine>.Instance), entities.Object, query,
            SeededEntityMetadata.ScopeFactory(), // no table seeded: the metadata read fails
            NullLogger<QueryDataverseNodeExecutor>.Instance);

        var result = await executor.ExecuteAsync(Context(RunUser), CancellationToken.None);

        result.Success.Should().BeFalse();
        result.ErrorCode.Should().Be(QueryDataverseNodeExecutor.QueryFailedCode);
        query.Calls.Should().ContainSingle();
    }

    [Theory]
    [InlineData("2026-12-10", "DateOnly", "2026-12-10T00:00:00.0000000")]
    [InlineData("2026-12-10", null, "2026-12-10T00:00:00.0000000")] // no behaviour in metadata: Edm.Date is Date Only
    [InlineData("2026-12-10T14:03:22Z", "UserLocal", "2026-12-10T14:03:22.0000000Z")]
    [InlineData("2026-12-10T14:03:22Z", null, "2026-12-10T14:03:22.0000000Z")]
    [InlineData("2026-12-10T09:30:00Z", "TimeZoneIndependent", "2026-12-10T09:30:00.0000000")]
    [InlineData("not a date", "UserLocal", "not a date")]
    public void SdkDateTime_WritesTheSdkPathsForm(string webApi, string? behavior, string expected) =>
        QueryDataverseNodeExecutor.SdkDateTime(webApi, behavior).Should().Be(expected);

    // ── helpers ──────────────────────────────────────────────────────────────────────────────

    /// <summary>Dataverse's access-check 403 (the captured dev shape) for <paramref name="principal"/> missing Read on <paramref name="table"/>.</summary>
    private static DataverseForbiddenException ReadDenied(Guid principal, string table) =>
        new(DataverseWebApiService.AccessCheckDeniedErrorCode,
            $"Principal user (Id={principal}, type=8, roleCount=1, privilegeCount=12, accessMode='0 Read-Write'), is missing "
            + $"prvRead{table} privilege (Id=11111111-2222-3333-4444-555555555555) on OTC=10001 for entity '{table}'. context.Caller={principal}.");

    /// <summary>The SDK path's conversion, verbatim from the executor before #4179 (<c>ConvertAttributeValue</c>).</summary>
    private static Dictionary<string, object?> SdkPathItem(Microsoft.Xrm.Sdk.Entity entity)
    {
        static object? Convert(object? value) => value switch
        {
            null => null,
            Microsoft.Xrm.Sdk.AliasedValue av => Convert(av.Value),
            Microsoft.Xrm.Sdk.EntityReference er => er.Id.ToString(),
            Microsoft.Xrm.Sdk.OptionSetValue osv => osv.Value,
            Microsoft.Xrm.Sdk.OptionSetValueCollection osvc => osvc.Select(x => x.Value).ToArray(),
            Microsoft.Xrm.Sdk.Money m => m.Value,
            Guid g => g.ToString(),
            DateTime dt => dt.ToString("o"),
            DateTimeOffset dto => dto.ToString("o"),
            _ => value
        };

        var record = new Dictionary<string, object?>(entity.Attributes.Count, StringComparer.OrdinalIgnoreCase);
        foreach (var (key, value) in entity.Attributes)
            record[key] = Convert(value);
        return record;
    }

    /// <summary>The item as NodeOutput serializes it, keys sorted, so two items compare as text (number scale included).</summary>
    private static string Sorted(Dictionary<string, object?> item) =>
        Sorted(JsonSerializer.SerializeToElement(item));

    private static string Sorted(JsonElement item) =>
        JsonSerializer.Serialize(new SortedDictionary<string, JsonElement>(
            item.EnumerateObject().ToDictionary(p => p.Name, p => p.Value), StringComparer.Ordinal));

    private static readonly Sprk.Bff.Api.Services.Dataverse.Models.EntityMetadataDto EventTable = SeededEntityMetadata.Table(
        "sprk_event",
        SeededEntityMetadata.Column("sprk_eventid", "Uniqueidentifier"),
        SeededEntityMetadata.Column("sprk_eventname", "String"),
        SeededEntityMetadata.Column("sprk_duedate", "DateTime", "DateOnly"),
        SeededEntityMetadata.Column("modifiedon", "DateTime", "UserLocal"),
        SeededEntityMetadata.Column("sprk_plannedstart", "DateTime", "TimeZoneIndependent"),
        SeededEntityMetadata.Column("sprk_tags", "Virtual", optionSet: true),
        SeededEntityMetadata.Column("sprk_amount", "Money"),
        SeededEntityMetadata.Column("sprk_description", "Memo"),
        SeededEntityMetadata.Column("ownerid", "Owner"),
        SeededEntityMetadata.Column("statuscode", "Status", optionSet: true));

    private static readonly Sprk.Bff.Api.Services.Dataverse.Models.EntityMetadataDto MatterTable = SeededEntityMetadata.Table(
        "sprk_matter",
        SeededEntityMetadata.Column("sprk_mattername", "String"),
        SeededEntityMetadata.Column("sprk_matternumber", "String"),
        SeededEntityMetadata.Column("sprk_opendate", "DateTime", "DateOnly"));

    private static (QueryDataverseNodeExecutor Executor, RecordingFetchXmlQuery Query, Mock<IGenericEntityService> Entities) Executor()
    {
        var entities = new Mock<IGenericEntityService>();
        entities.Setup(e => e.GetEntitySetNameAsync("sprk_event", It.IsAny<CancellationToken>())).ReturnsAsync("sprk_events");
        var query = new RecordingFetchXmlQuery();
        var executor = new QueryDataverseNodeExecutor(
            new TemplateEngine(NullLogger<TemplateEngine>.Instance), entities.Object, query,
            SeededEntityMetadata.ScopeFactory(EventTable, MatterTable),
            NullLogger<QueryDataverseNodeExecutor>.Instance);
        return (executor, query, entities);
    }

    private static NodeExecutionContext Context(Guid? userId, IReadOnlyDictionary<string, NodeOutput>? previous = null)
    {
        var actionId = Guid.NewGuid();
        var config = JsonSerializer.Serialize(new { entityLogicalName = "sprk_event", fetchXml = MyEventsFetch });
        return new NodeExecutionContext
        {
            RunId = Guid.NewGuid(),
            PlaybookId = Guid.NewGuid(),
            Node = new PlaybookNodeDto
            {
                Id = Guid.NewGuid(),
                PlaybookId = Guid.NewGuid(),
                ActionId = actionId,
                Name = "Query My Events",
                ExecutionOrder = 2,
                OutputVariable = "myEvents",
                ConfigJson = config,
                IsActive = true,
            },
            Action = new AnalysisAction { Id = actionId, Name = "Query My Events" },
            ExecutorType = ExecutorType.QueryDataverse,
            Scopes = new ResolvedScopes([], [], []),
            TenantId = "test-tenant",
            UserId = userId,
            PreviousOutputs = previous ?? new Dictionary<string, NodeOutput>(),
        };
    }
}
