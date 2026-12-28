using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Sprk.Bff.Api.Services.Communication.Models;
using Sprk.Bff.Api.Services.Rules.Intake.Gate;
using Sprk.Bff.Api.Services.Rules.Intake.OfficeNotice;
using Sprk.Bff.Api.Services.Rules.Store;
using Sprk.Bff.Api.Tests.Services.Rules.Intake.Gate;
using Xunit;
using static Sprk.Bff.Api.Tests.Services.Rules.Intake.OfficeNotice.OfficeNoticeTestSupport;

namespace Sprk.Bff.Api.Tests.Services.Rules.Intake.OfficeNotice;

/// <summary>spaarke-rules-engine-r1 task 505 (FR-31, FR-28): an office email becomes a yellow or red candidate through the task 500 gate, or an explained non-candidate. Never green, never a guess.</summary>
public sealed class OfficeNoticeProcessorTests
{
    private static readonly Guid Right = Guid.Parse("cccccccc-0000-0000-0000-000000000003");
    private static readonly Guid OtherRight = Guid.Parse("dddddddd-0000-0000-0000-000000000004");
    private static readonly DateTimeOffset Sent = new(2026, 11, 2, 9, 0, 0, TimeSpan.Zero);

    private sealed class Rig
    {
        public InMemoryCandidateStore Store { get; } = new();

        public OfficeNoticeProcessor Processor { get; }

        public FakeNumberMatcher Numbers { get; }

        public int Loads { get; private set; }

        public Rig(
            bool enabled = true,
            Func<string?, string?, OfficeNumberKind?, OfficeNumberMatch>? numbers = null,
            Func<RuleStoreLoad>? release = null,
            OfficeNoticePatterns? patterns = null,
            ILogger<OfficeNoticeProcessor>? logger = null)
        {
            Numbers = new FakeNumberMatcher(numbers ?? ((_, _, _) => Matched(Right)));
            var options = Wrap(Options(enabled));
            var maps = new OfficeSignalMapSource();
            Processor = new OfficeNoticeProcessor(
                Detector(maps, Options(enabled), patterns: patterns),
                Assets(Numbers),
                new CandidateIntake(Store, NullLogger<CandidateIntake>.Instance),
                maps,
                _ =>
                {
                    Loads++;
                    return Task.FromResult((release ?? (() => Loaded()))());
                },
                options,
                TimeProvider.System,
                logger ?? NullLogger<OfficeNoticeProcessor>.Instance);
        }
    }

    private static NormalizedMessage Ctnf(string date = "2026-11-02", DateTimeOffset? sent = null, string app = "18522988") =>
        Mail(
            $"[CTNF] Application {app} - Non-Final Office Action",
            $"A new communication has been issued for application {app}.\nType: Non-Final Office Action\nDocument code: CTNF\nDate: {date}\nApplication No.: {app}",
            "no-reply@notices.uspto.gov",
            sentAt: sent ?? Sent);

    private static OfficeNoticeInput Input(NormalizedMessage message, string signalRef = "comm-0001") => new(message, signalRef);

    [Fact(DisplayName = "FR-31: a code-led office email with a matched right becomes one yellow candidate on its Action type, office date and right")]
    public async Task AnOfficeEmailBecomesAYellowCandidate()
    {
        var rig = new Rig();

        var outcome = await rig.Processor.ProcessAsync(Input(Ctnf()), default);

        outcome.Kind.Should().Be(OfficeNoticeOutcomeKind.Candidate);
        var candidate = rig.Store.All.Should().ContainSingle().Subject;
        candidate.RightId.Should().Be(Right);
        candidate.Resolution.ActionTypeCode.Should().Be("US.PAT.OA.NONFINAL.MAILED");
        candidate.Resolution.Method.Should().Be(ResolutionMethod.Code);
        candidate.OfficeDate.Should().Be(new DateOnly(2026, 11, 2));
        candidate.Band.Should().Be(ConfidenceBand.Yellow, "an email is yellow at most; the gate has no green");
        candidate.Sources.Should().ContainSingle().Which.Channel.Should().Be(CandidateChannel.Email);
        candidate.Facts.Should().Contain(f => f.Name == "assetNumber");
    }

    [Fact(DisplayName = "FR-31: the same email twice, and the same notice from a second email, are one candidate (the gate dedupes)")]
    public async Task TheSameNoticeIsOneCandidate()
    {
        var rig = new Rig();

        await rig.Processor.ProcessAsync(Input(Ctnf(), "comm-0001"), default);
        await rig.Processor.ProcessAsync(Input(Ctnf(), "comm-0001"), default);
        var second = await rig.Processor.ProcessAsync(Input(Ctnf(), "comm-0002"), default);

        second.Kind.Should().Be(OfficeNoticeOutcomeKind.Candidate);
        var candidate = rig.Store.All.Should().ContainSingle().Subject;
        candidate.Sources.Select(s => s.SignalRef).Should().BeEquivalentTo("comm-0001", "comm-0002");
    }

