using System.Text;
using System.Text.Json.Nodes;
using FluentAssertions;
using Sprk.Bff.Api.Services.Ai.ContractEngine;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Ai.ContractEngine;

/// <summary>
/// <see cref="ContractRedlineMarkup"/> (specialist-legal-agents-contracts-r2 task 021, FR-18): the deterministic read of the engine's <c>markup.json</c>. Format-only changes
/// are set apart and never become a change for the model; every substantive change keeps its clause, kind and text; a malformed or over-cap document is refused whole.
/// The golden documents are the reader's own output (<see cref="RedlineFixtures"/>); the bounds the fixtures are too small to reach use <see cref="RedlineFixtures.Synthesized"/>.
/// </summary>
public sealed class ContractRedlineMarkupTests
{
    [Theory]
    [MemberData(nameof(Fixtures))]
    public void EveryGoldenFixture_IsRead_WithEveryChangeSubstantive_AndNoneFormatOnly(string practice, string side, string fixture, int substantive)
    {
        practice.Should().NotBeNullOrEmpty();
        side.Should().NotBeNullOrEmpty();

        var read = RedlineFixtures.Read(fixture);

        read.Status.Should().Be(ContractRedlineMarkupStatus.Ok);
        read.Substantive.Should().HaveCount(substantive);
        read.Substantive.Select(c => c.ChangeId).Should().Equal(Enumerable.Range(1, substantive).Select(i => "c" + i));
        read.Substantive.Should().OnlyContain(c => AgreementRedlineKinds.All.Contains(c.Kind) && (c.OldText != null || c.NewText != null));
        read.Substantive.Should().OnlyContain(c => !string.IsNullOrEmpty(c.Clause), "every paragraph of these documents has a clause number");
        read.FormatOnly.Should().BeEmpty();
        read.FormatOnlyCount.Should().Be(0);
    }

    public static IEnumerable<object[]> Fixtures() => RedlineFixtures.Required.Select(r => new object[] { r.Practice, r.Side, r.Fixture, r.Substantive });

    // ---------------------------------------------------------------------------------------------------------------------------
    // The reader's warnings are carried as closed codes (adversarial review F2)
    // ---------------------------------------------------------------------------------------------------------------------------

    [Theory]
    [MemberData(nameof(Fixtures))]
    public void ACleanGoldenFixture_ShowsNoWarnings(string practice, string side, string fixture, int substantive)
    {
        practice.Should().NotBeNullOrEmpty();
        side.Should().NotBeNullOrEmpty();
        substantive.Should().BeGreaterThan(0);

        RedlineFixtures.Read(fixture).Warnings.Should().BeEmpty("the reader raised none for this document");
    }

    [Fact]
    public void TheFormatOnlyFixture_ShowsNoWarnings_Either()
    {
        var read = RedlineFixtures.Read(RedlineFixtures.MsaWithFormatOnly);

        read.Status.Should().Be(ContractRedlineMarkupStatus.Ok);
        read.Warnings.Should().BeEmpty();
    }

    [Theory]
    [MemberData(nameof(WarningCodes))]
    public void ADocumentTheReaderRaisedAWarningFor_ShowsItsCode_AndStillReadsItsChanges(string code)
    {
        // The document is the REAL reader's output for a tiny synthetic input that makes it raise exactly this code.
        JsonNode.Parse(RedlineFixtures.WarningJson(code))!["warnings"]!.AsArray().Select(w => w!["code"]!.GetValue<string>()).Distinct().Should().Equal(code);

        var read = RedlineFixtures.ReadWarning(code);

        read.Status.Should().Be(ContractRedlineMarkupStatus.Ok);
        read.Warnings.Should().Equal(code);
        read.Substantive.Should().NotBeEmpty("a warning does not stop the changes being read");
    }

    public static IEnumerable<object[]> WarningCodes() => RedlineFixtures.ReaderWarningCodeRows();

