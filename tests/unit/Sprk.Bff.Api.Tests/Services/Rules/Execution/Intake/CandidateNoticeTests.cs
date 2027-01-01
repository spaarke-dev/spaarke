using System.Runtime.CompilerServices;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Spaarke.Rules.Model;
using Sprk.Bff.Api.Services.Ai.Nodes;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Services.Notifications.Envelopes;
using Sprk.Bff.Api.Services.RecordCreation;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Services.Rules.Execution.Intake;
using Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Notify;
using Sprk.Bff.Api.Services.Rules.Intake.Gate;
using Sprk.Bff.Api.Tests.DataMutation.ExternalAccess;
using Sprk.Bff.Api.Tests.Services.Rules.Intake.Gate;
using Sprk.Bff.Api.Tests.Services.Rules.Store;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Execution.Intake;

/// <summary>
/// spaarke-rules-engine-r1 task 500b: who is told of a stopped confirmation and of a deleted candidate, once each, by the real store, register, resumer and
/// notice delivery. An office event that joins a decided candidate is in <c>CandidateNoticeTests.Joined.cs</c>.
/// </summary>
public sealed partial class CandidateNoticeTests
{
    private readonly CandidateWorld _world = new();
    private readonly FakeCandidateAccess _access = new() { ReadableUsers = { Cand.Person, Cand.Reviewer } };
    private readonly ListLogger<CandidateNotifier> _log = new();

    private ICandidateAccess? _otherAccess;

    private CandidateNotifier Notifier() => _world.Notifier(_otherAccess ?? _access, _log);

    private CandidateActionRecorder Recorder() => new(
        (RecordCreationService)RuntimeHelpers.GetUninitializedObject(typeof(RecordCreationService)), _world.Mock.Object, _world.Store(), _world.Register,
        (JobSubmissionService)RuntimeHelpers.GetUninitializedObject(typeof(JobSubmissionService)), _world.Lease, _world.Clock, NullLogger<CandidateActionRecorder>.Instance);

    private CandidateDispositions Dispositions() => new(_world.Store(), _access, Recorder(), ClosedDoor.New(), _world.Clock, NullLogger<CandidateDispositions>.Instance);

    /// <summary>One run of the resumer. No right is in the world, so a confirmation it tries is stopped: the right is gone.</summary>
    private Task<CandidateResumeRun> ResumeAsync() =>
        new CandidateResumer(_world.Store(), Dispositions(), Recorder(), Notifier(), _world.Clock, NullLogger<CandidateResumer>.Instance)
            .RunAsync("run", default);

    private Task<bool> CheckAsync() =>
        new CandidateRegisterCheck(
            _world.Store(), _world.Register, Recorder(), _otherAccess ?? _access, Notifier(), _world.Mock.Object, _world.Clock, NullLogger<CandidateRegisterCheck>.Instance)
            .RunAsync(default);

    /// <summary>A confirmation of yesterday by the person, with a reviewer.</summary>
    private DocketCandidate Confirmed(DocketCandidate? candidate = null) => (candidate ?? Cand.Candidate()) with
    {
        State = CandidateState.Confirmed,
        DispositionedBy = Cand.Person,
        DispositionedAt = _world.Clock.GetUtcNow().AddDays(-1),
        OwnerId = Cand.Reviewer,
    };

    /// <summary>What an earlier run stored when it stopped the confirmation.</summary>
    private static DocketCandidate Stopped(DocketCandidate confirmed) =>
        confirmed with { FinishTries = CandidateResumer.MaxTries + 1, StopReason = CandidateStop.RightClosed };

    private static string EnvelopeOf(string kind) =>
        $"{{\"kind\":\"rules-notice\",\"regardingRecordId\":\"{Cand.Right:D}\",\"regardingRecordType\":\"sprk_ipright\",\"ruleKey\":\"\",\"outcomeKind\":\"{kind}\"}}";

