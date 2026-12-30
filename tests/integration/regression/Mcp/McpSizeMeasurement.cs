using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.Tokens;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api.Ai;
using Sprk.Bff.Api.Api.Events.Dtos;
using Sprk.Bff.Api.Api.Mcp;
using Sprk.Bff.Api.Api.Mcp.LegalOperations.Agreements;
using Sprk.Bff.Api.Api.Mcp.LegalOperations.Analysis;
using Sprk.Bff.Api.Api.Mcp.LegalOperations.Decisions;
using Sprk.Bff.Api.Api.Mcp.LegalOperations.Documents;
using Sprk.Bff.Api.Api.Mcp.LegalOperations.Email;
using Sprk.Bff.Api.Api.Mcp.LegalOperations.Finance;
using Sprk.Bff.Api.Api.Mcp.LegalOperations.Intake;
using Sprk.Bff.Api.Api.Mcp.LegalOperations.MatterSummary;
using Sprk.Bff.Api.Api.Mcp.LegalOperations.Playbooks;
using Sprk.Bff.Api.Api.Mcp.LegalOperations.Tasks;
using Sprk.Bff.Api.Infrastructure.DI;
using Sprk.Bff.Api.Models.Ai;
using Sprk.Bff.Api.Models.Ai.PublicContracts;
using Sprk.Bff.Api.Services.Ai.Handoff;
using Sprk.Bff.Api.Services.Ai.Insights;
using Sprk.Bff.Api.Services.Ai.Narrators;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Services.Finance;
using Sprk.Bff.Api.Tests.Api.Mcp;
using Sprk.Bff.Api.Tests.Api.Mcp.Briefing;
using Sprk.Bff.Api.Tests.Api.Mcp.Documents;
using Sprk.Bff.Api.Tests.Api.Mcp.Playbooks;
using Sprk.Bff.Api.Tests.Api.Mcp.Portfolio;
using Sprk.Bff.Api.Tests.Api.Mcp.Search;
using Sprk.Bff.Api.Tests.Api.Mcp.Tasks;
using Sprk.Bff.Api.Tests.Auth.Events;
using AgentProfileCompiler = Sprk.Bff.Api.Services.Ai.AgentProfiles.AgentProfileCompiler;
using ApiCreateEventRequest = Sprk.Bff.Api.Api.Events.Dtos.CreateEventRequest;

namespace Sprk.Bff.Api.Tests.Regression.Mcp;

/// <summary>
/// TESTS ONLY (spaarkeai-mcp-bff-api-r2 task 042, NFR-02). The result-size half of MeasureMode (tests/integration/Mcp.Conformance.Host) for r2's tools: the byte size of each
/// tool's <c>tools/call</c> result at its realistic maximum (50 search hits, 200 tasks, the list tools' row limits, the longest text a field allows),
/// reusing the module-boundary doubles the contract tests already have. No production code and no new double of its own, except the small
/// generic documents host (the contract test's host is a private nested class).
/// <para>Two ways to get a result, stated per row in the table: <b>wire</b> = a real <c>tools/call</c> over the production MCP route on a loopback
/// Kestrel host (the bytes are the JSON-RPC <c>result</c>); <b>builder</b> = the tool's own internal result builder (<c>ResultOf</c>, <c>StatusResult</c>, ...)
/// called directly with a maximum-size input and serialised with <see cref="McpJsonUtilities.DefaultOptions"/> (what the SDK writes; the same
/// number the tool's xUnit size test asserts), for tools whose host is heavy.</para>
/// Nothing here fails on elapsed time. It records a failure when a call returns <c>isError</c> or a result is 64 KiB or more.
/// </summary>
internal static class McpSizeMeasurement
{
    private const string Env = "https://spaarke-test.crm.dynamics.com";

    /// <summary>A row note that starts with this marks a case whose correct answer is a refusal (an isError result).</summary>
    private const string ExpectedRefusal = "expected refusal: ";

    /// <summary>Whether <paramref name="result"/> is compose's too-long refusal, not another wrong-argument error that would also be isError.</summary>
    private static bool IsDraftTooLong(JsonElement result) =>
        result.TryGetProperty("structuredContent", out var body)
        && body.TryGetProperty("reasonCode", out var code) && code.GetString() == DocumentToolSupport.InvalidArgumentReasonCode
        && body.TryGetProperty("message", out var message) && message.GetString() == ComposeEmailTool.DraftTooLong;

    private sealed record Row(string Tool, string Case, string Via, int Bytes, string Note);

