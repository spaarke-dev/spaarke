// CONTRACT — spaarke_update_record on /mcp/legal-operations, and the update proposal spaarke_get_record_draft returns to the record card's
// confirm mode (spaarkeai-mcp-bff-api-r3 task 042, spec FR-10, FR-02, FR-03, NFR-02, NFR-04, NFR-06, NFR-08). KEEP path: endpoint-contract.
// The must-not-leak, no-caller and cross-caller cases are in tests/integration/auth/Mcp/Records/UpdateRecordToolMustNotLeakTests.cs.
//
// WHAT RUNS: the production MCP module serving the production tools over the real record resolver, caller read, lookup search, RecordUpdateService,
// draft store and pre-fill queue, substituted only at module boundaries: see RecordUpdateHost.

using System.Text;
using System.Text.Json;
using FluentAssertions;
using Sprk.Bff.Api.Api.Mcp;
using Sprk.Bff.Api.Api.Mcp.LegalOperations.Documents;
using Sprk.Bff.Api.Api.Mcp.LegalOperations.Records;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.RecordCreation;
using Sprk.Bff.Api.Services.Records;
using Sprk.Bff.Api.Services.Records.Jobs;
using Xunit;
using static Sprk.Bff.Api.Tests.Api.Mcp.Records.RecordToolsTestSupport;

namespace Sprk.Bff.Api.Tests.Api.Mcp.Records;

public sealed class UpdateRecordToolContractTests
{
    private const int MiB = 1024 * 1024;

    private static object Update(
        object[] changes, string record = "2026-0142", string recordType = "matter", object[]? files = null, string key = "key-1") =>
        files is null
            ? new { recordType, record, changes, idempotencyKey = key }
            : new { recordType, record, changes, files, idempotencyKey = key };

    private static object Change(string field, string value) => new { field, value };

    private static object Pdf(string name, int bytes = 64) => RecordCreateHost.Pdf(name, bytes);

    private static JsonElement ProposalOf(JsonElement draftResult) => Structured(draftResult).GetProperty("proposal");

    private static JsonElement Row(JsonElement rows, string field) =>
        rows.EnumerateArray().Single(r => r.GetProperty("field").GetString() == field);

    // ---- the descriptor ----------------------------------------------------------------------------------------------

    [Fact]
    public async Task ToolsList_UpdateRecord_IsAModelVisibleReversibleWriteOpeningTheRecordCard_WithAClosedSchema()
    {
        await using var host = await RecordUpdateHost.StartWithRecordsAsync();

        var tools = (await host.RpcAsync("tools/list", new { })).GetProperty("tools").EnumerateArray().ToList();
        var update = tools.Single(t => t.GetProperty("name").GetString() == UpdateRecordTool.ToolName);

        var annotations = update.GetProperty("annotations");
        annotations.GetProperty("readOnlyHint").GetBoolean().Should().BeFalse();
        annotations.GetProperty("destructiveHint").GetBoolean().Should().BeFalse();
        annotations.GetProperty("idempotentHint").GetBoolean().Should().BeTrue();
        annotations.GetProperty("openWorldHint").GetBoolean().Should().BeFalse();
        update.GetProperty("title").GetString().Should().NotBeNullOrWhiteSpace();
        var description = update.GetProperty("description").GetString()!;
        description.Length.Should().BeLessThanOrEqualTo(1024);
        description.Should().Contain("Use for").And.Contain("Not for").And.Contain("spaarke_create_record").And.Contain("spaarke_show_record");
        description[..description.IndexOf("Not for", StringComparison.Ordinal)].Should().Contain(
            "assigned attorney",
            "FR-18: \"change the assigned attorney\" must reach this tool, which refuses it naming the editable fields; under \"Not for\" the host "
            + "answered by itself or went to another connector (routing eval 2026-12-29)");
        description.Should().Contain("never as Assigned To", "the server cannot tell a mislabelled attorney from a real Assigned To change");

        var ui = update.GetProperty("_meta").GetProperty("ui");
        ui.GetProperty("resourceUri").GetString().Should().Be(RecordCardWidgetResource.Uri).And.Be("ui://spaarke/record-card.html");
        ui.TryGetProperty("visibility", out _).Should().BeFalse("the MCP Apps default (model and app) applies, as for spaarke_run_playbook (GitHub #4621)");

        var schema = update.GetProperty("inputSchema");
        schema.GetProperty("required").EnumerateArray().Select(v => v.GetString())
            .Should().BeEquivalentTo("recordType", "record", "changes", "idempotencyKey");
        schema.GetProperty("additionalProperties").GetBoolean().Should().BeFalse();
        schema.GetProperty("properties").EnumerateObject().Select(p => p.Name)
            .Should().BeEquivalentTo("recordType", "record", "changes", "files", "idempotencyKey");
    }

    [Fact]
    public async Task McpDisabled_UpdateRecordIsNeitherListedNorCallable_AndNothingIsStaged()
    {
        await using var host = await RecordUpdateHost.StartWithRecordsAsync(mcpEnabled: false);

        foreach (var (method, parameters) in new (string, object)[]
        {
            ("tools/list", new { }),
            ("tools/call", new { name = UpdateRecordTool.ToolName, arguments = Update([Change("title", "Acme v. Initech")]) }),
        })
        {
            using var response = await host.PostRpcRawAsync(method, parameters);
            ((int)response.StatusCode).Should().Be(503, $"{method} with Mcp:Enabled=false");
        }

        host.World.DraftsStored.Should().Be(0);
    }

    // ---- staging a text change -----------------------------------------------------------------------------------------

    [Fact]
    public async Task UpdateRecord_TitleOfAReadableMatter_StagesTheProposalOldToNew_AndOpensTheCardInConfirmMode_WithNoDataverseWrite()
    {
        await using var host = await RecordUpdateHost.StartWithRecordsAsync();

        var result = await host.UpdateAsync(Update([Change("Title", "Acme v. Initech")]));

        IsError(result).Should().BeFalse(result.GetRawText());
        var body = Structured(result);
        body.GetProperty("mode").GetString().Should().Be("confirm");
        body.GetProperty("recordType").GetString().Should().Be("matter");
        body.GetProperty("recordId").GetString().Should().Be(RecordUpdateHost.MatterId.ToString("D"));
        var draftId = body.GetProperty("draftId").GetString()!;
        Guid.TryParseExact(draftId, "D", out _).Should().BeTrue();
        Text(result).Should().Contain("This step is complete").And.Contain("Do not call this tool again");
        Text(result).Should().Contain("2026-0142").And.Contain("Title").And.Contain("Save")
            .And.NotContain("Acme v. Initech", "the text names fields, never values (FR-10 c)").And.NotContain("Acme v. Globex");

        var stored = await host.ReadDraftAsync(draftId);
        stored!.Kind.Should().Be(RecordDraftKind.Update);
        stored.Proposal!.RecordId.Should().Be(RecordUpdateHost.MatterId.ToString("D"));
        stored.Proposal.RowVersion.Should().Be("4711", "the row version of the caller's one read, for the conditional save (task 043)");
        stored.Proposal.Changes.Should().ContainSingle()
            .Which.Should().Be(new RecordDraftChange("title", "Acme v. Globex", "Acme v. Initech", RecordChangeSource.Typed));
        stored.Files.Should().BeEmpty();

        host.World.User.Writes.Should().BeEmpty("the tool stages only (NFR-04)");
        host.World.Submitted.Should().BeEmpty("no file, no pre-fill");
        host.World.DraftsStored.Should().Be(1);
    }