    private void OnlyRightAndKind(string kind)
    {
        foreach (var row in _world.Outbox)
        {
            row.Attributes.Keys.Should().BeEquivalentTo(["ownerid", "sprk_kind", "sprk_envelope", "sprk_regardingrecordid", "sprk_regardingrecordtype"]);
            row["sprk_envelope"].Should().Be(EnvelopeOf(kind));
        }
    }

    [Fact(DisplayName = "500b: the four texts, word for word; none says missed, and each has its own kind")]
    public void TheWords()
    {
        (RulesNoticeEnvelope.CandidateStoppedOutcomeKind, RulesNoticeEnvelope.CandidateStoppedText).Should().Be(
            ("candidate-stopped", "The confirmation of a suggested Action could not be finished. Please check it in the review queue."));
        (RulesNoticeEnvelope.CandidateDeletedOutcomeKind, RulesNoticeEnvelope.CandidateDeletedText).Should().Be(
            ("candidate-deleted", "A suggested Action was deleted before it was decided. Please check the right."));
        (RulesNoticeEnvelope.CandidateEventJoinedOutcomeKind, RulesNoticeEnvelope.CandidateEventJoinedText).Should().Be(
            ("candidate-event-joined", "A new office event belongs to a suggested Action that was already decided. Please check the right."));
        (RulesNoticeEnvelope.CandidateActionChangedOutcomeKind, RulesNoticeEnvelope.CandidateActionChangedText).Should().Be(
            ("candidate-action-changed", "The Action of a confirmed suggestion is not as it was confirmed. Please check the right and its Tasks with your docketing team."));
        foreach (var text in new[]
                 {
                     RulesNoticeEnvelope.CandidateStoppedText, RulesNoticeEnvelope.CandidateDeletedText, RulesNoticeEnvelope.CandidateEventJoinedText,
                     RulesNoticeEnvelope.CandidateActionChangedText,
                 })
            text.Should().NotContainEquivalentOf("missed");
    }

    // ── A stopped confirmation ──

    [Fact(DisplayName = "500b must-fire: the run that stops a confirmation tells who confirmed it and the reviewer; later runs look their notices up and ask nothing else")]
    public async Task AStop_TellsBoth_Once()
    {
        _world.Seed(Confirmed());

        (await ResumeAsync()).Should().Be(new CandidateResumeRun(1, 0, 1, 0, false, 1));

        _world.Told.Should().Equal(Cand.Person, Cand.Reviewer);
        _world.Pings.Select(p => p.User).Should().Equal(Cand.Person, Cand.Reviewer);
        _world.DeliveryAsked.Should().Equal((Cand.Person, "sprk_ipright", Cand.Right), (Cand.Reviewer, "sprk_ipright", Cand.Right));
        OnlyRightAndKind("candidate-stopped");
        _access.UserChecks.Should().Equal(Cand.Person, Cand.Reviewer);
        var lookups = _world.OutboxLookups;

        (await ResumeAsync()).NoticeFaults.Should().Be(0);

        _world.Outbox.Should().HaveCount(2);
        _world.OutboxLookups.Should().Be(lookups + 2);
        _access.UserChecks.Should().HaveCount(2);
        _world.DeliveryAsked.Should().HaveCount(2);
    }

    [Fact(DisplayName = "500b must-fire: a run that ended between the stop and its notices leaves them to the next, which sends them from what is stored")]
    public async Task ACrashAfterTheStop_LosesNoNotice()
    {
        _world.Seed(Stopped(Confirmed()));

        (await ResumeAsync()).Stopped.Should().Be(0, "it was stopped before");

        _world.Told.Should().Equal(Cand.Person, Cand.Reviewer);
    }

    [Fact(DisplayName = "500b must-fire: a person in both roles gets one notice")]
    public async Task OnePersonInBothRoles_IsToldOnce()
    {
        _world.Seed(Stopped(Confirmed()) with { OwnerId = Cand.Person });

        await ResumeAsync();

        _world.Told.Should().Equal(Cand.Person);
        _access.UserChecks.Should().Equal(Cand.Person);
        _world.OutboxLookups.Should().Be(2, "this class and the delivery look once each, for one person");
    }

