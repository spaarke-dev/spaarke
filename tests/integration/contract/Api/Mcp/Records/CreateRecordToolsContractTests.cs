// CONTRACT — spaarke_create_record and spaarke_get_record_draft (spaarkeai-mcp-bff-api-r3 task 024; spec FR-01, FR-02, FR-03 d, NFR-06,
// NFR-08). KEEP path: contract (the tools' listing, annotations, arguments, reason codes and result shape on the production MCP route).
//
// WHAT RUNS: RecordCreateHost — the production MCP module and route, the REAL RecordCreationService decision, RecordDraftStore and
// RecordPrefillQueue, over module-boundary doubles only (tenant cache, the caller's scripted Dataverse, Service Bus).

using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Sprk.Bff.Api.Api.Mcp;
using Sprk.Bff.Api.Api.Mcp.LegalOperations.Records;
using Sprk.Bff.Api.Services.Records;
using Sprk.Bff.Api.Services.Records.Jobs;
using Xunit;
using static Sprk.Bff.Api.Tests.Api.Mcp.Records.RecordToolsTestSupport;

namespace Sprk.Bff.Api.Tests.Api.Mcp.Records;

public sealed class CreateRecordToolsContractTests
{
    private const int MiB = 1024 * 1024;

    private static object Create(object? fields = null, object[]? files = null, string recordType = "matter", string key = "key-1") =>
        files is null
            ? new { recordType, fields = fields ?? new { title = "Acme dispute" }, idempotencyKey = key }
            : new { recordType, fields = fields ?? new { title = "Acme dispute" }, files, idempotencyKey = key };

    // ---- listing ------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task ToolsList_CreateRecord_IsAModelVisibleReversibleWrite_ThatOpensTheCreateWidget()
    {
        await using var host = await RecordCreateHost.StartAsync();

        var tools = (await host.RpcAsync("tools/list", new { })).GetProperty("tools").EnumerateArray().ToList();
        var create = tools.Single(t => t.GetProperty("name").GetString() == CreateRecordTool.ToolName);

        var annotations = create.GetProperty("annotations");
        annotations.GetProperty("readOnlyHint").GetBoolean().Should().BeFalse();
        annotations.GetProperty("destructiveHint").GetBoolean().Should().BeFalse();
        annotations.GetProperty("idempotentHint").GetBoolean().Should().BeTrue();
        create.GetProperty("title").GetString().Should().NotBeNullOrWhiteSpace();
        create.GetProperty("description").GetString()!.Length.Should().BeLessThanOrEqualTo(1024);
        create.GetProperty("description").GetString().Should().Contain("Use for").And.Contain("Not for")
            .And.Contain("spaarke_show_record", "opening an existing record is another tool's job")
            .And.Contain("spaarke_find_records", "finding records is another tool's job");

        var ui = create.GetProperty("_meta").GetProperty("ui");
        ui.GetProperty("resourceUri").GetString().Should().Be(RecordCreateWidgetResource.Uri).And.Be("ui://spaarke/record-create.html");
        ui.TryGetProperty("visibility", out _).Should().BeFalse("the MCP Apps default (model and app) applies, as for spaarke_run_playbook (GitHub #4621)");

        var schema = create.GetProperty("inputSchema");
        schema.GetProperty("required").EnumerateArray().Select(v => v.GetString()).Should().BeEquivalentTo("recordType", "idempotencyKey");
        schema.GetProperty("additionalProperties").GetBoolean().Should().BeFalse();
    }

    [Fact]
    public async Task ToolsList_GetRecordDraft_IsAppOnlyAndReadOnly()
    {
        await using var host = await RecordCreateHost.StartAsync();

        var tools = (await host.RpcAsync("tools/list", new { })).GetProperty("tools").EnumerateArray().ToList();
        var get = tools.Single(t => t.GetProperty("name").GetString() == GetRecordDraftTool.ToolName);

        get.GetProperty("annotations").GetProperty("readOnlyHint").GetBoolean().Should().BeTrue();
        get.GetProperty("annotations").GetProperty("idempotentHint").GetBoolean().Should().BeTrue();
        get.GetProperty("_meta").GetProperty("ui").GetProperty("visibility").EnumerateArray().Select(v => v.GetString()).Should().Equal("app");
        get.GetProperty("description").GetString()!.Length.Should().BeLessThanOrEqualTo(1024);
    }

