using System.Text.Json;
using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.Exceptions;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Models;
using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.ExternalAccess;
using Sprk.Bff.Api.Services.Intake;
using Sprk.Bff.Api.Services.Intake.Harnesses.Nda;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Tests.DataMutation.ExternalAccess;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Intake;

/// <summary>
/// spaarke-intake-pipeline-r1 task 021b (POML criteria 5, 6, 7; uac-r2's (b) and (g)): the Front Door door's Return
/// (<see cref="FrontDoorReturn"/>) over an in-memory Dataverse (<see cref="SecureChildShareWorld"/>) with the REAL release
/// (<see cref="CoreAncestorResolver.PlanReturnReleaseAsync"/> / <see cref="CoreAncestorResolver.ExecuteReturnReleaseAsync"/>,
/// an all-or-nothing transaction) and the REAL external listing decision (<see cref="ExternalDocumentNarrowing"/>).
/// </summary>
/// <remarks>
/// The door's four seams are the test's: the SPE version read, the BFF-identity provenance check, the author lookup and the
/// thread post (<see cref="TestDoor"/>). The post's own behaviour (a systemuser author is Outgoing / Send; a coded problem wrote
/// nothing) is <c>CommunicationService</c>'s and tested there. The release cases (a), (c)–(f) are <c>ReturnReleaseTests</c>.
/// </remarks>
public class FrontDoorReturnTests
{
    private const int Standard = InheritedAccessPermission.Standard;
    private const int Restricted = InheritedAccessPermission.Restricted;
    private const string Document = "sprk_document";
    private const string RequestNumber = "SR-0042";
    private const string ApprovedVersion = "v1";

    private static readonly Guid RunId = Guid.Parse("021b0000-0000-4000-8000-0000000000a1");
    private static readonly Guid RequestId = Guid.Parse("021b0000-0000-4000-8000-0000000000a2");
    private static readonly Guid SourceDocument = Guid.Parse("021b0000-0000-4000-8000-0000000000a3");
    private static readonly Guid SecondSource = Guid.Parse("021b0000-0000-4000-8000-0000000000a6");
    private static readonly Guid Attorney = Guid.Parse("021b0000-0000-4000-8000-0000000000a4");

    private static readonly Guid External = NdaIntakeHarness.OutputDocumentIdFor(RunId, NdaIntakeHarness.ExternalRole);
    private static readonly Guid Clean = NdaIntakeHarness.OutputDocumentIdFor(RunId, NdaIntakeHarness.CleanRole);
    private static readonly Guid Redline = NdaIntakeHarness.OutputDocumentIdFor(RunId, NdaIntakeHarness.RedlineRole);

    private readonly SecureChildShareWorld _world = SecureChildShareWorld.Standard();
    private readonly CapturingLoggerProvider _logs = new();
    private readonly Dictionary<string, string> _markers = new(StringComparer.Ordinal);

    /// <summary>What happened, in order: <c>marker:{name}={key|null}</c>, <c>post</c>, <c>transaction</c>.</summary>
    private readonly List<string> _events = new();

    private readonly List<(Guid RequestId, string Body, CallerPrincipal Author)> _posts = new();
    private Exception? _transactionFault;

    /// <summary>Task 021c-3: every transaction sent, as the document ids it updates, in order.</summary>
    private readonly List<IReadOnlyList<Guid>> _transactions = new();

    /// <summary>Task 021c-3: an update Dataverse refuses inside the transaction (the ones before it are rolled back).</summary>
    private Guid? _failWriteOf;

    /// <summary>Console bell: the Console submitter (the run's <c>sprk_initiatedby</c> systemuser).</summary>
    private static readonly Guid Submitter = Guid.Parse("021b0000-0000-4000-8000-0000000000a5");

    /// <summary>The outputs' SPE files.</summary>
    private readonly IntakeOutputFiles _files = new(ApprovedVersion, External, Clean, Redline);

    /// <summary>Console bell: every <c>appnotification</c> created, in order.</summary>
    private readonly List<Entity> _bells = new();

    /// <summary>Console bell: a fault the <c>appnotification</c> create throws.</summary>
    private Exception? _bellFault;

    /// <summary>A fault the next run-marker write throws (once): the delivery's fenced run write failing.</summary>
    private Exception? _markerWriteFault;

    // Task 021c-3: subject 1's outputs (a run with two subject documents).
    private static readonly Guid External1 = NdaIntakeHarness.OutputDocumentIdFor(RunId, NdaIntakeHarness.ExternalRole, 1);
    private static readonly Guid Clean1 = NdaIntakeHarness.OutputDocumentIdFor(RunId, NdaIntakeHarness.CleanRole, 1);
    private static readonly Guid Redline1 = NdaIntakeHarness.OutputDocumentIdFor(RunId, NdaIntakeHarness.RedlineRole, 1);

    public FrontDoorReturnTests()
    {
        _world.Add(IntakeRunStore.RequestEntity, RequestId, ("sprk_servicerequestnumber", RequestNumber));
        // The run, as IntakeRunStore creates it for a Console submit: initiated by the acting person's systemuser.
        _world.Add(IntakeRunStore.RunEntity, RunId, (IntakeRunStore.RunInitiatedBy, new EntityReference("systemuser", Submitter)));
        // The requester's upload: filed on the request, never narrowed.
        _world.OrdinaryChild(Document, SourceDocument);
        _world.Set(Document, SourceDocument, IntakeRunStore.DocumentRequest, new EntityReference(IntakeRunStore.RequestEntity, RequestId));
        foreach (var output in new[] { External, Clean, Redline })
            PlantOutput(output);
    }

    // ── The release and the message (criteria 5, 6; uac-r2 (b)) ─────────────────────────────────────────────────

    [Fact]
    public async Task ReturnAsync_ApprovedRun_ReleasesExternalAndClean_KeepsTheRedlineHeld_ThenPostsOneMessage()
    {
        var door = Door();

        var outcome = await door.ReturnAsync(Context(), default);

        outcome.Should().Be(IntakeDoorReturnOutcome.Returned);
        StoredLevel(External).Should().Be(Standard);
        StoredLevel(Clean).Should().Be(Standard);
        StoredLevel(Redline).Should().Be(Restricted, "owner 2026-12-02: the internal redline is never returned");
        RecordOf(Redline).OwnUntilReturn.Should().BeTrue("the redline's row is not touched at all");

        var post = _posts.Should().ContainSingle().Subject;
        post.RequestId.Should().Be(RequestId, "the message is regarding the request, so the requester's bell fires");
        post.Body.Should().Be($"{FrontDoorReturn.MessageText} Request {RequestNumber}.");
        post.Author.SystemUserId.Should().Be(Attorney, "the approving attorney is the sender, never the app identity");
        post.Author.Plane.Should().Be(CallerPrincipalPlane.Workforce);
        _events.Should().Equal("transaction", $"marker:{FrontDoorReturn.MessageMarker}={FrontDoorReturn.MessageKey(RunId)}", "post");
        _markers.Should().ContainKey(FrontDoorReturn.MessageMarker);
    }

    [Theory]
    [InlineData(NdaIntakeHarness.RedlineRole)]
    [InlineData("summary")]
    public async Task ReturnAsync_ARoleOutsideTheReturnRoles_HoldsAndReleasesNothing(string role)
    {
        // uac-r2 (b): a role the harness does not return (the internal redline, or any other) is never released, and its
        // presence holds the run rather than returning a partial set.
        var outcome = await Door().ReturnAsync(Context() with
        {
            ReturnDocumentRoles = [NdaIntakeHarness.ExternalRole, NdaIntakeHarness.CleanRole, role],
        }, default);

        outcome.HoldCode.Should().Be(IntakeRunCodes.ReturnReleaseFailed);
        outcome.Detail.Should().Be("role_not_returnable");
        NothingReleasedAndNothingPosted();
    }

    [Theory]
    [InlineData("not approved", "output_not_approved")]
    [InlineData("a version changed since approval", "output_version_changed")]
    [InlineData("no current version", "output_version_unreadable")]
    [InlineData("not created by the BFF identity", "output_provenance")]
    [InlineData("filed on another request", "output_provenance")]
    [InlineData("not at the harness's id", "output_id_mismatch")]
    [InlineData("a row that cannot be read", "output_unreadable")]
    public async Task ReturnAsync_AnOutputThatFailsItsChecks_HoldsAndReleasesNothing(string shape, string detail)
    {
        var door = Door();
        var context = Context();
        switch (shape)
        {
            case "not approved":
                context = context with { ApprovedVersions = new Dictionary<Guid, string> { [External] = ApprovedVersion } };
                break;
            case "a version changed since approval":
                door.Versions[Clean] = "v2";
                break;
            case "no current version":
                door.Versions[Clean] = null;
                break;
            case "not created by the BFF identity":
                door.CreatedByTheBff.Remove(Clean);
                break;
            case "filed on another request":
                _world.Set(Document, Clean, IntakeRunStore.DocumentRequest, new EntityReference(IntakeRunStore.RequestEntity, Guid.NewGuid()));
                break;
            case "not at the harness's id":
                context = context with
                {
                    DocumentIdsByRole = new Dictionary<string, Guid>(context.DocumentIdsByRole) { [NdaIntakeHarness.CleanRole] = SourceDocument },
                };
                break;
            case "a row that cannot be read":
                _world.FailingRowReadsOf(Document, Clean);
                break;
        }

        var outcome = await door.ReturnAsync(context, default);

        outcome.HoldCode.Should().Be(IntakeRunCodes.ReturnReleaseFailed);
        outcome.Detail.Should().Be(detail);
        NothingReleasedAndNothingPosted();
    }