    [Fact]
    public void TheClosedWarningSet_IsTheSchemasWarningEnum_PlusOther_AndEveryFixtureCodeIsInIt()
    {
        var schema = JsonNode.Parse(File.ReadAllText(System.IO.Path.Combine(
            Sprk.Bff.Api.Tests.Seam.Finance.AuthoredActionMirror.RepoRoot(), "src", "accelerators", "core", "schemas", "markup-changes.schema.json")))!;
        var enumerated = schema["properties"]!["warnings"]!["items"]!["properties"]!["code"]!["enum"]!.AsArray().Select(c => c!.GetValue<string>()).ToList();

        AgreementRedlineWarnings.All.Should().Equal(enumerated.Append(AgreementRedlineWarnings.Other), "the closed set is the schema's enum, in its order, then other");
        RedlineFixtures.ReaderWarningCodes.Should().BeEquivalentTo(enumerated, "each schema code has a fixture");
    }

    [Fact]
    public void SeveralWarnings_AreDistinct_AndInTheClosedOrder_WhateverOrderTheReaderWroteThem()
    {
        var warnings = new JsonArray(
            Warning("hidden-text", 3), Warning("unpaired-move", 1), Warning("hidden-text", 4), Warning("revisions-outside-body", null), Warning("unmatched-markup", 2));

        var read = ContractRedlineMarkup.Read(RedlineFixtures.WithWarnings(RedlineFixtures.Msa, warnings));

        read.Status.Should().Be(ContractRedlineMarkupStatus.Ok);
        read.Warnings.Should().Equal("revisions-outside-body", "unpaired-move", "hidden-text", "unmatched-markup");
    }

    [Fact]
    public void ACodeOutsideTheSet_AWarningWithNoCode_AndAnEntryThatIsNotAnObject_AreEachOther_NeverTheirText()
    {
        const string Secret = "SECRET-CLAUSE-TEXT-IN-A-WARNING-MESSAGE";
        var warnings = new JsonArray(
            new JsonObject { ["code"] = "a-code-from-a-newer-reader", ["message"] = Secret },
            new JsonObject { ["message"] = Secret },
            new JsonObject { ["code"] = 7, ["message"] = Secret },
            JsonValue.Create(Secret),
            null);

        var read = ContractRedlineMarkup.Read(RedlineFixtures.WithWarnings(RedlineFixtures.Msa, warnings));

        read.Status.Should().Be(ContractRedlineMarkupStatus.Ok);
        read.Warnings.Should().Equal(AgreementRedlineWarnings.Other);
        string.Join('|', read.Warnings).Should().NotContain(Secret).And.NotContain("newer-reader");
    }

    [Fact]
    public void AWarningCodeIsCaseSensitive_AnUnlistedSpellingIsOther()
    {
        var read = ContractRedlineMarkup.Read(RedlineFixtures.WithWarnings(RedlineFixtures.Msa, new JsonArray(Warning("Hidden-Text", 1), Warning(" hidden-text", 1))));

        read.Warnings.Should().Equal(AgreementRedlineWarnings.Other);
    }

    [Fact]
    public void ADocumentWithNoWarningsMember_HasNone_AndAnEmptyListHasNone()
    {
        ContractRedlineMarkup.Read(RedlineFixtures.WithWarnings(RedlineFixtures.Msa, null)).Warnings.Should().BeEmpty();
        ContractRedlineMarkup.Read(RedlineFixtures.WithWarnings(RedlineFixtures.Msa, new JsonArray())).Warnings.Should().BeEmpty();
    }

    [Theory]
    [InlineData("object")]
    [InlineData("string")]
    [InlineData("null")]
    public void AWarningsMemberThatIsNotAnArray_RefusesTheDocument(string shape)
    {
        JsonNode? value = shape switch { "object" => new JsonObject(), "string" => JsonValue.Create("hidden-text"), _ => null };
        var doc = JsonNode.Parse(RedlineFixtures.Json(RedlineFixtures.Msa))!.AsObject();
        doc["warnings"] = value;

        ContractRedlineMarkup.Read(BinaryData.FromString(doc.ToJsonString())).Status.Should().Be(ContractRedlineMarkupStatus.Invalid);
    }

