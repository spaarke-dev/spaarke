using System.Text.Json;
using FluentAssertions;
using Sprk.Bff.Api.Services.Ip;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 020 (FR-10, FR-18): the one shared office-number normaliser, over US, PCT, WO, EP, Madrid and
/// Hague formats. Domain-logic tests (ADR-038): a pure function, no mocks.
/// </summary>
public class IpNumberNormalizerTests
{
    [Theory]
    [InlineData("US 17/123,456", "17123456")]     // FR-18 example: the US label is dropped
    [InlineData("17/123,456", "17123456")]
    [InlineData("17123456", "17123456")]
    [InlineData("PCT/US2023/012345", "PCTUS2023012345")]
    [InlineData("WO 2023/123456", "WO2023123456")]
    [InlineData("EP 23 123 456.7", "EP231234567")]
    [InlineData("EP1234567B1", "EP1234567B1")]    // Normalise never removes a kind code
    [InlineData("IR 1 234 567", "IR1234567")]     // Madrid: no label stripping, so IR and US stay distinct
    [InlineData("1 234 567", "1234567")]
    [InlineData("DM/123 456", "DM123456")]        // Hague: DM is part of the number
    public void Normalise_StatedExamples(string printed, string expected) =>
        IpNumberNormalizer.Normalise(printed).Should().Be(expected);

    [Theory]
    [InlineData("pct/us2023/012345", "PCTUS2023012345")]
    [InlineData("  wo 2023/123456  ", "WO2023123456")]
    [InlineData("ep 23-123-456.7", "EP231234567")]
    public void Normalise_UpperCasesAndTrims(string printed, string expected) =>
        IpNumberNormalizer.Normalise(printed).Should().Be(expected);

    // Task 033 (task 020 notes, office-aware comparison): both printed forms of one office number reach the stored form.
    [Theory]
    [InlineData("EP", "EP23123456.7", "EP231234567", "231234567")]      // printed with the office prefix
    [InlineData("EP", "23123456.7", "231234567", "EP231234567")]        // printed without it
    [InlineData("ep", " 23 123 456.7 ", "231234567", "EP231234567")]    // the office code is any case
    [InlineData("WO", "PCT/US2023/050012", "PCTUS2023050012", "WOPCTUS2023050012")]
    public void NormaliseForOffice_ReturnsThePlainFormAndTheOtherPrintedForm(string office, string printed, string plain, string other)
    {
        var forms = IpNumberNormalizer.NormaliseForOffice(office, printed);

        forms[0].Should().Be(plain);
        forms.Should().Contain(other);
    }

    [Fact]
    public void NormaliseForOffice_AWoNumberAlsoGetsItsPctForm_AndUsHasOneForm()
    {
        IpNumberNormalizer.NormaliseForOffice("WO", "US2023/050012").Should().Contain("PCTUS2023050012");
        IpNumberNormalizer.NormaliseForOffice("US", "US 17/123,456").Should().Equal("17123456");
    }

    [Theory]
    [InlineData(null, "17/123,456", "17123456")]   // no office: the plain form only
    [InlineData("EP", null, null)]
    [InlineData("EP", " / - ", null)]
    public void NormaliseForOffice_NoOfficeOrNoNumber(string? office, string? printed, string? plainForm)
    {
        var forms = IpNumberNormalizer.NormaliseForOffice(office, printed);

        if (plainForm is null)
        {
            forms.Should().BeEmpty();
        }
        else
        {
            forms.Should().Equal(plainForm);
        }
    }

