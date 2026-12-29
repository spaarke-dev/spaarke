using System.Collections.Concurrent;
using System.Collections.Frozen;
using System.Xml.Linq;
using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse.Invariants;
using Sprk.Bff.Api.Services.RecordCreation;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Dataverse.Invariants;

/// <summary>
/// Contract row 10 on the bulk path (<see cref="RecordNumberCheck"/>, data-onboarding task 015 slice 4c): the shared data pinned
/// against the SpaarkeMaster solution XML (what deploys), the check's must-fire and must-not-fire cases, its fact, and its place
/// in <see cref="RecordInvariants.Entries"/>.
/// </summary>
/// <remarks>
/// <para><b>Prefix source.</b> All three prefixes are pinned against <c>src/dataverse/solutions/SpaarkeMaster/Entities/*/Entity.xml</c>
/// <c>AutoNumberFormat</c> on the table's number attribute (matter <c>MAT-{SEQNUM:6}</c>, project <c>PRJ-{SEQNUM:6}</c>, event
/// <c>EVT-{SEQNUM:6}</c>); <c>scripts/Set-RecordNumberingSchema.ps1</c> applies the same formats live for matter and project.</para>
/// <para>Pure functions, an in-memory registry and a file read of the solution XML: <c>tests/unit/domain/**</c> (ADR-038 §2 path 6).</para>
/// </remarks>
public class RecordNumberCheckTests
{
    private static readonly string[] NumberTables = ["sprk_event", "sprk_matter", "sprk_project"];

    private static readonly InvariantWriteContext Context = RecordNumberFixture.Context;

    // ── Shared data, pinned ───────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void ThePrefixes_AreExactlyTheR1TablesWithANumberColumn()
    {
        RecordColumnSets.R1RecordNumberPrefixes.Keys.Should().BeEquivalentTo(
            RecordColumnSets.R1TableColumnPolicies.Where(p => p.Value.AutonumberColumn is not null).Select(p => p.Key));
        RecordColumnSets.R1RecordNumberPrefixes.Keys.Order(StringComparer.Ordinal).Should().Equal(NumberTables);
        RecordColumnSets.R1RecordNumberPrefixes.ContainsKey("SPRK_Matter").Should().BeTrue("tables match in any case");
        RecordColumnSets.PlatformNumberDigits.Should().Be(6);
    }

    [Theory]
    [InlineData("sprk_matter", "sprk_Matter")]
    [InlineData("sprk_project", "sprk_Project")]
    [InlineData("sprk_event", "sprk_Event")]
    public void EachPrefix_IsTheSolutionsAutoNumberFormat_OnTheTablesNumberColumn(string table, string folder)
    {
        var column = RecordColumnSets.R1TableColumnPolicies[table].AutonumberColumn!;
        var attribute = SolutionAttributes(folder)
            .Single(a => string.Equals((string?)a.Element("LogicalName"), column, StringComparison.Ordinal));

        ((string?)attribute.Element("AutoNumberFormat")).Should().Be(
            RecordColumnSets.R1RecordNumberPrefixes[table] + "{SEQNUM:" + RecordColumnSets.PlatformNumberDigits + "}",
            "the SpaarkeMaster solution deploys {0}'s numbering", table);
        RecordTableRules.Get(table).AutonumberColumn.Should().Be(column);
    }

    [Fact]
    public void TheTablesWithoutAKeyOnTheNumber_AreExactlyThoseWhoseSolutionHasNone()
    {
        var withoutKey = new[] { ("sprk_matter", "sprk_Matter"), ("sprk_project", "sprk_Project"), ("sprk_event", "sprk_Event") }
            .Where(t => !SolutionKeys(t.Item2).Any(attributes =>
                attributes.SequenceEqual([RecordColumnSets.R1TableColumnPolicies[t.Item1].AutonumberColumn!])))
            .Select(t => t.Item1);

        RecordColumnSets.R1RecordNumberTablesWithoutKey.Should().BeEquivalentTo(withoutKey);
        RecordColumnSets.R1RecordNumberTablesWithoutKey.Should().BeEquivalentTo(["sprk_event"]);
    }

    [Fact]
    public void TheCodes_AreTheContractsStableCodes()
    {
        RecordNumberCheck.NumberRequiredCode.Should().Be("invariant.I-11.number_required");
        RecordNumberCheck.PlatformNumberShapeCode.Should().Be("invariant.I-11.platform_number_shape");
        RecordNumberCheck.RenumberRefusedCode.Should().Be("invariant.I-11.renumber_refused");
        RecordNumberCheck.NumberTakenCode.Should().Be("invariant.I-11.number_taken");
        RecordNumberCheck.NumberDuplicateInBatchCode.Should().Be("invariant.I-11.number_duplicate_in_batch");
        RecordNumberCheck.UndecidedCode.Should().Be("invariant.I-11.undecided").And.EndWith(".undecided");
        RecordNumberCheck.InvariantName.Should().Be("RecordNumberLegacyKept");
    }

    // ── Create: required ──────────────────────────────────────────────────────────────────────────────────────────────

