// KEEP path classification (ADR-038 §2 + tests/CLAUDE.md):
//   - Category: `data-mutation`
//   - Path:     `tests/integration/data-mutation/Mcp/Records/**`
//   - Justification: spaarkeai-mcp-bff-api-r3 task 043 (FR-12, FR-11 c). spaarke_save_record_changes is the one Copilot update write: it
//     writes ONLY the ticked staged changes through RecordUpdateService's versioned PATCH, saves the staged file when the user said Yes and
//     deletes the proposal. Each test pins what is written (and what is not on a 412, a refusal, a retry, a fault or a discard).
//
// WHAT RUNS: SaveRig (this folder): task 042's RecordUpdateHost stages the proposal as the caller; the save runs the REAL RecordUpdateService
// over the caller's recorded Dataverse (SaveUserClient), the REAL RecordDraftStore over an in-memory tenant cache, and task 022's StagedSaveRig
// (the REAL StagedDocumentPersistService) per file. Doubles are module boundaries only. No HttpMessageHandler mock.

using FluentAssertions;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api.Mcp;
using Sprk.Bff.Api.Api.Mcp.LegalOperations.Documents;
using Sprk.Bff.Api.Api.Mcp.LegalOperations.Records;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Records;
using Sprk.Bff.Api.Tests.Api.Mcp;
using Sprk.Bff.Api.Tests.Api.Mcp.Records;
using Xunit;
using static Sprk.Bff.Api.Tests.Api.Mcp.Records.RecordToolsTestSupport;
using static Sprk.Bff.Api.Tests.Integration.DataMutation.Mcp.Records.SaveRig;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Mcp.Records;

public sealed class SaveRecordChangesToolTests
{
    private const string MatterPath = "sprk_matters(a1b2c3d4-0000-4000-8000-000000000042)";

    private static Dictionary<string, string> Pick(string field, Guid id) => new() { [field] = id.ToString("D") };

    // ---- only what the card ticked is written (FR-12 a, b) ----------------------------------------------------------------------

    [Fact]
    public async Task Save_TitleAndPracticeAreaStaged_OnlyTitleTicked_WritesOnlyTheTitleInOneVersionedPatch_DeletesTheProposal_AndReturnsTheCard()
    {
        await using var rig = await StartAsync();
        var draftId = await rig.StageAsync([Change("Title", "Acme v. Globex (renamed)"), Change("Practice Area", "Employment")]);

        var result = JsonOf(await rig.SaveAsync(draftId, ["title"]));

        IsError(result).Should().BeFalse(result.GetRawText());
        var patch = rig.User.Patches.Should().ContainSingle().Subject;
        patch.Path.Should().Be(MatterPath);
        patch.Version.Should().Be(4711, "conditional on the version staged with the proposal (If-Match W/\"4711\")");
        patch.Body.Should().Be("{\"sprk_mattername\":\"Acme v. Globex (renamed)\"}", "only the ticked field; the practice area stays as it is");
        (await rig.ReadDraftAsync(draftId)).Should().BeNull("the proposal is deleted on save");

        var card = Structured(result);
        card.GetProperty("recordType").GetString().Should().Be("matter");
        card.GetProperty("recordId").GetString().Should().Be(RecordUpdateHost.MatterId.ToString("D"));
        card.GetProperty("fields").EnumerateArray().Should().Contain(
            f => f.GetProperty("key").GetString() == "title" && f.GetProperty("value").GetString() == "Acme v. Globex (renamed)",
            "the card shows the record as read again after the save");
        card.GetProperty("warnings").GetArrayLength().Should().Be(0);
        Text(result).Should().Contain("2026-0142").And.Contain("Title").And.NotContain("Acme", "the model text names fields, never values");
    }

    [Fact]
    public async Task Save_ATickedLookup_WritesTheVerifiedPickAsABind()
    {
        await using var rig = await StartAsync();
        var draftId = await rig.StageAsync([Change("Practice Area", "Employment")]);

        var result = JsonOf(await rig.SaveAsync(draftId, ["practiceArea"], picks: Pick("practiceArea", RecordUpdateHost.EmploymentId)));

        IsError(result).Should().BeFalse(result.GetRawText());
        rig.User.PickReads.Should().ContainSingle().Which.Should().Be(
            $"sprk_practicearea_refs({RecordUpdateHost.EmploymentId:D})?$select=sprk_practicearea_refid,statecode",
            "the pick is read again as the caller, in the field's one target table");
        rig.User.Patches.Should().ContainSingle().Which.Body.Should().Be(
            $"{{\"sprk_PracticeArea@odata.bind\":\"/sprk_practicearea_refs({RecordUpdateHost.EmploymentId:D})\"}}");
    }

    [Fact]
    public async Task Save_AFileProposedLookup_TheCallersReadablePickIsWritten_AnUnreadableOneIsRefusedWithNothingWritten()
    {
        await using var rig = await StartAsync();
        var draftId = await rig.StageAsync([Change("Title", "Acme v. Globex (renamed)")], [RecordCreateHost.Pdf("letter.pdf")]);
        await rig.Host.SeedFileProposalsAsync(draftId, new RecordDraftChange("assignedTo", null, "Jordan Lee", RecordChangeSource.File));

        var unreadable = JsonOf(await rig.SaveAsync(draftId, ["assignedTo"], "press-1", Pick("assignedTo", Guid.NewGuid()), saveFile: false));
        var saved = JsonOf(await rig.SaveAsync(draftId, ["assignedTo"], "press-2", Pick("assignedTo", RecordUpdateHost.JordanId), saveFile: false));

        Code(unreadable).Should().Be(SaveRecordChangesTool.LookupPickInvalidReasonCode);
        IsError(saved).Should().BeFalse(saved.GetRawText());
        rig.User.Patches.Should().ContainSingle("the unverified pick wrote nothing").Which.Body.Should().Be(
            $"{{\"sprk_AssignedToInternal@odata.bind\":\"/contacts({RecordUpdateHost.JordanId:D})\"}}",
            "only the ticked file row: the typed title was not ticked");
    }