    [Fact]
    public async Task GetRecordDraft_ForAnUpdateProposal_ReturnsTheConfirmView_WithFieldKeysColumnsAndOldAndNewValues()
    {
        await using var host = await RecordUpdateHost.StartWithRecordsAsync();
        var draftId = Structured(await host.UpdateAsync(Update([Change("description", "A narrower dispute"), Change("title", "Acme v. Initech")])))
            .GetProperty("draftId").GetString()!;

        var view = await host.GetDraftAsync(draftId);

        IsError(view).Should().BeFalse(view.GetRawText());
        Structured(view).GetProperty("recordType").GetString().Should().Be("matter");
        var proposal = ProposalOf(view);
        proposal.GetProperty("recordId").GetString().Should().Be(RecordUpdateHost.MatterId.ToString("D"));
        proposal.GetProperty("recordNumber").GetString().Should().Be("2026-0142", "the card names the record it changes (task 044)");
        proposal.GetProperty("recordTitle").GetString().Should().Be("Acme v. Globex", "the title as read when staged, before the change");
        var changes = proposal.GetProperty("changes");
        changes.EnumerateArray().Select(r => r.GetProperty("field").GetString()).Should().Equal(["title", "description"], "field-set order");
        var title = Row(changes, "title");
        title.GetProperty("label").GetString().Should().Be("Title");
        title.GetProperty("column").GetString().Should().Be("sprk_mattername");
        title.GetProperty("currentValue").GetString().Should().Be("Acme v. Globex");
        title.GetProperty("newValue").GetString().Should().Be("Acme v. Initech");
        title.GetProperty("source").GetString().Should().Be("typed");
        title.GetProperty("included").GetBoolean().Should().BeTrue();
        title.TryGetProperty("candidates", out _).Should().BeFalse("a text field has no candidates");
        Row(changes, "description").GetProperty("currentValue").GetString().Should().Be("A dispute over the master services agreement");
        proposal.GetProperty("fileProposals").GetArrayLength().Should().Be(0);
    }

    [Fact]
    public async Task GetRecordDraft_ForACreateDraft_HasNoProposal_SoTheCreateBytesAreUnchanged()
    {
        await using var host = await RecordUpdateHost.StartWithRecordsAsync();
        var owner = RecordDraftOwner.TryCreate(McpTestHost.TenantId, RecordUpdateHost.CallerOid.ToString("D"))!;
        var created = await host.Drafts.CreateAsync(owner, new RecordDraftNew(RecordDraftKind.Create, "matter", new Dictionary<string, string>(), []));

        var view = await host.GetDraftAsync(Guid.ParseExact(created.Value!.DraftId, "N").ToString("D"));

        IsError(view).Should().BeFalse(view.GetRawText());
        Structured(view).TryGetProperty("proposal", out _).Should().BeFalse();
    }

    [Fact]
    public async Task GetRecordDraft_ATypedValueLongerThanThePrefillBudget_IsReturnedWhole_BecauseSaveWritesTheStoredValue()
    {
        await using var host = await RecordUpdateHost.StartWithRecordsAsync();
        // 120 CJK characters are 360 UTF-8 bytes but 720 as the escaped JSON the card reads (over the 600-byte pre-fill clip); 1,400 are 8,400.
        var title = string.Concat(Enumerable.Repeat("\u4E2D\u6587\u6807\u9898", 30));
        var description = string.Concat(Enumerable.Repeat("\u8BF4\u660E\u6587\u5B57", 350));
        var draftId = Structured(await host.UpdateAsync(Update([Change("Title", title), Change("Description", description)])))
            .GetProperty("draftId").GetString()!;

        var changes = ProposalOf(await host.GetDraftAsync(draftId)).GetProperty("changes");

        title.Length.Should().Be(120);
        Row(changes, "title").GetProperty("newValue").GetString().Should().Be(title, "the card shows exactly what Save will write");
        Row(changes, "description").GetProperty("newValue").GetString().Should().Be(description);
        (await host.ReadDraftAsync(draftId))!.Proposal!.Changes.Select(c => c.NewValue).Should().BeEquivalentTo([title, description]);
    }

    [Fact]
    public async Task UpdateRecord_ATitleOverTheColumnsThousandCharacters_IsRefusedNamingTheField_WithoutTheValue()
    {
        await using var host = await RecordUpdateHost.StartWithRecordsAsync();

        var result = JsonOf(await host.RunUpdateAsync(Update([Change("Title", new string('T', 1001))])));

        IsError(result).Should().BeTrue();
        Code(result).Should().Be(DocumentToolSupport.InvalidArgumentReasonCode);
        Text(result).Should().Contain("Title").And.Contain("1000").And.NotContain("TTTTT");
        host.World.DraftsStored.Should().Be(0);
        IsError(JsonOf(await host.RunUpdateAsync(Update([Change("Title", new string('T', 1000))], key: "key-2")))).Should().BeFalse("1,000 is the column's length");
    }

    // ---- lookups (FR-10: one match staged, several to pick) -------------------------------------------------------------

    [Fact]
    public async Task UpdateRecord_AssignedToWithExactlyOneReadableContact_StagesThatContact()
    {
        await using var host = await RecordUpdateHost.StartWithRecordsAsync();

        var result = await host.UpdateAsync(Update([Change("Assigned To", "Jordan Lee")]));

        IsError(result).Should().BeFalse(result.GetRawText());
        Text(result).Should().NotContain("picks", "one contact matched").And.NotContain("Jordan");
        var stored = await host.ReadDraftAsync(Structured(result).GetProperty("draftId").GetString()!);
        stored!.Proposal!.LookupChoices.Should().ContainSingle()
            .Which.SelectedId.Should().Be(RecordUpdateHost.JordanId.ToString("D"));
        var change = stored.Proposal.Changes.Should().ContainSingle().Subject;
        change.Field.Should().Be("assignedTo", "Changes[].Field holds the RecordFieldSets key, not the column (task 023 note a)");
        change.CurrentValue.Should().Be("Pat Doe");
        change.NewValue.Should().Be("Jordan Lee (jordan.lee@contoso.com)");

        var view = Row(ProposalOf(await host.GetDraftAsync(Structured(result).GetProperty("draftId").GetString()!)).GetProperty("changes"), "assignedTo");
        view.GetProperty("column").GetString().Should().Be("sprk_assignedtointernal");
        view.GetProperty("targetEntity").GetString().Should().Be("contact");
        view.GetProperty("selectedId").GetString().Should().Be(RecordUpdateHost.JordanId.ToString("D"));
        view.GetProperty("candidates").GetArrayLength().Should().Be(1);
    }

