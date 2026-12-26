using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse.Invariants;
using Spaarke.Dataverse.Ip;
using Spaarke.Dataverse.Ip.Registration;
using Sprk.Bff.Api.Services.Ip;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Ip;

/// <summary>
/// spaarke-ip-module-r1: the filing date of a right on a phase route. The one decision (<see cref="IpInternationalFilingDate.Decide"/>), the
/// registry's two entries over the REAL fact loaders, and their parity with the BFF's create rule
/// (<see cref="IpInternationalFilingDateRule.CheckCreateAsync"/>) over one input matrix and one record reader.
/// </summary>
public class IpInternationalFilingDateTests
{
    private static readonly DateOnly Recorded = new(2023, 6, 1);
    private static readonly DateOnly Another = new(2023, 6, 2);
    private static readonly DateOnly Entry = new(2025, 1, 10);

    private static readonly IpPctParent WithDate = IpPctParent.Of("WO-PAT-PCT", Recorded);
    private static readonly IpPctParent WithoutDate = IpPctParent.Of("WO-PAT-PCT", null);

    // ── The decision ────────────────────────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(null, false)]
    [InlineData(659490000L, false)]
    [InlineData(659490001L, false)]
    [InlineData(659490002L, true)]
    [InlineData(659490003L, false)]
    [InlineData(659490004L, true)]
    public void ThePhaseRoutes_AreNationalAndRegional(long? route, bool phase) =>
        IpInternationalFilingDate.IsPhaseRoute(route).Should().Be(phase);

    [Fact]
    public void Rule1_ARightOnNoPhaseRoute_IsAdmitted_WhateverItsParentAndDates()
    {
        foreach (var parent in new[] { IpPctParent.None, IpPctParent.Unreadable, WithDate, WithoutDate })
            foreach (var date in new DateOnly?[] { null, Another, Entry })
                IpInternationalFilingDate.Decide(false, parent, true, date, Entry).Should().Be(IpFilingDateDecision.Admit);
    }

    [Fact]
    public void Rule2_AParentThatCouldNotBeRead_IsTheWritersOwnRule_NeverNoneRecorded()
    {
        foreach (var date in new DateOnly?[] { null, Recorded, Another, Entry })
            IpInternationalFilingDate.Decide(true, IpPctParent.Unreadable, date is not null, date, Entry).Should().Be(IpFilingDateDecision.ParentUnreadable);
    }

    [Fact]
    public void Rule3_ARecordedDate_IsSet_Admitted_OrAnotherOneRefused()
    {
        IpInternationalFilingDate.Decide(true, WithDate, false, null, Entry).Should().Be(IpFilingDateDecision.Set(Recorded));
        IpInternationalFilingDate.Decide(true, WithDate, false, Another, Entry).Should().Be(IpFilingDateDecision.Set(Recorded), "the request does not name the date");
        IpInternationalFilingDate.Decide(true, WithDate, false, Recorded, Entry).Should().Be(IpFilingDateDecision.Admit);
        IpInternationalFilingDate.Decide(true, WithDate, true, Recorded, Entry).Should().Be(IpFilingDateDecision.Admit);
        IpInternationalFilingDate.Decide(true, WithDate, true, Another, Entry).Should().Be(IpFilingDateDecision.Refuse("ip_filing_date_not_pct"));
        IpInternationalFilingDate.Decide(true, WithDate, true, null, Entry).Should().Be(IpFilingDateDecision.Refuse("ip_filing_date_not_pct"), "a clear");
    }

    [Theory]
    [InlineData("none")]
    [InlineData("pct_without_a_date")]
    [InlineData("another_type")]
    [InlineData("another_case")]
    [InlineData("no_type")]
    public void Rule4_WithNoneRecorded_ADateIsBeforeTheEntryDate(string shape)
    {
        var parent = shape switch
        {
            "none" => IpPctParent.None,
            "another_type" => IpPctParent.Of("US-PAT-UTIL", Recorded),
            "another_case" => IpPctParent.Of("wo-pat-pct", Recorded),
            "no_type" => IpPctParent.Of(null, Recorded),
            _ => WithoutDate,
        };

        IpInternationalFilingDate.Decide(true, parent, true, Entry.AddDays(-1), Entry).Should().Be(IpFilingDateDecision.Admit);
        IpInternationalFilingDate.Decide(true, parent, true, Entry, Entry).Should().Be(IpFilingDateDecision.Refuse("ip_filing_date_is_entry_date"));
        IpInternationalFilingDate.Decide(true, parent, false, Entry, Entry).Should().Be(IpFilingDateDecision.Refuse("ip_filing_date_is_entry_date"));
        IpInternationalFilingDate.Decide(true, parent, true, Entry.AddDays(1), Entry).Should().Be(IpFilingDateDecision.Refuse("ip_filing_date_after_entry"));
        IpInternationalFilingDate.Decide(true, parent, false, null, Entry).Should().Be(IpFilingDateDecision.Admit, "no date is admitted without one");
        IpInternationalFilingDate.Decide(true, parent, true, null, Entry).Should().Be(IpFilingDateDecision.Admit);
        IpInternationalFilingDate.Decide(true, parent, true, Entry, null).Should().Be(IpFilingDateDecision.Admit, "there is no entry date to compare with");
    }