    [Fact]
    public void TheWarnings_AreOnlyCarriedOnAnOkRead()
    {
        var over = ContractRedlineMarkup.Read(RedlineFixtures.Synthesized(AgreementRedlineLimits.MaxSubstantiveChanges + 1, 0));

        over.Status.Should().Be(ContractRedlineMarkupStatus.TooManyChanges);
        over.Warnings.Should().BeEmpty();
    }

    private static JsonObject Warning(string code, int? paragraph)
    {
        var warning = new JsonObject { ["code"] = code, ["message"] = "a message that is never read" };
        if (paragraph is { } p)
        {
            warning["paragraph"] = p;
        }

        return warning;
    }

    [Fact]
    public void TheMsaFixture_GivesTheClauseKindAndTextOfEachChange_AsTheReaderWroteThem()
    {
        var changes = RedlineFixtures.Read(RedlineFixtures.Msa).Substantive;

        changes.Select(c => (c.ChangeId, c.Kind, c.Clause)).Should().Equal(("c1", "move", "3"), ("c2", "replace", "8"), ("c3", "delete", "10"), ("c4", "insert", "12"));
        changes[0].ToClause.Should().Be("2", "a move names where the text went");
        changes[1].ToClause.Should().BeNull("only a move has a destination");
        changes[1].OldText.Should().Contain("three (3) months");
        changes[1].NewText.Should().Contain("six (6) months");
        changes[2].NewText.Should().BeNullOrEmpty();
        changes[3].OldText.Should().BeNullOrEmpty();
        changes[1].Context.Should().NotBeNullOrWhiteSpace();
        changes[1].Context!.Length.Should().BeLessThanOrEqualTo(AgreementRedlineLimits.MaxContextChars);
    }

    [Fact]
    public void ADocumentWithAFormatOnlyChange_SetsItApart_NeverInTheSubstantiveList()
    {
        var read = RedlineFixtures.Read(RedlineFixtures.MsaWithFormatOnly);

        read.Status.Should().Be(ContractRedlineMarkupStatus.Ok);
        read.Substantive.Select(c => c.ChangeId).Should().Equal("c1", "c3", "c4", "c5");
        read.Substantive.Select(c => c.Kind).Should().NotContain("format");
        read.FormatOnlyCount.Should().Be(1);
        read.FormatOnly.Should().Equal(new ContractRedlineFormatOnly("c2", "7"));
    }

    [Fact]
    public void FormatOnlyChanges_AreCountedWhole_AndListedUpToTheBound()
    {
        var read = ContractRedlineMarkup.Read(RedlineFixtures.Synthesized(substantive: 3, formatOnly: 200));

        read.Status.Should().Be(ContractRedlineMarkupStatus.Ok);
        read.Substantive.Should().HaveCount(3);
        read.FormatOnlyCount.Should().Be(200);
        read.FormatOnly.Should().HaveCount(AgreementRedlineLimits.MaxFormatOnlyListed);
        read.FormatOnly.Select(f => f.ChangeId).Should().Equal(Enumerable.Range(4, AgreementRedlineLimits.MaxFormatOnlyListed).Select(i => "c" + i));
    }

    [Fact]
    public void ADocumentOfOnlyFormatChanges_IsOk_WithNoSubstantiveChange()
    {
        var read = ContractRedlineMarkup.Read(RedlineFixtures.Synthesized(substantive: 0, formatOnly: 2));

        read.Status.Should().Be(ContractRedlineMarkupStatus.Ok);
        read.Substantive.Should().BeEmpty();
        read.FormatOnlyCount.Should().Be(2);
    }