    public static TheoryData<string, string?> BlankNumbers()
    {
        var data = new TheoryData<string, string?>();
        foreach (var table in NumberTables)
        {
            data.Add(table, null);
            data.Add(table, "");
            data.Add(table, "   ");
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(BlankNumbers))]
    public void ACreate_WithABlankNumber_IsRefusedRequired(string table, string? number)
    {
        var result = Check(table).Check(Create(table, number), Context, RecordNumberFixture.NothingTaken(table, number));

        result.Code.Should().Be(RecordNumberCheck.NumberRequiredCode);
        result.Column.Should().Be(NumberColumn(table));
    }

    [Theory]
    [InlineData("sprk_matter")]
    [InlineData("sprk_project")]
    [InlineData("sprk_event")]
    public void ACreate_WithNoNumberKey_IsRefusedRequired(string table)
    {
        var row = new InvariantRow(new Entity(table) { ["sprk_name"] = "n" }, InvariantOperation.Create);

        Check(table).Check(row, Context, ReferenceSnapshot.Empty).Code.Should().Be(RecordNumberCheck.NumberRequiredCode);
    }

    // ── Create: the platform shape ────────────────────────────────────────────────────────────────────────────────────

    public static TheoryData<string, string> PlatformShaped()
    {
        var data = new TheoryData<string, string>();
        foreach (var (table, prefix) in RecordColumnSets.R1RecordNumberPrefixes)
        {
            data.Add(table, prefix + "000123");
            data.Add(table, prefix.ToLowerInvariant() + "000123");
            data.Add(table, "  " + prefix + "000123  ");
            data.Add(table, prefix[..1] + prefix[1..].ToLowerInvariant() + "999999");
            data.Add(table, prefix + "000000");
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(PlatformShaped))]
    public void ACreate_InThePlatformShape_IsRefused_AnyCase_AnyPadding(string table, string number)
    {
        var result = Check(table).Check(Create(table, number), Context, RecordNumberFixture.NothingTaken(table, number));

        result.Code.Should().Be(RecordNumberCheck.PlatformNumberShapeCode);
        result.Column.Should().Be(NumberColumn(table));
        result.Reason.Should().NotContain(number.Trim(), "a reason names the column, never the number");
    }

    [Fact]
    public void TheLowerCaseMatterPrefix_IsThePlatformShape() =>
        Check("sprk_matter").Check(Create("sprk_matter", "mat-000123"), Context, ReferenceSnapshot.Empty)
            .Code.Should().Be(RecordNumberCheck.PlatformNumberShapeCode);

    public static TheoryData<string, string> LegacyNumbers() => new()
    {
        { "sprk_matter", "2019-0042" },
        { "sprk_matter", "LEGACY-0042" },
        { "sprk_matter", "X-MAT-000123" },
        { "sprk_matter", "MAT-12345A" },
        { "sprk_matter", "MAT-12345" },
        { "sprk_matter", "MAT-1234567" },
        { "sprk_matter", "MAT000123" },
        { "sprk_matter", "MAT -000123" },
        { "sprk_matter", "MAT-000 123" },
        { "sprk_matter", "PRJ-000123" },
        { "sprk_matter", "MAT-\u0661\u0662\u0663\u0664\u0665\u0666" },
        { "sprk_matter", "M\u00FCller-42" },
        { "sprk_matter", "Mu\u0308ller-42" },
        { "sprk_matter", "MAT-000\u200B12" },
        { "sprk_matter", "MAT-\u00B9\u00B2\u00B3\u2074\u2075" },
        { "sprk_project", "P-2020-17" },
        { "sprk_project", "PRJ-12345A" },
        { "sprk_project", "PRJ-\u0661\u0662\u0663\u0664\u0665\u0666" },
        { "sprk_project", "MAT-000123" },
        { "sprk_event", "EV-77" },
        { "sprk_event", "X-EVT-000123" },
        { "sprk_event", "EVT-\u0966\u0967\u0968\u0969\u096A\u096B" },
    };

    [Theory]
    [MemberData(nameof(LegacyNumbers))]
    public void ACreate_WithALegacyNumber_IsAccepted_NonAsciiDigitsIncluded(string table, string number)
    {
        var judge = () => Check(table).Check(Create(table, number), Context, RecordNumberFixture.NothingTaken(table, number));

        judge.Should().NotThrow();
        judge().IsAccepted.Should().BeTrue("'{0}' is not the platform shape of {1}", number, table);
    }

    // ── uac-r2 F1 on #4415: lookalikes, judged as the org collation (case-, accent- and width-insensitive) compares them ──────

