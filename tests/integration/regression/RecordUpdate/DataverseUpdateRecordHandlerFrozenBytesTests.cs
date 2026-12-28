using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Ai.Handlers;
using Sprk.Bff.Api.Services.Signals.Actions;
using Sprk.Bff.Api.Tests.Integration.DataMutation.CoreAncestorStamping;
using Sprk.Bff.Api.Tests.Services.Ai.Handlers;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.Regression;

/// <summary>
/// spaarkeai-mcp-bff-api-r3 task 040 (spec FR-13a, plan risk R6): frozen-bytes (golden) tests of the Console chat update
/// handler <see cref="DataverseUpdateRecordHandler"/> (<c>dataverse.update_record</c>), written BEFORE task 041 moves its
/// write logic into <c>RecordUpdateService</c>. They pin, on today's code unchanged: every <c>ValidateChat</c> refusal, the
/// <c>ValidateChatBeforeConfirmAsync</c> open-inquiry refusal and its pass-through cases, the execute-time refusals, and
/// the exact calls the handler makes at the <see cref="IDataverseUserClient"/> boundary (which overload, relative path, the
/// JSON body as the exact string sent, in order) with the result payloads and reason codes.
/// </summary>
/// <remarks>
/// <para><b>How "frozen" is enforced.</b> Refusal messages and reason codes are compared as exact strings; the client calls
/// are recorded by a boundary double (<see cref="RecordingUserClient"/>) and compared, in order, to inline literals; a
/// <see cref="ToolResult"/> is serialized (<see cref="Frozen"/>) and compared to inline expected JSON (compacted with the same
/// options, which keeps property order, so an added, removed, renamed or re-ordered field fails). There are no snapshot
/// files and no snapshot packages. If one of these tests fails after task 041, the Console chat update changed: fix the
/// extraction, not the expectation.</para>
/// <para><b>Volatile values, normalized by name in one place (<see cref="Frozen"/>)</b>: <c>toolId</c> (a fresh Guid per
/// <c>AnalysisTool</c>) and <c>execution</c> (<c>StartedAt</c>, <c>CompletedAt</c>, <c>Duration</c>: the clock). Nothing
/// else is normalized; record ids are fixed by the tests. <c>DecisionId</c> and the elapsed time appear only in log lines,
/// which are not pinned here (the ADR-015 log sentinel in <c>DataverseUpdateRecordHandlerTests</c> covers them).</para>
/// <para><b>What is not pinned here.</b> <c>If-Match: *</c> is set inside the <c>IDataverseUserClient</c> implementation
/// (<c>DataverseUserClient</c>), not by the handler: these tests pin that the handler calls the 3-argument
/// <c>PatchAsync(path, body, ct)</c> and never the <c>expectedVersion</c> overload. No existing test pins the header on the
/// real client (gap recorded in the task 040 notes for task 041). The rules' own tables (which columns and tables each
/// <c>RecordTableRules</c> refusal covers) are pinned by their own tests; only the words this handler wraps them in are
/// pinned here.</para>
/// </remarks>
public sealed class DataverseUpdateRecordHandlerFrozenBytesTests : TypedToolHandlerTestFixture
{
    private const string Matter = "11111111-1111-4111-8111-111111111111";
    private const string Project = "22222222-2222-4222-8222-222222222222";
    private const string TargetMatter = "33333333-3333-4333-8333-333333333333";
    private const string Caller = "55555555-5555-4555-8555-555555555555";
    private const string Inquiry = "77777777-7777-4777-8777-777777777777";
    private const string MatterRecordType = "7e7e7e7e-0000-4000-8000-000000002191"; // RecordTypeCatalogSetup.MatterTypeId

    private const string MatterMetadataPath = "EntityDefinitions(LogicalName='sprk_matter')?$select=EntitySetName,PrimaryIdAttribute";
    private const string ProjectMetadataPath = "EntityDefinitions(LogicalName='sprk_project')?$select=EntitySetName,PrimaryIdAttribute";
    private const string ToDoMetadataPath = "EntityDefinitions(LogicalName='sprk_todo')?$select=EntitySetName,PrimaryIdAttribute";

    private static readonly JsonSerializerOptions FrozenOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private readonly RecordingUserClient _user = new();
    private readonly StampWorld _world = new();

    private DataverseUpdateRecordHandler Handler(IServiceScopeFactory? scopes = null) =>
        new(_user, _world.AfterWriteRestamp, CreateLogger<DataverseUpdateRecordHandler>(),
            new Sprk.Bff.Api.Tests.TestInfrastructure.RecordOwnershipResolverDouble(),
            Sprk.Bff.Api.Tests.TestInfrastructure.SecureRootFilingGateFixtures.NothingSecure(),
            scopes,
            appOnlyEntities: Sprk.Bff.Api.Tests.DataMutation.Communication.PrivateMessageGuardFixtures.NoPrivateMessage());

    private static AnalysisTool Tool() =>
        BuildAnalysisTool(handlerClass: nameof(DataverseUpdateRecordHandler), name: "SYS-Dataverse Update Record");

    private static string Args(string table, string recordId, string itemJson) =>
        $$$$"""{"tablename":"{{{{table}}}}","recordId":"{{{{recordId}}}}","item":{{{{itemJson}}}}}""";

    private ValueTask<ToolValidationResult> ValidateBeforeConfirm(string argsJson) =>
        // Through the interface, as the confirmation gate calls it: a default interface member has no `override`.
        ((IToolHandler)Handler()).ValidateChatBeforeConfirmAsync(
            BuildChatInvocationContext(toolArgumentsJson: argsJson), Tool(), CancellationToken.None);

    private Task<ToolResult> Execute(string argsJson, IServiceScopeFactory? scopes = null) =>
        Handler(scopes).ExecuteChatAsync(BuildChatInvocationContext(toolArgumentsJson: argsJson), Tool(), CancellationToken.None);

