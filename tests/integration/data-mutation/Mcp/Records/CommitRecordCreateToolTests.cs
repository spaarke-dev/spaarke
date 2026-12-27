// KEEP path classification (ADR-038 §2 + tests/CLAUDE.md):
//   - Category: `data-mutation`
//   - Path:     `tests/integration/data-mutation/Mcp/Records/**`
//   - Justification: spaarkeai-mcp-bff-api-r3 task 026 (FR-06, FR-15 b). spaarke_commit_record_create is the one Copilot create write: it
//     creates the matter or project through the child-records route's own request, saves the staged files to it and deletes the draft. Each
//     test pins what is written (and what is not on a retry, a refusal or a fault), so the Copilot create cannot drift from the route's.
//
// WHAT RUNS: RecordCreateHost (task 024's host: the REAL RecordCreationService over the route suites' collaborators, the REAL RecordDraftStore
// over an in-memory tenant cache, the caller's scripted Dataverse) and, for each file save, task 022's StagedSaveRig (the REAL
// StagedDocumentPersistService over the document-pointer world). Doubles are module boundaries only: the app-only Dataverse writer (strict
// mock, so every app-only write is seen), the caller's Dataverse, SpeFileStore at its virtual methods, Service Bus. No HttpMessageHandler mock.

using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Microsoft.Xrm.Sdk;
using ModelContextProtocol.Protocol;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api;
using Sprk.Bff.Api.Api.Mcp;
using Sprk.Bff.Api.Api.Mcp.LegalOperations.Records;
using Sprk.Bff.Api.Infrastructure.Cache;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Documents;
using Sprk.Bff.Api.Services.Records;
using Sprk.Bff.Api.Tests.Api.Mcp.Analysis;
using Sprk.Bff.Api.Tests.Api.Mcp.Records;
using Sprk.Bff.Api.Tests.DataMutation.DocumentContainer;
using Xunit;
using static Sprk.Bff.Api.Tests.Api.Mcp.Records.RecordToolsTestSupport;
using Relocation = Sprk.Bff.Api.Tests.DataMutation.DocumentContainer.DocumentContainerRelocatorTests;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Mcp.Records;

public sealed class CommitRecordCreateToolTests
{
    /// <summary>Bounds a real hang only (#4647): every wait ends on a signal, and no result depends on this time.</summary>
    private static readonly TimeSpan HangGuard = TimeSpan.FromMinutes(5);

    [Theory]
    [InlineData("matter", "sprk_matter", "sprk_mattername", "MAT-000123")]
    [InlineData("project", "sprk_project", "sprk_projectname", "PRJ-000045")]
    public async Task Commit_CallersDraft_CreatesWhatTheChildRecordsRouteCreates_AndReturnsTheRecord(
        string recordType, string table, string nameColumn, string number)
    {
        await using var rig = await CommitRig.StartAsync();
        rig.Numbers[table] = number;
        var draftId = await rig.StageAsync(recordType);
        var payload = new Dictionary<string, object?> { [nameColumn] = "Acme v. Widget" };

        var result = JsonOf(await rig.CommitAsync(draftId, payload, "press-1"));
        await RouteCreateAsync(rig, table, payload);

        IsError(result).Should().BeFalse(result.GetRawText());
        rig.Creates.Should().HaveCount(2, "the tool's create and the route's");
        var (tool, route) = (rig.Creates[0], rig.Creates[1]);
        tool.Table.Should().Be(table);
        route.Table.Should().Be(table);
        Json(tool.Fields).Should().Be(Json(route.Fields), "the same payload and caller write the same row (fields, owner, mapped values) on both paths");

        var body = Structured(result);
        body.GetProperty("id").GetString().Should().Be(tool.Id.ToString("D"), "a bare lowercase GUID (ADR-044)");
        body.GetProperty("number").GetString().Should().Be(number);
        body.GetProperty("title").GetString().Should().Be("Acme v. Widget");
        body.GetProperty("consoleLink").GetString().Should().Contain(tool.Id.ToString("D"));
        body.GetProperty("warnings").GetArrayLength().Should().Be(0);
        Text(result).Should().Be($"Created {recordType} {number}.", "the text names the record type and number only");
        await rig.AssertDraftGoneAsync(draftId);
    }

    [Fact]
    public async Task Commit_WithStagedFiles_SavesEachToTheNewRecordAsTheCaller_QueuesIndexing_AndDeletesTheDraftAndItsFiles()
    {
        await using var rig = await CommitRig.StartAsync();
        var draftId = await rig.StageAsync("matter", RecordCreateHost.Pdf("letter.pdf", 64), RecordCreateHost.Pdf("terms.pdf", 96));
        var fileIds = (await rig.ReadDraftAsync(draftId))!.Files.Select(f => f.FileId).ToList();

        var result = JsonOf(await rig.CommitAsync(draftId, Matter(), "press-1"));

        IsError(result).Should().BeFalse(result.GetRawText());
        var recordId = rig.Creates.Should().ContainSingle().Which.Id;
        rig.SaveRequests.Should().HaveCount(2);
        rig.SaveRequests.Should().OnlyContain(r => r.RecordTable == "sprk_matter" && r.RecordId == recordId
            && r.TenantId == RecordCreateHost.TenantId && r.CallerObjectId == RecordCreateHost.CallerOid.ToString("D"),
            "each file is saved to the new record, as the caller who pressed Create");
        rig.SaveRequests.Select(r => r.Content.Length).Should().Equal(64, 96);
        rig.Saves.Should().HaveCount(2);
        foreach (var save in rig.Saves)
        {
            save.Uploads.Should().ContainSingle();
            save.AppOnlyCreates.Should().ContainSingle(c => c.Table == "sprk_document")
                .Which.Fields.Keys.Should().Contain(k => k.StartsWith("sprk_Matter@odata.bind", StringComparison.Ordinal), "the document is linked to the matter");
            save.IndexRequests.Should().ContainSingle("indexing is queued as for a wizard upload (FR-06 f)");
        }

        Structured(result).GetProperty("warnings").GetArrayLength().Should().Be(0);
        await rig.AssertDraftGoneAsync(draftId);
        foreach (var fileId in fileIds)
        {
            (await rig.Drafts.GetFileAsync(rig.Owner, draftId.Replace("-", string.Empty), fileId)).Outcome.Should().Be(RecordDraftOutcome.NotFound);
        }
    }