    // 1,500 CJK characters: 4,500 UTF-8 bytes but 9,000 as the escaped JSON the card reads (over the old 8,000-byte display clip).
    private static string Cjk(int chars) => string.Concat(Enumerable.Repeat("\u8BF4\u660E\u6587\u5B57", chars / 4)) + new string('\u6587', chars % 4);

    private static string ColumnOf(string patchBody, string column) =>
        System.Text.Json.Nodes.JsonNode.Parse(patchBody)![column]!.GetValue<string>();

    [Fact]
    public async Task Save_AFileProposedCjkDescriptionOf1500Characters_IsShownWholeOnTheCard_AndSavedWhole()
    {
        await using var rig = await StartAsync();
        var draftId = await rig.StageAsync([Change("Title", "Acme v. Globex (renamed)")], [RecordCreateHost.Pdf("letter.pdf")]);
        var description = Cjk(1_500);
        await rig.Host.SeedFileProposalsAsync(draftId, new RecordDraftChange("description", null, description, RecordChangeSource.File));

        var view = await rig.Host.GetDraftAsync(draftId);
        var shown = Structured(view).GetProperty("proposal").GetProperty("fileProposals").EnumerateArray()
            .Single(r => r.GetProperty("field").GetString() == "description").GetProperty("newValue").GetString();
        var result = JsonOf(await rig.SaveAsync(draftId, ["description"], saveFile: false));

        shown.Should().Be(description, "a file value is shown whole on the card or not offered, never clipped");
        IsError(result).Should().BeFalse(result.GetRawText());
        ColumnOf(rig.User.Patches.Should().ContainSingle().Subject.Body, "sprk_matterdescription").Should().Be(description, "what the card showed is what is saved");
    }

    [Theory]
    [InlineData(4_000, true)]
    [InlineData(4_001, false)]
    public async Task Save_AFileProposedDescriptionAtOrOverItsColumn_IsOfferedWholeOrNotAtAll_AndNeverSavedClipped(int length, bool offered)
    {
        await using var rig = await StartAsync();
        var draftId = await rig.StageAsync([Change("Title", "Acme v. Globex (renamed)")], [RecordCreateHost.Pdf("letter.pdf")]);
        var description = Cjk(length);
        await rig.Host.SeedFileProposalsAsync(draftId, new RecordDraftChange("description", null, description, RecordChangeSource.File));

        var rows = Structured(await rig.Host.GetDraftAsync(draftId)).GetProperty("proposal").GetProperty("fileProposals").EnumerateArray().ToList();
        var result = JsonOf(await rig.SaveAsync(draftId, ["description"], saveFile: false));

        rows.Any(r => r.GetProperty("field").GetString() == "description").Should().Be(offered);
        if (offered)
        {
            IsError(result).Should().BeFalse(result.GetRawText());
            ColumnOf(rig.User.Patches.Should().ContainSingle().Subject.Body, "sprk_matterdescription").Should().Be(description);
        }
        else
        {
            Code(result).Should().Be(RecordFieldSets.FieldNotEditableReasonCode, "a value the card was never shown cannot be saved");
            rig.User.Patches.Should().BeEmpty();
        }
    }

    [Fact]
    public async Task Save_ATypedTitleAndAFileDescriptionWithinTheirColumns_SaveTogetherInOnePatch()
    {
        await using var rig = await StartAsync();
        var draftId = await rig.StageAsync([Change("Title", "Acme v. Globex (renamed)")], [RecordCreateHost.Pdf("letter.pdf")]);
        var description = Cjk(4_000);
        await rig.Host.SeedFileProposalsAsync(draftId, new RecordDraftChange("description", null, description, RecordChangeSource.File));

        var result = JsonOf(await rig.SaveAsync(draftId, ["title", "description"], saveFile: false));

        IsError(result).Should().BeFalse(result.GetRawText());
        var body = rig.User.Patches.Should().ContainSingle().Subject.Body;
        ColumnOf(body, "sprk_mattername").Should().Be("Acme v. Globex (renamed)");
        ColumnOf(body, "sprk_matterdescription").Should().Be(description);
    }

    [Fact]
    public async Task Save_WhenTheViewWouldExceed64KiB_TheLargestFilePlainRowIsAbsent_NotClipped_AndCannotBeSaved()
    {
        await using var rig = await StartAsync();
        var draftId = await rig.StageAsync([Change("Assigned To", "Alex Kim")], [RecordCreateHost.Pdf("letter.pdf")]);
        // 25 candidates with long labels (about 45 KiB) leave no room for a 24 KB description, but room for a title.
        await rig.Drafts.UpdateAsync(rig.Owner, draftId.Replace("-", string.Empty), d => d with
        {
            Proposal = d.Proposal! with
            {
                LookupChoices = [new RecordLookupChoice("assignedTo", [.. Enumerable.Range(0, 25).Select(i => new RecordLookupCandidate(Guid.NewGuid().ToString("D"), new string('c', 1_800)))])],
                FileProposals =
                [
                    new RecordDraftChange("description", null, Cjk(4_000), RecordChangeSource.File),
                    new RecordDraftChange("title", null, "Acme v. Globex (from the file)", RecordChangeSource.File),
                ],
            },
        });

        var view = Structured(await rig.Host.GetDraftAsync(draftId)).GetProperty("proposal").GetProperty("fileProposals").EnumerateArray()
            .Select(r => r.GetProperty("field").GetString()).ToList();
        var description = JsonOf(await rig.SaveAsync(draftId, ["description"], "press-1", saveFile: false));
        var writtenByTheRefusedPress = rig.User.Patches.Count;
        var title = JsonOf(await rig.SaveAsync(draftId, ["title"], "press-2", saveFile: false));

        view.Should().Equal(["title"], "the largest plain file row was dropped to fit; nothing was clipped");
        // The row WAS proposed (the card could have shown it with fewer candidates): its absence is "could not check", not "never proposed".
        Code(description).Should().Be("record.unavailable");
        Text(description).Should().Contain("could not check one of the ticked changes").And.Contain("nothing was saved");
        writtenByTheRefusedPress.Should().Be(0, "the refused press wrote nothing");
        IsError(title).Should().BeFalse(title.GetRawText());
        ColumnOf(rig.User.Patches.Should().ContainSingle().Subject.Body, "sprk_mattername").Should().Be("Acme v. Globex (from the file)");
    }

