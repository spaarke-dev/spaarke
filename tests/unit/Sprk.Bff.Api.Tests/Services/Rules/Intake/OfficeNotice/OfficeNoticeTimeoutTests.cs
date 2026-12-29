using System.Text.RegularExpressions;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Spaarke.Rules.SignalMap;
using Sprk.Bff.Api.Services.Communication.Models;
using Sprk.Bff.Api.Services.Rules.Intake.Gate;
using Sprk.Bff.Api.Services.Rules.Intake.OfficeNotice;
using Sprk.Bff.Api.Tests.Services.Rules.Intake.Gate;
using Xunit;
using static Sprk.Bff.Api.Tests.Services.Rules.Intake.OfficeNotice.OfficeNoticeTestSupport;

namespace Sprk.Bff.Api.Tests.Services.Rules.Intake.OfficeNotice;

/// <summary>
/// spaarke-rules-engine-r1 task 505 (FR-31): an email that is not read to the end in time ends in an outcome of its own, wherever the time ran
/// out. The time-out is forced by a pattern that cannot finish on any machine; every other pattern runs without a limit.
/// </summary>
public sealed class OfficeNoticeTimeoutTests
{
    private const string FromOffice = "Office <no-reply@notices.uspto.gov>";
    private const string FromFirm = "Partner <partner@firm.example>";
    private const string MessageId = "<m-1@example>";
    private const string Subject = "RE: [CTNF] Application 18522988 - Non-Final Office Action";
    private const string Body =
        "United States Patent and Trademark Office\nDocument code: CTNF\nMail Date: June 1, 2026\nApplication No.: 18522988\nPlease respond.";

    /// <summary>Tries every way to split the text (2 to the power of its length) before it could answer.</summary>
    private static readonly Regex NeverFinishes = new(@"^(([\s\S])+)+\0$", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(1));

    public enum Place
    {
        Html,
        Numbers,
        Date,
        Signals,
        SubjectLine,
        Routing,
    }

    private static OfficeNoticePatterns TimingOutAt(Place place) => place switch
    {
        Place.Html => Patterns with { Tags = NeverFinishes },
        Place.Numbers => Patterns with { LabelledApplication = NeverFinishes },
        Place.Date => Patterns with { SpecificDate = NeverFinishes },
        Place.Signals => Patterns with { DocumentCodeLine = NeverFinishes },
        Place.SubjectLine => Patterns with { ReplyPrefix = NeverFinishes },
        _ => Patterns with { AssetReference = NeverFinishes },
    };

    private static NormalizedMessage Notice(Place place, string from)
    {
        // Routing is asked only about mail that names no office.
        var body = place == Place.Routing ? "Please abandon application 18/402,684 and let it lapse." : Body;
        return new NormalizedMessage
        {
            Direction = CommunicationDirection.Incoming,
            InternetMessageId = MessageId,
            From = from,
            Subject = place == Place.Routing ? "Your file" : Subject,
            BodyText = place == Place.Html ? null : body,
            BodyHtml = place == Place.Html ? "<p>" + body + "</p>" : null,
            SentAt = new DateTimeOffset(2026, 6, 2, 9, 0, 0, TimeSpan.Zero),
        };
    }

    private static OfficeNoticeProcessor Processor(OfficeNoticePatterns patterns, InMemoryCandidateStore store, ILogger<OfficeNoticeProcessor> logger)
    {
        var maps = new OfficeSignalMapSource();
        return new OfficeNoticeProcessor(
            Detector(maps, patterns: patterns),
            Assets(new FakeNumberMatcher((_, _, _) => Matched(Guid.Parse("cccccccc-0000-0000-0000-000000000003")))),
            new CandidateIntake(store, NullLogger<CandidateIntake>.Instance),
            maps,
            _ => Task.FromResult(Loaded()),
            Wrap(Options()),
            TimeProvider.System,
            logger);
    }

    [Theory(DisplayName = "FR-31: a time-out on an office's own mail is unclassified with its own code: not 'not office', not placed, one log line")]
    [InlineData(Place.Html)]
    [InlineData(Place.Numbers)]
    [InlineData(Place.Date)]
    [InlineData(Place.Signals)]
    [InlineData(Place.SubjectLine)]
    public async Task AnOfficesOwnMailIsUnclassified(Place place)
    {
        var message = Notice(place, FromOffice);
        var recognition = Detector(patterns: TimingOutAt(place)).Recognise(message, Resolver);
        recognition.Kind.Should().Be(OfficeNoticeKind.OfficeNoticeUnclassified);
        recognition.Code.Should().Be("rules.office.timed_out");
        recognition.Office.Should().Be("US");
        recognition.Resolution.Should().BeNull();
        recognition.Numbers.Should().BeEmpty("half a reading can name the wrong right");
        recognition.DateProblem.Should().BeNull("the date is not known to be missing");

        var store = new InMemoryCandidateStore();
        var log = new LineLog<OfficeNoticeProcessor>();
        var outcome = await Processor(TimingOutAt(place), store, log).ProcessAsync(new OfficeNoticeInput(message, "comm-1"), default);
        outcome.Kind.Should().Be(OfficeNoticeOutcomeKind.Unclassified);
        outcome.Code.Should().Be("rules.office.timed_out");
        store.All.Should().BeEmpty();
        log.Lines.Should().ContainSingle().Which.Should().Contain("comm-1").And.Contain("rules.office.timed_out").And.NotContain("18522988");
    }