    public static TheoryData<string, string> Lookalikes() => new()
    {
        { "sprk_matter", "MAT-\uFF10\uFF10\uFF10\uFF11\uFF12\uFF13" },     // fullwidth digits
        { "sprk_matter", "\uFF2DAT-000123" },                              // fullwidth M
        { "sprk_matter", "MAT\uFF0D000123" },                              // fullwidth hyphen-minus
        { "sprk_matter", "M\u00C1T-000123" },                              // precomposed A acute
        { "sprk_matter", "MA\u0301T-000123" },                             // combining acute
        { "sprk_matter", "MAT-000\u200B123" },                             // zero-width space
        { "sprk_matter", "\uFEFFMAT-000123" },                             // BOM
        { "sprk_matter", "MAT-000123 \u200B" },                            // trailing space left by a removed format character
        { "sprk_matter", "m\u00E0t-\uFF10\uFF10\uFF10\uFF11\uFF12\uFF13" }, // lower case, accent and width together
        { "sprk_project", "\uFF30RJ-000123" },                             // fullwidth P
        { "sprk_project", "PR\u0134-000123" },                             // J circumflex
        { "sprk_project", "PRJ-000\uFEFF123" },                            // BOM inside
        { "sprk_event", "\u00C9VT-000123" },                               // E acute
        { "sprk_event", "EVT-\uFF10\uFF10\uFF10\uFF11\uFF12\uFF13" },      // fullwidth digits
        { "sprk_event", "EVT\uFF0D000\u200B123" },                         // fullwidth hyphen and a zero-width space
    };

    [Theory]
    [MemberData(nameof(Lookalikes))]
    public void ACreate_ThatTheCollationFoldsToThePlatformShape_IsRefused(string table, string number)
    {
        var create = Check(table).Check(Create(table, number), Context, RecordNumberFixture.NothingTaken(table, number));
        var update = Check(table).Check(Update(table, number, storedNumber: null), Context, RecordNumberFixture.NothingTaken(table, number));

        create.Code.Should().Be(RecordNumberCheck.PlatformNumberShapeCode, "'{0}' folds to {1}'s platform shape", number, table);
        update.Code.Should().Be(RecordNumberCheck.PlatformNumberShapeCode, "the same on an Update of a row with no number");
    }

    [Fact]
    public void TheFold_IsJudgeOnly_TheRowKeepsTheRawValue()
    {
        var row = Create("sprk_matter", "M\u00FCller-42");

        Check("sprk_matter").Check(row, Context, ReferenceSnapshot.Empty).IsAccepted.Should().BeTrue();
        row.Row[RecordColumnSets.MatterNumberColumn].Should().Be("M\u00FCller-42", "a check never changes the row");
    }

    [Theory]
    [InlineData("MAT-\uFF10\uFF10\uFF10\uFF11\uFF12\uFF13", "MAT-000123")] // step 1, NFKC
    [InlineData("MAT\uFF0D000123", "MAT-000123")]                         // step 1
    [InlineData("MAT-000\u200B123", "MAT-000123")]                        // step 2, Cf
    [InlineData("\uFEFFMAT-000123", "MAT-000123")]                        // step 2
    [InlineData("M\u00C1T-000123", "MAT-000123")]                         // step 3, NFD then Mn
    [InlineData("MA\u0301T-000123", "MAT-000123")]                        // step 3
    [InlineData("MAT-000123 \u200B", "MAT-000123")]                       // step 4, trim
    [InlineData("\uD55C-1", "\uD55C-1")]                                  // step 3's NFC: the fold returns composed text
    [InlineData("MAT-\u0661\u0662\u0663", "MAT-\u0661\u0662\u0663")]      // a non-ASCII decimal digit is not folded
    [InlineData("mat-000123", "mat-000123")]                              // case is left to the comparison
    public void FoldForCollation_FoldsWidthFormatCharactersAndAccents_AndNothingElse(string value, string folded) =>
        RecordNumberCheck.FoldForCollation(value).Should().Be(folded);

    [Fact]
    public void ANumberWithAnUnpairedSurrogate_IsUndecided_AndTheFoldIsTotal()
    {
        const string broken = "MAT-00012\uD800";

        FluentActions.Invoking(() => RecordNumberCheck.FoldForCollation(broken)).Should().NotThrow();
        Check("sprk_matter").Check(Create("sprk_matter", broken), Context, ReferenceSnapshot.Empty)
            .Code.Should().Be(RecordNumberCheck.UndecidedCode);
        RecordNumberKey.Comparer.Equals(new RecordNumberKey("sprk_event", broken), new RecordNumberKey("sprk_event", broken))
            .Should().BeTrue();
    }

    [Theory]
    [InlineData("EVT-000123", "EVT-000123")]
    [InlineData("EVT-000123", "EVT-\uFF10\uFF10\uFF10\uFF11\uFF12\uFF13")]
    [InlineData("EVT-000123", "evt-000123")]
    [InlineData("EVT-000123", "\u00C9VT-000123")]
    [InlineData("EVT-000123", "EVT-000\u200B123")]
    [InlineData("M\u00FCller-42", "MULLER-42")]
    public void TheKeyComparer_JudgesEqualityAsTheCollation(string a, string b)
    {
        var x = RecordNumberCheck.NumberKey("sprk_event", a);
        var y = RecordNumberCheck.NumberKey("sprk_event", b);

        RecordNumberKey.Comparer.Equals(x, y).Should().BeTrue("'{0}' and '{1}' are one number to the org collation", a, b);
        RecordNumberKey.Comparer.GetHashCode(x).Should().Be(RecordNumberKey.Comparer.GetHashCode(y));
    }

