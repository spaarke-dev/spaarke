using FluentAssertions;
using Spaarke.Rules.Model;
using Sprk.Bff.Api.Services.Communication.Models;
using Sprk.Bff.Api.Services.Rules.Intake.OfficeNotice;
using Xunit;
using static Sprk.Bff.Api.Tests.Services.Rules.Intake.OfficeNotice.OfficeNoticeTestSupport;

namespace Sprk.Bff.Api.Tests.Services.Rules.Intake.OfficeNotice;

/// <summary>spaarke-rules-engine-r1 task 505 (FR-31): the detector's decisions on hand-written messages (the corpus goldens are in <see cref="OfficeNoticeCorpusTests"/>).</summary>
public sealed class OfficeNoticeDetectorTests
{
    private static readonly DateTimeOffset Sent = new(2026, 11, 2, 9, 0, 0, TimeSpan.Zero);

    private const string CtnfBody =
        "A new communication has been issued for application 18522988.\nType: Non-Final Office Action\nDocument code: CTNF\nDate: 2026-11-02\nReply period: three (3) months from the mailing date.";

    private static NormalizedMessage Ctnf(string from = "USPTO Patent Center <no-reply@notices.uspto.gov>") =>
        Mail("[CTNF] Application 18522988 - Non-Final Office Action", CtnfBody, from, sentAt: Sent);

    [Fact(DisplayName = "FR-31: a code-led office email is placed on its Action type with the code as the method, never above yellow")]
    public void ACodeLedEmailIsPlacedAtMostYellow()
    {
        var recognition = Detector().Recognise(Ctnf(), Resolver);

        recognition.Kind.Should().Be(OfficeNoticeKind.OfficeNotice);
        recognition.Resolution!.ActionTypeCode.Should().Be("US.PAT.OA.NONFINAL.MAILED");
        recognition.Resolution.IsAmbiguous.Should().BeFalse();
        recognition.Resolution.Trust.Should().NotBe(SignalMapTrust.Green, "an email never earns green (task 115)");
        recognition.OfficeDate.Should().Be(new DateOnly(2026, 11, 2));
        recognition.Numbers.Should().ContainSingle(n => n.PrintedNumber == "18522988");
    }

    [Fact(DisplayName = "FR-31: Detect answers a structural match with the office-notice category and a code provenance when the flag is on and a release is held")]
    public void DetectAnswersAStructuralMatch()
    {
        var match = Detector(PublishedSource()).Detect(Ctnf());

        match.Should().NotBeNull();
        match!.Category.Should().Be("office-notice");
        match.Obligations.Should().Contain("deadline-response");
        match.Confidence.Should().Be(OfficeNoticeDetector.PlacedConfidence);
        match.Provenance.Should().StartWith("structural:office-notice:");
        match.Target.Should().BeNull("a detector names a category, never a record");
    }

    [Fact(DisplayName = "FR-31 (ADR-018): the flag defaults off and Detect then answers null")]
    public void TheFlagDefaultsOff()
    {
        new OfficeNoticeOptions().Enabled.Should().BeFalse();
        Detector(PublishedSource(), Options(enabled: false)).Detect(Ctnf()).Should().BeNull();
    }

    [Fact(DisplayName = "FR-31 (fail closed): with no release held the detector places nothing")]
    public void ColdSourcePlacesNothing() =>
        Detector(new OfficeSignalMapSource()).Detect(Ctnf()).Should().BeNull();

    [Fact(DisplayName = "FR-31: an outgoing message is never an office notice")]
    public void AnOutgoingMessageIsNeverAnOfficeNotice()
    {
        var outgoing = Mail("[CTNF] Application 18522988 - Non-Final Office Action", CtnfBody, "no-reply@notices.uspto.gov", sentAt: Sent, direction: CommunicationDirection.Outgoing);

        Detector(PublishedSource()).Detect(outgoing).Should().BeNull();
    }

    [Theory(DisplayName = "FR-31: the sender domain is the office's or one of its sub-domains, never a look-alike")]
    [InlineData("no-reply@uspto.gov", true)]
    [InlineData("no-reply@notices.uspto.gov", true)]
    [InlineData("USPTO <no-reply@NOTICES.USPTO.GOV>", true)]
    [InlineData("no-reply@uspto.gov.example.com", false)]
    [InlineData("no-reply@notuspto.gov", false)]
    public void TheSenderDomainDecidesTheOffice(string from, bool isOffice)
    {
        // No office name in the text, so only the sender can name the office.
        var message = Mail("[CTNF] Application 18522988", "Document code: CTNF\nDate: 2026-11-02\nApplication No.: 18522988", from, sentAt: Sent);

        var kind = Detector().Recognise(message, Resolver).Kind;

        (kind == OfficeNoticeKind.OfficeNotice).Should().Be(isOffice);
    }