    [Fact]
    public async Task Save_AFileProposedLookupWhoseSearchFailsAtSave_IsUnavailable_NothingWritten_TheKeyIsFreed_AndASecondPressAfterRecoverySaves()
    {
        await using var rig = await StartAsync();
        var draftId = await rig.StageAsync([Change("Title", "Acme v. Globex (renamed)")], [RecordCreateHost.Pdf("letter.pdf")]);
        await rig.Host.SeedFileProposalsAsync(draftId, new RecordDraftChange("assignedTo", null, "Alex Kim", RecordChangeSource.File));
        var lookups = rig.Host.World.User.Lookups;

        // The card showed the row (the search answered then); at Save the search fails, so the row cannot be checked again.
        lookups.Override = () => DataverseUserResponse.Fail(500, "server_error", "the lookup table is down");
        var failed = JsonOf(await rig.SaveAsync(draftId, ["assignedTo"], "press-1", Pick("assignedTo", RecordUpdateHost.AlexTwoId), saveFile: false));
        lookups.Override = null;
        var again = JsonOf(await rig.SaveAsync(draftId, ["assignedTo"], "press-1", Pick("assignedTo", RecordUpdateHost.AlexTwoId), saveFile: false));

        Code(failed).Should().Be("record.unavailable");
        Text(failed).Should().Contain("could not check one of the ticked changes").And.Contain("Try again shortly");
        IsError(again).Should().BeFalse("the key was freed and the proposal kept: the same press saves once the search answers. " + again.GetRawText());
        rig.User.Patches.Should().ContainSingle().Which.Body.Should().Contain(RecordUpdateHost.AlexTwoId.ToString("D"));
    }

    [Fact]
    public async Task Save_WhileAFileLookupSearchFails_ANeverProposedKeyIsStillFieldNotEditable()
    {
        await using var rig = await StartAsync();
        var draftId = await rig.StageAsync([Change("Title", "Acme v. Globex (renamed)")], [RecordCreateHost.Pdf("letter.pdf")]);
        await rig.Host.SeedFileProposalsAsync(draftId, new RecordDraftChange("assignedTo", null, "Alex Kim", RecordChangeSource.File));
        rig.Host.World.User.Lookups.Override = () => DataverseUserResponse.Fail(500, "server_error", "the lookup table is down");

        var result = JsonOf(await rig.SaveAsync(draftId, ["title", "practiceArea"], saveFile: false));

        Code(result).Should().Be(RecordFieldSets.FieldNotEditableReasonCode, "practiceArea was never proposed: only assignedTo could not be checked");
        rig.User.Patches.Should().BeEmpty();
    }

    [Fact]
    public async Task Save_AProposalTooLargeToShow_IsProposalTooLarge_NotTheStoreCode_AndNothingIsWritten()
    {
        await using var rig = await StartAsync();
        var draftId = await rig.StageAsync([Change("Assigned To", "Alex Kim")]);
        await rig.Drafts.UpdateAsync(rig.Owner, draftId.Replace("-", string.Empty), d => d with
        {
            Proposal = d.Proposal! with
            {
                LookupChoices = [new RecordLookupChoice("assignedTo", [.. Enumerable.Range(0, 40).Select(i => new RecordLookupCandidate(Guid.NewGuid().ToString("D"), new string('c', 2000)))])],
            },
        });

        var result = JsonOf(await rig.SaveAsync(draftId, ["assignedTo"], picks: Pick("assignedTo", RecordUpdateHost.AlexTwoId), saveFile: false));

        Code(result).Should().Be("record.proposal_too_large");
        Text(result).Should().Contain("too large to show on the record card");
        rig.User.Patches.Should().BeEmpty();
    }

    // ---- 412: record.changed, proposal kept (FR-12 a) ---------------------------------------------------------------------------

    [Fact]
    public async Task Save_TheRowChangedSinceStaging_IsRecordChanged_NoFileIsSaved_AndTheProposalIsKeptForCancel()
    {
        await using var rig = await StartAsync();
        var draftId = await rig.StageAsync([Change("Title", "Acme v. Globex (renamed)")], [RecordCreateHost.Pdf("letter.pdf")]);
        rig.User.PatchResponse = DataverseUserResponse.Fail(
            412, DataverseUserClientErrorCodes.BadRequest, "The version of the existing record doesn't match the RowVersion property provided.");

        var result = JsonOf(await rig.SaveAsync(draftId, ["title"], saveFile: true));

        IsError(result).Should().BeTrue();
        Code(result).Should().Be(RecordUpdateService.RecordChangedReasonCode);
        Structured(result).GetProperty("message").GetString().Should().Be("The record changed; ask again.");
        rig.User.Patches.Should().ContainSingle("one conditional PATCH: no retry, no unconditional PATCH");
        rig.SaveRequests.Should().BeEmpty("no file is saved when nothing was written");
        (await rig.ReadDraftAsync(draftId)).Should().NotBeNull("the proposal is kept");

        var discard = JsonOf(await rig.DiscardAsync(draftId));
        IsError(discard).Should().BeFalse("Cancel discards the kept proposal: a refusal leaves nothing under the key");
        (await rig.ReadDraftAsync(draftId)).Should().BeNull();
    }