    private ToolValidationResult Validate(string argsJson, string? tenantId = null) =>
        Handler().ValidateChat(BuildChatInvocationContext(toolArgumentsJson: argsJson, tenantId: tenantId), Tool());

    private static JsonElement Json(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.Clone();
    }

    private static DataverseUserResponse Ok(string json) => DataverseUserResponse.Ok(200, Json(json));

    /// <summary>The ONE normalization point: the result as compact JSON with the volatile fields replaced by placeholders.</summary>
    private static string Frozen(ToolResult result)
    {
        var node = JsonSerializer.SerializeToNode(result, FrozenOptions)!.AsObject();
        node["toolId"] = "<toolId>";
        node["execution"] = "<execution>";
        return node.ToJsonString(FrozenOptions);
    }

    /// <summary>The expected JSON, compacted with the same options (whitespace only: property order is kept and compared).</summary>
    private static string Expected(string json) => JsonNode.Parse(json)!.ToJsonString(FrozenOptions);

    /// <summary>The failure envelope of a refusal or error: the same shape as the full literals in
    /// <see cref="ExecuteChat_APatchAnsweredWith404_SurfacesThe404MessageAndCode_AndNeverCreates"/>, around an exact message and code.</summary>
    private static string ErrorEnvelope(string message, string code) =>
        "{\"handlerId\":\"DataverseUpdateRecordHandler\",\"toolId\":\"<toolId>\",\"toolName\":\"SYS-Dataverse Update Record\"," +
        $"\"success\":false,\"errorMessage\":{JsonSerializer.Serialize(message, FrozenOptions)},\"errorCode\":\"{code}\"," +
        "\"execution\":\"<execution>\",\"warnings\":[]}";

    private void ScriptMetadata(string path, string entitySet, string primaryId) =>
        _user.OnGet(path, Ok($$"""{"EntitySetName":"{{entitySet}}","PrimaryIdAttribute":"{{primaryId}}"}"""));

    // ═════════════════════════════════════════════════════════════════════════════
    // ValidateChat — the synchronous refusals (no I/O) and the success path
    // ═════════════════════════════════════════════════════════════════════════════

    [Fact]
    public void ValidateChat_AnOrdinaryMatterUpdate_Passes()
    {
        var result = Validate(Args("sprk_matter", Matter, """{"sprk_mattername":"Renamed"}"""));

        result.IsValid.Should().BeTrue();
        result.Errors.Should().BeEmpty();
        _user.Calls.Should().BeEmpty("ValidateChat does no I/O");
    }

    [Theory]
    [InlineData("sprk_matter", """{"sprk_communicationthread":"x"}""")] // the same name on another table is not a BFF-owned column
    [InlineData("sprk_invoice", """{"sprk_invoicenumber":"x"}""")]      // another column of a table that has a writer-only one
    [InlineData("account", """{"name":"x"}""")]                          // a table the registry does not name
    public void ValidateChat_APayloadNoRuleRefuses_Passes_MustNotFire(string table, string itemJson)
    {
        Validate(Args(table, Matter, itemJson)).Should().Be(ToolValidationResult.Success());
    }

    [Fact]
    public void ValidateChat_MissingTenantId_FailsWithItsExactMessage()
    {
        var result = Validate(Args("sprk_matter", Matter, """{"sprk_mattername":"Renamed"}"""), tenantId: " ");

        result.IsValid.Should().BeFalse();
        result.Errors.Should().Equal("TenantId is required.");
    }

    private const string ArgumentsRequired =
        "Tool arguments JSON is required (expected { \"tablename\": \"…\", \"recordId\": \"…\", \"item\": { … } }).";

    private const string TableNameRequired = "Tool arguments must include a non-empty 'tablename' string (the table's logical name).";

    public static TheoryData<string, string> MalformedArguments => new()
    {
        { "", ArgumentsRequired },
        { "   ", ArgumentsRequired },
        { "[]", "Tool arguments must be a JSON object." },
        { "{}", TableNameRequired },
        { """{"tablename":7,"recordId":"11111111-1111-4111-8111-111111111111","item":{}}""", TableNameRequired },
        { """{"tablename":"  ","recordId":"11111111-1111-4111-8111-111111111111","item":{}}""", TableNameRequired },
        { """{"tablename":"Sprk-Matter","recordId":"11111111-1111-4111-8111-111111111111","item":{}}""",
            "'sprk-matter' is not a valid table logical name." },
        { """{"tablename":"sprk_matter","item":{"sprk_mattername":"x"}}""", "Tool arguments must include a 'recordId' GUID." },
        { """{"tablename":"sprk_matter","recordId":"not-a-guid","item":{"sprk_mattername":"x"}}""",
            "Tool arguments must include a 'recordId' GUID." },
        { """{"tablename":"sprk_matter","recordId":"11111111-1111-4111-8111-111111111111"}""",
            "Tool arguments must include an 'item' object of column logical names to values." },
        { """{"tablename":"sprk_matter","recordId":"11111111-1111-4111-8111-111111111111","item":["x"]}""",
            "Tool arguments must include an 'item' object of column logical names to values." },
    };

    [Theory]
    [MemberData(nameof(MalformedArguments))]
    public async Task MalformedArguments_ValidateChatAndExecuteChat_FailWithTheExactMessage_NotAnException(string argsJson, string message)
    {
        var validation = Validate(argsJson);
        var execution = await Execute(argsJson);

        validation.IsValid.Should().BeFalse();
        validation.Errors.Should().Equal(message);
        Frozen(execution).Should().Be(ErrorEnvelope(message, "VALIDATION_FAILED"));
        _user.Calls.Should().BeEmpty("a malformed call is refused before any Dataverse call");
    }