    [Fact]
    public async Task Commit_OneFileFailsToSave_IsAWarning_TheRecordStands_AndTheOtherFilesAreSaved()
    {
        await using var rig = await CommitRig.StartAsync();
        rig.FailSaveOf.Add(2);
        var draftId = await rig.StageAsync(
            "matter", RecordCreateHost.Pdf("a.pdf"), RecordCreateHost.Pdf("b.pdf"), RecordCreateHost.Pdf("c.pdf"));

        var result = JsonOf(await rig.CommitAsync(draftId, Matter(), "press-1"));

        IsError(result).Should().BeFalse(result.GetRawText());
        rig.Creates.Should().ContainSingle("the record stands");
        rig.Saves.Should().HaveCount(2, "files 1 and 3 are saved");
        rig.Saves.Should().OnlyContain(s => s.Uploads.Count == 1);
        Structured(result).GetProperty("warnings").EnumerateArray().Select(w => w.GetString()).Should().ContainSingle()
            .Which.Should().Be($"File 2 of 3 was not saved ({StagedDocumentSaveCodes.UploadFailed}). Add it from the matter record.");
        Text(result).Should().Contain("1 warning");
        await rig.AssertDraftGoneAsync(draftId);
    }

    [Fact]
    public async Task Commit_SameKeyAgain_ReturnsTheFirstRecord_AndCreatesNoSecondRecordOrDocument()
    {
        await using var rig = await CommitRig.StartAsync();
        var draftId = await rig.StageAsync("matter", RecordCreateHost.Pdf("letter.pdf"));

        var first = JsonOf(await rig.CommitAsync(draftId, Matter(), "press-1"));
        var second = JsonOf(await rig.CommitAsync(draftId, Matter(), "press-1"));

        IsError(second).Should().BeFalse(second.GetRawText());
        Structured(second).GetProperty("id").GetString().Should().Be(Structured(first).GetProperty("id").GetString());
        Structured(second).GetProperty("number").GetString().Should().Be(Structured(first).GetProperty("number").GetString());
        Text(second).Should().Contain("nothing new was created");
        rig.Creates.Should().ContainSingle("a retry creates nothing (FR-06 c)");
        rig.Saves.Should().ContainSingle("and saves no file again");
    }

    [Fact]
    public async Task Commit_ASecondPressWithAnotherKey_ReturnsTheFirstRecord_AndCreatesNothing()
    {
        // A draft is created once, whatever key each press sends (a double press cannot create two records).
        await using var rig = await CommitRig.StartAsync();
        var draftId = await rig.StageAsync("matter");

        var first = JsonOf(await rig.CommitAsync(draftId, Matter(), "press-1"));
        var second = JsonOf(await rig.CommitAsync(draftId, Matter(), "press-2"));

        IsError(second).Should().BeFalse(second.GetRawText());
        Structured(second).GetProperty("id").GetString().Should().Be(Structured(first).GetProperty("id").GetString());
        rig.Creates.Should().ContainSingle();
    }

    [Fact]
    public async Task Commit_AfterARefusal_ACorrectedPayloadIsCreated()
    {
        await using var rig = await CommitRig.StartAsync();
        var draftId = await rig.StageAsync("matter");

        var refused = JsonOf(await rig.CommitAsync(
            draftId, new Dictionary<string, object?> { ["sprk_mattername"] = "Acme v. Widget", ["sprk_containerid"] = "b!x" }, "press-1"));
        var corrected = JsonOf(await rig.CommitAsync(draftId, Matter(), "press-2"));

        IsError(refused).Should().BeTrue();
        IsError(corrected).Should().BeFalse(corrected.GetRawText());
        rig.Creates.Should().ContainSingle();
    }

    [Fact]
    public async Task Commit_SameDraftWithOtherValuesAfterItWasCreated_IsKeyReused_AndCreatesNothingMore()
    {
        await using var rig = await CommitRig.StartAsync();
        var draftId = await rig.StageAsync("matter");
        await rig.CommitAsync(draftId, Matter(), "press-1");

        var reused = JsonOf(await rig.CommitAsync(draftId, Matter("Another name"), "press-1"));

        IsError(reused).Should().BeTrue();
        Code(reused).Should().Be(Sprk.Bff.Api.Api.Mcp.McpIdempotency.KeyReusedReasonCode);
        Text(reused).Should().Contain("already submitted").And.NotContain("idempotencyKey", "the key is the draft: a new key could never help");
        rig.Creates.Should().ContainSingle();
    }