    [Fact]
    public void Rule5_TheRecordedDate_IsNeverComparedWithTheEntryDate()
    {
        foreach (var entry in new[] { Recorded, Recorded.AddDays(-1) })
        {
            IpInternationalFilingDate.Decide(true, WithDate, true, Recorded, entry).Should().Be(IpFilingDateDecision.Admit);
            IpInternationalFilingDate.Decide(true, WithDate, false, null, entry).Should().Be(IpFilingDateDecision.Set(Recorded));
        }
    }

    [Fact]
    public void EveryRefusal_HasWords_WithNoDateInThem()
    {
        foreach (var code in new[] { IpRefusalCodes.FilingDateNotPct, IpRefusalCodes.FilingDateIsEntryDate, IpRefusalCodes.FilingDateAfterEntry })
            IpInternationalFilingDate.Detail(code).Should().NotBeNullOrWhiteSpace().And.NotMatchRegex("[0-9]");
        FluentActions.Invoking(() => IpInternationalFilingDate.Detail("other")).Should().Throw<ArgumentOutOfRangeException>();
    }

    public static TheoryData<object?, bool, string?> DateValues() => new()
    {
        { null, true, null },
        { "", true, null },
        { "  ", true, null },
        { "2023-06-01", true, "2023-06-01" },
        { "2023-06-01T00:00:00Z", true, "2023-06-01" },
        { new DateTime(2023, 6, 1, 0, 0, 0, DateTimeKind.Unspecified), true, "2023-06-01" },
        { new DateTime(2023, 6, 1, 23, 0, 0, DateTimeKind.Utc), true, "2023-06-01" },
        { new DateOnly(2023, 6, 1), true, "2023-06-01" },
        { "01/06/2023", false, null },
        { "2023-06-01 10:00", false, null },
        { 20230601, false, null },
    };

    [Theory]
    [MemberData(nameof(DateValues))]
    public void ADateColumn_IsRead_OrIsNotKnown_NeverTakenAsNoDate(object? value, bool read, string? expected)
    {
        IpInternationalFilingDate.TryReadDate(value, out var date).Should().Be(read);
        date.Should().Be(expected is null ? null : DateOnly.ParseExact(expected, "yyyy-MM-dd"));
    }

    // ── The world of the two write paths: one record reader ─────────────────────────────────────────────────────────────

    private static readonly Guid PhaseType = Guid.Parse("a0500000-0000-4000-8000-000000000001");
    private static readonly Guid PlainType = Guid.Parse("a0500000-0000-4000-8000-000000000002");
    private static readonly Guid PctType = Guid.Parse("a0500000-0000-4000-8000-000000000003");
    private static readonly Guid ParentId = Guid.Parse("a0500000-0000-4000-8000-000000000010");
    private static readonly Guid RightId = Guid.Parse("a0500000-0000-4000-8000-000000000020");

    private static readonly InvariantWriteContext AsSystem = new(new InvariantPrincipal.SystemPrincipal("test"), "corr-filingdate");

    public enum TypeCase { None, Phase, Plain, Missing, NoColumns }

    public enum ParentCase { None, PctWithDate, PctWithoutDate, PlainWithDate, NoType, Missing, NoColumns, TypeUnreadable, OddDate }

    public enum FilingCase { None, Blank, Recorded, Another, EntryDay, AfterEntry, Odd }

