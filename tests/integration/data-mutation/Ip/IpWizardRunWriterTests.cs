using System.Data;
using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.RecordCreation;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 037b (slice b1): <see cref="IpWizardRunWriter"/>, the one writer of <c>sprk_ipwizardrun</c>. A run row binds
/// to (family, run id), never to a person (uac-r2 2026-12-11, run-binding): the same id with the same family, basis, action and inputs
/// finds the row whoever asks (a retry, or a completer); the same id with another family, basis, action or changed inputs is one
/// outcome with no reason and nothing written. The row is owned through the resolver as a child of its family; a refused owner writes
/// nothing. Progress is conditional on the row version; a Completed run is final; the completer is set once.
/// </summary>
/// <remarks>The application's Dataverse is the module boundary: a scripted <see cref="IGenericEntityService"/> that holds the rows as
/// state, enforces the run id key (a second create of one id is the platform's duplicate-key fault) and the row version. KEEP path:
/// tests/integration/data-mutation (ADR-038).</remarks>
public sealed class IpWizardRunWriterTests
{
    private static readonly Guid RunId = Guid.Parse("037b1000-0000-4000-8000-0000000000a1");
    private static readonly Guid FamilyId = Guid.Parse("037b1000-0000-4000-8000-0000000000f1");
    private static readonly Guid OtherFamilyId = Guid.Parse("037b1000-0000-4000-8000-0000000000f2");
    private static readonly Guid BasisId = Guid.Parse("037b1000-0000-4000-8000-0000000000b0");
    private static readonly Guid OtherBasisId = Guid.Parse("037b1000-0000-4000-8000-0000000000b2");
    private static readonly Guid UserA = Guid.Parse("037b1000-0000-4000-8000-00000000000a");
    private static readonly Guid UserB = Guid.Parse("037b1000-0000-4000-8000-00000000000b");
    private static readonly Guid UserC = Guid.Parse("037b1000-0000-4000-8000-00000000000c");
    private const string Marker = "MARKER-TITLE-NEVER-LOGGED";
    private static readonly string Inputs = $$"""{"members":[{"office":"DE","filingType":"x"}],"note":"{{Marker}}"}""";