    [Fact]
    public async Task Commit_CallerAlreadyCancelled_ThrowsBeforeAnyLockOrPendingEntry_AndALaterCommitSucceeds()
    {
        // The production cache (TenantCache) throws on a cancelled token before it sets a lock; the rig's cache does the same here.
        await using var rig = await CommitRig.StartAsync();
        rig.Host.World.Cache.HonourCancellation = true;
        var draftId = await rig.StageAsync("matter");

        var call = () => rig.RunAsync(new { draftId, payload = Matter() }, ct: new CancellationToken(canceled: true));
        await call.Should().ThrowAsync<OperationCanceledException>("the call ends with the caller's cancellation");
        var retry = JsonOf(await rig.CommitAsync(draftId, Matter(), "press-2"));

        rig.CreateAttempts.Should().Be(1, "only the retry reached the write");
        IsError(retry).Should().BeFalse(retry.GetRawText());
        rig.Creates.Should().ContainSingle();
    }

    [Fact]
    public async Task Commit_CallerAlreadyCancelled_LeavesNoLockOrPendingEntryBehind()
    {
        await using var rig = await CommitRig.StartAsync();
        rig.Host.World.Cache.HonourCancellation = true;
        var draftId = await rig.StageAsync("matter");

        var call = () => rig.RunAsync(new { draftId, payload = Matter() }, ct: new CancellationToken(canceled: true));
        await call.Should().ThrowAsync<OperationCanceledException>();

        rig.Host.World.Cache.LiveKeys.Should().NotContain(k => k.Contains($":{CommitRecordCreateTool.LockResource}:") || k.Contains($":{CommitRecordCreateTool.RetryResource}:"),
            "no lock and no pending entry: the draft is as it was");
        (await rig.ReadDraftAsync(draftId)).Should().NotBeNull();
        rig.CreateAttempts.Should().Be(0);
    }

    [Fact]
    public async Task Commit_CallerCancelsAfterTheLockAndBeforeTheCreate_IsCommitCancelled_CreatesNothing_AndKeepsTheDraftCommittable()
    {
        await using var rig = await CommitRig.StartAsync();
        rig.Host.World.Cache.HonourCancellation = true;
        var draftId = await rig.StageAsync("matter");
        using var cancel = new CancellationTokenSource();
        // The caller goes away just as the pending entry is stored: after the lock and the reread, before the draft is read.
        rig.Host.World.Cache.OnSet = resource =>
        {
            if (resource == CommitRecordCreateTool.RetryResource)
            {
                cancel.Cancel();
            }
        };

        var cancelled = JsonOf(await rig.RunAsync(new { draftId, payload = Matter() }, ct: cancel.Token));
        rig.Host.World.Cache.OnSet = null;
        var retry = JsonOf(await rig.CommitAsync(draftId, Matter(), "press-2"));

        cancel.IsCancellationRequested.Should().BeTrue();
        IsError(cancelled).Should().BeTrue(cancelled.GetRawText());
        Code(cancelled).Should().Be(CommitRecordCreateTool.CommitCancelledReasonCode, "its own code: not unknown, and not a draft-store fault").And.NotBe(CommitRecordCreateTool.OutcomeUnknownReasonCode);
        rig.CreateAttempts.Should().Be(1, "the cancelled call asked nothing of the service; only the retry wrote");
        IsError(retry).Should().BeFalse(retry.GetRawText());
        rig.Creates.Should().ContainSingle();
    }

    [Fact]
    public async Task Commit_TheCreateFaults_IsOutcomeUnknown_KeepsTheDraft_AndARetryWithTheKeyCreatesNothing()
    {
        await using var rig = await CommitRig.StartAsync();
        var draftId = await rig.StageAsync("matter");
        rig.CreateFault = new TimeoutException("Dataverse did not answer");

        var first = JsonOf(await rig.CommitAsync(draftId, Matter(), "press-1"));
        rig.CreateFault = null;
        var retry = JsonOf(await rig.CommitAsync(draftId, Matter(), "press-1"));

        foreach (var result in new[] { first, retry })
        {
            IsError(result).Should().BeTrue(result.GetRawText());
            Code(result).Should().Be(CommitRecordCreateTool.OutcomeUnknownReasonCode);
        }

        rig.CreateAttempts.Should().Be(1, "the write may have happened, so the key never creates again");
        rig.Creates.Should().BeEmpty();
        (await rig.ReadDraftAsync(draftId)).Should().NotBeNull("the draft is kept");
    }

    [Fact]
    public async Task Discard_CallersDraft_DeletesItAndItsFiles_WritesNothing_AndARepeatedDiscardIsSuccess()
    {
        await using var rig = await CommitRig.StartAsync();
        var draftId = await rig.StageAsync("matter", RecordCreateHost.Pdf("letter.pdf"));
        var fileId = (await rig.ReadDraftAsync(draftId))!.Files.Single().FileId;

        var first = JsonOf(await rig.DiscardAsync(draftId));
        var again = JsonOf(await rig.DiscardAsync(draftId));
        var commitAfter = JsonOf(await rig.CommitAsync(draftId, Matter(), "press-1"));

        foreach (var result in new[] { first, again })
        {
            IsError(result).Should().BeFalse(result.GetRawText());
            Structured(result).GetProperty("discarded").GetBoolean().Should().BeTrue();
        }

        await rig.AssertDraftGoneAsync(draftId);
        (await rig.Drafts.GetFileAsync(rig.Owner, draftId.Replace("-", string.Empty), fileId)).Outcome.Should().Be(RecordDraftOutcome.NotFound);
        Code(commitAfter).Should().Be(RecordDraftStore.NotFoundReasonCode, "a discarded draft cannot be committed");
        rig.CreateAttempts.Should().Be(0);
        rig.SaveRequests.Should().BeEmpty();
        rig.Host.World.Dataverse.Posts.Should().BeEmpty();
        rig.Host.World.Dataverse.Patches.Should().BeEmpty();
    }

    // ---- fix round 1: discard is serialised with the commit ---------------------------------------------------------------------