    // DEF-27 (#4057): the office-canonical identity number.
    [Theory]
    [InlineData("EP", "EP23123456.7", "231234567")]           // own prefix removed
    [InlineData("EP", "23123456.7", "231234567")]             // no prefix: unchanged
    [InlineData("ep", " ep 23-123-456.7 ", "231234567")]      // any case
    [InlineData("WO", "PCT/US2023/050012", "US2023050012")]   // PCT marker removed, receiving office kept
    [InlineData("WO", "US2023/050012", "US2023050012")]       // the bare form keeps its US receiving office
    [InlineData("wo", "pct/us2023/050012", "US2023050012")]
    [InlineData("WO", "PCT/IB2023/050012", "IB2023050012")]
    [InlineData("WO", "PCT/2023/050012", "2023050012")]       // a marker with no receiving office
    [InlineData("WO", "WO 2023/123456", "2023123456")]         // own prefix removed at WO too
    [InlineData("WO", "IR 1 234 567", "IR1234567")]           // a Madrid IR label is not a receiving office marker: unchanged
    [InlineData("US", "US 17/123,456", "17123456")]
    [InlineData("US", "17/123,456", "17123456")]
    public void IdentityNumber_BothSpellingsOfOneNumber_GiveOneForm(string office, string printed, string expected) =>
        IpNumberNormalizer.IdentityNumber(office, printed).Should().Be(expected);

    [Theory]
    [InlineData("EP", "DE 10 2023 123 456.7", "DE1020231234567")]   // another office's prefix is never removed
    [InlineData("DE", "EP23123456.7", "EP231234567")]
    [InlineData("WO", "EP 2023/050012", "EP2023050012")]            // at WO, EP reads as the receiving office: kept
    [InlineData("EP", "PCT/US2023/050012", "PCTUS2023050012")]      // the PCT marker is removed only at WO
    [InlineData(null, "EP23123456.7", "EP231234567")]                // no office: the plain form
    [InlineData("E", "EP23123456.7", "EP231234567")]                 // not an ST.3 code: the plain form
    [InlineData("EP", "EPX123", "EPX123")]                           // own code not followed by a digit: kept
    public void IdentityNumber_ForeignPrefixesAndUnknownOffices_AreNotStripped(string? office, string printed, string expected) =>
        IpNumberNormalizer.IdentityNumber(office, printed).Should().Be(expected);

    [Fact]
    public void IdentityNumber_TwoDifferentNumbers_StayDifferent()
    {
        IpNumberNormalizer.IdentityNumber("EP", "EP23123456.7").Should().NotBe(IpNumberNormalizer.IdentityNumber("EP", "EP23123457.7"));
        IpNumberNormalizer.IdentityNumber("WO", "PCT/US2023/050012").Should().NotBe(IpNumberNormalizer.IdentityNumber("WO", "PCT/IR2023/050012"));
        IpNumberNormalizer.IdentityNumber("WO", "US2023/050012").Should().NotBe(IpNumberNormalizer.IdentityNumber("WO", "2023/050012"));
    }

    [Theory]
    [InlineData("EP", null)]
    [InlineData("WO", "   ")]
    [InlineData(null, "/ - . ,")]
    public void IdentityNumber_NoNumber_IsNull_SoTheRightIsNotKeyed(string? office, string? printed) =>
        IpNumberNormalizer.IdentityNumber(office, printed).Should().BeNull();