    [Fact]
    public async Task McpDisabled_NeitherToolIsListedNorCallable_AndNothingIsStaged()
    {
        await using var host = await RecordCreateHost.StartAsync(mcpEnabled: false);

        foreach (var (method, parameters) in new (string, object)[]
        {
            ("tools/list", new { }),
            ("tools/call", new { name = CreateRecordTool.ToolName, arguments = Create() }),
            ("tools/call", new { name = GetRecordDraftTool.ToolName, arguments = new { draftId = Guid.NewGuid().ToString() } }),
        })
        {
            using var response = await host.PostRpcRawAsync(method, parameters);
            ((int)response.StatusCode).Should().Be(503, $"{method} with Mcp:Enabled=false");
        }

        host.World.DraftsStored.Should().Be(0);
        host.World.Submitted.Should().BeEmpty();
    }

    // ---- create: success --------------------------------------------------------------------------------------------------

    [Fact]
    public async Task CreateRecord_MatterWithHintsAndTwoFiles_StagesOneDraft_QueuesOnePrefill_AndAnswersOnlyTheDraftId()
    {
        await using var host = await RecordCreateHost.StartAsync();

        var result = await host.CreateAsync(Create(
            fields: new { title = "Acme dispute", practiceArea = "Litigation" },
            files: [RecordCreateHost.Pdf("letter.pdf"), RecordCreateHost.Pdf("notes.pdf", 128)]));

        IsError(result).Should().BeFalse(result.GetRawText());
        Text(result).Should().StartWith("Draft matter ready for review; 2 files attached.")
            .And.Contain("This step is complete").And.Contain("Do not call this tool again").And.Contain("Finish", "the window's button");
        var body = Structured(result);
        body.EnumerateObject().Select(p => p.Name).Should().Equal("draftId");
        var draftId = body.GetProperty("draftId").GetString()!;
        draftId.Should().MatchRegex("^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$", "a bare lowercase GUID (ADR-044)");

        host.World.DraftsStored.Should().Be(1);
        host.World.Submitted.Should().ContainSingle().Which.JobType.Should().Be(Sprk.Bff.Api.Services.Records.Jobs.RecordPrefillJobHandler.JobTypeName);

        var draft = await host.GetDraftAsync(draftId);
        IsError(draft).Should().BeFalse(draft.GetRawText());
        var view = Structured(draft);
        view.GetProperty("draftId").GetString().Should().Be(draftId);
        view.GetProperty("recordType").GetString().Should().Be("matter");
        view.GetProperty("hints").GetProperty("title").GetString().Should().Be("Acme dispute");
        view.GetProperty("hints").GetProperty("practiceArea").GetString().Should().Be("Litigation");
        view.GetProperty("files").EnumerateArray().Select(f => f.GetProperty("name").GetString()).Should().Equal("letter.pdf", "notes.pdf");
        view.GetProperty("files")[1].GetProperty("sizeBytes").GetInt64().Should().Be(128);
        view.GetProperty("preFill").GetProperty("stage").GetString().Should().Be("queued");
    }

    [Fact]
    public async Task CreateRecord_ProjectWithNoFiles_StagesADraft_AndQueuesNoJob()
    {
        await using var host = await RecordCreateHost.StartAsync();

        var result = await host.CreateAsync(Create(fields: new { title = "Data room", description = "Clean-up" }, recordType: "project"));

        IsError(result).Should().BeFalse(result.GetRawText());
        Text(result).Should().StartWith("Draft project ready for review.");
        host.World.DraftsStored.Should().Be(1);
        host.World.Submitted.Should().BeEmpty("a draft with no files has nothing to pre-fill");

        var view = Structured(await host.GetDraftAsync(Structured(result).GetProperty("draftId").GetString()!));
        view.GetProperty("recordType").GetString().Should().Be("project");
        view.GetProperty("files").GetArrayLength().Should().Be(0);
    }

    [Fact]
    public async Task CreateRecord_AHintNamedByItsLabel_IsStoredUnderTheFieldKey()
    {
        await using var host = await RecordCreateHost.StartAsync();

        var result = await host.RunCreateAsync(Create(fields: new Dictionary<string, string> { ["Practice Area"] = "Litigation" }));

        IsError(JsonOf(result)).Should().BeFalse(JsonOf(result).GetRawText());
        var view = JsonOf(await host.RunGetAsync(Structured(JsonOf(result)).GetProperty("draftId").GetString()!));
        Structured(view).GetProperty("hints").GetProperty("practiceArea").GetString().Should().Be("Litigation");
    }

    // ---- create: retry key ------------------------------------------------------------------------------------------------