    private static Entity FilingType(Guid id, string code, long? route) => new(IpNumbering.FilingTypeTable, id)
    {
        ["sprk_ipfilingtype_refid"] = id,
        ["sprk_code"] = code,
        ["sprk_iptype"] = new OptionSetValue(659490000),
        ["sprk_treatygroup"] = new OptionSetValue(659490005),
        ["sprk_parentrule"] = new OptionSetValue(659490000),
        ["sprk_route"] = route is { } value ? new OptionSetValue((int)value) : null,
    };

    private static IpRecordLookup Reader(TypeCase type, ParentCase parent) => (table, id, _, _) => Task.FromResult<Entity?>(
        table == IpNumbering.FilingTypeTable && (id == PhaseType || id == PlainType) ? type switch
        {
            TypeCase.Missing => null,
            TypeCase.NoColumns => new Entity(table, id),
            _ => FilingType(id, id == PhaseType ? "US-PAT-NP" : "US-PAT-UTIL", id == PhaseType ? 659490002 : 659490000),
        }
        : table == IpNumbering.FilingTypeTable && id == PctType
            ? parent == ParentCase.TypeUnreadable ? new Entity(table, id) : FilingType(id, parent == ParentCase.PlainWithDate ? "US-PAT-UTIL" : "WO-PAT-PCT", 659490001)
        : table == IpNumbering.RightTable && id == ParentId ? parent switch
        {
            ParentCase.Missing => null,
            ParentCase.NoColumns => new Entity(table, id),
            _ => new Entity(table, id)
            {
                ["sprk_iprightid"] = id,
                ["_sprk_filingtypeid_value"] = parent == ParentCase.NoType ? null : PctType.ToString("D"),
                ["sprk_filingdate"] = parent == ParentCase.PctWithoutDate ? null : parent == ParentCase.OddDate ? 42 : "2023-06-01",
            },
        }
        : null);

    private static Guid? TypeId(TypeCase type) => type switch
    {
        TypeCase.None => null,
        TypeCase.Plain => PlainType,
        _ => PhaseType,
    };

    private static string? FilingText(FilingCase filing) => filing switch
    {
        FilingCase.None => null,
        FilingCase.Blank => "  ",
        FilingCase.Recorded => "2023-06-01",
        FilingCase.Another => "2023-06-02",
        FilingCase.EntryDay => "2025-01-10",
        FilingCase.AfterEntry => "2025-01-11",
        _ => "soon",
    };

    private static async Task<string> BffAsync(TypeCase type, ParentCase parent, FilingCase filing, IpRecordLookup reader)
    {
        var values = new Dictionary<string, object?> { ["sprk_nationalphaseentrydate"] = "2025-01-10" };
        if (TypeId(type) is { } typeId)
            values["sprk_filingtypeid"] = typeId;
        if (parent != ParentCase.None)
            values["sprk_parentrightid"] = ParentId;
        if (filing != FilingCase.None)
            values["sprk_filingdate"] = FilingText(filing);

        var result = await IpInternationalFilingDateRule.CheckCreateAsync(
            new IpRuleRow("sprk_ipright", values), (t, i, c, ct) => reader(t, i, c, ct), CancellationToken.None);
        if (result.Refusal is not { } refusal)
            return result.AdditionalColumns.TryGetValue("sprk_filingdate", out var set) ? $"set {set}" : "admit";
        if (refusal.IsUndecided)
            return refusal.Code == IpErrorCodes.CheckFailed ? "undecided" : $"other {refusal.Code}";
        refusal.Detail.Should().EndWith(" Nothing was created.").And.NotMatchRegex("[0-9]").And.NotContain(ParentId.ToString("D"));
        return refusal.Code!;
    }

    private static Entity Right(TypeCase type, ParentCase parent, FilingCase filing)
    {
        var right = new Entity("sprk_ipright", RightId) { ["sprk_nationalphaseentrydate"] = new DateTime(2025, 1, 10, 0, 0, 0, DateTimeKind.Unspecified) };
        if (TypeId(type) is { } typeId)
            right["sprk_filingtypeid"] = new EntityReference(IpNumbering.FilingTypeTable, typeId);
        if (parent != ParentCase.None)
            right["sprk_parentrightid"] = new EntityReference("sprk_ipright", ParentId);
        if (filing is FilingCase.Blank or FilingCase.Odd)
            right["sprk_filingdate"] = FilingText(filing);
        else if (FilingText(filing) is { } text)
            right["sprk_filingdate"] = DateTime.ParseExact(text, "yyyy-MM-dd", null);
        return right;
    }