    [Fact]
    public async Task UpdateRecord_AssignedToMatchingSeveralContacts_StagesTheCandidatesForThePick_WithNoSelection()
    {
        await using var host = await RecordUpdateHost.StartWithRecordsAsync();

        var result = await host.UpdateAsync(Update([Change("assignedTo", "Alex Kim")]));

        IsError(result).Should().BeFalse(result.GetRawText());
        Text(result).Should().Contain("picks the value for Assigned To").And.NotContain("Alex");
        var stored = await host.ReadDraftAsync(Structured(result).GetProperty("draftId").GetString()!);
        var choice = stored!.Proposal!.LookupChoices.Should().ContainSingle().Subject;
        choice.SelectedId.Should().BeNull();
        choice.Candidates.Select(c => c.Id).Should().BeEquivalentTo([RecordUpdateHost.AlexOneId.ToString("D"), RecordUpdateHost.AlexTwoId.ToString("D")]);
        stored.Proposal.Changes.Single().NewValue.Should().BeNull("nothing is chosen until the user picks");
    }

    [Fact]
    public async Task UpdateRecord_AssignedToMatchingNoReadableContact_StagesAnEmptyPick()
    {
        await using var host = await RecordUpdateHost.StartWithRecordsAsync();

        var result = await host.UpdateAsync(Update([Change("assignedTo", "Nobody Here")]));

        IsError(result).Should().BeFalse(result.GetRawText());
        var stored = await host.ReadDraftAsync(Structured(result).GetProperty("draftId").GetString()!);
        stored!.Proposal!.LookupChoices.Single().Candidates.Should().BeEmpty();
        stored.Proposal.LookupChoices.Single().SelectedId.Should().BeNull();
    }

    [Fact]
    public async Task UpdateRecord_WhenTheLookupSearchFails_IsAnErrorAndStagesNothing()
    {
        await using var host = await RecordUpdateHost.StartWithRecordsAsync();
        host.World.User.Lookups.Override = () => DataverseUserResponse.Fail(503, "service_error", "down");

        var result = await host.UpdateAsync(Update([Change("Title", "Acme v. Initech"), Change("assignedTo", "Jordan Lee")]));

        IsError(result).Should().BeTrue();
        host.World.DraftsStored.Should().Be(0, "fail closed: never a proposal with a partial or empty-looking list");
    }

    // ---- FR-10 a: not editable --------------------------------------------------------------------------------------

    [Theory]
    [InlineData("assigned attorney")]
    [InlineData("Assigned Attorney 1")]
    [InlineData("paralegal")]
    [InlineData("law firm")]
    [InlineData("external")]
    [InlineData("Number")]
    [InlineData("matter colour")]
    public async Task UpdateRecord_AFieldOutsideTheEditableSet_IsFieldNotEditable_ListingTheEditableFields_AndStagesNothing(string field)
    {
        await using var host = await RecordUpdateHost.StartWithRecordsAsync();

        var result = await host.UpdateAsync(Update([Change("Title", "Acme v. Initech"), Change(field, "Pat Doe")]));

        IsError(result).Should().BeTrue(field);
        Code(result).Should().Be(RecordFieldSets.FieldNotEditableReasonCode);
        Text(result).Should().Contain("Title").And.Contain("Description").And.Contain("Practice Area").And.Contain("Assigned To")
            .And.NotContain("Pat Doe");
        host.World.DraftsStored.Should().Be(0);
        host.World.User.Reads.Should().BeEmpty("the arguments are refused before the record is read");
    }

    // ---- FR-10 b: unchanged values ------------------------------------------------------------------------------------

    [Fact]
    public async Task UpdateRecord_WhenEveryValueIsAlreadySet_SaysNoChangeIsNeeded_WithNoCardAndNothingStaged()
    {
        await using var host = await RecordUpdateHost.StartWithRecordsAsync();

        var result = await host.UpdateAsync(Update([Change("Title", "Acme v. Globex"), Change("assignedTo", "pat doe")]));

        IsError(result).Should().BeFalse(result.GetRawText());
        Structured(result).GetProperty("mode").GetString().Should().Be("unchanged");
        Structured(result).TryGetProperty("draftId", out _).Should().BeFalse("no card opens");
        Text(result).Should().Contain("No change is needed").And.Contain("Title").And.Contain("Assigned To").And.NotContain("Pat Doe");
        host.World.DraftsStored.Should().Be(0);
    }

    [Fact]
    public async Task UpdateRecord_AChangeEqualToTheCurrentValue_IsDropped_AndTheRestIsStaged()
    {
        await using var host = await RecordUpdateHost.StartWithRecordsAsync();

        var result = await host.UpdateAsync(Update([Change("Title", "Acme v. Globex"), Change("Practice Area", "Employment")]));

        IsError(result).Should().BeFalse(result.GetRawText());
        Text(result).Should().Contain("Practice Area").And.Contain("Already set to that value, so left out: Title");
        var stored = await host.ReadDraftAsync(Structured(result).GetProperty("draftId").GetString()!);
        stored!.Proposal!.Changes.Select(c => c.Field).Should().Equal("practiceArea");
        stored.Proposal.LookupChoices.Single().SelectedId.Should().Be(RecordUpdateHost.EmploymentId.ToString("D"));
    }

    [Fact]
    public async Task UpdateRecord_ATitleTypedEqualToItsCurrentValue_IsPinned_SoNoFileRowIsShownForIt()
    {
        await using var host = await RecordUpdateHost.StartWithRecordsAsync();
        var result = await host.UpdateAsync(Update([Change("Title", "Acme v. Globex"), Change("Description", "A narrower dispute")], files: [Pdf("letter.pdf")]));
        var draftId = Structured(result).GetProperty("draftId").GetString()!;
        (await host.ReadDraftAsync(draftId))!.Proposal!.PinnedFields.Should().Equal("title");
        // As the pre-fill job would leave it if it ignored the pin, and the stored proposal read as any other draft's.
        await host.SeedFileProposalsAsync(
            draftId,
            new RecordDraftChange("title", null, "Title From The File", RecordChangeSource.File),
            new RecordDraftChange("description", null, "Description From The File", RecordChangeSource.File));

        var proposal = ProposalOf(await host.GetDraftAsync(draftId));

        proposal.GetProperty("changes").EnumerateArray().Select(r => r.GetProperty("field").GetString()).Should().Equal("description");
        proposal.GetProperty("fileProposals").GetArrayLength().Should().Be(0, "the user said the title stays as it is; a typed field never takes a file value");
    }