    [Fact]
    public void TheChangeCap_AcceptsExactlyTheLimit_AndRefusesOneMore_MustNotFireMustFire()
    {
        var atLimit = ContractRedlineMarkup.Read(RedlineFixtures.Synthesized(AgreementRedlineLimits.MaxSubstantiveChanges, 0));
        var overLimit = ContractRedlineMarkup.Read(RedlineFixtures.Synthesized(AgreementRedlineLimits.MaxSubstantiveChanges + 1, 0));
        var wayOver = ContractRedlineMarkup.Read(RedlineFixtures.Synthesized(AgreementRedlineLimits.MaxSubstantiveChanges + 500, 5));

        atLimit.Status.Should().Be(ContractRedlineMarkupStatus.Ok);
        atLimit.Substantive.Should().HaveCount(AgreementRedlineLimits.MaxSubstantiveChanges);
        overLimit.Status.Should().Be(ContractRedlineMarkupStatus.TooManyChanges);
        overLimit.Substantive.Should().BeEmpty("a document over the cap is refused whole, never summarised in part");
        wayOver.Status.Should().Be(ContractRedlineMarkupStatus.TooManyChanges);
    }

    [Fact]
    public void TheCap_CountsOnlySubstantiveChanges_FormatOnesNeverCountTowardIt()
    {
        var read = ContractRedlineMarkup.Read(RedlineFixtures.Synthesized(AgreementRedlineLimits.MaxSubstantiveChanges, 300));

        read.Status.Should().Be(ContractRedlineMarkupStatus.Ok);
    }

    [Fact]
    public void ALongText_IsCutAtTheBound_WithAnEllipsis_AndNeverInsideASurrogatePair()
    {
        var doc = JsonNode.Parse(RedlineFixtures.Json(RedlineFixtures.Msa))!;
        var change = doc["changes"]![1]!;
        change["new_text"] = new string('x', AgreementRedlineLimits.MaxChangeTextChars - 2) + "\U0001F600\U0001F600tail";
        change["old_text"] = new string('y', 5_000);

        var read = ContractRedlineMarkup.Read(BinaryData.FromString(doc.ToJsonString()));

        var cut = read.Substantive[1];
        cut.OldText!.Length.Should().Be(AgreementRedlineLimits.MaxChangeTextChars);
        cut.OldText.Should().EndWith("\u2026");
        cut.NewText!.Length.Should().BeLessThanOrEqualTo(AgreementRedlineLimits.MaxChangeTextChars);
        cut.NewText.Should().EndWith("\u2026");
        char.IsHighSurrogate(cut.NewText[^2]).Should().BeFalse("a cut never leaves half of a pair");
        read.Substantive[0].OldText!.Length.Should().BeLessThan(AgreementRedlineLimits.MaxChangeTextChars, "a short text is not touched");
    }

    [Fact]
    public void AClauseThatIsNotOneCleanShortLine_IsKeptAsNoClause_AndTheContextHasNoControlCharacter()
    {
        var doc = JsonNode.Parse(RedlineFixtures.Json(RedlineFixtures.Msa))!;
        doc["changes"]![0]!["anchor"]!["clause"] = new string('9', AgreementRedlineLimits.MaxClauseChars + 1);
        doc["changes"]![1]!["anchor"]!["clause"] = "8\n(a)";
        doc["changes"]![2]!["anchor"]!["clause"] = "  10  ";
        var paragraph = doc["changes"]![3]!["anchor"]!["paragraph"]!.GetValue<int>();
        foreach (var p in doc["paragraphs"]!.AsArray().Where(p => p!["index"]!.GetValue<int>() == paragraph))
        {
            p!["original"] = "Line one\nLine two\t" + new string('z', 500);
        }

        var read = ContractRedlineMarkup.Read(BinaryData.FromString(doc.ToJsonString()));

        read.Status.Should().Be(ContractRedlineMarkupStatus.Ok);
        read.Substantive.Select(c => c.Clause).Should().Equal(null, null, "10", "12");
        read.Substantive[3].Context.Should().NotContain("\n").And.NotContain("\t");
        read.Substantive[3].Context!.Length.Should().BeLessThanOrEqualTo(AgreementRedlineLimits.MaxContextChars);
    }