    [Fact]
    public async Task Discard_WhileTheCommitIsSavingFiles_IsRefused_DeletesNothing_AndTheCommitSavesEveryFile()
    {
        await using var rig = await CommitRig.StartAsync();
        var draftId = await rig.StageAsync("matter", RecordCreateHost.Pdf("a.pdf", 64), RecordCreateHost.Pdf("b.pdf", 96));
        var fileIds = (await rig.ReadDraftAsync(draftId))!.Files.Select(f => f.FileId).ToList();
        rig.HoldFileSaves();

        var commit = rig.CommitAsync(draftId, Matter(), "press-1");
        await rig.FileSaveEntered.Task.WaitAsync(HangGuard); // the record exists; the first file save is held
        var discard = JsonOf(await rig.DiscardAsync(draftId));

        IsError(discard).Should().BeTrue(discard.GetRawText());
        Code(discard).Should().Be(McpIdempotency.KeyInProgressReasonCode);
        Text(discard).Should().Contain("being created").And.Contain("nothing was discarded");
        (await rig.ReadDraftAsync(draftId)).Should().NotBeNull("a draft being committed is not deleted");
        foreach (var fileId in fileIds)
        {
            (await rig.Drafts.GetFileAsync(rig.Owner, draftId.Replace("-", string.Empty), fileId)).IsOk.Should().BeTrue("its files are intact");
        }

        rig.ReleaseFileSaves();
        var committed = JsonOf(await commit);

        IsError(committed).Should().BeFalse(committed.GetRawText());
        rig.Creates.Should().ContainSingle();
        rig.Saves.Should().HaveCount(2, "the discard did not turn the remaining file into 'could not be read'");
        Structured(committed).GetProperty("warnings").GetArrayLength().Should().Be(0);
        await rig.AssertDraftGoneAsync(draftId);
    }

    [Fact]
    public async Task Discard_AfterTheCommitCreatedTheRecord_IsAlreadyCreated_NamesTheRecord_AndCreatesNothing()
    {
        await using var rig = await CommitRig.StartAsync();
        rig.Numbers["sprk_matter"] = "MAT-000777";
        var draftId = await rig.StageAsync("matter", RecordCreateHost.Pdf("a.pdf"));
        var committed = JsonOf(await rig.CommitAsync(draftId, Matter(), "press-1"));

        var discard = JsonOf(await rig.DiscardAsync(draftId));

        IsError(discard).Should().BeTrue(discard.GetRawText());
        Code(discard).Should().Be(CommitRecordCreateTool.AlreadyCreatedReasonCode, "the record exists: 'nothing was created' would be false");
        Text(discard).Should().Contain("already created").And.Contain("MAT-000777").And.NotContain("nothing was created");
        var partial = Structured(discard).GetProperty("partial");
        partial.GetProperty("id").GetString().Should().Be(Structured(committed).GetProperty("id").GetString());
        partial.GetProperty("consoleLink").GetString().Should().Contain(partial.GetProperty("id").GetString()!);
        rig.Creates.Should().ContainSingle();
    }

    [Fact]
    public async Task Discard_AfterACommitThatCreatedTheRecordButKeptTheDraft_DeletesNothing()
    {
        // A commit whose late draft delete failed leaves the draft (it lapses in 4 h) beside the created entry.
        await using var rig = await CommitRig.StartAsync();
        var draftId = await rig.StageAsync("matter", RecordCreateHost.Pdf("a.pdf"));
        var fileId = (await rig.ReadDraftAsync(draftId))!.Files.Single().FileId;
        await rig.SeedCreatedEntryAsync(draftId, "matter", "Acme v. Widget");

        var discard = JsonOf(await rig.DiscardAsync(draftId));

        Code(discard).Should().Be(CommitRecordCreateTool.AlreadyCreatedReasonCode);
        (await rig.ReadDraftAsync(draftId)).Should().NotBeNull("the draft is not deleted under a created record");
        (await rig.Drafts.GetFileAsync(rig.Owner, draftId.Replace("-", string.Empty), fileId)).IsOk.Should().BeTrue();
    }

    [Fact]
    public async Task Discard_AfterACommitWhoseOutcomeIsUnknown_DeletesTheDraft_AndSaysItCouldNotBeConfirmed()
    {
        await using var rig = await CommitRig.StartAsync();
        var draftId = await rig.StageAsync("matter", RecordCreateHost.Pdf("a.pdf"));
        rig.CreateFault = new TimeoutException("Dataverse did not answer");
        await rig.CommitAsync(draftId, Matter(), "press-1");
        rig.CreateFault = null;

        var discard = JsonOf(await rig.DiscardAsync(draftId));
        var commitAfter = JsonOf(await rig.CommitAsync(draftId, Matter(), "press-2"));

        IsError(discard).Should().BeTrue(discard.GetRawText());
        Code(discard).Should().Be(CommitRecordCreateTool.OutcomeUnknownReasonCode);
        Text(discard).Should().Contain("discarded").And.Contain("could not confirm").And.NotContain("nothing was created");
        await rig.AssertDraftGoneAsync(draftId);
        Code(commitAfter).Should().Be(CommitRecordCreateTool.OutcomeUnknownReasonCode, "the entry still says the record may exist");
        rig.CreateAttempts.Should().Be(1);
    }

    [Fact]
    public async Task Discard_WhenTheCommitsWriterIsGoneWithItsEntryPending_DeletesTheDraft_AndSaysItCouldNotBeConfirmed()
    {
        await using var rig = await CommitRig.StartAsync();
        var draftId = await rig.StageAsync("matter");
        await rig.SeedEntryAsync(draftId, CommitRecordCreateTool.RetryEntry.PendingOf(CommitRecordCreateTool.DraftFingerprint(Guid.Parse(draftId).ToString("D"))));

        var discard = JsonOf(await rig.DiscardAsync(draftId));

        Code(discard).Should().Be(CommitRecordCreateTool.OutcomeUnknownReasonCode);
        await rig.AssertDraftGoneAsync(draftId);
        rig.CreateAttempts.Should().Be(0);
    }