    [Fact]
    public async Task Save_TheCallerLostUpdateRights_IsRefusedByRecordUpdateService_AndTheProposalIsKept()
    {
        await using var rig = await StartAsync();
        var draftId = await rig.StageAsync([Change("Title", "Acme v. Globex (renamed)")]);
        rig.User.PatchResponse = DataverseUserResponse.Fail(403, DataverseUserClientErrorCodes.AccessDenied, "prvWritesprk_matter missing");

        var result = JsonOf(await rig.SaveAsync(draftId, ["title"]));

        IsError(result).Should().BeTrue();
        Code(result).Should().Be(DataverseUserClientErrorCodes.AccessDenied);
        Structured(result).GetProperty("message").GetString().Should().Be("You do not have permission to change this matter, so nothing was saved.");
        (await rig.ReadDraftAsync(draftId)).Should().NotBeNull();
    }

    // ---- the file (FR-12, FR-11 Q6) ---------------------------------------------------------------------------------------------

    [Fact]
    public async Task Save_WithAFileAndYes_SavesItToTheRecordAsASprkDocument_QueuesIndexing_AndDeletesTheStagedFile()
    {
        await using var rig = await StartAsync();
        var draftId = await rig.StageAsync([Change("Title", "Acme v. Globex (renamed)")], [RecordCreateHost.Pdf("letter.pdf", 64)]);
        var fileId = (await rig.ReadDraftAsync(draftId))!.Files.Single().FileId;

        var result = JsonOf(await rig.SaveAsync(draftId, ["title"], saveFile: true));

        IsError(result).Should().BeFalse(result.GetRawText());
        rig.SaveRequests.Should().ContainSingle().Which.Should().Match<Sprk.Bff.Api.Services.Documents.StagedDocumentSaveRequest>(r =>
            r.RecordTable == "sprk_matter" && r.RecordId == RecordUpdateHost.MatterId && r.TenantId == McpTestHost.TenantId
            && r.CallerObjectId == RecordUpdateHost.CallerOid.ToString("D") && r.Content.Length == 64);
        var save = rig.Saves.Should().ContainSingle().Subject;
        save.Uploads.Should().ContainSingle();
        save.AppOnlyCreates.Should().ContainSingle(c => c.Table == "sprk_document")
            .Which.Fields.Keys.Should().Contain(k => k.StartsWith("sprk_Matter@odata.bind", StringComparison.Ordinal));
        save.IndexRequests.Should().ContainSingle("indexing is queued as for a wizard upload");
        Text(result).Should().Contain("1 file was saved");
        (await rig.Drafts.GetFileAsync(rig.Owner, draftId.Replace("-", string.Empty), fileId)).Outcome.Should().Be(RecordDraftOutcome.NotFound);
    }

    [Fact]
    public async Task Save_WithAFileAndNo_WritesTheFields_AndSavesNoFile()
    {
        await using var rig = await StartAsync();
        var draftId = await rig.StageAsync([Change("Title", "Acme v. Globex (renamed)")], [RecordCreateHost.Pdf("letter.pdf")]);

        var result = JsonOf(await rig.SaveAsync(draftId, ["title"], saveFile: false));

        IsError(result).Should().BeFalse(result.GetRawText());
        rig.User.Patches.Should().ContainSingle();
        rig.SaveRequests.Should().BeEmpty();
        (await rig.ReadDraftAsync(draftId)).Should().BeNull("the proposal and its staged file are deleted");
    }

    [Fact]
    public async Task Save_WithAFileAndNoAnswer_IsFileQuestionUnanswered_AndNothingIsWritten()
    {
        await using var rig = await StartAsync();
        var draftId = await rig.StageAsync([Change("Title", "Acme v. Globex (renamed)")], [RecordCreateHost.Pdf("letter.pdf")]);

        var result = JsonOf(await rig.SaveAsync(draftId, ["title"]));
        var corrected = JsonOf(await rig.SaveAsync(draftId, ["title"], "press-2", saveFile: false));

        Code(result).Should().Be(SaveRecordChangesTool.FileQuestionUnansweredReasonCode);
        IsError(corrected).Should().BeFalse("a refusal leaves nothing under the key, so the corrected press saves");
        rig.User.Patches.Should().ContainSingle("only the corrected press wrote");
    }

    [Fact]
    public async Task Save_FileOnly_SavesTheFileWithNoPatch()
    {
        await using var rig = await StartAsync();
        var draftId = await rig.StageAsync([Change("Title", "Acme v. Globex (renamed)")], [RecordCreateHost.Pdf("letter.pdf")]);

        var result = JsonOf(await rig.SaveAsync(draftId, [], saveFile: true));

        IsError(result).Should().BeFalse(result.GetRawText());
        rig.User.Patches.Should().BeEmpty("no field was ticked");
        rig.Saves.Should().ContainSingle();
        (await rig.ReadDraftAsync(draftId)).Should().BeNull();
    }

    [Fact]
    public async Task Save_TheFileSaveFailsAfterThePatch_IsSuccessWithAWarning_AndTheChangesStand()
    {
        await using var rig = await StartAsync();
        var draftId = await rig.StageAsync([Change("Title", "Acme v. Globex (renamed)")], [RecordCreateHost.Pdf("letter.pdf")]);
        rig.FailSaveOf.Add(1);

        var result = JsonOf(await rig.SaveAsync(draftId, ["title"], saveFile: true));

        IsError(result).Should().BeFalse(result.GetRawText());
        rig.User.Patches.Should().ContainSingle();
        Structured(result).GetProperty("warnings").EnumerateArray().Select(w => w.GetString()).Should().ContainSingle()
            .Which.Should().Be("File 1 of 1 was not saved. Add it from the matter record.", "one line per file not saved, by position: no file name, no code");
        (await rig.ReadDraftAsync(draftId)).Should().BeNull();
    }