    [Fact(DisplayName = "FR-31: an office date after the day the email arrived fails a post-check, so the candidate is red")]
    public async Task AFutureOfficeDateIsRed()
    {
        var rig = new Rig();

        var outcome = await rig.Processor.ProcessAsync(Input(Ctnf(date: "2026-12-25")), default);

        outcome.Kind.Should().Be(OfficeNoticeOutcomeKind.Candidate);
        var candidate = rig.Store.All.Should().ContainSingle().Subject;
        candidate.Band.Should().Be(ConfidenceBand.Red);
        candidate.BandReasons.Should().Contain(GateCodes.PostCheckFailed);
    }

    [Fact(DisplayName = "FR-31: a right that is only a weak match makes the candidate red")]
    public async Task AWeakRightIsRed()
    {
        var maps = new OfficeSignalMapSource();
        var options = Wrap(Options());
        var store = new InMemoryCandidateStore();
        var weakAssets = Assets(
            new UnavailableOfficeNumberMatcher(),
            [(AssetMatchMethod.ParticipantCorrelation, new FakeRung(Sprk.Bff.Api.Services.Communication.Engine.RungKind.ParticipantCorrelation, () =>
                [new Sprk.Bff.Api.Services.Communication.Engine.RungMatch
                {
                    RegardingFieldName = "sprk_regardingipright",
                    Target = new Microsoft.Xrm.Sdk.EntityReference("sprk_ipright", Right),
                    Confidence = 0.99,
                    Provenance = "test",
                }]))]);
        var processor = new OfficeNoticeProcessor(
            Detector(maps), weakAssets, new CandidateIntake(store, NullLogger<CandidateIntake>.Instance),
            maps, _ => Task.FromResult(Loaded()), options, TimeProvider.System, NullLogger<OfficeNoticeProcessor>.Instance);

        await processor.ProcessAsync(Input(Ctnf()), default);

        var candidate = store.All.Should().ContainSingle().Subject;
        candidate.Band.Should().Be(ConfidenceBand.Red);
        candidate.BandReasons.Should().Contain(GateCodes.RightMatchWeak);
    }

    [Fact(DisplayName = "FR-31 (fail closed): with the default (unavailable) matcher a notice is unresolved, and nothing is stored")]
    public async Task NoRightIsUnresolved()
    {
        var rig = new Rig(numbers: (_, _, _) => NoMatch());

        var outcome = await rig.Processor.ProcessAsync(Input(Ctnf()), default);

        outcome.Kind.Should().Be(OfficeNoticeOutcomeKind.Unresolved);
        outcome.Code.Should().Be(AssetMatcher.NoMatchCode);
        rig.Store.All.Should().BeEmpty();
    }

    [Fact(DisplayName = "FR-31 (fail closed): two rights for a notice are unresolved with both ids kept, and nothing is stored")]
    public async Task TwoRightsAreUnresolved()
    {
        var rig = new Rig(numbers: (_, _, _) => Ambiguous(Right, OtherRight));

        var outcome = await rig.Processor.ProcessAsync(Input(Ctnf()), default);

        outcome.Kind.Should().Be(OfficeNoticeOutcomeKind.Unresolved);
        outcome.Code.Should().Be(AssetMatcher.AmbiguousCode);
        outcome.AlternativeRightIds.Should().BeEquivalentTo([Right, OtherRight]);
        rig.Store.All.Should().BeEmpty();
    }

    [Fact(DisplayName = "FR-31 (fail closed): a notice with no readable office date is unresolved, never given the day it arrived")]
    public async Task NoDateIsUnresolved()
    {
        var message = Mail("[CTNF] Application 18522988", "Document code: CTNF\nApplication No.: 18522988", "no-reply@notices.uspto.gov", sentAt: Sent);
        var rig = new Rig();

        var outcome = await rig.Processor.ProcessAsync(Input(message), default);

        outcome.Kind.Should().Be(OfficeNoticeOutcomeKind.Unresolved);
        outcome.Code.Should().Be("rules.office.date_missing");
        rig.Store.All.Should().BeEmpty();
        rig.Numbers.Calls.Should().BeEmpty("the asset is not matched for a notice that cannot become a candidate");
    }