    [Fact]
    public async Task ReturnAsync_WhenTheReleaseWriteFails_HoldsWithNothingReleased_AndNoMessage()
    {
        // Criterion 5: the release is all or nothing; a failure holds the run and nothing is reported as returned.
        _transactionFault = new System.Data.DBConcurrencyException("Test: a row changed since the plan.");

        var outcome = await Door().ReturnAsync(Context(), default);

        outcome.HoldCode.Should().Be(IntakeRunCodes.ReturnReleaseFailed);
        outcome.Detail.Should().Be("release_write_failed");
        NothingReleasedAndNothingPosted();
    }

    [Fact]
    public async Task ReturnAsync_WhenThePlanHolds_WritesNothing_AndNoMessage()
    {
        // Criterion 5 / uac-r2 (e): one output that cannot be decided holds the whole release.
        _world.Set(Document, Clean, AccessInheritance.Column, "{not json");

        var outcome = await Door().ReturnAsync(Context(), default);

        outcome.HoldCode.Should().Be(IntakeRunCodes.ReturnReleaseFailed);
        outcome.Detail.Should().Be(CoreAncestorResolver.ReturnReleaseHoldCodes.RecordUnreadable);
        NothingReleasedAndNothingPosted(recordUnreadable: Clean);
    }

    [Fact]
    public async Task ReturnAsync_RedeliveredWithTheMessageMarkerDown_PostsNothingAndWritesNothing()
    {
        // Criterion 6: one message per run. The marker is written before the post, so a redelivery after it posts none.
        await Door().ReturnAsync(Context(), default);
        _events.Clear();

        var outcome = await Door().ReturnAsync(Context(), default);

        outcome.Should().Be(IntakeDoorReturnOutcome.Returned);
        _posts.Should().ContainSingle();
        _events.Should().BeEmpty("no read-modify-write, no transaction and no post on a redelivery");
    }

    [Fact]
    public async Task ReturnAsync_ThreadUnavailable_TakesTheMarkerBackAndHolds_ThenTheReDrivePostsOnce_CountingTheReleaseAsDone()
    {
        // Criterion 6: a post refused with a coded problem wrote nothing visible (the thread step's 503 retires its row).
        var door = Door();
        door.PostFault = new SdapProblemException("communication.thread_unavailable", "Thread unavailable", statusCode: 503);

        var held = await door.ReturnAsync(Context(), default);

        held.HoldCode.Should().Be(IntakeRunCodes.ReturnMessageFailed);
        held.Detail.Should().Be("message_not_posted");
        _markers.Should().NotContainKey(FrontDoorReturn.MessageMarker, "the marker is taken back, so a re-drive posts the message");
        StoredLevel(External).Should().Be(Standard, "the release landed before the message");
        _posts.Should().BeEmpty();

        _events.Clear();
        door.PostFault = null;
        var redriven = await door.ReturnAsync(Context(), default);

        redriven.Should().Be(IntakeDoorReturnOutcome.Returned);
        _posts.Should().ContainSingle();
        _events.Should().NotContain("transaction", "the released outputs read as already released: nothing is written again");
        StoredLevel(External).Should().Be(Standard);
        StoredLevel(Redline).Should().Be(Restricted);
    }

    [Fact]
    public async Task ReturnAsync_PostWithAnUnknownOutcome_KeepsTheMarkerAndHolds_AndTheReDrivePostsNoSecondMessage()
    {
        // Known limit (at most one message): a fault that is not a coded refusal may have posted, so the marker stays.
        var door = Door();
        door.PostFault = new TimeoutException("Test: the post timed out.");

        var held = await door.ReturnAsync(Context(), default);

        held.HoldCode.Should().Be(IntakeRunCodes.ReturnMessageFailed);
        held.Detail.Should().Be("message_outcome_unknown");
        _markers.Should().ContainKey(FrontDoorReturn.MessageMarker);

        door.PostFault = null;
        (await door.ReturnAsync(Context(), default)).Should().Be(IntakeDoorReturnOutcome.Returned);
        _posts.Should().BeEmpty("never a second message: the first may have landed");
    }

    [Fact]
    public async Task ReturnAsync_NoSingleApprovingAttorney_HoldsTheMessage_NeverPostsAsAnotherIdentity()
    {
        var door = Door();
        door.Author = null;

        var held = await door.ReturnAsync(Context(), default);

        held.HoldCode.Should().Be(IntakeRunCodes.ReturnMessageFailed);
        held.Detail.Should().Be("author_unavailable");
        _posts.Should().BeEmpty();
        _markers.Should().NotContainKey(FrontDoorReturn.MessageMarker, "the marker is written only when a post is about to be made");
    }

    [Fact]
    public async Task ReturnAsync_LogsAndMessage_CarryIdsAndCodesOnly()
    {
        // Criterion 7 (ADR-015): no document names, no clause text, no request title in the logs or the message.
        foreach (var id in new[] { External, Clean, Redline, SourceDocument })
            _world.Set(Document, id, "sprk_documentname", "Planted confidential clause text");
        _world.Set(IntakeRunStore.RequestEntity, RequestId, "sprk_name", "Planted request title");
        var door = Door();
        door.PostFault = new SdapProblemException("communication.thread_unavailable", "Planted problem title", statusCode: 503);

        await door.ReturnAsync(Context(), default);
        door.PostFault = null;
        await door.ReturnAsync(Context(), default);

        _logs.AllText().Should().NotContain("Planted");
        _posts.Should().ContainSingle().Which.Body.Should().NotContain("Planted");
    }

    // ── uac-r2 (g): nothing visible before approval; after it, exactly external + clean ──────────────────────────

    [Fact]
    public async Task ExternalListing_BeforeTheReturn_HidesEveryOutput_AfterIt_ShowsExactlyExternalAndClean()
    {
        var before = await ExternalListingAsync();

        before.Should().BeEquivalentTo([SourceDocument], "an output created by the harness is hidden until the request's Return");

        (await Door().ReturnAsync(Context(), default)).Should().Be(IntakeDoorReturnOutcome.Returned);
        var after = await ExternalListingAsync();

        after.Should().BeEquivalentTo([SourceDocument, External, Clean], "the internal redline stays hidden");
    }

    // ── Task 021c-3: a run with two subject documents (design 021c §3, "Return"; uac-r2 (b), (e), (f), (g) at N = 2) ──────

    [Fact]
    public async Task ReturnAsync_TwoSubjects_ReleasesBothSubjectsExternalAndClean_InOneTransaction_NeverEitherRedline_ThenPostsOneMessage()
    {
        var door = TwoSubjectDoor();

        var outcome = await door.ReturnAsync(TwoSubjectContext(), default);

        outcome.Should().Be(IntakeDoorReturnOutcome.Returned);
        _transactions.Should().ContainSingle("all four outputs are released in ONE all-or-nothing transaction")
            .Which.Should().BeEquivalentTo([External, Clean, External1, Clean1]);
        foreach (var output in new[] { External, Clean, External1, Clean1 })
            StoredLevel(output).Should().Be(Standard);
        foreach (var redline in new[] { Redline, Redline1 })
        {
            StoredLevel(redline).Should().Be(Restricted, "owner 2026-12-02: no subject's internal redline is ever returned");
            RecordOf(redline).OwnUntilReturn.Should().BeTrue("the redline's row is not touched at all");
        }

        _posts.Should().ContainSingle("one message per run, whatever the number of subjects");
        _events.Should().Equal("transaction", $"marker:{FrontDoorReturn.MessageMarker}={FrontDoorReturn.MessageKey(RunId)}", "post");
    }

    [Theory]
    [InlineData("missing", "output_id_mismatch")]
    [InlineData("at subject 0's id", "output_id_mismatch")]
    [InlineData("at another document", "output_id_mismatch")]
    [InlineData("not approved", "output_not_approved")]
    [InlineData("a version changed since approval", "output_version_changed")]
    public async Task ReturnAsync_TwoSubjects_ASubjectOneOutputThatFailsItsChecks_HoldsAndWritesNothingForEitherSubject(string shape, string detail)
    {
        var door = TwoSubjectDoor();
        var context = TwoSubjectContext();
        var cleanOne = IntakeSubjectKeys.Scope(NdaIntakeHarness.CleanRole, 1);
        var byRole = new Dictionary<string, Guid>(context.DocumentIdsByRole);
        switch (shape)
        {
            case "missing":
                byRole.Remove(cleanOne);
                context = context with { DocumentIdsByRole = byRole };
                break;
            case "at subject 0's id":
                byRole[cleanOne] = Clean;
                context = context with { DocumentIdsByRole = byRole };
                break;
            case "at another document":
                byRole[cleanOne] = SourceDocument;
                context = context with { DocumentIdsByRole = byRole };
                break;
            case "not approved":
                context = context with { ApprovedVersions = context.ApprovedVersions.Where(v => v.Key != Clean1).ToDictionary(v => v.Key, v => v.Value) };
                break;
            case "a version changed since approval":
                door.Versions[Clean1] = "v2";
                break;
        }

        var outcome = await door.ReturnAsync(context, default);

        outcome.HoldCode.Should().Be(IntakeRunCodes.ReturnReleaseFailed);
        outcome.Detail.Should().Be(detail);
        _transactions.Should().BeEmpty();
        NothingReleasedForTwoSubjects();
    }

