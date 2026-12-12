using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Models.Office;
using Sprk.Bff.Api.Tests.Api.Office;
using Sprk.Bff.Api.Tests.Shared.Office;
using Sprk.Bff.Api.Tests.TestInfrastructure.SharedHost;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.OfficeVersionSave;

/// <summary>
/// D1 (spaarkeai-word-add-in-r1 task 025, owner re-scope 2026-09-17): a same-name Document CREATE used to land
/// on the SAME SPE item as an existing document (path-keyed <c>ConflictBehavior.Replace</c>), silently
/// overwriting its bytes, and then fail to create a SECOND <c>sprk_document</c> row on
/// <c>sprk_graphitemid_uk</c> — so the FIRST document's content was replaced by a save that itself errored.
/// This is the create-path residual task 047 left open (its own note §4: "Document creates: not changed...
/// Task 025's refuse-before-upload design removes both").
/// </summary>
/// <remarks>
/// <para><b>The fix.</b> The create path now passes <c>ConflictBehavior.Fail</c> by default: Graph refuses the
/// PUT atomically on a name collision — no bytes move, the existing item and its owning document are provably
/// untouched. The refusal is a typed, distinguishable <c>OFFICE_020</c> ProblemDetails (409), never a generic
/// 500 and never a success with silently different content (ADR-019). Two explicit retries are offered,
/// mirroring the shipped OBO two-option dialog WITHOUT a second collision-detection mechanism: "Keep both"
/// (<c>Document.AllowRename</c> — the server passes <c>ConflictBehavior.Rename</c>, Graph mints a non-colliding
/// name) and "Save as new version" (resubmit through the ALREADY-SHIPPED FR-11 version-save path using the
/// <c>existingDocumentId</c> this task's refusal resolves and returns). A collision that resolves to NO owning
/// document (an orphan left by an earlier attempt that uploaded successfully but failed before its Dataverse row
/// was written) is reclaimed automatically rather than refused — see
/// <see cref="OfficeSaveSpineIdempotencyTests.RetryAfterACreateSaveThatThrewMidway_WithTheSameKey_StartsANewAttempt"/>,
/// which pins this: without the reclaim, that scenario would be a PERMANENT lockout, not merely task 039's
/// transient-failure retry.</para>
/// <para>Module-boundary doubles only (ADR-038 §4): the real route, filters, <c>OfficeService</c>,
/// <c>OfficeStorageUploader</c>, <c>OfficeDocumentPersistence</c> over <see cref="OfficeVersionSaveWorld"/> — no
/// second in-memory model.</para>
/// </remarks>
[Trait("status", "repaired")]
public class OfficeCreateCollisionTests
    : SharedHostTest<OfficeVersionSaveSharedHost>, IClassFixture<OfficeVersionSaveSharedHost>
{
    // bff-test-host-sharing-r1 task 013: one host for the class; each test takes its own world (Fixture.UseWorld(..)) and the fixture
    // empties the caches between tests.
    public OfficeCreateCollisionTests(OfficeVersionSaveSharedHost fixture)
        : base(fixture)
    {
    }

    private const string SaveContainer = "b!test-office-save-drive";

    // FR-02 (task 014): REAL minimal .docx bytes — a bare PK signature now classifies CORRUPT, so every save
    // here would be refused with OFFICE_021 instead of reaching the OFFICE_020 collision this class is about.
    // The two refusals must stay distinguishable, which is why 014 took the next free code rather than 020.
    private static readonly byte[] B = MinimalDocx.Create("draft B");
    private static readonly byte[] A = MinimalDocx.Create("draft A");

    private static readonly SaveEntityReference Target = new() { EntityType = "matter", EntityId = Guid.NewGuid() };

    private static SaveRequest CreateSave(string fileName, byte[] bytes, bool allowRename = false) => new()
    {
        ContentType = SaveContentType.Document,
        TargetEntity = Target,
        Document = new DocumentMetadata { FileName = fileName, ContentBase64 = Convert.ToBase64String(bytes), AllowRename = allowRename },
    };

    private static SaveRequest VersionSaveOf(Guid existingDocumentId, byte[] bytes, string fileName = "Brief.docx") => new()
    {
        ContentType = SaveContentType.Document,
        TargetEntity = Target,
        Document = new DocumentMetadata
        {
            FileName = fileName,
            ContentBase64 = Convert.ToBase64String(bytes),
            IsNewVersion = true,
            ExistingDocumentId = existingDocumentId,
        },
    };

    private static async Task<SaveResponse> BodyOf(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<SaveResponse>())!;

    /// <summary>The immediate 202 <see cref="SaveResponse"/> carries no <c>Artifact</c> — it is written onto
    /// the JOB record (<c>OfficeService.DocumentResult</c>), not the initial response. Mirrors the established
    /// <c>JobOf</c> idiom in <c>OfficeImmutableSaveFileSafetyTests</c>: poll the job status to read the created
    /// document's id back. Takes the ALREADY-READ <see cref="SaveResponse"/> body (not the raw
    /// <see cref="HttpResponseMessage"/>) because an <c>HttpContent</c> stream can only be read once.</summary>
    private static async Task<Guid> CreatedDocumentIdAsync(HttpClient client, SaveResponse saved)
    {
        var jobResponse = await client.GetAsync($"/api/office/jobs/{saved.JobId}");
        jobResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        var job = (await jobResponse.Content.ReadFromJsonAsync<JobStatusResponse>())!;
        job.Status.Should().Be(JobStatus.Completed, "the create's job completes synchronously in this fixture");
        return job.Result!.Artifact!.Id;
    }

    /// <summary>The string- and boolean-valued top-level properties of a ProblemDetails error body (errorCode,
    /// fileName, existingDocumentId — Guid serializes as a string; canSaveAsVersion and retryable as
    /// <c>"true"</c>/<c>"false"</c>). A null-valued extension is absent from the result, which is what the
    /// "withheld" assertions rely on. Mirrors the established <c>ReadProblemAsync</c> idiom in
    /// <c>OfficeQuickCreateContractTests</c> / <c>OfficeSaveSpineIdempotencyTests</c>.</summary>
    private static async Task<Dictionary<string, string?>> ReadProblemAsync(HttpResponseMessage response)
    {
        using var stream = await response.Content.ReadAsStreamAsync();
        using var document = await JsonDocument.ParseAsync(stream);
        return document.RootElement.EnumerateObject()
            .Where(property => property.Value.ValueKind is JsonValueKind.String or JsonValueKind.True or JsonValueKind.False)
            .ToDictionary(
                property => property.Name,
                property => property.Value.ValueKind == JsonValueKind.String
                    ? property.Value.GetString()
                    : property.Value.GetBoolean() ? "true" : "false");
    }

    private static OfficeVersionSaveWorld.SpeItem TheItemNamed(OfficeVersionSaveWorld world, string fileName) =>
        world.SpeItems.Values.Should().ContainSingle(i => i.DriveId == SaveContainer && i.Name == fileName).Subject;

    // ── (a) The existing file's bytes and version are provably unchanged across a colliding save ──────────

    [Fact]
    public async Task ColliderCreateSave_UnderAnExistingDocumentsName_RefusesBeforeAnyBytesMove_LeavingItsFileAndVersionUnchanged()
    {
        var world = new OfficeVersionSaveWorld();
        Fixture.UseWorld(world);
        var client = Fixture.CreateClient();

        var first = await client.PostAsJsonAsync("/api/office/save", CreateSave("Brief.docx", B));
        first.StatusCode.Should().Be(HttpStatusCode.Accepted, "precondition: the first save establishes the document");
        var firstDocumentId = await CreatedDocumentIdAsync(client, await BodyOf(first));

        var collision = await client.PostAsJsonAsync("/api/office/save", CreateSave("Brief.docx", A));

        collision.StatusCode.Should().Be(HttpStatusCode.Conflict,
            "a same-name create is refused before any bytes move, never a success with different content (ADR-019)");
        var problem = await ReadProblemAsync(collision);
        problem.Should().ContainKey("errorCode").WhoseValue.Should().Be("OFFICE_020");
        problem.Should().ContainKey("fileName").WhoseValue.Should().Be("Brief.docx");
        problem.Should().ContainKey("existingDocumentId").WhoseValue.Should().Be(firstDocumentId.ToString("D"),
            "the pane needs this id to offer \"Save as new version\" as a direct retry");

        // The existing file's bytes AND version are provably unchanged.
        var item = TheItemNamed(world, "Brief.docx");
        item.Versions.Should().ContainSingle("the collision never added a version, let alone replaced the content");
        MinimalDocx.ReadBodyText(item.Versions[0])
            .Should().Be("draft B", "the existing item still holds exactly what the first save wrote");
        world.UploadSmallCalls.Should().Be(1, "the colliding attempt never reached a second successful upload");
        world.CollisionRefusals.Should().Be(1);
    }

    // ── (b) create B -> A -> B never corrupts or loses B (task 047's addendum) ─────────────────────────────

    [Fact]
    public async Task ThreeCreatesOfBThenAThenB_UnderTheSameNameAndTarget_NeverCorruptsOrLosesB()
    {
        // Task 047 §4 / this task's addendum: before the fix, the second create (A) silently overwrote the
        // first document's (B's) file in place (Replace, path-keyed) and then failed inserting a second row on
        // sprk_graphitemid_uk — so B's OWN file held A while the create that caused it errored. The third
        // create (B again) then found the first save's Completed job under its own (content-aware) key and was
        // answered "Duplicate" — which, after the corruption, was a LIE: SPE held A, not B. Task 025 removes the
        // corruption at its source: the second create (A) now refuses outright, so SPE never stops holding B,
        // and the third create's "Duplicate" answer is correct because it is true.
        var world = new OfficeVersionSaveWorld();
        Fixture.UseWorld(world);
        var client = Fixture.CreateClient();

        var createB = await client.PostAsJsonAsync("/api/office/save", CreateSave("Brief.docx", B));
        createB.StatusCode.Should().Be(HttpStatusCode.Accepted);
        var createBBody = await BodyOf(createB);
        var documentId = await CreatedDocumentIdAsync(client, createBBody);

        var createA = await client.PostAsJsonAsync("/api/office/save", CreateSave("Brief.docx", A));
        createA.StatusCode.Should().Be(HttpStatusCode.Conflict, "A collides with B's name — refused, not written over B");
        (await ReadProblemAsync(createA)).Should().ContainKey("existingDocumentId").WhoseValue.Should().Be(documentId.ToString("D"));

        var createBAgain = await client.PostAsJsonAsync("/api/office/save", CreateSave("Brief.docx", B));

        createBAgain.StatusCode.Should().Be(HttpStatusCode.OK, "the document already truthfully holds these exact bytes");
        var thirdBody = await BodyOf(createBAgain);
        thirdBody.Duplicate.Should().BeTrue();
        thirdBody.JobId.Should().Be(createBBody.JobId, "answered with the save that actually wrote these bytes");

        // The end state: exactly ONE document, ONE SPE item, ONE version — B, never A, never a second row.
        world.Documents.Should().HaveCount(1, "A's create never inserted a second row (the sprk_graphitemid_uk defect is moot: it never got that far)");
        var item = TheItemNamed(world, "Brief.docx");
        item.Versions.Should().ContainSingle("neither the refused A nor the truthful duplicate B wrote anything new");
        MinimalDocx.ReadBodyText(item.Versions[0])
            .Should().Be("draft B", "SPE ends exactly where the user left it — holding B, never silently corrupted to A");
        world.Jobs.Should().HaveCount(2, "B's job (Completed) and A's job (Failed) — the third save's Duplicate answer creates no new job");
    }

    // ── (c) dismissing the choice writes nothing and creates no sprk_document row ──────────────────────────

    [Fact]
    public async Task CollisionChoice_WhenTheUserDismissesItInsteadOfRetrying_HasWrittenNothingAndCreatedNoDocumentRow()
    {
        // "Dismissing" is a client-only act (the pane simply does not send another request) — there is nothing
        // server-side to undo. This test pins that the refusal ITSELF is already the complete, safe end state:
        // no bytes, no row, no lingering half-written anything for a dismiss to have to clean up.
        var world = new OfficeVersionSaveWorld();
        Fixture.UseWorld(world);
        var client = Fixture.CreateClient();

        (await client.PostAsJsonAsync("/api/office/save", CreateSave("Brief.docx", B)))
            .StatusCode.Should().Be(HttpStatusCode.Accepted);
        var beforeDismiss = (
            DocumentCreates: world.DocumentCreates,
            Documents: world.Documents.Count,
            Uploads: world.UploadSmallCalls,
            Finalizations: world.FinalizationPayloads.Count);

        var collision = await client.PostAsJsonAsync("/api/office/save", CreateSave("Brief.docx", A));
        collision.StatusCode.Should().Be(HttpStatusCode.Conflict);

        // Simulating "dismiss": the test sends nothing further. The invariant is what the refusal alone did —
        // compared against the state AFTER the first (legitimate) save, so that save's own finalization job
        // is not mistaken for something the collision produced.
        world.DocumentCreates.Should().Be(beforeDismiss.DocumentCreates, "the collision created no sprk_document row");
        world.Documents.Should().HaveCount(beforeDismiss.Documents, "still exactly the one document from the first save");
        world.UploadSmallCalls.Should().Be(beforeDismiss.Uploads, "the collision performed no successful upload");
        world.DeletedItemIds.Should().BeEmpty("nothing was uploaded for a dismiss to need cleaning up");
        world.FinalizationPayloads.Should().HaveCount(beforeDismiss.Finalizations, "no NEW finalization job was queued for the refused save");
    }

    // ── The two-option retries: both mirror the shipped semantics without a second write mechanism ─────────

    [Fact]
    public async Task CollisionRetry_KeepBothWithAllowRename_UploadsUnderAGraphChosenName_AndLeavesTheOriginalUntouched()
    {
        var world = new OfficeVersionSaveWorld();
        Fixture.UseWorld(world);
        var client = Fixture.CreateClient();

        (await client.PostAsJsonAsync("/api/office/save", CreateSave("Brief.docx", B)))
            .StatusCode.Should().Be(HttpStatusCode.Accepted);
        (await client.PostAsJsonAsync("/api/office/save", CreateSave("Brief.docx", A)))
            .StatusCode.Should().Be(HttpStatusCode.Conflict, "precondition: the plain retry still collides");

        var keepBoth = await client.PostAsJsonAsync("/api/office/save", CreateSave("Brief.docx", A, allowRename: true));

        keepBoth.StatusCode.Should().Be(HttpStatusCode.Accepted, "\"Keep both\" asks the server to rename instead of refusing");
        world.Documents.Should().HaveCount(2, "a genuinely new row for the renamed upload");
        var renamedItem = world.SpeItems.Values.Should().ContainSingle(i => i.DriveId == SaveContainer && i.Name != "Brief.docx").Subject;
        renamedItem.Name.Should().StartWith("Brief (", "Graph's own auto-rename shape, mirrored by the fixture");
        MinimalDocx.ReadBodyText(renamedItem.Versions.Should().ContainSingle().Subject).Should().Be("draft A");

        // The Dataverse row stores the file's ACTUAL (renamed) name, not the one that was merely requested.
        var renamedDocument = world.Documents.Values.Single(d => d.ItemId == renamedItem.Id);
        renamedDocument.FileName.Should().Be(renamedItem.Name);

        // The original is provably untouched throughout.
        var original = TheItemNamed(world, "Brief.docx");
        MinimalDocx.ReadBodyText(original.Versions.Should().ContainSingle().Subject).Should().Be("draft B");
    }

    [Fact]
    public async Task CollisionRetry_SaveAsNewVersionOfTheResolvedExistingDocument_WritesANewVersion_NeverASecondRow()
    {
        var world = new OfficeVersionSaveWorld();
        Fixture.UseWorld(world);
        var client = Fixture.CreateClient();

        var created = await client.PostAsJsonAsync("/api/office/save", CreateSave("Brief.docx", B));
        created.StatusCode.Should().Be(HttpStatusCode.Accepted, "precondition");
        var documentId = await CreatedDocumentIdAsync(client, await BodyOf(created));
        var collision = await client.PostAsJsonAsync("/api/office/save", CreateSave("Brief.docx", A));
        collision.StatusCode.Should().Be(HttpStatusCode.Conflict, "precondition");
        var resolvedId = Guid.Parse((await ReadProblemAsync(collision))["existingDocumentId"]!);
        resolvedId.Should().Be(documentId, "precondition: the refusal resolved the correct existing document");

        // The version-save authorization filter (OfficeVersionSaveAuthorizationFilter) checks the caller's
        // rights on the target document — a right the create path itself never records in this fixture (only
        // the SeedDocument test helper does). Granted explicitly here, mirroring
        // OfficeSaveAsNewDocumentLinkGraduateTests' own "the caller holds the same rights on their new
        // document" precedent — this is a TEST-FIXTURE fact about the caller's real Dataverse access, not
        // something task 025's server code grants.
        world.AccessByDocumentId[resolvedId] = AccessRights.Read | AccessRights.Write;

        // "Save as new version": the pane resubmits through the ALREADY-SHIPPED FR-11 version-save path.
        var saveAsVersion = await client.PostAsJsonAsync("/api/office/save", VersionSaveOf(resolvedId, A));

        saveAsVersion.StatusCode.Should().Be(HttpStatusCode.Accepted);
        world.Documents.Should().HaveCount(1, "a version save never creates a second row — the invariant this retry depends on");
        var item = TheItemNamed(world, "Brief.docx");
        item.Versions.Should().HaveCount(2, "the version write is item-keyed (ReplaceFileContentAsUserAsync), not a second path-keyed upload");
        MinimalDocx.ReadBodyText(item.Versions[^1])
            .Should().Be("draft A", "the version save's content is what the user actually chose to keep");
        world.ReplaceCalls.Should().Be(1, "the version write went through the item-keyed path, never a second create upload");
    }

    // ── Task 055 (#1005 / ISS-006): the refusal must NAME its target, and must not offer a retry that ──
    // ── would write into a document filed somewhere other than where the caller is filing.            ──
    //
    // The live defect, 2026-09-18: Word's default upload name is "Untitled Document.docx"
    // (WordAdapter.getSubject() falls back to it when the Title property is blank, which is the norm), and
    // containers are BUSINESS-UNIT scoped with a flat root — so that one name is a single shared slot for an
    // entire business unit. A collision resolved an UNRELATED orphan row, the pane offered "Save as new
    // version" against its opaque GUID without naming it, and the version path (correctly, per task 023
    // D-4/D-5) sends no targetEntity. A patent report was written as a version of a stranger's document,
    // profiled and RAG-indexed under it, while the matter the user selected received nothing.

    [Fact]
    public async Task Collision_WhenTheCallerCanReadTheCollidingDocument_NamesIt_SoTheyCanSeeWhatTheyWouldWriteInto()
    {
        var world = new OfficeVersionSaveWorld();
        // Seeded rather than created through a save: the create path records no sprk_documentname distinct
        // from the filename and no association, and BOTH are what this refusal must report.
        var (existingId, _) = world.SeedDocument(
            SaveContainer, "Brief.docx", B,
            documentName: "Examiner Report — Canadian Application",
            matterId: Target.EntityId);
        Fixture.UseWorld(world);
        var client = Fixture.CreateClient();

        var collision = await client.PostAsJsonAsync("/api/office/save", CreateSave("Brief.docx", A));

        collision.StatusCode.Should().Be(HttpStatusCode.Conflict);
        var problem = await ReadProblemAsync(collision);
        problem.Should().ContainKey("existingDocumentName").WhoseValue.Should().Be(
            "Examiner Report — Canadian Application",
            "an opaque GUID cannot tell a user the target is not their document — the name is what makes declining possible");
        problem.Should().ContainKey("existingDocumentId").WhoseValue.Should().Be(existingId.ToString("D"),
            "the document IS filed to the record the caller is filing to, so the version retry is legitimate here");
        // Task 088 (AC6): the version retry is now a FLAG, not the id's presence — and here it is offered.
        problem.Should().ContainKey("canSaveAsVersion").WhoseValue.Should().Be("true",
            "readable AND filed to the target record: today's behaviour — Keep both, Save as new version, plus Open");
    }

    [Fact]
    public async Task Collision_WhenTheCallerCannotReadTheCollidingDocument_WithholdsItsNameAndItsId()
    {
        // Task 055 escalation trigger (b): a name plus the record it is filed to IS the description of a
        // document — materially more disclosive than an opaque id. A caller with no rights on it learns only
        // that the NAME is taken. The id goes too: without Write they would be refused the retry by
        // OfficeVersionSaveAuthorizationFilter anyway, so withholding it removes a disclosure and costs
        // nothing. The pane then renders the already-shipped "Keep both only" state.
        var world = new OfficeVersionSaveWorld();
        var (existingId, _) = world.SeedDocument(
            SaveContainer, "Brief.docx", B,
            rights: AccessRights.None,
            documentName: "Project Falcon — Termination Letter",
            matterId: Target.EntityId);
        Fixture.UseWorld(world);
        var client = Fixture.CreateClient();

        var collision = await client.PostAsJsonAsync("/api/office/save", CreateSave("Brief.docx", A));

        collision.StatusCode.Should().Be(HttpStatusCode.Conflict, "the refusal itself is unchanged — only what it reveals");
        var problem = await ReadProblemAsync(collision);
        problem.Should().ContainKey("fileName").WhoseValue.Should().Be("Brief.docx",
            "that the name is taken is unavoidable — it is what the refusal MEANS");
        problem.Should().NotContainKey("existingDocumentName",
            "naming a document the caller cannot read discloses its subject to someone with no rights on it");
        problem.Should().NotContainKey("existingDocumentId",
            "the id is withheld in the same breath, so the pane falls back to \"Keep both\" only");
        // Task 088 (AC7): exactly the pre-088 payload — the new flag is not written at all, so it can neither
        // offer a version retry nor reveal, by its presence, that an identity was resolved and then withheld.
        problem.Should().NotContainKey("canSaveAsVersion",
            "a caller who cannot read the other document gets exactly the payload it got before task 088");
        world.AccessChecks.Should().Contain(existingId.ToString("D"),
            "the gate must actually evaluate the caller's rights — a withheld field that was never checked "
            + "would pass this test today and leak the moment the seeding changed");
    }

    [Fact]
    public async Task Collision_WhenTheCallerCannotReadADocumentFiledElsewhere_WithholdsItsIdentityAndOffersNoVersionRetry()
    {
        // Task 088 (AC7, the newly-reachable half). Before task 088 a document filed to ANOTHER record never had
        // its identity on the refusal at all, so the Read gate was never consulted for it. Task 088 carries the
        // identity on every owned collision — so this is the case the gate must now catch: an unreadable
        // document on someone else's matter must still yield nothing but "the name is taken".
        var world = new OfficeVersionSaveWorld();
        var (existingId, _) = world.SeedDocument(
            SaveContainer, "Brief.docx", B,
            rights: AccessRights.None,
            documentName: "Board Minutes — Confidential",
            matterId: Guid.NewGuid());
        Fixture.UseWorld(world);
        var client = Fixture.CreateClient();

        var collision = await client.PostAsJsonAsync("/api/office/save", CreateSave("Brief.docx", A));

        collision.StatusCode.Should().Be(HttpStatusCode.Conflict);
        var problem = await ReadProblemAsync(collision);
        problem.Should().ContainKey("errorCode").WhoseValue.Should().Be("OFFICE_020");
        problem.Should().NotContainKey("existingDocumentId", "the caller holds no Read on that document");
        problem.Should().NotContainKey("existingDocumentName", "naming it would describe a document the caller cannot see");
        problem.Should().NotContainKey("canSaveAsVersion", "the payload is exactly the pre-088 \"name is taken\" shape");
        world.AccessChecks.Should().Contain(existingId.ToString("D"),
            "withheld because the gate evaluated the caller's rights and found none — not because nothing asked");
    }

    [Fact]
    public async Task Collision_WhenTheReadableCollidingDocumentIsFiledToADifferentRecord_IdentifiesItForOpen_ButOffersNoVersionRetry()
    {
        // THE #1005 CASE. The colliding document belongs to a different matter than the one the caller
        // selected. Offering "Save as new version" here is what wrote a patent report onto a stranger's row:
        // the version path sends no targetEntity, so the caller's selection is silently discarded and the
        // bytes land wherever the COLLIDING document happens to be filed.
        //
        // Not offering the retry is the fix, and it is deliberately NOT "re-associate the document to the
        // caller's record" — that would re-file another user's document onto the caller's matter, which is
        // worse than the defect and crosses the boundary task 023 D-4/D-5 drew (escalation trigger (a)).
        //
        // Task 088 (UAT-5, AC5) — HOW the retry is withheld changed, the invariant did not. Task 055 withheld the
        // document's IDENTITY, because the id's presence was the pane's retry signal; that also left the user no
        // way to reach the file that owns the name. The retry is now the separate canSaveAsVersion flag (false
        // here), and a caller who CAN read the document gets its id and name so the pane can offer "Open".
        // The #1005 guarantee is pinned by the flag below and by the pane suite (SaveFlowCollision.test.tsx),
        // which offers "Save as new version" from the flag alone, never from the id.
        var world = new OfficeVersionSaveWorld();
        var someoneElsesMatter = Guid.NewGuid();
        var (existingId, _) = world.SeedDocument(
            SaveContainer, "Brief.docx", B,
            documentName: "Unrelated Matter — Draft",
            matterId: someoneElsesMatter);
        Fixture.UseWorld(world);
        var client = Fixture.CreateClient();

        var collision = await client.PostAsJsonAsync("/api/office/save", CreateSave("Brief.docx", A));

        collision.StatusCode.Should().Be(HttpStatusCode.Conflict);
        var problem = await ReadProblemAsync(collision);
        problem.Should().ContainKey("canSaveAsVersion").WhoseValue.Should().Be("false",
            "a version retry against a document filed elsewhere silently discards the caller's chosen record");
        problem.Should().ContainKey("existingDocumentId").WhoseValue.Should().Be(existingId.ToString("D"),
            "the caller can read it, so the pane may offer to open it (UAT-5)");
        problem.Should().ContainKey("existingDocumentName").WhoseValue.Should().Be("Unrelated Matter — Draft",
            "the pane names what \"Open\" would open, so the user knows which file holds the name");
        world.AccessChecks.Should().Contain(existingId.ToString("D"),
            "the identity reached the wire only after the Read gate evaluated the caller's rights on it");
        world.Documents.Should().ContainSingle("the refusal wrote nothing, and nothing was re-associated");
    }
}