    [Theory]
    [InlineData("EP", "EP23123456.7")]
    [InlineData("EP", "23123456.7")]
    [InlineData("WO", "PCT/US2023/050012")]
    [InlineData("WO", "US2023/050012")]
    [InlineData("WO", "WO 2023/123456")]
    [InlineData("US", "US 17/123,456")]
    [InlineData("DE", "EP23123456.7")]
    [InlineData(null, "17/123,456")]
    public void IdentityNumber_IsIdempotent_AndIsAlwaysOneOfTheFormsNormaliseForOfficeReturns(string? office, string printed)
    {
        var identity = IpNumberNormalizer.IdentityNumber(office, printed);

        IpNumberNormalizer.IdentityNumber(office, identity).Should().Be(identity);
        IpNumberNormalizer.NormaliseForOffice(office, printed).Should().Contain(identity!, "a mail match finds a right by its identity number");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\t\r\n")]
    [InlineData("/ - . ,")]
    public void Normalise_NullEmptyWhitespaceOrOnlySeparators_ReturnsNull(string? printed) =>
        IpNumberNormalizer.Normalise(printed).Should().BeNull();

    [Theory]
    [InlineData("17123456")]
    [InlineData("PCTUS2023012345")]
    [InlineData("EP231234567")]
    [InlineData("EP1234567B1")]
    [InlineData("DM123456")]
    [InlineData("1234567")]
    public void Normalise_AlreadyNormalised_IsUnchanged(string normalised) =>
        IpNumberNormalizer.Normalise(normalised).Should().Be(normalised);

    [Theory]
    [InlineData("USX123", "USX123")]   // a label is dropped only before a digit
    [InlineData("IR2023/050012", "IR2023050012")]   // never collides with US2023/050012
    [InlineData("US", "US")]
    public void Normalise_LabelNotFollowedByDigit_IsKept(string printed, string expected) =>
        IpNumberNormalizer.Normalise(printed).Should().Be(expected);

    [Fact]
    public void Split_EpNumberWithKindCode_YieldsNumberAndKindCodeSeparately()
    {
        var parts = IpNumberNormalizer.Split("EP 1 234 567 B1");

        parts.Should().Be(new IpNumberNormalizer.IpNumberParts("EP1234567", "B1"));
    }

    [Theory]
    [InlineData("US 10,123,456 B2", "10123456", "B2")]
    [InlineData("WO 2023/123456 A1", "WO2023123456", "A1")]
    [InlineData("EP1234567A", "EP1234567", "A")]
    [InlineData("EP 1234567 a9", "EP1234567", "A9")]
    public void Split_PrintedKindCode_IsSeparated(string printed, string number, string kind) =>
        IpNumberNormalizer.Split(printed).Should().Be(new IpNumberNormalizer.IpNumberParts(number, kind));

    [Theory]
    [InlineData("17/123,456", "17123456")]
    [InlineData("DM/123 456", "DM123456")]
    [InlineData("PCT/US2023/012345", "PCTUS2023012345")]
    [InlineData("EP 23 123 456.7", "EP231234567")]
    [InlineData("ZL 2025 8 0001234.X", "ZL202580001234X")]   // a trailing check character is not a kind code
    public void Split_NoKindCode_ReturnsNumberAndNullKind(string printed, string number) =>
        IpNumberNormalizer.Split(printed).Should().Be(new IpNumberNormalizer.IpNumberParts(number, null));

    [Theory]
    [InlineData(null)]
    [InlineData("  ")]
    public void Split_NullOrWhitespace_ReturnsNull(string? printed) =>
        IpNumberNormalizer.Split(printed).Should().BeNull();

    /// <summary>
    /// Every printed/normalised pair in the shared worked-example fixtures (task 002) must come out of the one function
    /// unchanged, so a fixture and the write path cannot disagree on a key. One justification line is in the task notes.
    /// </summary>
    [Fact]
    public void Normalise_AgreesWithEveryFixturePair()
    {
        var dir = FindFixtureDirectory();
        var pairs = new List<(string File, string Printed, string Normalised)>();
        foreach (var file in Directory.GetFiles(dir, "*.json"))
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(file));
            Collect(doc.RootElement, Path.GetFileName(file), pairs);
        }

        pairs.Should().NotBeEmpty();
        foreach (var (file, printed, normalised) in pairs)
        {
            IpNumberNormalizer.Normalise(printed).Should().Be(normalised, "{0}: printed '{1}'", file, printed);
        }
    }

    private static void Collect(JsonElement element, string file, List<(string, string, string)> pairs)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                if (element.TryGetProperty("printed", out var p) && element.TryGetProperty("normalised", out var n)
                    && p.ValueKind == JsonValueKind.String && n.ValueKind == JsonValueKind.String)
                {
                    pairs.Add((file, p.GetString()!, n.GetString()!));
                }

                foreach (var property in element.EnumerateObject())
                {
                    Collect(property.Value, file, pairs);
                }

                break;
            case JsonValueKind.Array:
                foreach (var item in element.EnumerateArray())
                {
                    Collect(item, file, pairs);
                }

                break;
        }
    }

    private static string FindFixtureDirectory()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "tests", "fixtures", "ip-module");
            if (Directory.Exists(candidate))
            {
                return candidate;
            }
        }

        throw new DirectoryNotFoundException("tests/fixtures/ip-module not found above " + AppContext.BaseDirectory);
    }
}
