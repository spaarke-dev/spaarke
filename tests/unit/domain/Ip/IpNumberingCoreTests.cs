using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse.Invariants;
using Spaarke.Dataverse.Ip;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 029a (DEF-24, #4043; design-4043 §8 condition 2): the numbering cores in <c>Spaarke.Dataverse</c> as
/// onboarding's registry runs them: pure over a fixed snapshot, never accepting an undecidable row. The BFF's use of the same core
/// is covered by the unchanged allocator tests (<see cref="IpReferenceNumberAllocatorTests"/>) and the seam tests.
/// </summary>
public class IpNumberingCoreTests
{
    private const string Family = IpNumbering.FamilyTable;
    private const string Right = IpNumbering.RightTable;
    private const int Patent = 659490000;

    private static readonly Guid TheFamily = Guid.Parse("a0290000-0000-4000-8000-000000000001");
    private static readonly Guid UsOffice = Guid.Parse("a0290000-0000-4000-8000-000000000002");
    private static readonly Guid FilingType = Guid.Parse("a0290000-0000-4000-8000-000000000003");
    private static readonly Guid Acme = Guid.Parse("a0290000-0000-4000-8000-000000000004");
    private static readonly Guid Stored = Guid.Parse("a0290000-0000-4000-8000-000000000005");
    private static readonly Guid Other = Guid.Parse("a0290000-0000-4000-8000-000000000006");

    private static readonly InvariantWriteContext Migration = new(
        new InvariantPrincipal.Migration("ip-import", Guid.Parse("a0290000-0000-4000-8000-0000000000b1"),
            Guid.Parse("a0290000-0000-4000-8000-0000000000a1"), "v1"), "corr-029a");

    private static InvariantRow Create(string table, params (string Column, object? Value)[] values)
    {
        var entity = new Entity(table);
        foreach (var (column, value) in values)
            entity[column] = value;
        return new InvariantRow(entity, InvariantOperation.Create);
    }

    private static InvariantRow RightRow(string? number = null)
    {
        var row = Create(Right,
            (IpNumbering.FamilyColumn, new EntityReference(Family, TheFamily)),
            (IpNumbering.OfficeColumn, new EntityReference(IpNumbering.OfficeTable, UsOffice)),
            (IpNumbering.FilingTypeColumn, new EntityReference(IpNumbering.FilingTypeTable, FilingType)));
        if (number is not null)
            row.Row[IpNumbering.NumberColumn] = number;
        return row;
    }

    private static InvariantRow FamilyRow() => Create(Family, (IpNumbering.IpTypeColumn, new OptionSetValue(Patent)));

    /// <summary>A snapshot with every row-keyed fact of the right, and optionally the sequence fact.</summary>
    private static ReferenceSnapshot RightFacts(IpSequenceScope? scope = null, long highest = 0)
    {
        var builder = new ReferenceSnapshot.Builder()
            .AddLoaded(IpFacts.RecordText,
                [
                    new IpRecordColumn(Family, TheFamily, IpNumbering.NumberColumn),
                    new IpRecordColumn(IpNumbering.OfficeTable, UsOffice, IpNumbering.OfficeCodeColumn),
                    new IpRecordColumn(IpNumbering.FilingTypeTable, FilingType, IpNumbering.FilingTypeNumberSuffixColumn),
                    new IpRecordColumn(IpNumbering.FilingTypeTable, FilingType, IpNumbering.FilingTypeFirmSuffixColumn),
                ],
                new Dictionary<IpRecordColumn, IpRecordText>
                {
                    [new IpRecordColumn(Family, TheFamily, IpNumbering.NumberColumn)] = new("ACME-P2027-0012"),
                    [new IpRecordColumn(IpNumbering.OfficeTable, UsOffice, IpNumbering.OfficeCodeColumn)] = new("US"),
                    [new IpRecordColumn(IpNumbering.FilingTypeTable, FilingType, IpNumbering.FilingTypeNumberSuffixColumn)] = new("C"),
                    [new IpRecordColumn(IpNumbering.FilingTypeTable, FilingType, IpNumbering.FilingTypeFirmSuffixColumn)] = new(null),
                });
        if (scope is not null)
        {
            builder.AddLoaded(IpFacts.SequenceHighest, [scope],
                new Dictionary<IpSequenceScope, IpSequenceHighest> { [scope] = new(highest) });
        }

        return builder.Build();
    }

    // ── The derivation ──────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void Derive_NamedNumber_ProposesOnlyItsKeyCopy_AndNeedsNoFacts()
    {
        var row = RightRow("ACME/P2027 0012-US01C");

        IpReferenceNumberDerivation.Instance.FactsNeeded(row, Migration).Should().BeEmpty();
        var result = IpReferenceNumberDerivation.Instance.Derive(row, Migration, ReferenceSnapshot.Empty);

        result.IsRejected.Should().BeFalse();
        result.Proposed.Should().Equal(new Dictionary<string, object?> { [IpNumbering.NormColumn] = "ACME-P2027-0012-US01C" });
    }

    [Fact]
    public void Derive_NamedNumberWithItsOwnKeyCopy_ProposesNothing_AndAMismatchedCopyIsRefused()
    {
        var matching = RightRow("ACME-P2027-0012-US01C");
        matching.Row[IpNumbering.NormColumn] = "ACME-P2027-0012-US01C";
        IpReferenceNumberDerivation.Instance.Derive(matching, Migration, ReferenceSnapshot.Empty).Should().Be(DerivationResult.None);

        var mismatched = RightRow("ACME-P2027-0012-US01C");
        mismatched.Row[IpNumbering.NormColumn] = "SOMETHING-ELSE";
        var result = IpReferenceNumberDerivation.Instance.Derive(mismatched, Migration, ReferenceSnapshot.Empty);
        result.IsRejected.Should().BeTrue();
        result.Code.Should().Be(IpRefusalCodes.NumberInvalid);
    }

    [Fact]
    public void Derive_NamedNumberTooLong_IsRefusedInvalid()
    {
        var result = IpReferenceNumberDerivation.Instance.Derive(RightRow(new string('A', 101)), Migration, ReferenceSnapshot.Empty);

        result.IsRejected.Should().BeTrue();
        result.Code.Should().Be(IpRefusalCodes.NumberInvalid);
    }

    [Fact]
    public void Derive_ComputedNumber_WithTheSequenceFact_ProposesTheNextNumberAndItsCopy()
    {
        var plan = IpNumbering.Plan(IpNumberingRowValues.InputOf(RightRow()), RightFacts());
        var scope = plan.Should().BeOfType<IpNumberingStep.Computed>().Subject.Scope;

        var result = IpReferenceNumberDerivation.Instance.Derive(RightRow(), Migration, RightFacts(scope, highest: 1));

        result.IsRejected.Should().BeFalse();
        result.Proposed.Should().Equal(new Dictionary<string, object?>
        {
            [IpNumbering.NumberColumn] = "ACME-P2027-0012-US02C",
            [IpNumbering.NormColumn] = "ACME-P2027-0012-US02C",
        });
    }

    [Fact]
    public void Derive_ComputedNumber_WithoutTheSequenceFact_IsUndecided_NeverAccepted()
    {
        var result = IpReferenceNumberDerivation.Instance.Derive(RightRow(), Migration, RightFacts());

        result.IsRejected.Should().BeTrue();
        result.Code.Should().Be(IpRefusalCodes.NumberUndecided);
    }

    [Theory]
    [InlineData(Family)]
    [InlineData(Right)]
    public void Derive_WithAnEmptySnapshot_IsUndecided_NeverAccepted(string table)
    {
        var row = table == Family ? FamilyRow() : RightRow();

        var result = IpReferenceNumberDerivation.Instance.Derive(row, Migration, ReferenceSnapshot.Empty);

        result.IsRejected.Should().BeTrue();
        result.Code.Should().Be(IpRefusalCodes.NumberUndecided);
    }

    [Fact]
    public void Derive_UnusableSetting_AndAFamilyWithNoNumber_KeepTheirFaultCodes()
    {
        var unusable = new ReferenceSnapshot.Builder()
            .AddLoaded(IpFacts.NumberingSetting, [IpFacts.FamilyNumberingSettingKey],
                new Dictionary<string, IpNumberingSetting> { [IpFacts.FamilyNumberingSettingKey] = new(null, "the stored numbering setting is not valid JSON") })
            .Build();
        IpReferenceNumberDerivation.Instance.Derive(FamilyRow(), Migration, unusable).Code.Should().Be(IpRefusalCodes.NumberSettingUnusable);

        var familyKey = new IpRecordColumn(Family, TheFamily, IpNumbering.NumberColumn);
        var noFamilyNumber = new ReferenceSnapshot.Builder()
            .AddLoaded(IpFacts.RecordText, [familyKey], new Dictionary<IpRecordColumn, IpRecordText> { [familyKey] = new(null) })
            .Build();
        IpReferenceNumberDerivation.Instance.Derive(RightRow(), Migration, noFamilyNumber).Code.Should().Be(IpRefusalCodes.NumberUnavailable);
    }

    [Fact]
    public void Derive_LeavesTablesItDoesNotNumberAlone()
    {
        var row = Create("sprk_ipinventor", (IpNumbering.NumberColumn, "X"));

        IpReferenceNumberDerivation.Instance.FactsNeeded(row, Migration).Should().BeEmpty();
        IpReferenceNumberDerivation.Instance.Derive(row, Migration, ReferenceSnapshot.Empty).Should().Be(DerivationResult.None);
    }

    [Fact]
    public void FactsFor_CoversEveryRowKeyedFactThePlanAsksFor()
    {
        var client = new IpRecordColumn(IpNumbering.ClientTable, Acme, IpNumbering.ClientNumberColumn);
        var clientScoped = new IpNumberingSetting(
            IpNumberPattern.Parse("{client}-{type}{yyyy}-{seq:4}", IpNumberScope.Client, out var pattern, out _) ? pattern : null, null);
        var familyInput = new IpNumberingInput(Family, false, null, Patent, Acme, null, null, null);
        var familyAsked = AskedFacts(familyInput, new ReferenceSnapshot.Builder()
            .AddLoaded(IpFacts.NumberingSetting, [IpFacts.FamilyNumberingSettingKey],
                new Dictionary<string, IpNumberingSetting> { [IpFacts.FamilyNumberingSettingKey] = clientScoped })
            .AddLoaded(IpFacts.RecordText, [client], new Dictionary<IpRecordColumn, IpRecordText> { [client] = new("ACME") })
            .AddLoaded(IpFacts.Clock, [IpFacts.ClockKey],
                new Dictionary<string, IpClock> { [IpFacts.ClockKey] = new(new DateTimeOffset(2027, 3, 1, 9, 0, 0, TimeSpan.Zero)) })
            .Build());
        familyAsked.Should().HaveCount(3).And.BeSubsetOf(IpNumbering.FactsFor(familyInput));

        var rightInput = IpNumberingRowValues.InputOf(RightRow());
        var rightAsked = AskedFacts(rightInput, RightFacts());
        rightAsked.Should().HaveCount(4).And.BeSubsetOf(IpNumbering.FactsFor(rightInput));
    }

    /// <summary>Runs the plan as the BFF does, recording every fact it asks for, against a snapshot that holds them all.</summary>
    private static List<ReferenceFactRequest> AskedFacts(IpNumberingInput input, IReferenceSnapshot all)
    {
        var asked = new List<ReferenceFactRequest>();
        var visible = new Revealing(all);
        for (var round = 0; round < 10; round++)
        {
            if (IpNumbering.Plan(input, visible) is not IpNumberingStep.Pending pending)
            {
                return asked;
            }

            asked.AddRange(pending.Facts);
            visible.Reveal(pending.Facts);
        }

        throw new InvalidOperationException("The plan kept asking.");
    }

    /// <summary>A snapshot that shows a fact only once it was asked for.</summary>
    private sealed class Revealing(IReferenceSnapshot all) : IReferenceSnapshot
    {
        private readonly HashSet<ReferenceFactRequest> _revealed = [];

        public void Reveal(IEnumerable<ReferenceFactRequest> facts) => _revealed.UnionWith(facts);

        public FactLookup<TValue> Lookup<TKey, TValue>(ReferenceFactKind<TKey, TValue> kind, TKey key)
            where TKey : notnull =>
            _revealed.Contains(kind.For(key)) ? all.Lookup(kind, key) : FactLookup<TValue>.NotLoaded;
    }

    // ── The collision check ─────────────────────────────────────────────────────────────────────────────────────────

    private static ReferenceSnapshot Held(string norm, Guid? holder)
    {
        var key = new IpHeldNumberKey(Right, norm);
        var found = holder is { } id
            ? new Dictionary<IpHeldNumberKey, IpHeldNumber> { [key] = new(id) }
            : new Dictionary<IpHeldNumberKey, IpHeldNumber>();
        return new ReferenceSnapshot.Builder().AddLoaded(IpFacts.HeldNumber, [key], found).Build();
    }

    [Fact]
    public void Check_KeysItsFactOnTheSuppliedNumbersKeyCopy()
    {
        IpNumberCollisionCheck.Instance.FactsNeeded(RightRow("acme/p2027 0012"), Migration)
            .Should().Equal(IpFacts.HeldNumber.For(new IpHeldNumberKey(Right, "ACME-P2027-0012")));
        IpNumberCollisionCheck.Instance.FactsNeeded(RightRow(), Migration).Should().BeEmpty("a row that names no number reads no held number");
    }

    [Fact]
    public void Check_ANumberAnotherRowHolds_IsRefusedWithTheCollisionCode()
    {
        var result = IpNumberCollisionCheck.Instance.Check(RightRow("ACME-P2027-0012"), Migration, Held("ACME-P2027-0012", Other));

        result.IsAccepted.Should().BeFalse();
        result.Code.Should().Be("ip_number_collision");
        result.Column.Should().Be(IpNumbering.NumberColumn);
    }

    [Fact]
    public void Check_AFreeNumber_AndTheRowsOwnNumberOnUpdate_AreAccepted()
    {
        IpNumberCollisionCheck.Instance.Check(RightRow("ACME-P2027-0012"), Migration, Held("ACME-P2027-0012", null))
            .IsAccepted.Should().BeTrue();

        var stored = new Entity(Right, Stored) { [IpNumbering.NumberColumn] = "ACME-P2027-0012" };
        var update = new InvariantRow(new Entity(Right), InvariantOperation.Update(stored));
        IpNumberCollisionCheck.Instance.Check(update, Migration, Held("ACME-P2027-0012", Stored)).IsAccepted.Should().BeTrue();
        IpNumberCollisionCheck.Instance.Check(update, Migration, Held("ACME-P2027-0012", Other)).Code.Should().Be(IpRefusalCodes.NumberCollision);
    }

    [Fact]
    public void Check_WithTheHeldNumberFactNotLoaded_IsUndecided_NeverAccepted()
    {
        var result = IpNumberCollisionCheck.Instance.Check(RightRow("ACME-P2027-0012"), Migration, ReferenceSnapshot.Empty);

        result.IsAccepted.Should().BeFalse();
        result.Code.Should().Be(IpRefusalCodes.NumberUndecided);
    }

    [Fact]
    public void HolderOf_NotLoaded_IsUndecided()
    {
        IpNumbering.HolderOf(FactLookup<IpHeldNumber>.NotLoaded, null).Should().Be(IpNumberHolder.Undecided);
        IpNumbering.HolderOf(FactLookup<IpHeldNumber>.Absent, null).Should().Be(IpNumberHolder.Nobody);
        IpNumbering.HolderOf(FactLookup<IpHeldNumber>.Present(new(Other)), Stored).Should().Be(IpNumberHolder.Other);
    }

    // ── The second-pass allowlist ───────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void SecondPassColumns_AreExactlyTheTwoCycleLookups()
    {
        IpSecondPassColumns.ByTable.Should().BeEquivalentTo(new Dictionary<string, string>
        {
            ["sprk_ipfamily"] = "sprk_firstfilingrightid",
            ["sprk_ipright"] = "sprk_parentrightid",
        });

        IpSecondPassColumns.Allows("sprk_ipfamily", "sprk_firstfilingrightid").Should().BeTrue();
        IpSecondPassColumns.Allows("sprk_ipright", "sprk_parentrightid").Should().BeTrue();
        IpSecondPassColumns.Allows("sprk_ipright", "ownerid").Should().BeFalse();
        IpSecondPassColumns.Allows("sprk_ipfamily", "sprk_parentrightid").Should().BeFalse();
        IpSecondPassColumns.Allows("sprk_iprightlink", "sprk_parentrightid").Should().BeFalse("never on links (uac-r2 §10 C)");
        IpSecondPassColumns.Allows(null, null).Should().BeFalse();
    }
}