    public static async Task RunAsync(StringBuilder output, List<string> failures)
    {
        var rows = new List<Row>();

        async Task Group(string name, Func<Task> run)
        {
            try
            {
                await run();
            }
            catch (Exception ex)
            {
                failures.Add($"size / {name}: threw {ex.GetType().Name}: {ex.Message[..Math.Min(300, ex.Message.Length)]} at {ex.StackTrace?.Split((char)10).FirstOrDefault()?.Trim()}");
                rows.Add(new Row(name, "FAILED to run", "-", 0, ex.GetType().Name));
            }
        }

        void Add(string tool, string @case, string via, JsonElement result, string note = "")
        {
            var isError = McpResult.IsError(result);
            var bytes = McpResult.Bytes(result);
            rows.Add(new Row(tool, @case, via, bytes, (isError ? "isError! " : string.Empty) + note));
            var refusalExpected = note.StartsWith(ExpectedRefusal, StringComparison.Ordinal);
            if (isError && !refusalExpected)
            {
                failures.Add($"size / {tool} / {@case}: returned isError: {result.GetRawText()[..Math.Min(300, result.GetRawText().Length)]}");
            }
            else if (!isError && refusalExpected)
            {
                failures.Add($"size / {tool} / {@case}: expected a refusal, got a {bytes}-byte result");
            }
            else if (isError && refusalExpected && !IsDraftTooLong(result))
            {
                failures.Add($"size / {tool} / {@case}: refused for another reason: {result.GetRawText()[..Math.Min(300, result.GetRawText().Length)]}");
            }
            else if (bytes >= McpResult.MaxBytes)
            {
                failures.Add($"size / {tool} / {@case}: {bytes} bytes (64 KiB or more)");
            }
        }

        void AddBuilt(string tool, string @case, CallToolResult result, string note = "") =>
            Add(tool, @case, "builder", JsonSerializer.SerializeToElement(result, McpJsonUtilities.DefaultOptions), note);

        await Group("search (spaarke_search_documents, spaarke_find_records)", () => SearchAsync(Add));
        await Group("tasks over the wire (spaarke_list_tasks)", () => TasksWireAsync(Add));
        Group("tasks builders", () =>
        {
            TasksBuilders(AddBuilt);
            return Task.CompletedTask;
        }).GetAwaiter().GetResult();
        await Group("documents (spaarke_list_documents, spaarke_get_document, spaarke_compose_email)", () => DocumentsAsync(Add));
        await Group("spaarke_list_playbooks", () => ListPlaybooksAsync(Add));
        Group("playbook, analysis, finance and matter-summary builders", () =>
        {
            OtherBuilders(AddBuilt);
            return Task.CompletedTask;
        }).GetAwaiter().GetResult();
        await Group("spaarke_get_briefing", () => BriefingAsync(Add));

        output.AppendLine().AppendLine("### Result size at realistic maxima (NFR-02: under 64 KiB = 65,536 bytes)").AppendLine();
        output.AppendLine("| Tool | Case | Via | result bytes | KiB | note |").AppendLine("|---|---|---|---|---|---|");
        foreach (var row in rows)
        {
            output.AppendLine($"| `{row.Tool}` | {row.Case} | {row.Via} | {row.Bytes:N0} | {row.Bytes / 1024.0:F1} | {row.Note} |");
        }
    }

    // ---- search: 50 hits, over the wire ----------------------------------------------------------------------------------