    [Fact]
    public async Task CreateRecord_SameKeySameInputs_AnswersTheFirstDraft_AndStagesAndQueuesNothingNew()
    {
        await using var host = await RecordCreateHost.StartAsync();
        var call = Create(files: [RecordCreateHost.Pdf("letter.pdf")]);

        var first = await host.CreateAsync(call);
        var second = await host.CreateAsync(call);

        IsError(second).Should().BeFalse(second.GetRawText());
        Structured(second).GetProperty("draftId").GetString().Should().Be(Structured(first).GetProperty("draftId").GetString());
        host.World.DraftsStored.Should().Be(1);
        host.World.Submitted.Should().ContainSingle("a replay never queues the pre-fill again");
    }

    [Fact]
    public async Task CreateRecord_SameKeyOtherInputs_IsKeyReused_AndStagesNothing()
    {
        await using var host = await RecordCreateHost.StartAsync();

        await host.CreateAsync(Create(fields: new { title = "Acme dispute" }));
        var reused = await host.CreateAsync(Create(fields: new { title = "Another matter" }));

        IsError(reused).Should().BeTrue();
        Code(reused).Should().Be(McpIdempotency.KeyReusedReasonCode);
        host.World.DraftsStored.Should().Be(1);
    }

    [Fact]
    public async Task CreateRecord_SameKeyAfterTheDraftExpired_IsDraftNotFound_AskingForANewKey()
    {
        await using var host = await RecordCreateHost.StartAsync();
        var call = Create();
        await host.RunCreateAsync(call);

        host.World.Time.Advance(RecordDraftStore.DraftLifetime + TimeSpan.FromMinutes(1));
        var replay = JsonOf(await host.RunCreateAsync(call));

        IsError(replay).Should().BeTrue();
        Code(replay).Should().Be(RecordDraftStore.NotFoundReasonCode);
        Text(replay).Should().Contain("new idempotencyKey");
    }

    [Fact]
    public async Task CreateRecord_SameKeyAfterTheDraftWasDeleted_IsNoLongerOpen_AskingForANewKey()
    {
        await using var host = await RecordCreateHost.StartAsync();
        var call = Create();
        var first = JsonOf(await host.RunCreateAsync(call));
        var storeId = Guid.Parse(Structured(first).GetProperty("draftId").GetString()!).ToString("N");
        var deleted = await host.Services.GetRequiredService<RecordDraftStore>().DeleteAsync(CreateRecordTool.OwnerOf(host.DirectContext())!, storeId);
        deleted.IsOk.Should().BeTrue("the draft is removed as commit or discard (task 026) removes it, inside its 4 hours");

        var replay = JsonOf(await host.RunCreateAsync(call));

        IsError(replay).Should().BeTrue("a draft that is gone is not 'ready for review'");
        Code(replay).Should().Be(RecordDraftStore.NotFoundReasonCode);
        Text(replay).Should().Contain("no longer open").And.Contain("new idempotencyKey");
    }

    [Fact]
    public async Task CreateRecord_SameKeyWhileTheDraftIsOpen_AnswersTheSameDraft()
    {
        await using var host = await RecordCreateHost.StartAsync();
        var call = Create();
        var first = JsonOf(await host.RunCreateAsync(call));

        var replay = JsonOf(await host.RunCreateAsync(call));

        IsError(replay).Should().BeFalse(replay.GetRawText());
        Structured(replay).GetProperty("draftId").GetString().Should().Be(Structured(first).GetProperty("draftId").GetString());
        Text(replay).Should().Contain("already staged");
    }

    // ---- create: FR-02 file refusals ----------------------------------------------------------------------------------------

    public static TheoryData<string, string> FileRefusals() => new()
    {
        { "six files", RecordToolSupport.FilesTooManyReasonCode },
        { "an 11 MB file", RecordToolSupport.FilesTooLargeReasonCode },
        { "31 MB in all", RecordToolSupport.FilesTooLargeReasonCode },
        { "an .exe", RecordToolSupport.FileTypeNotAllowedReasonCode },
        { "a disallowed content type", RecordToolSupport.FileTypeNotAllowedReasonCode },
        { "a .pdf sent as octet-stream", RecordToolSupport.FileTypeNotAllowedReasonCode },
        { "a .docx sent as application/msword", RecordToolSupport.FileTypeNotAllowedReasonCode },
        { "content that is not base64", RecordToolSupport.FileInvalidReasonCode },
        { "an empty file", RecordToolSupport.FileInvalidReasonCode },
        { "a name with two dots in a row", RecordToolSupport.FileInvalidReasonCode },
        { "a name with a colon", RecordToolSupport.FileInvalidReasonCode },
        { "a name with a folder", RecordToolSupport.FileInvalidReasonCode },
        { "two files with one name", RecordToolSupport.FileInvalidReasonCode },
    };