    [Fact]
    public async Task MalformedJson_ValidateChatAndExecuteChat_FailWithTheMalformedMessage_NotAnException()
    {
        // The wording after the prefix is System.Text.Json's own, so only the handler's prefix is pinned.
        const string prefix = "Tool arguments JSON is malformed: ";

        var validation = Validate("{not json");
        var execution = await Execute("{not json");

        validation.IsValid.Should().BeFalse();
        validation.Errors.Should().ContainSingle().Which.Should().StartWith(prefix);
        execution.Success.Should().BeFalse();
        execution.ErrorCode.Should().Be("VALIDATION_FAILED");
        execution.ErrorMessage.Should().StartWith(prefix).And.Be(validation.Errors[0]);
        _user.Calls.Should().BeEmpty();
    }

    private const string SignalRefusedFromChat =
        "'sprk_signal' records can't be changed from chat — this update was REJECTED and nothing was written. They are changed " +
        "only by Spaarke itself: a signal by its evaluation and its lifecycle, a decision record or a budget revision when a " +
        "decision is committed. Do NOT retry this update — sprk_signal is blocked on every general update unconditionally and no " +
        "argument change makes it valid; work from the signal or its decision instead (record_update.changed_only_by_its_writer).";

    /// <summary>Each payload refused before any read, by table: the words are the same before the confirm dialog
    /// (<c>ValidateChat</c>) and after it (<c>ExecuteChatAsync</c>), with the same reason code on the result.</summary>
    public static TheoryData<string, string, string, string> RefusedBeforeAnyRead => new()
    {
        // RecordTableRules.RefuseFixedAfterCreateColumns: the core record pair of a Signal ...
        { "sprk_signal", """{"sprk_corerecordid":"x"}""",
            "The update was NOT written: sprk_corerecordid of a sprk_signal is set when the record is created and cannot be changed (record_update.fixed_after_create).",
            "record_update.fixed_after_create" },
        // ... of a Decision Record, named as a bind ...
        { "sprk_decisionrecord", """{"sprk_corerecordtype@odata.bind":"/sprk_recordtype_refs(7e7e7e7e-0000-4000-8000-000000002191)"}""",
            "The update was NOT written: sprk_corerecordtype of a sprk_decisionrecord is set when the record is created and cannot be changed (record_update.fixed_after_create).",
            "record_update.fixed_after_create" },
        // ... and a BFF-owned column of a communication (fm task 054b).
        { "sprk_communication", """{"sprk_sentby":"x"}""",
            "The update was NOT written: sprk_sentby of a sprk_communication is set by Spaarke (it decides who may read a message), so it was not written (sdap.access.communication_bff_column_server_only).",
            "sdap.access.communication_bff_column_server_only" },
        // RecordTableRules.RefuseWriterOnlyTableUpdate: the chat wording, a writer-only table.
        { "sprk_signal", """{"sprk_name":"x"}""", SignalRefusedFromChat, "record_update.changed_only_by_its_writer" },
        // RecordTableRules.RefuseWriterOnlyColumns: the AP export claim of an invoice (EB-D-207).
        { "sprk_invoice", """{"sprk_billingexport":"x"}""",
            "The update was NOT written: sprk_billingexport of a sprk_invoice is changed only by Spaarke itself and can't be changed by this write (record_update.changed_only_by_its_writer.column).",
            "record_update.changed_only_by_its_writer.column" },
    };

    [Theory]
    [MemberData(nameof(RefusedBeforeAnyRead))]
    public async Task ValidateChatAndExecuteChat_ARefusedPayload_IsRefusedInTheSameExactWords_BeforeAnyCall(
        string table, string itemJson, string message, string code)
    {
        var args = Args(table, Matter, itemJson);

        var validation = Validate(args);
        var execution = await Execute(args);

        validation.IsValid.Should().BeFalse();
        validation.Errors.Should().Equal(message);
        Frozen(execution).Should().Be(ErrorEnvelope(message, code));
        _user.Calls.Should().BeEmpty("nothing is read or written: no PATCH was issued");
    }

    [Theory]
    [InlineData("sprk_decisionrecord")]
    [InlineData("sprk_budgetrevision")]
    public async Task ValidateChatAndExecuteChat_TheOtherWriterOnlyTables_AreRefusedInTheSameChatWords_BeforeAnyCall(string table)
    {
        var message = SignalRefusedFromChat.Replace("sprk_signal", table);
        var args = Args(table, Matter, """{"sprk_name":"x"}""");

        var validation = Validate(args);
        var execution = await Execute(args);

        validation.Errors.Should().Equal(message);
        Frozen(execution).Should().Be(ErrorEnvelope(message, "record_update.changed_only_by_its_writer"));
        _user.Calls.Should().BeEmpty();
    }

    // ═════════════════════════════════════════════════════════════════════════════
    // ValidateChatBeforeConfirmAsync — closing the To Do of an open budget inquiry (DI-181, #3291)
    // ═════════════════════════════════════════════════════════════════════════════

    private static string InquiryToDoId => InquiryDispositionService.TodoIdFor(Guid.Parse(Inquiry)).ToString("D");

    private static string CloseToDoItem => """{"statecode":1,"statuscode":2}""";

    private void ScriptInquiryToDo(DataverseUserResponse? inquiryRead = null, DataverseUserResponse? toDoRead = null)
    {
        ScriptMetadata(ToDoMetadataPath, "sprk_todos", "sprk_todoid");
        _user.OnGet($"sprk_todos({InquiryToDoId})?$select=sprk_notes,_sprk_regardingmatter_value",
            toDoRead ?? Ok($$"""{"sprk_notes":"serviceRequestId={{Inquiry}}","_sprk_regardingmatter_value":null}"""));
        _user.OnGet($"sprk_servicerequests({Inquiry})?$select=statecode,sprk_direction",
            inquiryRead ?? Ok("""{"statecode":0,"sprk_direction":100000001}"""));
    }