    private static async Task SearchAsync(Action<string, string, string, JsonElement, string> add)
    {
        await using var host = await SearchToolsHost.StartAsync();
        var parent = Guid.NewGuid();
        host.Access.Grant(SearchToolsHost.Matters, parent, AccessRights.Read);

        host.DocumentIndex.Returns(Enumerable.Range(0, 50)
            .Select(i => SearchToolsTestSupport.Doc(parent, $"Master services agreement with a counterparty number {i}.docx", "Acme Holdings v. Globex Industries")
                with
            { Highlights = ["the <em>indemnity</em> clause survives termination of the agreement and applies to claims of third parties arising out of it"] })
            .ToArray());
        var recordIds = Enumerable.Range(0, 50).Select(_ => Guid.NewGuid()).ToList();
        foreach (var id in recordIds)
        {
            host.Access.Grant(SearchToolsHost.Matters, id, AccessRights.Read);
        }

        host.RecordIndex.Returns(recordIds.Select((id, i) => SearchToolsTestSupport.Record(id, $"Acme Holdings v. Globex Industries dispute {i}")).ToArray());

        var documents = await host.CallToolAsync("spaarke_search_documents", new { query = "q", entityType = "matter", entityId = parent, limit = 50 });
        add("spaarke_search_documents", "50 realistic hits", "wire", documents, Kept(documents));
        var records = await host.CallToolAsync("spaarke_find_records", new { query = "q", limit = 50 });
        add("spaarke_find_records", "50 realistic hits", "wire", records, Kept(records));

        host.DocumentIndex.Returns(Enumerable.Range(0, 50)
            .Select(_ => SearchToolsTestSupport.Doc(parent, new string('語', 600), new string('語', 300)) with { Highlights = [new string('語', 1000)], FileType = new string('f', 80) })
            .ToArray());
        host.RecordIndex.Returns(Enumerable.Range(0, 50)
            .Select(_ => SearchToolsTestSupport.Record(parent, new string('語', 600)) with
            {
                RecordDescription = new string('語', 1000),
                ReferenceNumbers = [new string('9', 200), new string('8', 200), new string('7', 200), new string('6', 200)],
            })
            .ToArray());
        documents = await host.CallToolAsync("spaarke_search_documents", new { query = "q", entityType = "matter", entityId = parent, limit = 50 });
        add("spaarke_search_documents", "50 hits at the longest text every field allows", "wire", documents, Kept(documents));
        records = await host.CallToolAsync("spaarke_find_records", new { query = "q", limit = 50 });
        add("spaarke_find_records", "50 hits at the longest text every field allows", "wire", records, Kept(records));
    }

    private static string Kept(JsonElement result)
    {
        var body = result.GetProperty("structuredContent");
        var kept = body.GetProperty("items").GetArrayLength();
        return $"{kept} of 50 hits kept, truncated={body.GetProperty("truncated").GetBoolean().ToString().ToLowerInvariant()}";
    }

    // ---- tasks ----------------------------------------------------------------------------------------------------------

    private static async Task TasksWireAsync(Action<string, string, string, JsonElement, string> add)
    {
        var world = new EventCallerScopeTests.FakeDataverse();
        for (var i = 0; i < 150; i++)
        {
            world.Add(Guid.Parse($"e0250000-0000-4000-8000-{i:D12}"), $"Review lease amendment draft {i}", readers: [EventCallerScopeTests.UserB]);
        }

        await using var host = await TaskToolsHost.StartAsync(world);
        var result = await host.CallAsync("B", "spaarke_list_tasks", new { pageSize = 100 });
        add("spaarke_list_tasks", "one page of 100 tasks (the page maximum)", "wire", result, $"{result.GetProperty("structuredContent").GetProperty("count").GetInt32()} tasks");
    }

    private static EventDto Event(string subject, string? regarding, DateOnly? due) => new()
    {
        Id = Guid.NewGuid(),
        Subject = subject,
        Status = "Open",
        StatusCode = 659490001,
        Priority = 100000001,
        PriorityName = "Normal",
        DueDate = due,
        RegardingRecordName = regarding,
    };

    private static EventListResponse Page(params EventDto[] tasks) =>
        new() { Items = tasks, TotalCount = tasks.Length, PageNumber = 1, PageSize = Math.Max(tasks.Length, 1) };

    private static void TasksBuilders(Action<string, string, CallToolResult, string> add)
    {
        var realistic = ListTasksTool.ResultOf(Page(Enumerable.Range(1, 200)
            .Select(i => Event($"Review lease amendment draft {i}", "Smith v. Jones LLC", new DateOnly(2026, 12, 1))).ToArray()));
        add("spaarke_list_tasks", "200 realistic tasks", realistic, Count(realistic));

        string Heavy(int characters) => string.Concat(Enumerable.Repeat("\"é<", characters / 3));
        var heavy = ListTasksTool.ResultOf(Page(Enumerable.Range(1, 200).Select(_ => Event(Heavy(850), Heavy(850), new DateOnly(2026, 12, 1))).ToArray()));
        add("spaarke_list_tasks", "200 tasks of escape-heavy, longest text", heavy, Count(heavy));

        var baseUrl = DecisionsTextSummary.ConsoleBaseUrl(Env);
        add("spaarke_get_task", "subject and regarding name at 5,000 characters", GetTaskTool.ResultOf(Event(new string('s', 5000), new string('r', 5000), null) with { Description = "x" }, baseUrl), string.Empty);
        add(
            "spaarke_create_task",
            "subject and description at 5,000 characters",
            CreateTaskTool.ResultOf(new ApiCreateEventRequest(new string('s', 5000), new string('d', 5000), RegardingRecordId: Guid.NewGuid(), DueDate: new DateOnly(2026, 12, 1)), Guid.NewGuid(), baseUrl, replayed: false),
            string.Empty);
        add("spaarke_complete_task", "already completed, replayed", CompleteTaskTool.ResultOf(Guid.NewGuid(), baseUrl, alreadyCompleted: true, replayed: true), string.Empty);
        add("spaarke_get_request_status", "50 held runs of 50 outputs each, both caps applied", GetRequestStatusTool.ResultOf(McpResultSizeTests.RequestStatusBeyondBothCaps(), "RQST-0031", baseUrl), string.Empty);
        add("spaarke_submit_request", "file name at 5,000 escape-heavy characters", SubmitRequestTool.ResultOf(Guid.NewGuid(), Heavy(5000), SubmitRequestTool.NdaType, Guid.NewGuid()), string.Empty);
        add("spaarke_commit_request_submit", "submitted, with number and link", CommitRequestSubmitTool.ResultOf(Guid.NewGuid(), "RQST-0031", baseUrl), string.Empty);
    }