    [Fact]
    public async Task UpdateRecord_WithOnlyUnchangedValuesButAFile_StagesTheFileForThePrefill()
    {
        await using var host = await RecordUpdateHost.StartWithRecordsAsync();

        var result = await host.UpdateAsync(Update([Change("Title", "Acme v. Globex")], files: [Pdf("letter.pdf")]));

        IsError(result).Should().BeFalse(result.GetRawText());
        Structured(result).GetProperty("mode").GetString().Should().Be("confirm");
        Text(result).Should().Contain("Staged 1 file").And.NotContain("letter.pdf");
        host.World.Submitted.Should().ContainSingle();
    }

    // ---- the record (FR-07 resolution) ----------------------------------------------------------------------------------

    [Fact]
    public async Task UpdateRecord_WhenNoRecordMatches_IsNotFound_WithNoCard()
    {
        await using var host = await RecordUpdateHost.StartWithRecordsAsync();

        var result = await host.UpdateAsync(Update([Change("Title", "x")], record: "2099-0001"));

        IsError(result).Should().BeTrue();
        Code(result).Should().Be(RecordToolSupport.NotFoundReasonCode);
        Structured(result).TryGetProperty("draftId", out _).Should().BeFalse();
        host.World.DraftsStored.Should().Be(0);
    }

    [Fact]
    public async Task UpdateRecord_WhenSeveralRecordsMatch_IsAmbiguous_WithAtMostFiveNumberedCandidates_AndAsksToCallThisToolAgain()
    {
        await using var host = await RecordUpdateHost.StartWithRecordsAsync();
        var ids = Enumerable.Range(1, 7).Select(i => Guid.Parse($"a1b2c3d4-0000-4000-8000-0000000001{i:00}")).ToList();
        foreach (var id in ids)
        {
            host.Grant(RecordUpdateHost.Matters, id);
        }

        host.World.Search.RecordIndex.Returns([.. ids.Select((id, i) => Hit(id, "Same Title", $"2026-01{i:00}"))]);

        var result = await host.UpdateAsync(Update([Change("Description", "x")], record: "Same Title"));

        IsError(result).Should().BeTrue();
        Code(result).Should().Be(RecordToolSupport.AmbiguousReasonCode);
        var text = Text(result);
        text.Should().Contain("spaarke_update_record").And.NotContain("spaarke_show_record");
        Enumerable.Range(0, 7).Count(i => text.Contains($"2026-01{i:00}")).Should().BeLessThanOrEqualTo(5);
        host.World.DraftsStored.Should().Be(0);
    }

    // ---- FR-10: RecordUpdateService's pre-confirm refusals ------------------------------------------------------------

    [Fact]
    public async Task PreConfirm_WhenRecordUpdateServiceRefusesTheColumns_IsAnErrorWithTheServicesReasonCode()
    {
        await using var host = await RecordUpdateHost.StartWithRecordsAsync();
        var updates = host.DirectContext().RequestServices.GetService(typeof(RecordUpdateService)) as RecordUpdateService;
        // No field-set column of a matter or project is refused before the confirm today; a writer-only table shows the mapping.
        var writerOnly = RecordFieldSets.Get("matter")! with { Table = "sprk_signal" };
        var item = UpdateRecordTool.ItemOf(writerOnly, [new RecordDraftChange("title", null, "x", RecordChangeSource.Typed)], []);

        var refusal = await UpdateRecordTool.PreConfirmAsync(updates!, writerOnly, Guid.NewGuid(), item, CancellationToken.None);

        refusal.Should().NotBeNull();
        refusal!.ReasonCode.Should().Be(RecordTableRules.ChangedOnlyByItsWriterReasonCode);
        refusal.Message.Should().Contain(RecordTableRules.ChangedOnlyByItsWriterReasonCode).And.NotContain("chat");
    }

    [Fact]
    public async Task PreConfirm_ForTheMatterFieldSetColumns_DoesNotRefuse()
    {
        await using var host = await RecordUpdateHost.StartWithRecordsAsync();
        var updates = (RecordUpdateService)host.DirectContext().RequestServices.GetService(typeof(RecordUpdateService))!;
        var set = RecordFieldSets.Get("matter")!;
        var changes = set.EditableFields.Select(f => new RecordDraftChange(f.Key, null, "x", RecordChangeSource.Typed)).ToList();
        var choices = set.EditableFields.Where(f => f.Lookup is not null)
            .Select(f => new RecordLookupChoice(f.Key, [], Guid.NewGuid().ToString("D"))).ToList();

        var item = UpdateRecordTool.ItemOf(set, changes, choices);

        (await UpdateRecordTool.PreConfirmAsync(updates, set, RecordUpdateHost.MatterId, item, CancellationToken.None)).Should().BeNull();
        item.EnumerateObject().Select(p => p.Name).Should().BeEquivalentTo(set.EditableFields.Select(f => f.LogicalName));
        item.GetProperty("sprk_assignedtointernal").GetProperty("relatedTable").GetString().Should().Be("contact");
    }

    // ---- FR-02 files and the pre-fill ---------------------------------------------------------------------------------

    [Theory]
    [InlineData("six files", RecordToolSupport.FilesTooManyReasonCode)]
    [InlineData("an 11 MB file", RecordToolSupport.FilesTooLargeReasonCode)]
    [InlineData("31 MB in all", RecordToolSupport.FilesTooLargeReasonCode)]
    [InlineData("an .exe", RecordToolSupport.FileTypeNotAllowedReasonCode)]
    [InlineData("content that is not base64", RecordToolSupport.FileInvalidReasonCode)]
    [InlineData("a name with a colon", RecordToolSupport.FileInvalidReasonCode)]
    [InlineData("two files with one name", RecordToolSupport.FileInvalidReasonCode)]
    public async Task UpdateRecord_FilesOverTheLimits_AreRefusedWithTheReasonCode_AndNothingIsStagedOrQueued(string files, string code)
    {
        await using var host = await RecordUpdateHost.StartWithRecordsAsync();

        var result = JsonOf(await host.RunUpdateAsync(Update([Change("Title", "Acme v. Initech")], files: FilesFor(files))));

        IsError(result).Should().BeTrue(files);
        Code(result).Should().Be(code, files);
        host.World.DraftsStored.Should().Be(0);
        host.World.Submitted.Should().BeEmpty();
    }