    [Fact]
    public async Task Save_TheDeadlinePassesDuringThePatch_TheChangesStand_AndTheFileIsAWarning()
    {
        await using var rig = await StartAsync();
        var draftId = await rig.StageAsync([Change("Title", "Acme v. Globex (renamed)")], [RecordCreateHost.Pdf("letter.pdf")]);
        rig.User.AfterPatch = () => rig.Clock.Advance(SaveRecordChangesTool.SaveDeadline + TimeSpan.FromSeconds(1));

        var result = JsonOf(await rig.SaveAsync(draftId, ["title"], saveFile: true));

        IsError(result).Should().BeFalse(result.GetRawText());
        rig.SaveRequests.Should().BeEmpty("no file save starts after the deadline");
        Structured(result).GetProperty("warnings").EnumerateArray().Select(w => w.GetString()).Should().ContainSingle()
            .Which.Should().Be("File 1 of 1 was not saved because saving the changes took too long. Add it from the matter record.");
    }

    [Fact]
    public async Task Save_AFileSavedButNotQueuedForIndexing_IsANotice_NotAWarning_AndHasNoCode()
    {
        await using var rig = await StartAsync();
        var draftId = await rig.StageAsync([Change("Title", "Acme v. Globex (renamed)")], [RecordCreateHost.Pdf("letter.pdf")]);
        rig.NotQueuedOf.Add(1);

        var result = JsonOf(await rig.SaveAsync(draftId, ["title"], saveFile: true));

        IsError(result).Should().BeFalse(result.GetRawText());
        Structured(result).GetProperty("warnings").GetArrayLength().Should().Be(0, "warnings are one line per file NOT saved");
        var notice = Structured(result).GetProperty("notices").EnumerateArray().Select(n => n.GetString()).Should().ContainSingle().Subject;
        notice.Should().StartWith("File 1 of 1 was saved").And.NotContain("document.").And.NotContain("(");
    }

    [Fact]
    public async Task Save_WithNoNotice_OmitsTheNoticesProperty()
    {
        await using var rig = await StartAsync();
        var draftId = await rig.StageAsync([Change("Title", "Acme v. Globex (renamed)")]);

        var result = JsonOf(await rig.SaveAsync(draftId, ["title"]));

        Structured(result).TryGetProperty("notices", out _).Should().BeFalse();
    }

    [Fact]
    public async Task Save_FileOnly_WhenNoFileIsSaved_IsFileNotSaved_FreesTheKey_AndKeepsTheProposalAndItsFiles()
    {
        await using var rig = await StartAsync();
        var draftId = await rig.StageAsync([Change("Title", "Acme v. Globex (renamed)")], [RecordCreateHost.Pdf("letter.pdf")]);
        rig.FailSaveOf.Add(1);

        var failed = JsonOf(await rig.SaveAsync(draftId, [], "press-1", saveFile: true));
        var retried = JsonOf(await rig.SaveAsync(draftId, [], "press-2", saveFile: true));

        IsError(failed).Should().BeTrue(failed.GetRawText());
        Code(failed).Should().Be(SaveRecordChangesTool.FileNotSavedReasonCode);
        Structured(failed).GetProperty("message").GetString().Should().Be("File 1 of 1 was not saved. Add it from the matter record.");
        rig.User.Patches.Should().BeEmpty();
        IsError(retried).Should().BeFalse("the key was freed, so the second press ran and saved the file: " + retried.GetRawText());
        rig.SaveRequests.Should().HaveCount(2);
        (await rig.ReadDraftAsync(draftId)).Should().BeNull();
    }

    [Fact]
    public async Task Save_FileOnly_WhenNoFileIsSaved_KeepsTheProposalAndItsStagedFile()
    {
        await using var rig = await StartAsync();
        var draftId = await rig.StageAsync([Change("Title", "Acme v. Globex (renamed)")], [RecordCreateHost.Pdf("letter.pdf")]);
        var fileId = (await rig.ReadDraftAsync(draftId))!.Files.Single().FileId;
        rig.FailSaveOf.Add(1);

        var failed = JsonOf(await rig.SaveAsync(draftId, [], saveFile: true));

        IsError(failed).Should().BeTrue();
        (await rig.ReadDraftAsync(draftId)).Should().NotBeNull("the proposal is kept for Save again or Cancel");
        (await rig.Drafts.GetFileAsync(rig.Owner, draftId.Replace("-", string.Empty), fileId)).IsOk.Should().BeTrue("the staged file is kept");
    }

    [Fact]
    public async Task Save_WhenTheCardCannotBeReadAfterTheSave_OmitsFields_ButKeepsTheRecordTypeAndId()
    {
        await using var rig = await StartAsync();
        var draftId = await rig.StageAsync([Change("Title", "Acme v. Globex (renamed)")]);
        rig.User.AfterPatch = () => rig.Host.World.User.Records.Rows.Clear();

        var result = JsonOf(await rig.SaveAsync(draftId, ["title"]));

        IsError(result).Should().BeFalse(result.GetRawText());
        rig.User.Patches.Should().ContainSingle("the write stands");
        var card = Structured(result);
        card.GetProperty("recordType").GetString().Should().Be("matter");
        card.GetProperty("recordId").GetString().Should().Be(RecordUpdateHost.MatterId.ToString("D"));
        card.TryGetProperty("fields", out _).Should().BeFalse("fields is omitted, not an empty array");
    }

    [Fact]
    public async Task Save_AReplay_ReportsZeroRowsWritten_AndTheFirstCallReportsItsChanges()
    {
        await using var rig = await StartAsync();
        var draftId = await rig.StageAsync([Change("Title", "Acme v. Globex (renamed)")]);
        var reported = new List<int>();

        await rig.SaveAsync(draftId, ["title"], "press-1", onSaved: reported.Add);
        await rig.SaveAsync(draftId, ["title"], "press-1", onSaved: reported.Add);

        reported.Should().Equal([1, 0]);
    }

    // ---- a pick for a file-proposed lookup is one of the candidates the view resolves now (FR-11 b) -----------------------------