    private readonly RunWorld _world = new();
    private readonly RecordOwnershipResolverDouble _resolver = new();
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 11, 10, 0, 0, TimeSpan.Zero));
    private readonly ListLogger _log = new();

    private IpWizardRunWriter Writer() => new(_world.Entities.Object, _resolver, _time, _log);

    private static IpWizardRunStart Start(
        Guid? family = null, Guid? basis = null, string action = "paris-filing", Guid? by = null, string? inputs = null, int members = 1) =>
        new(RunId, family ?? FamilyId, basis ?? BasisId, action, by ?? UserA, inputs ?? Inputs, members);

    // =====================================================================================
    // Start
    // =====================================================================================

    [Fact]
    public async Task ANewRun_IsWritten_Started_OwnedThroughTheResolverAsTheFamilysChild_WithTheServersHash()
    {
        var result = await Writer().StartRowAsync(Start(), CancellationToken.None);

        result.Outcome.Should().Be(IpWizardRunStartOutcome.Created);
        var row = _world.Rows.Should().ContainSingle().Subject;
        row.LogicalName.Should().Be("sprk_ipwizardrun");
        row.GetAttributeValue<string>("sprk_runid").Should().Be(RunId.ToString("D"));
        row.GetAttributeValue<string>("sprk_name").Should().Be($"Wizard run {RunId:D}");
        row.GetAttributeValue<EntityReference>("sprk_regardingipfamily").Should().Be(new EntityReference("sprk_ipfamily", FamilyId));
        row.GetAttributeValue<EntityReference>("sprk_basisrightid").Should().Be(new EntityReference("sprk_ipright", BasisId));
        row.GetAttributeValue<EntityReference>("sprk_createdbyperson").Should().Be(new EntityReference("systemuser", UserA),
            "the starter is stamped as the creator person by the owner answer (task 146 c1-r1)");
        _resolver.Requests.Should().ContainSingle().Which.RequestedBy!.SystemUserId.Should().Be(UserA, "the owner context names the starter");
        row.Contains("sprk_completedbyid").Should().BeFalse("the starter is not a completer");
        row.GetAttributeValue<OptionSetValue>("sprk_status").Value.Should().Be(100000000, "Started is the first label of the choice");
        row.GetAttributeValue<string>("sprk_inputshash").Should().Be(IpWizardRunWriter.InputsHashOf(Inputs)).And.HaveLength(64);
        row.GetAttributeValue<EntityReference>("ownerid").Should().Be(new EntityReference("team", RecordOwnershipResolverDouble.DefaultTeamId));

        var asked = _resolver.Requests.Should().ContainSingle().Subject;
        asked.ChildEntityLogicalName.Should().Be("sprk_ipwizardrun");
        asked.Parents.Should().ContainSingle("the family is the run's one parent: the basis right is a citation and the users are not parents")
            .Which.Should().Be(new RecordOwnershipParent("sprk_ipfamily", FamilyId));
        result.Run!.RunId.Should().Be(RunId);
        result.Run.Status.Should().Be(IpWizardRunStatus.Started);
    }

    [Fact]
    public async Task TheSameRun_FromAnotherPerson_FindsTheRow_AndWritesNothing_TheRowBindsToTheFamilyNotThePerson()
    {
        await Writer().StartRowAsync(Start(by: UserA), CancellationToken.None);

        var again = await Writer().StartRowAsync(Start(by: UserB), CancellationToken.None);

        again.Outcome.Should().Be(IpWizardRunStartOutcome.Existing);
        again.Run!.RequestedBy.Should().Be(UserA, "the starter stays the requester; a completer is recorded only by progress");
        _world.Creates.Should().Be(1);
    }

    private static IpWizardRunStart NotTheRowsOwn(string because) => because switch
    {
        "another family" => Start(family: OtherFamilyId),
        "another basis right" => Start(basis: Guid.Parse("037b1000-0000-4000-8000-0000000000b9")),
        "another action" => Start(action: "divisional"),
        "a changed member" => Start(inputs: Inputs.Replace("\"DE\"", "\"FR\"", StringComparison.Ordinal)),
        _ => throw new ArgumentOutOfRangeException(nameof(because)),
    };

    [Theory]
    [InlineData("another family")]
    [InlineData("another basis right")]
    [InlineData("another action")]
    [InlineData("a changed member")]
    public async Task TheSameRunId_WithAnythingElse_IsNotBindable_NoRowReturned_NothingWritten(string because)
    {
        var start = NotTheRowsOwn(because);
        await Writer().StartRowAsync(Start(), CancellationToken.None);
        var before = _world.Snapshot();

        var result = await Writer().StartRowAsync(start, CancellationToken.None);

        result.Outcome.Should().Be(IpWizardRunStartOutcome.NotBindable, because);
        result.Run.Should().BeNull("the caller learns nothing about the row the id holds");
        result.OwnerRefusalCode.Should().BeNull();
        _world.Snapshot().Should().Equal(before, "nothing is written");
        _world.Creates.Should().Be(1);
    }

    [Theory]
    [InlineData("a right of another family")]
    [InlineData("a right that does not exist")]
    public async Task ABasisRightNotOfTheFamily_IsNotBindable_NoOwnerAsked_NothingWritten(string because)
    {
        var basis = because == "a right of another family" ? OtherBasisId : Guid.Parse("037b1000-0000-4000-8000-0000000000b8");

        var result = await Writer().StartRowAsync(Start(basis: basis), CancellationToken.None);

        result.Outcome.Should().Be(IpWizardRunStartOutcome.NotBindable, because);
        result.Run.Should().BeNull();
        result.OwnerRefusalCode.Should().BeNull("the same generic outcome as another family's run id");
        _resolver.Requests.Should().BeEmpty("the family is checked before the owner is asked");
        _world.Rows.Should().BeEmpty("nothing is written");
        _world.Creates.Should().Be(0);
    }

    [Fact]
    public async Task ARefusedOwner_WritesNothing()
    {
        _resolver.TeamId = null;

        var result = await Writer().StartRowAsync(Start(), CancellationToken.None);

        result.Outcome.Should().Be(IpWizardRunStartOutcome.OwnerRefused);
        result.OwnerRefusalCode.Should().Be(_resolver.RefusalCode);
        _world.Rows.Should().BeEmpty();
    }

    /// <summary>The ONE factory's canonical inputs for a one-member run at <paramref name="office"/> (task 037b K4).</summary>
    private static IpWizardRunInputs.InputsHash.Canonical CanonicalFor(string office)
    {
        var request = new IpFamilyWizardRequest(BasisId, "paris-filing", [new IpFamilyWizardMemberRequest(office)]);
        var composed = new IpFamilyWizardMemberPreview(0, office, Guid.NewGuid(), IpWizardMemberStatus.Ready, null, null, Guid.NewGuid(), "X", null,
            "paris", "-|paris|" + office, "run|-|paris|" + office, null, false, false, false, null, null, [], [], [], [], new Dictionary<string, string>(),
            null, null, null, null, []);
        return IpWizardRunInputs.InputsHash.Canonical.Of(FamilyId, BasisId, "paris-filing", request, [composed]);
    }

    private static IpWizardBoundRun BoundWith(IpWizardRunInputs.InputsHash hash) =>
        new(RunId, FamilyId, BasisId, "paris-filing", hash, UserA, rowExists: false);

    // uac-r2 b2b pass 1 (F3-2, must fire): StartAsync with canonical inputs that are not the ones the run was bound with refuses before any
    // read or write.
    [Fact]
    public async Task StartAsync_InputsOtherThanTheBoundRunsHash_Throw_WithNothingReadOrWritten()
    {
        var bound = BoundWith(CanonicalFor("US").Hash);

        var act = () => Writer().StartAsync(bound, CanonicalFor("EP"), 1, CancellationToken.None);

        await act.Should().ThrowAsync<ArgumentException>();
        _world.Reads.Should().Be(0);
        _world.Creates.Should().Be(0);
        _world.Rows.Should().BeEmpty();
    }

    // uac-r2 b2b pass 1 (F3-3, must not fire): the row's stored inputs hash is the bound run's hash, and its inputs are the factory's JSON.
    [Fact]
    public async Task StartAsync_TheRowsHash_IsTheBindHash()
    {
        var canonical = CanonicalFor("US");

        var result = await Writer().StartAsync(BoundWith(canonical.Hash), canonical, 1, CancellationToken.None);

        result.Outcome.Should().Be(IpWizardRunStartOutcome.Created);
        result.Run!.InputsHash.Should().Be(canonical.Hash.Value);
        result.Run.InputsJson.Should().Be(canonical.Json);
    }

    // Main session 2026-12-11 (must fire): an owner answer that is not a refusal but names no team (Unchanged, or Owned with an empty team)
    // would leave the row owned by the application user; it is the same OwnerRefused outcome, and nothing is written.
    [Theory]
    [InlineData("unchanged")]
    [InlineData("owned-no-team")]
    [InlineData("owned-empty-team")]
    public async Task AnOwnerAnswerNamingNoTeam_WritesNothing(string answer)
    {
        _resolver.AnswerFor = _ => answer switch
        {
            "unchanged" => RecordOwnerResolution.Unchanged("kept creator"),
            "owned-no-team" => new RecordOwnerResolution(RecordOwnerOutcome.Owned, null, null, null),
            _ => new RecordOwnerResolution(RecordOwnerOutcome.Owned, Guid.Empty, null, null),
        };

        var result = await Writer().StartRowAsync(Start(), CancellationToken.None);

        result.Outcome.Should().Be(IpWizardRunStartOutcome.OwnerRefused);
        result.Run.Should().BeNull();
        result.OwnerRefusalCode.Should().Be(IpWizardRunWriter.OwnerNotNamedCode);
        _world.Rows.Should().BeEmpty("nothing is written");
        _world.Creates.Should().Be(0);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ARaceForTheRunId_BindsToTheRowThatWon_ExactlyAsARead(bool sameFamily)
    {
        var expected = sameFamily ? IpWizardRunStartOutcome.Existing : IpWizardRunStartOutcome.NotBindable;
        // The other request's row lands between this writer's read and its create (the platform's key refuses the second create).
        _world.BeforeCreate = () => _world.Put(RowFor(sameFamily ? FamilyId : OtherFamilyId));

        var result = await Writer().StartRowAsync(Start(), CancellationToken.None);

        result.Outcome.Should().Be(expected);
        _world.Rows.Should().ContainSingle();
    }

    private static IpWizardRunStart Malformed(string because) => because switch
    {
        "an empty run id" => Start() with { RunId = Guid.Empty },
        "an empty family" => Start() with { FamilyId = Guid.Empty },
        "an empty requester" => Start() with { RequestedBy = Guid.Empty },
        "an empty basis right" => Start() with { BasisRightId = Guid.Empty },
        "an unknown action" => Start(action: "not-a-wizard-action"),
        "inputs that are not JSON" => Start(inputs: "not json"),
        "inputs that are a JSON array" => Start(inputs: "[]"),
        "no member" => Start(members: 0),
        "more members than the wizard allows" => Start(members: IpFamilyWizardService.MaxMembers + 1),
        _ => throw new ArgumentOutOfRangeException(nameof(because)),
    };

    [Theory]
    [InlineData("an empty run id")]
    [InlineData("an empty family")]
    [InlineData("an empty requester")]
    [InlineData("an empty basis right")]
    [InlineData("an unknown action")]
    [InlineData("inputs that are not JSON")]
    [InlineData("inputs that are a JSON array")]
    [InlineData("no member")]
    [InlineData("more members than the wizard allows")]
    public async Task AMalformedStart_IsRefused_BeforeAnyReadOrWrite(string because)
    {
        var start = Malformed(because);
        var act = () => Writer().StartRowAsync(start, CancellationToken.None);

        await act.Should().ThrowAsync<ArgumentException>(because);
        _world.Reads.Should().Be(0);
        _world.Rows.Should().BeEmpty();
        _resolver.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task TheLogs_CarryIdsAndCodesOnly_NeverTheInputs()
    {
        await Writer().StartRowAsync(Start(), CancellationToken.None);
        await Writer().StartRowAsync(Start(family: OtherFamilyId), CancellationToken.None);

        _log.Messages.Should().NotBeEmpty().And.OnlyContain(m => !m.Contains(Marker, StringComparison.Ordinal) && !m.Contains(RunId.ToString("D"), StringComparison.OrdinalIgnoreCase) && !m.Contains("\"DE\"", StringComparison.Ordinal));
    }

    // =====================================================================================
    // Progress
    // =====================================================================================

    [Fact]
    public async Task Progress_IsWrittenOnTheRowAsRead_AndACompletionStampsTheCompleterAndTheTime()
    {
        var run = (await Writer().StartRowAsync(Start(), CancellationToken.None)).Run!;
        const string members = """[{"index":0,"rightId":"037b1000-0000-4000-8000-0000000000c1","status":"created","linksPending":false}]""";

        await Writer().UpdateProgressAsync(run, new IpWizardRunProgress(IpWizardRunStatus.Completed, 1, members, false, 1, CompletedBy: UserB), CancellationToken.None);

        var row = _world.Rows.Single();
        row.GetAttributeValue<OptionSetValue>("sprk_status").Value.Should().Be(100000002);
        row.GetAttributeValue<string>("sprk_members").Should().Be(members);
        row.GetAttributeValue<int>("sprk_createdcount").Should().Be(1);
        row.GetAttributeValue<EntityReference>("sprk_completedbyid").Should().Be(new EntityReference("systemuser", UserB));
        row.GetAttributeValue<EntityReference>("sprk_createdbyperson").Should().Be(new EntityReference("systemuser", UserA), "the starter stays");
        row.GetAttributeValue<DateTime>("sprk_completedon").Should().Be(_time.GetUtcNow().UtcDateTime);
    }

    [Theory(DisplayName = "037b b3b pass 1 (F3 row provenance): UpdateProgressAsync answers the row as written, the stored row's own values")]
    [InlineData("a completer's Completing progress (pending completer kept)")]
    [InlineData("a Failed progress that names a person (no completer recorded)")]
    [InlineData("Completed over a pending completer (stamped, with the time)")]
    [InlineData("a progress with no member list (the stored list kept)")]
    public async Task Progress_AnswersTheRowAsWritten_EqualToTheRowReadBack_BuiltFromTheStoredRow(string because)
    {
        var run = (await Writer().StartRowAsync(Start(), CancellationToken.None)).Run!;
        const string members = """[{"index":0,"rightId":"037b1000-0000-4000-8000-0000000000c1","status":"created","linksPending":true}]""";
        IpWizardRunProgress progress;
        switch (because)
        {
            case "a completer's Completing progress (pending completer kept)":
                progress = new(IpWizardRunStatus.Completing, 1, members, true, 1, CompletedBy: UserB);
                break;
            case "a Failed progress that names a person (no completer recorded)":
                progress = new(IpWizardRunStatus.Failed, 0, members, true, 1, "member_create_failed", CompletedBy: UserB);
                break;
            case "Completed over a pending completer (stamped, with the time)":
                await Writer().UpdateProgressAsync(run, new IpWizardRunProgress(IpWizardRunStatus.Completing, 1, members, true, 1, CompletedBy: UserB), CancellationToken.None);
                run = (await Writer().FindAsync(RunId, CancellationToken.None))!;
                progress = new(IpWizardRunStatus.Completed, 1, null, false, 2, "ip_wizard_job.links_dropped");
                break;
            default:
                await Writer().UpdateProgressAsync(run, new IpWizardRunProgress(IpWizardRunStatus.Completing, 1, members, true, 1), CancellationToken.None);
                run = (await Writer().FindAsync(RunId, CancellationToken.None))!;
                progress = new(IpWizardRunStatus.Failed, 1, null, true, 2, "member_create_failed");
                break;
        }

        // A caller's row that differs from the stored one in what it may not set: the answer is the stored row's, never this one's.
        var handed = run with { RequestedBy = UserC, FamilyId = OtherFamilyId, InputsJson = "{}", StoredCompleter = UserC };

        var written = await Writer().UpdateProgressAsync(handed, progress, CancellationToken.None);

        var readBack = (await Writer().FindAsync(RunId, CancellationToken.None))!;
        written.Should().Be(readBack with { RowVersion = null }, because);
        written.RowVersion.Should().BeNull("the version of the write is not read back, so the answer cannot be written through again");
        written.RequestedBy.Should().Be(UserA, "the stored requester, never the handed row's");
        written.FamilyId.Should().Be(FamilyId);
        written.Status.Should().Be(progress.Status);
    }

    [Fact]
    public async Task Progress_OnAStaleRead_WritesNothing()
    {
        var run = (await Writer().StartRowAsync(Start(), CancellationToken.None)).Run!;
        await Writer().UpdateProgressAsync(run, new IpWizardRunProgress(IpWizardRunStatus.Completing, 1, null, true, 1), CancellationToken.None);
        var before = _world.Snapshot();

        var act = () => Writer().UpdateProgressAsync(run, new IpWizardRunProgress(IpWizardRunStatus.Failed, 0, null, false, 2, "retries_exhausted"), CancellationToken.None);

        await act.Should().ThrowAsync<DBConcurrencyException>();
        _world.Snapshot().Should().Equal(before);
    }

    [Fact]
    public async Task ACompletedRun_IsFinal()
    {
        var run = (await Writer().StartRowAsync(Start(), CancellationToken.None)).Run!;
        await Writer().UpdateProgressAsync(run, new IpWizardRunProgress(IpWizardRunStatus.Completed, 1, null, false, 1), CancellationToken.None);
        var completed = (await Writer().FindAsync(RunId, CancellationToken.None))!;

        var act = () => Writer().UpdateProgressAsync(completed, new IpWizardRunProgress(IpWizardRunStatus.Failed, 1, null, false, 2, "x"), CancellationToken.None);

        await act.Should().ThrowAsync<InvalidOperationException>();
        completed.Status.Should().Be(IpWizardRunStatus.Completed);
    }

    [Fact]
    public async Task AStalledCompletingRun_CanBeRetriedByAThirdPerson_AndASecondCompleterNeverReplacesTheFirst()
    {
        // uac-r2 pass 2 (F4-a): a third person C may retry the stalled run. uac-r2 b2c pass 1 (F4-1, ruling c): B's progress keeps B on the
        // row as the PENDING completer (not the completer: the run is not Completed, no sprk_completedon); C's never replaces B, nor does the
        // Completed progress that names C.
        var run = (await Writer().StartRowAsync(Start(), CancellationToken.None)).Run!;
        await Writer().UpdateProgressAsync(run, new IpWizardRunProgress(IpWizardRunStatus.Completing, 0, null, true, 1, CompletedBy: UserB), CancellationToken.None);
        _world.LastUpdate.Should().Contain("sprk_completedbyid", new EntityReference("systemuser", UserB)).And.NotContainKey("sprk_completedon");
        var held = (await Writer().FindAsync(RunId, CancellationToken.None))!;
        held.Status.Should().Be(IpWizardRunStatus.Completing);
        held.StoredCompleter.Should().Be(UserB, "the pending completer, kept for the b3 job");
        held.CompletedBy.Should().BeNull("a pending completer is never shown as the completer (pass 1 rulings, round 2)");

        await Writer().UpdateProgressAsync(held, new IpWizardRunProgress(IpWizardRunStatus.Completing, 0, null, true, 2, CompletedBy: UserC), CancellationToken.None);

        _world.LastUpdate.Should().NotContainKey("sprk_completedbyid", "the first completer is kept");
        var retried = (await Writer().FindAsync(RunId, CancellationToken.None))!;
        retried.Attempts.Should().Be(2, "C's retry was written");
        retried.StoredCompleter.Should().Be(UserB);

        await Writer().UpdateProgressAsync(retried, new IpWizardRunProgress(IpWizardRunStatus.Completed, 0, null, false, 3, CompletedBy: UserC), CancellationToken.None);

        _world.Rows.Single().GetAttributeValue<EntityReference>("sprk_completedbyid").Should().Be(new EntityReference("systemuser", UserB), "a later completer never overwrites the first");
    }

    [Fact]
    public async Task ACompletersProgress_KeepsThePendingCompleter_AndTheRunIsStampedOnlyAtCompleted_ByAProgressThatNamesNone()
    {
        // uac-r2 b2c pass 1 (F4-1, ruling c): B's completion ends at Completing; the b3 job, which has no person, moves the run to Completed
        // with a progress that names no completer, and the writer stamps the pending completer B then.
        var run = (await Writer().StartRowAsync(Start(), CancellationToken.None)).Run!;
        await Writer().UpdateProgressAsync(run, new IpWizardRunProgress(IpWizardRunStatus.Completing, 1, null, true, 1, CompletedBy: UserB), CancellationToken.None);
        var completing = (await Writer().FindAsync(RunId, CancellationToken.None))!;
        completing.CompletedOn.Should().BeNull("not stamped before Completed");
        completing.RequestedBy.Should().Be(UserA, "the decider stays the starter");

        await Writer().UpdateProgressAsync(completing, new IpWizardRunProgress(IpWizardRunStatus.Completed, 1, null, false, 2), CancellationToken.None);

        _world.LastUpdate.Should().Contain("sprk_completedbyid", new EntityReference("systemuser", UserB)).And.ContainKey("sprk_completedon");
        var completed = (await Writer().FindAsync(RunId, CancellationToken.None))!;
        completed.CompletedBy.Should().Be(UserB);
        completed.RequestedBy.Should().Be(UserA, "decider A and completer B are kept apart");
    }

    [Fact]
    public async Task TheRunRowShowsItsCompleter_OnlyOnceTheRunIsCompleted_NeverThePendingOne()
    {
        // uac-r2 b2c pass 1 rulings, round 2 (point 1): sprk_completedbyid holds the pending completer while the run is not Completed; the
        // row every reader gets (FindAsync) shows a completer only when the run is Completed. Completing and Failed: none; Completed: B.
        var run = (await Writer().StartRowAsync(Start(), CancellationToken.None)).Run!;
        await Writer().UpdateProgressAsync(run, new IpWizardRunProgress(IpWizardRunStatus.Completing, 1, null, true, 1, CompletedBy: UserB), CancellationToken.None);
        var completing = (await Writer().FindAsync(RunId, CancellationToken.None))!;
        _world.Rows.Single().GetAttributeValue<EntityReference>("sprk_completedbyid").Should().Be(new EntityReference("systemuser", UserB), "the column holds the pending completer");
        completing.Status.Should().Be(IpWizardRunStatus.Completing);
        completing.CompletedBy.Should().BeNull("Completing: no completer is shown");

        await Writer().UpdateProgressAsync(completing, new IpWizardRunProgress(IpWizardRunStatus.Failed, 1, null, true, 2, "member_create_failed"), CancellationToken.None);
        var failed = (await Writer().FindAsync(RunId, CancellationToken.None))!;
        failed.StoredCompleter.Should().Be(UserB);
        failed.CompletedBy.Should().BeNull("Failed: no completer is shown");

        await Writer().UpdateProgressAsync(failed, new IpWizardRunProgress(IpWizardRunStatus.Completed, 1, null, false, 3), CancellationToken.None);
        var completed = (await Writer().FindAsync(RunId, CancellationToken.None))!;
        completed.CompletedBy.Should().Be(UserB, "Completed: the completer is shown");
        completed.RequestedBy.Should().Be(UserA);
    }

    [Fact]
    public async Task AFailedProgress_NeverRecordsACompleter()
    {
        // uac-r2 b2c pass 1 rulings, round 2 (K2): a Failed progress that names a person records no completer, pending or final, so a later
        // Completed run never names them.
        var run = (await Writer().StartRowAsync(Start(), CancellationToken.None)).Run!;

        await Writer().UpdateProgressAsync(run, new IpWizardRunProgress(IpWizardRunStatus.Failed, 0, null, true, 1, "member_create_failed", CompletedBy: UserB), CancellationToken.None);

        _world.LastUpdate.Should().NotContainKey("sprk_completedbyid", "a Failed progress never records a completer");
        var failed = (await Writer().FindAsync(RunId, CancellationToken.None))!;
        failed.Status.Should().Be(IpWizardRunStatus.Failed);
        failed.StoredCompleter.Should().BeNull();
        await Writer().UpdateProgressAsync(failed, new IpWizardRunProgress(IpWizardRunStatus.Completed, 1, null, false, 2), CancellationToken.None);
        _world.Rows.Single().Contains("sprk_completedbyid").Should().BeFalse("nobody was recorded, so nobody is stamped");
        (await Writer().FindAsync(RunId, CancellationToken.None))!.CompletedBy.Should().BeNull();
    }

    [Fact]
    public async Task TheStartersOwnProgress_KeepsNoPendingCompleter()
    {
        var run = (await Writer().StartRowAsync(Start(by: UserA), CancellationToken.None)).Run!;

        await Writer().UpdateProgressAsync(run, new IpWizardRunProgress(IpWizardRunStatus.Completing, 0, null, true, 1, CompletedBy: UserA), CancellationToken.None);

        _world.LastUpdate.Should().NotContainKey("sprk_completedbyid", "the starter is never a completer");
        (await Writer().FindAsync(RunId, CancellationToken.None))!.CompletedBy.Should().BeNull();
    }

    [Fact]
    public async Task ARunWhoseProgressNeverNamedACompleter_IsCompletedWithNone()
    {
        // An engine-path run, an older run, or a starter's own: no progress named a completer, so Completed stamps none (never a guess).
        var run = (await Writer().StartRowAsync(Start(), CancellationToken.None)).Run!;
        await Writer().UpdateProgressAsync(run, new IpWizardRunProgress(IpWizardRunStatus.Completing, 1, null, true, 1), CancellationToken.None);
        _world.LastUpdate.Should().NotContainKey("sprk_completedbyid");
        var completing = (await Writer().FindAsync(RunId, CancellationToken.None))!;

        await Writer().UpdateProgressAsync(completing, new IpWizardRunProgress(IpWizardRunStatus.Completed, 1, null, false, 2), CancellationToken.None);

        _world.LastUpdate.Should().NotContainKey("sprk_completedbyid").And.ContainKey("sprk_completedon");
        (await Writer().FindAsync(RunId, CancellationToken.None))!.CompletedBy.Should().BeNull();
    }

    [Fact]
    public async Task TheStarterCompletingTheirOwnRun_StampsNoCompleter()
    {
        var run = (await Writer().StartRowAsync(Start(by: UserA), CancellationToken.None)).Run!;

        await Writer().UpdateProgressAsync(run, new IpWizardRunProgress(IpWizardRunStatus.Completed, 0, null, false, 1, CompletedBy: UserA), CancellationToken.None);

        _world.LastUpdate.Should().NotContainKey("sprk_completedbyid", "the completer is someone other than the starter");
        _world.LastUpdate.Should().ContainKey("sprk_completedon");
    }

    [Fact]
    public async Task AForgedRowSayingNotCompleted_CannotReopenACompletedRun()
    {
        // uac-r2 pass 2 (K1): the writer decides from its own read of the row, never from the row it is handed.
        var run = (await Writer().StartRowAsync(Start(), CancellationToken.None)).Run!;
        await Writer().UpdateProgressAsync(run, new IpWizardRunProgress(IpWizardRunStatus.Completed, 0, null, false, 1), CancellationToken.None);
        var completed = (await Writer().FindAsync(RunId, CancellationToken.None))!;
        var forged = completed with { Status = IpWizardRunStatus.Completing };
        var before = _world.Snapshot();

        var act = () => Writer().UpdateProgressAsync(forged, new IpWizardRunProgress(IpWizardRunStatus.Failed, 0, null, false, 2, "x"), CancellationToken.None);

        await act.Should().ThrowAsync<InvalidOperationException>();
        _world.Snapshot().Should().Equal(before);
    }

    private static IpWizardRunProgress MalformedProgress(string because) => because switch
    {
        "an unknown status" => new IpWizardRunProgress(IpWizardRunStatus.Unknown, 0, null, false, 1),
        "a created count above the members" => new IpWizardRunProgress(IpWizardRunStatus.Completing, 2, null, false, 1),
        "a reason that is free text" => new IpWizardRunProgress(IpWizardRunStatus.Failed, 0, null, false, 1, "The office said no"),
        "members that are not a JSON array" => new IpWizardRunProgress(IpWizardRunStatus.Completing, 0, "{}", false, 1),
        "an empty completer" => new IpWizardRunProgress(IpWizardRunStatus.Completing, 0, null, false, 1, CompletedBy: Guid.Empty),
        _ => throw new ArgumentOutOfRangeException(nameof(because)),
    };

    [Theory]
    [InlineData("an unknown status")]
    [InlineData("a created count above the members")]
    [InlineData("a reason that is free text")]
    [InlineData("members that are not a JSON array")]
    [InlineData("an empty completer")]
    public async Task MalformedProgress_IsRefused_NothingWritten(string because)
    {
        var progress = MalformedProgress(because);
        var run = (await Writer().StartRowAsync(Start(), CancellationToken.None)).Run!;
        var before = _world.Snapshot();

        var act = () => Writer().UpdateProgressAsync(run, progress, CancellationToken.None);

        await act.Should().ThrowAsync<ArgumentException>(because);
        _world.Snapshot().Should().Equal(before);
    }

    // =====================================================================================
    // Registry: the table is the writer's alone
    // =====================================================================================

    [Fact]
    public void TheRegistry_RefusesEveryGenericWriteOfTheTable_AndMapsNothingOntoIt()
    {
        var rule = RecordTableRules.Get("sprk_ipwizardrun");
        rule.CreatedOnlyByItsWriter.Should().BeTrue();
        rule.MappingApplies.Should().BeFalse();
        rule.Kind.Should().Be(RecordTableKind.Child);
        RecordRepairPassJob.ExcludedTables.Should().Contain("sprk_ipwizardrun");
    }

    // =====================================================================================
    // Harness
    // =====================================================================================

    private static Entity RowFor(Guid family)
    {
        var e = new Entity("sprk_ipwizardrun", Guid.NewGuid())
        {
            ["sprk_runid"] = RunId.ToString("D"),
            ["sprk_regardingipfamily"] = new EntityReference("sprk_ipfamily", family),
            ["sprk_basisrightid"] = new EntityReference("sprk_ipright", BasisId),
            ["sprk_action"] = "paris-filing",
            ["sprk_createdbyperson"] = new EntityReference("systemuser", UserA),
            ["sprk_inputs"] = Inputs,
            ["sprk_inputshash"] = IpWizardRunWriter.InputsHashOf(Inputs),
            ["sprk_membercount"] = 1,
            ["sprk_status"] = new OptionSetValue(100000000),
        };
        return e;
    }

    /// <summary>The application's Dataverse for the run table: rows as state, the run id key and the row version enforced.</summary>
    private sealed class RunWorld
    {
        private readonly List<Entity> _rows = [];
        private int _version = 1;

        public RunWorld()
        {
            Entities.Setup(e => e.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((QueryExpression q, CancellationToken _) =>
                {
                    if (q.EntityName == "sprk_ipright")
                    {
                        // F4-1: the basis right's family, read as the application (id and family conditions).
                        var id = (Guid)q.Criteria.Conditions.Single(c => c.AttributeName == "sprk_iprightid").Values.Single();
                        var family = (Guid)q.Criteria.Conditions.Single(c => c.AttributeName == "sprk_familyid").Values.Single();
                        var rights = new EntityCollection();
                        if (RightFamilies.TryGetValue(id, out var holds) && holds == family)
                            rights.Entities.Add(new Entity("sprk_ipright", id));
                        return rights;
                    }

                    Reads++;
                    q.EntityName.Should().Be("sprk_ipwizardrun");
                    var runId = (string)q.Criteria.Conditions.Single(c => c.AttributeName == "sprk_runid").Values.Single();
                    var found = new EntityCollection();
                    foreach (var r in _rows.Where(r => (string)r["sprk_runid"] == runId))
                        found.Entities.Add(Copy(r));
                    return found;
                });
            Entities.Setup(e => e.CreateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((Entity row, CancellationToken _) =>
                {
                    BeforeCreate?.Invoke();
                    BeforeCreate = null;
                    if (_rows.Any(r => (string)r["sprk_runid"] == (string)row["sprk_runid"]))
                        throw new InvalidOperationException("A record with matching key values already exists (0x80060892).");
                    Creates++;
                    Put(Copy(row));
                    return _rows[^1].Id;
                });
            Entities.Setup(e => e.UpdateIfRowVersionMatchesAsync(
                    "sprk_ipwizardrun", It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>()))
                .Returns((string _, Guid id, string version, Dictionary<string, object> fields, CancellationToken _) =>
                {
                    var row = _rows.Single(r => r.Id == id);
                    if (row.RowVersion != version)
                        throw new DBConcurrencyException("ConcurrencyVersionMismatch (0x80060882)");
                    foreach (var (k, v) in fields)
                        row[k] = v is DBNull ? null : v;
                    row.RowVersion = (++_version).ToString(System.Globalization.CultureInfo.InvariantCulture);
                    LastUpdate = new Dictionary<string, object>(fields);
                    return Task.CompletedTask;
                });
        }

        public Mock<IGenericEntityService> Entities { get; } = new(MockBehavior.Strict);

        /// <summary>Each right's family (sprk_familyid). The basis right is the family's by default; another family's right is not.</summary>
        public Dictionary<Guid, Guid> RightFamilies { get; } = new() { [BasisId] = FamilyId, [OtherBasisId] = OtherFamilyId };
        public IReadOnlyList<Entity> Rows => _rows;
        public int Reads { get; private set; }
        public int Creates { get; private set; }
        public Action? BeforeCreate { get; set; }
        public Dictionary<string, object> LastUpdate { get; private set; } = [];

        public void Put(Entity row)
        {
            if (row.Id == Guid.Empty)
                row.Id = Guid.NewGuid();
            row.RowVersion = (++_version).ToString(System.Globalization.CultureInfo.InvariantCulture);
            _rows.Add(row);
        }

        /// <summary>Every row's columns as text, for "nothing was written".</summary>
        public IReadOnlyList<string> Snapshot() =>
            _rows.Select(r => r.RowVersion + "|" + string.Join(";", r.Attributes.OrderBy(a => a.Key, StringComparer.Ordinal).Select(a => a.Key + "=" + Text(a.Value)))).ToList();

        private static string Text(object? v) => v switch
        {
            EntityReference r => r.LogicalName + ":" + r.Id,
            OptionSetValue o => o.Value.ToString(System.Globalization.CultureInfo.InvariantCulture),
            null => "null",
            _ => JsonSerializer.Serialize(v),
        };

        private static Entity Copy(Entity source)
        {
            var e = new Entity(source.LogicalName, source.Id) { RowVersion = source.RowVersion };
            foreach (var (k, v) in source.Attributes)
                e[k] = v;
            return e;
        }
    }

    private sealed class ListLogger : ILogger<IpWizardRunWriter>
    {
        public List<string> Messages { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Messages.Add(formatter(state, exception));
    }
}