    private static string Count(CallToolResult result)
    {
        var body = result.StructuredContent!.Value;
        return $"{body.GetProperty("count").GetInt32()} of 200 tasks kept, truncated={body.GetProperty("truncated").GetBoolean().ToString().ToLowerInvariant()}";
    }

    // ---- documents, compose ---------------------------------------------------------------------------------------------

    private static async Task DocumentsAsync(Action<string, string, string, JsonElement, string> add)
    {
        var world = new DocumentToolsWorld();
        var crowded = Guid.Parse("23000000-0000-4000-8000-0000000000c1");
        world.ReadableMatters.Add(crowded);
        var ids = new List<string>();
        for (var i = 0; i < ListDocumentsTool.ServiceRowLimit; i++)
        {
            var id = $"23000000-0000-4000-8000-{i + 1000:D12}";
            ids.Add(id);
            world.Add(DocumentToolsWorld.Document(id, $"Master services agreement, counterparty number {i}.docx", 120_345 + i, DocumentToolsWorld.Newest.AddMinutes(-i)), crowded, readable: true);
        }

        await using var host = await DocumentsHost.StartAsync(world);
        var list = await host.CallAsync("spaarke_list_documents", new { regardingEntityType = "sprk_matter", regardingId = crowded });
        add("spaarke_list_documents", $"{ListDocumentsTool.ServiceRowLimit} realistic documents (the service's row limit)", "wire", list, $"{list.GetProperty("structuredContent").GetProperty("count").GetInt32()} rows");
        var get = await host.CallAsync("spaarke_get_document", new { documentId = ids[0] });
        add("spaarke_get_document", "one realistic document", "wire", get, string.Empty);

        var paragraphs = string.Join("\n\n", Enumerable.Range(0, 200).Select(i => $"Paragraph {i}: please review the indemnity clause and the limitation of liability, and tell me whether the proposed wording is acceptable."));
        var prose = paragraphs.Length > 20_000 ? paragraphs[..20_000] : paragraphs;
        var composeRealistic = await host.CallAsync("spaarke_compose_email", new
        {
            matterId = crowded,
            to = Enumerable.Range(0, 10).Select(i => $"person{i}@example.test").ToArray(),
            cc = Enumerable.Range(0, 10).Select(i => $"copy{i}@example.test").ToArray(),
            subject = "Master services agreement: next steps and outstanding comments",
            body = prose,
            suggestedDocumentIds = ids.ToArray(),
        });
        add("spaarke_compose_email", "plain-prose body of 20,000 characters, 20 recipients, 50 suggested documents", "wire", composeRealistic, string.Empty);

        // The adversarial maximum: a body of 20,000 characters (the schema's maxLength) that is as expensive as the encoders make it.
        foreach (var (label, body) in new[]
        {
            ("body of 20,000 double quotes (HTML-encoded to &quot;, then JSON-escaped)", new string('"', 20_000)),
            ("body of 20,000 CJK characters", new string('語', 20_000)),
        })
        {
            var result = await host.CallAsync("spaarke_compose_email", new
            {
                matterId = crowded,
                to = new[] { "a@example.test" },
                subject = new string('語', 400),
                body,
                suggestedDocumentIds = ids.ToArray(),
            });
            // Task 042: the tool refuses a draft whose result would reach 64 KiB (ComposeEmailTool.DraftTooLong), so a refusal is the pass.
            add("spaarke_compose_email", "adversarial: " + label, "wire", result, ExpectedRefusal + "model-supplied input at the schema's maximum, refused as too long");
        }
    }

