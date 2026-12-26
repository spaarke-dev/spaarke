using FluentAssertions;
using Spaarke.Dataverse.Ip;
using Sprk.Bff.Api.Services.Ip;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 024 (FR-15, design 5.7): the family number pattern and the key copy of a number. Domain-logic tests
/// (ADR-038): pure, no mocks, no I/O.
/// </summary>
public class IpNumberPatternTests
{
    private static IpNumberPattern Pattern(string text, IpNumberScope scope)
    {
        IpNumberPattern.Parse(text, scope, out var pattern, out var error).Should().BeTrue(error);
        return pattern!;
    }

    [Fact]
    public void Render_TheDesignExample_GivesTheTwelfthFamilyOfAClientInTheYear()
    {
        var pattern = Pattern("{client}-{type}{yyyy}-{seq:4}", IpNumberScope.Client);

        pattern.Render("ACME", "P", 2027, 12).Should().Be("ACME-P2027-0012");
    }

    [Fact]
    public void Render_ATwoDigitYearAndASequenceWiderThanItsWidth_KeepsEveryDigit()
    {
        var pattern = Pattern("{type}{yy}/{seq:2}", IpNumberScope.Firm);

        pattern.Render(null, "T", 2027, 7).Should().Be("T27/07");
        pattern.Render(null, "T", 2027, 123).Should().Be("T27/123");
    }

    [Theory]
    [InlineData("", "empty")]
    [InlineData("{type}{yyyy}", "no {seq:n}")]
    [InlineData("{seq:2}-{seq:3}", "more than one")]
    [InlineData("{type}-{foo}-{seq:4}", "unknown token '{foo}'")]
    [InlineData("{type}-{seq:0}", "unknown token")]
    [InlineData("{type}-{seq:10}", "unknown token")]
    [InlineData("{type}-{seq:4", "never closed")]
    [InlineData("{type}}-{seq:4}", "closing brace")]
    public void Parse_AMalformedPattern_IsRefusedWithTheReason(string text, string reason)
    {
        IpNumberPattern.Parse(text, IpNumberScope.Firm, out var pattern, out var error).Should().BeFalse();

        pattern.Should().BeNull();
        error.Should().Contain(reason);
    }

    [Theory]
    [InlineData("{type}{yyyy}-{seq:4}", "client", "{client}")]
    [InlineData("{client}-{yyyy}-{seq:4}", "type", "{type}")]
    public void Parse_AScopeTheNumberDoesNotShow_IsRefused_BecauseTwoScopesWouldRenderTheSameNumber(string text, string scope, string missing)
    {
        IpNumberPattern.Parse(text, IpNumberPattern.ParseScope(scope)!.Value, out _, out var error).Should().BeFalse();

        error.Should().Contain(missing);
    }

    [Fact]
    public void Parse_APatternThatCanRenderMoreThanTheColumnHolds_IsRefused()
    {
        IpNumberPattern.Parse(new string('x', 70) + "{client}-{seq:4}", IpNumberScope.Firm, out _, out var error).Should().BeFalse();

        error.Should().Contain("100 characters");
    }

    [Theory]
    [InlineData("ACME-P2027-0012", "ACME-P2027-0012")]
    [InlineData("acme/p/12", "ACME-P-12")]
    [InlineData("  12 / 345 . 6 ", "12-345-6")]
    [InlineData("--A--", "A")]
    [InlineData("///", "")]
    [InlineData(null, "")]
    public void Normalize_ASlashOrAnyOtherSeparator_NeverReachesTheKey(string? number, string expected) =>
        IpNumberPattern.Normalize(number).Should().Be(expected);

    [Fact]
    public void SequenceMatch_AClientScope_CountsTheClientsFamiliesOfEveryTypeInTheYear_AndNoOthers()
    {
        var pattern = Pattern("{client}-{type}{yyyy}-{seq:4}", IpNumberScope.Client);

        var (lead, match) = pattern.SequenceMatch("ACME", "P", 2027);

        lead.Should().Be("ACME-", "the text before the first free token is the index-friendly prefix");
        match.Match("ACME-P2027-0011").Groups["seq"].Value.Should().Be("0011");
        match.Match("ACME-T2027-0003").Success.Should().BeTrue("a client sequence is shared by the client's types");
        match.Match("ACME-P2026-0090").Success.Should().BeFalse("the year restarts the sequence");
        match.Match("BETA-P2027-0001").Success.Should().BeFalse("another client's family");
        match.Match("ACME-P2027-12").Success.Should().BeFalse("a number a user typed that does not follow the pattern is not counted");
    }
}