    [Fact]
    public async Task ReturnAsync_TwoSubjects_ASubjectWithNoStoredOutputAtAll_HoldsAsOutputIdMismatch_AndWritesNothing()
    {
        // Task 021 review: the subjects come from the run's subject count, never from the stored keys. Subject 1 stored no output of any
        // role (no "@1" key at all): before, it was simply not a subject of the Return, and subject 0's outputs went out alone.
        var door = TwoSubjectDoor();
        var context = TwoSubjectContext();
        context = context with
        {
            DocumentIdsByRole = context.DocumentIdsByRole.Where(p => IntakeSubjectKeys.Split(p.Key).Subject == 0).ToDictionary(p => p.Key, p => p.Value),
        };

        var outcome = await door.ReturnAsync(context, default);

        outcome.HoldCode.Should().Be(IntakeRunCodes.ReturnReleaseFailed);
        outcome.Detail.Should().Be("output_id_mismatch");
        _transactions.Should().BeEmpty();
        NothingReleasedForTwoSubjects();
    }

    [Fact]
    public async Task ReturnAsync_TwoSubjects_ASubjectOneOutputThatCannotBeDecided_HoldsThePlan_AndWritesNothing()
    {
        // uac-r2 (e) at N = 2: subject 1's output cannot be decided, so the whole plan holds (subject 0's outputs included).
        var door = TwoSubjectDoor();
        _world.Set(Document, Clean1, AccessInheritance.Column, "{not json");

        var outcome = await door.ReturnAsync(TwoSubjectContext(), default);

        outcome.HoldCode.Should().Be(IntakeRunCodes.ReturnReleaseFailed);
        outcome.Detail.Should().Be(CoreAncestorResolver.ReturnReleaseHoldCodes.RecordUnreadable);
        _transactions.Should().BeEmpty();
        NothingReleasedForTwoSubjects(recordUnreadable: Clean1);
    }

    [Fact]
    public async Task ReturnAsync_TwoSubjects_AWriteFailingPartway_WritesNothing_AndTheReDriveReleasesAllFour_ThenCountsThemAsDone()
    {
        // uac-r2 (f) at N = 2: Dataverse refuses the last update of the transaction; the three before it are rolled back with it.
        var door = TwoSubjectDoor();
        _failWriteOf = Clean1;

        var held = await door.ReturnAsync(TwoSubjectContext(), default);

        held.HoldCode.Should().Be(IntakeRunCodes.ReturnReleaseFailed);
        held.Detail.Should().Be("release_write_failed");
        _transactions.Should().ContainSingle().Which.Should().HaveCount(4, "both subjects' outputs were in the one transaction");
        NothingReleasedForTwoSubjects();

        _failWriteOf = null;
        (await door.ReturnAsync(TwoSubjectContext(), default)).Should().Be(IntakeDoorReturnOutcome.Returned);
        foreach (var output in new[] { External, Clean, External1, Clean1 })
            StoredLevel(output).Should().Be(Standard);

        // A re-run (the message marker taken back) counts every released row as done: no transaction is sent again.
        _markers.Remove(FrontDoorReturn.MessageMarker);
        _transactions.Clear();
        (await door.ReturnAsync(TwoSubjectContext(), default)).Should().Be(IntakeDoorReturnOutcome.Returned);
        _transactions.Should().BeEmpty();
    }

    [Fact]
    public async Task ExternalListing_TwoSubjects_BeforeTheReturn_HidesEveryOutput_AfterIt_ShowsExactlyEachSubjectsExternalAndClean()
    {
        Guid[] all = [SourceDocument, External, Clean, Redline, External1, Clean1, Redline1];
        var door = TwoSubjectDoor();

        (await ExternalListingAsync(all)).Should().BeEquivalentTo([SourceDocument], "no output is visible before the Return");

        (await door.ReturnAsync(TwoSubjectContext(), default)).Should().Be(IntakeDoorReturnOutcome.Returned);

        (await ExternalListingAsync(all)).Should().BeEquivalentTo([SourceDocument, External, Clean, External1, Clean1],
            "neither subject's internal redline is ever visible to the requester");
    }

    // ── The Console door's Return (task 022, FR-14): the same release, then one bell (owner 2026-12-10) ─────────────────

    [Fact]
    public async Task ConsoleReturnAsync_ApprovedRun_ReleasesExternalAndClean_KeepsTheRedlineHeld_ThenSendsTheSubmitterOneBell()
    {
        var door = ConsoleDoor();

        var outcome = await door.ReturnAsync(Context(), default);

        door.Channel.Should().Be(IntakeChannels.Console);
        outcome.Should().Be(IntakeDoorReturnOutcome.Returned);
        StoredLevel(External).Should().Be(Standard);
        StoredLevel(Clean).Should().Be(Standard);
        StoredLevel(Redline).Should().Be(Restricted, "the Console shares the Front Door's rule: the internal redline is never released");
        RecordOf(Redline).OwnUntilReturn.Should().BeTrue();
        _posts.Should().BeEmpty("a record-thread post reaches only the External SPA's feed, never an internal user's bell");

        var bell = _bells.Should().ContainSingle("one bell per run").Subject;
        bell.LogicalName.Should().Be("appnotification");
        bell.GetAttributeValue<EntityReference>("ownerid").Should().BeEquivalentTo(new EntityReference("systemuser", Submitter),
            "the bell goes to the run's initiator, the Console submitter");
        bell.GetAttributeValue<string>("title").Should().Be("Your request has been reviewed");
        bell.GetAttributeValue<string>("body").Should().Be($"The documents are on request {RequestNumber}.");
        using var data = JsonDocument.Parse(bell.GetAttributeValue<string>("data"));
        var link = data.RootElement.GetProperty("actions")[0].GetProperty("data").GetProperty("url").GetString();
        link.Should().Be($"/main.aspx?etn={IntakeRunStore.RequestEntity}&id={RequestId:D}&pagetype=entityrecord",
            "the bell links to the request record");
        data.RootElement.GetProperty("regardingId").GetString().Should().Be(RequestId.ToString());
        _events.Should().Equal("transaction", $"marker:{ConsoleReturn.BellMarker}={ConsoleReturn.BellKey(RunId)}", "bell");
        _markers.Should().ContainKey(ConsoleReturn.BellMarker).And.NotContainKey(FrontDoorReturn.MessageMarker);
    }

    [Fact]
    public async Task CopilotReturnAsync_ApprovedRun_ReturnsAsTheConsoleDoes_OnItsOwnChannel_WithOneBellAndNoEmail()
    {
        var entities = Entities();
        var door = new CopilotTestDoor(this, new CoreAncestorResolver(entities, SecureChildShareWorld.ColumnProbe(), _logs.CreateLogger<CoreAncestorResolver>()), entities);

        var outcome = await door.ReturnAsync(Context(), default);
        var again = await door.ReturnAsync(Context(), default);

        door.Channel.Should().Be(IntakeChannels.Copilot);
        outcome.Should().Be(IntakeDoorReturnOutcome.Returned);
        again.Should().Be(IntakeDoorReturnOutcome.Returned);
        StoredLevel(External).Should().Be(Standard);
        StoredLevel(Clean).Should().Be(Standard);
        StoredLevel(Redline).Should().Be(Restricted);
        _bells.Should().ContainSingle("one bell per run").Which.GetAttributeValue<EntityReference>("ownerid").Id.Should().Be(Submitter);
        _posts.Should().BeEmpty();
        _events.Should().Equal("transaction", $"marker:{ConsoleReturn.BellMarker}={ConsoleReturn.BellKey(RunId)}", "bell");
    }

    [Fact]
    public async Task ConsoleReturnAsync_TheBell_CarriesNoDocumentOrRequestText()
    {
        // ADR-015: a fixed title and sentence plus the request number; no document names, clause text or request title.
        foreach (var id in new[] { External, Clean, Redline, SourceDocument })
            _world.Set(Document, id, "sprk_documentname", "Planted confidential clause text");
        _world.Set(IntakeRunStore.RequestEntity, RequestId, "sprk_name", "Planted request title");

        (await ConsoleDoor().ReturnAsync(Context(), default)).Should().Be(IntakeDoorReturnOutcome.Returned);

        var bell = _bells.Should().ContainSingle().Subject;
        foreach (var value in bell.Attributes.Values.OfType<string>())
            value.Should().NotContain("Planted");
        _logs.AllText().Should().NotContain("Planted");
    }