    [Theory]
    [InlineData("empty")]
    [InlineData("not-json")]
    [InlineData("array-root")]
    [InlineData("wrong-schema")]
    [InlineData("no-schema")]
    [InlineData("no-changes")]
    [InlineData("changes-not-array")]
    [InlineData("change-not-object")]
    [InlineData("duplicate-id")]
    [InlineData("bad-id")]
    [InlineData("no-id")]
    [InlineData("unknown-kind")]
    [InlineData("format-only-on-a-text-change")]
    [InlineData("format-kind-not-format-only")]
    [InlineData("format-only-not-bool")]
    [InlineData("both-texts-null")]
    [InlineData("text-not-string")]
    [InlineData("anchor-missing")]
    [InlineData("clause-not-string")]
    [InlineData("too-many-in-document")]
    [InlineData("too-deep")]
    [InlineData("oversize")]
    public void ADocumentThatIsNotWhatTheEngineStages_IsInvalid_NothingHalfRead(string fault)
    {
        var data = Faulty(fault);

        var read = ContractRedlineMarkup.Read(data);

        read.Status.Should().Be(ContractRedlineMarkupStatus.Invalid);
        read.Substantive.Should().BeEmpty();
    }

    [Fact]
    public void AnUnknownCleanDocument_IsRead_MustNotFire_ForTheFaultTheoryAbove()
    {
        ContractRedlineMarkup.Read(RedlineFixtures.Data(RedlineFixtures.Msa)).Status.Should().Be(ContractRedlineMarkupStatus.Ok);
    }

    private static BinaryData Faulty(string fault)
    {
        var doc = JsonNode.Parse(RedlineFixtures.Json(RedlineFixtures.Msa))!.AsObject();
        var changes = doc["changes"]!.AsArray();
        switch (fault)
        {
            case "empty":
                return BinaryData.FromBytes([]);
            case "not-json":
                return BinaryData.FromString("{ not json");
            case "array-root":
                return BinaryData.FromString("[]");
            case "wrong-schema":
                doc["schema_version"] = "1.0.0";
                break;
            case "no-schema":
                doc.Remove("schema_version");
                break;
            case "no-changes":
                doc.Remove("changes");
                break;
            case "changes-not-array":
                doc["changes"] = "x";
                break;
            case "change-not-object":
                changes[0] = 7;
                break;
            case "duplicate-id":
                changes[1]!["id"] = "c1";
                break;
            case "bad-id":
                changes[0]!["id"] = "change-1";
                break;
            case "no-id":
                changes[0]!.AsObject().Remove("id");
                break;
            case "unknown-kind":
                changes[0]!["kind"] = "rename";
                break;
            case "format-only-on-a-text-change":
                changes[0]!["format_only"] = true;
                break;
            case "format-kind-not-format-only":
                changes[0]!["kind"] = "format";
                break;
            case "format-only-not-bool":
                changes[0]!["format_only"] = "false";
                break;
            case "both-texts-null":
                changes[0]!["old_text"] = null;
                changes[0]!["new_text"] = null;
                break;
            case "text-not-string":
                changes[1]!["new_text"] = 5;
                break;
            case "anchor-missing":
                changes[0]!.AsObject().Remove("anchor");
                break;
            case "clause-not-string":
                changes[0]!["anchor"]!["clause"] = 3;
                break;
            case "too-many-in-document":
                for (var i = 0; i < ContractRedlineMarkup.MaxChangesInDocument; i++)
                {
                    changes.Add(changes[0]!.DeepClone());
                }

                break;
            case "too-deep":
                return BinaryData.FromString(new string('[', 200) + new string(']', 200));
            case "oversize":
                return BinaryData.FromBytes(Encoding.UTF8.GetBytes("{\"schema_version\":\"0.1.0\",\"pad\":\"" + new string('x', ContractRedlineMarkup.MaxMarkupBytes) + "\"}"));
        }

        return BinaryData.FromString(doc.ToJsonString());
    }
}