    [Theory]
    [InlineData("EVT-000123", "EVT-000124")]
    [InlineData("EVT-000123", "EVT-\u0660\u0660\u0660\u0661\u0662\u0663")]
    [InlineData("EVT-000123", "EVT-000123-A")]
    public void TheKeyComparer_KeepsDifferentNumbersApart(string a, string b) =>
        RecordNumberKey.Comparer.Equals(RecordNumberCheck.NumberKey("sprk_event", a), RecordNumberCheck.NumberKey("sprk_event", b))
            .Should().BeFalse();

    [Fact]
    public void AnEventCreate_WhoseFoldedNumberAnotherRecordHolds_IsRefusedTaken()
    {
        var refs = RecordNumberFixture.Taken("sprk_event", "\u00C9V-77", RecordNumberHolders.One(Guid.NewGuid()));

        Check("sprk_event").Check(Create("sprk_event", "ev-77"), Context, refs).Code.Should().Be(RecordNumberCheck.NumberTakenCode);
    }

    [Theory]
    [InlineData("OLD-1", "\uFF2FLD-1")]
    [InlineData("M\u00FCller-42", "Muller-42")]
    public void AnUpdate_WhoseNumberDiffersOnlyAsTheCollationFoldsIt_IsStillARenumber(string stored, string sent) =>
        Check("sprk_matter").Check(Update("sprk_matter", sent, stored), Context, ReferenceSnapshot.Empty)
            .Code.Should().Be(RecordNumberCheck.RenumberRefusedCode, "any change to the stored string is a write");

    // ── Update ────────────────────────────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("sprk_matter")]
    [InlineData("sprk_project")]
    [InlineData("sprk_event")]
    public void AnUpdate_ThatDoesNotNameTheNumber_IsAccepted(string table)
    {
        var row = Update(table, payloadNumber: null, storedNumber: "OLD-1", nameNumber: false);

        Check(table).FactsNeeded(row, Context).Should().BeEmpty();
        Check(table).Check(row, Context, ReferenceSnapshot.Empty).IsAccepted.Should().BeTrue();
    }

    [Theory]
    [InlineData("sprk_matter", "OLD-1", "OLD-1")]
    [InlineData("sprk_matter", "OLD-1", "  OLD-1  ")]
    [InlineData("sprk_matter", "MAT-000123", "MAT-000123")]
    [InlineData("sprk_project", "P-9", "P-9")]
    [InlineData("sprk_event", "EVT-000042", "EVT-000042")]
    public void AnUpdate_ReSendingTheStoredNumber_IsAccepted_EvenInThePlatformShape(string table, string stored, string sent)
    {
        var row = Update(table, sent, stored);

        Check(table).FactsNeeded(row, Context).Should().BeEmpty("an unchanged number needs no fact");
        Check(table).Check(row, Context, ReferenceSnapshot.Empty).IsAccepted.Should().BeTrue();
    }

    [Theory]
    [InlineData("sprk_matter", "OLD-1", "OLD-2")]
    [InlineData("sprk_matter", "OLD-1", "old-1")]
    [InlineData("sprk_project", "P-9", "p-9")]
    [InlineData("sprk_event", "EV-1", "EV-2")]
    [InlineData("sprk_event", "EV-1", "")]
    [InlineData("sprk_event", "EV-1", null)]
    public void AnUpdate_ChangingTheNumber_IsARenumber_ACaseOnlyOrBlankChangeIncluded(string table, string stored, string? sent)
    {
        var result = Check(table).Check(Update(table, sent, stored), Context, ReferenceSnapshot.Empty);

        result.Code.Should().Be(RecordNumberCheck.RenumberRefusedCode);
        result.Column.Should().Be(NumberColumn(table));
        result.Reason.Should().NotContain(stored, "a reason names the column, never the number");
    }

    [Theory]
    [InlineData("sprk_matter")]
    [InlineData("sprk_project")]
    [InlineData("sprk_event")]
    public void AnUpdate_OfARowWithNoStoredNumber_JudgesTheShapeOnly_NotRequired(string table)
    {
        var prefix = RecordColumnSets.R1RecordNumberPrefixes[table];

        Check(table).Check(Update(table, "", storedNumber: null), Context, ReferenceSnapshot.Empty)
            .IsAccepted.Should().BeTrue("required does not apply on Update");
        Check(table).Check(Update(table, prefix + "000001", storedNumber: null), Context, ReferenceSnapshot.Empty)
            .Code.Should().Be(RecordNumberCheck.PlatformNumberShapeCode);
        Check(table).Check(Update(table, "NEW-1", storedNumber: "  "), Context, RecordNumberFixture.NothingTaken(table, "NEW-1"))
            .IsAccepted.Should().BeTrue("a blank stored number is no number");
    }