    [Fact]
    public async Task ConsoleReturnAsync_RedeliveredAfterTheBellMarker_SendsNoSecondBell_AndWritesNothing()
    {
        var door = ConsoleDoor();
        await door.ReturnAsync(Context(), default);
        _transactions.Clear();
        _events.Clear();

        var again = await door.ReturnAsync(Context(), default);

        again.Should().Be(IntakeDoorReturnOutcome.Returned);
        _bells.Should().ContainSingle("the marker is written before the bell, so a redelivery sends none");
        _transactions.Should().BeEmpty("the bell marker is down, so the return short-circuits before it plans or writes any release");
        _events.Should().BeEmpty("no transaction, no marker write and no bell on a redelivery");
    }

    [Fact]
    public async Task ConsoleReturnAsync_TheBellMarkerWriteFailsOnce_PropagatesWithNoBell_ThenTheRedeliveryCountsTheReleaseAsDone_AndSendsOneBell()
    {
        // The crash window: the release landed, then the fenced marker write failed (a retryable delivery failure).
        _markerWriteFault = new TimeoutException("Test: the run write timed out.");
        var door = ConsoleDoor();

        var act = () => door.ReturnAsync(Context(), default);

        await act.Should().ThrowAsync<TimeoutException>("a marker write is a run write: it fails like any run write");
        StoredLevel(External).Should().Be(Standard, "the release landed before the marker write");
        _transactions.Should().ContainSingle("the one release transaction");
        _bells.Should().BeEmpty("the marker is written BEFORE the bell, so a failed marker write sends none");
        _markers.Should().NotContainKey(ConsoleReturn.BellMarker);

        _events.Clear();
        _transactions.Clear();
        var again = await door.ReturnAsync(Context(), default);

        again.Should().Be(IntakeDoorReturnOutcome.Returned);
        _events.Should().NotContain("transaction", "the released outputs read as already released: nothing is written again");
        _transactions.Should().BeEmpty();
        _bells.Should().ContainSingle("exactly one bell across both deliveries");
        _markers.Should().ContainKey(ConsoleReturn.BellMarker);
    }

    [Fact]
    public async Task ConsoleReturnAsync_NoSubmitterSystemUser_SendsNoBell_AndTheReturnCompletes()
    {
        // The run names no initiator: the bell is a courtesy, never a gate.
        _world.Set(IntakeRunStore.RunEntity, RunId, IntakeRunStore.RunInitiatedBy, null);

        var outcome = await ConsoleDoor().ReturnAsync(Context(), default);

        outcome.Should().Be(IntakeDoorReturnOutcome.Returned, "the run is not held for want of a bell");
        StoredLevel(External).Should().Be(Standard, "the release landed");
        _bells.Should().BeEmpty();
        _markers.Should().NotContainKey(ConsoleReturn.BellMarker, "the marker is written only when a bell is about to be sent");
        _logs.AllText().Should().Contain(ConsoleReturn.BellCodes.SubmitterUnavailable);
    }

    [Fact]
    public async Task ConsoleReturnAsync_TheBellWriteFails_TheReturnCompletes_AndTheMarkerStays_SoNoRetry()
    {
        // Known limit: the write may have landed, so the marker stays (at most one bell); the run is never held for the bell.
        _bellFault = new TimeoutException("Test: the appnotification create timed out.");
        var door = ConsoleDoor();

        var outcome = await door.ReturnAsync(Context(), default);

        outcome.Should().Be(IntakeDoorReturnOutcome.Returned, "the bell is a courtesy, not a gate");
        StoredLevel(External).Should().Be(Standard);
        _markers.Should().ContainKey(ConsoleReturn.BellMarker);
        _logs.AllText().Should().Contain(ConsoleReturn.BellCodes.NotCreated);

        _bellFault = null;
        (await door.ReturnAsync(Context(), default)).Should().Be(IntakeDoorReturnOutcome.Returned);
        _bells.Should().BeEmpty("never a second attempt: the first may have landed");
    }

    [Fact]
    public async Task ConsoleReturnAsync_WhenTheReleaseWriteFails_HoldsWithNothingReleased_AndNoBell()
    {
        _transactionFault = new System.Data.DBConcurrencyException("Test: a row changed since the plan.");

        var outcome = await ConsoleDoor().ReturnAsync(Context(), default);

        outcome.HoldCode.Should().Be(IntakeRunCodes.ReturnReleaseFailed);
        outcome.Detail.Should().Be("release_write_failed");
        NothingReleasedAndNothingPosted();
        _bells.Should().BeEmpty();
        _markers.Should().NotContainKey(ConsoleReturn.BellMarker);
    }

    [Theory]
    [InlineData("an approved version changed", "output_version_changed")]
    [InlineData("an output not at the harness's id", "output_id_mismatch")]
    public async Task ConsoleReturnAsync_AnOutputThatFailsItsChecks_HoldsAndReleasesNothing(string shape, string detail)
    {
        var door = ConsoleDoor();
        var context = Context();
        if (shape == "an approved version changed")
        {
            door.Versions[Clean] = "v2";
        }
        else
        {
            context = context with
            {
                DocumentIdsByRole = new Dictionary<string, Guid>(context.DocumentIdsByRole) { [NdaIntakeHarness.CleanRole] = SourceDocument },
            };
        }

        var outcome = await door.ReturnAsync(context, default);

        outcome.HoldCode.Should().Be(IntakeRunCodes.ReturnReleaseFailed);
        outcome.Detail.Should().Be(detail);
        _transactions.Should().BeEmpty();
        NothingReleasedAndNothingPosted();
        _bells.Should().BeEmpty("a held release sends no bell");
        _markers.Should().NotContainKey(ConsoleReturn.BellMarker);
    }

    // ── Task 043: the approval is for these files ───────────────────────────────────────────────────────────────

    public static TheoryData<bool, string, string?> ChangedFiles()
    {
        var data = new TheoryData<bool, string, string?>();
        foreach (var console in new[] { false, true })
        {
            data.Add(console, "nothing", null);
            data.Add(console, "a returned output names another item", "output_location_changed");
            data.Add(console, "a returned output is on another drive", "output_location_changed");
            data.Add(console, "the redline names another item", "output_location_changed");
            data.Add(console, "the redline names no file", "output_location_changed");
            data.Add(console, "the redline cannot be read", "output_unreadable");
        }

        return data;
    }

    private void ChangeAFile(string shape)
    {
        var other = Guid.NewGuid();
        _files.Versions[other] = ApprovedVersion; // the other item carries the same version label
        switch (shape)
        {
            case "a returned output names another item":
                IntakeOutputFiles.Point(_world, Clean, IntakeOutputFiles.Item(other));
                break;
            case "a returned output is on another drive":
                IntakeOutputFiles.Point(_world, Clean, drive: "drive-other");
                break;
            case "the redline names another item":
                IntakeOutputFiles.Point(_world, Redline, IntakeOutputFiles.Item(other));
                break;
            case "the redline names no file":
                _world.Set(Document, Redline, IntakeRunStore.DocumentItemId, null);
                break;
            case "the redline cannot be read":
                _world.FailingRowReadsOf(Document, Redline);
                break;
        }
    }