    [Fact]
    public async Task Discard_WhenAnEarlierDiscardDeletedTheDraftButLeftItsEntryPending_IsSuccess()
    {
        // The first discard deleted the draft, then its entry was never marked done (the cache write failed, or the process died).
        await using var rig = await CommitRig.StartAsync();
        var draftId = Guid.NewGuid().ToString("D");
        await rig.SeedEntryAsync(draftId, CommitRecordCreateTool.RetryEntry.PendingDiscardOf(CommitRecordCreateTool.DraftFingerprint(draftId)));

        var discard = JsonOf(await rig.DiscardAsync(draftId));

        IsError(discard).Should().BeFalse(discard.GetRawText());
        Structured(discard).GetProperty("discarded").GetBoolean().Should().BeTrue();
        rig.CreateAttempts.Should().Be(0);
    }

    [Fact]
    public async Task Commit_AfterADiscard_IsDraftNotFound_AndCreatesNothing()
    {
        await using var rig = await CommitRig.StartAsync();
        var draftId = await rig.StageAsync("matter");
        await rig.DiscardAsync(draftId);

        var commit = JsonOf(await rig.CommitAsync(draftId, Matter(), "press-1"));

        IsError(commit).Should().BeTrue();
        Code(commit).Should().Be(RecordDraftStore.NotFoundReasonCode);
        rig.CreateAttempts.Should().Be(0);
    }

    [Fact]
    public async Task Commit_CallerCancelsDuringTheDecide_StillCreatesOnce_AndSavesTheFiles()
    {
        await using var rig = await CommitRig.StartAsync();
        var draftId = await rig.StageAsync("matter", RecordCreateHost.Pdf("a.pdf"));
        using var cancel = new CancellationTokenSource();
        // The caller goes away on the decide's first read of the caller's Dataverse; the app-only writer honours the token it is given.
        rig.CancelOnFirstCallerRead = cancel;

        var result = JsonOf(await rig.RunAsync(new { draftId, payload = Matter(), idempotencyKey = "press-1" }, ct: cancel.Token));
        var retry = JsonOf(await rig.CommitAsync(draftId, Matter(), "press-2"));

        cancel.IsCancellationRequested.Should().BeTrue("the caller went away during the decide");
        IsError(result).Should().BeFalse(result.GetRawText());
        rig.Creates.Should().ContainSingle("the decide and the one write ran to their end");
        rig.Saves.Should().ContainSingle("the file follows the record");
        IsError(retry).Should().BeFalse("the key holds the record, not an unknown outcome");
        await rig.AssertDraftGoneAsync(draftId);
    }

    [Fact]
    public async Task Commit_ASecondPressWhileTheFirstIsSavingFiles_IsInProgress_AndCreatesNothing()
    {
        await using var rig = await CommitRig.StartAsync();
        var draftId = await rig.StageAsync("matter", RecordCreateHost.Pdf("a.pdf"));
        rig.HoldFileSaves();

        var first = rig.CommitAsync(draftId, Matter(), "press-1");
        await rig.FileSaveEntered.Task.WaitAsync(HangGuard);
        var second = JsonOf(await rig.CommitAsync(draftId, Matter(), "press-2"));
        rig.ReleaseFileSaves();
        var firstResult = JsonOf(await first);

        Code(second).Should().Be(McpIdempotency.KeyInProgressReasonCode);
        Text(second).Should().Contain("already being created");
        IsError(firstResult).Should().BeFalse(firstResult.GetRawText());
        rig.Creates.Should().ContainSingle();
    }

    [Fact]
    public async Task Commit_TwoPressesStartedTogether_AndTheFirstStillRunning_CreateOneRecord_AndTheOtherAnswersInProgress()
    {
        // The overlap is held, not hoped for (#4647): both presses have read "nothing committed" before either claims the draft, and the
        // press that claims it cannot finish (its file save is held) until the other has answered.
        await using var rig = await CommitRig.StartAsync();
        var draftId = await rig.StageAsync("matter", RecordCreateHost.Pdf("a.pdf"));
        rig.HoldFileSaves();
        var atTheClaim = 0;
        var bothAtTheClaim = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task Meet()
        {
            if (Interlocked.Increment(ref atTheClaim) == 2)
            {
                bothAtTheClaim.TrySetResult();
            }

            return bothAtTheClaim.Task;
        }

        var presses = new[]
        {
            rig.CommitAsync(draftId, Matter(), "press-1", beforeClaim: Meet),
            rig.CommitAsync(draftId, Matter(), "press-2", beforeClaim: Meet),
        };
        // Ends when the press that lost the claim has answered, or (the claim is broken) when both presses are in the create.
        var ended = await Task.WhenAny([.. presses, rig.SecondCreateEntered.Task]).WaitAsync(HangGuard);
        ended.Should().NotBeSameAs(rig.SecondCreateEntered.Task, "the press that lost the claim never reaches the create");
        var answered = presses.Single(p => p == ended);
        var other = JsonOf(await answered);
        await rig.FileSaveEntered.Task.WaitAsync(HangGuard); // the claiming press is past its create and still running
        rig.ReleaseFileSaves();
        var claiming = JsonOf(await presses.Single(p => p != answered).WaitAsync(HangGuard));

        IsError(other).Should().BeTrue(other.GetRawText());
        Code(other).Should().Be(McpIdempotency.KeyInProgressReasonCode);
        IsError(claiming).Should().BeFalse(claiming.GetRawText());
        rig.CreateAttempts.Should().Be(1, "a draft is created once");
        rig.Creates.Should().ContainSingle();
    }