    [Theory(DisplayName = "500b must-not-fire: a person who is external, disabled or refused now is not told, the other one is, and that is no fault")]
    [InlineData("refused for the right")]
    [InlineData("external for the delivery")]
    [InlineData("refused by the delivery")]
    [InlineData("external")]
    [InlineData("disabled")]
    [InlineData("refused above the right")]
    public async Task APersonWhoCannotBeTold_IsNot(string how)
    {
        if (how == "refused for the right")
            _access.ReadableUsers.Remove(Cand.Reviewer);
        if (how == "external for the delivery")
            _world.External[Cand.Reviewer] = true;
        if (how == "refused by the delivery")
            _world.DeliveryAccess[Cand.Reviewer] = NotificationRecipientDecision.Refused;
        if (how is "external" or "disabled" or "refused above the right")
            _otherAccess = RealAccess(how);
        _world.Seed(Stopped(Confirmed()));

        (await ResumeAsync()).NoticeFaults.Should().Be(0);

        _world.Told.Should().Equal(Cand.Person);
        _world.Pings.Should().ContainSingle();
    }

    /// <summary>The real check of a named user, for whom the reviewer is not eligible, or is kept from a family of the right.</summary>
    private static FactResolverCandidateAccess RealAccess(string how)
    {
        var (family, stamped) = (Guid.NewGuid(), Guid.NewGuid());
        var rows = SecureChildShareWorld.Standard()
            .Add("systemuser", Cand.Person, ("accessmode", new OptionSetValue(0)), ("sprk_isexternal", false))
            .Add("systemuser", Cand.Reviewer, ("accessmode", new OptionSetValue(0)), ("sprk_isexternal", how == "external"), ("isdisabled", how == "disabled"))
            .Add("sprk_ipfamily", family)
            .Add("sprk_ipfamily", stamped)
            .Add("sprk_ipright", Cand.Right, ("sprk_familyid", new EntityReference("sprk_ipfamily", family)), ("sprk_regardingipfamily", new EntityReference("sprk_ipfamily", stamped)));
        return new FactResolverCandidateAccess(
            new ServiceCollection()
                .AddSingleton(SecureChildShareWorld.EntitiesOver(() => rows).Object)
                .AddSingleton<NotificationRecipientAccess>(new AListKeepsTheReviewerOut(how == "refused above the right"))
                .BuildServiceProvider(),
            TimeProvider.System);
    }

    private sealed class AListKeepsTheReviewerOut(bool keeps) : NotificationRecipientAccess(null!, null!, null!, null!, null!, null!, null!, null!)
    {
        public override Task<NotificationRecipientDecision> CheckAsync(Guid recipientId, string? recordTable, Guid recordId, CancellationToken ct) =>
            Task.FromResult(NotificationRecipientDecision.Allowed);

        internal override Task<NotificationRecipientDecision> CheckNoAccessAsync(Guid recipientId, string? recordTable, Guid recordId, CancellationToken ct) =>
            Task.FromResult(keeps && recipientId == Cand.Reviewer ? NotificationRecipientDecision.Refused : NotificationRecipientDecision.Allowed);
    }

    [Theory(DisplayName = "500b must-fire: a fault about one person does not stop the other, is no answer, and is tried again without a second notice to the one who was told")]
    [InlineData("the write")]
    [InlineData("the external check")]
    [InlineData("the delivery's access check")]
    public async Task AFaultAboutOne_IsTriedAgain(string at)
    {
        // The person who faults is asked first.
        if (at == "the write")
            _world.OutboxFaults.Add(Cand.Person);
        if (at == "the external check")
            _world.External[Cand.Person] = null;
        if (at == "the delivery's access check")
            _world.DeliveryAccess[Cand.Person] = NotificationRecipientDecision.Unverified;
        var candidate = _world.Seed(Stopped(Confirmed()));

        (await ResumeAsync()).NoticeFaults.Should().Be(1);
        _world.Told.Should().Equal(Cand.Reviewer);
        _log.Lines.Should().Contain(l => l.StartsWith("Warning ", StringComparison.Ordinal) && l.Contains(candidate.Id.ToString(), StringComparison.Ordinal));

        _world.OutboxFaults.Clear();
        _world.External.Clear();
        _world.DeliveryAccess.Clear();
        (await ResumeAsync()).NoticeFaults.Should().Be(0);
        _world.Told.Should().Equal(Cand.Reviewer, Cand.Person);
        _world.Pings.Should().HaveCount(2);
    }