    [Theory]
    [MemberData(nameof(ChangedFiles))]
    public async Task ReturnAsync_AFileThatIsNotTheApprovedOne_HoldsAndReleasesNothing(bool console, string shape, string? detail)
    {
        ChangeAFile(shape);
        IntakeDoorReturnBase door = console ? ConsoleDoor() : Door();

        var outcome = await door.ReturnAsync(Context() with { ApprovedFiles = IntakeOutputFiles.Approved(External, Clean, Redline) }, default);

        outcome.Detail.Should().Be(detail);
        if (detail is null)
        {
            outcome.Should().Be(IntakeDoorReturnOutcome.Returned);
            return;
        }

        outcome.HoldCode.Should().Be(IntakeRunCodes.ReturnReleaseFailed);
        NothingReleasedAndNothingPosted(shape == "the redline cannot be read" ? Redline : null);
        _bells.Should().BeEmpty();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReturnAsync_ARunApprovedBeforeTheFilesWereStored_IsReturnedAsBefore(bool console)
    {
        ChangeAFile("a returned output names another item");
        IntakeDoorReturnBase door = console ? ConsoleDoor() : Door();

        (await door.ReturnAsync(Context() with { ApprovedFiles = null }, default)).Should().Be(IntakeDoorReturnOutcome.Returned);
    }

    // ── The outputs take over the Access Permission of the reviewed documents ───────────────────────────────────

    private void NarrowSource(Guid source, int level)
    {
        _world.Set(Document, source, InheritedAccessPermission.Column, new OptionSetValue(level));
        _world.Set(Document, source, AccessInheritance.Column, level == Standard ? null : AccessInheritance.OwnNarrowing(level).Serialize());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReturnAsync_WithALimitedSubject_ReturnsTheOutputsAtLimited_AndTellsTheRequester(bool console)
    {
        NarrowSource(SourceDocument, InheritedAccessPermission.Limited);
        IntakeDoorReturnBase door = console ? ConsoleDoor() : Door();

        (await door.ReturnAsync(Context(), default)).Should().Be(IntakeDoorReturnOutcome.Returned);

        foreach (var output in new[] { External, Clean })
        {
            StoredLevel(output).Should().Be(InheritedAccessPermission.Limited);
            RecordOf(output).OwnPermission.Should().Be(InheritedAccessPermission.Limited);
            RecordOf(output).OwnUntilReturn.Should().BeFalse();
        }

        StoredLevel(Redline).Should().Be(Restricted);
        (console ? _bells.Count : _posts.Count).Should().Be(1);
    }

    /// <summary>One delivery of the run, and what the handler does with a hold: its marker is stored on the run with it.</summary>
    private async Task<IntakeDoorReturnOutcome> DeliverAsync(IntakeDoorReturnBase door, bool withoutDocuments = false)
    {
        var outcome = await door.ReturnAsync(Context() with { WithoutDocuments = withoutDocuments }, default);
        if (outcome.Marker is { } marker)
            _markers[marker.Name] = marker.Value;
        return outcome;
    }

    /// <summary>What the requester was told, in order: the messages' text or the bells' body.</summary>
    private IEnumerable<string> Told(bool console) =>
        console ? _bells.Select(b => b.GetAttributeValue<string>("body")) : _posts.Select(p => p.Body);

    private void NarrowOutput(Guid output, int level)
    {
        _world.Set(Document, output, InheritedAccessPermission.Column, new OptionSetValue(level));
        _world.Set(Document, output, AccessInheritance.Column, AccessInheritance.OwnNarrowing(level).Serialize());
    }

    private void NothingReturned(IntakeDoorReturnOutcome outcome, string detail)
    {
        outcome.HoldCode.Should().Be(IntakeRunCodes.ReturnReleaseFailed);
        outcome.Detail.Should().Be(detail);
        _events.Should().BeEmpty("no transaction, no marker, no message and no bell");
        foreach (var output in new[] { External, Clean, Redline })
            StoredLevel(output).Should().NotBe(Standard);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReturnAsync_WithARestrictedSubject_Holds_ReleasesAndTellsNothing_AndHoldsAgainWhenNothingChanged(bool console)
    {
        NarrowSource(SourceDocument, Restricted);
        IntakeDoorReturnBase door = console ? ConsoleDoor() : Door();

        NothingReturned(await DeliverAsync(door), CoreAncestorResolver.ReturnReleaseHoldCodes.SubjectRestricted);
        NothingReturned(await DeliverAsync(door), CoreAncestorResolver.ReturnReleaseHoldCodes.SubjectRestricted);

        (await ExternalListingAsync()).Should().BeEmpty();
        _markers.Should().BeEmpty();
    }

    [Theory]
    [InlineData(false, InheritedAccessPermission.Standard)]
    [InlineData(true, InheritedAccessPermission.Standard)]
    [InlineData(false, InheritedAccessPermission.Limited)]
    [InlineData(true, InheritedAccessPermission.Limited)]
    public async Task ReturnAsync_AgainAfterTheSubjectsLevelWasChanged_ReturnsAtTheNewLevel_ChangesNoSubject_AndTellsOnce(bool console, int level)
    {
        NarrowSource(SourceDocument, Restricted);
        IntakeDoorReturnBase door = console ? ConsoleDoor() : Door();
        (await DeliverAsync(door)).HoldCode.Should().NotBeNull();
        NarrowSource(SourceDocument, level);

        (await DeliverAsync(door)).Should().Be(IntakeDoorReturnOutcome.Returned);
        (await DeliverAsync(door)).Should().Be(IntakeDoorReturnOutcome.Returned);

        StoredLevel(External).Should().Be(level);
        StoredLevel(SourceDocument).Should().Be(level, "the return changes no subject");
        _transactions.Should().ContainSingle().Which.Should().BeEquivalentTo([External, Clean]);
        Told(console).Should().Equal(console ? $"The documents are on request {RequestNumber}." : $"{FrontDoorReturn.MessageText} Request {RequestNumber}.");
    }

    [Theory]
    [InlineData(false, false, InheritedAccessPermission.Limited)]
    [InlineData(false, true, InheritedAccessPermission.Limited)]
    [InlineData(true, false, InheritedAccessPermission.Restricted)]
    [InlineData(true, true, InheritedAccessPermission.Restricted)]
    public async Task ReturnAsync_WithASubjectLinkedToAStricterMatterThanTheRequest_Holds_AndEndsEitherWay(bool console, bool withoutDocuments, int level)
    {
        var matter = Guid.NewGuid();
        _world.OrdinaryRoot("sprk_matter", matter);
        _world.Set("sprk_matter", matter, InheritedAccessPermission.Column, new OptionSetValue(level));
        _world.Set(Document, SourceDocument, "sprk_matter", new EntityReference("sprk_matter", matter));
        IntakeDoorReturnBase door = console ? ConsoleDoor() : Door();

        NothingReturned(await DeliverAsync(door), CoreAncestorResolver.ReturnReleaseHoldCodes.LooserWhereFiled);
        NothingReturned(await DeliverAsync(door), CoreAncestorResolver.ReturnReleaseHoldCodes.LooserWhereFiled);
        _markers.Should().BeEmpty();

        if (!withoutDocuments)
            _world.Set("sprk_matter", matter, InheritedAccessPermission.Column, new OptionSetValue(Standard));
        (await DeliverAsync(door, withoutDocuments)).Should().Be(IntakeDoorReturnOutcome.Returned);

        _transactions.Should().HaveCount(withoutDocuments ? 0 : 1);
        StoredLevel(External).Should().Be(withoutDocuments ? Restricted : Standard);
        Told(console).Should().ContainSingle().Which.Contains("No documents are returned", StringComparison.Ordinal).Should().Be(withoutDocuments);
    }

    [Theory]
    [InlineData(false, InheritedAccessPermission.Limited)]
    [InlineData(false, InheritedAccessPermission.Restricted)]
    [InlineData(true, InheritedAccessPermission.Limited)]
    [InlineData(true, InheritedAccessPermission.Restricted)]
    public async Task ReturnAsync_WithEveryOutputNarrowedByHand_Holds_AndTellsNothing(bool console, int level)
    {
        NarrowOutput(External, level);
        NarrowOutput(Clean, level);
        IntakeDoorReturnBase door = console ? ConsoleDoor() : Door();

        NothingReturned(await DeliverAsync(door), CoreAncestorResolver.ReturnReleaseHoldCodes.KeptByHand);
        NothingReturned(await DeliverAsync(door), CoreAncestorResolver.ReturnReleaseHoldCodes.KeptByHand);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(true, false)]
    public async Task ReturnAsync_WithOneOutputNarrowedByHand_ReturnsTheOther_AndSpeaksOfTheResultOnly(bool console, bool numbered)
    {
        if (!numbered)
            _world.Set(IntakeRunStore.RequestEntity, RequestId, "sprk_servicerequestnumber", null);
        NarrowOutput(Clean, Restricted);
        IntakeDoorReturnBase door = console ? ConsoleDoor() : Door();

        (await DeliverAsync(door)).Should().Be(IntakeDoorReturnOutcome.Returned);

        StoredLevel(External).Should().Be(Standard);
        StoredLevel(Clean).Should().Be(Restricted);
        Told(console).Should().Equal((console, numbered) switch
        {
            (true, true) => $"The result is on request {RequestNumber}.",
            (true, false) => "The result is on the request.",
            (false, true) => $"Your request has been reviewed; the result is on the request. Request {RequestNumber}.",
            (false, false) => "Your request has been reviewed; the result is on the request.",
        });
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(true, false)]
    public async Task ReturnAsync_WithoutDocuments_ReleasesNothing_AndTellsTheRequesterOnce_OverARetry(bool console, bool numbered)
    {
        if (!numbered)
            _world.Set(IntakeRunStore.RequestEntity, RequestId, "sprk_servicerequestnumber", null);
        NarrowSource(SourceDocument, Restricted);
        IntakeDoorReturnBase door = console ? ConsoleDoor() : Door();

        (await DeliverAsync(door, withoutDocuments: true)).Should().Be(IntakeDoorReturnOutcome.Returned);
        (await DeliverAsync(door, withoutDocuments: true)).Should().Be(IntakeDoorReturnOutcome.Returned);

        _transactions.Should().BeEmpty();
        foreach (var output in new[] { External, Clean, Redline })
            StoredLevel(output).Should().Be(Restricted);
        (await ExternalListingAsync()).Should().BeEmpty();
        Told(console).Should().Equal((console, numbered) switch
        {
            (true, true) => $"No documents are returned with request {RequestNumber}.",
            (true, false) => "No documents are returned with it.",
            (false, true) => $"Your request has been reviewed. No documents are returned with it. Request {RequestNumber}.",
            (false, false) => "Your request has been reviewed. No documents are returned with it.",
        });
        _events.Should().HaveCount(2).And.Subject.First().Should().StartWith("marker:", "the marker is written before the message");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ReturnAsync_NothingToReturn_TheConsoleSendsOneBell_AndReleasesNothing(bool numbered)
    {
        if (!numbered)
            _world.Set(IntakeRunStore.RequestEntity, RequestId, "sprk_servicerequestnumber", null);
        var door = ConsoleDoor();

        (await door.ReturnAsync(Context() with { NothingToReturn = true }, default)).Should().Be(IntakeDoorReturnOutcome.Returned);
        (await door.ReturnAsync(Context() with { NothingToReturn = true }, default)).Should().Be(IntakeDoorReturnOutcome.Returned);

        var bell = _bells.Should().ContainSingle().Subject;
        bell.GetAttributeValue<string>("title").Should().Be("Your report was sent to docketing", "nobody reviewed it yet");
        bell.GetAttributeValue<string>("body").Should().Be(
            "Your report was received and sent to docketing for review. Nothing is docketed until a person confirms it."
            + (numbered ? $" Request {RequestNumber}." : string.Empty));
        _transactions.Should().BeEmpty();
        foreach (var output in new[] { External, Clean, Redline })
            StoredLevel(output).Should().Be(Restricted);
    }

    [Fact]
    public async Task CopilotReturnAsync_NothingToReturn_SendsOneBell_OverARepeat_AndReleasesNothing()
    {
        var entities = Entities();
        var door = new CopilotTestDoor(this, new CoreAncestorResolver(entities, SecureChildShareWorld.ColumnProbe(), _logs.CreateLogger<CoreAncestorResolver>()), entities);

        (await door.ReturnAsync(Context() with { NothingToReturn = true }, default)).Should().Be(IntakeDoorReturnOutcome.Returned);
        (await door.ReturnAsync(Context() with { NothingToReturn = true }, default)).Should().Be(IntakeDoorReturnOutcome.Returned);

        _bells.Should().ContainSingle().Which.GetAttributeValue<string>("title").Should().Be("Your report was sent to docketing");
        _transactions.Should().BeEmpty();
    }

    [Fact]
    public async Task ReturnAsync_NothingToReturn_TheFrontDoorPostsNoMessage_BecauseNobodyApprovedTheRun()
    {
        (await Door().ReturnAsync(Context() with { NothingToReturn = true }, default)).Should().Be(IntakeDoorReturnOutcome.Returned);

        _events.Should().BeEmpty("no release, no marker and no message");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReturnAsync_WithoutDocuments_WithAnOutputAlreadyOpen_Holds_AndTellsNothing(bool console)
    {
        _world.Set(Document, External, InheritedAccessPermission.Column, new OptionSetValue(Standard));
        IntakeDoorReturnBase door = console ? ConsoleDoor() : Door();

        var outcome = await DeliverAsync(door, withoutDocuments: true);

        outcome.HoldCode.Should().Be(IntakeRunCodes.ReturnReleaseFailed);
        outcome.Detail.Should().Be(CoreAncestorResolver.ReturnReleaseHoldCodes.AlreadyReturned);
        _events.Should().BeEmpty();
    }

    [Fact]
    public async Task ReturnAsync_WithoutDocuments_ARefusedPost_HoldsWithoutTheReleasedMarker_AndTheRetryPostsOnce()
    {
        NarrowSource(SourceDocument, Restricted);
        var door = Door();
        door.PostFault = new SdapProblemException("communication.thread_unavailable", "Thread unavailable", statusCode: 503);
        (await DeliverAsync(door, withoutDocuments: true)).Detail.Should().Be("message_not_posted");
        _markers.Should().BeEmpty();
        door.PostFault = null;

        (await DeliverAsync(door, withoutDocuments: true)).Should().Be(IntakeDoorReturnOutcome.Returned);

        _posts.Should().ContainSingle();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReturnAsync_AfterALimitedReleaseWhoseMessageFailed_AndTheSubjectOpened_TheRunNeitherStopsNorEndsWithoutDocuments(bool without)
    {
        NarrowSource(SourceDocument, InheritedAccessPermission.Limited);
        var door = Door();
        door.PostFault = new SdapProblemException("communication.thread_unavailable", "Thread unavailable", statusCode: 503);
        (await DeliverAsync(door)).HoldCode.Should().Be(IntakeRunCodes.ReturnMessageFailed);
        _markers.Should().ContainKey(IntakeDoorReturnBase.ReleasedMarker);
        door.PostFault = null;
        NarrowSource(SourceDocument, Standard);

        var outcome = await DeliverAsync(door, without);

        if (without)
        {
            outcome.Detail.Should().Be(CoreAncestorResolver.ReturnReleaseHoldCodes.AlreadyReturned);
            _posts.Should().BeEmpty();
        }
        else
        {
            outcome.Should().Be(IntakeDoorReturnOutcome.Returned);
            Told(console: false).Should().ContainSingle().Which.Should().StartWith(FrontDoorReturn.SomeReturnedText);
        }

        _transactions.Should().ContainSingle();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReturnAsync_WithoutDocuments_AfterALimitedReleaseThatStoredNothing_AndTheSubjectOpened_HoldsUntilTheOutputsAreClosed(bool console)
    {
        // The release landed at Limited; the delivery ended before the message and before any marker was stored.
        NarrowSource(SourceDocument, InheritedAccessPermission.Limited);
        IntakeDoorReturnBase door = console ? ConsoleDoor() : Door();
        _markerWriteFault = new TimeoutException("Test: the run write timed out.");
        await FluentActions.Awaiting(() => DeliverAsync(door)).Should().ThrowAsync<TimeoutException>();
        StoredLevel(External).Should().Be(InheritedAccessPermission.Limited);
        _markers.Should().BeEmpty();
        NarrowSource(SourceDocument, Standard);

        var open = await DeliverAsync(door, withoutDocuments: true);

        open.HoldCode.Should().Be(IntakeRunCodes.ReturnReleaseFailed);
        open.Detail.Should().Be(CoreAncestorResolver.ReturnReleaseHoldCodes.AlreadyReturned);
        Told(console).Should().BeEmpty();

        NarrowOutput(External, Restricted);
        NarrowOutput(Clean, Restricted);
        (await DeliverAsync(door, withoutDocuments: true)).Should().Be(IntakeDoorReturnOutcome.Returned);
        (await DeliverAsync(door, withoutDocuments: true)).Should().Be(IntakeDoorReturnOutcome.Returned);
        Told(console).Should().Equal(console
            ? $"No documents are returned with request {RequestNumber}."
            : $"{IntakeDoorReturnBase.WithoutDocumentsText} Request {RequestNumber}.");
    }

    /// <summary>The Front Door's release landed, its message was refused, and the released marker is stored.</summary>
    private async Task<TestDoor> ReleasedWithoutItsMessageAsync()
    {
        var door = Door();
        door.PostFault = new SdapProblemException("communication.thread_unavailable", "Thread unavailable", statusCode: 503);
        (await DeliverAsync(door)).HoldCode.Should().Be(IntakeRunCodes.ReturnMessageFailed);
        _markers.Should().ContainKey(IntakeDoorReturnBase.ReleasedMarker);
        door.PostFault = null;
        return door;
    }

    [Fact]
    public async Task ReturnAsync_AfterAReleaseWhoseMessageFailed_AndTheSubjectRestricted_CanEndWithoutDocumentsOnceTheOutputsAreClosed()
    {
        var door = await ReleasedWithoutItsMessageAsync();
        NarrowSource(SourceDocument, Restricted);
        (await DeliverAsync(door)).Detail.Should().Be(CoreAncestorResolver.ReturnReleaseHoldCodes.LooserThanSubject);

        NarrowOutput(External, Restricted);
        NarrowOutput(Clean, Restricted);
        (await DeliverAsync(door)).Detail.Should().Be(CoreAncestorResolver.ReturnReleaseHoldCodes.SubjectRestricted);
        _posts.Should().BeEmpty();

        (await DeliverAsync(door, withoutDocuments: true)).Should().Be(IntakeDoorReturnOutcome.Returned);
        (await DeliverAsync(door, withoutDocuments: true)).Should().Be(IntakeDoorReturnOutcome.Returned);
        Told(console: false).Should().Equal($"{IntakeDoorReturnBase.WithoutDocumentsText} Request {RequestNumber}.");
        _transactions.Should().ContainSingle("only the first release wrote");
    }

    [Fact]
    public async Task ReturnAsync_AfterAReleaseWhoseMessageFailed_AndEveryOutputClosedByHand_HoldsForADecision_AndTellsNothing()
    {
        var door = await ReleasedWithoutItsMessageAsync();
        NarrowOutput(External, Restricted);
        NarrowOutput(Clean, Restricted);

        var outcome = await DeliverAsync(door);

        outcome.HoldCode.Should().Be(IntakeRunCodes.ReturnReleaseFailed);
        outcome.Detail.Should().Be(CoreAncestorResolver.ReturnReleaseHoldCodes.KeptByHand);
        _posts.Should().BeEmpty();
    }

    [Fact]
    public async Task ReturnAsync_AfterAReleaseWhoseMessageFailed_WithOneOutputStillOpen_SpeaksOfTheResultOnly()
    {
        NarrowSource(SourceDocument, InheritedAccessPermission.Limited);
        var door = await ReleasedWithoutItsMessageAsync();
        NarrowSource(SourceDocument, Standard);
        NarrowOutput(Clean, Restricted);

        (await DeliverAsync(door)).Should().Be(IntakeDoorReturnOutcome.Returned, "the other output is on the request at Limited");

        Told(console: false).Should().Equal($"{FrontDoorReturn.SomeReturnedText} Request {RequestNumber}.");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReturnAsync_WhenASubjectsLevelCannotBeTold_HoldsTheRun_AndTheReDriveReturns(bool console)
    {
        _world.Set(Document, SourceDocument, AccessInheritance.Column, "{not json");
        IntakeDoorReturnBase door = console ? ConsoleDoor() : Door();

        var outcome = await door.ReturnAsync(Context(), default);

        outcome.HoldCode.Should().Be(IntakeRunCodes.ReturnReleaseFailed);
        outcome.Detail.Should().Be(CoreAncestorResolver.ReturnReleaseHoldCodes.SubjectLevelUnknown);
        NothingReleasedAndNothingPosted();
        _bells.Should().BeEmpty();

        _world.Set(Document, SourceDocument, AccessInheritance.Column, null);
        (await door.ReturnAsync(Context(), default)).Should().Be(IntakeDoorReturnOutcome.Returned);
        StoredLevel(External).Should().Be(Standard);
    }

    [Fact]
    public async Task ReturnAsync_TwoSubjects_OneLimited_ReturnsEveryOutputAtLimited_InOneTransaction()
    {
        var door = TwoSubjectDoor();
        NarrowSource(SecondSource, InheritedAccessPermission.Limited);

        (await door.ReturnAsync(TwoSubjectContext(), default)).Should().Be(IntakeDoorReturnOutcome.Returned);

        _transactions.Should().ContainSingle();
        foreach (var output in new[] { External, Clean, External1, Clean1 })
            StoredLevel(output).Should().Be(InheritedAccessPermission.Limited);
    }

    [Fact]
    public async Task ReturnAsync_AReDriveAfterALimitedRelease_WritesNothingAgain_AndPostsTheMessage()
    {
        NarrowSource(SourceDocument, InheritedAccessPermission.Limited);
        var door = Door();
        door.PostFault = new SdapProblemException("communication.thread_unavailable", "Thread unavailable", statusCode: 503);
        (await door.ReturnAsync(Context(), default)).HoldCode.Should().Be(IntakeRunCodes.ReturnMessageFailed);
        _transactions.Should().ContainSingle();
        door.PostFault = null;

        (await door.ReturnAsync(Context(), default)).Should().Be(IntakeDoorReturnOutcome.Returned);

        _transactions.Should().ContainSingle("the outputs were released by the first attempt");
        _posts.Should().ContainSingle();
        StoredLevel(External).Should().Be(InheritedAccessPermission.Limited);
    }

    // ── The handler (criterion 5, the hold; criterion 6, the marker across deliveries) ───────────────────────────

    [Fact]
    public async Task ProcessAsync_DoorHolds_HoldsTheRunAtReturn_NotReturned_AndTheReDriveCompletes()
    {
        var bed = new IntakeRunTestBed();
        var runId = await bed.CreateRunAsync();
        await bed.CreateHandler().ProcessAsync(IntakeRunTestBed.Job(runId), CancellationToken.None);
        bed.Approve(runId);
        bed.Door.HoldWith = IntakeRunCodes.ReturnReleaseFailed;

        var held = await bed.CreateHandler().ProcessAsync(IntakeRunTestBed.Job(runId), CancellationToken.None);

        held.Status.Should().Be(JobStatus.Poisoned);
        bed.RunStatus(runId).Should().Be((int)ProcessingJobStatus.InProgress, "held is neither Failed nor Completed");
        bed.Dataverse.Get(IntakeRunStore.RunEntity, runId).GetAttributeValue<string>(IntakeRunStore.RunErrorCode)
            .Should().Be(IntakeRunCodes.ReturnReleaseFailed);
        bed.RequestStage().Should().NotBe(IntakeRequestStages.Returned, "nothing is reported as returned that was not");

        bed.Door.HoldWith = null;
        var redriven = await bed.CreateHandler().ProcessAsync(IntakeRunTestBed.Job(runId), CancellationToken.None);

        redriven.Status.Should().Be(JobStatus.Completed);
        bed.RequestStage().Should().Be(IntakeRequestStages.Returned);
        bed.Door.Keys.Should().HaveCount(2, "the re-drive calls the door again");
    }

    [Fact]
    public async Task ProcessAsync_TheDoorsMarker_IsStoredOnTheRun_AndGivenToTheNextDelivery()
    {
        var bed = new IntakeRunTestBed();
        var runId = await bed.CreateRunAsync();
        await bed.CreateHandler().ProcessAsync(IntakeRunTestBed.Job(runId), CancellationToken.None);
        bed.Approve(runId);
        var door = new MarkerWritingDoor();

        (await bed.CreateHandler(door).ProcessAsync(IntakeRunTestBed.Job(runId), CancellationToken.None)).Status.Should().Be(JobStatus.Poisoned);

        bed.Run(runId).State.Markers.Should().Contain(FrontDoorReturn.MessageMarker, FrontDoorReturn.MessageKey(runId));
        door.HoldFirst = false;
        (await bed.CreateHandler(door).ProcessAsync(IntakeRunTestBed.Job(runId), CancellationToken.None)).Status.Should().Be(JobStatus.Completed);
        door.MarkersSeen[^1].Should().Contain(FrontDoorReturn.MessageMarker, FrontDoorReturn.MessageKey(runId),
            "the re-drive's door sees the marker the first delivery wrote");
    }

    // ── seams ────────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>The REAL run store over the test's Dataverse (the doors read an output's location through it).</summary>
    private static IntakeRunStore StoreOver(IGenericEntityService entities)
    {
        var bed = new IntakeRunTestBed();
        return new IntakeRunStore(entities, bed.Ownership.Object, bed.Signals.Object, bed.Status.Notifier, TimeProvider.System,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<IntakeRunStore>.Instance);
    }

    /// <summary>The door, with its provenance, author and post seams and its SPE files answered by the test.</summary>
    private sealed class TestDoor(FrontDoorReturnTests test, CoreAncestorResolver release, IGenericEntityService entities)
        : FrontDoorReturn(StoreOver(entities), test._files.Object, release, null!, null!, null!, entities, test._logs.CreateLogger<FrontDoorReturn>())
    {
        public Dictionary<Guid, string?> Versions => test._files.Versions;
        public HashSet<Guid> CreatedByTheBff { get; } = [External, Clean, Redline];
        public Guid? Author { get; set; } = Attorney;
        public Exception? PostFault { get; set; }

        internal override Task<bool> IsCreatedByTheBffIdentityAsync(Entity row, CancellationToken ct) =>
            Task.FromResult(CreatedByTheBff.Contains(row.Id));

        internal override Task<Guid?> ResolveAuthorUserAsync(Guid requestId, CancellationToken ct) => Task.FromResult(Author);

        internal override Task PostMessageAsync(Guid requestId, string body, CallerPrincipal author, CancellationToken ct)
        {
            if (PostFault is { } fault)
                throw fault;
            test._events.Add("post");
            test._posts.Add((requestId, body, author));
            return Task.CompletedTask;
        }
    }

    /// <summary>Task 022: the Console door, with the same SPE-version and provenance seams answered by the test; the submitter read and
    /// the bell are the REAL ones over this world (the <c>appnotification</c> create is captured in <see cref="_bells"/>).</summary>
    private sealed class ConsoleTestDoor(FrontDoorReturnTests test, CoreAncestorResolver release, IGenericEntityService entities)
        : ConsoleReturn(StoreOver(entities), test._files.Object, release, null!, entities,
            new Sprk.Bff.Api.Services.NotificationService(entities, test._logs.CreateLogger<Sprk.Bff.Api.Services.NotificationService>()),
            test._logs.CreateLogger<ConsoleReturn>())
    {
        public Dictionary<Guid, string?> Versions => test._files.Versions;

        internal override Task<bool> IsCreatedByTheBffIdentityAsync(Entity row, CancellationToken ct) =>
            Task.FromResult(row.Id is var id && (id == External || id == Clean || id == Redline));
    }

    /// <summary>Task 044: the Copilot door, with the same seams as <see cref="ConsoleTestDoor"/>.</summary>
    private sealed class CopilotTestDoor(FrontDoorReturnTests test, CoreAncestorResolver release, IGenericEntityService entities)
        : CopilotReturn(StoreOver(entities), test._files.Object, release, null!, entities,
            new Sprk.Bff.Api.Services.NotificationService(entities, test._logs.CreateLogger<Sprk.Bff.Api.Services.NotificationService>()),
            test._logs.CreateLogger<ConsoleReturn>())
    {
        internal override Task<bool> IsCreatedByTheBffIdentityAsync(Entity row, CancellationToken ct) =>
            Task.FromResult(row.Id is var id && (id == External || id == Clean || id == Redline));
    }

    /// <summary>A door that writes the message marker through the handler's fenced write, then holds once.</summary>
    private sealed class MarkerWritingDoor : IIntakeDoorReturn
    {
        public bool HoldFirst { get; set; } = true;
        public List<IReadOnlyDictionary<string, string>> MarkersSeen { get; } = new();
        public int Channel => IntakeChannels.FrontDoor;

        public async Task<IntakeDoorReturnOutcome> ReturnAsync(IntakeReturnContext context, CancellationToken cancellationToken)
        {
            MarkersSeen.Add(context.Markers);
            if (!context.Markers.ContainsKey(FrontDoorReturn.MessageMarker))
                await context.WriteMarkerAsync(FrontDoorReturn.MessageMarker, FrontDoorReturn.MessageKey(context.RunId), cancellationToken);
            return HoldFirst ? IntakeDoorReturnOutcome.Held(IntakeRunCodes.ReturnMessageFailed, "message_outcome_unknown") : IntakeDoorReturnOutcome.Returned;
        }
    }

    // ── harness ──────────────────────────────────────────────────────────────────────────────────────────────────

    private TestDoor Door()
    {
        var entities = Entities();
        return new TestDoor(this, new CoreAncestorResolver(entities, SecureChildShareWorld.ColumnProbe(), _logs.CreateLogger<CoreAncestorResolver>()), entities);
    }

    private ConsoleTestDoor ConsoleDoor()
    {
        var entities = Entities();
        return new ConsoleTestDoor(this, new CoreAncestorResolver(entities, SecureChildShareWorld.ColumnProbe(), _logs.CreateLogger<CoreAncestorResolver>()), entities);
    }

    /// <summary>The Return context the handler builds for an approved run whose outputs the harness filed.</summary>
    private IntakeReturnContext Context() => new()
    {
        RequestId = RequestId,
        RunId = RunId,
        IdempotencyKey = $"intake-return:{RunId:N}",
        DocumentIdsByRole = new Dictionary<string, Guid>
        {
            [NdaIntakeHarness.RedlineRole] = Redline,
            [NdaIntakeHarness.ExternalRole] = External,
            [NdaIntakeHarness.CleanRole] = Clean,
        },
        ReturnDocumentRoles = NdaIntakeHarness.ReturnRoles,
        SubjectDocumentIds = [SourceDocument],
        ApprovedVersions = new Dictionary<Guid, string> { [Redline] = ApprovedVersion, [External] = ApprovedVersion, [Clean] = ApprovedVersion },
        Markers = new Dictionary<string, string>(_markers, StringComparer.Ordinal),
        WriteMarkerAsync = (name, key, _) =>
        {
            if (_markerWriteFault is { } fault)
            {
                _markerWriteFault = null; // throws once
                throw fault;
            }

            _events.Add($"marker:{name}={key ?? "null"}");
            if (key is null)
                _markers.Remove(name);
            else
                _markers[name] = key;
            return Task.CompletedTask;
        },
    };

    /// <summary>Task 021c-3: the door of a run with two subject documents, subject 1's three outputs filed and approved too (call once
    /// per test: it files them).</summary>
    private TestDoor TwoSubjectDoor()
    {
        var door = Door();
        _world.OrdinaryChild(Document, SecondSource);
        foreach (var output in new[] { External1, Clean1, Redline1 })
        {
            PlantOutput(output);
            door.Versions[output] = ApprovedVersion;
            door.CreatedByTheBff.Add(output);
        }

        return door;
    }

    /// <summary>Task 021c-3: the Return context of a run with two subjects: every output at its scoped key, all six approved.</summary>
    private IntakeReturnContext TwoSubjectContext()
    {
        var context = Context();
        var byRole = new Dictionary<string, Guid>(context.DocumentIdsByRole, StringComparer.OrdinalIgnoreCase)
        {
            [IntakeSubjectKeys.Scope(NdaIntakeHarness.RedlineRole, 1)] = Redline1,
            [IntakeSubjectKeys.Scope(NdaIntakeHarness.ExternalRole, 1)] = External1,
            [IntakeSubjectKeys.Scope(NdaIntakeHarness.CleanRole, 1)] = Clean1,
        };
        var approved = new Dictionary<Guid, string>(context.ApprovedVersions)
        {
            [Redline1] = ApprovedVersion,
            [External1] = ApprovedVersion,
            [Clean1] = ApprovedVersion,
        };
        return context with { DocumentIdsByRole = byRole, ApprovedVersions = approved, SubjectCount = 2, SubjectDocumentIds = [SourceDocument, SecondSource] };
    }

    private void NothingReleasedForTwoSubjects(Guid? recordUnreadable = null)
    {
        NothingReleasedAndNothingPosted(recordUnreadable);
        foreach (var output in new[] { External1, Clean1, Redline1 })
        {
            StoredLevel(output).Should().Be(Restricted);
            if (output != recordUnreadable)
                RecordOf(output).OwnUntilReturn.Should().BeTrue();
        }
    }

    /// <summary>An output as the NDA harness creates it (task 015a): Restricted, with the until-return hold, filed on the request.</summary>
    private void PlantOutput(Guid id)
    {
        var create = new CreateDocumentRequest { Name = "output", ContainerId = "container" };
        NdaIntakeHarness.RestrictUntilReturn(create);
        _world.OrdinaryChild(Document, id);
        if (create.AccessPermission is { } level)
            _world.Set(Document, id, InheritedAccessPermission.Column, new OptionSetValue(level));
        _world.Set(Document, id, AccessInheritance.Column, create.AccessInheritanceRecord);
        _world.Set(Document, id, IntakeRunStore.DocumentRequest, new EntityReference(IntakeRunStore.RequestEntity, RequestId));
        IntakeOutputFiles.Point(_world, id);
    }

    /// <summary>
    /// The request's documents the external requester's listing shows: every document filed on the request, decided by the
    /// production narrowing (<see cref="ExternalDocumentNarrowing"/>) over its rows as the module reads them.
    /// </summary>
    private Task<IReadOnlyList<Guid>> ExternalListingAsync() => ExternalListingAsync([SourceDocument, External, Clean, Redline]);

    private async Task<IReadOnlyList<Guid>> ExternalListingAsync(Guid[] ids)
    {
        var rows = ids
            .Select(id => ExternalDocumentNarrowing.FromEntity(_world.Retrieve(Document, id, ExternalDocumentNarrowing.FetchAttributes.ToArray())))
            .ToList();
        var decided = await ExternalDocumentNarrowing.DecideAsync(rows, NoRead, default);
        decided.Faulted.Should().BeFalse();
        return ids.Where(decided.IsVisible).ToList();
    }

    private static Task<IReadOnlyList<Dictionary<string, JsonElement>>> NoRead(string set, string odata, CancellationToken ct) =>
        throw new InvalidOperationException($"No read was expected ({set}): the outputs have no parent document or communication.");

    private IGenericEntityService Entities()
    {
        var entities = SecureChildShareWorld.EntitiesOver(() => _world);
        entities
            .Setup(e => e.ExecuteTransactionAsync(It.IsAny<IReadOnlyList<OrganizationRequest>>(), It.IsAny<CancellationToken>()))
            .Returns((IReadOnlyList<OrganizationRequest> requests, CancellationToken _) =>
            {
                _events.Add("transaction");
                var updates = requests.Cast<Microsoft.Xrm.Sdk.Messages.UpdateRequest>().ToList();
                _transactions.Add(updates.Select(u => u.Target.Id).ToList());
                if (_transactionFault is { } fault)
                    throw fault; // the transaction failed: nothing landed
                ApplyAllOrNothing(updates);
                return Task.CompletedTask;
            });
        entities
            .Setup(e => e.CreateAsync(It.Is<Entity>(n => n.LogicalName == "appnotification"), It.IsAny<CancellationToken>()))
            .Returns((Entity notification, CancellationToken _) =>
            {
                if (_bellFault is { } fault)
                    throw fault; // the create failed (its outcome unknown to the caller)
                _events.Add("bell");
                _bells.Add(notification);
                return Task.FromResult(Guid.NewGuid());
            });
        return entities.Object;
    }

    /// <summary>Dataverse's ExecuteTransaction over this world: each conditional update in order; a failure rolls back the ones before it.</summary>
    private void ApplyAllOrNothing(IReadOnlyList<Microsoft.Xrm.Sdk.Messages.UpdateRequest> updates)
    {
        string[] columns = [InheritedAccessPermission.Column, AccessInheritance.Column, "versionnumber"];
        var before = updates
            .Select(u => (u.Target.LogicalName, u.Target.Id, Values: columns.Select(c => _world.ValueOf<object>(u.Target.LogicalName, u.Target.Id, c)).ToArray()))
            .ToList();
        try
        {
            foreach (var update in updates)
            {
                if (update.Target.Id == _failWriteOf)
                    throw new InvalidOperationException("Test: Dataverse refused an update of the transaction.");
                _world.UpdateIfVersion(update.Target.LogicalName, update.Target.Id, update.Target.RowVersion,
                    update.Target.Attributes.ToDictionary(a => a.Key, a => a.Value));
            }
        }
        catch
        {
            foreach (var (table, id, values) in before)
                for (var i = 0; i < columns.Length; i++)
                    _world.Set(table, id, columns[i], values[i]);
            throw;
        }
    }

    private void NothingReleasedAndNothingPosted(Guid? recordUnreadable = null)
    {
        foreach (var output in new[] { External, Clean, Redline })
        {
            StoredLevel(output).Should().Be(Restricted);
            if (output != recordUnreadable)
                RecordOf(output).OwnUntilReturn.Should().BeTrue();
        }

        _posts.Should().BeEmpty();
        _markers.Should().NotContainKey(FrontDoorReturn.MessageMarker);
    }

    private int? StoredLevel(Guid document) => _world.ValueOf<OptionSetValue>(Document, document, InheritedAccessPermission.Column)?.Value;

    private AccessInheritance RecordOf(Guid document)
    {
        var (record, unreadable) = AccessInheritance.Parse(_world.ValueOf<string>(Document, document, AccessInheritance.Column));
        unreadable.Should().BeFalse();
        return record!;
    }
}