    [Fact]
    public async Task Commit_TwoPressesStartedTogether_AndTheFirstFinishedBeforeTheOtherClaims_CreateOneRecord_AndTheOtherAnswersTheReplay()
    {
        // The other interleaving: press 2 reads "nothing committed", then press 1 runs to its end, then press 2 claims the free draft.
        await using var rig = await CommitRig.StartAsync();
        var draftId = await rig.StageAsync("matter");
        var secondAtTheClaim = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstFinished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var second = rig.CommitAsync(draftId, Matter(), "press-2", beforeClaim: () =>
        {
            secondAtTheClaim.TrySetResult();
            return firstFinished.Task;
        });
        await secondAtTheClaim.Task.WaitAsync(HangGuard);
        var first = JsonOf(await rig.CommitAsync(draftId, Matter(), "press-1"));
        firstFinished.TrySetResult();
        var replay = JsonOf(await second.WaitAsync(HangGuard));

        IsError(first).Should().BeFalse(first.GetRawText());
        IsError(replay).Should().BeFalse(replay.GetRawText());
        Structured(replay).GetProperty("id").GetString().Should().Be(Structured(first).GetProperty("id").GetString(), "it answers the record press 1 created");
        rig.CreateAttempts.Should().Be(1, "a draft is created once");
        rig.Creates.Should().ContainSingle();
    }

    // ---- fix round 2: the commit's deadline -------------------------------------------------------------------------------------

    [Fact]
    public async Task Commit_TheCreateOutlastsTheDeadline_IsOutcomeUnknown_AndARetryCreatesNothing()
    {
        await using var rig = await CommitRig.StartAsync();
        var draftId = await rig.StageAsync("matter");
        rig.HoldCreateUntilCancelled = true;

        // The deadline is on the rig's fake clock: it passes when the test says so, never because a runner was slow.
        var running = rig.RunAsync(new { draftId, payload = Matter() });
        await rig.CreateEntered.Task.WaitAsync(HangGuard); // the decision is made; the write is held
        rig.Clock.Advance(CommitRecordCreateTool.CommitDeadline + TimeSpan.FromSeconds(1));
        var first = JsonOf(await running.WaitAsync(HangGuard));
        rig.HoldCreateUntilCancelled = false;
        var retry = JsonOf(await rig.CommitAsync(draftId, Matter(), "press-2"));

        foreach (var result in new[] { first, retry })
        {
            IsError(result).Should().BeTrue(result.GetRawText());
            Code(result).Should().Be(CommitRecordCreateTool.OutcomeUnknownReasonCode);
        }

        rig.CreateAttempts.Should().Be(1, "the write may have happened, so the key never creates again");
        rig.Creates.Should().BeEmpty();
        (await rig.ReadDraftAsync(draftId)).Should().NotBeNull("the draft is kept");
    }

    [Fact]
    public async Task Commit_TheDeadlinePassesDuringAFileSave_TheStartedSaveFinishes_TheNextFileIsAWarning_AndTheDraftGoes()
    {
        await using var rig = await CommitRig.StartAsync();
        var draftId = await rig.StageAsync("matter", RecordCreateHost.Pdf("a.pdf"), RecordCreateHost.Pdf("b.pdf"));
        rig.HoldFileSaves();

        var running = rig.RunAsync(new { draftId, payload = Matter() });
        await rig.FileSaveEntered.Task.WaitAsync(HangGuard); // the record exists; file 1's save is held
        rig.Clock.Advance(CommitRecordCreateTool.CommitDeadline + TimeSpan.FromSeconds(1)); // the deadline passes while it is in flight
        rig.ReleaseFileSaves();
        var result = JsonOf(await running.WaitAsync(HangGuard));

        IsError(result).Should().BeFalse(result.GetRawText());
        rig.Creates.Should().ContainSingle("the record stands");
        rig.Saves.Should().ContainSingle("the started save ran to its end (not cancelled by the deadline); file 2 never started");
        var warnings = Structured(result).GetProperty("warnings").EnumerateArray().Select(w => w.GetString()).ToList();
        warnings.Should().ContainSingle().Which.Should().Be("File 2 of 2 was not saved because creating the matter took too long. Add it from the matter record.");
        await rig.AssertDraftGoneAsync(draftId);
    }

    /// <summary>The child-records route's create of the same payload, as the same caller, over the same service (the comparison's other side).</summary>
    private static async Task RouteCreateAsync(CommitRig rig, string table, Dictionary<string, object?> payload)
    {
        var result = await ChildRecordEndpoints.CreateAsync(
            table, JsonSerializer.SerializeToElement(payload), rig.Host.World.Dataverse, rig.Host.World.Recording,
            rig.Host.DirectContext(), NullLogger<Program>.Instance, CancellationToken.None);
        result.Should().BeAssignableTo<IStatusCodeHttpResult>().Which.StatusCode.Should().Be(StatusCodes.Status201Created);
    }

    private static Dictionary<string, object?> Matter(string name = "Acme v. Widget") => new() { ["sprk_mattername"] = name };

    private static string Json(Dictionary<string, object?> fields) =>
        JsonSerializer.Serialize(fields.OrderBy(f => f.Key, StringComparer.Ordinal).ToDictionary(f => f.Key, f => f.Value));
}