    // ── Taken (event only) ────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void AnEventCreate_AsksTheTakenFact_WithTheSharedKey()
    {
        var requests = Check("sprk_event").FactsNeeded(Create("sprk_event", "  EV-77  "), Context).ToList();

        requests.Should().ContainSingle();
        requests[0].Kind.Should().BeSameAs(RecordNumberCheck.RecordNumberTaken);
        requests[0].Key.Should().Be(RecordNumberCheck.NumberKey("sprk_event", "EV-77"));
        RecordNumberCheck.NumberKey(" SPRK_Event ", "  EV-77 ").Should().Be(new RecordNumberKey("sprk_event", "EV-77"));
        RecordNumberKey.Comparer.Equals(new RecordNumberKey("sprk_event", "ev-77"), new RecordNumberKey("sprk_event", "EV-77"))
            .Should().BeTrue("the fact sees the number case-insensitively");
        RecordNumberKey.Comparer.Equals(new RecordNumberKey("sprk_event", "EV-77"), new RecordNumberKey("sprk_matter", "EV-77"))
            .Should().BeFalse();
    }

    [Fact]
    public void AnEventCreate_InThePlatformShape_AsksNoFact() =>
        Check("sprk_event").FactsNeeded(Create("sprk_event", "EVT-000001"), Context).Should().BeEmpty();

    [Theory]
    [InlineData("sprk_matter")]
    [InlineData("sprk_project")]
    public void AMatterOrProject_SkipsTheTakenFact_TheirAlternateKeysEnforceIt(string table)
    {
        Check(table).FactsNeeded(Create(table, "LEGACY-1"), Context).Should().BeEmpty();
        Check(table).FactsNeeded(Update(table, "NEW-1", storedNumber: null), Context).Should().BeEmpty();
        Check(table).Check(Create(table, "LEGACY-1"), Context, ReferenceSnapshot.Empty)
            .IsAccepted.Should().BeTrue("nothing to load, so nothing is undecided");
    }

    [Fact]
    public void AnEventCreate_WhoseNumberAnotherRecordHolds_IsRefusedTaken()
    {
        var refs = RecordNumberFixture.Taken("sprk_event", "ev-77", RecordNumberHolders.One(Guid.NewGuid()));

        var result = Check("sprk_event").Check(Create("sprk_event", " EV-77 "), Context, refs);

        result.Code.Should().Be(RecordNumberCheck.NumberTakenCode);
        result.Column.Should().Be(RecordColumnSets.EventNumberColumn);
        result.Reason.Should().NotContain("EV-77");
    }

    [Fact]
    public void AnEventUpdate_GivingANumberToARowWithNone_IsTaken_OnlyWhenAnotherRecordHoldsIt()
    {
        var own = Guid.NewGuid();
        var row = Update("sprk_event", "EV-77", storedNumber: null, storedId: own);

        Check("sprk_event").FactsNeeded(row, Context).Should().ContainSingle();
        Check("sprk_event").Check(row, Context, RecordNumberFixture.Taken("sprk_event", "EV-77", RecordNumberHolders.One(Guid.NewGuid())))
            .Code.Should().Be(RecordNumberCheck.NumberTakenCode, "another record holds it");
        Check("sprk_event").Check(row, Context, RecordNumberFixture.Taken("sprk_event", "EV-77", RecordNumberHolders.Several))
            .Code.Should().Be(RecordNumberCheck.NumberTakenCode, "several records hold it, so at least one is another");
        Check("sprk_event").Check(row, Context, RecordNumberFixture.Taken("sprk_event", "EV-77", RecordNumberHolders.One(own)))
            .IsAccepted.Should().BeTrue("the one holder is this row");
        Check("sprk_event").Check(row, Context, RecordNumberFixture.NothingTaken("sprk_event", "EV-77"))
            .IsAccepted.Should().BeTrue("no record holds it");
    }

    [Fact]
    public void AnEventNumber_WhoseFactWasNotLoaded_IsRefusedUndecided_NeverAccepted()
    {
        var create = Check("sprk_event").Check(Create("sprk_event", "EV-77"), Context, ReferenceSnapshot.Empty);
        var update = Check("sprk_event").Check(Update("sprk_event", "EV-77", storedNumber: null), Context, ReferenceSnapshot.Empty);
        var otherKey = Check("sprk_event").Check(
            Create("sprk_event", "EV-77"), Context, RecordNumberFixture.NothingTaken("sprk_event", "EV-78"));

        foreach (var result in new[] { create, update, otherKey })
        {
            result.IsAccepted.Should().BeFalse();
            result.Code.Should().Be(RecordNumberCheck.UndecidedCode);
            result.Column.Should().Be(RecordColumnSets.EventNumberColumn);
            result.Reason.Should().NotContain("EV-77");
        }
    }

    // ── Undecided shapes ──────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void TwoKeysNamingTheNumber_OrANonTextValue_AreUndecided()
    {
        var twoKeys = new InvariantRow(
            new Entity("sprk_matter") { ["sprk_matternumber"] = "A-1", ["SPRK_MatterNumber "] = "A-2" }, InvariantOperation.Create);
        var notText = new InvariantRow(new Entity("sprk_matter") { ["sprk_matternumber"] = 42 }, InvariantOperation.Create);
        var storedNotText = new InvariantRow(
            new Entity("sprk_matter") { ["sprk_matternumber"] = "A-1" },
            InvariantOperation.Update(new Entity("sprk_matter", Guid.NewGuid()) { ["sprk_matternumber"] = 42 }));

        foreach (var row in new[] { twoKeys, notText, storedNotText })
            Check("sprk_matter").Check(row, Context, ReferenceSnapshot.Empty).Code.Should().Be(RecordNumberCheck.UndecidedCode);
    }