    [Theory(DisplayName = "500b must-fire: when nobody's answer is known, nobody is told and the run says so")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task WhatIsNotKnown_IsNoAnswer(bool access)
    {
        _access.UserCheckFaults = access;
        _world.OutboxLookupFaults = !access;
        _world.Seed(Stopped(Confirmed()));

        (await ResumeAsync()).NoticeFaults.Should().Be(1);
        _world.Outbox.Should().BeEmpty();

        _access.UserCheckFaults = false;
        _world.OutboxLookupFaults = false;
        (await ResumeAsync()).NoticeFaults.Should().Be(0);
        _world.Told.Should().Equal(Cand.Person, Cand.Reviewer);
    }

    [Fact(DisplayName = "500b must-fire: a confirmation that is made again and stops again is told again")]
    public async Task ASecondStop_IsToldAgain()
    {
        var candidate = _world.Seed(Confirmed());
        await ResumeAsync();
        var stored = (await _world.Store().FindAsync(candidate.Id, default))!;

        _world.Rights[Cand.Right] = new Entity("sprk_ipright", Cand.Right) { ["statecode"] = new OptionSetValue(0) };
        _world.Lease.Refuses = true; // the recording does not get through
        (await Dispositions().ConfirmAsync(candidate.Id, stored.Version, Cand.User(), Cand.Person, "corr", default)).Outcome.Should().Be(DispositionOutcome.Unavailable);
        (await ResumeAsync()).Stopped.Should().Be(0);
        _world.Outbox.Should().HaveCount(2, "it is being tried again");
        _world.Lease.Refuses = false;
        _world.Rights.Clear();
        _world.Clock.Advance(TimeSpan.FromHours(1));
        (await ResumeAsync()).Stopped.Should().Be(1);
        await ResumeAsync();

        _world.Told.Should().Equal(Cand.Person, Cand.Reviewer, Cand.Person, Cand.Reviewer);
    }

    [Fact(DisplayName = "500b must-not-fire: a candidate a person confirmed again since the run listed it is not reported as stopped")]
    public async Task AStopThatIsOver_IsNotTold()
    {
        var candidate = _world.Seed(Stopped(Confirmed()));
        var reads = 0;
        _world.BeforeEventRead = () =>
        {
            if (++reads == 2)
                _world.Seed(Confirmed(candidate) with { StopReason = null, FinishTries = 0, DispositionedAt = _world.Clock.GetUtcNow() });
        };

        await ResumeAsync();

        reads.Should().Be(2);
        _world.Outbox.Should().BeEmpty();
    }

    [Fact(DisplayName = "500b must-fire: a stop nobody can be told of is no fault, and stays a case for a docketing administrator")]
    public async Task AStopNobodyCanBeToldOf_StaysACase()
    {
        _access.ReadableUsers.Clear();
        var candidate = _world.Seed(Confirmed());
        await _world.RegisterAsync(candidate.Id, candidate.RightId);

        (await ResumeAsync()).NoticeFaults.Should().Be(0);

        _world.Outbox.Should().BeEmpty();
        (await _world.Store().CasesAsync(default)).Cases.Should().Equal(
            new CandidateCase(candidate.Id, CandidateCaseKind.ConfirmationStopped, CandidateStop.RightGone, candidate.RightId));
    }

    [Fact(DisplayName = "500b must-fire: a run tells of a fixed number of stops, and stops nobody can be told of do not keep the later ones from their turn")]
    public async Task ManyStops_AllHaveTheirTurn()
    {
        var nobody = Guid.NewGuid();
        for (var i = 0; i < CandidateResumer.NoticesPerRun + 10; i++)
            _world.Seed(Stopped(Confirmed()) with { DispositionedBy = nobody, OwnerId = null });
        var last = Cand.Candidate();
        last = last with { Sources = [last.Sources[0] with { ReceivedOn = last.Sources[0].ReceivedOn.AddDays(5) }] };
        _world.Seed(Stopped(Confirmed(last)));

        await ResumeAsync();
        _access.UserChecks.Count(u => u == nobody).Should().BeInRange(CandidateResumer.NoticesPerRun - 1, CandidateResumer.NoticesPerRun);

        // Each run has the last one among its 50 of 61 with a chance of 50 in 61: not once in 60 runs is less likely than one in 10^40.
        for (var run = 0; run < 60 && _world.Outbox.Count == 0; run++)
            await ResumeAsync();
        _world.Told.Should().Equal(Cand.Person, Cand.Reviewer);
    }

    // ── A deleted candidate ──

    [Fact(DisplayName = "500b must-fire: the reviewer the register check met is told, once, when the candidate is deleted before it was decided; the case stays")]
    public async Task ADeletedCandidate_TellsItsReviewer_Once()
    {
        var candidate = _world.Seed(Cand.Candidate() with { OwnerId = Cand.Reviewer });
        await _world.RegisterAsync(candidate.Id, candidate.RightId);
        (await CheckAsync()).Should().BeTrue();
        _world.EntryOf(candidate.Id)!.Reviewer.Should().Be(Cand.Reviewer);
        _world.Outbox.Should().BeEmpty();
        _world.Remove(candidate.Id);

        (await CheckAsync()).Should().BeTrue();
        (await CheckAsync()).Should().BeTrue();

        _world.Told.Should().Equal(Cand.Reviewer);
        OnlyRightAndKind("candidate-deleted");
        await TheCaseStaysAsync(candidate);
    }

    private async Task TheCaseStaysAsync(DocketCandidate candidate) =>
        (await _world.Store().CasesAsync(default)).Cases.Should().Equal(new CandidateCase(candidate.Id, CandidateCaseKind.Deleted, null, candidate.RightId));

    [Fact(DisplayName = "500b must-fire: the reviewer of the entry is the row's own: another one replaces them, none clears them, and a decision takes them out")]
    public async Task TheEntrysReviewer_FollowsTheRow()
    {
        var candidate = _world.Seed(Cand.Candidate() with { OwnerId = Cand.Reviewer });
        await _world.RegisterAsync(candidate.Id, candidate.RightId, entry => entry with { Reviewer = Cand.Person });
        await CheckAsync();
        _world.EntryOf(candidate.Id)!.Reviewer.Should().Be(Cand.Reviewer);

        var next = (await _world.Store().ReplaceAsync(candidate with { OwnerId = null }, 1, default)).Candidate!;
        await CheckAsync();
        _world.EntryOf(candidate.Id)!.Reviewer.Should().BeNull();

        next = (await _world.Store().ReplaceAsync(next with { OwnerId = Cand.Reviewer }, 2, default)).Candidate!;
        await CheckAsync();
        _world.EntryOf(candidate.Id)!.Reviewer.Should().Be(Cand.Reviewer);
        await _world.Store().ReplaceAsync(
            next with { State = CandidateState.Dismissed, DispositionedBy = Cand.Person, DispositionedAt = _world.Clock.GetUtcNow() }, 3, default);
        _world.EntryOf(candidate.Id).Should().Be(new RunCandidate { CandidateId = candidate.Id, Stored = true, CheckedAt = _world.EntryOf(candidate.Id)!.CheckedAt });
    }

    [Theory(DisplayName = "500b must-fire: a deletion somebody could not be told of because of a fault makes the run not successful, and is told at the entry's next turn")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ADeletion_IsTriedAgainAfterAFault(bool access)
    {
        var candidate = Cand.Candidate();
        await _world.RegisterAsync(candidate.Id, candidate.RightId, entry => entry with { Reviewer = Cand.Reviewer });
        _access.UserCheckFaults = access;
        if (!access)
            _world.OutboxFaults.Add(Cand.Reviewer);

        (await CheckAsync()).Should().BeFalse();
        _world.Outbox.Should().BeEmpty();
        await TheCaseStaysAsync(candidate);

        _access.UserCheckFaults = false;
        _world.OutboxFaults.Clear();
        (await CheckAsync()).Should().BeTrue();
        (await CheckAsync()).Should().BeTrue();
        _world.Told.Should().Equal(Cand.Reviewer);
        await TheCaseStaysAsync(candidate);
    }

    [Theory(DisplayName = "500b must-not-fire: without a reviewer, or with one who cannot be told, a deletion is told to nobody and its case stays")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ADeletionNobodyCanBeToldOf_StaysACase(bool reviewer)
    {
        _access.ReadableUsers.Clear();
        var candidate = Cand.Candidate();
        await _world.RegisterAsync(candidate.Id, candidate.RightId, entry => entry with { Reviewer = reviewer ? Cand.Reviewer : null });

        (await CheckAsync()).Should().BeTrue();

        _world.Outbox.Should().BeEmpty();
        await TheCaseStaysAsync(candidate);
    }

    // ── One display for feeds ──

    [Fact(DisplayName = "500b must-fire: feed candidates stored with other bands and methods, or red for other causes, give the same notices of every kind")]
    public async Task FeedCandidates_GiveTheSameNotices()
    {
        CandidateSignal[] signals =
        [
            Cand.Signal(), Cand.Signal(trust: SignalMapTrust.Red), Cand.Signal(match: RightMatch.Weak), Cand.Signal(method: ResolutionMethod.Ai, confidence: 0.4, threshold: 0.9),
        ];
        var stored = new HashSet<(ConfidenceBand, ResolutionMethod)>();
        var seen = new List<string>();
        foreach (var signal in signals)
        {
            var one = new CandidateNoticeTests();
            var stopped = one._world.Seed(Stopped(one.Confirmed(Cand.Candidate(signal))));
            stored.Add((stopped.Band, stopped.Resolution.Method));
            await one.ResumeAsync();
            var deleted = Cand.Candidate(signal);
            await one._world.RegisterAsync(deleted.Id, deleted.RightId, entry => entry with { Reviewer = Cand.Reviewer });
            await one.CheckAsync();
            (await one.Notifier().TellEventJoinedAsync(stopped, "feed-2", default)).Should().BeTrue();
            seen.Add(string.Join("\n", one._world.Outbox.Select(o => string.Join("|", o.Attributes.OrderBy(a => a.Key).Select(a =>
                $"{a.Key}={(a.Value is EntityReference owner ? owner.Id : a.Value is OptionSetValue option ? option.Value : a.Value)}")))));
        }

        stored.Count.Should().BeGreaterThan(2);
        seen.Distinct().Should().ContainSingle().Which.Split('\n').Should().HaveCount(5);
    }

    [Fact(DisplayName = "500b: the row ids differ by candidate, confirmation, event, kind and person")]
    public void TheRowIds_AreDistinct()
    {
        var one = Stopped(Confirmed());
        string[] occasions =
        [
            CandidateNotifier.StoppedKeyOf(one), CandidateNotifier.StoppedKeyOf(one with { DispositionedAt = one.DispositionedAt!.Value.AddTicks(1) }),
            CandidateNotifier.StoppedKeyOf(one with { Id = Cand.OtherRight }), CandidateNotifier.DeletedKeyOf(one.Id),
            CandidateNotifier.EventJoinedKeyOf(one.Id, "a"), CandidateNotifier.EventJoinedKeyOf(one.Id, "b"),
        ];

        occasions.SelectMany(o => new[] { Cand.Person, Cand.Reviewer }.Select(p => NotifyHandler.OutboxRowIdFor(o, p))).Should().OnlyHaveUniqueItems();
    }
}