/// <summary>
/// Task 026's world: <see cref="RecordCreateHost"/> with the app-only create recorded (and, once a record exists, its row placed in a file-save
/// world and readable as the caller), and each file save run by a fresh <see cref="StagedSaveRig"/> (the REAL StagedDocumentPersistService).
/// </summary>
internal sealed class CommitRig : IAsyncDisposable
{
    public const string EnvironmentUrl = "https://spaarkedev1.crm.dynamics.com";

    private readonly Dictionary<Guid, (string Table, string Title)> _created = [];

    private CommitRig(RecordCreateHost host) => Host = host;

    public RecordCreateHost Host { get; }

    public RecordDraftStore Drafts => Host.Services.GetRequiredService<RecordDraftStore>();

    public RecordDraftOwner Owner => RecordDraftOwner.TryCreate(RecordCreateHost.TenantId, RecordCreateHost.CallerOid.ToString("D"))!;

    /// <summary>The app-only creates of a matter or project, in order (the record's fields exactly as written).</summary>
    public List<(string Table, Guid Id, Dictionary<string, object?> Fields)> Creates { get; } = [];

    public int CreateAttempts => Volatile.Read(ref _createAttempts);

    private int _createAttempts;

    /// <summary>Signalled when a second app-only create is reached: two commits of one draft got past the claim.</summary>
    public TaskCompletionSource SecondCreateEntered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>When set, the app-only create throws it (the outcome is unknown).</summary>
    public Exception? CreateFault { get; set; }

    /// <summary>The number the platform gives a new record of a table (read back as the caller).</summary>
    public Dictionary<string, string> Numbers { get; } = new() { ["sprk_matter"] = "MAT-000001", ["sprk_project"] = "PRJ-000001" };

    /// <summary>Every save the tool asked for, as asked.</summary>
    public List<StagedDocumentSaveRequest> SaveRequests { get; } = [];

    /// <summary>The 1-based positions of the files whose save fails (the service's upload-failed answer).</summary>
    public HashSet<int> FailSaveOf { get; } = [];

    /// <summary>One rig per file that was saved through the real service.</summary>
    public List<StagedSaveRig> Saves { get; } = [];

    /// <summary>Signalled when the first file save is reached (the record exists by then).</summary>
    public TaskCompletionSource FileSaveEntered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>When set, the app-only create waits for its token to be cancelled (a Dataverse that never answers).</summary>
    public bool HoldCreateUntilCancelled { get; set; }

    /// <summary>Signalled when the app-only create is reached (the decision is made).</summary>
    public TaskCompletionSource CreateEntered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>The commit's clock: the deadline source is built on it, so a test passes the deadline with <c>Advance</c>, not by waiting.</summary>
    public FakeTimeProvider Clock { get; } = new();

    private TaskCompletionSource? _saveGate;

    /// <summary>Holds every file save until <see cref="ReleaseFileSaves"/> (no sleeps).</summary>
    public void HoldFileSaves() => _saveGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

    public void ReleaseFileSaves() => _saveGate!.TrySetResult();

    /// <summary>When set, the caller's first Dataverse read (during the decide) cancels it: the caller went away mid-decide.</summary>
    public CancellationTokenSource? CancelOnFirstCallerRead { get; set; }

    /// <summary>Puts an entry under the draft's key, as the commit would have left it.</summary>
    public Task SeedEntryAsync(string draftId, CommitRecordCreateTool.RetryEntry entry)
    {
        var http = Host.DirectContext();
        return Host.World.Cache.SetAsync(
            McpIdempotency.TenantOf(http), CommitRecordCreateTool.RetryResource, McpIdempotency.RetryIdOf(http, Guid.Parse(draftId).ToString("D")),
            McpIdempotency.CacheVersion, entry, McpIdempotency.RetryWindow);
    }

    /// <summary>A created record (readable as the caller) under the draft's key: a commit that finished, with its draft delete failed.</summary>
    public async Task SeedCreatedEntryAsync(string draftId, string recordType, string title)
    {
        var table = recordType == "matter" ? "sprk_matter" : "sprk_project";
        var recordId = Guid.NewGuid();
        _created[recordId] = (table, title);
        await SeedEntryAsync(draftId, new CommitRecordCreateTool.RetryEntry(
            CommitRecordCreateTool.DraftFingerprint(Guid.Parse(draftId).ToString("D")), recordType, recordId.ToString("D"), [], 0,
            OutcomeUnknown: false, IsPending: false, PayloadFingerprint: "seeded"));
    }