    [Fact(DisplayName = "FR-31: a forward from a firm is recognised by the office's name in the pasted notice")]
    public void AForwardIsRecognisedByTheOfficeName()
    {
        var body = "FYI, please docket.\n\n---------- Forwarded message ----------\nFrom: someone\nDate: June 3, 2026\nSubject: Official communication\n\n"
            + "United States Patent and Trademark Office\nNon-Final Office Action\nMail Date: June 1, 2026\nApplication No.: 16/856,456\n";
        var message = Mail("FW: Non-Final Office Action - Application 16/856,456", body, "Partner <partner@firm.example>", sentAt: Sent);

        var recognition = Detector().Recognise(message, Resolver);

        recognition.Kind.Should().Be(OfficeNoticeKind.OfficeNotice);
        recognition.OfficeDate.Should().Be(new DateOnly(2026, 6, 1), "the forwarding header's own Date line is not the office's date");
    }

    [Fact(DisplayName = "FR-31: an office email the map cannot place is flagged unclassified, never given an Action type")]
    public void AnUnplaceableOfficeEmailIsUnclassified()
    {
        var message = Mail("Application 18522988 - Something New", "Document code: ZZZZ\nDate: 2026-11-02\nApplication No.: 18522988", sentAt: Sent);

        var recognition = Detector().Recognise(message, Resolver);

        recognition.Kind.Should().Be(OfficeNoticeKind.OfficeNoticeUnclassified);
        recognition.Resolution.Should().BeNull();
        Detector(PublishedSource()).Detect(message)!.Confidence.Should().Be(OfficeNoticeDetector.UnclassifiedConfidence);
    }

    [Fact(DisplayName = "FR-31: two signals of the best tier that name different Action types are a red conflict with nothing picked")]
    public void ConflictingCodesAreARedConflict()
    {
        var message = Mail("[CTNF] Application 18522988", "Document code: CTRS\nDate: 2026-11-02\nApplication No.: 18522988", sentAt: Sent);

        var recognition = Detector().Recognise(message, Resolver);

        recognition.Kind.Should().Be(OfficeNoticeKind.OfficeNotice);
        recognition.Resolution!.IsAmbiguous.Should().BeTrue();
        recognition.Resolution.Trust.Should().Be(SignalMapTrust.Red);
        recognition.Resolution.AlternativeEntryIds.Should().HaveCountGreaterThan(1);
    }

    [Fact(DisplayName = "FR-31: a code outranks a misleading title in the same message")]
    public void ACodeBeatsATitle()
    {
        var body = "Notice of Allowance and Fee(s) Due\nDocument code: CTNF\nDate: 2026-11-02\nApplication No.: 18522988";
        var message = Mail("Application 18522988", body, sentAt: Sent);

        var recognition = Detector().Recognise(message, Resolver);

        recognition.Resolution!.ActionTypeCode.Should().Be("US.PAT.OA.NONFINAL.MAILED");
        recognition.Method.Should().Be(Sprk.Bff.Api.Services.Rules.Intake.Gate.ResolutionMethod.Code);
    }

    [Fact(DisplayName = "FR-31: an email that is not from or about an office is left alone")]
    public void NotOfficeIsLeftAlone()
    {
        var message = Mail("Lunch on Friday?", "Are you free for lunch on Friday?", "friend@example.com", sentAt: Sent);

        var recognition = Detector().Recognise(message, Resolver);

        recognition.Kind.Should().Be(OfficeNoticeKind.NotOffice);
        Detector(PublishedSource()).Detect(message).Should().BeNull();
    }

    [Fact(DisplayName = "FR-31: a foreign associate's report and a client's instruction are routed to the intake harness, not read as an office notice")]
    public void ReportsAndInstructionsAreRouted()
    {
        var report = Mail("Our ref LB/4000: response filed in 19/509,386", "We confirm that the reply was filed on 2026-07-28 in the foreign counterpart.", "assoc@lisboa.example", sentAt: Sent);
        var instruction = Mail("Re: 18/402,684", "Please abandon application 18/402,684 and let it lapse.", "client@corp.example", sentAt: Sent);

        var reportRecognition = Detector().Recognise(report, Resolver);
        var instructionRecognition = Detector().Recognise(instruction, Resolver);

        reportRecognition.Kind.Should().Be(OfficeNoticeKind.RoutedToIntake);
        reportRecognition.RequestType.Should().Be(DocketIntakeRequestType.IpReport);
        instructionRecognition.Kind.Should().Be(OfficeNoticeKind.RoutedToIntake);
        instructionRecognition.RequestType.Should().Be(DocketIntakeRequestType.IpInstruction);
        Detector(PublishedSource()).Detect(report).Should().BeNull("a routed email is not an office notice for the engine's rung 3");
    }

    [Fact(DisplayName = "FR-31: an email from the office is never routed as a report or an instruction, whatever its words")]
    public void AnOfficeSenderIsNeverRouted()
    {
        var message = Mail("Notice", "Please respond. A reply was filed for 18/402,684. For your records.", "no-reply@uspto.gov", sentAt: Sent);

        Detector().Recognise(message, Resolver).Kind.Should().NotBe(OfficeNoticeKind.RoutedToIntake);
    }
}
