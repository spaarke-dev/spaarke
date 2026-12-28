using FluentAssertions;
using Spaarke.Rules.Model;
using Sprk.Bff.Api.Services.Rules.Intake.OfficeNotice;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Intake.OfficeNotice;

/// <summary>spaarke-rules-engine-r1 task 505 (FR-31): what the reader takes from a notice's text, and what it must not.</summary>
public sealed class OfficeNoticeReaderTests
{
    [Fact(DisplayName = "FR-31: labelled application, serial, registration and patent numbers are read with spaces removed and their kind")]
    public void LabelledNumbersAreRead()
    {
        var scan = "Application No.: 19 / 460,366\nSerial Number: 97/500,001\nRegistration Number: 5,200,101\nPatent No.: 11,735,772";

        var numbers = OfficeNoticeReader.Numbers("US", null, scan, OfficeNoticeTestSupport.Patterns);

        numbers.Select(n => (n.PrintedNumber, n.Kind)).Should().Equal(
            ("19/460,366", OfficeNumberKind.Application),
            ("97/500,001", OfficeNumberKind.Application),
            ("5,200,101", OfficeNumberKind.Registration),
            ("11,735,772", OfficeNumberKind.Registration));
        numbers.Select(n => n.IpType).Should().Equal(ContentIpType.Patent, ContentIpType.Trademark, ContentIpType.Trademark, ContentIpType.Patent);
    }

    [Theory(DisplayName = "FR-31: a number the notice names as someone else's asset (a parent, a family member, a cited reference) is not its own")]
    [InlineData("Parent application: 19/712,005")]
    [InlineData("This is a continuation of earlier application 18/111,222")]
    [InlineData("Priority application No.: 17/333,444")]
    [InlineData("Cited patent No.: 11,111,111")]
    public void TheAssetsOfOthersAreNotRead(string text)
    {
        OfficeNoticeReader.Numbers("US", null, text, OfficeNoticeTestSupport.Patterns).Should().BeEmpty();
    }

    [Fact(DisplayName = "FR-31: the subject's suffix form is read, and the same number twice is one number")]
    public void TheSubjectSuffixIsReadOnce()
    {
        var numbers = OfficeNoticeReader.Numbers("US", "Notice of Abandonment - Application 18/402684", "Application No.: 18 / 402,684", OfficeNoticeTestSupport.Patterns);

        numbers.Should().ContainSingle();
    }

    [Fact(DisplayName = "FR-31: no more than the ceiling of numbers is read from one notice")]
    public void TheNumbersAreCapped()
    {
        var scan = string.Join("\n", Enumerable.Range(0, 20).Select(i => $"Application No.: 18/{400000 + i}"));

        OfficeNoticeReader.Numbers("US", null, scan, OfficeNoticeTestSupport.Patterns).Should().HaveCount(OfficeNoticeReader.MaxNumbers);
    }

    [Theory(DisplayName = "FR-31: the office date is read from a labelled line in the formats the offices print")]
    [InlineData("Mail Date: June 1, 2026", 2026, 6, 1)]
    [InlineData("Issue Date: 05/27/2026", 2026, 5, 27)]
    [InlineData("Notice Date: Dec 2, 2026", 2026, 12, 2)]
    [InlineData("Date Mailed: 2026-04-16", 2026, 4, 16)]
    [InlineData("Receipt Date: 3 March 2026", 2026, 3, 3)]
    public void TheLabelledDateIsRead(string line, int year, int month, int day)
    {
        OfficeNoticeReader.OfficeDate("US", line, OfficeNoticeTestSupport.Patterns).Should().Be((new DateOnly(year, month, day), (string?)null));
    }

    [Fact(DisplayName = "FR-31: a forwarded message's own Date header is not the office's date, but a bare Date line of the notice is")]
    public void TheForwardingHeaderDateIsIgnored()
    {
        var forwarded = "From: x\nDate: June 3, 2026\nSubject: Official communication\n\nMail Date: June 1, 2026";
        var bare = "A new communication has been issued.\nType: Non-Final Office Action\nDate: 2026-06-15\nFiling date 2026-05-18; 24 claims.";

        OfficeNoticeReader.OfficeDate("US", forwarded, OfficeNoticeTestSupport.Patterns).Date.Should().Be(new DateOnly(2026, 6, 1));
        OfficeNoticeReader.OfficeDate("US", bare, OfficeNoticeTestSupport.Patterns).Date.Should().Be(new DateOnly(2026, 6, 15));
        OfficeNoticeReader.OfficeDate("US", "From: x\nDate: June 3, 2026\nSubject: hello", OfficeNoticeTestSupport.Patterns).Problem.Should().Be("missing");
    }

    [Fact(DisplayName = "FR-31: two different labelled dates are a conflict, no date at all is missing, a label with no date is unreadable")]
    public void DateProblemsAreNamed()
    {
        OfficeNoticeReader.OfficeDate("US", "Mail Date: June 1, 2026\nIssue Date: June 9, 2026", OfficeNoticeTestSupport.Patterns).Should().Be(((DateOnly?)null, "conflict"));
        OfficeNoticeReader.OfficeDate("US", "nothing here", OfficeNoticeTestSupport.Patterns).Should().Be(((DateOnly?)null, "missing"));
        OfficeNoticeReader.OfficeDate("US", "Mail Date: sometime soon", OfficeNoticeTestSupport.Patterns).Should().Be(((DateOnly?)null, "unreadable"));
        OfficeNoticeReader.OfficeDate("US", "Mail Date: June 1, 2026\nIssue Date: 06/01/2026", OfficeNoticeTestSupport.Patterns).Date.Should().Be(new DateOnly(2026, 6, 1), "the same date twice is one date");
    }

    [Theory(DisplayName = "FR-31: a slash date is month first only for the US; elsewhere it is read only when one order is possible")]
    [InlineData("US", "03/04/2026", 2026, 3, 4)]
    [InlineData("EP", "13/04/2026", 2026, 4, 13)]
    [InlineData("EP", "04/13/2026", 2026, 4, 13)]
    public void SlashDatesAreReadByOffice(string office, string text, int year, int month, int day)
    {
        OfficeNoticeReader.ParseDate(text, office, OfficeNoticeTestSupport.Patterns).Should().Be(new DateOnly(year, month, day));
    }

    [Fact(DisplayName = "FR-31: an ambiguous slash date outside the US is not guessed")]
    public void AnAmbiguousSlashDateIsNotGuessed()
    {
        OfficeNoticeReader.ParseDate("03/04/2026", "EP", OfficeNoticeTestSupport.Patterns).Should().BeNull();
        OfficeNoticeReader.ParseDate("31/02/2026", "EP", OfficeNoticeTestSupport.Patterns).Should().BeNull();
    }
}