    private static object[] FilesFor(string files) => files switch
    {
        "six files" => [.. Enumerable.Range(1, 6).Select(i => Pdf($"f{i}.pdf"))],
        "an 11 MB file" => [Pdf("big.pdf", 11 * MiB)],
        "31 MB in all" => [Pdf("a.pdf", 8 * MiB), Pdf("b.pdf", 8 * MiB), Pdf("c.pdf", 8 * MiB), Pdf("d.pdf", 7 * MiB)],
        "an .exe" => [new { name = "tool.exe", contentType = "application/pdf", content = Convert.ToBase64String([1, 2, 3]) }],
        "content that is not base64" => [new { name = "letter.pdf", contentType = "application/pdf", content = "not*base64!" }],
        "a name with a colon" => [new { name = "RE: Acme.eml", contentType = "message/rfc822", content = Convert.ToBase64String([1, 2, 3]) }],
        "two files with one name" => [Pdf("letter.pdf"), Pdf("Letter.PDF")],
        _ => throw new ArgumentOutOfRangeException(nameof(files)),
    };

    [Fact]
    public async Task UpdateRecord_WithValidFiles_StagesThemAndQueuesOneUpdateProposalPrefill_CarryingOnlyDraftTenantAndOid()
    {
        await using var host = await RecordUpdateHost.StartWithRecordsAsync();

        var result = JsonOf(await host.RunUpdateAsync(Update([Change("Title", "Acme v. Initech")], files: [Pdf("letter.pdf"), Pdf("notes.pdf", 128)])));

        IsError(result).Should().BeFalse(result.GetRawText());
        var draftId = Structured(result).GetProperty("draftId").GetString()!;
        var stored = await host.ReadDraftAsync(draftId);
        stored!.Files.Should().HaveCount(2);
        stored.Proposal.Should().NotBeNull("the proposal is stored before the pre-fill is queued (task 023 note b)");
        stored.PreFill!.Stage.Should().Be(RecordPreFillStage.Queued);

        var job = host.World.Submitted.Should().ContainSingle().Subject;
        job.JobType.Should().Be(RecordPrefillJobHandler.JobTypeName);
        var payload = job.Payload!.RootElement;
        payload.EnumerateObject().Select(p => p.Name).Should().BeEquivalentTo("draftId", "tenantId", "callerOid", "kind", "enqueuedAt");
        payload.GetProperty("kind").GetString().Should().Be(RecordPrefillJobHandler.KindText(RecordDraftKind.Update));
        payload.GetProperty("draftId").GetString().Should().Be(Guid.Parse(draftId).ToString("N"));
        payload.GetProperty("callerOid").GetString().Should().Be(RecordUpdateHost.CallerOid.ToString("D"));
        Text(result).Should().Contain("2 files are attached");
    }

    [Fact]
    public async Task UpdateRecord_WhenThePrefillCannotBeQueued_StillStagesTheTypedChanges_AndSaysReadingTheFilesDidNotStart()
    {
        await using var host = await RecordUpdateHost.StartWithRecordsAsync();
        host.World.JobFault = new InvalidOperationException("service bus down");

        var result = JsonOf(await host.RunUpdateAsync(Update([Change("Title", "Acme v. Initech")], files: [Pdf("letter.pdf")])));

        IsError(result).Should().BeFalse(result.GetRawText());
        Text(result).Should().Contain("could not start");
        (await host.ReadDraftAsync(Structured(result).GetProperty("draftId").GetString()!))!.Proposal!.Changes.Should().ContainSingle();
    }

    [Fact]
    public async Task GetRecordDraft_FileProposals_AreGivenTheirCurrentValue_EqualOnesAreDropped_AndATypedChangeWinsForTheSameField()
    {
        await using var host = await RecordUpdateHost.StartWithRecordsAsync();
        var draftId = Structured(JsonOf(await host.RunUpdateAsync(Update([Change("Title", "Acme v. Initech")], files: [Pdf("letter.pdf")]))))
            .GetProperty("draftId").GetString()!;
        var owner = RecordDraftOwner.TryCreate(McpTestHost.TenantId, RecordUpdateHost.CallerOid.ToString("D"))!;
        // As the pre-fill job writes them (task 023): keyed by field key, CurrentValue null, display names for lookups.
        await host.Drafts.UpdateAsync(owner, Guid.Parse(draftId).ToString("N"), d => d with
        {
            Proposal = d.Proposal! with
            {
                FileProposals =
                [
                    new RecordDraftChange("title", null, "Title From The File", RecordChangeSource.File),
                    new RecordDraftChange("description", null, "A DISPUTE over the master services agreement ", RecordChangeSource.File),
                    new RecordDraftChange("practiceArea", null, "Employment", RecordChangeSource.File),
                ],
            },
        });

        var proposal = ProposalOf(await host.GetDraftAsync(draftId));

        Row(proposal.GetProperty("changes"), "title").GetProperty("newValue").GetString().Should().Be("Acme v. Initech", "the typed change wins");
        var fromFiles = proposal.GetProperty("fileProposals");
        fromFiles.EnumerateArray().Select(r => r.GetProperty("field").GetString()).Should().Equal(["practiceArea"],
            "title is typed and the description equals the current value (case and spacing ignored)");
        var practice = Row(fromFiles, "practiceArea");
        practice.GetProperty("currentValue").GetString().Should().Be("Commercial", "filled from the values read at staging");
        practice.GetProperty("newValue").GetString().Should().Be("Employment");
        practice.GetProperty("source").GetString().Should().Be("file");
        practice.GetProperty("candidates").EnumerateArray().Select(c => c.GetProperty("id").GetString())
            .Should().Equal([RecordUpdateHost.EmploymentId.ToString("D")], "a lookup proposed from a file carries candidates as a typed one does");
        practice.GetProperty("selectedId").GetString().Should().Be(RecordUpdateHost.EmploymentId.ToString("D"));
    }

    // ---- lookups the pre-fill proposed from a file: resolved as the caller, as a typed lookup (decision 2026-12-13) ----------------

    private static async Task<(RecordUpdateHost Host, string DraftId)> HostWithAFileDraftAsync()
    {
        var host = await RecordUpdateHost.StartWithRecordsAsync();
        host.World.User.Lookups.Tables["sprk_mattertype_refs"] =
        [
            RecordUpdateHost.Reference("sprk_mattertype_refid", "sprk_mattertypename", Guid.Parse("55555555-0000-4000-8000-000000000001"), "Arbitration"),
            RecordUpdateHost.Reference("sprk_mattertype_refid", "sprk_mattertypename", Guid.Parse("55555555-0000-4000-8000-000000000002"), "Mediation Arbitration"),
            RecordUpdateHost.Reference("sprk_mattertype_refid", "sprk_mattertypename", Guid.Parse("55555555-0000-4000-8000-000000000003"), "Employment Law"),
            RecordUpdateHost.Reference("sprk_mattertype_refid", "sprk_mattertypename", Guid.Parse("55555555-0000-4000-8000-000000000004"), "Commercial Law"),
        ];
        var draftId = Structured(await host.UpdateAsync(Update([Change("Title", "Acme v. Initech")], files: [Pdf("letter.pdf")])))
            .GetProperty("draftId").GetString()!;
        return (host, draftId);
    }