    // ---- list_playbooks -------------------------------------------------------------------------------------------------

    private static async Task ListPlaybooksAsync(Action<string, string, string, JsonElement, string> add)
    {
        Sprk.Bff.Api.Models.Ai.PlaybookSummary[] Many(int count, char kind, string name, string description) =>
            Enumerable.Range(0, count).Select(i => new PlaybookSummary
            {
                Id = Guid.Parse($"0024{(kind == 'o' ? "eeee" : "ffff")}-0000-4000-8000-{i:D12}"),
                Name = name,
                Description = description,
                OwnerId = Guid.Empty,
                ModifiedOn = new DateTime(2026, 11, 25, 0, 0, 0, DateTimeKind.Utc),
            }).ToArray();

        await using var host = await ListPlaybooksHost.StartAsync();
        host.Owned(Many(20, 'o', new string('n', 200), new string('d', 2000)));
        host.Public(Many(20, 'p', new string('n', 200), new string('d', 2000)));
        var realistic = await host.CallAsync(new Dictionary<string, object?>());
        add("spaarke_list_playbooks", "20 owned + 20 public (the page size each), 200-character names, 2,000-character descriptions", "wire", realistic, $"{realistic.GetProperty("structuredContent").GetProperty("items").GetArrayLength()} rows");

        string Heavy(int characters) => string.Concat(Enumerable.Repeat("\"é<", characters / 3));
        host.Owned(Many(20, 'o', Heavy(850), Heavy(2000)));
        host.Public(Many(20, 'p', Heavy(850), Heavy(2000)));
        var heavy = await host.CallAsync(new Dictionary<string, object?>());
        add("spaarke_list_playbooks", "20 + 20 rows of escape-heavy, longest text", "wire", heavy, $"{heavy.GetProperty("structuredContent").GetProperty("items").GetArrayLength()} of 40 rows kept, truncated={heavy.GetProperty("structuredContent").GetProperty("truncated").GetBoolean().ToString().ToLowerInvariant()}");
    }

    // ---- playbook runs, analysis, finance, matter summary: the tools' own builders ------------------------------------------