    /// <summary>The first <paramref name="take"/> reads of the inquiry check, in order: the table's metadata, the To Do row, the inquiry.</summary>
    private static IEnumerable<string> InquiryCheckReads(int take) =>
        new[]
        {
            "GET EntityDefinitions(LogicalName='sprk_todo')?$select=EntitySetName,PrimaryIdAttribute",
            $"GET sprk_todos({InquiryToDoId})?$select=sprk_notes,_sprk_regardingmatter_value",
            $"GET sprk_servicerequests({Inquiry})?$select=statecode,sprk_direction",
        }.Take(take);

    private const string OpenInquiryRefusal =
        "The update was NOT written: record the outcome on the inquiry first. This to-do is completed by recording how the budget " +
        "inquiry turned out, not here. Open it from the Worklist and record the outcome; that completes the to-do. Nothing was " +
        "saved. Do NOT retry this update (inquiry.disposition_required).";

    private const string InquiryCheckUnavailable =
        "The update was NOT written: Whether this to-do records the outcome of a budget inquiry could not be checked, so nothing " +
        "was saved. Try again. (child_record.inquiry_check_unavailable).";

    [Fact]
    public async Task ValidateChatBeforeConfirm_ClosingTheToDoOfAnOpenInquiry_IsRefusedBeforeTheDialog_WritingNothing()
    {
        ScriptInquiryToDo();

        var result = await ValidateBeforeConfirm(Args("sprk_todo", InquiryToDoId, CloseToDoItem));

        result.IsValid.Should().BeFalse();
        result.Errors.Should().Equal(OpenInquiryRefusal);
        _user.Calls.Should().Equal(InquiryCheckReads(3));
    }

    [Fact]
    public async Task ExecuteChat_ClosingTheToDoOfAnOpenInquiry_IsRefusedAgainAfterTheDialog_InTheSameWords_WritingNothing()
    {
        ScriptInquiryToDo();

        var result = await Execute(Args("sprk_todo", InquiryToDoId, CloseToDoItem));

        Frozen(result).Should().Be(ErrorEnvelope(OpenInquiryRefusal, "inquiry.disposition_required"));
        _user.Calls.Should().Equal(InquiryCheckReads(3), "no PATCH was issued");
    }