    [Fact]
    public async Task Save_AFileProposedLookup_APickOutsideTheCandidatesTheViewResolves_IsRefused_EvenWhenReadableAndActive()
    {
        await using var rig = await StartAsync();
        var draftId = await rig.StageAsync([Change("Title", "Acme v. Globex (renamed)")], [RecordCreateHost.Pdf("letter.pdf")]);
        await rig.Host.SeedFileProposalsAsync(draftId, new RecordDraftChange("assignedTo", null, "Alex Kim", RecordChangeSource.File));

        var outside = JsonOf(await rig.SaveAsync(draftId, ["assignedTo"], "press-1", Pick("assignedTo", RecordUpdateHost.JordanId), saveFile: false));
        var inside = JsonOf(await rig.SaveAsync(draftId, ["assignedTo"], "press-2", Pick("assignedTo", RecordUpdateHost.AlexTwoId), saveFile: false));

        Code(outside).Should().Be(SaveRecordChangesTool.LookupPickInvalidReasonCode, "Jordan Lee is a readable, active contact but not one of the Alex Kims the card offered");
        rig.User.PickReads.Should().ContainSingle("the refused pick was not even read: only the offered pick was verified");
        IsError(inside).Should().BeFalse(inside.GetRawText());
        rig.User.Patches.Should().ContainSingle().Which.Body.Should().Contain(RecordUpdateHost.AlexTwoId.ToString("D"));
    }

    [Fact]
    public async Task Save_AFileProposedLookupThatMatchesNothing_CannotBeSaved()
    {
        await using var rig = await StartAsync();
        var draftId = await rig.StageAsync([Change("Title", "Acme v. Globex (renamed)")], [RecordCreateHost.Pdf("letter.pdf")]);
        await rig.Host.SeedFileProposalsAsync(draftId, new RecordDraftChange("assignedTo", null, "Nobody Atall", RecordChangeSource.File));

        var result = JsonOf(await rig.SaveAsync(draftId, ["assignedTo"], picks: Pick("assignedTo", RecordUpdateHost.JordanId), saveFile: false));

        Code(result).Should().Be(SaveRecordChangesTool.LookupPickInvalidReasonCode, "a 'no match' row offers nothing to pick");
        rig.User.Patches.Should().BeEmpty();
    }

    // ---- once per proposal (FR-12 c) --------------------------------------------------------------------------------------------

    [Fact]
    public async Task Save_ARetry_SameOrNewKey_ReturnsTheFirstResult_WithNoSecondPatchOrFileSave()
    {
        await using var rig = await StartAsync();
        var draftId = await rig.StageAsync([Change("Title", "Acme v. Globex (renamed)")], [RecordCreateHost.Pdf("letter.pdf")]);

        var first = JsonOf(await rig.SaveAsync(draftId, ["title"], "press-1", saveFile: true));
        var sameKey = JsonOf(await rig.SaveAsync(draftId, ["title"], "press-1", saveFile: true));
        var newKey = JsonOf(await rig.SaveAsync(draftId, ["title"], "press-2", saveFile: true));

        foreach (var result in new[] { first, sameKey, newKey })
        {
            IsError(result).Should().BeFalse(result.GetRawText());
            Structured(result).GetProperty("recordId").GetString().Should().Be(RecordUpdateHost.MatterId.ToString("D"));
        }

        Text(sameKey).Should().Contain("already saved");
        rig.User.Patches.Should().ContainSingle();
        rig.SaveRequests.Should().ContainSingle();
    }

    [Fact]
    public async Task Save_ARetryWithOtherTicks_IsKeyReused_AndWritesNothing()
    {
        await using var rig = await StartAsync();
        var draftId = await rig.StageAsync([Change("Title", "Acme v. Globex (renamed)"), Change("Description", "A narrower dispute")]);

        JsonOf(await rig.SaveAsync(draftId, ["title"])).Let(r => IsError(r).Should().BeFalse(r.GetRawText()));
        var other = JsonOf(await rig.SaveAsync(draftId, ["title", "description"], "press-2"));

        Code(other).Should().Be(McpIdempotency.KeyReusedReasonCode);
        Structured(other).GetProperty("message").GetString().Should().NotContain("idempotencyKey");
        rig.User.Patches.Should().ContainSingle();
    }

    [Fact]
    public async Task Save_TheWriteThrows_IsOutcomeUnknown_ARetryNeverWritesAgain_AndDiscardDeletesTheProposal()
    {
        await using var rig = await StartAsync();
        var draftId = await rig.StageAsync([Change("Title", "Acme v. Globex (renamed)")]);
        rig.User.PatchFault = new HttpRequestException("connection reset after the request was sent");

        var first = JsonOf(await rig.SaveAsync(draftId, ["title"]));
        rig.User.PatchFault = null;
        var retry = JsonOf(await rig.SaveAsync(draftId, ["title"], "press-2"));
        (await rig.ReadDraftAsync(draftId)).Should().NotBeNull("an unknown outcome keeps the proposal");
        var discard = JsonOf(await rig.DiscardAsync(draftId));

        Code(first).Should().Be(SaveRecordChangesTool.OutcomeUnknownReasonCode);
        Code(retry).Should().Be(SaveRecordChangesTool.OutcomeUnknownReasonCode);
        rig.User.Patches.Should().ContainSingle("the write may have happened, so the key never writes again");
        Code(discard).Should().Be(SaveRecordChangesTool.OutcomeUnknownReasonCode);
        Text(discard).Should().Contain("discarded");
        (await rig.ReadDraftAsync(draftId)).Should().BeNull();
    }