    private static void OtherBuilders(Action<string, string, CallToolResult, string> add)
    {
        var now = new DateTimeOffset(2026, 11, 26, 9, 0, 0, TimeSpan.Zero);
        var link = Env + "/main.aspx?pagetype=entityrecord&etn=sprk_document&id=" + Guid.NewGuid().ToString("D");
        var worst = new PlaybookRunView(
            Guid.NewGuid(), Guid.NewGuid(), PlaybookRunPhase.Failed, 99, int.MaxValue, int.MaxValue, int.MaxValue,
            new string('x', 50_000) + "\nsecond line", DateTimeOffset.MaxValue, DateTimeOffset.MaxValue, FromDurableRecord: false);
        add("spaarke_get_playbook_run", "worst-case status (50,000-character reason code, int.MaxValue counts)", GetPlaybookRunTool.StatusResult(worst, now), string.Empty);
        add("spaarke_run_playbook", "worst-case start (2,000-character link)", RunPlaybookTool.StartedResult(worst with { Phase = PlaybookRunPhase.Running }, Env + "/" + new string('a', 2_000), replayed: true, now), string.Empty);

        var sb = new StringBuilder();
        for (var i = 0; i < 400; i++)
        {
            sb.Append("# Überschrift \"<&>\" ").Append(i).Append(" 😀\n").Append(new string('é', 2_000)).Append('\n');
        }

        var documents = Enumerable.Range(0, 20)
            .Select(_ => new PlaybookRunSourceDocument(Guid.NewGuid(), new string('文', 850), link))
            .ToArray();
        var done = new PlaybookRunView(Guid.NewGuid(), Guid.NewGuid(), PlaybookRunPhase.Completed, 100, 2, 0, 0, null, DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch, FromDurableRecord: false);
        var results = GetPlaybookRunResultsTool.ResultOf(
            new PlaybookRunResults(done, PlaybookRunResultsState.Available, Guid.NewGuid(), new string('名', 5_000), sb.ToString(), documents, link), now);
        add("spaarke_get_playbook_run_results", "400-section, 800,000-character working document, 20 documents with 850-character names", results, "cut to the section cap, 'more in Spaarke' link");

        add(
            "spaarke_get_analysis",
            "100,000-character output, non-ASCII",
            GetAnalysisTool.ResultOf(
                new AnalysisDetailResult
                {
                    Id = Guid.NewGuid(),
                    DocumentId = Guid.NewGuid(),
                    DocumentName = "NDA.pdf",
                    Action = new AnalysisActionInfo(Guid.NewGuid(), new string('語', 500)),
                    Status = "Completed",
                    FinalOutput = new string('語', 100_000),
                    WorkingDocument = "working draft",
                    StartedOn = new DateTime(2026, 11, 26, 8, 0, 0, DateTimeKind.Utc),
                },
                DecisionsTextSummary.ConsoleBaseUrl(Env)),
            string.Empty);
        add("spaarke_start_analysis", "document name at 850 non-ASCII characters", StartAnalysisTool.ResultOf(Guid.NewGuid(), Guid.NewGuid(), new string('文', 850), 99, replayed: true, DecisionsTextSummary.ConsoleBaseUrl(Env)), string.Empty);

        add(
            "spaarke_get_matter_finance",
            "300 alerts with 2,000-character non-ASCII sentences (the column's limit; the tool keeps 20, each sentence clipped to 200)",
            GetMatterFinanceTool.ResultOf(new FinanceSummaryDto
            {
                MatterId = Guid.NewGuid(),
                CurrentSpend = 81250.50m,
                Budget = 100000m,
                BudgetVariance = 18749.50m,
                VelocityPct = 12.5m,
                GeneratedAt = new DateTime(2026, 11, 20, 8, 30, 0, DateTimeKind.Utc),
                ActiveSignals = Enumerable.Range(0, 300).Select(i => new SpendSignalDto { SignalType = "Utilization", Severity = "Warning", Message = new string('語', 2000) + i }).ToList(),
            }, alertsRead: true),
            string.Empty);

        var summaryRead = new RecordTopicReadResult(
            RecordTopicReadState.Fresh, Enumerable.Range(0, RecordTopicReader.MaxTldrPoints).Select(_ => new string('語', RecordTopicReader.TldrPointMaxChars)).ToArray(), new string('語', 2000), now, CanGenerate: true);
        add("spaarke_get_matter_summary", "fresh: the reader's maximum (3 TL;DR points of 500 + a 2,000-character summary, all non-ASCII)", GetMatterSummaryTool.ResultOfFresh(summaryRead), string.Empty);
        add("spaarke_get_matter_summary", "in flight: worst-case run view with the stale summary", GetMatterSummaryTool.RunResult(summaryRead, worst with { Phase = PlaybookRunPhase.Running }, Env + "/" + new string('a', 2_000), inFlight: true), string.Empty);

        // specialist-legal-agents-contracts-r2 task 020: the general contract review's start (a 2,000-character link, a 200-character type and side) and its
        // status (the positions ceiling the profile compiler enforces for one type, topic ids at the agent-positions schema's longest, non-ASCII outcome
        // text the model could not make it say). The count is the compiler's constant, so the measured worst case moves with the ceiling.
        const int maxPositions = AgentProfileCompiler.MaxPositionsPerType;
        add(
            "spaarke_review_agreement", "worst-case start (2,000-character link)",
            ReviewAgreementTool.ResultOf(
                new ReviewAgreementTool.RetryEntry(
                    Guid.NewGuid(), "spk-rv-" + Guid.NewGuid().ToString("N"), "SPK-C-ZZZZ", "⟨SPK·C·ZZZZ⟩", "licensing", "licensor", Env + "/" + new string('a', 2_000), "fp"),
                replayed: true),
            string.Empty);
        add(
            "spaarke_get_agreement_review", $"completed: {maxPositions} positions (the compiler's ceiling), longest topic ids",
            GetAgreementReviewTool.StatusResult(new ContractReviewView
            {
                RunId = Guid.NewGuid(),
                ReviewId = "spk-rv-" + Guid.NewGuid().ToString("N"),
                RouteCode = "SPK-C-ZZZZ",
                RouteCodeDisplay = "⟨SPK·C·ZZZZ⟩",
                ContractType = "licensing",
                Side = "licensor",
                State = ContractReviewState.Completed,
                Outcomes = Enumerable.Range(0, maxPositions)
                    .Select(i => new ContractReviewPositionOutcome("lic." + new string('t', 60) + i.ToString("D3"), AgreementPositionOutcomeCodes.MeetsClauseAbsent))
                    .ToList(),
            }),
            string.Empty);

        // specialist-legal-agents-contracts-r2 task 021: the redline summary's start (the same body as the review's) and its status read at the
        // facade's own ceilings (AgreementRedlineLimits: the most substantive changes, every member at its longest: the clause at 6 bytes a character (the default
        // encoder's worst), the summary at its wire-byte bound, the topic at the longest id the store holds, the most format-only changes listed). The counts are
        // the constants, so the measured worst case moves with them.
        add(
            "spaarke_summarize_redline", "worst-case start (2,000-character link)",
            SummarizeRedlineTool.ResultOf(
                new SummarizeRedlineTool.RetryEntry(
                    Guid.NewGuid(), "spk-rv-" + Guid.NewGuid().ToString("N"), "SPK-C-ZZZZ", "⟨SPK·C·ZZZZ⟩", "licensing", "licensor", Env + "/" + new string('a', 2_000), "fp"),
                replayed: true),
            string.Empty);
        add(
            "spaarke_get_agreement_review",
            $"completed redline summary: {AgreementRedlineLimits.MaxSubstantiveChanges} changes, {AgreementRedlineLimits.MaxFormatOnlyListed} format-only changes and every reader warning code, every member at its longest (non-ASCII text)",
            GetAgreementReviewTool.StatusResult(new ContractReviewView
            {
                RunId = Guid.NewGuid(),
                ReviewId = "spk-rv-" + Guid.NewGuid().ToString("N"),
                RouteCode = "SPK-C-ZZZZ",
                RouteCodeDisplay = "⟨SPK·C·ZZZZ⟩",
                ContractType = "licensing",
                Side = "licensor",
                State = ContractReviewState.Completed,
                Function = ContractReviewFunction.RedlineSummary,
                Redline = new ContractRedlineView
                {
                    Items = Enumerable.Range(1, AgreementRedlineLimits.MaxSubstantiveChanges)
                        .Select(i => new ContractRedlineItem(
                            "c" + (1_000_000 + i), new string('語', AgreementRedlineLimits.MaxClauseChars), "lic." + new string('t', AgreementRedlineLimits.MaxTopicChars - 4),
                            AgreementRedlineRatings.NoPosition, new string('語', AgreementRedlineLimits.MaxSummaryJsonBytes / 6)))
                        .ToList(),
                    FormatOnlyCount = 4_000,
                    FormatOnly = Enumerable.Range(1, AgreementRedlineLimits.MaxFormatOnlyListed)
                        .Select(i => new ContractRedlineFormatOnlyChange("c" + (2_000_000 + i), new string('語', AgreementRedlineLimits.MaxClauseChars)))
                        .ToList(),
                    Warnings = AgreementRedlineWarnings.All,
                },
            }),
            string.Empty);
    }

