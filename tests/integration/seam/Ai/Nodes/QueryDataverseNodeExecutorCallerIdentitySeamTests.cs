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

    // ── helpers ──────────────────────────────────────────────────────────────────────────────

    private static (QueryDataverseNodeExecutor Executor, RecordingFetchXmlQuery Query, Mock<IGenericEntityService> Entities) Executor()
    {
        var entities = new Mock<IGenericEntityService>();
        entities.Setup(e => e.GetEntitySetNameAsync("sprk_event", It.IsAny<CancellationToken>())).ReturnsAsync("sprk_events");
        var query = new RecordingFetchXmlQuery();
        var executor = new QueryDataverseNodeExecutor(
            new TemplateEngine(NullLogger<TemplateEngine>.Instance), entities.Object, query,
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