    [Theory]
    [InlineData(0)] // the connection was lost after the send
    [InlineData(408)]
    [InlineData(502)]
    [InlineData(504)]
    [InlineData(200)] // written, but the answer could not be read
    public async Task Save_TheWritesAnswerIsLost_IsOutcomeUnknown_AndARetryNeverWritesAgain(int status)
    {
        await using var rig = await StartAsync();
        var draftId = await rig.StageAsync([Change("Title", "Acme v. Globex (renamed)")]);
        rig.User.PatchResponse = DataverseUserResponse.Fail(status, DataverseUserClientErrorCodes.ServiceError, "no usable answer");

        var first = JsonOf(await rig.SaveAsync(draftId, ["title"]));
        rig.User.PatchResponse = DataverseUserResponse.Ok(204, body: null);
        var retry = JsonOf(await rig.SaveAsync(draftId, ["title"], "press-2"));

        Code(first).Should().Be(SaveRecordChangesTool.OutcomeUnknownReasonCode);
        Text(first).Should().NotContain("nothing was saved", "the write may have landed");
        Code(retry).Should().Be(SaveRecordChangesTool.OutcomeUnknownReasonCode);
        rig.User.Patches.Should().ContainSingle("the write may have happened, so the key never writes again");
        (await rig.ReadDraftAsync(draftId)).Should().NotBeNull("an unknown outcome keeps the proposal");
    }

    [Theory]
    [InlineData(0, DataverseUserClientErrorCodes.UserContextRequired)] // no sign-in: the PATCH was never sent
    [InlineData(403, DataverseUserClientErrorCodes.AccessDenied)]
    [InlineData(429, DataverseUserClientErrorCodes.RateLimited)]
    [InlineData(409, DataverseUserClientErrorCodes.ServiceError)] // Dataverse's definite refusal
    public async Task Save_ADefiniteRefusal_WroteNothing_AndSaveCanBePressedAgain(int status, string code)
    {
        await using var rig = await StartAsync();
        var draftId = await rig.StageAsync([Change("Title", "Acme v. Globex (renamed)")]);
        rig.User.PatchResponse = DataverseUserResponse.Fail(status, code, "refused");

        var refused = JsonOf(await rig.SaveAsync(draftId, ["title"]));
        rig.User.PatchResponse = DataverseUserResponse.Ok(204, body: null);
        var again = JsonOf(await rig.SaveAsync(draftId, ["title"], "press-2"));

        Code(refused).Should().Be(code);
        IsError(again).Should().BeFalse(again.GetRawText());
        rig.User.Patches.Should().HaveCount(2);
    }

    [Fact]
    public async Task Save_APendingEntryLeftByAWriterThatDied_IsOutcomeUnknown_AndWritesNothing()
    {
        await using var rig = await StartAsync();
        var draftId = await rig.StageAsync([Change("Title", "Acme v. Globex (renamed)")]);
        await rig.SeedEntryAsync(draftId, SaveRecordChangesTool.RetryEntry.PendingOf(SaveRecordChangesTool.DraftFingerprint(draftId)));

        var result = JsonOf(await rig.SaveAsync(draftId, ["title"]));

        Code(result).Should().Be(SaveRecordChangesTool.OutcomeUnknownReasonCode);
        rig.User.Patches.Should().BeEmpty();
    }

    // ---- what the card may tick (FR-12 b, FR-11 b, FR-14) -----------------------------------------------------------------------

    [Theory]
    [InlineData("description")] // editable, not proposed
    [InlineData("number")] // read-only
    [InlineData("sprk_mattername")] // a column, not a field key
    [InlineData("assignedAttorney")] // not in the Copilot allow-list
    public async Task Save_ATickedFieldThatIsNotAProposedChange_IsFieldNotEditable_AndNothingIsWritten(string field)
    {
        await using var rig = await StartAsync();
        var draftId = await rig.StageAsync([Change("Title", "Acme v. Globex (renamed)")]);

        var result = JsonOf(await rig.SaveAsync(draftId, ["title", field]));

        Code(result).Should().Be(RecordFieldSets.FieldNotEditableReasonCode);
        Text(result).Should().Contain("Title");
        rig.User.Patches.Should().BeEmpty();
        (await rig.ReadDraftAsync(draftId)).Should().NotBeNull();
    }

    [Fact]
    public async Task Save_ATypedLookupPickThatWasNotOffered_IsRefused_AndNothingIsWritten()
    {
        await using var rig = await StartAsync();
        var draftId = await rig.StageAsync([Change("Assigned To", "Alex Kim")]); // two Alex Kims: the user picks one
        (await rig.ReadDraftAsync(draftId))!.Proposal!.LookupChoices.Single().Candidates.Select(c => c.Id)
            .Should().BeEquivalentTo([RecordUpdateHost.AlexOneId.ToString("D"), RecordUpdateHost.AlexTwoId.ToString("D")]);

        var notOffered = JsonOf(await rig.SaveAsync(draftId, ["assignedTo"], "press-1", Pick("assignedTo", RecordUpdateHost.JordanId)));
        var missing = JsonOf(await rig.SaveAsync(draftId, ["assignedTo"], "press-2"));
        var offered = JsonOf(await rig.SaveAsync(draftId, ["assignedTo"], "press-3", Pick("assignedTo", RecordUpdateHost.AlexTwoId)));

        Code(notOffered).Should().Be(SaveRecordChangesTool.LookupPickInvalidReasonCode);
        Code(missing).Should().Be(SaveRecordChangesTool.LookupPickInvalidReasonCode);
        IsError(offered).Should().BeFalse(offered.GetRawText());
        rig.User.Patches.Should().ContainSingle().Which.Body.Should().Contain($"/contacts({RecordUpdateHost.AlexTwoId:D})");
    }