    [Fact]
    public async Task ValidateChatBeforeConfirm_AnUpdateThatIsNotAnInquiryToDoClose_PassesWithoutAnyRead()
    {
        var notAToDo = await ValidateBeforeConfirm(Args("sprk_matter", Matter, """{"sprk_mattername":"Renamed"}"""));
        var notAClose = await ValidateBeforeConfirm(Args("sprk_todo", InquiryToDoId, """{"sprk_name":"renamed","statecode":0}"""));
        var malformed = await ValidateBeforeConfirm("{}");

        notAToDo.Should().Be(ToolValidationResult.Success());
        notAClose.Should().Be(ToolValidationResult.Success());
        malformed.Should().Be(ToolValidationResult.Success(), "argument errors are ValidateChat's, not this member's");
        _user.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task ValidateChatBeforeConfirm_WhenTheTableMetadataCannotBeRead_PassesToTheDialog()
    {
        _user.OnGet(ToDoMetadataPath, DataverseUserResponse.Fail(404, DataverseUserClientErrorCodes.NotFound, "no such table"));

        var result = await ValidateBeforeConfirm(Args("sprk_todo", InquiryToDoId, CloseToDoItem));

        result.Should().Be(ToolValidationResult.Success());
        _user.Calls.Should().Equal(InquiryCheckReads(1));
    }

    [Fact]
    public async Task ValidateChatBeforeConfirm_WhenTheInquiryCheckIsUnavailable_PassesToTheDialog_AndThePostConfirmCheckFailsClosed()
    {
        ScriptInquiryToDo(inquiryRead: DataverseUserResponse.Fail(500, DataverseUserClientErrorCodes.BadRequest, "scripted fault"));

        var before = await ValidateBeforeConfirm(Args("sprk_todo", InquiryToDoId, CloseToDoItem));
        var after = await Execute(Args("sprk_todo", InquiryToDoId, CloseToDoItem));

        before.Should().Be(ToolValidationResult.Success(), "only the definite 409 refuses before the dialog");
        Frozen(after).Should().Be(ErrorEnvelope(InquiryCheckUnavailable, "child_record.inquiry_check_unavailable"));
        _user.Calls.Should().Equal(InquiryCheckReads(3).Concat(InquiryCheckReads(3)), "two legs; neither wrote anything");
    }

    [Fact]
    public async Task ExecuteChat_WhenTheToDoRowCannotBeRead_SurfacesTheClientsOwnError_AndWritesNothing()
    {
        ScriptInquiryToDo(toDoRead: DataverseUserResponse.Fail(404, DataverseUserClientErrorCodes.NotFound, "sprk_todo with Id = … does not exist."));

        var before = await ValidateBeforeConfirm(Args("sprk_todo", InquiryToDoId, CloseToDoItem));
        var after = await Execute(Args("sprk_todo", InquiryToDoId, CloseToDoItem));

        before.Should().Be(ToolValidationResult.Success());
        Frozen(after).Should().Be(ErrorEnvelope("sprk_todo with Id = … does not exist.", "DATAVERSE_NOT_FOUND"));
        _user.Calls.Should().Equal(InquiryCheckReads(2).Concat(InquiryCheckReads(2)));
    }

    // ═════════════════════════════════════════════════════════════════════════════
    // ExecuteChatAsync — an ordinary update: the exact PATCH and the exact result
    // ═════════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task ExecuteChat_AnOrdinaryMatterUpdate_PatchesWithThe3ArgumentOverload_AndReturnsTheExactPayload()
    {
        ScriptMetadata(MatterMetadataPath, "sprk_matters", "sprk_matterid");

        var result = await Execute(Args("sprk_matter", Matter, """{"sprk_mattername":"Renamed Matter","sprk_description":"New description"}"""));

        _user.Calls.Should().Equal(
            "GET EntityDefinitions(LogicalName='sprk_matter')?$select=EntitySetName,PrimaryIdAttribute",
            "PATCH sprk_matters(11111111-1111-4111-8111-111111111111) {\"sprk_mattername\":\"Renamed Matter\",\"sprk_description\":\"New description\"}");
        Frozen(result).Should().Be(Expected("""
            {
              "handlerId": "DataverseUpdateRecordHandler",
              "toolId": "<toolId>",
              "toolName": "SYS-Dataverse Update Record",
              "success": true,
              "data": {
                "tool": "dataverse.update_record",
                "tablename": "sprk_matter",
                "recordId": "11111111-1111-4111-8111-111111111111",
                "path": "tables/sprk_matter/records/11111111-1111-4111-8111-111111111111",
                "columnsUpdated": ["sprk_mattername", "sprk_description"],
                "columnCount": 2
              },
              "summary": "Updated 2 column(s) on record 11111111-1111-4111-8111-111111111111 in 'sprk_matter' (under the calling user's permissions).",
              "confidence": 1,
              "execution": "<execution>",
              "warnings": [],
              "metadata": {
                "citations": [
                  {
                    "chunkId": "tables/sprk_matter/records/11111111-1111-4111-8111-111111111111",
                    "sourceName": "sprk_matter",
                    "excerpt": "",
                    "sourceType": "dataverse"
                  }
                ],
                "userSummary": "Record updated in 'sprk_matter' (2 column(s) changed).",
                "createdRecord": {
                  "entityLogicalName": "sprk_matter",
                  "recordId": "11111111-1111-4111-8111-111111111111"
                }
              }
            }
            """));
    }

    [Fact]
    public async Task ExecuteChat_AnOrdinaryProjectUpdate_PatchesWithThe3ArgumentOverload_AndReturnsTheExactPayload()
    {
        ScriptMetadata(ProjectMetadataPath, "sprk_projects", "sprk_projectid");

        var result = await Execute(Args("sprk_project", Project, """{"sprk_projectname":"Renamed Project","sprk_budget":1250.5,"sprk_isactive":true}"""));

        _user.Calls.Should().Equal(
            "GET EntityDefinitions(LogicalName='sprk_project')?$select=EntitySetName,PrimaryIdAttribute",
            "PATCH sprk_projects(22222222-2222-4222-8222-222222222222) {\"sprk_projectname\":\"Renamed Project\",\"sprk_budget\":1250.5,\"sprk_isactive\":true}");
        Frozen(result).Should().Be(Expected("""
            {
              "handlerId": "DataverseUpdateRecordHandler",
              "toolId": "<toolId>",
              "toolName": "SYS-Dataverse Update Record",
              "success": true,
              "data": {
                "tool": "dataverse.update_record",
                "tablename": "sprk_project",
                "recordId": "22222222-2222-4222-8222-222222222222",
                "path": "tables/sprk_project/records/22222222-2222-4222-8222-222222222222",
                "columnsUpdated": ["sprk_projectname", "sprk_budget", "sprk_isactive"],
                "columnCount": 3
              },
              "summary": "Updated 3 column(s) on record 22222222-2222-4222-8222-222222222222 in 'sprk_project' (under the calling user's permissions).",
              "confidence": 1,
              "execution": "<execution>",
              "warnings": [],
              "metadata": {
                "citations": [
                  {
                    "chunkId": "tables/sprk_project/records/22222222-2222-4222-8222-222222222222",
                    "sourceName": "sprk_project",
                    "excerpt": "",
                    "sourceType": "dataverse"
                  }
                ],
                "userSummary": "Record updated in 'sprk_project' (3 column(s) changed).",
                "createdRecord": {
                  "entityLogicalName": "sprk_project",
                  "recordId": "22222222-2222-4222-8222-222222222222"
                }
              }
            }
            """));
    }

    [Fact]
    public async Task ExecuteChat_ATableNameInAnyCaseWithPadding_IsTrimmedAndLowerCasedInThePathAndThePayload()
    {
        ScriptMetadata(MatterMetadataPath, "sprk_matters", "sprk_matterid");

        var result = await Execute(Args("  SPRK_Matter ", Matter, """{"sprk_mattername":"x"}"""));

        _user.Calls.Should().Equal(
            "GET EntityDefinitions(LogicalName='sprk_matter')?$select=EntitySetName,PrimaryIdAttribute",
            "PATCH sprk_matters(11111111-1111-4111-8111-111111111111) {\"sprk_mattername\":\"x\"}");
        result.Data!.Value.GetProperty("tablename").GetString().Should().Be("sprk_matter");
    }

    // ═════════════════════════════════════════════════════════════════════════════
    // ExecuteChatAsync — what Dataverse answers is mapped through MapClientError, unchanged
    // ═════════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task ExecuteChat_APatchAnsweredWith404_SurfacesThe404MessageAndCode_AndNeverCreates()
    {
        ScriptMetadata(MatterMetadataPath, "sprk_matters", "sprk_matterid");
        _user.PatchResponse = DataverseUserResponse.Fail(404, DataverseUserClientErrorCodes.NotFound,
            "sprk_matter with Id = 11111111-1111-4111-8111-111111111111 Does Not Exist");

        var result = await Execute(Args("sprk_matter", Matter, """{"sprk_mattername":"Renamed"}"""));

        Frozen(result).Should().Be(Expected("""
            {
              "handlerId": "DataverseUpdateRecordHandler",
              "toolId": "<toolId>",
              "toolName": "SYS-Dataverse Update Record",
              "success": false,
              "errorMessage": "sprk_matter with Id = 11111111-1111-4111-8111-111111111111 Does Not Exist",
              "errorCode": "DATAVERSE_NOT_FOUND",
              "execution": "<execution>",
              "warnings": []
            }
            """));
        _user.Calls.Should().Equal(
            "GET EntityDefinitions(LogicalName='sprk_matter')?$select=EntitySetName,PrimaryIdAttribute",
            "PATCH sprk_matters(11111111-1111-4111-8111-111111111111) {\"sprk_mattername\":\"Renamed\"}");
    }

    [Fact]
    public async Task ExecuteChat_APatchAnsweredWith412_SurfacesTheClientsMessageAndBadRequestCode()
    {
        // The real client maps 400/405/412/422 to DATAVERSE_BAD_REQUEST (DataverseUserClient); the handler passes it through.
        ScriptMetadata(MatterMetadataPath, "sprk_matters", "sprk_matterid");
        _user.PatchResponse = DataverseUserResponse.Fail(412, DataverseUserClientErrorCodes.BadRequest,
            "The record has been modified since it was retrieved.");

        var result = await Execute(Args("sprk_matter", Matter, """{"sprk_mattername":"Renamed"}"""));

        Frozen(result).Should().Be(ErrorEnvelope("The record has been modified since it was retrieved.", "DATAVERSE_BAD_REQUEST"));
        _user.Calls.Should().HaveCount(2).And.NotContain(c => c.StartsWith("PATCH(version=", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ExecuteChat_AFailureWithNoMessage_SaysDataverseRequestFailed()
    {
        ScriptMetadata(MatterMetadataPath, "sprk_matters", "sprk_matterid");
        _user.PatchResponse = new DataverseUserResponse
        {
            StatusCode = 500,
            IsSuccess = false,
            ErrorCode = DataverseUserClientErrorCodes.ServiceError,
        };

        var result = await Execute(Args("sprk_matter", Matter, """{"sprk_mattername":"Renamed"}"""));

        Frozen(result).Should().Be(ErrorEnvelope("Dataverse request failed.", "DATAVERSE_SERVICE_ERROR"));
    }

    [Fact]
    public async Task ExecuteChat_WhenTheTableMetadataCannotBeRead_SurfacesTheClientsErrorBeforeAnyWrite()
    {
        _user.OnGet(MatterMetadataPath, DataverseUserResponse.Fail(404, DataverseUserClientErrorCodes.NotFound,
            "The entity with a name = 'sprk_matter' was not found in the MetadataCache."));

        var result = await Execute(Args("sprk_matter", Matter, """{"sprk_mattername":"Renamed"}"""));

        Frozen(result).Should().Be(ErrorEnvelope("The entity with a name = 'sprk_matter' was not found in the MetadataCache.", "DATAVERSE_NOT_FOUND"));
        _user.Calls.Should().Equal("GET EntityDefinitions(LogicalName='sprk_matter')?$select=EntitySetName,PrimaryIdAttribute");
    }

    [Fact]
    public async Task ExecuteChat_WhenTheMetadataNamesNoEntitySet_FailsWithInternalErrorBeforeAnyWrite()
    {
        _user.OnGet(MatterMetadataPath, Ok("""{"PrimaryIdAttribute":"sprk_matterid"}"""));

        var result = await Execute(Args("sprk_matter", Matter, """{"sprk_mattername":"Renamed"}"""));

        Frozen(result).Should().Be(ErrorEnvelope("Table 'sprk_matter' has no entity-set name.", "INTERNAL_ERROR"));
        _user.Calls.Should().HaveCount(1);
    }

    // ═════════════════════════════════════════════════════════════════════════════
    // ExecuteChatAsync — a project's ADR-024 pair: the versioned APPLICATION write (:445)
    // ═════════════════════════════════════════════════════════════════════════════

    /// <summary>The application's reader and conditional writer over one project (the handler resolves it from its scope),
    /// logging each call in order.</summary>
    private sealed class AppOnlyProject
    {
        private int _projectReads;

        public AppOnlyProject(long versionAfterTheCallersPatch = 5, bool conflictOnWrite = false)
        {
            Service
                .Setup(s => s.RetrieveRecordFieldsAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
                .Returns((string table, Guid id, string[] fields, CancellationToken _) =>
                {
                    Log.Add($"READ {table}({id:D}) {string.Join(",", fields)}");
                    var row = new Dictionary<string, object?>();
                    foreach (var field in fields)
                    {
                        // The project is first read at version 5; a later read (after the caller's own PATCH) is at the new version.
                        row[field] = field == "versionnumber" ? (_projectReads++ == 0 ? 5L : versionAfterTheCallersPatch)
                            : field == "sprk_issecure" ? false
                            : null;
                    }

                    return Task.FromResult(row);
                });
            Service
                .Setup(s => s.UpdateRecordFieldsIfUnchangedAsync(
                    It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<Dictionary<string, object?>>(), It.IsAny<long>(), It.IsAny<CancellationToken>()))
                .Returns((string table, Guid id, Dictionary<string, object?> fields, long version, CancellationToken _) =>
                {
                    Log.Add($"WRITE-IF-UNCHANGED {table}({id:D}) version={version} {JsonSerializer.Serialize(fields)}");
                    return conflictOnWrite
                        ? Task.FromException(new System.Data.DBConcurrencyException("scripted conflict"))
                        : Task.CompletedTask;
                });
            Scopes = new ServiceCollection().AddSingleton(Service.Object).BuildServiceProvider().GetRequiredService<IServiceScopeFactory>();
        }

        public List<string> Log { get; } = new();

        // Strict: any application call the handler starts making without a matching setup fails the test.
        public Mock<IFieldMappingDataverseService> Service { get; } = new(MockBehavior.Strict);

        public IServiceScopeFactory Scopes { get; }
    }

    private void ScriptProjectFiling()
    {
        ScriptMetadata(ProjectMetadataPath, "sprk_projects", "sprk_projectid");
        _user.OnGet("EntityDefinitions(LogicalName='sprk_project')?$select=LogicalName&$expand=ManyToOneRelationships(",
            Ok("""{"LogicalName":"sprk_project","ManyToOneRelationships":[{"ReferencingAttribute":"sprk_regardingrecordtype","ReferencingEntityNavigationPropertyName":"sprk_RegardingRecordType","ReferencedEntity":"sprk_recordtype_ref"}]}"""));
        _user.OnGet("EntityDefinitions(LogicalName='sprk_recordtype_ref')?$select=EntitySetName", Ok("""{"EntitySetName":"sprk_recordtype_refs"}"""));
        _user.OnGet("EntityDefinitions(LogicalName='sprk_matter')?$select=EntitySetName", Ok("""{"EntitySetName":"sprk_matters"}"""));
        _user.OnGet("sprk_recordtype_refs(", Ok("""{"sprk_recordlogicalname":"sprk_matter"}"""));
        _user.OnGet("sprk_projects(", Ok($$"""{"sprk_projectid":"{{Project}}"}"""));
        _user.OnGet("WhoAmI()", Ok($$"""{"UserId":"{{Caller}}"}"""));
        _user.OnGet("systemusers(", Ok("""{"AccessRights":"ReadAccess, WriteAccess, AppendAccess, AppendToAccess"}"""));
    }

    private static string FileUnderMatterItem(string extraColumns = "") =>
        $$$$"""{"sprk_regardingrecordid":"{{{{TargetMatter}}}}","sprk_regardingrecordtype":{"relatedTable":"sprk_recordtype_ref","recordId":"{{{{MatterRecordType}}}}"}{{{{extraColumns}}}}}""";

    /// <summary>Everything the caller's own client is asked when a project is filed: reads and rights checks only.</summary>
    private static readonly string[] ProjectFilingChecksAsTheCaller =
    [
        "GET EntityDefinitions(LogicalName='sprk_project')?$select=EntitySetName,PrimaryIdAttribute",
        "GET EntityDefinitions(LogicalName='sprk_project')?$select=LogicalName&$expand=ManyToOneRelationships($select=ReferencingAttribute,ReferencingEntityNavigationPropertyName,ReferencedEntity)",
        "GET EntityDefinitions(LogicalName='sprk_recordtype_ref')?$select=EntitySetName",
        "GET sprk_recordtype_refs(7e7e7e7e-0000-4000-8000-000000002191)?$select=sprk_recordlogicalname",
        "GET EntityDefinitions(LogicalName='sprk_matter')?$select=EntitySetName",
        "GET sprk_projects(22222222-2222-4222-8222-222222222222)?$select=sprk_projectid",
        "GET WhoAmI()",
        "GET systemusers(55555555-5555-4555-8555-555555555555)/Microsoft.Dynamics.CRM.RetrievePrincipalAccess(Target=@p1)?@p1=%7B%22%40odata.id%22%3A%22sprk_projects%2822222222-2222-4222-8222-222222222222%29%22%7D",
        "GET systemusers(55555555-5555-4555-8555-555555555555)/Microsoft.Dynamics.CRM.RetrievePrincipalAccess(Target=@p1)?@p1=%7B%22%40odata.id%22%3A%22sprk_matters%2833333333-3333-4333-8333-333333333333%29%22%7D",
        "GET systemusers(55555555-5555-4555-8555-555555555555)/Microsoft.Dynamics.CRM.RetrievePrincipalAccess(Target=@p1)?@p1=%7B%22%40odata.id%22%3A%22sprk_recordtype_refs%287e7e7e7e-0000-4000-8000-000000002191%29%22%7D",
    ];

    /// <summary>The pair as the application writes it: the id as text and the type as the navigation property's bind.</summary>
    private const string PairWrite =
        "{\"sprk_regardingrecordid\":\"33333333-3333-4333-8333-333333333333\",\"sprk_RegardingRecordType@odata.bind\":\"/sprk_recordtype_refs(7e7e7e7e-0000-4000-8000-000000002191)\"}";

    private const string ReadProjectPair =
        "READ sprk_project(22222222-2222-4222-8222-222222222222) sprk_regardingrecordid,_sprk_regardingrecordtype_value,versionnumber";

    [Fact]
    public async Task ExecuteChat_FilingAProjectUnderAMatter_WritesThePairAsTheApplicationAtTheVersionRead_NeverThroughTheCallersClient()
    {
        ScriptProjectFiling();
        var app = new AppOnlyProject();

        var result = await Execute(Args("sprk_project", Project, FileUnderMatterItem()), app.Scopes);

        _user.Calls.Should().Equal(ProjectFilingChecksAsTheCaller,
            "the caller's own client carries only reads and rights checks: no PATCH of either overload (the pair is field-secured; only the application writes it)");
        app.Log.Should().Equal(
            ReadProjectPair,
            "READ sprk_matter(33333333-3333-4333-8333-333333333333) sprk_issecure",
            "WRITE-IF-UNCHANGED sprk_project(22222222-2222-4222-8222-222222222222) version=5 " + PairWrite,
            ReadProjectPair);
        Frozen(result).Should().Be(Expected("""
            {
              "handlerId": "DataverseUpdateRecordHandler",
              "toolId": "<toolId>",
              "toolName": "SYS-Dataverse Update Record",
              "success": true,
              "data": {
                "tool": "dataverse.update_record",
                "tablename": "sprk_project",
                "recordId": "22222222-2222-4222-8222-222222222222",
                "path": "tables/sprk_project/records/22222222-2222-4222-8222-222222222222",
                "columnsUpdated": ["sprk_regardingrecordid", "sprk_regardingrecordtype"],
                "columnCount": 2
              },
              "summary": "Updated 2 column(s) on record 22222222-2222-4222-8222-222222222222 in 'sprk_project' (under the calling user's permissions).",
              "confidence": 1,
              "execution": "<execution>",
              "warnings": [],
              "metadata": {
                "citations": [
                  {
                    "chunkId": "tables/sprk_project/records/22222222-2222-4222-8222-222222222222",
                    "sourceName": "sprk_project",
                    "excerpt": "",
                    "sourceType": "dataverse"
                  }
                ],
                "userSummary": "Record updated in 'sprk_project' (2 column(s) changed).",
                "createdRecord": {
                  "entityLogicalName": "sprk_project",
                  "recordId": "22222222-2222-4222-8222-222222222222"
                }
              }
            }
            """));
    }

    [Fact]
    public async Task ExecuteChat_FilingAProjectWithAnotherColumn_SendsTheCallersOwnPatchWith3Arguments_ThenWritesThePairAtTheNewVersion()
    {
        ScriptProjectFiling();
        var app = new AppOnlyProject(versionAfterTheCallersPatch: 6);

        var result = await Execute(Args("sprk_project", Project, FileUnderMatterItem(extraColumns: ",\"sprk_projectname\":\"Renamed\"")), app.Scopes);

        result.Success.Should().BeTrue(result.ErrorMessage);
        _user.Calls.Should().Equal(
            ProjectFilingChecksAsTheCaller.Append("PATCH sprk_projects(22222222-2222-4222-8222-222222222222) {\"sprk_projectname\":\"Renamed\"}"),
            "the caller's PATCH is the 3-argument overload, carries only the other column, and comes last, after every check");
        app.Log.Should().Equal(
            ReadProjectPair,
            "READ sprk_matter(33333333-3333-4333-8333-333333333333) sprk_issecure",
            ReadProjectPair,
            "WRITE-IF-UNCHANGED sprk_project(22222222-2222-4222-8222-222222222222) version=6 " + PairWrite,
            ReadProjectPair);
        result.Data!.Value.GetProperty("columnsUpdated").EnumerateArray().Select(c => c.GetString())
            .Should().Equal("sprk_regardingrecordid", "sprk_regardingrecordtype", "sprk_projectname");
    }

    [Fact]
    public async Task ExecuteChat_FilingAProjectWhoseRowChangedMeanwhile_RefusesWithTheConcurrencyCode_AndSavesNothing()
    {
        ScriptProjectFiling();
        var app = new AppOnlyProject(conflictOnWrite: true);

        var result = await Execute(Args("sprk_project", Project, FileUnderMatterItem()), app.Scopes);

        Frozen(result).Should().Be(ErrorEnvelope(
            "This project was changed by someone else while it was being filed. Nothing was saved. Reload it and try again.",
            "sdap.inherit.changed_concurrently"));
        _user.Calls.Should().Equal(ProjectFilingChecksAsTheCaller);
    }

    [Fact]
    public async Task ExecuteChat_FilingAProjectWithNoApplicationWriter_FailsClosed_WritingNothing()
    {
        ScriptProjectFiling();

        var result = await Execute(Args("sprk_project", Project, FileUnderMatterItem()));

        Frozen(result).Should().Be(ErrorEnvelope(
            "The update was NOT written: What a project is filed under is written only by Spaarke, which cannot write it here, so nothing was saved.",
            "DATAVERSE_SERVICE_ERROR"));
        _user.Calls.Should().NotContain(c => c.StartsWith("PATCH", StringComparison.Ordinal));
    }

    // ═════════════════════════════════════════════════════════════════════════════
    // The boundary double
    // ═════════════════════════════════════════════════════════════════════════════

    /// <summary>
    /// The <see cref="IDataverseUserClient"/> module boundary, recorded in call order. A GET is answered by the first scripted
    /// prefix that matches (an unscripted GET throws, so a new read the handler starts making fails loudly); every PATCH,
    /// POST and DELETE is logged with the exact path and body string and which overload was used.
    /// </summary>
    private sealed class RecordingUserClient : IDataverseUserClient
    {
        private readonly List<(string Prefix, DataverseUserResponse Response)> _gets = new();

        public List<string> Calls { get; } = new();

        public DataverseUserResponse PatchResponse { get; set; } = DataverseUserResponse.Ok(204, body: null);

        public void OnGet(string pathPrefix, DataverseUserResponse response) => _gets.Add((pathPrefix, response));

        public Task<DataverseUserResponse> GetAsync(string relativePath, CancellationToken cancellationToken)
        {
            Calls.Add($"GET {relativePath}");
            foreach (var (prefix, response) in _gets)
            {
                if (relativePath.StartsWith(prefix, StringComparison.Ordinal))
                    return Task.FromResult(response);
            }

            throw new InvalidOperationException($"Unscripted GET {relativePath}");
        }

        public Task<DataverseUserResponse> PostAsync(string absoluteApiPath, string jsonBody, CancellationToken cancellationToken)
        {
            Calls.Add($"POST {absoluteApiPath} {jsonBody}");
            throw new InvalidOperationException("The update handler never POSTs.");
        }

        public Task<DataverseUserResponse> PostAsync(string absoluteApiPath, string jsonBody, bool preferRepresentation, CancellationToken cancellationToken)
        {
            Calls.Add($"POST(prefer={preferRepresentation}) {absoluteApiPath} {jsonBody}");
            throw new InvalidOperationException("The update handler never POSTs.");
        }

        public Task<DataverseUserResponse> PatchAsync(string relativePath, string jsonBody, CancellationToken cancellationToken)
        {
            Calls.Add($"PATCH {relativePath} {jsonBody}");
            return Task.FromResult(PatchResponse);
        }

        public Task<DataverseUserResponse> PatchAsync(string relativePath, string jsonBody, long expectedVersion, CancellationToken cancellationToken)
        {
            Calls.Add($"PATCH(version={expectedVersion}) {relativePath} {jsonBody}");
            return Task.FromResult(PatchResponse);
        }

        public Task<DataverseUserResponse> DeleteAsync(string relativePath, CancellationToken cancellationToken)
        {
            Calls.Add($"DELETE {relativePath}");
            throw new InvalidOperationException("The update handler never DELETEs.");
        }
    }
}