    [Theory]
    [MemberData(nameof(FileRefusals))]
    public async Task CreateRecord_FilesOutsideFr02_AreRefusedWithTheirCode_AndNothingIsStagedOrQueued(string files, string code)
    {
        await using var host = await RecordCreateHost.StartAsync();

        var result = JsonOf(await host.RunCreateAsync(Create(files: FilesFor(files))));

        IsError(result).Should().BeTrue(files);
        Code(result).Should().Be(code, files);
        host.World.DraftsStored.Should().Be(0);
        host.World.Submitted.Should().BeEmpty();
        host.World.Dataverse.Posts.Should().BeEmpty();
    }

    private static object[] FilesFor(string files) => files switch
    {
        "six files" => [.. Enumerable.Range(1, 6).Select(i => RecordCreateHost.Pdf($"f{i}.pdf"))],
        "an 11 MB file" => [RecordCreateHost.Pdf("big.pdf", 11 * MiB)],
        "31 MB in all" => [RecordCreateHost.Pdf("a.pdf", 8 * MiB), RecordCreateHost.Pdf("b.pdf", 8 * MiB), RecordCreateHost.Pdf("c.pdf", 8 * MiB), RecordCreateHost.Pdf("d.pdf", 7 * MiB)],
        "an .exe" => [new { name = "tool.exe", contentType = "application/pdf", content = Convert.ToBase64String([1, 2, 3]) }],
        "a disallowed content type" => [new { name = "letter.pdf", contentType = "text/html", content = Convert.ToBase64String([1, 2, 3]) }],
        "a .pdf sent as octet-stream" => [new { name = "letter.pdf", contentType = "application/octet-stream", content = Convert.ToBase64String([1, 2, 3]) }],
        "a .docx sent as application/msword" => [new { name = "letter.docx", contentType = "application/msword", content = Convert.ToBase64String([1, 2, 3]) }],
        "content that is not base64" => [new { name = "letter.pdf", contentType = "application/pdf", content = "not*base64!" }],
        "an empty file" => [new { name = "letter.pdf", contentType = "application/pdf", content = string.Empty }],
        "a name with two dots in a row" => [RecordCreateHost.Pdf("Acme Inc..pdf")],
        "a name with a colon" => [RecordCreateHost.Pdf("ok.pdf"), new { name = "RE: Acme.eml", contentType = "message/rfc822", content = Convert.ToBase64String([1, 2, 3]) }],
        "a name with a folder" => [RecordCreateHost.Pdf("folder/letter.pdf")],
        "two files with one name" => [RecordCreateHost.Pdf("letter.pdf"), RecordCreateHost.Pdf("Letter.PDF ")],
        _ => throw new ArgumentOutOfRangeException(nameof(files)),
    };

    [Theory]
    [InlineData("letter.pdf", "application/octet-stream")]
    [InlineData("letter.docx", "application/msword")]
    public async Task CreateRecord_ARightExtensionWithAnUnacceptedContentType_IsToldToFixOrLeaveOutTheContentType(string name, string contentType)
    {
        await using var host = await RecordCreateHost.StartAsync();

        var result = JsonOf(await host.RunCreateAsync(Create(files: [new { name, contentType, content = Convert.ToBase64String([1, 2, 3]) }])));

        Code(result).Should().Be(RecordToolSupport.FileTypeNotAllowedReasonCode);
        Text(result).Should().Contain("contentType").And.Contain("application/pdf").And.Contain("leave contentType out")
            .And.NotContain("leave the others out", "the file's type is fine; only its contentType is wrong");
    }

    [Fact]
    public async Task CreateRecord_AFileWithADisallowedExtension_IsToldToLeaveItOut()
    {
        await using var host = await RecordCreateHost.StartAsync();

        var result = JsonOf(await host.RunCreateAsync(Create(files: FilesFor("an .exe"))));

        Code(result).Should().Be(RecordToolSupport.FileTypeNotAllowedReasonCode);
        Text(result).Should().Contain("leave the others out");
    }