    [Fact(DisplayName = "FR-31 (fail closed): a signal-map conflict is unresolved with the tied entries named")]
    public async Task ASignalConflictIsUnresolved()
    {
        var message = Mail("[CTNF] Application 18522988", "Document code: CTRS\nDate: 2026-11-02\nApplication No.: 18522988", "no-reply@notices.uspto.gov", sentAt: Sent);
        var rig = new Rig();

        var outcome = await rig.Processor.ProcessAsync(Input(message), default);

        outcome.Kind.Should().Be(OfficeNoticeOutcomeKind.Unresolved);
        outcome.Code.Should().Be("rules.office.signal_ambiguous");
        outcome.AlternativeEntryIds.Should().HaveCountGreaterThan(1);
        rig.Store.All.Should().BeEmpty();
    }

    [Fact(DisplayName = "FR-31: an office email the map cannot place is flagged for the interpreter, not stored")]
    public async Task AnUnplaceableNoticeIsUnclassified()
    {
        var message = Mail("Application 18522988 - New Thing", "Document code: ZZZZ\nDate: 2026-11-02\nApplication No.: 18522988", "no-reply@notices.uspto.gov", sentAt: Sent);
        var rig = new Rig();

        var outcome = await rig.Processor.ProcessAsync(Input(message), default);

        outcome.Kind.Should().Be(OfficeNoticeOutcomeKind.Unclassified);
        rig.Store.All.Should().BeEmpty();
    }

    [Fact(DisplayName = "FR-31: an associate's report and a client's instruction are handed to the intake harness with their request type")]
    public async Task ReportsAndInstructionsAreRouted()
    {
        var rig = new Rig();
        var report = Mail("Our ref LB/4000: response filed in 19/509,386", "We confirm that the reply was filed in the foreign counterpart.", "assoc@lisboa.example", sentAt: Sent);

        var outcome = await rig.Processor.ProcessAsync(Input(report), default);

        outcome.Kind.Should().Be(OfficeNoticeOutcomeKind.RoutedToIntake);
        outcome.RequestType.Should().Be(DocketIntakeRequestType.IpReport);
        rig.Store.All.Should().BeEmpty();
    }

    [Fact(DisplayName = "FR-31: an email that is nothing to do with an office is left to the ordinary ladder")]
    public async Task OtherMailIsLeftAlone()
    {
        var rig = new Rig();

        var outcome = await rig.Processor.ProcessAsync(Input(Mail("Lunch", "Friday?", "friend@example.com", sentAt: Sent)), default);

        outcome.Kind.Should().Be(OfficeNoticeOutcomeKind.NotAnOfficeNotice);
    }

    [Fact(DisplayName = "FR-31 (ADR-018): with the flag off nothing is read, loaded or stored")]
    public async Task TheFlagOffDoesNothing()
    {
        var rig = new Rig(enabled: false);

        var outcome = await rig.Processor.ProcessAsync(Input(Ctnf()), default);

        outcome.Kind.Should().Be(OfficeNoticeOutcomeKind.Disabled);
        rig.Loads.Should().Be(0);
        rig.Numbers.Calls.Should().BeEmpty();
        rig.Store.All.Should().BeEmpty();
    }

    [Fact(DisplayName = "FR-31: an outgoing message and a malformed signal reference are not processed")]
    public async Task OutgoingAndMalformedAreRefused()
    {
        var rig = new Rig();
        var outgoing = Mail("[CTNF] Application 18522988", "Document code: CTNF\nDate: 2026-11-02", "no-reply@notices.uspto.gov", sentAt: Sent, direction: CommunicationDirection.Outgoing);

        (await rig.Processor.ProcessAsync(Input(outgoing), default)).Kind.Should().Be(OfficeNoticeOutcomeKind.NotAnOfficeNotice);
        (await rig.Processor.ProcessAsync(Input(Ctnf(), " "), default)).Kind.Should().Be(OfficeNoticeOutcomeKind.Unresolved);
        rig.Store.All.Should().BeEmpty();
    }

    [Fact(DisplayName = "FR-31 (fail closed): with no release in force the processor is unavailable and stores nothing; a failed read keeps the release already held")]
    public async Task NoReleaseIsUnavailable()
    {
        var failing = false;
        var rig = new Rig(release: () => failing ? throw new InvalidOperationException("store down") : Loaded());

        (await rig.Processor.ProcessAsync(Input(Ctnf()), default)).Kind.Should().Be(OfficeNoticeOutcomeKind.Candidate);
        failing = true;
        (await rig.Processor.ProcessAsync(Input(Ctnf(app: "18522989"), "comm-0002"), default)).Kind.Should().Be(OfficeNoticeOutcomeKind.Candidate, "a store that cannot be read is not a withdrawn release");

        var empty = new Rig(release: () => new RuleStoreLoad(RuleStoreLoadState.NoRelease));
        var outcome = await empty.Processor.ProcessAsync(Input(Ctnf()), default);
        outcome.Kind.Should().Be(OfficeNoticeOutcomeKind.Unavailable);
        outcome.Code.Should().Be("rules.office.release_unavailable");
        empty.Store.All.Should().BeEmpty();
    }
}