    public static async Task<CommitRig> StartAsync(RecordCreateHost.Doubles? world = null)
    {
        var rig = new CommitRig(await RecordCreateHost.StartAsync(world: world));
        rig.Host.World.AppOnly
            .Setup(a => a.UpdateRecordFieldsAsync(
                It.Is<string>(t => t == "sprk_matter" || t == "sprk_project"), It.IsAny<Guid>(), It.IsAny<Dictionary<string, object?>>(),
                It.IsAny<CancellationToken>(), It.IsAny<Guid?>()))
            .Callback<string, Guid, Dictionary<string, object?>, CancellationToken, Guid?>((table, id, fields, ct, _) =>
            {
                if (Interlocked.Increment(ref rig._createAttempts) == 2)
                {
                    rig.SecondCreateEntered.TrySetResult();
                }

                rig.CreateEntered.TrySetResult();
                ct.ThrowIfCancellationRequested(); // as the real writer does
                if (rig.HoldCreateUntilCancelled)
                {
                    return; // recorded below by nothing: the write never completes
                }

                if (rig.CreateFault is { } fault)
                {
                    throw fault;
                }

                rig.Creates.Add((table, id, new Dictionary<string, object?>(fields)));
                var nameColumn = table == "sprk_matter" ? "sprk_mattername" : "sprk_projectname";
                rig._created[id] = (table, fields.TryGetValue(nameColumn, out var name) ? name?.ToString() ?? string.Empty : string.Empty);
            })
            .Returns<string, Guid, Dictionary<string, object?>, CancellationToken, Guid?>(
                (_, _, _, ct, _) => rig.HoldCreateUntilCancelled ? Task.Delay(Timeout.Infinite, ct) : Task.CompletedTask);

        // The created record as the caller reads it back (number and title).
        rig.Host.World.Dataverse.GetOverride = path =>
        {
            if (rig.CancelOnFirstCallerRead is { } cancelling)
            {
                rig.CancelOnFirstCallerRead = null;
                cancelling.Cancel();
            }

            foreach (var (id, (table, title)) in rig._created)
            {
                var set = table == "sprk_matter" ? "sprk_matters" : "sprk_projects";
                if (path.StartsWith($"{set}({id:D})", StringComparison.OrdinalIgnoreCase))
                {
                    var prefix = table == "sprk_matter" ? "sprk_matter" : "sprk_project";
                    return new DataverseUserResponse
                    {
                        StatusCode = 200,
                        IsSuccess = true,
                        Body = JsonSerializer.SerializeToElement(new Dictionary<string, object?>
                        {
                            [$"{prefix}number"] = rig.Numbers[table],
                            [$"{prefix}name"] = title,
                            ["versionnumber"] = 1,
                        }),
                    };
                }
            }

            return null;
        };
        return rig;
    }

    /// <summary>Stages a draft as the caller with spaarke_create_record and returns its id.</summary>
    public async Task<string> StageAsync(string recordType, params object[] files)
    {
        var arguments = files.Length == 0
            ? (object)new { recordType, idempotencyKey = $"stage-{Guid.NewGuid():N}" }
            : new { recordType, files, idempotencyKey = $"stage-{Guid.NewGuid():N}" };
        var staged = JsonOf(await Host.RunCreateAsync(arguments));
        IsError(staged).Should().BeFalse(staged.GetRawText());
        return Structured(staged).GetProperty("draftId").GetString()!;
    }

    public async Task<RecordDraft?> ReadDraftAsync(string draftId) =>
        (await Drafts.GetAsync(Owner, draftId.Replace("-", string.Empty))).Value;

    public async Task AssertDraftGoneAsync(string draftId) =>
        JsonOf(await Host.RunGetAsync(draftId)).Let(r => Code(r).Should().Be(RecordDraftStore.NotFoundReasonCode, "the draft is deleted"));

    /// <param name="beforeClaim">Awaited after this press read the draft's key and before it claims it, so a test decides how two presses interleave.</param>
    public Task<CallToolResult> CommitAsync(string draftId, object payload, string key, HttpContext? http = null, Func<Task>? beforeClaim = null) =>
        RunAsync(
            new { draftId, payload, idempotencyKey = key }, http,
            cache: beforeClaim is null
                ? null
                : new HookedTenantCache(Host.World.Cache)
                {
                    BeforeSet = (resource, _) => resource == CommitRecordCreateTool.LockResource ? beforeClaim() : Task.CompletedTask,
                });

    public Task<CallToolResult> DiscardAsync(string draftId, HttpContext? http = null) =>
        RunAsync(new { draftId, action = CommitRecordCreateTool.DiscardAction }, http);

    public Task<CallToolResult> RunAsync(object arguments, HttpContext? http = null, CancellationToken ct = default, ITenantCache? cache = null)
    {
        var context = http ?? Host.DirectContext();
        return CommitRecordCreateTool.RunAsync(
            Args(arguments), context, cache ?? Host.World.Cache, Host.World.Recording, Drafts, SaveAsync, Host.World.Dataverse, EnvironmentUrl,
            Host.Services.GetRequiredService<ILogger<CommitRecordCreateTool>>(), ct, time: Clock);
    }

    /// <summary>
    /// One file save: recorded as asked, then run by a fresh <see cref="StagedSaveRig"/> whose world holds the new record (readable,
    /// AppendTo) as the rig's own caller. Its own caller tests (022) own the "as the caller" check; this pins the request the tool sends.
    /// </summary>
    private async Task<StagedDocumentSaveResult> SaveAsync(StagedDocumentSaveRequest request, HttpContext http, CancellationToken ct)
    {
        FileSaveEntered.TrySetResult();
        if (_saveGate is { } gate)
        {
            await gate.Task.WaitAsync(ct); // as the real service, a save ends with the token it is given
        }

        SaveRequests.Add(request);
        if (FailSaveOf.Contains(SaveRequests.Count))
        {
            return new StagedDocumentSaveResult(null, StagedDocumentSaveCodes.UploadFailed);
        }

        var files = new StagedSaveRig();
        files.World.Rows[(request.RecordTable, request.RecordId)] = new Entity(request.RecordTable, request.RecordId)
        {
            ["sprk_issecure"] = false,
            ["owningbusinessunit"] = new EntityReference("businessunit", Relocation.CustomerA1),
        };
        files.Probe.Grant(request.RecordTable + "s", request.RecordId, AccessRights.Read | AccessRights.Write | AccessRights.AppendTo);
        var result = await files.SaveAsync(
            request with { TenantId = StagedSaveRig.Tenant, CallerObjectId = Relocation.Creator }, files.Http(), ct);
        result.Saved.Should().BeTrue(result.WarningCode);
        Saves.Add(files);
        return result;
    }

    public ValueTask DisposeAsync() => Host.DisposeAsync();
}

internal static class CommitRigExtensions
{
    public static void Let<T>(this T value, Action<T> act) => act(value);
}
