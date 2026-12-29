using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Sprk.Onboarding.Job.Stages.Validate.Dedupe;
using Xunit;

namespace Sprk.Onboarding.Job.Tests.Stages.Validate;

/// <summary>Task 034 slice 5: when two values are one dedupe key. All data is synthetic.</summary>
public class DedupeKeyBuilderTests
{
    private static string? KeyOf(params object?[] values) => KeyOf(null, values);

    private static string? KeyOf(string? behavior, object?[] values) => DedupeKeyBuilder.KeyOf(
        values.Select((_, at) => new DedupeKeyPart($"c{at}", behavior)), column => values[int.Parse(column[1..], System.Globalization.CultureInfo.InvariantCulture)]);

    [Theory]
    [InlineData("Lynx & Vole, Inc.", "LYNX  VOLE INC")]
    [InlineData(" Lynx-Vole ", "lynx vole")]
    [InlineData("J.R. Ib\u00eds", "JR Ibis")]
    [InlineData("O\u2019Gnu", "o'gnu")]
    [InlineData("\uff2c\uff39\uff2e\uff38", "lynx")]
    [InlineData("Gnu@Example.test", "gnu@example.test")]
    [InlineData("Lynx.Vole.test", "LYNX.VOLE.TEST")]
    [InlineData("Lynx Vole Inc.", "lynx vole inc")]
    [InlineData("Lynx.", "lynx")]
    [InlineData("a.gnu@example.test; b@example.test", "A.Gnu@example.test, B@EXAMPLE.test.")]
    [InlineData("Lynx @ Vole", "Lynx Vole")]
    [InlineData("J.R.", "JR")]
    [InlineData("j.r", "JR")]
    [InlineData("I.B.M.", "IBM")]
    public void KeyOf_OneValueInTwoSpellings_IsOneKey(string one, string other) => KeyOf(one).Should().NotBeNull().And.Be(KeyOf(other));

    [Theory]
    [InlineData("12-3", "1-23")]
    [InlineData("1.5", "15")]
    [InlineData("a.gnu@example.test", "agnu@example.test")]
    [InlineData("gnu@a-b.test", "gnu@ab.test")]
    [InlineData("Lynx Vole", "LynxVole")]
    [InlineData("lynx.vole.test", "lynxvole.test")]
    [InlineData("lynx1.vole", "lynx1vole")]
    [InlineData("a.gnu@example.test; b@example.test", "agnu@example.test; b@example.test")]
    [InlineData("Lynx <a.gnu@example.test>", "Lynx <agnu@example.test>")]
    [InlineData("b@example.test a@lynx.vole.test", "b@example.test a@lynxvole.test")]
    [InlineData("jp.morgan.com", "jpmorgan.com")]
    [InlineData("a.bc", "abc")]
    [InlineData("ab.c", "abc")]
    [InlineData("J.1", "J1")]
    [InlineData("J..R", "JR")]
    [InlineData(".J.R", "JR")]
    [InlineData("a.b@c.d", "ab@cd")]
    public void KeyOf_TwoValues_AreTwoKeys(string one, string other) => KeyOf(one).Should().NotBe(KeyOf(other));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData(" - ")]
    [InlineData("\u200b")]
    public void KeyOf_WithABlankPart_IsNoKey(string? blank)
    {
        KeyOf("Lynx", blank).Should().BeNull();
        KeyOf(blank, "Lynx").Should().BeNull();
    }

    [Fact]
    public void KeyOf_PartsThatRunTogetherAlike_AreTwoKeys() => KeyOf("Lynx V", "ole").Should().NotBe(KeyOf("Lynx", "Vole"));

    [Fact]
    public void KeyOf_AStagedValueAndTheRecordsOwn_AreOneKey()
    {
        KeyOf(2L).Should().Be(KeyOf(new OptionSetValue(2))).And.Be(KeyOf(2)).And.Be(KeyOf(2.0)).And.NotBe(KeyOf(-2L));
        KeyOf(1.50m).Should().Be(KeyOf(new Money(1.5m))).And.Be(KeyOf(1.5));
        KeyOf(true).Should().NotBe(KeyOf(false));
    }

    [Fact]
    public void KeyOf_ADate_IsTheDayShownInAColumnOfDays_AndTheMomentInAUserLocalOne()
    {
        object?[] staged = ["2026-02-01T00:00:00+02:00"];

        KeyOf("DateOnly", staged).Should().Be(KeyOf("DateOnly", [new DateTime(2026, 2, 1)]));
        KeyOf("UserLocal", staged).Should().Be(KeyOf("UserLocal", [new DateTime(2026, 1, 31, 22, 0, 0, DateTimeKind.Utc)]))
            .And.Be(KeyOf("UserLocal", ["2026-01-31T22:00:00+00:00"]));
        KeyOf("UserLocal", ["Lynx"]).Should().BeNull();
    }

    [Theory]
    [InlineData("TimeZoneIndependent", "2026-02-01T23:30:00+02:00", "2026-02-01T23:30:00-05:00", "2026-02-01T23:30:00", true)]
    [InlineData("TimeZoneIndependent", "2026-02-01T23:30:00+00:00", "2026-02-01T18:30:00-05:00", "2026-02-01T23:30:00", false)]
    [InlineData("UserLocal", "2026-02-02T01:30:00+02:00", "2026-02-01T18:30:00-05:00", "2026-02-01T23:30:00", true)]
    [InlineData("UserLocal", "2026-02-01T23:30:00+00:00", "2026-02-01T23:30:00-05:00", "2026-02-01T23:30:00", false)]
    [InlineData("DateOnly", "2026-02-01T23:30:00-05:00", "2026-02-01T00:30:00+02:00", "2026-02-01T00:00:00", true)]
    [InlineData("DateOnly", "2026-02-01T23:30:00-05:00", "2026-02-02T04:30:00+00:00", "2026-02-01T00:00:00", false)]
    public void KeyOf_ADate_IsTheValueTheLoadWrites(string behavior, string one, string other, string stored, bool isOneKey)
    {
        var record = DateTime.Parse(stored, System.Globalization.CultureInfo.InvariantCulture);

        KeyOf(behavior, [one]).Should().NotBeNull().And.Be(KeyOf(behavior, [record]));
        (KeyOf(behavior, [other]) == KeyOf(behavior, [one])).Should().Be(isOneKey);
    }

    [Fact]
    public void KeyOf_ADateInAColumnOfAnotherBehaviour_IsNoKey() => KeyOf("Another", ["2026-02-01T00:00:00+02:00"]).Should().BeNull();
}