    [Fact]
    public async Task GetRecordDraft_AFileProposedTypeWithExactlyOneMatch_IsTheSelectedSingleCandidate()
    {
        var (host, draftId) = await HostWithAFileDraftAsync();
        await using var cleanup = host;
        await host.SeedFileProposalsAsync(draftId, new RecordDraftChange("type", null, "arbitration", RecordChangeSource.File));

        var row = Row(ProposalOf(await host.GetDraftAsync(draftId)).GetProperty("fileProposals"), "type");

        row.GetProperty("source").GetString().Should().Be("file");
        row.GetProperty("column").GetString().Should().Be("sprk_mattertype");
        row.GetProperty("targetEntity").GetString().Should().Be("sprk_mattertype_ref");
        row.GetProperty("currentValue").GetString().Should().Be("Litigation");
        row.GetProperty("selectedId").GetString().Should().Be("55555555-0000-4000-8000-000000000001", "'Mediation Arbitration' also contains the text, but only one name equals it");
        row.GetProperty("newValue").GetString().Should().Be("Arbitration", "the matched row's label, as a typed lookup");
        row.GetProperty("candidates").EnumerateArray().Select(c => c.GetProperty("label").GetString()).Should().Equal("Arbitration");
    }

    [Fact]
    public async Task GetRecordDraft_AFileProposedTypeWithSeveralMatches_ListsThemWithNothingSelected()
    {
        var (host, draftId) = await HostWithAFileDraftAsync();
        await using var cleanup = host;
        await host.SeedFileProposalsAsync(draftId, new RecordDraftChange("type", null, "Law", RecordChangeSource.File));

        var row = Row(ProposalOf(await host.GetDraftAsync(draftId)).GetProperty("fileProposals"), "type");

        row.GetProperty("candidates").EnumerateArray().Select(c => c.GetProperty("label").GetString())
            .Should().BeEquivalentTo("Employment Law", "Commercial Law");
        row.TryGetProperty("selectedId", out var selected).Should().BeFalse(selected.ToString());
        row.TryGetProperty("newValue", out var value).Should().BeFalse(value.ToString(), "nothing is chosen until the user picks");
    }

    [Fact]
    public async Task GetRecordDraft_AFileProposedTypeWithNoMatch_HasAnEmptyCandidateList_NotMissingOne()
    {
        var (host, draftId) = await HostWithAFileDraftAsync();
        await using var cleanup = host;
        await host.SeedFileProposalsAsync(draftId, new RecordDraftChange("type", null, "Zoning", RecordChangeSource.File));

        var row = Row(ProposalOf(await host.GetDraftAsync(draftId)).GetProperty("fileProposals"), "type");

        row.GetProperty("candidates").GetArrayLength().Should().Be(0, "an empty list tells the card a pick is needed and nothing is offered; a missing one would read as a plain field");
        row.TryGetProperty("selectedId", out _).Should().BeFalse();
    }

    [Theory]
    [InlineData(503, "service_error")]
    [InlineData(403, "forbidden")]
    public async Task GetRecordDraft_WhenAFileLookupSearchFails_DropsOnlyThatRow_AndKeepsTheTypedChangesAndOtherFileRows(int status, string code)
    {
        var (host, draftId) = await HostWithAFileDraftAsync();
        await using var cleanup = host;
        await host.SeedFileProposalsAsync(
            draftId,
            new RecordDraftChange("type", null, "Arbitration", RecordChangeSource.File),
            new RecordDraftChange("description", null, "Per the attached letter", RecordChangeSource.File));
        host.World.User.Lookups.Override = () => DataverseUserResponse.Fail(status, code, "down");
        var before = host.Logs.Entries.Count;

        var view = await host.GetDraftAsync(draftId);

        IsError(view).Should().BeFalse(view.GetRawText());
        var proposal = ProposalOf(view);
        proposal.GetProperty("changes").EnumerateArray().Select(r => r.GetProperty("field").GetString()).Should().Equal("title");
        var files = proposal.GetProperty("fileProposals");
        files.EnumerateArray().Select(r => r.GetProperty("field").GetString()).Should().Equal("description");
        Row(files, "description").GetProperty("newValue").GetString().Should().Be("Per the attached letter");
        view.GetRawText().Should().NotContain("Arbitration", "the dropped row can never be shown, so never saved");
        var drops = host.Logs.Entries.Skip(before).Select(e => e.Message).Where(m => m.Contains("left out of the proposal view", StringComparison.Ordinal)).ToList();
        drops.Should().ContainSingle().Which.Should().Contain(RecordToolSupport.UnavailableReasonCode).And.Contain("type").And.NotContain("Arbitration");
    }

    [Fact]
    public async Task GetRecordDraft_AFileLookupEqualToTheCurrentValue_IsDropped_WithoutSearching()
    {
        var (host, draftId) = await HostWithAFileDraftAsync();
        await using var cleanup = host;
        await host.SeedFileProposalsAsync(
            draftId,
            new RecordDraftChange("practiceArea", null, "commercial ", RecordChangeSource.File),
            new RecordDraftChange("type", null, "Zoning", RecordChangeSource.File));
        host.World.User.Lookups.Requests.Clear();

        var rows = ProposalOf(await host.GetDraftAsync(draftId)).GetProperty("fileProposals");

        rows.EnumerateArray().Select(r => r.GetProperty("field").GetString()).Should().Equal("type");
        host.World.User.Lookups.Requests.Should().ContainSingle("only the type was searched; the practice area is already the record's");
    }

    // ---- FR-10 d: the retry key ----------------------------------------------------------------------------------------

    [Fact]
    public async Task UpdateRecord_RetriedWithTheSameKeyAndInputs_ReturnsTheSameDraft_AndStagesAndQueuesNothingNew()
    {
        await using var host = await RecordUpdateHost.StartWithRecordsAsync();
        var call = Update([Change("Title", "Acme v. Initech")], files: [Pdf("letter.pdf")]);

        var first = await host.UpdateAsync(call);
        var second = await host.UpdateAsync(call);

        IsError(second).Should().BeFalse(second.GetRawText());
        Structured(second).GetProperty("draftId").GetString().Should().Be(Structured(first).GetProperty("draftId").GetString());
        Text(second).Should().Contain("already staged with this idempotencyKey");
        host.World.DraftsStored.Should().Be(1);
        host.World.Submitted.Should().ContainSingle();
    }