    [Theory(DisplayName = "FR-31: a time-out on any other mail is undetermined and goes to a person: not 'not office', not placed, not routed, one log line")]
    [InlineData(Place.Html)]
    [InlineData(Place.Numbers)]
    [InlineData(Place.Date)]
    [InlineData(Place.Signals)]
    [InlineData(Place.SubjectLine)]
    [InlineData(Place.Routing)]
    public async Task OtherMailIsUndetermined(Place place)
    {
        var message = Notice(place, FromFirm);
        var recognition = Detector(patterns: TimingOutAt(place)).Recognise(message, Resolver);
        recognition.Kind.Should().Be(OfficeNoticeKind.Undetermined);
        recognition.Code.Should().Be("rules.office.timed_out");
        recognition.Resolution.Should().BeNull();
        recognition.RequestType.Should().BeNull();

        var store = new InMemoryCandidateStore();
        var log = new LineLog<OfficeNoticeProcessor>();
        var outcome = await Processor(TimingOutAt(place), store, log).ProcessAsync(new OfficeNoticeInput(message, "comm-1"), default);
        outcome.Kind.Should().Be(OfficeNoticeOutcomeKind.Unresolved);
        outcome.Code.Should().Be("rules.office.timed_out");
        store.All.Should().BeEmpty();
        log.Lines.Should().ContainSingle().Which.Should().Contain("comm-1").And.Contain("rules.office.timed_out").And.NotContain("18522988");
    }

    [Fact(DisplayName = "FR-31: after a time-out the engine is told of an office's own mail only, never as placed, and each time-out is logged once by message id")]
    public void TheEngineIsToldOnlyWhatIsKnown()
    {
        var log = new LineLog<OfficeNoticeDetector>();
        var detector = Detector(PublishedSource(), patterns: TimingOutAt(Place.Numbers), logger: log);

        detector.Detect(Notice(Place.Numbers, FromOffice))!.Confidence.Should().Be(OfficeNoticeDetector.UnclassifiedConfidence);
        detector.Detect(Notice(Place.Numbers, FromFirm)).Should().BeNull();

        log.Lines.Should().HaveCount(2).And.OnlyContain(l => l.Contains(MessageId) && l.Contains("rules.office.timed_out") && !l.Contains("18522988"));
    }

    [Fact(DisplayName = "FR-31: without a time-out the same mail is placed or routed, other mail is still not an office's, and nothing is logged")]
    public void WithoutATimeoutNothingChanges()
    {
        var log = new LineLog<OfficeNoticeDetector>();
        var detector = Detector(PublishedSource(), logger: log);
        var lunch = Mail("Lunch on Friday?", "Are you free for lunch on Friday?", "friend@example.com");

        detector.Recognise(Notice(Place.Html, FromFirm), Resolver).Kind.Should().Be(OfficeNoticeKind.OfficeNotice);
        detector.Recognise(Notice(Place.Numbers, FromOffice), Resolver).Kind.Should().Be(OfficeNoticeKind.OfficeNotice);
        detector.Recognise(Notice(Place.Routing, FromFirm), Resolver).Kind.Should().Be(OfficeNoticeKind.RoutedToIntake);
        detector.Recognise(lunch, Resolver).Should().Match<OfficeNoticeRecognition>(r => r.Kind == OfficeNoticeKind.NotOffice && r.Code == "rules.office.not_office");

        detector.Detect(Notice(Place.Numbers, FromOffice)).Should().NotBeNull();
        detector.Detect(lunch).Should().BeNull();
        log.Lines.Should().BeEmpty();
    }

    [Theory(DisplayName = "FR-31: a signal-map pattern that does not finish is a time-out, never a weaker placing")]
    [InlineData("aaaa", false)]
    [InlineData("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa!", true)]
    public void ASignalMapPatternThatDoesNotFinish_IsATimeOut(string firstLine, bool timesOut)
    {
        var maps = Loaded().Index!.Content.SignalMaps;
        var title = maps.SelectMany(m => m.Entries).First(e => e.Value == "Non-Final Office Action");
        var other = new SignalPatternRule(title with { Id = "US-PAT-9999", Scope = title.Scope with { Offices = ["JP"] } }, "^(a+)+$");
        var resolver = new SignalMapResolver(maps, [other], TimeSpan.FromMilliseconds(50));
        var message = Notice(Place.Date, FromOffice) with { Subject = null, BodyText = firstLine + "\nNon-Final Office Action" };

        var recognition = Detector(new OfficeSignalMapSource(), patterns: Patterns).Recognise(message, resolver);

        (recognition.Code == OfficeNoticeDetector.TimedOutCode).Should().Be(timesOut);
        recognition.Resolution?.ActionTypeCode.Should().Be("US.PAT.OA.NONFINAL.MAILED");
        (recognition.Resolution is null).Should().Be(timesOut);
    }

    [Fact(DisplayName = "FR-31: every pattern in use keeps its time limit")]
    public void EveryPatternInUseHasATimeLimit()
    {
        var patterns = typeof(OfficeNoticePatterns).GetProperties().Where(p => p.PropertyType == typeof(Regex)).ToList();

        patterns.Should().NotBeEmpty();
        patterns.Should().OnlyContain(p => ((Regex)p.GetValue(OfficeNoticePatterns.Default)!).MatchTimeout == TimeSpan.FromSeconds(1));
    }

    private sealed class LineLog<T> : ILogger<T>
    {
        public List<string> Lines { get; } = [];

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Lines.Add(formatter(state, exception));
    }
}