    [Fact]
    public void AnyCaseOrPaddingOfTheNumberKey_NamesTheNumber()
    {
        var row = new InvariantRow(new Entity("sprk_matter") { [" SPRK_MatterNumber "] = "MAT-000001" }, InvariantOperation.Create);

        Check("sprk_matter").Check(row, Context, ReferenceSnapshot.Empty).Code.Should().Be(RecordNumberCheck.PlatformNumberShapeCode);
    }

    [Fact]
    public void TheConstructor_RefusesATableWithNoNumber() =>
        FluentActions.Invoking(() => new RecordNumberCheck("contact", RecordColumnSets.R1TableColumnPolicies["contact"]))
            .Should().Throw<ArgumentException>();

    // ── Through the registry over RecordInvariants.Entries ─────────────────────────────────────────────────────────────

    [Fact]
    public void RowTen_IsRegisteredAfterRowNine_ForExactlyTheNumberTables()
    {
        RecordNumberCheck.Order.Should().BeGreaterThan(SearchIndexColumnsCheck.Order);
        RecordInvariants.Entries.Where(e => e.Invariant is RecordNumberCheck).Select(e => e.TableLogicalName)
            .Should().BeEquivalentTo(NumberTables);
        RecordInvariants.Entries.Where(e => e.Invariant is RecordNumberCheck).Should().AllSatisfy(e => e.Order.Should().Be(RecordNumberCheck.Order));
        RecordInvariants.Entries.GroupBy(e => (e.TableLogicalName, e.Kind, e.Order)).Should().OnlyContain(g => g.Count() == 1);
    }

    [Fact]
    public async Task TheRegistry_LoadsTheTakenFact_AndRefusesATakenEventNumber()
    {
        var loader = new RecordNumberFixture.TakenLoader(new Dictionary<RecordNumberKey, RecordNumberHolders>
        {
            [RecordNumberCheck.NumberKey("sprk_event", "ev-77")] = RecordNumberHolders.One(Guid.NewGuid()),
        });
        var registry = new RecordInvariantRegistry(RecordInvariants.Entries, [loader, .. OwnerFixture.Loaders()]);

        var decisions = await registry.EvaluateAsync(
            "sprk_event",
            [RecordNumberFixture.WithOwnerBind(Create("sprk_event", "EV-77")), RecordNumberFixture.WithOwnerBind(Create("sprk_event", "EV-78"))],
            Context);

        decisions[0].Code.Should().Be(RecordNumberCheck.NumberTakenCode);
        decisions[1].IsAccepted.Should().BeTrue();
        loader.Asked.Should().BeEquivalentTo([RecordNumberCheck.NumberKey("sprk_event", "EV-77"), RecordNumberCheck.NumberKey("sprk_event", "EV-78")],
            "one set read for the chunk, keyed by the shared key function");
    }

    [Fact]
    public async Task TheRegistry_WithNoTakenLoader_RefusesEveryEventCreateUndecided()
    {
        var registry = new RecordInvariantRegistry(RecordInvariants.Entries, []);

        var decision = (await registry.EvaluateAsync(
            "sprk_event", [RecordNumberFixture.WithOwnerBind(Create("sprk_event", "EV-77"))], Context)).Single();

        decision.Code.Should().Be(RecordNumberCheck.UndecidedCode);
    }

    [Theory]
    [InlineData("sprk_matter")]
    [InlineData("sprk_project")]
    [InlineData("sprk_event")]
    public async Task RowOne_AnswersBeforeRowTen(string table)
    {
        var row = RecordNumberFixture.WithOwnerBind(Create(table, number: null, extra: "createdon"));

        var decision = (await RecordNumberFixture.Registry.EvaluateAsync(table, [row], Context)).Single();

        Check(table).Check(row, Context, ReferenceSnapshot.Empty).Code.Should().Be(RecordNumberCheck.NumberRequiredCode, "row 10 alone refuses it");
        decision.Code.Should().Be(ServerOwnedColumnRule.BlockedColumnCode, "row 1 runs first");
        decision.Column.Should().Be("createdon");
    }