    private static bool Ours(InvariantEntry entry) => entry.Invariant is IpInternationalFilingDateDerivation or IpInternationalFilingDateCheck;

    private static Task<InvariantRowDecision> SharedAsync(InvariantRow row, IpRecordLookup reader, Func<InvariantEntry, bool>? which = null) =>
        IpEntriesRun.DecideAsync(IpInvariantRegistration.Entries.Where(which ?? Ours), new IpRuleFactLoaders(reader, null).Loaders, row, AsSystem);

    private static string Verdict(InvariantRowDecision decision)
    {
        if (decision.IsAccepted)
        {
            return decision.DerivedValues.TryGetValue("sprk_filingdate", out var set)
                ? $"set {set.Should().BeOfType<DateTime>().Subject:yyyy-MM-dd}"
                : "admit";
        }

        decision.Column.Should().Be("sprk_filingdate");
        decision.Reason.Should().NotMatchRegex("[0-9]");
        return decision.Code == IpRefusalCodes.CheckFailed ? "undecided" : decision.Code!;
    }

    // ── Parity: the create rule and the registry over one matrix ────────────────────────────────────────────────────────

    public static IEnumerable<object[]> Matrix() =>
        from type in Enum.GetValues<TypeCase>()
        from parent in Enum.GetValues<ParentCase>()
        from filing in Enum.GetValues<FilingCase>()
        select new object[] { type, parent, filing };

    [Theory]
    [MemberData(nameof(Matrix))]
    public async Task TheRegistry_GivesTheVerdictOfTheCreateRule_OverTheMatrix(TypeCase type, ParentCase parent, FilingCase filing)
    {
        var reader = Reader(type, parent);

        var bff = await BffAsync(type, parent, filing, reader);
        var shared = Verdict(await SharedAsync(new InvariantRow(Right(type, parent, filing), InvariantOperation.Create), reader));

        shared.Should().Be(bff);
    }

    [Theory]
    [InlineData(TypeCase.Phase, ParentCase.PctWithDate, FilingCase.None, "set 2023-06-01")]
    [InlineData(TypeCase.Phase, ParentCase.PctWithDate, FilingCase.Blank, "set 2023-06-01")]
    [InlineData(TypeCase.Phase, ParentCase.PctWithDate, FilingCase.Recorded, "admit")]
    [InlineData(TypeCase.Phase, ParentCase.PctWithDate, FilingCase.Another, "ip_filing_date_not_pct")]
    [InlineData(TypeCase.Phase, ParentCase.PctWithDate, FilingCase.EntryDay, "ip_filing_date_not_pct")]
    [InlineData(TypeCase.Phase, ParentCase.PctWithoutDate, FilingCase.None, "admit")]
    [InlineData(TypeCase.Phase, ParentCase.PctWithoutDate, FilingCase.Another, "admit")]
    [InlineData(TypeCase.Phase, ParentCase.PctWithoutDate, FilingCase.EntryDay, "ip_filing_date_is_entry_date")]
    [InlineData(TypeCase.Phase, ParentCase.PctWithoutDate, FilingCase.AfterEntry, "ip_filing_date_after_entry")]
    [InlineData(TypeCase.Phase, ParentCase.None, FilingCase.EntryDay, "ip_filing_date_is_entry_date")]
    [InlineData(TypeCase.Phase, ParentCase.PlainWithDate, FilingCase.None, "admit")]
    [InlineData(TypeCase.Phase, ParentCase.NoType, FilingCase.None, "admit")]
    [InlineData(TypeCase.Phase, ParentCase.NoColumns, FilingCase.None, "undecided")]
    [InlineData(TypeCase.Phase, ParentCase.NoColumns, FilingCase.Another, "undecided")]
    [InlineData(TypeCase.Phase, ParentCase.TypeUnreadable, FilingCase.None, "undecided")]
    [InlineData(TypeCase.Phase, ParentCase.OddDate, FilingCase.None, "undecided")]
    [InlineData(TypeCase.Phase, ParentCase.PctWithDate, FilingCase.Odd, "undecided")]
    [InlineData(TypeCase.NoColumns, ParentCase.PctWithDate, FilingCase.None, "undecided")]
    [InlineData(TypeCase.Plain, ParentCase.PctWithDate, FilingCase.EntryDay, "admit")]
    [InlineData(TypeCase.Plain, ParentCase.NoColumns, FilingCase.AfterEntry, "admit")]
    [InlineData(TypeCase.None, ParentCase.PctWithDate, FilingCase.None, "admit")]
    public async Task TheMatrixAnchors_OnBothSides(TypeCase type, ParentCase parent, FilingCase filing, string expected)
    {
        var reader = Reader(type, parent);

        (await BffAsync(type, parent, filing, reader)).Should().Be(expected, "the create rule");
        Verdict(await SharedAsync(new InvariantRow(Right(type, parent, filing), InvariantOperation.Create), reader)).Should().Be(expected, "the registry");
    }