    [Fact]
    public async Task UpdateRecord_AReusedKeyWithOtherInputs_IsKeyReused_AndStagesNothing()
    {
        await using var host = await RecordUpdateHost.StartWithRecordsAsync();
        await host.UpdateAsync(Update([Change("Title", "Acme v. Initech")]));

        var result = await host.UpdateAsync(Update([Change("Title", "Acme v. Hooli")]));

        IsError(result).Should().BeTrue();
        Code(result).Should().Be(McpIdempotency.KeyReusedReasonCode);
        host.World.DraftsStored.Should().Be(1);
    }

    [Fact]
    public async Task UpdateRecord_RetriedAfterTheProposalWasRemoved_SaysItIsNoLongerOpen()
    {
        await using var host = await RecordUpdateHost.StartWithRecordsAsync();
        var call = Update([Change("Title", "Acme v. Initech")]);
        var draftId = Structured(await host.UpdateAsync(call)).GetProperty("draftId").GetString()!;
        var owner = RecordDraftOwner.TryCreate(McpTestHost.TenantId, RecordUpdateHost.CallerOid.ToString("D"))!;
        await host.Drafts.DeleteAsync(owner, Guid.Parse(draftId).ToString("N"));

        var result = await host.UpdateAsync(call);

        IsError(result).Should().BeTrue();
        Code(result).Should().Be(RecordDraftStore.NotFoundReasonCode);
        Text(result).Should().Contain("new idempotencyKey");
    }

    [Fact]
    public async Task UpdateRecord_RetriedAfterTheProposalExpired_IsDraftExpired_AskingForANewKey()
    {
        await using var host = await RecordUpdateHost.StartWithRecordsAsync();
        var call = Update([Change("Title", "Acme v. Initech")]);
        await host.UpdateAsync(call);
        host.World.Time.Advance(RecordDraftStore.DraftLifetime + TimeSpan.FromMinutes(1));

        var result = JsonOf(await host.RunUpdateAsync(call));

        IsError(result).Should().BeTrue();
        Code(result).Should().Be(RecordDraftStore.NotFoundReasonCode);
        Text(result).Should().Be(CreateRecordTool.DraftExpired.Message, "the expiry is answered from the retry entry, as a create");
    }

    [Fact]
    public async Task UpdateRecord_TheTelemetryLine_CountsTheChangesStaged_NotJustOne()
    {
        await using var host = await RecordUpdateHost.StartWithRecordsAsync();
        var before = host.Logs.Entries.Count;

        await host.UpdateAsync(Update([Change("Title", "Acme v. Initech"), Change("Description", "A narrower dispute"), Change("Practice Area", "Employment")]));
        var unchanged = await host.UpdateAsync(Update([Change("Title", "Acme v. Globex")], key: "key-2"));

        IsError(unchanged).Should().BeFalse();
        var lines = host.Logs.Entries.Skip(before).Select(e => e.Message).Where(m => m.StartsWith("MCP tool " + UpdateRecordTool.ToolName, StringComparison.Ordinal)).ToList();
        lines.Should().HaveCount(2);
        lines[0].Should().Contain("outcome ok, 3 rows");
        lines[1].Should().Contain(", 0 rows", "nothing was staged");
    }

    [Fact]
    public async Task UpdateRecord_AProjectsTypeAndNumber_AreStagedThroughTheProjectFieldSet()
    {
        await using var host = await RecordUpdateHost.StartWithRecordsAsync();
        host.World.User.Lookups.Tables["sprk_projecttype_refs"] =
        [
            RecordUpdateHost.Reference("sprk_projecttype_refid", "sprk_name", Guid.Parse("66666666-0000-4000-8000-000000000001"), "Transaction"),
            RecordUpdateHost.Reference("sprk_projecttype_refid", "sprk_name", Guid.Parse("66666666-0000-4000-8000-000000000002"), "Diligence"),
        ];

        var result = await host.UpdateAsync(Update([Change("Type", "Diligence")], record: "PRJ-0007", recordType: "project"));

        IsError(result).Should().BeFalse(result.GetRawText());
        Structured(result).GetProperty("recordType").GetString().Should().Be("project");
        Structured(result).GetProperty("recordId").GetString().Should().Be(RecordUpdateHost.ProjectId.ToString("D"));
        Text(result).Should().Contain("project PRJ-0007").And.Contain("Project Type").And.NotContain("Diligence");
        var row = Row(ProposalOf(await host.GetDraftAsync(Structured(result).GetProperty("draftId").GetString()!)).GetProperty("changes"), "type");
        row.GetProperty("column").GetString().Should().Be("sprk_projecttype_ref");
        row.GetProperty("targetEntity").GetString().Should().Be("sprk_projecttype_ref");
        row.GetProperty("currentValue").GetString().Should().Be("Transaction");
        row.GetProperty("selectedId").GetString().Should().Be("66666666-0000-4000-8000-000000000002");
        host.World.User.Lookups.Requests.Should().OnlyContain(r => r.StartsWith("sprk_projecttype_refs?", StringComparison.Ordinal));
        host.World.User.Writes.Should().BeEmpty();
    }

    [Fact]
    public async Task GetRecordDraft_AnUpdateViewOver64KiB_IsTheProposalTooLargeError_WithWordsThatDoNotSayCreate()
    {
        await using var host = await RecordUpdateHost.StartWithRecordsAsync();
        var draftId = Structured(await host.UpdateAsync(Update([Change("Assigned To", "Alex Kim")]))).GetProperty("draftId").GetString()!;
        var owner = RecordDraftOwner.TryCreate(McpTestHost.TenantId, RecordUpdateHost.CallerOid.ToString("D"))!;
        // A stored proposal no tool of this build would stage: 40 candidates with 2,000-byte labels.
        await host.Drafts.UpdateAsync(owner, Guid.Parse(draftId).ToString("N"), d => d with
        {
            Proposal = d.Proposal! with
            {
                LookupChoices = [new RecordLookupChoice("assignedTo", [.. Enumerable.Range(0, 40).Select(i => new RecordLookupCandidate(Guid.NewGuid().ToString("D"), new string('c', 2000)))])],
            },
        });

        var view = await host.GetDraftAsync(draftId);

        IsError(view).Should().BeTrue();
        Code(view).Should().Be("record.proposal_too_large", "reading it again gives the same answer: it is not the store's retryable code");
        Text(view).Should().Contain("change").And.NotContain("create", "this is a proposal to change a record");
    }

    [Fact]
    public async Task UpdateRecord_ARejectedCall_IsNotRemembered_SoARetryWithTheSameKeyDecidesAgain()
    {
        await using var host = await RecordUpdateHost.StartWithRecordsAsync();
        var call = Update([Change("Title", "Acme v. Initech")], record: "2099-0001");
        IsError(await host.UpdateAsync(call)).Should().BeTrue();
        host.World.Search.RecordIndex.Returns(Hit(RecordUpdateHost.MatterId, "Acme v. Globex", "2099-0001"));

        var retried = await host.UpdateAsync(call);

        IsError(retried).Should().BeFalse(retried.GetRawText());
    }