    [Theory]
    [InlineData("sprk_matter")]
    [InlineData("sprk_project")]
    [InlineData("sprk_event")]
    public async Task ThroughTheRegistry_EachRowTenCodeReachesTheDecision(string table)
    {
        var prefix = RecordColumnSets.R1RecordNumberPrefixes[table];
        var rows = new[]
        {
            RecordNumberFixture.WithOwnerBind(Create(table, number: null)),
            RecordNumberFixture.WithOwnerBind(Create(table, prefix.ToLowerInvariant() + "000123")),
            OwnerFixture.AsLoaded(Update(table, "NEW-1", "OLD-1")),
            OwnerFixture.AsLoaded(Update(table, "old-1", "OLD-1")),
            OwnerFixture.AsLoaded(Update(table, "OLD-1", "OLD-1")),
            RecordNumberFixture.WithOwnerBind(Create(table, "LEGACY-0042")),
        };

        var decisions = await RecordNumberFixture.Registry.EvaluateAsync(table, rows, Context);

        decisions.Select(d => d.Code).Should().Equal(
            RecordNumberCheck.NumberRequiredCode,
            RecordNumberCheck.PlatformNumberShapeCode,
            RecordNumberCheck.RenumberRefusedCode,
            RecordNumberCheck.RenumberRefusedCode,
            null,
            null);
    }

    // ── BFF parity (contract row 10: none; the stated difference) ──────────────────────────────────────────────────────

    [Theory]
    [InlineData("sprk_matter")]
    [InlineData("sprk_project")]
    [InlineData("sprk_event")]
    public async Task APlatformShapedNumber_IsRefusedOnBothPaths_WithTheirOwnCodes(string table)
    {
        var number = RecordColumnSets.R1RecordNumberPrefixes[table] + "000123";
        var column = NumberColumn(table);

        var bff = RecordCreationService.CallerBlockedColumnRefusal(RecordTableRules.Get(table), table, ["sprk_name", column]);
        var bulk = (await RecordNumberFixture.Registry.EvaluateAsync(
            table, [RecordNumberFixture.WithOwnerBind(Create(table, number))], Context)).Single();

        bff!.Code.Should().Be(ServerOwnedColumnRule.BlockedColumnCode, "the single path refuses the number column outright");
        bulk.Code.Should().Be(RecordNumberCheck.PlatformNumberShapeCode, "the bulk path keeps legacy numbers and refuses the platform shape");
        bulk.Column.Should().Be(column);
    }

    // ── Helpers ───────────────────────────────────────────────────────────────────────────────────────────────────────

    private static RecordNumberCheck Check(string table) => new(table, RecordColumnSets.R1TableColumnPolicies[table]);

    private static string NumberColumn(string table) => RecordColumnSets.R1TableColumnPolicies[table].AutonumberColumn!;

    private static InvariantRow Create(string table, string? number, string? extra = null)
    {
        var row = new Entity(table) { ["sprk_name"] = "n", [NumberColumn(table)] = number };
        if (extra is not null)
            row[extra] = "value";
        return new InvariantRow(row, InvariantOperation.Create)
        {
            SuppliedColumns = row.Attributes.Keys.ToFrozenSet(StringComparer.OrdinalIgnoreCase),
        };
    }

    private static InvariantRow Update(string table, string? payloadNumber, string? storedNumber, bool nameNumber = true, Guid? storedId = null)
    {
        var stored = new Entity(table, storedId ?? Guid.NewGuid()) { ["sprk_name"] = "stored" };
        if (storedNumber is not null)
            stored[NumberColumn(table)] = storedNumber;
        var payload = new Entity(table) { ["sprk_name"] = "n" };
        if (nameNumber)
            payload[NumberColumn(table)] = payloadNumber;
        return new InvariantRow(payload, InvariantOperation.Update(stored));
    }

    private static string SolutionEntityXml(string folder) =>
        Path.Combine(RecordNumberFixture.RepoRoot(), "src", "dataverse", "solutions", "SpaarkeMaster", "Entities", folder, "Entity.xml");

    private static IEnumerable<XElement> SolutionAttributes(string folder) =>
        XDocument.Load(SolutionEntityXml(folder)).Descendants("attribute");

    private static IEnumerable<string[]> SolutionKeys(string folder) =>
        XDocument.Load(SolutionEntityXml(folder)).Descendants("EntityKey")
            .Select(key => key.Descendants("AttributeName").Select(a => a.Value.Trim().ToLowerInvariant()).ToArray());
}

/// <summary>
/// Row 10's seams for the tests that run every entry of <see cref="RecordInvariants.Entries"/>: a Create of a number table needs a
/// number, and an event's number needs its <see cref="RecordNumberCheck.RecordNumberTaken"/> fact loaded.
/// </summary>
internal static class RecordNumberFixture
{
    /// <summary>A legacy number: not the platform shape of any R1 table.</summary>
    public const string LegacyNumber = "LEGACY-0042";

    public static readonly InvariantWriteContext Context = new(
        new InvariantPrincipal.Migration("migration", Guid.Parse("30000000-0000-0000-0000-000000000003"),
            Guid.Parse("10000000-0000-0000-0000-000000000001"), null),
        "corr-row-10")
    {
        LoadingIdentityId = OwnerFixture.LoadingIdentity,
    };

    /// <summary>A loader that finds no record holding any number.</summary>
    public static IReferenceFactLoader NoNumberTaken => new TakenLoader(new Dictionary<RecordNumberKey, RecordNumberHolders>());

    /// <summary>A loader that answers Standard for every record asked, for a test of another row that files under one.</summary>
    public static IReferenceFactLoader EveryParentStandard => new StandardLoader();

