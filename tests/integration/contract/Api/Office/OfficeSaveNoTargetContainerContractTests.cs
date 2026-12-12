using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using FluentAssertions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Infrastructure.Graph;
using Sprk.Bff.Api.Models;
using Sprk.Bff.Api.Models.Office;
using Xunit;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Sprk.Bff.Api.Tests.TestInfrastructure.SharedHost;

namespace Sprk.Bff.Api.Tests.Api.Office;

/// <summary>
/// spaarkeai-word-add-in-r1 task 065 — finding <b>F4</b>: <c>POST /api/office/save</c> treats the
/// association as optional, so a request with no <c>TargetEntity</c> passes <c>EntityAccessFilter</c>
/// untouched (<c>EntityAccessFilter.cs</c>: an absent target calls <c>next()</c>) and the content lands
/// in a container no per-record check ever guarded. Upload and row-create are app-only, and
/// <c>TriggerAiProcessing</c> / <c>RagIndex</c> both default <see langword="true"/>.
/// </summary>
/// <remarks>
/// <para><b>What this file proves, and what it deliberately does NOT.</b> §1 is the REPRODUCE-FIRST
/// evidence for F4: it demonstrates, on shipped code, that a no-target save is accepted, that no
/// resource-authorization question is asked anywhere in the path, and that the bytes land in the
/// tenant-wide <c>EmailProcessing:DefaultContainerId</c> with AI processing requested. Those tests
/// stay GREEN after task 065's change, because <b>task 065 did not close F4</b> — closing it means
/// requiring <c>TargetEntity</c>, which the task ESCALATED rather than shipped
/// (<c>notes/065-require-target-entity.md</c> §"Escalation"). They are the harness whoever lands the
/// requirement will invert.</para>
///
/// <para>§2 is what task 065 DID ship: the record-less branch no longer resolves the tenant-wide
/// default FIRST. It asks <c>RecordContainerResolver.ResolveForActingUserAsync</c> — task 076's
/// owner-sanctioned answer for content created before its owning record exists — and uses the
/// configured default only when that cannot answer. That is a NARROWING of where unassociated content
/// lands (per-business-unit rather than per-tenant), not an authorization gate.</para>
///
/// <para><b>Non-regression is the point of the pair.</b> Almost every save the spine's test corpus
/// posts carries no target, and neither does any Word ribbon quick-save, any FR-11 version save, or
/// any pane save with no "Related to" selected. A change to this branch that fails closed on an
/// unresolvable caller would take all of that with it — so the configured-default fallback is
/// retained, and it is pinned by §1's container assertion, which runs under the base fixture's own
/// caller <c>oid</c> (<c>"test-user-oid"</c> — not a GUID, therefore not a Dataverse user).</para>
///
/// <para>ADR-038: KEEP path <c>tests/integration/contract/**</c>. The doubles are module boundaries only
/// — <see cref="CallerRecordAccessProbe"/> (its <c>virtual</c> method is the designated seam),
/// <see cref="SpeFileStore"/> (the ADR-007 facade) and <see cref="IDataverseService"/>. No
/// <c>Mock&lt;HttpMessageHandler&gt;</c>, no DI-registration assertion, no ctor null-check.</para>
/// </remarks>
[Trait("Category", "OfficeSaveNoTargetContainer")]
public class OfficeSaveNoTargetContainerContractTests
    : SharedHostTest<NoTargetSaveFactory>, IClassFixture<NoTargetSaveFactory>
{
    // bff-test-host-sharing-r1 task 024: one host for the class. Each test states its caller (and, where it needs them, the target
    // rows and the live-shaped securable registry) with Fixture.UseCaller before its first request; the fixture resets the recorders,
    // the Dataverse double and the caches before every test.
    public OfficeSaveNoTargetContainerContractTests(NoTargetSaveFactory fixture)
        : base(fixture)
    {
    }

    /// <summary>The tenant-wide default the base fixture configures (<c>EmailProcessing:DefaultContainerId</c>).</summary>
    private const string TenantDefaultContainer = "b!test-office-save-drive";

    // ─────────────────────────────────────────────────────────────────────────────
    // §1 REPRODUCE-FIRST — F4, on shipped code. These stay green after task 065.
    // ─────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// THE reproduction. A save naming no target is ACCEPTED, and no resource-authorization question is
    /// asked about anything, by anyone, anywhere in the path.
    /// </summary>
    /// <remarks>
    /// The probe is the single primitive behind every per-record check on this route
    /// (<c>EntityAccessFilter</c>, <c>TodoSourceAccessFilter</c>, <c>QuickCreateSourceAccessFilter</c>),
    /// so "the probe was never consulted" is the direct statement of "no resource authorization ran" —
    /// not a proxy for it. <c>OfficeVersionSaveAuthorizationFilter</c> is the one other resource gate on
    /// this route and it is scoped to version saves; this body is not one, asserted by the absence of
    /// <c>document.existingDocumentId</c>.
    /// </remarks>
    [Fact]
    public async Task PostOfficeSave_WithNoTargetEntity_IsAccepted_AndNoResourceAuthorizationRuns()
    {
        Fixture.UseCaller(NoTargetSaveFactory.CallerOid.NonResolvable);
        using var client = Fixture.CreateClient();

        var response = await client.PostAsJsonAsync("/api/office/save", DocumentSaveWithNoTarget());

        response.StatusCode.Should().BeOneOf(
            [HttpStatusCode.Accepted, HttpStatusCode.OK],
            "F4's premise: association is optional, so the request is accepted rather than refused");

        Fixture.ProbedRecords.Should().BeEmpty(
            "this is the finding. CallerRecordAccessProbe is the one primitive every per-record check on "
            + "this route goes through, so an empty recording means NO resource authorization ran at all — "
            + "not 'a weaker check ran'. The upload and the sprk_document create that follow are both "
            + "app-only");
    }

    /// <summary>
    /// The unauthorized bytes land in the tenant-wide default container — and this assertion is ALSO
    /// the non-regression pin for task 065's narrowing, because this caller's <c>oid</c> is not a GUID
    /// and therefore cannot resolve to a Dataverse user.
    /// </summary>
    /// <remarks>
    /// This is the case the existing save-spine suites are overwhelmingly in. If the record-less branch
    /// is ever changed to THROW when the acting user cannot be resolved, this test goes red first and
    /// names the reason.
    /// </remarks>
    [Fact]
    public async Task PostOfficeSave_WithNoTargetEntity_AndAnUnresolvableCaller_StillLandsInTheConfiguredDefaultContainer()
    {
        Fixture.UseCaller(NoTargetSaveFactory.CallerOid.NonResolvable);
        using var client = Fixture.CreateClient();

        await client.PostAsJsonAsync("/api/office/save", DocumentSaveWithNoTarget());

        Fixture.UploadedToContainers.Should().Contain(TenantDefaultContainer,
            "with no record to derive from and a caller who resolves to no Dataverse user, the configured "
            + "tenant default is the only remaining answer — and it must stay the answer, because the "
            + "entire save-spine corpus and every Word ribbon quick-save are in exactly this shape");
    }

    /// <summary>
    /// The content that reached an unauthorized container is then profiled and RAG-indexed, because both
    /// flags default true and nothing on the no-target path reconsiders them.
    /// </summary>
    /// <remarks>
    /// The indexing itself is the background finalization worker's, so what is asserted here is the
    /// instruction that reaches it: the <c>ProcessingJob</c> payload the save writes. Asserting the
    /// model defaults as well keeps the claim honest in both halves — a caller who says nothing gets
    /// AI processing, and the job row records that it was requested.
    /// </remarks>
    [Fact]
    public async Task PostOfficeSave_WithNoTargetEntity_RequestsAiProcessingAndRagIndexingByDefault()
    {
        new SaveRequest { ContentType = SaveContentType.Document }.TriggerAiProcessing
            .Should().BeTrue("SaveRequest.TriggerAiProcessing defaults true");
        new AiProcessingOptionsRequest().RagIndex
            .Should().BeTrue("AiProcessingOptionsRequest.RagIndex defaults true");

        Fixture.UseCaller(NoTargetSaveFactory.CallerOid.NonResolvable);
        using var client = Fixture.CreateClient();

        await client.PostAsJsonAsync("/api/office/save", DocumentSaveWithNoTarget());

        Fixture.JobPayloads.Should().Contain(p => p.Contains("\"TriggerAiProcessing\":true"),
            "the ProcessingJob payload is what the finalization worker reads, so this is the instruction "
            + "that actually carries AI processing + RAG indexing forward for content no per-record check "
            + "ever guarded");

        Fixture.JobPayloads.Should().Contain(
            p => p.Contains("\"TargetEntity\":null") && p.Contains($"\"ContainerId\":\"{TenantDefaultContainer}\""),
            "F4 in one row: a Dataverse ProcessingJob that records, in its own payload, that unassociated "
            + "content was routed to the tenant-wide container and queued for AI processing");
    }

    // ─────────────────────────────────────────────────────────────────────────────
    // §2 WHAT TASK 065 SHIPPED — the record-less branch narrows before it defaults.
    // ─────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// A resolvable caller's record-less save lands in THEIR business unit's container, not the
    /// tenant-wide default.
    /// </summary>
    /// <remarks>
    /// The resolver is real and <c>sealed</c>; only its Dataverse boundary is arranged, through the
    /// shared <c>TestActingUserBusinessUnit</c> whose matchers pin the actual derivation
    /// (<c>systemuser</c> filtered on <c>azureactivedirectoryobjectid</c> → that user's
    /// <c>businessunit</c> → <c>sprk_containerid</c>). A production regression that looked the user up by
    /// a different column would stop matching and fail this test rather than pass it.
    /// </remarks>
    [Fact]
    public async Task PostOfficeSave_WithNoTargetEntity_AndAResolvableCaller_LandsInThatCallersBusinessUnitContainer()
    {
        Fixture.UseCaller(NoTargetSaveFactory.CallerOid.Resolvable);
        using var client = Fixture.CreateClient();

        await client.PostAsJsonAsync("/api/office/save", DocumentSaveWithNoTarget());

        Fixture.UploadedToContainers.Should().Contain(TestActingUserBusinessUnit.ContainerId,
            "task 076's ResolveForActingUserAsync is the owner-sanctioned answer for content created "
            + "before its owning record exists — the Word ribbon quick-save's exact shape");
        Fixture.UploadedToContainers.Should().NotContain(TenantDefaultContainer,
            "the tenant-wide default is the LAST resort, not the first answer; reaching it when the "
            + "acting user's business unit has a container stamped is the behaviour task 065 removed");
    }

    /// <summary>
    /// A resolvable caller whose business unit has NO container stamped still saves — via the configured
    /// default.
    /// </summary>
    /// <remarks>
    /// An unstamped business unit is a legitimate and common state (3 of 6 live units, verified
    /// 2026-08-27 by unified-access-control-r2), so it must not be an outage. This is the second of the
    /// two fallback routes, and it is distinct from the unresolvable-caller route above: that one throws
    /// inside the resolver, this one returns an empty decision.
    /// </remarks>
    [Fact]
    public async Task PostOfficeSave_WithNoTargetEntity_WhenTheCallersBusinessUnitHasNoContainer_FallsBackToTheConfiguredDefault()
    {
        Fixture.UseCaller(NoTargetSaveFactory.CallerOid.ResolvableWithNoContainer);
        using var client = Fixture.CreateClient();

        await client.PostAsJsonAsync("/api/office/save", DocumentSaveWithNoTarget());

        Fixture.UploadedToContainers.Should().Contain(TenantDefaultContainer,
            "a business unit with no sprk_containerid is a configuration state, not an error — refusing "
            + "here would make an unstamped business unit a save outage for everyone in it");
    }

    /// <summary>
    /// The narrowing must not reach a save that HAS a target: that container comes from the record the
    /// caller was authorized against, and nothing else may displace it.
    /// </summary>
    /// <remarks>
    /// This is the assertion that stops task 065's change from becoming the isolation failure
    /// <c>RecordContainerResolver.ResolveForRecordAsync</c>'s own remarks warn about — users sit in the
    /// Operations subtree while secure records are owned in Secure Record, so acting-user resolution
    /// applied to a RECORD would write a secure record's content into the general Operations container.
    /// The narrowing is confined to the branch where no record exists, and this pins that confinement.
    /// </remarks>
    [Fact]
    public async Task PostOfficeSave_WithATargetEntity_DoesNotConsultTheActingUsersBusinessUnit()
    {
        var matterId = Guid.Parse("6f6f6f6f-0000-0000-0000-00000000000b");
        Fixture.UseCaller(NoTargetSaveFactory.CallerOid.Resolvable);
        using var client = Fixture.CreateClient();

        await client.PostAsJsonAsync("/api/office/save", DocumentSaveTargeting("matter", matterId));

        Fixture.ProbedRecords.Should().Contain(("sprk_matters", matterId),
            "a named target is still authorized against its own collection — the association gate is "
            + "untouched by this task");
        Fixture.UploadedToContainers.Should().NotContain(TestActingUserBusinessUnit.ContainerId,
            "when a record exists the container follows the RECORD. Letting the uploader's business unit "
            + "win here is exactly the isolation failure unified-access-control-r2 closed");
    }

    // ─────────────────────────────────────────────────────────────────────────────
    // §3 contact — an accepted target sprk_document cannot be filed to.
    //    (account USED to belong here; see the account test below for why it moved.)
    // ─────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// <c>contact</c> is an accepted association target that <c>sprk_document</c> has no lookup column
    /// for. Its DEFINED behaviour, pinned here: it is authorized like any other target, and its
    /// container comes from that record — it does NOT fall into the record-less branch.
    /// </summary>
    /// <remarks>
    /// <para>The association itself is dropped at persistence (<c>DocumentAssociationMap</c> has no
    /// column to write), which <c>OfficeEndpoints.ValidateSaveRequest</c> records as a standing owner
    /// decision — accept and log loudly, rather than silently reject a user-visible flow. Task 065 does
    /// NOT change that decision; it pins the half that was undefined, which is where the bytes go.</para>
    /// <para>Why it matters that this is stated rather than assumed: a reading of F4 that "contact has
    /// no lookup column, so it behaves like a no-target save" would be wrong in both halves — it IS
    /// gated (the probe is consulted) and it does NOT reach the tenant default. The test exists because
    /// the wrong reading is the plausible one.</para>
    /// <para>⚠️ <b>This was a <c>[Theory]</c> over <c>account</c> AND <c>contact</c> until 2026-09-29.</b>
    /// It was narrowed to <c>contact</c> when <c>unified-access-control-r2</c> removed <c>account</c>
    /// from the accepted set — see <see cref="PostOfficeSave_TargetingAccount_IsNowRefused"/>.</para>
    /// </remarks>
    [Theory]
    [InlineData("contact", "contacts")]
    public async Task PostOfficeSave_TargetingAccountOrContact_IsStillGated_AndDoesNotTakeTheRecordLessBranch(
        string entityType, string expectedEntitySet)
    {
        var recordId = Guid.NewGuid();
        Fixture.UseCaller(NoTargetSaveFactory.CallerOid.Resolvable);
        using var client = Fixture.CreateClient();

        await client.PostAsJsonAsync("/api/office/save", DocumentSaveTargeting(entityType, recordId));

        Fixture.ProbedRecords.Should().Contain((expectedEntitySet, recordId),
            "a document that cannot be ASSOCIATED to the record can still be FILED against it, so the "
            + "AppendTo gate is the right one and must not be skipped for this type");
        Fixture.UploadedToContainers.Should().NotContain(TestActingUserBusinessUnit.ContainerId,
            "this carries a record, so ResolveForRecordAsync answers and the record-less branch is never "
            + "reached — the failure this assertion exists to catch is it falling through to it "
            + "'because there is no lookup column anyway'");
    }

    /// <summary>
    /// <c>account</c> is NO LONGER an accepted association target: the save is refused at validation,
    /// so it never reaches the authorization probe and never uploads anywhere.
    /// </summary>
    /// <remarks>
    /// <para><b>Why this test exists in this shape.</b> It replaces the <c>account</c> half of the
    /// <c>[Theory]</c> above, which asserted the opposite — that an <c>account</c> target IS gated and
    /// its container follows the record. That assertion was correct when task 065 wrote it and became
    /// false on 2026-09-29, when <c>unified-access-control-r2</c> removed <c>"account"</c> from
    /// <c>validEntityTypes</c> in <c>OfficeEndpoints.cs</c>. Their reason: <c>sprk_document</c> has no
    /// account lookup in either column family, so every account-filed save was persisted
    /// <i>unassociated</i> — the user believed the file was filed and it was not.</para>
    /// <para><b>This is a semantic merge conflict that git could not see.</b> Their allow-list edit and
    /// this test live in different files, so the merge was clean and the suite went red — which is the
    /// gate working. The fix is to re-pin the behaviour, not to delete the coverage: the original test's
    /// purpose was to stop <c>account</c>/<c>contact</c> being mistaken for a no-target save, and that
    /// purpose still holds for <c>account</c> — it must not fall into the record-less branch either, it
    /// must be refused outright.</para>
    /// <para>The <c>contact</c> case keeps the old behaviour and the old assertions, because
    /// <c>contact</c> remains in the accepted set for the same reason it always was: it is a real
    /// user-visible filing target even though the association column does not exist.</para>
    /// </remarks>
    [Fact]
    public async Task PostOfficeSave_TargetingAccount_IsNowRefused()
    {
        var recordId = Guid.NewGuid();
        Fixture.UseCaller(NoTargetSaveFactory.CallerOid.Resolvable);
        using var client = Fixture.CreateClient();

        var response = await client.PostAsJsonAsync("/api/office/save", DocumentSaveTargeting("account", recordId));

        response.IsSuccessStatusCode.Should().BeFalse(
            "account was removed from validEntityTypes because sprk_document has no account lookup, so "
            + "an account-filed save could only ever persist unassociated");

        Fixture.ProbedRecords.Should().NotContain(("accounts", recordId),
            "the refusal happens at validation, ahead of the authorization probe — so no probe is made");

        Fixture.UploadedToContainers.Should().BeEmpty(
            "a refused save must upload NOWHERE. This is the assertion the original account case existed "
            + "to protect in its own way: account must not silently take the record-less branch and land "
            + "in the acting user's business-unit container");
    }

    // ─────────────────────────────────────────────────────────────────────────────
    // §4 unified-access-control-r2 task 155 — a CHILD target's container, pinned at
    //    the Office save (the resolver-level tests live in ChildRecordContainerResolutionTests).
    // ─────────────────────────────────────────────────────────────────────────────

    private static readonly Guid TodoId = Guid.Parse("15515515-0000-0000-0000-000000000155");
    private static readonly Guid TodoBusinessUnitId = Guid.Parse("15515515-0000-0000-0000-0000000000b0");
    private const string TodoBusinessUnitContainer = "b!todo-owning-business-unit-container";

    /// <summary>
    /// A to-do with no secure root saves into the to-do's OWN business-unit container — not the tenant-wide
    /// default it used to fall through to, and not the acting user's business unit.
    /// </summary>
    [Fact]
    public async Task PostOfficeSave_TargetingATodoWithNoSecureRoot_LandsInTheTodosOwnBusinessUnitContainer()
    {
        Fixture.UseCaller(
            NoTargetSaveFactory.CallerOid.Resolvable,
            dataverse => ArrangeTodo(dataverse, row => { }));
        using var client = Fixture.CreateClient();

        var response = await client.PostAsJsonAsync("/api/office/save", DocumentSaveTargeting("todo", TodoId));

        response.IsSuccessStatusCode.Should().BeTrue();
        Fixture.UploadedToContainers.Should().Equal([TodoBusinessUnitContainer],
            "task 155: the two-argument overload derives the RECORD's owningbusinessunit container. Before it, a "
            + "to-do resolved Unresolved and the save fell through to EmailProcessing:DefaultContainerId");
    }

    /// <summary>
    /// A to-do filed under a report card that belongs to a SECURE matter, carrying NO copy of that matter (the live
    /// a01477e8 shape: report cards were not derived before task 156): its copy is stale, so the save is refused, nothing
    /// is uploaded anywhere, and the to-do is enqueued for re-stamping. (Task 155 refused it as unverifiable; task 156
    /// reads the report card live and compares.)
    /// </summary>
    [Fact]
    public async Task PostOfficeSave_TargetingATodoFiledUnderAReportCard_WithNoCopyOfItsMatter_IsRefusedAsStale_AndUploadsNothing()
    {
        var reportCard = Guid.NewGuid();
        Fixture.UseCaller(
            NoTargetSaveFactory.CallerOid.Resolvable,
            dataverse =>
            {
                ArrangeTodo(dataverse, row =>
                    row["sprk_regardingreportcard"] = new Microsoft.Xrm.Sdk.EntityReference("sprk_reportcard", reportCard));
                ArrangeRow(dataverse, new Microsoft.Xrm.Sdk.Entity("sprk_reportcard", reportCard)
                {
                    ["sprk_regardingmatter"] = new Microsoft.Xrm.Sdk.EntityReference("sprk_matter", SecureMatterId),
                });
                ArrangeMatters(dataverse);
            },
            securableRoots: true);
        using var client = Fixture.CreateClient();

        var response = await client.PostAsJsonAsync("/api/office/save", DocumentSaveTargeting("todo", TodoId));

        // The Office save renders every resolver refusal as its pre-existing 400 "Save failed: {code}: …" shape
        // (OfficeService.SaveAsync's catch); the CODE is what identifies the refusal.
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await response.Content.ReadAsStringAsync()).Should().Contain("container_ancestor_stale");
        (await RetryableAsync(response)).Should().BeTrue(
            "verifier round 3 item 7: the refusal enqueued the re-stamp that makes this save succeed, and its text says "
            + "'try again in a minute' — the pane must be allowed to offer the retry");
        Fixture.UploadedToContainers.Should().BeEmpty(
            "the report card's matter is SECURE; neither the to-do's business unit nor the tenant default may stand in "
            + "for it");
        Fixture.RestampQueue.Children.Should().ContainSingle().Which.Should().Be(("sprk_todo", TodoId));
    }

    // ─────────────────────────────────────────────────────────────────────────────
    // §5 unified-access-control-r2 task 156 — a child filed under another record: its copy is compared with that
    //    record's LIVE root, through the real Office save (owner round 4 item 5, option b).
    // ─────────────────────────────────────────────────────────────────────────────

    private static readonly Guid SecureMatterId = Guid.Parse("15600000-0000-0000-0000-0000000005e1");
    private static readonly Guid PlainMatterId = Guid.Parse("15600000-0000-0000-0000-0000000005e2");
    private static readonly Guid OtherPlainMatterId = Guid.Parse("15600000-0000-0000-0000-0000000005e3");
    private static readonly Guid CommunicationId = Guid.Parse("15600000-0000-0000-0000-0000000005c1");
    private static readonly Guid CarrierDocumentId = Guid.Parse("15600000-0000-0000-0000-0000000005d1");
    private const string SecureMatterContainer = "b!secure-matter-own-container-156";

    /// <summary>A to-do under a communication whose copy of the communication's matter is <paramref name="copy"/>.</summary>
    private static Action<Mock<IDataverseService>> TodoUnderCommunication(Guid copy, Guid communicationRoot) => dataverse =>
    {
        ArrangeTodo(dataverse, row =>
        {
            row["sprk_regardingcommunication"] = new Microsoft.Xrm.Sdk.EntityReference("sprk_communication", CommunicationId);
            row["sprk_regardingmatter"] = new Microsoft.Xrm.Sdk.EntityReference("sprk_matter", copy);
            row["sprk_regardingrecordid"] = CommunicationId.ToString();
        });
        ArrangeRow(dataverse, new Microsoft.Xrm.Sdk.Entity("sprk_communication", CommunicationId)
        {
            ["sprk_regardingmatter"] = new Microsoft.Xrm.Sdk.EntityReference("sprk_matter", communicationRoot),
        });
        ArrangeMatters(dataverse);
    };

    /// <summary>
    /// The Office add-in's own to-do shape (<c>OfficeService.CreateTodoAsync</c>): the matter the user picked (the pair
    /// names it) plus the Word document it was created from, whose own matter is <paramref name="documentMatter"/>.
    /// </summary>
    private static Action<Mock<IDataverseService>> CarrierTodo(Guid directMatter, Guid documentMatter) => dataverse =>
    {
        ArrangeTodo(dataverse, row =>
        {
            row["sprk_regardingmatter"] = new Microsoft.Xrm.Sdk.EntityReference("sprk_matter", directMatter);
            row["sprk_regardingrecordid"] = directMatter.ToString();
            row["sprk_regardingdocument"] = new Microsoft.Xrm.Sdk.EntityReference("sprk_document", CarrierDocumentId);
        });
        ArrangeRow(dataverse, new Microsoft.Xrm.Sdk.Entity("sprk_document", CarrierDocumentId)
        {
            ["sprk_matter"] = new Microsoft.Xrm.Sdk.EntityReference("sprk_matter", documentMatter),
        });
        ArrangeMatters(dataverse);
    };

    [Fact]
    public async Task PostOfficeSave_TodoUnderACommunication_WithAFreshCopyOfASecureMatter_LandsInTheMattersOwnContainer()
    {
        Fixture.UseCaller(
            NoTargetSaveFactory.CallerOid.Resolvable, TodoUnderCommunication(SecureMatterId, SecureMatterId), securableRoots: true);
        using var client = Fixture.CreateClient();

        var response = await client.PostAsJsonAsync("/api/office/save", DocumentSaveTargeting("todo", TodoId));

        response.IsSuccessStatusCode.Should().BeTrue(await response.Content.ReadAsStringAsync());
        Fixture.UploadedToContainers.Should().Equal([SecureMatterContainer],
            "the copy equals the communication's live root, so it resolves exactly as a direct link to the secure matter");
        Fixture.RestampQueue.Children.Should().BeEmpty();
    }

    [Fact]
    public async Task PostOfficeSave_TodoUnderACommunication_WhoseCopyIsStale_IsRefused_UploadsNothing_AndIsEnqueued()
    {
        // The communication was re-filed to the SECURE matter; the to-do still carries the plain one. Trusting the copy
        // was the #1038 leak — the bytes would have gone to the to-do's shared business-unit container.
        Fixture.UseCaller(
            NoTargetSaveFactory.CallerOid.Resolvable, TodoUnderCommunication(PlainMatterId, SecureMatterId), securableRoots: true);
        using var client = Fixture.CreateClient();

        var response = await client.PostAsJsonAsync("/api/office/save", DocumentSaveTargeting("todo", TodoId));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await response.Content.ReadAsStringAsync()).Should().Contain("container_ancestor_stale");
        (await RetryableAsync(response)).Should().BeTrue("a stale copy is transient: the re-stamp it enqueued lands in seconds");
        Fixture.UploadedToContainers.Should().BeEmpty();
        Fixture.RestampQueue.Children.Should().ContainSingle().Which.Should().Be(("sprk_todo", TodoId));
    }

    [Fact]
    public async Task PostOfficeSave_CarrierTodo_WhoseDocumentAgreesWithItsSecureMatter_LandsInTheMattersOwnContainer()
    {
        Fixture.UseCaller(
            NoTargetSaveFactory.CallerOid.Resolvable, CarrierTodo(SecureMatterId, SecureMatterId), securableRoots: true);
        using var client = Fixture.CreateClient();

        var response = await client.PostAsJsonAsync("/api/office/save", DocumentSaveTargeting("todo", TodoId));

        response.IsSuccessStatusCode.Should().BeTrue(await response.Content.ReadAsStringAsync());
        Fixture.UploadedToContainers.Should().Equal([SecureMatterContainer]);
    }

    [Fact]
    public async Task PostOfficeSave_CarrierTodo_WhoseDocumentNamesADifferentMatter_WithASecureOne_IsRefusedAsAmbiguous()
    {
        Fixture.UseCaller(
            NoTargetSaveFactory.CallerOid.Resolvable, CarrierTodo(SecureMatterId, PlainMatterId), securableRoots: true);
        using var client = Fixture.CreateClient();

        var response = await client.PostAsJsonAsync("/api/office/save", DocumentSaveTargeting("todo", TodoId));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await response.Content.ReadAsStringAsync()).Should().Contain("container_ancestor_ambiguous");
        (await RetryableAsync(response)).Should().BeFalse(
            "an ambiguous filing is permanent until a person re-files it — only the STALE 409 is retryable");
        Fixture.UploadedToContainers.Should().BeEmpty();
        Fixture.RestampQueue.Children.Should().BeEmpty("the user chose the matter — nothing is a stale copy");
    }

    /// <summary>The refusal body's <c>retryable</c> extension (the save's ProblemDetails shape).</summary>
    private static async Task<bool> RetryableAsync(HttpResponseMessage response)
    {
        using var document = System.Text.Json.JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return document.RootElement.GetProperty("retryable").GetBoolean();
    }

    [Fact]
    public async Task PostOfficeSave_CarrierTodo_WhoseDocumentNamesADifferentMatter_NeitherSecure_UsesTheDirectLink()
    {
        Fixture.UseCaller(
            NoTargetSaveFactory.CallerOid.Resolvable, CarrierTodo(PlainMatterId, OtherPlainMatterId), securableRoots: true);
        using var client = Fixture.CreateClient();

        var response = await client.PostAsJsonAsync("/api/office/save", DocumentSaveTargeting("todo", TodoId));

        response.IsSuccessStatusCode.Should().BeTrue(await response.Content.ReadAsStringAsync());
        Fixture.UploadedToContainers.Should().Equal([TodoBusinessUnitContainer],
            "the user chose the plain matter, so the to-do keeps its own non-secure default");
    }

    /// <summary>Any row, answering only the requested columns (as Dataverse does).</summary>
    private static void ArrangeRow(Mock<IDataverseService> dataverse, Microsoft.Xrm.Sdk.Entity row)
        => dataverse
            .Setup(d => d.RetrieveAsync(row.LogicalName, row.Id, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string _, Guid _, string[] columns, CancellationToken _) =>
            {
                var projected = new Microsoft.Xrm.Sdk.Entity(row.LogicalName, row.Id);
                foreach (var column in columns.Where(row.Contains))
                {
                    projected[column] = row[column];
                }

                return projected;
            });

    /// <summary>The secure matter (with its own container) and the two plain ones.</summary>
    private static void ArrangeMatters(Mock<IDataverseService> dataverse)
    {
        ArrangeRow(dataverse, new Microsoft.Xrm.Sdk.Entity("sprk_matter", SecureMatterId)
        {
            ["sprk_issecure"] = true,
            ["sprk_containerid"] = SecureMatterContainer,
        });
        ArrangeRow(dataverse, new Microsoft.Xrm.Sdk.Entity("sprk_matter", PlainMatterId) { ["sprk_issecure"] = false });
        ArrangeRow(dataverse, new Microsoft.Xrm.Sdk.Entity("sprk_matter", OtherPlainMatterId) { ["sprk_issecure"] = false });
    }

    /// <summary>
    /// A target that does not exist is refused (the resolver's container_record_not_found) — it no longer falls
    /// through to the tenant-wide default.
    /// </summary>
    [Fact]
    public async Task PostOfficeSave_TargetingARecordThatDoesNotExist_IsRefused_AndUploadsNothing()
    {
        Fixture.UseCaller(
            NoTargetSaveFactory.CallerOid.Resolvable,
            dataverse => dataverse
                .Setup(d => d.RetrieveAsync(
                    "sprk_todo", TodoId, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
                .ThrowsAsync(new System.ServiceModel.FaultException<Microsoft.Xrm.Sdk.OrganizationServiceFault>(
                    new Microsoft.Xrm.Sdk.OrganizationServiceFault { ErrorCode = -2147220969 },
                    new System.ServiceModel.FaultReason("sprk_todo does not exist"))));
        using var client = Fixture.CreateClient();

        var response = await client.PostAsJsonAsync("/api/office/save", DocumentSaveTargeting("todo", TodoId));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest, "OfficeService.SaveAsync's pre-existing refusal shape");
        (await response.Content.ReadAsStringAsync()).Should().Contain("container_record_not_found");
        Fixture.UploadedToContainers.Should().BeEmpty(
            "a record that cannot be read cannot be shown not to be under a secure root");
    }

    /// <summary>The to-do's row (only the requested columns, as Dataverse answers) and its business unit.</summary>
    private static void ArrangeTodo(Mock<IDataverseService> dataverse, Action<Microsoft.Xrm.Sdk.Entity> shape)
    {
        var todo = new Microsoft.Xrm.Sdk.Entity("sprk_todo", TodoId)
        {
            ["owningbusinessunit"] = new Microsoft.Xrm.Sdk.EntityReference("businessunit", TodoBusinessUnitId)
        };
        shape(todo);

        dataverse
            .Setup(d => d.RetrieveAsync("sprk_todo", TodoId, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string _, Guid _, string[] columns, CancellationToken _) =>
            {
                var projected = new Microsoft.Xrm.Sdk.Entity("sprk_todo", TodoId);
                foreach (var column in columns.Where(todo.Contains))
                {
                    projected[column] = todo[column];
                }

                return projected;
            });

        dataverse
            .Setup(d => d.RetrieveAsync(
                "businessunit", TodoBusinessUnitId, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Microsoft.Xrm.Sdk.Entity("businessunit", TodoBusinessUnitId)
            {
                ["sprk_containerid"] = TodoBusinessUnitContainer
            });
    }

    // ─────────────────────────────────────────────────────────────────────────────
    // Bodies
    // ─────────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// The Word ribbon quick-save's body, shape-for-shape: <c>buildDocumentSaveRequest</c>
    /// (<c>quickSaveHelpers.ts</c>) sends contentType Document, AI options, an idempotency key and
    /// <b>no</b> <c>targetEntity</c> and no <c>existingDocumentId</c>.
    /// </summary>
    private static object DocumentSaveWithNoTarget() => new
    {
        contentType = 2, // SaveContentType.Document
        document = new
        {
            fileName = "quick-save.docx",
            title = "quick-save",
            contentType = "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
            contentBase64 = MinimalDocxBase64
        },
        idempotencyKey = Guid.NewGuid().ToString("N")
    };

    private static object DocumentSaveTargeting(string entityType, Guid entityId) => new
    {
        contentType = 2,
        document = new
        {
            fileName = "filed.docx",
            title = "filed",
            contentType = "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
            contentBase64 = MinimalDocxBase64
        },
        targetEntity = new { entityType, entityId },
        idempotencyKey = Guid.NewGuid().ToString("N")
    };

    /// <summary>
    /// An empty ZIP central directory — the smallest byte sequence the save path's content sniffing
    /// accepts as a <c>.docx</c>. A bare "PK" signature classifies CORRUPT once document identity is
    /// stamped into the uploaded bytes (the trap <c>OfficeVersionSaveContractTests</c> records).
    /// </summary>
    private static readonly string MinimalDocxBase64 = Convert.ToBase64String(
        Encoding.ASCII.GetBytes("PK\u0005\u0006").Concat(new byte[18]).ToArray());
}

/// <summary>
/// <see cref="OfficeTestWebAppFactory"/> plus the three observations the no-target save tests need — which SPE
/// container each upload went to, which records were authorization-probed, and what the <c>ProcessingJob</c> payload
/// said — and a caller identity the test chooses. ONE host per test class (bff-test-host-sharing-r1 task 024): the class
/// fixture of <see cref="OfficeSaveNoTargetContainerContractTests"/>.
/// </summary>
/// <remarks>
/// <para>Derived rather than re-declared (CLAUDE.md §11): every configuration key, DI substitution and Graph/ServiceBus
/// double the save path needs already exists on the base factory, and duplicating ~200 lines of it to add three recorders is
/// how fixtures drift apart. What is overridden here is only what the base factory has no way to expose: the auth handler's
/// <c>oid</c>, and the boundary doubles it constructs privately.</para>
/// <para><b>Shared-host mode.</b> Before every test (<see cref="SharedHostFixture.BeginTest"/>, run by
/// <c>SharedHostTest</c>) the base factory empties the caches and renews the ownership double; this fixture additionally
/// empties the three recorders and the re-stamp queue, resets the Dataverse double and re-applies its defaults, and unsets the
/// caller and the securable-registry slots. A test then calls <see cref="UseCaller"/> once, before its first request.</para>
/// <para>The caller is a strict <see cref="Slot{T}"/>: a request made before the test states its caller throws
/// <see cref="SlotNotSetException"/> rather than authenticate as the previous test's caller. The securable registry is an
/// <b>optional override</b> (owner-approved 2026-12-10, conversion-procedure §2): unset, the host registers what the old per-test
/// host registered for a test that did not ask for live-shaped roots (the base factory's registry, read from the registration in
/// place); the tests that set it assert, through the container the save lands in or the refusal code, that the swap took effect.</para>
/// </remarks>
public sealed class NoTargetSaveFactory : OfficeTestWebAppFactory, ISharedHostFixture
{
    /// <summary>Which caller identity the host authenticates as, and how it resolves.</summary>
    internal enum CallerOid
    {
        /// <summary>The base fixture's own <c>"test-user-oid"</c> — not a GUID, so no Dataverse user.</summary>
        NonResolvable,

        /// <summary><see cref="TestSessionOwner.Oid"/>, arranged to a business unit WITH a container.</summary>
        Resolvable,

        /// <summary><see cref="TestSessionOwner.Oid"/>, arranged to a business unit with NO container.</summary>
        ResolvableWithNoContainer
    }

    private const string GuidOidScheme = "TestGuidOid";

    // Created with the fixture, not with the host: a test states its arrangement before its first request builds the host.
    private readonly Mock<IDataverseService> _dataverse = new();
    private readonly Slot<CallerChoice> _caller;
    private readonly Slot<Sprk.Bff.Api.Infrastructure.Dataverse.ISecurableEntityRegistry> _securableRoots;

    public NoTargetSaveFactory()
    {
        SharedHost = new SharedHostFixture(GetType());
        EnableSharedHost(SharedHost);
        _caller = SharedHost.CreateSlot<CallerChoice>();
        _securableRoots = SharedHost.CreateSlot<Sprk.Bff.Api.Infrastructure.Dataverse.ISecurableEntityRegistry>();
        ApplyDataverseDefaults();
        SharedHost.Register(ResetRecordings);
    }

    /// <summary>The reset registry and overlap guard for this fixture (<see cref="ISharedHostFixture"/>).</summary>
    public SharedHostFixture SharedHost { get; }

    /// <summary>Task 156: every stale row the resolver enqueued for re-stamping (no Service Bus is reached).</summary>
    internal Sprk.Bff.Api.Tests.TestInfrastructure.RecordingRestampQueue RestampQueue { get; } = new();

    /// <summary>The SPE container id of every upload the save path performed.</summary>
    public ConcurrentBag<string> UploadedToContainers { get; } = new();

    /// <summary>Every (entitySet, recordId) any per-record authorization check asked about.</summary>
    public ConcurrentBag<(string EntitySet, Guid RecordId)> ProbedRecords { get; } = new();

    /// <summary>The serialized payload of every <c>ProcessingJob</c> the save created.</summary>
    public ConcurrentBag<string> JobPayloads { get; } = new();

    /// <summary>States the current test's caller and what the Dataverse double answers; call it before the test's first request.</summary>
    /// <param name="caller">The caller identity.</param>
    /// <param name="arrangeTarget">
    /// Rows for the TARGET record (task 155 f2), layered after the caller arrangement so a target's own
    /// business-unit read is distinguishable from the acting user's.
    /// </param>
    /// <param name="securableRoots">
    /// Task 156: answer the securable-entity registry as live dev does — project / matter / work assignment carry
    /// <c>sprk_issecure</c>, and every record a to-do can be filed under is a known entity — instead of the base
    /// factory's "nothing is securable, only association types exist". A secure root and a carrier document can only
    /// be exercised through the real save with it.
    /// </param>
    internal void UseCaller(
        CallerOid caller, Action<Mock<IDataverseService>>? arrangeTarget = null, bool securableRoots = false)
    {
        _caller.Set(new CallerChoice(caller));

        if (caller == CallerOid.Resolvable)
        {
            TestActingUserBusinessUnit.Arrange(_dataverse);
        }
        else if (caller == CallerOid.ResolvableWithNoContainer)
        {
            TestActingUserBusinessUnit.ArrangeWithNoContainer(_dataverse);
        }

        arrangeTarget?.Invoke(_dataverse);

        if (securableRoots)
        {
            _securableRoots.Set(LiveShapedRegistry());
        }
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);

        builder.ConfigureTestServices(services =>
        {
            // ── caller identity ───────────────────────────────────────────────────────────────
            // The base fixture's handler issues oid "test-user-oid", which cannot be a Dataverse
            // user. Registering a second scheme and repointing the defaults is the only way to
            // change it without editing the shared fixture; this ConfigureTestServices runs AFTER
            // the base's, so this PostConfigure wins. The handler answers per request from the
            // current test's caller (the base handler's own answer for NonResolvable).
            services.AddSingleton(_caller);
            services.AddAuthentication()
                .AddScheme<AuthenticationSchemeOptions, CallerAuthHandler>(GuidOidScheme, _ => { });
            services.PostConfigure<Microsoft.AspNetCore.Authentication.AuthenticationOptions>(o =>
            {
                o.DefaultAuthenticateScheme = GuidOidScheme;
                o.DefaultChallengeScheme = GuidOidScheme;
            });

            // ── Dataverse boundary ────────────────────────────────────────────────────────────
            // Re-declared rather than reached into: the base factory builds its Mock<IDataverseService>
            // inside its own closure. The setups are the base's, verbatim in effect, plus the job
            // payload recorder (ApplyDataverseDefaults); the acting-user arrangement is layered on top
            // by UseCaller.
            services.RemoveAll<IDataverseService>();
            services.AddSingleton(_dataverse.Object);

            // ── SPE boundary ──────────────────────────────────────────────────────────────────
            // The ADR-007 facade, doubled exactly as the base factory doubles it, with the drive id
            // recorded. The drive id IS the container on this path: OfficeStorageUploader passes
            // OfficeService's derived container straight through.
            var graphClientFactory = Mock.Of<IGraphClientFactory>();
            var speFileStore = new Mock<SpeFileStore>(
                MockBehavior.Loose,
                new ContainerOperations(graphClientFactory, TestSpeOwnership.AllowAll(graphClientFactory), Mock.Of<ILogger<ContainerOperations>>()),
                new DriveItemOperations(graphClientFactory, TestSpeOwnership.AllowAll(graphClientFactory), Mock.Of<ILogger<DriveItemOperations>>()),
                new UploadSessionManager(
                    graphClientFactory, TestSpeOwnership.AllowAll(graphClientFactory),
                    Mock.Of<IHttpClientFactory>(),
                    Mock.Of<ILogger<UploadSessionManager>>()),
                new UserOperations(graphClientFactory, Mock.Of<ILogger<UserOperations>>()),
                null!);

            speFileStore
                .Setup(s => s.UploadSmallAsync(
                    It.IsAny<string>(), It.IsAny<string>(), It.IsAny<Stream>(),
                    It.IsAny<ConflictBehavior>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((string driveId, string path, Stream _, ConflictBehavior _, CancellationToken _) =>
                {
                    UploadedToContainers.Add(driveId);
                    return Uploaded(path);
                });
            speFileStore
                .Setup(s => s.UploadSmallAsync(
                    It.IsAny<string>(), It.IsAny<string>(), It.IsAny<Stream>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((string driveId, string path, Stream _, CancellationToken _) =>
                {
                    UploadedToContainers.Add(driveId);
                    return Uploaded(path);
                });

            services.RemoveAll<SpeFileStore>();
            services.AddScoped(_ => speFileStore.Object);

            // ── authorization boundary ────────────────────────────────────────────────────────
            // Permissive AND recording. Permissive so a denial never masquerades as "the gate did
            // not run"; recording so "no resource authorization ran" is an observation rather than
            // an inference from a status code.
            services.RemoveAll<CallerRecordAccessProbe>();
            services.AddScoped<CallerRecordAccessProbe>(_ => new RecordingProbe(ProbedRecords));

            // ── task 156: the re-stamp queue a stale refusal enqueues on, and (opt-in) a live-shaped registry ──
            services.RemoveAll<Sprk.Bff.Api.Services.Dataverse.CoreAncestorRestampQueue>();
            services.AddSingleton<Sprk.Bff.Api.Services.Dataverse.CoreAncestorRestampQueue>(RestampQueue);

            // The registry is scoped in production (Program.cs). The default is the base factory's registration, read from the
            // registration in place; a test that asked for live-shaped roots sets the override.
            var defaultRegistry = RegisteredDefault.Of<Sprk.Bff.Api.Infrastructure.Dataverse.ISecurableEntityRegistry>(services);
            services.RemoveAll<Sprk.Bff.Api.Infrastructure.Dataverse.ISecurableEntityRegistry>();
            services.AddScoped(sp => _securableRoots.IsSet ? _securableRoots.Current : defaultRegistry(sp));
        });
    }

    /// <summary>The setups every host of this fixture's per-test world started with; <see cref="ResetRecordings"/> re-applies them.</summary>
    private void ApplyDataverseDefaults()
    {
        _dataverse.Setup(d => d.TestConnectionAsync()).ReturnsAsync(true);
        // spaarkeai-word-add-in-r1 task 162 fix round 1 (C-1): a query nothing else arranges finds no rows, as Dataverse answers
        // (an empty collection, never null). The loose mock's null read as a failed read once the canonical lookup before a Word
        // upload kept "lookup failed" apart from "no canonical" (item 4). Later, specific setups (UseCaller) still win.
        _dataverse
            .Setup(d => d.RetrieveMultipleAsync(It.IsAny<Microsoft.Xrm.Sdk.Query.QueryExpression>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new Microsoft.Xrm.Sdk.EntityCollection());
        _dataverse
            .Setup(d => d.CreateDocumentAsync(
                It.IsAny<CreateDocumentRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => Guid.NewGuid().ToString());
        _dataverse
            .Setup(d => d.CreateProcessingJobAsync(It.IsAny<object>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((object job, CancellationToken _) =>
            {
                // The job's own Payload member, DECODED. OfficeService serializes the request
                // into it as a nested JSON string, so serializing the job once leaves every
                // inner quote escaped — asserting against that outer form would be asserting
                // against an encoding artefact rather than against the payload.
                using var document = System.Text.Json.JsonDocument.Parse(
                    System.Text.Json.JsonSerializer.Serialize(job));
                JobPayloads.Add(
                    document.RootElement.TryGetProperty("Payload", out var payload)
                        ? payload.GetString() ?? string.Empty
                        : string.Empty);
                return Guid.NewGuid();
            });
    }

    /// <summary>Before every test: nothing recorded, nothing arranged, as a new per-test host started.</summary>
    private void ResetRecordings()
    {
        _dataverse.Reset();
        ApplyDataverseDefaults();
        UploadedToContainers.Clear();
        ProbedRecords.Clear();
        JobPayloads.Clear();
        RestampQueue.Children.Clear();
    }

    /// <summary>Task 156: the securable-entity registry as live dev answers it.</summary>
    private static Sprk.Bff.Api.Infrastructure.Dataverse.ISecurableEntityRegistry LiveShapedRegistry()
    {
        var securable = new HashSet<string>(StringComparer.Ordinal)
        {
            "sprk_project", "sprk_matter", "sprk_workassignment",
        };
        var known = new HashSet<string>(StringComparer.Ordinal)
        {
            "sprk_project", "sprk_matter", "sprk_workassignment", "sprk_servicerequest", "sprk_todo",
            "sprk_event", "sprk_invoice", "sprk_communication", "sprk_document", "sprk_analysis",
            "sprk_agreement", "sprk_budget", "sprk_reportcard", "contact", "account", "sprk_organization",
            "businessunit", "systemuser", "sprk_recordtype_ref",
        };
        var registry = new Mock<Sprk.Bff.Api.Infrastructure.Dataverse.ISecurableEntityRegistry>();
        registry
            .Setup(r => r.GetSecurableEntitiesAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(securable);
        registry
            .Setup(r => r.GetSecurableContainerOwnersAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(securable);
        registry
            .Setup(r => r.ClassifyEntityAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string name, CancellationToken _) => TestEntityCatalog.Classify(name, securable, known));
        return registry.Object;
    }

    private static FileHandleDto? Uploaded(string path) => new(
        Id: $"item-{Guid.NewGuid():N}",
        Name: path,
        ParentId: null,
        Size: 3,
        CreatedDateTime: DateTimeOffset.UtcNow,
        LastModifiedDateTime: DateTimeOffset.UtcNow,
        ETag: null,
        IsFolder: false,
        WebUrl: "https://contoso.sharepoint.com/sites/test/Shared%20Documents/quick-save.docx");

    /// <summary>What a test stated about its caller (a <see cref="Slot{T}"/> holds a class).</summary>
    private sealed record CallerChoice(CallerOid Oid);

    /// <summary>
    /// The base fixture's handler, with the caller the current test stated: for <see cref="CallerOid.NonResolvable"/> its own answer
    /// (<c>oid</c> <c>"test-user-oid"</c>); otherwise the same claims with one changed — a GUID <c>oid</c>.
    /// </summary>
    private sealed class CallerAuthHandler : TestAuthHandler
    {
        private readonly Slot<CallerChoice> _caller;

        public CallerAuthHandler(
            Microsoft.Extensions.Options.IOptionsMonitor<AuthenticationSchemeOptions> options,
            ILoggerFactory logger,
            System.Text.Encodings.Web.UrlEncoder encoder,
            Slot<CallerChoice> caller)
            : base(options, logger, encoder) => _caller = caller;

        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            if (_caller.Current.Oid == CallerOid.NonResolvable)
            {
                return base.HandleAuthenticateAsync();
            }

            var identity = new ClaimsIdentity(
                [
                    new Claim("oid", TestSessionOwner.Oid),
                    new Claim(ClaimTypes.NameIdentifier, TestSessionOwner.Oid),
                    new Claim(ClaimTypes.Email, "test@example.com"),
                    new Claim("tid", "test-tenant-id")
                ],
                GuidOidScheme);

            return Task.FromResult(AuthenticateResult.Success(
                new AuthenticationTicket(new ClaimsPrincipal(identity), GuidOidScheme)));
        }
    }

    /// <summary>
    /// <see cref="CallerRecordAccessProbe"/>'s designated test seam — its <c>virtual</c>
    /// <c>GetCallerRightsAsync</c> (ADR-038 §4) — answering "all rights" and recording the question.
    /// </summary>
    private sealed class RecordingProbe : CallerRecordAccessProbe
    {
        private static readonly Guid CallerSystemUserId = Guid.Parse("06500000-0000-4000-8000-0000000000c1");
        private readonly ConcurrentBag<(string, Guid)> _probed;

        public RecordingProbe(ConcurrentBag<(string, Guid)> probed)
            : base(new HttpClient(),
                   new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build(),
                   NullLogger<CallerRecordAccessProbe>.Instance)
            => _probed = probed;

        public override Task<AccessRights> GetCallerRightsAsync(
            string? callerBearerToken, string entitySet, Guid recordId, CancellationToken ct = default)
        {
            _probed.Add((entitySet, recordId));
            return Task.FromResult(
                AccessRights.Read | AccessRights.Write | AccessRights.AppendTo | AccessRights.Append);
        }

        /// <summary>
        /// spaarkeai-word-add-in-r1 task 162 fix round 1 (item 11): the caller's token exchange (OBO + WhoAmI) succeeds. A no-target
        /// save whose bytes the stamp leaves unchanged proves it before its canonical lookup. Not a per-record question, so it is not
        /// recorded in <see cref="ProbedRecords"/>.
        /// </summary>
        public override Task<Guid?> GetCallerSystemUserIdAsync(string? callerBearerToken, CancellationToken ct = default) =>
            Task.FromResult<Guid?>(CallerSystemUserId);
    }
}

/// <summary>
/// What a service resolves to as the host registers it, read from the registration in place, so a fixture that overrides the service
/// for some tests (an optional override slot) falls back to the registered default for the rest, never to a hard-coded double
/// (bff-test-host-sharing-r1 conversion-procedure section 2). Shared by this file's fixture and <see cref="OfficeMatterTypeLookupHost"/>.
/// </summary>
/// <remarks>
/// <c>OfficeVersionSaveOptionalSwapsHost</c> keeps a private copy of the same few lines (<c>Registered&lt;T&gt;</c>); it is a shared
/// fixture file this task may not edit, so folding the two into one is left to the Phase 2 close-out.
/// </remarks>
internal static class RegisteredDefault
{
    /// <summary>Builds <typeparamref name="T"/> as the last registration of it in <paramref name="services"/> would.</summary>
    internal static Func<IServiceProvider, T> Of<T>(IServiceCollection services)
        where T : class
    {
        var descriptor = services.Last(d => d.ServiceType == typeof(T));
        if (descriptor.ImplementationFactory is { } factory)
        {
            return sp => (T)factory(sp);
        }

        if (descriptor.ImplementationInstance is { } instance)
        {
            return _ => (T)instance;
        }

        var implementation = descriptor.ImplementationType ?? typeof(T);
        return sp => (T)ActivatorUtilities.CreateInstance(sp, implementation);
    }
}