    [Fact]
    public async Task ACreate_WhoseReadFaults_IsUndecided_WithItsLogCode()
    {
        InvoiceFamilyLookupFault(out var faulted);
        var result = await IpInternationalFilingDateRule.CheckCreateAsync(
            new IpRuleRow("sprk_ipright", new Dictionary<string, object?> { ["sprk_filingtypeid"] = PhaseType, ["sprk_parentrightid"] = ParentId }),
            (t, i, c, ct) => faulted(t, i, c, ct), CancellationToken.None);

        result.Refusal!.IsUndecided.Should().BeTrue();
        result.Refusal.Code.Should().Be(IpErrorCodes.CheckFailed);
        result.Refusal.LogCode.Should().Be("ip_filing_date.read_fault");

        static void InvoiceFamilyLookupFault(out IpRecordLookup reader)
        {
            var working = Reader(TypeCase.Phase, ParentCase.PctWithDate);
            reader = (t, i, c, ct) => t == "sprk_ipright" ? throw new TimeoutException("down") : working(t, i, c, ct);
        }
    }

    // ── The registry: updates, the parent that does not exist, and the order ────────────────────────────────────────────

    private static InvariantRow Update(Entity stored, params (string Column, object? Value)[] changes)
    {
        var payload = new Entity("sprk_ipright", RightId);
        foreach (var (column, value) in changes)
            payload[column] = value;
        return new InvariantRow(payload, InvariantOperation.Update(stored));
    }

    [Fact]
    public async Task AnUpdate_IsJudgedOnTheMergedRow_OnlyWhenItNamesAnInput()
    {
        var reader = Reader(TypeCase.Phase, ParentCase.PctWithDate);
        var other = Right(TypeCase.Phase, ParentCase.PctWithDate, FilingCase.Another);

        Verdict(await SharedAsync(Update(other, ("sprk_name", "renamed")), reader)).Should().Be("admit", "no input of the rule is named");
        Verdict(await SharedAsync(Update(other, ("sprk_filingdate", new DateTime(2023, 6, 1))), reader)).Should().Be("admit");
        Verdict(await SharedAsync(Update(other, ("sprk_nationalphaseentrydate", new DateTime(2025, 2, 1))), reader)).Should().Be("ip_filing_date_not_pct");

        var filled = Right(TypeCase.Phase, ParentCase.PctWithDate, FilingCase.Recorded);
        Verdict(await SharedAsync(Update(filled, ("sprk_filingdate", null)), reader)).Should().Be("admit", "a blank value is never sent as a clear");
        var empty = Right(TypeCase.Phase, ParentCase.PctWithDate, FilingCase.None);
        Verdict(await SharedAsync(Update(empty, ("sprk_filingdate", null)), reader)).Should().Be("set 2023-06-01");

        var parentless = Right(TypeCase.Phase, ParentCase.None, FilingCase.None);
        Verdict(await SharedAsync(Update(parentless, ("sprk_parentrightid", new EntityReference("sprk_ipright", ParentId))), reader))
            .Should().Be("set 2023-06-01", "the parent arrives in a second pass");
    }