    [Theory]
    [InlineData("a name with a colon", "File 2 has a name that cannot be used", "Acme")]
    [InlineData("two files with one name", "File 2 has the same name as an earlier file", "etter")]
    public async Task CreateRecord_ANameThatCouldNotBeSaved_IsNamedByPosition_NeverByName(string files, string words, string nameText)
    {
        await using var host = await RecordCreateHost.StartAsync();

        var result = JsonOf(await host.RunCreateAsync(Create(files: FilesFor(files))));

        Text(result).Should().Contain(words).And.NotContain(nameText);
    }

    [Fact]
    public async Task CreateRecord_AFileJustUnderTenMegabytesAsCrlfWrappedBase64_IsNotRefusedAsTooLarge()
    {
        await using var host = await RecordCreateHost.StartAsync();
        var bytes = Enumerable.Range(0, (10 * MiB) - 1).Select(i => (byte)(i % 251)).ToArray();
        var wrapped = Convert.ToBase64String(bytes, Base64FormattingOptions.InsertLineBreaks).Replace("\r\n", "\n").Replace("\n", "\r\n");
        wrapped.Length.Should().BeGreaterThan(10 * MiB * 4 / 3, "the wrapped text is longer than the file's own base64, so a length that counts the line breaks is over the limit");

        var result = JsonOf(await host.RunCreateAsync(Create(files: [new { name = "letter.pdf", contentType = "application/pdf", content = wrapped }])));

        IsError(result).Should().BeFalse(result.GetRawText());
        Text(result).Should().StartWith("Draft matter ready for review; 1 file attached.");
    }

    [Fact]
    public async Task CreateRecord_ExactlyFiveFilesOfTenMegabytes_TwentyNineInAll_IsNotRefused()
    {
        await using var host = await RecordCreateHost.StartAsync();

        var result = JsonOf(await host.RunCreateAsync(Create(files:
            [RecordCreateHost.Pdf("a.pdf", 10 * MiB), RecordCreateHost.Pdf("b.pdf", 10 * MiB), RecordCreateHost.Pdf("c.pdf", 3 * MiB),
             RecordCreateHost.Pdf("d.pdf", 3 * MiB), RecordCreateHost.Pdf("e.pdf", 3 * MiB)])));

        IsError(result).Should().BeFalse(result.GetRawText());
        Text(result).Should().StartWith("Draft matter ready for review; 5 files attached.");
    }

    // ---- create: arguments -------------------------------------------------------------------------------------------------

    [Fact]
    public async Task CreateRecord_AFieldCopilotMayNotSet_IsFieldNotEditable_NamingTheEditableFields()
    {
        await using var host = await RecordCreateHost.StartAsync();

        var result = JsonOf(await host.RunCreateAsync(Create(fields: new { number = "MAT-1" })));

        Code(result).Should().Be(RecordFieldSets.FieldNotEditableReasonCode);
        Text(result).Should().Contain("Title").And.Contain("Practice Area").And.NotContain("MAT-1");
        host.World.DraftsStored.Should().Be(0);
    }

    [Fact]
    public async Task CreateRecord_HintsOverTheirJoinedBudget_AreInvalidArgument_AndNothingIsStaged()
    {
        await using var host = await RecordCreateHost.StartAsync();
        // Each hint is within 2,000 characters; together, as escaped JSON, they are over the budget by one character's worth.
        var hint = new string('<', (CreateRecordTool.HintsMaxJsonBytes / 6 / 5) + 1);

        var result = JsonOf(await host.RunCreateAsync(Create(fields: new { title = hint, description = hint, type = hint, practiceArea = hint, assignedTo = hint })));

        Code(result).Should().Be("mcp.invalid_argument");
        Text(result).Should().Contain("too long together").And.NotContain("<");
        host.World.DraftsStored.Should().Be(0);
    }

    [Theory]
    [InlineData("invoice")]
    [InlineData("")]
    public async Task CreateRecord_ARecordTypeOtherThanMatterOrProject_IsInvalidArgument(string recordType)
    {
        await using var host = await RecordCreateHost.StartAsync();

        var result = JsonOf(await host.RunCreateAsync(new { recordType, idempotencyKey = "k" }));

        Code(result).Should().Be("mcp.invalid_argument");
        host.World.DraftsStored.Should().Be(0);
    }

    [Fact]
    public async Task CreateRecord_NoIdempotencyKey_OrAnUnknownArgument_IsInvalidArgument()
    {
        await using var host = await RecordCreateHost.StartAsync();

        Code(JsonOf(await host.RunCreateAsync(new { recordType = "matter" }))).Should().Be("mcp.invalid_argument");
        Code(JsonOf(await host.RunCreateAsync(new { recordType = "matter", idempotencyKey = "k", owner = "x" }))).Should().Be("mcp.invalid_argument");
        host.World.DraftsStored.Should().Be(0);
    }