    /// <summary>The registry over every entry, with <see cref="NoNumberTaken"/> and the owner facts.</summary>
    public static RecordInvariantRegistry Registry { get; } = new(RecordInvariants.Entries, [NoNumberTaken, .. OwnerFixture.Loaders()]);

    /// <summary>The row with <see cref="LegacyNumber"/> on a number table's Create that has none, declared as the source's.</summary>
    public static InvariantRow WithLegacyNumber(InvariantRow row)
    {
        if (row.Operation.Kind != InvariantOperationKind.Create
            || !RecordColumnSets.R1TableColumnPolicies.TryGetValue(row.Row.LogicalName, out var policy)
            || policy.AutonumberColumn is not { } column
            || row.Row.Attributes.ContainsKey(column))
        {
            return row;
        }

        row.Row[column] = LegacyNumber;
        return row.SuppliedColumns is { } declared
            ? row with { SuppliedColumns = declared.Append(column).ToFrozenSet(StringComparer.OrdinalIgnoreCase) }
            : row;
    }

    /// <summary>The Create seam: the writer binds the answered team after declaring the source's columns, and says who the row's
    /// creator was mapped to.</summary>
    public static InvariantRow WithOwnerBind(InvariantRow row)
    {
        row.Row["ownerid"] = OwnerFixture.Team(OwnerFixture.OwnerTeam);
        return row with { MappedCreatorId = OwnerFixture.Creator };
    }

    /// <summary>A snapshot where <paramref name="number"/> of <paramref name="table"/> was loaded and no record holds it.</summary>
    public static IReferenceSnapshot NothingTaken(string table, string? number) =>
        number is null
            ? ReferenceSnapshot.Empty
            : new ReferenceSnapshot.Builder()
                .AddLoaded(RecordNumberCheck.RecordNumberTaken, [RecordNumberCheck.NumberKey(table, number)],
                    new Dictionary<RecordNumberKey, RecordNumberHolders>())
                .Build();

    /// <summary>A snapshot where <paramref name="number"/> of <paramref name="table"/> is held by <paramref name="holders"/>.</summary>
    public static IReferenceSnapshot Taken(string table, string number, RecordNumberHolders holders)
    {
        var key = RecordNumberCheck.NumberKey(table, number);
        return new ReferenceSnapshot.Builder()
            .AddLoaded(RecordNumberCheck.RecordNumberTaken, [key], new Dictionary<RecordNumberKey, RecordNumberHolders> { [key] = holders })
            .Build();
    }

    public static string RepoRoot()
    {
        var dir = AppContext.BaseDirectory;
        while (dir is not null)
        {
            // `.git` is a FILE in a git worktree.
            var git = Path.Combine(dir, ".git");
            if (Directory.Exists(git) || File.Exists(git))
                return dir;
            dir = Directory.GetParent(dir)?.FullName;
        }

        throw new InvalidOperationException("No repository root above " + AppContext.BaseDirectory);
    }

    private sealed class StandardLoader : ReferenceFactLoader<InheritedPermissionKey, InheritedPermission>
    {
        public override ReferenceFactKind<InheritedPermissionKey, InheritedPermission> Kind => InheritedPermission.Fact;

        protected override Task<IReadOnlyDictionary<InheritedPermissionKey, InheritedPermission>> LoadAsync(
            IReadOnlyCollection<InheritedPermissionKey> keys, InvariantWriteContext context, CancellationToken ct) =>
            Task.FromResult<IReadOnlyDictionary<InheritedPermissionKey, InheritedPermission>>(
                keys.ToDictionary(k => k, _ => InheritedPermission.FromTops([AccessPermissionLevels.Standard]) with { RowVersion = OwnerFixture.ParentVersion }));
    }

    /// <summary>A <see cref="RecordNumberCheck.RecordNumberTaken"/> loader over a fixed set of holders; it records the keys asked,
    /// from several classes at the same time (<see cref="Registry"/> is one object).</summary>
    public sealed class TakenLoader(IReadOnlyDictionary<RecordNumberKey, RecordNumberHolders> held)
        : ReferenceFactLoader<RecordNumberKey, RecordNumberHolders>
    {
        private readonly ConcurrentQueue<RecordNumberKey> _asked = [];

        public IReadOnlyList<RecordNumberKey> Asked => [.. _asked];

        public override ReferenceFactKind<RecordNumberKey, RecordNumberHolders> Kind => RecordNumberCheck.RecordNumberTaken;

        protected override Task<IReadOnlyDictionary<RecordNumberKey, RecordNumberHolders>> LoadAsync(
            IReadOnlyCollection<RecordNumberKey> keys, InvariantWriteContext context, CancellationToken ct)
        {
            foreach (var key in keys)
                _asked.Enqueue(key);
            IReadOnlyDictionary<RecordNumberKey, RecordNumberHolders> found = keys
                .Select(key => held.FirstOrDefault(h => RecordNumberKey.Comparer.Equals(h.Key, key)))
                .Where(h => h.Value is not null)
                .ToDictionary(h => h.Key, h => h.Value, RecordNumberKey.Comparer);
            return Task.FromResult(found);
        }
    }
}
