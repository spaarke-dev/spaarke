using System.Text.Json;
using FluentAssertions;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Ai.PublicContracts;

// specialist-legal-agents-contracts-r2 task 022 (FR-19). AgreementQuoteCheck is a port of the accelerator engine's library_grid.check_quote.
// Two copies of one rule drift unless one file holds them both: this test and acclerator-r1's unittest (src/accelerators/core/engines/tests)
// run the SAME cases, tests/fixtures/check-quote-parity/cases.json, so a change to either rule fails on whichever side lags.
public class AgreementQuoteCheckParityTests
{
    private sealed record Case(string Id, string Quote, string? Text, string Expected);

    private static IReadOnlyList<Case> LoadCases()
    {
        var path = FixturePath();
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        var cases = doc.RootElement.GetProperty("cases").EnumerateArray()
            .Select(c => new Case(
                c.GetProperty("id").GetString()!,
                c.GetProperty("quote").GetString()!,
                c.GetProperty("text").ValueKind == JsonValueKind.Null ? null : c.GetProperty("text").GetString(),
                c.GetProperty("expected").GetString()!))
            .ToList();
        return cases;
    }

    private static string FixturePath()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "src", "server", "api", "Sprk.Bff.Api", "Program.cs")))
            {
                var path = Path.Combine(dir.FullName, "tests", "fixtures", "check-quote-parity", "cases.json");
                if (!File.Exists(path))
                {
                    throw new InvalidOperationException(
                        $"Resolved repo root '{dir.FullName}' but the shared quote-check cases are not at 'tests/fixtures/check-quote-parity/cases.json'. "
                        + "This test and the accelerator's unittest both read that file; moving it silently unhooks the parity check.");
                }

                return path;
            }
        }

        throw new InvalidOperationException("Could not find the repo root (src/server/api/Sprk.Bff.Api/Program.cs) above the test output folder.");
    }

    private static string Run(Case c) => AgreementQuoteCheck.Check(c.Quote, c.Text is null ? null : AgreementQuoteCheck.Normalize(c.Text));

    [Fact]
    public void TheSharedCasesExist_AndEachExpectsOneOfTheThreeResults()
    {
        var cases = LoadCases();
        cases.Should().HaveCountGreaterThan(10, "a missing or emptied fixture must fail, never pass by checking nothing");
        cases.Select(c => c.Id).Should().OnlyHaveUniqueItems();
        cases.Should().OnlyContain(c => c.Expected == AgreementQuoteCheck.Verified || c.Expected == AgreementQuoteCheck.NotFound || c.Expected == AgreementQuoteCheck.Unchecked);
        cases.Select(c => c.Expected).Distinct().Should().HaveCount(3, "every result is pinned by at least one case");
    }

    [Fact]
    public void EverySharedCase_GivesTheEnginesResult()
    {
        var wrong = LoadCases().Where(c => Run(c) != c.Expected).Select(c => $"{c.Id}: expected {c.Expected}, got {Run(c)}").ToList();
        wrong.Should().BeEmpty("the BFF's quote check is the engine's rule, case for case");
    }

    [Fact]
    public void MustFire_ACaseWithItsExpectedResultFlipped_IsCaught()
    {
        var c = LoadCases().First(x => x.Expected == AgreementQuoteCheck.Verified);
        var flipped = c with { Expected = AgreementQuoteCheck.NotFound };
        Run(flipped).Should().NotBe(flipped.Expected, "the comparison above must be able to fail");
    }

    [Theory]
    [InlineData("liability is capped", "the liability is capped at fees", "verified")]
    [InlineData("liability is uncapped", "the liability is capped at fees", "NOT FOUND")]
    [InlineData("liability ... at fees", "the liability is capped at fees", "verified")]
    public void NoFuzzyMatch_AnyMissingPartIsNotFound(string quote, string text, string expected) =>
        AgreementQuoteCheck.Check(quote, AgreementQuoteCheck.Normalize(text)).Should().Be(expected);

    [Fact]
    public void Normalize_CollapsesThePythonOnlySeparators_U001CToU001F()
    {
        AgreementQuoteCheck.Normalize("a\u001cb\u001fc").Should().Be("a b c");
        AgreementQuoteCheck.Normalize("  x \t\n y  ").Should().Be("x y");
    }
}