    // ---- arguments --------------------------------------------------------------------------------------------------

    public static TheoryData<string, object> BadArguments => new()
    {
        { "an unknown argument", new { recordType = "matter", record = "2026-0142", changes = new[] { Change("Title", "x") }, idempotencyKey = "k", extra = 1 } },
        { "no idempotencyKey", new { recordType = "matter", record = "2026-0142", changes = new[] { Change("Title", "x") } } },
        { "an event", new { recordType = "event", record = "2026-0142", changes = new[] { Change("Title", "x") }, idempotencyKey = "k" } },
        { "no changes and no files", new { recordType = "matter", record = "2026-0142", changes = Array.Empty<object>(), idempotencyKey = "k" } },
        { "a change with another property", new { recordType = "matter", record = "2026-0142", changes = new object[] { new { field = "Title", value = "x", old = "y" } }, idempotencyKey = "k" } },
        { "a field twice", new { recordType = "matter", record = "2026-0142", changes = new[] { Change("Title", "x"), Change("title", "y") }, idempotencyKey = "k" } },
        { "an empty value", new { recordType = "matter", record = "2026-0142", changes = new[] { Change("Title", "  ") }, idempotencyKey = "k" } },
        { "a title over 1,000 characters", new { recordType = "matter", record = "2026-0142", changes = new[] { Change("Title", new string('x', 1001)) }, idempotencyKey = "k" } },
        { "a value over 2,000 characters", new { recordType = "matter", record = "2026-0142", changes = new[] { Change("Title", new string('x', 2001)) }, idempotencyKey = "k" } },
        { "a lookup value over 100 characters", new { recordType = "matter", record = "2026-0142", changes = new[] { Change("Assigned To", new string('x', 101)) }, idempotencyKey = "k" } },
        { "values over the card's budget", new { recordType = "matter", record = "2026-0142", changes = new[] { Change("Title", new string('<', 2000)), Change("Description", new string('<', 2000)) }, idempotencyKey = "k" } },
    };

    [Theory]
    [MemberData(nameof(BadArguments))]
    public async Task UpdateRecord_WithBadArguments_IsInvalidArgument_AndReadsAndStagesNothing(string why, object arguments)
    {
        await using var host = await RecordUpdateHost.StartWithRecordsAsync();

        var result = JsonOf(await host.RunUpdateAsync(arguments));

        IsError(result).Should().BeTrue(why);
        Code(result).Should().Be(DocumentToolSupport.InvalidArgumentReasonCode, why);
        host.World.User.Reads.Should().BeEmpty(why);
        host.World.DraftsStored.Should().Be(0, why);
    }

    // ---- NFR-02: under 64 KiB at realistic maxima ----------------------------------------------------------------------

    [Fact]
    public async Task UpdateRecord_AtRealisticMaxima_TheResultAndTheCardsReadOfTheProposalStayUnder64KiB()
    {
        await using var host = await RecordUpdateHost.StartWithRecordsAsync();
        // The longest Description the card read keeps (24,000 bytes), 30 contacts that each match (25 kept, long emails), the longest values.
        host.World.User.Records.Rows[(RecordUpdateHost.Matters, RecordUpdateHost.MatterId)] =
            MatterRow(description: string.Concat(Enumerable.Repeat("é\"<", 6000)), title: new string('t', 400));
        host.World.User.Lookups.Tables["contacts"] =
        [
            .. Enumerable.Range(1, 30).Select(i => RecordUpdateHost.Contact(
                Guid.NewGuid(), $"Alex {new string('é', 150)} {i}", $"alex.{i}.{new string('x', 200)}@contoso.com")),
        ];
        host.World.User.Lookups.Tables["sprk_practicearea_refs"] =
        [
            .. Enumerable.Range(1, 30).Select(i => RecordUpdateHost.Reference(
                "sprk_practicearea_refid", "sprk_practiceareaname", Guid.NewGuid(), $"Area {new string('é', 200)} {i}")),
        ];
        host.World.User.Lookups.Tables["sprk_mattertype_refs"] =
        [
            .. Enumerable.Range(1, 30).Select(i => RecordUpdateHost.Reference(
                "sprk_mattertype_refid", "sprk_mattertypename", Guid.NewGuid(), $"Type {new string('é', 200)} {i}")),
        ];

        var result = await host.UpdateAsync(Update(
            [
                Change("Title", new string('x', 1000)),
                Change("Practice Area", "Area"),
                Change("Assigned To", "Alex"),
            ],
            files: [Pdf("letter.pdf")]));

        IsError(result).Should().BeFalse(result.GetRawText());
        Encoding.UTF8.GetByteCount(result.GetRawText()).Should().BeLessThan(64 * 1024);
        var draftId = Structured(result).GetProperty("draftId").GetString()!;
        var owner = RecordDraftOwner.TryCreate(McpTestHost.TenantId, RecordUpdateHost.CallerOid.ToString("D"))!;
        await host.Drafts.UpdateAsync(owner, Guid.Parse(draftId).ToString("N"), d => d with
        {
            Proposal = d.Proposal! with
            {
                // As the job leaves them: the longest Description a matter column holds (4,000 characters, worst-case escaping, shown whole) and a
                // type name that matches 30 rows.
                FileProposals =
                [
                    new RecordDraftChange("description", null, string.Concat(Enumerable.Repeat("\"é<", 1333)) + "x", RecordChangeSource.File),
                    new RecordDraftChange("type", null, "Type", RecordChangeSource.File),
                ],
            },
        });

        var view = await host.GetDraftAsync(draftId);

        IsError(view).Should().BeFalse(view.GetRawText()[..Math.Min(400, view.GetRawText().Length)]);
        Encoding.UTF8.GetByteCount(view.GetRawText()).Should().BeLessThan(64 * 1024);
        var proposal = ProposalOf(view);
        Row(proposal.GetProperty("changes"), "assignedTo").GetProperty("candidates").GetArrayLength().Should().Be(25);
        proposal.GetProperty("fileProposals").GetArrayLength().Should().Be(2);
        Row(proposal.GetProperty("fileProposals"), "type").GetProperty("candidates").GetArrayLength().Should().Be(25);
        Row(proposal.GetProperty("fileProposals"), "description").GetProperty("newValue").GetString()!.Length.Should().BeGreaterThan(1000, "the 4,000-character description is in the read, whole");
        Row(proposal.GetProperty("fileProposals"), "description").GetProperty("newValue").GetString()!.Length.Should().Be(4000);
    }
}