    [Fact]
    public async Task Save_AnOfferedPickNoLongerActive_IsRefused_AndNothingIsWritten()
    {
        await using var rig = await StartAsync();
        var draftId = await rig.StageAsync([Change("Practice Area", "Employment")]);
        rig.Host.World.User.Lookups.Tables["sprk_practicearea_refs"]
            .Single(r => (string)r["sprk_practicearea_refid"]! == RecordUpdateHost.EmploymentId.ToString("D"))["statecode"] = 1;

        var result = JsonOf(await rig.SaveAsync(draftId, ["practiceArea"], picks: Pick("practiceArea", RecordUpdateHost.EmploymentId)));

        Code(result).Should().Be(SaveRecordChangesTool.LookupPickInvalidReasonCode);
        Structured(result).GetProperty("message").GetString().Should().Contain("Practice Area").And.Contain("no longer available");
        rig.User.Patches.Should().BeEmpty();
    }

    [Theory]
    [InlineData("{\"draftId\":\"D\",\"fields\":[\"title\"]}")] // no idempotencyKey
    [InlineData("{\"draftId\":\"D\",\"fields\":[\"title\"],\"idempotencyKey\":\"k\",\"payload\":{}}")] // unknown argument
    [InlineData("{\"draftId\":\"D\",\"idempotencyKey\":\"k\"}")] // save without fields
    [InlineData("{\"draftId\":\"D\",\"fields\":[\"title\"],\"saveFile\":\"yes\",\"idempotencyKey\":\"k\"}")]
    [InlineData("{\"draftId\":\"D\",\"fields\":[\"title\"],\"lookupPicks\":{\"assignedTo\":\"not-a-guid\"},\"idempotencyKey\":\"k\"}")]
    [InlineData("{\"draftId\":\"D\",\"action\":\"discard\",\"fields\":[],\"idempotencyKey\":\"k\"}")] // discard takes no save argument
    [InlineData("{\"draftId\":\"D\",\"action\":\"publish\",\"idempotencyKey\":\"k\"}")]
    [InlineData("{\"draftId\":\"D\",\"fields\":[\"title\",\"title\"],\"idempotencyKey\":\"k\"}")] // a field twice
    [InlineData("{\"draftId\":\"D\",\"fields\":[],\"idempotencyKey\":\"k\"}")] // nothing ticked, no file
    [InlineData("{\"draftId\":\"D\",\"fields\":[\"title\"],\"lookupPicks\":{\"title\":\"a1b2c3d4-0000-4000-8000-000000000001\"},\"idempotencyKey\":\"k\"}")]
    public async Task Save_ABadArgument_IsInvalidArgument_AndNothingIsWritten(string json)
    {
        await using var rig = await StartAsync();
        var draftId = await rig.StageAsync([Change("Title", "Acme v. Globex (renamed)")]);
        var arguments = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, System.Text.Json.JsonElement>>(json.Replace("\"D\"", $"\"{draftId}\""))!;

        var result = JsonOf(await SaveRecordChangesTool.RunAsync(
            arguments, rig.Host.DirectContext(), rig.Host.World.Cache, rig.Drafts, rig.Updates, (_, _, _) => throw new InvalidOperationException(),
            rig.User, RecordToolsHost.EnvironmentUrl, Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance, CancellationToken.None));

        Code(result).Should().Be(DocumentToolSupport.InvalidArgumentReasonCode, json);
        rig.User.Patches.Should().BeEmpty();
        (await rig.ReadDraftAsync(draftId)).Should().NotBeNull();
    }

    // ---- discard (FR-11 c, FR-15 b) ---------------------------------------------------------------------------------------------

    [Fact]
    public async Task Discard_DeletesTheProposalAndItsStagedFile_WritesNothing_AndARepeatedDiscardSucceeds()
    {
        await using var rig = await StartAsync();
        var draftId = await rig.StageAsync([Change("Title", "Acme v. Globex (renamed)")], [RecordCreateHost.Pdf("letter.pdf")]);
        var fileId = (await rig.ReadDraftAsync(draftId))!.Files.Single().FileId;

        var first = JsonOf(await rig.DiscardAsync(draftId, "cancel-1"));
        var again = JsonOf(await rig.DiscardAsync(draftId, "cancel-2"));
        var saveAfter = JsonOf(await rig.SaveAsync(draftId, ["title"], saveFile: true));

        IsError(first).Should().BeFalse(first.GetRawText());
        IsError(again).Should().BeFalse("a repeated discard is success");
        Code(saveAfter).Should().Be(RecordDraftStore.NotFoundReasonCode);
        rig.User.Patches.Should().BeEmpty();
        rig.SaveRequests.Should().BeEmpty();
        (await rig.ReadDraftAsync(draftId)).Should().BeNull();
        (await rig.Drafts.GetFileAsync(rig.Owner, draftId.Replace("-", string.Empty), fileId)).Outcome.Should().Be(RecordDraftOutcome.NotFound);
    }

    [Fact]
    public async Task Discard_WhileASaveIsInFlight_IsInProgress_DeletesNothing_AndAfterTheSaveIsAlreadySaved()
    {
        await using var rig = await StartAsync();
        var draftId = await rig.StageAsync([Change("Title", "Acme v. Globex (renamed)")], [RecordCreateHost.Pdf("letter.pdf")]);
        rig.HoldFileSaves();

        var saving = rig.SaveAsync(draftId, ["title"], saveFile: true);
        await rig.FileSaveEntered.Task.WaitAsync(TimeSpan.FromSeconds(30)); // the fields are written; the file save is held
        var during = JsonOf(await rig.DiscardAsync(draftId, "cancel-1"));
        (await rig.ReadDraftAsync(draftId)).Should().NotBeNull("the discard deleted nothing while the save held the proposal");
        rig.ReleaseFileSaves();
        var saved = JsonOf(await saving.WaitAsync(TimeSpan.FromSeconds(30))); // hang guard only
        var after = JsonOf(await rig.DiscardAsync(draftId, "cancel-2"));

        Code(during).Should().Be(McpIdempotency.KeyInProgressReasonCode);
        IsError(saved).Should().BeFalse(saved.GetRawText());
        rig.Saves.Should().ContainSingle("the file follows the changes");
        Code(after).Should().Be(SaveRecordChangesTool.AlreadySavedReasonCode);
    }
}