    // ---- create: store and queue faults -------------------------------------------------------------------------------------

    [Fact]
    public async Task CreateRecord_QueueUnavailable_StillReturnsTheDraft_AtStageFailedQueueUnavailable()
    {
        await using var host = await RecordCreateHost.StartAsync();
        host.World.JobFault = new InvalidOperationException("Service Bus is down");

        var result = JsonOf(await host.RunCreateAsync(Create(files: [RecordCreateHost.Pdf("letter.pdf")])));

        IsError(result).Should().BeFalse(result.GetRawText());
        Text(result).Should().Contain("Reading the files could not start");
        var view = Structured(JsonOf(await host.RunGetAsync(Structured(result).GetProperty("draftId").GetString()!)));
        view.GetProperty("preFill").GetProperty("stage").GetString().Should().Be("failed");
        view.GetProperty("preFill").GetProperty("reasonCode").GetString().Should().Be(RecordPrefillJobHandler.Reasons.QueueUnavailable);
    }

    [Fact]
    public async Task CreateRecord_AfterQueueUnavailable_ASameKeyRetryRequeuesNothing_AndANewKeyStagesAFreshDraftThatIsQueued()
    {
        await using var host = await RecordCreateHost.StartAsync();
        var call = Create(files: [RecordCreateHost.Pdf("letter.pdf")]);
        host.World.JobFault = new InvalidOperationException("Service Bus is down");
        var first = JsonOf(await host.RunCreateAsync(call));
        host.World.JobFault = null;

        var replay = JsonOf(await host.RunCreateAsync(call));
        var fresh = JsonOf(await host.RunCreateAsync(Create(files: [RecordCreateHost.Pdf("letter.pdf")], key: "key-2")));

        Structured(replay).GetProperty("draftId").GetString().Should().Be(Structured(first).GetProperty("draftId").GetString());
        Text(replay).Should().Contain("Reading the files could not start", "a replay says what the first call said");
        Structured(fresh).GetProperty("draftId").GetString().Should().NotBe(Structured(first).GetProperty("draftId").GetString());
        host.World.DraftsStored.Should().Be(2);
        host.World.Submitted.Should().ContainSingle("only the fresh draft is queued; the failed draft is never re-queued");
    }

    [Fact]
    public async Task CreateRecord_DraftStoreUnavailable_IsAnError_AndNothingIsQueued()
    {
        await using var host = await RecordCreateHost.StartAsync();
        host.World.Cache.ThrowOnSet = true;

        var result = JsonOf(await host.RunCreateAsync(Create(files: [RecordCreateHost.Pdf("letter.pdf")])));

        IsError(result).Should().BeTrue();
        Code(result).Should().Be(RecordDraftStore.UnavailableReasonCode);
        host.World.Submitted.Should().BeEmpty();
    }

    // ---- get draft ----------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("not-a-guid")]
    [InlineData("00000000-0000-0000-0000-000000000000")]
    [InlineData("8e7f2a5c-1d4b-4c3a-9e8f-7a6b5c4d3e2f")]
    public async Task GetRecordDraft_AnIdThatNamesNoDraft_IsDraftNotFound(string draftId)
    {
        await using var host = await RecordCreateHost.StartAsync();

        var result = JsonOf(await host.RunGetAsync(draftId));

        Code(result).Should().Be(RecordDraftStore.NotFoundReasonCode);
    }

    [Fact]
    public async Task GetRecordDraft_DraftStoreUnavailable_IsUnavailable()
    {
        await using var host = await RecordCreateHost.StartAsync();
        var created = JsonOf(await host.RunCreateAsync(Create()));
        host.World.Cache.ThrowOnGet = true;

        var result = JsonOf(await host.RunGetAsync(Structured(created).GetProperty("draftId").GetString()!));

        Code(result).Should().Be(RecordDraftStore.UnavailableReasonCode);
    }

    [Fact]
    public async Task GetRecordDraft_TheStoreIdForm_ReadsTheSameDraft()
    {
        await using var host = await RecordCreateHost.StartAsync();
        var draftId = Structured(JsonOf(await host.RunCreateAsync(Create()))).GetProperty("draftId").GetString()!;

        var result = JsonOf(await host.RunGetAsync(Guid.Parse(draftId).ToString("N")));

        Structured(result).GetProperty("draftId").GetString().Should().Be(draftId);
    }
}