    [Fact]
    public async Task AParentThatDoesNotExist_KeepsTheClassificationsRefusal_AndNoFactLoaded_IsUndecided()
    {
        var pct = Reader(TypeCase.Phase, ParentCase.Missing);
        IpRecordLookup reader = async (table, id, columns, ct) =>
        {
            if (table == IpFilingTypeReader.OfficeTable)
                return new Entity(table, id) { ["sprk_countryregion_refid"] = id, ["sprk_st3code"] = "US", ["sprk_officekind"] = new OptionSetValue(100000000), ["sprk_treatypct"] = true };
            var row = await pct(table, id, columns, ct);
            if (row is not null && id == PhaseType)
                row["sprk_parentrule"] = new OptionSetValue(659490002);
            return row;
        };
        var right = Right(TypeCase.Phase, ParentCase.Missing, FilingCase.None);
        right["sprk_iptype"] = new OptionSetValue(659490000);
        right["sprk_officeid"] = new EntityReference(IpFilingTypeReader.OfficeTable, Guid.NewGuid());
        var row = new InvariantRow(right, InvariantOperation.Create);

        var alone = await SharedAsync(row, reader, e => e.Invariant is IpClassificationCheck);
        alone.IsAccepted.Should().BeFalse("the classification refuses a parent that does not exist");
        var together = await SharedAsync(row, reader, e => e.Invariant is IpClassificationCheck || Ours(e));
        (together.Code, together.Column).Should().Be((alone.Code, alone.Column));

        var unloaded = IpInternationalFilingDateCheck.Instance.Check(row, AsSystem, ReferenceSnapshot.Empty);
        unloaded.Code.Should().Be(IpRefusalCodes.CheckFailed, "a fact the host did not load is not an answer");
        IpInternationalFilingDateDerivation.Instance.Derive(row, AsSystem, ReferenceSnapshot.Empty).Proposed.Should().BeEmpty();
    }

    [Fact]
    public async Task ALoaderThatDoesNotReadTheParentsFilingDate_LeavesTheRowUndecided()
    {
        var builder = new ReferenceSnapshot.Builder();
        await new IpRuleFactLoaders(Reader(TypeCase.Phase, ParentCase.PctWithDate), null).Loaders.Single(l => l.Kind == IpRuleFacts.FilingType)
            .LoadIntoAsync([PhaseType], AsSystem, builder, CancellationToken.None);
        builder.AddLoaded(IpRuleFacts.ParentRight, [ParentId], new Dictionary<Guid, IpCallerRead<IpParentFacts>>
        {
            [ParentId] = IpCallerRead<IpParentFacts>.Of(new IpParentFacts(PctType, null, IpCallerRead<string>.Of("WO-PAT-PCT"))),
        });

        IpInternationalFilingDateCheck.Instance.Check(
                new InvariantRow(Right(TypeCase.Phase, ParentCase.PctWithDate, FilingCase.None), InvariantOperation.Create), AsSystem, builder.Build())
            .Code.Should().Be(IpRefusalCodes.CheckFailed);
    }

    [Fact]
    public async Task TheDerivedDate_IsThereForTheBaseDateCheck_AndTheCheckFollowsTheClassification()
    {
        var onRight = IpInvariantRegistration.Entries.Where(e => e.TableLogicalName == "sprk_ipright").ToList();
        int Order<T>() => onRight.Single(e => e.Invariant is T).Order;

        onRight.Single(e => e.Invariant is IpInternationalFilingDateDerivation).Kind.Should().Be(InvariantKind.Derivation, "every derivation runs before every check");
        Order<IpInternationalFilingDateCheck>().Should().BeGreaterThan(Order<IpClassificationCheck>()).And.BeLessThan(Order<IpBaseDateRequiredCheck>());

        // An active right whose filing type's Action runs from the filing date: the row gives none, and the derived one satisfies the base-date check.
        var stage = Guid.NewGuid();
        var inner = Reader(TypeCase.Phase, ParentCase.PctWithDate);
        IpRecordLookup reader = async (table, id, columns, ct) =>
        {
            if (table == IpStatus.StageTable)
                return new Entity(table, id) { ["sprk_ipstage_refid"] = id, ["sprk_code"] = "FILED", ["sprk_iptype"] = new OptionSetValue(659490000), ["sprk_lifecycle"] = new OptionSetValue(659490001) };
            var row = await inner(table, id, columns, ct);
            if (row is not null && id == PhaseType)
                row[IpBaseDateMap.CreatingActionCodeColumn] = IpBaseDateMap.FilingCode;
            return row;
        };
        var right = Right(TypeCase.Phase, ParentCase.PctWithDate, FilingCase.None);
        right["sprk_stageid"] = new EntityReference(IpStatus.StageTable, stage);
        var create = new InvariantRow(right, InvariantOperation.Create);

        (await SharedAsync(create, reader, e => e.Invariant is IpBaseDateRequiredCheck)).Code.Should().Be(IpRefusalCodes.BaseDateRequired);
        Verdict(await SharedAsync(create, reader, e => e.Invariant is IpBaseDateRequiredCheck || Ours(e))).Should().Be("set 2023-06-01");
    }
}