    // ---- briefing: the real Program host, the composite answering a worst-case briefing --------------------------------------

    private static async Task BriefingAsync(Action<string, string, string, JsonElement, string> add)
    {
        // Outside xUnit the factory cannot find the BFF's content root on its own (the console host has no solution-relative root attribute); say where it is.
        string? contentRoot = null;
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null && contentRoot is null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "src", "server", "api", "Sprk.Bff.Api");
            contentRoot = File.Exists(Path.Combine(candidate, "Sprk.Bff.Api.csproj")) ? candidate : null;
        }

        await using var root = new BriefingProgramHostFactory();
        await using var withRoot = root.WithWebHostBuilder(b => b.UseContentRoot(contentRoot ?? throw new DirectoryNotFoundException("src/server/api/Sprk.Bff.Api")));
        var oid = Guid.Parse("0340aaaa-0000-4000-8000-000000000034");
        root.Seed(oid);
        using var client = withRoot.CreateClient();
        var token = McpProgramHostFactory.MintToken(oid);

        DailyBriefingNarrateResponse Briefing(int channels, int bullets) => new()
        {
            Tldr = new TldrResult { Summary = "Many things need you today.", KeyTakeaways = ["Start with the oldest"] },
            ChannelNarratives =
            [
                .. Enumerable.Range(0, channels).Select(c => new ChannelNarrationResult
                {
                    Category = $"channel{c}",
                    Bullets =
                    [
                        .. Enumerable.Range(0, bullets).Select(i => new NarrativeBulletDto
                        {
                            Narrative = $"Row {c}-{i}: " + new string('é', 80),
                            ItemIds = [$"id-{c}-{i}"],
                            PrimaryEntityType = "sprk_matter",
                            PrimaryEntityId = Guid.NewGuid().ToString(),
                            PrimaryEntityName = "Matter " + new string('ü', 40),
                            Description = new string('d', 600),
                        }),
                    ],
                }),
            ],
            GeneratedAtUtc = new DateTimeOffset(2026, 11, 26, 8, 0, 0, TimeSpan.Zero),
        };

        root.Briefing = Briefing(channels: 4, bullets: 38);
        var realistic = await McpCall.CallAsync(client, "spaarke_get_briefing", null, token);
        add("spaarke_get_briefing", "4 channels of 38 bullets (152 rows, as dev returned about 150-155)", "wire", realistic, string.Empty);

        root.Briefing = Briefing(channels: 4, bullets: 50);
        var worst = await McpCall.CallAsync(client, "spaarke_get_briefing", null, token);
        add("spaarke_get_briefing", "route worst case: 4 channels of 50 bullets, long non-ASCII names", "wire", worst, "cut to fit; says how many were left out");
    }

    // ---- a generic documents host (the contract test's own host is a private nested class) ---------------------------------

    private sealed class DocumentsHost : IAsyncDisposable
    {
        private static readonly SymmetricSecurityKey SigningKey = new(Encoding.UTF8.GetBytes("mcp-contract-test-signing-key-0123456789-0123456789"));

        private readonly WebApplication _app;
        private readonly HttpClient _client;
        private readonly string _token = McpTestHost.MintToken(DocumentToolsWorld.CallerOid);

        private DocumentsHost(WebApplication app, HttpClient client)
        {
            _app = app;
            _client = client;
        }

        public static async Task<DocumentsHost> StartAsync(DocumentToolsWorld world)
        {
            var builder = WebApplication.CreateBuilder();
            builder.WebHost.UseKestrel(kestrel => kestrel.Listen(IPAddress.Loopback, 0));
            builder.Logging.ClearProviders();
            builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Mcp:Enabled"] = "true",
                ["AzureAd:TenantId"] = McpTestHost.TenantId,
                ["AzureAd:ClientId"] = McpTestHost.BffClientId,
            });

            builder.Services
                .AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
                .AddJwtBearer(options => options.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidIssuer = $"https://login.microsoftonline.com/{McpTestHost.TenantId}/v2.0",
                    ValidAudience = McpTestHost.BffClientId,
                    IssuerSigningKey = SigningKey,
                });
            builder.Services.AddAuthorization();
            builder.Services.AddRateLimitingModule();
            builder.Services.AddMcpModule(builder.Configuration, [typeof(ListDocumentsTool), typeof(GetDocumentTool), typeof(ComposeEmailTool)]);
            world.Register(builder.Services);

            var app = builder.Build();
            app.UseAuthentication();
            app.UseAuthorization();
            app.UseRateLimiter();
            app.MapMcpEndpoints();
            await app.StartAsync();

            var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
            return new DocumentsHost(app, new HttpClient { BaseAddress = new Uri(address) });
        }

        public async Task<JsonElement> CallAsync(string tool, object arguments)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, McpEndpoints.LegalOperationsRoute)
            {
                Content = new StringContent(
                    JsonSerializer.Serialize(new { jsonrpc = "2.0", id = 1, method = "tools/call", @params = new { name = tool, arguments } }), Encoding.UTF8, "application/json"),
            };
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _token);

            using var response = await _client.SendAsync(request);
            var body = await response.Content.ReadAsStringAsync();
            if (!response.IsSuccessStatusCode)
            {
                throw new InvalidOperationException($"{(int)response.StatusCode}: {body[..Math.Min(300, body.Length)]}");
            }

            var json = body.TrimStart().StartsWith('{')
                ? body
                : string.Join("\n", body.Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.StartsWith("data:", StringComparison.Ordinal)).Select(l => l[5..].TrimStart()));
            using var doc = JsonDocument.Parse(json.Split('\n').First(l => l.Contains("\"result\"") || l.Contains("\"error\"")));
            if (doc.RootElement.TryGetProperty("error", out var error))
            {
                throw new InvalidOperationException("JSON-RPC error: " + error.GetRawText()[..Math.Min(300, error.GetRawText().Length)]);
            }

            return doc.RootElement.GetProperty("result").Clone();
        }

        public async ValueTask DisposeAsync()
        {
            _client.Dispose();
            await _app.StopAsync();
            await _app.DisposeAsync();
        }
    }
}
