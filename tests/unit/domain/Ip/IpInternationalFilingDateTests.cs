using System.Xml.Linq;
using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse.Invariants;
using Spaarke.Dataverse.Ip;
using Spaarke.Dataverse.Ip.Registration;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Ip;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Ip;

/// <summary>
/// spaarke-ip-module-r1: the filing date of a right on a phase route, and of a validation or a unitary patent. The one decision (<see cref="IpInternationalFilingDate.Decide"/>), the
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
    private const IpFilingDateOrigin Phase = IpFilingDateOrigin.PctApplication, Part = IpFilingDateOrigin.EuropeanPatent;

    // ── The decision ────────────────────────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(null, false)]
    [InlineData(659490000L, false)]
    [InlineData(659490001L, false)]
    [InlineData(659490002L, true)]
    [InlineData(659490003L, false)]
    [InlineData(659490004L, true)]
    [InlineData(659490005L, false)]
    [InlineData(659490006L, false)]
    public void ThePhaseRoutes_AreNationalAndRegional(long? route, bool phase)
    {
        IpInternationalFilingDate.IsPhaseRoute(route).Should().Be(phase);
        IpInternationalFilingDate.OriginOf(route).Should().Be(phase ? Phase : route is 659490005 or 659490006 ? Part : IpFilingDateOrigin.Own);
    }

    [Theory]
    [InlineData("WO-PAT-PCT", true, false)]
    [InlineData("EP-PAT-APP", false, true)]
    [InlineData("EP-PAT-EPCT", false, true)]
    [InlineData("EP-PAT-DIV", false, true)]
    [InlineData("EP-PAT-UP", false, false)]
    [InlineData("XX-PAT-VAL", false, false)]
    [InlineData("US-PAT-UTIL", false, false)]
    [InlineData("ep-pat-app", false, false)]
    [InlineData("", false, false)]
    [InlineData(null, false, false)]
    public void OtherRightsTakeTheirDateFrom_APctApplication_OrAEuropeanPatent(string? code, bool pct, bool european)
    {
        IpInternationalFilingDate.IsOrigin(Phase, code).Should().Be(pct);
        IpInternationalFilingDate.IsOrigin(Part, code).Should().Be(european);
        IpInternationalFilingDate.IsOrigin(IpFilingDateOrigin.Own, code).Should().BeFalse();
        IpInternationalFilingDate.GivesItsDate(code).Should().Be(pct || european);
    }

    /// <summary>The known routes are the option set of the filing type's column, each with a code in the fact document. A route added there needs its place here.</summary>
    [Fact]
    public void TheKnownRoutes_AreTheOptionSet_AndEachHasItsCode()
    {
        var entity = XDocument.Load(Path.Combine(RepositoryRoot(), "src", "dataverse", "solutions", "SpaarkeMaster", "Entities", "sprk_ipfilingtype_ref", "Entity.xml"));
        var options = entity.Descendants("attribute").Single(a => (string?)a.Attribute("PhysicalName") == "sprk_route")
            .Descendants("option").Select(o => (long)o.Attribute("value")!).ToList();

        options.Should().HaveCount(12);
        IpInternationalFilingDate.Routes.Should().BeEquivalentTo(options);
        options.Select(o => IpFactCodes.Route(o)).Should().OnlyHaveUniqueItems().And.NotContainNulls();
        Enumerable.Range(659489990, 40).Select(v => (long)v).Where(v => IpFactCodes.Route(v) is not null).Should().BeEquivalentTo(options, "no other value has a code");
        foreach (var route in options)
            IpInternationalFilingDate.KnownOriginOf(route).Should().Be(IpInternationalFilingDate.OriginOf(route));
        foreach (var unknown in new long?[] { null, 0, 1, options.Min() - 1, options.Max() + 1 })
            IpInternationalFilingDate.KnownOriginOf(unknown).Should().BeNull("not known is never the right itself");
    }

    private static string RepositoryRoot()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder is not null && !Directory.Exists(Path.Combine(folder.FullName, "scripts", "seed-data")))
            folder = folder.Parent;
        return folder?.FullName ?? throw new InvalidOperationException("The repository root was not found.");
    }

    // ── A validation and a unitary patent ───────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("EP-PAT-APP")]
    [InlineData("EP-PAT-EPCT")]
    [InlineData("EP-PAT-DIV")]
    public void Part_TheEuropeanPatentsDate_IsSet_Admitted_OrAnotherOneRefused_AndNeverComparedWithAnEntryDate(string code)
    {
        var parent = IpPctParent.Of(code, Recorded);
        foreach (var entry in new DateOnly?[] { null, Entry, Recorded, Recorded.AddDays(-1) })
        {
            IpInternationalFilingDate.Decide(Part, parent, false, null, entry).Should().Be(IpFilingDateDecision.Set(Recorded));
            IpInternationalFilingDate.Decide(Part, parent, false, Another, entry).Should().Be(IpFilingDateDecision.Set(Recorded), "the request does not name the date");
            IpInternationalFilingDate.Decide(Part, parent, true, Recorded, entry).Should().Be(IpFilingDateDecision.Admit);
            IpInternationalFilingDate.Decide(Part, parent, true, Another, entry).Should().Be(IpFilingDateDecision.Refuse("ip_filing_date_not_european"));
            IpInternationalFilingDate.Decide(Part, parent, true, null, entry).Should().Be(IpFilingDateDecision.Refuse("ip_filing_date_not_european"), "a clear");
        }

        IpInternationalFilingDate.Detail(IpRefusalCodes.FilingDateNotEuropean).Should().Be("The filing date must be the filing date of the European patent.");
    }

    [Theory]
    [InlineData("none")]
    [InlineData("european_without_a_date")]
    [InlineData("pct")]
    [InlineData("another_type")]
    [InlineData("another_part")]
    [InlineData("another_case")]
    [InlineData("no_type")]
    public void Part_WithNoneRecorded_OrBelowAParentThatIsNoEuropeanPatent_AnyDateIsAdmitted_AndNoneIsTaken(string shape)
    {
        var parent = shape switch
        {
            "none" => IpPctParent.None,
            "european_without_a_date" => IpPctParent.Of("EP-PAT-EPCT", null),
            "pct" => WithDate,
            "another_type" => IpPctParent.Of("US-PAT-UTIL", Recorded),
            "another_part" => IpPctParent.Of("EP-PAT-UP", Recorded),
            "another_case" => IpPctParent.Of("ep-pat-app", Recorded),
            _ => IpPctParent.Of(null, Recorded),
        };

        foreach (var date in new DateOnly?[] { null, Another, Entry, Entry.AddDays(1) })
            foreach (var names in new[] { true, false })
                IpInternationalFilingDate.Decide(Part, parent, names, date, Entry).Should().Be(IpFilingDateDecision.Admit);
    }

    [Fact]
    public void Part_AParentThatCouldNotBeRead_IsTheWritersOwnRule_AndAPhaseRightTakesNoDateFromAEuropeanPatent()
    {
        foreach (var date in new DateOnly?[] { null, Recorded, Another })
            IpInternationalFilingDate.Decide(Part, IpPctParent.Unreadable, date is not null, date, null).Should().Be(IpFilingDateDecision.ParentUnreadable);
        IpInternationalFilingDate.Decide(Phase, IpPctParent.Of("EP-PAT-APP", Recorded), false, null, Entry).Should().Be(IpFilingDateDecision.Admit);
    }

    [Fact]
    public void Rule1_ARightOnNoPhaseRoute_IsAdmitted_WhateverItsParentAndDates()
    {
        foreach (var parent in new[] { IpPctParent.None, IpPctParent.Unreadable, WithDate, WithoutDate })
            foreach (var date in new DateOnly?[] { null, Another, Entry })
                IpInternationalFilingDate.Decide(IpFilingDateOrigin.Own, parent, true, date, Entry).Should().Be(IpFilingDateDecision.Admit);
    }

    [Fact]
    public void Rule2_AParentThatCouldNotBeRead_IsTheWritersOwnRule_NeverNoneRecorded()
    {
        foreach (var date in new DateOnly?[] { null, Recorded, Another, Entry })
            IpInternationalFilingDate.Decide(Phase, IpPctParent.Unreadable, date is not null, date, Entry).Should().Be(IpFilingDateDecision.ParentUnreadable);
    }

    [Fact]
    public void Rule3_ARecordedDate_IsSet_Admitted_OrAnotherOneRefused()
    {
        IpInternationalFilingDate.Decide(Phase, WithDate, false, null, Entry).Should().Be(IpFilingDateDecision.Set(Recorded));
        IpInternationalFilingDate.Decide(Phase, WithDate, false, Another, Entry).Should().Be(IpFilingDateDecision.Set(Recorded), "the request does not name the date");
        IpInternationalFilingDate.Decide(Phase, WithDate, false, Recorded, Entry).Should().Be(IpFilingDateDecision.Admit);
        IpInternationalFilingDate.Decide(Phase, WithDate, true, Recorded, Entry).Should().Be(IpFilingDateDecision.Admit);
        IpInternationalFilingDate.Decide(Phase, WithDate, true, Another, Entry).Should().Be(IpFilingDateDecision.Refuse("ip_filing_date_not_pct"));
        IpInternationalFilingDate.Decide(Phase, WithDate, true, null, Entry).Should().Be(IpFilingDateDecision.Refuse("ip_filing_date_not_pct"), "a clear");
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

        IpInternationalFilingDate.Decide(Phase, parent, true, Entry.AddDays(-1), Entry).Should().Be(IpFilingDateDecision.Admit);
        IpInternationalFilingDate.Decide(Phase, parent, true, Entry, Entry).Should().Be(IpFilingDateDecision.Refuse("ip_filing_date_is_entry_date"));
        IpInternationalFilingDate.Decide(Phase, parent, false, Entry, Entry).Should().Be(IpFilingDateDecision.Refuse("ip_filing_date_is_entry_date"));
        IpInternationalFilingDate.Decide(Phase, parent, true, Entry.AddDays(1), Entry).Should().Be(IpFilingDateDecision.Refuse("ip_filing_date_after_entry"));
        IpInternationalFilingDate.Decide(Phase, parent, false, null, Entry).Should().Be(IpFilingDateDecision.Admit, "no date is admitted without one");
        IpInternationalFilingDate.Decide(Phase, parent, true, null, Entry).Should().Be(IpFilingDateDecision.Admit);
        IpInternationalFilingDate.Decide(Phase, parent, true, Entry, null).Should().Be(IpFilingDateDecision.Admit, "there is no entry date to compare with");
    }

    [Fact]
    public void Rule5_TheRecordedDate_IsNeverComparedWithTheEntryDate()
    {
        foreach (var entry in new[] { Recorded, Recorded.AddDays(-1) })
        {
            IpInternationalFilingDate.Decide(Phase, WithDate, true, Recorded, entry).Should().Be(IpFilingDateDecision.Admit);
            IpInternationalFilingDate.Decide(Phase, WithDate, false, null, entry).Should().Be(IpFilingDateDecision.Set(Recorded));
        }
    }

    [Fact]
    public void EveryRefusal_HasWords_WithNoDateInThem()
    {
        foreach (var code in new[] { IpRefusalCodes.FilingDateNotPct, IpRefusalCodes.FilingDateNotEuropean, IpRefusalCodes.FilingDateIsEntryDate, IpRefusalCodes.FilingDateAfterEntry })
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
    private static readonly Guid PartType = Guid.Parse("a0500000-0000-4000-8000-000000000004");
    private static readonly Guid ParentId = Guid.Parse("a0500000-0000-4000-8000-000000000010");
    private static readonly Guid RightId = Guid.Parse("a0500000-0000-4000-8000-000000000020");

    private static readonly InvariantWriteContext AsSystem = new(new InvariantPrincipal.SystemPrincipal("test"), "corr-filingdate");

    public enum TypeCase { None, Phase, Plain, Validation, Unitary, Missing, NoColumns, NoRoute, UnknownRoute }

    public enum ParentCase { None, PctWithDate, PctWithoutDate, EuropeanWithDate, EuropeanWithoutDate, PlainWithDate, NoType, Missing, NoColumns, TypeUnreadable, OddDate }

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
        table == IpNumbering.FilingTypeTable && (id == PhaseType || id == PlainType || id == PartType) ? type switch
        {
            TypeCase.Missing => null,
            TypeCase.NoColumns => new Entity(table, id),
            TypeCase.NoRoute => FilingType(id, "US-PAT-NP", null),
            TypeCase.UnknownRoute => FilingType(id, "US-PAT-NP", 659490012),
            TypeCase.Validation => FilingType(id, "XX-PAT-VAL", 659490006),
            TypeCase.Unitary => FilingType(id, "EP-PAT-UP", 659490005),
            _ => FilingType(id, id == PhaseType ? "US-PAT-NP" : "US-PAT-UTIL", id == PhaseType ? 659490002 : 659490000),
        }
        : table == IpNumbering.FilingTypeTable && id == PctType
            ? parent == ParentCase.TypeUnreadable ? new Entity(table, id) : FilingType(id, parent switch
            {
                ParentCase.PlainWithDate => "US-PAT-UTIL",
                ParentCase.EuropeanWithDate or ParentCase.EuropeanWithoutDate => "EP-PAT-APP",
                _ => "WO-PAT-PCT",
            }, 659490001)
        : table == IpNumbering.RightTable && id == ParentId ? parent switch
        {
            ParentCase.Missing => null,
            ParentCase.NoColumns => new Entity(table, id),
            _ => new Entity(table, id)
            {
                ["sprk_iprightid"] = id,
                ["_sprk_filingtypeid_value"] = parent == ParentCase.NoType ? null : PctType.ToString("D"),
                ["sprk_filingdate"] = parent is ParentCase.PctWithoutDate or ParentCase.EuropeanWithoutDate ? null : parent == ParentCase.OddDate ? 42 : "2023-06-01",
            },
        }
        : null);

    private static Guid? TypeId(TypeCase type) => type switch
    {
        TypeCase.None => null,
        TypeCase.Plain => PlainType,
        TypeCase.Validation or TypeCase.Unitary => PartType,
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

    /// <summary>The application's read of the parent's filing date: what <paramref name="reader"/> holds, as both write paths see the same records here.</summary>
    private static IpInternationalFilingDateRule.StoredFilingDate Stored(IpRecordLookup reader) => async (id, ct) =>
        await reader(IpNumbering.RightTable, id, ["sprk_filingdate"], ct) is { } row
        && IpInternationalFilingDate.TryReadDate(row.Attributes.TryGetValue("sprk_filingdate", out var value) ? value : null, out var date) ? (1, date) : null;

    /// <summary>The application's read of whether the parent has a filing type.</summary>
    private static Spaarke.Dataverse.Ip.Registration.IpFilingTypeReader.StoredFilingType StoredType(IpRecordLookup reader) => async (id, ct) =>
        await reader(IpNumbering.RightTable, id, ["sprk_filingtypeid"], ct) is { } row
            ? Spaarke.Dataverse.Ip.Registration.IpFilingTypeReader.LookupOf(row, "sprk_filingtypeid") is not null : null;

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
            new IpRuleRow("sprk_ipright", values) { StoredFilingDate = Stored(reader), StoredParentType = StoredType(reader) }, (t, i, c, ct) => reader(t, i, c, ct), CancellationToken.None);
        if (result.Refusal is not { } refusal)
            return result.AdditionalColumns.TryGetValue("sprk_filingdate", out var set) ? $"set {set}" : "admit";
        if (refusal.IsUndecided)
            return refusal.Code == IpErrorCodes.CheckFailed ? "undecided" : $"other {refusal.Code}";
        refusal.Detail.Should().EndWith(" Nothing was created.").And.NotMatchRegex("[0-9]").And.NotContain(ParentId.ToString("D"));
        return refusal.Code!;
    }

    /// <summary>
    /// A parent the caller opens and whose filing type is not in their read: with one stored, or no answer to whether one is, both create rules answer as for a
    /// parent that is not there; with none stored, as for a parent without one.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [InlineData(null)]
    public async Task ACreate_WithAParentWithoutAFilingTypeInTheCallersRead_GoesByWhetherOneIsStored(bool? stored)
    {
        async Task<(string FilingDate, string Parent)> VerdictAsync(ParentCase parent)
        {
            var reader = Reader(TypeCase.Phase, parent);
            InvoiceFamilyCoreRecordGuard.RecordLookup read = async (t, i, c, ct) =>
            {
                var row = await reader(t, i, c, ct);
                if (row is not null && t == IpNumbering.FilingTypeTable)
                {
                    row["sprk_parentrule"] = new OptionSetValue(659490001);
                    row["sprk_allowedparentcodes"] = "WO-PAT-PCT";
                    row["sprk_officecodes"] = "US";
                }

                return t == "sprk_countryregion_ref" ? new Entity(t, i) { ["sprk_countryregion_refid"] = i, ["sprk_st3code"] = "US", ["sprk_officekind"] = new OptionSetValue(659490000) } : row;
            };
            var row = new IpRuleRow("sprk_ipright", new Dictionary<string, object?>
            {
                ["sprk_filingtypeid"] = PhaseType,
                ["sprk_parentrightid"] = ParentId,
                ["sprk_officeid"] = PlainType,
                ["sprk_iptype"] = 659490000L,
            })
            {
                StoredFilingDate = Stored(reader),
                StoredParentType = (id, _) => Task.FromResult(id == ParentId ? stored : throw new InvalidOperationException("another right (test)")),
            };
            var date = await IpInternationalFilingDateRule.CheckCreateAsync(row, read, CancellationToken.None);
            var classification = await IpClassificationRules.CheckAsync(row, read, CancellationToken.None);
            return ($"{date.Refusal?.Code}|{date.Refusal?.LogCode}", $"{classification.Refusal?.Code}|{classification.Refusal?.Detail}");
        }

        var given = await VerdictAsync(ParentCase.NoType);
        var missing = await VerdictAsync(ParentCase.Missing);

        missing.FilingDate.Should().Be($"{IpErrorCodes.CheckFailed}|ip_filing_date.parent_not_open");
        if (stored == false)
        {
            given.FilingDate.Should().Be("|");
            given.Parent.Should().StartWith(IpErrorCodes.ParentNotAllowed).And.NotBe(missing.Parent);
        }
        else
        {
            given.Should().Be(missing);
        }
    }

    /// <summary>What the log of a refused create says of a check that could not be completed: a code, never null.</summary>
    [Theory]
    [InlineData(TypeCase.UnknownRoute, ParentCase.PctWithDate, "ip_filing_date.not_read")]
    [InlineData(TypeCase.NoRoute, ParentCase.PctWithDate, "ip_filing_date.not_read")]
    [InlineData(TypeCase.Phase, ParentCase.OddDate, "ip_filing_date.not_read")]
    [InlineData(TypeCase.Phase, ParentCase.Missing, "ip_filing_date.parent_not_open")]
    [InlineData(TypeCase.Phase, ParentCase.PctWithoutDate, "ip_filing_date.parent_not_open")]
    public async Task ACreateThatCouldNotBeChecked_HasALogCode(TypeCase type, ParentCase parent, string code)
    {
        var reader = Reader(type, parent);

        var result = await IpInternationalFilingDateRule.CheckCreateAsync(
            new IpRuleRow("sprk_ipright", new Dictionary<string, object?> { ["sprk_filingtypeid"] = PhaseType, ["sprk_parentrightid"] = ParentId })
            {
                // One is stored that the caller's read does not show.
                StoredFilingDate = (_, _) => Task.FromResult<(long, DateOnly?)?>((1, new DateOnly(2023, 6, 1))),
                StoredParentType = StoredType(reader),
            }, (t, i, c, ct) => reader(t, i, c, ct), CancellationToken.None);

        result.Refusal!.IsUndecided.Should().BeTrue();
        result.Refusal.Code.Should().Be(IpErrorCodes.CheckFailed);
        result.Refusal.LogCode.Should().Be(code);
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
    [InlineData(TypeCase.Phase, ParentCase.EuropeanWithDate, FilingCase.None, "admit")]
    [InlineData(TypeCase.Validation, ParentCase.EuropeanWithDate, FilingCase.None, "set 2023-06-01")]
    [InlineData(TypeCase.Unitary, ParentCase.EuropeanWithDate, FilingCase.None, "set 2023-06-01")]
    [InlineData(TypeCase.Validation, ParentCase.EuropeanWithDate, FilingCase.Blank, "set 2023-06-01")]
    [InlineData(TypeCase.Validation, ParentCase.EuropeanWithDate, FilingCase.Recorded, "admit")]
    [InlineData(TypeCase.Validation, ParentCase.EuropeanWithDate, FilingCase.Another, "ip_filing_date_not_european")]
    [InlineData(TypeCase.Unitary, ParentCase.EuropeanWithDate, FilingCase.EntryDay, "ip_filing_date_not_european")]
    [InlineData(TypeCase.Validation, ParentCase.EuropeanWithoutDate, FilingCase.None, "admit")]
    [InlineData(TypeCase.Validation, ParentCase.EuropeanWithoutDate, FilingCase.AfterEntry, "admit")]
    [InlineData(TypeCase.Unitary, ParentCase.None, FilingCase.EntryDay, "admit")]
    [InlineData(TypeCase.Validation, ParentCase.PctWithDate, FilingCase.None, "admit")]
    [InlineData(TypeCase.Validation, ParentCase.PlainWithDate, FilingCase.Another, "admit")]
    [InlineData(TypeCase.Validation, ParentCase.NoColumns, FilingCase.None, "undecided")]
    [InlineData(TypeCase.Unitary, ParentCase.TypeUnreadable, FilingCase.Another, "undecided")]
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
    [InlineData(TypeCase.None, ParentCase.PctWithDate, FilingCase.Another, "admit")] // the person's own date, though the parent has another one
    [InlineData(TypeCase.None, ParentCase.EuropeanWithDate, FilingCase.Another, "admit")]
    [InlineData(TypeCase.Plain, ParentCase.PctWithDate, FilingCase.Another, "admit")]
    [InlineData(TypeCase.Plain, ParentCase.EuropeanWithDate, FilingCase.Another, "admit")]
    [InlineData(TypeCase.NoRoute, ParentCase.PctWithDate, FilingCase.None, "undecided")]
    [InlineData(TypeCase.NoRoute, ParentCase.PctWithDate, FilingCase.Another, "undecided")]
    [InlineData(TypeCase.NoRoute, ParentCase.None, FilingCase.Another, "undecided")]
    [InlineData(TypeCase.UnknownRoute, ParentCase.PctWithDate, FilingCase.Another, "undecided")]
    [InlineData(TypeCase.UnknownRoute, ParentCase.None, FilingCase.None, "undecided")]
    public async Task TheMatrixAnchors_OnBothSides(TypeCase type, ParentCase parent, FilingCase filing, string expected)
    {
        var reader = Reader(type, parent);

        (await BffAsync(type, parent, filing, reader)).Should().Be(expected, "the create rule");
        Verdict(await SharedAsync(new InvariantRow(Right(type, parent, filing), InvariantOperation.Create), reader)).Should().Be(expected, "the registry");
    }

    /// <summary>The create rule goes by the filing type and the parent only: the same answer in every stage, without a read of it.</summary>
    [Theory]
    [InlineData(false, false, "ip_filing_date_not_pct")]
    [InlineData(false, true, "ip_filing_date_not_pct")]
    [InlineData(true, false, "ip_filing_date_not_european")]
    [InlineData(true, true, "ip_filing_date_not_european")]
    public async Task ACreate_WithAnotherDateThanTheParents_IsRefused_WhateverTheStage(bool european, bool namesAStage, string code)
    {
        var values = new Dictionary<string, object?>
        {
            ["sprk_filingtypeid"] = european ? PartType : PhaseType,
            ["sprk_parentrightid"] = ParentId,
            ["sprk_filingdate"] = "2023-06-02",
        };
        if (namesAStage)
            values["sprk_stageid"] = Guid.NewGuid(); // Planned, active or closed: the reader below knows no stage

        var type = european ? TypeCase.Validation : TypeCase.Phase;
        var reader = Reader(type, european ? ParentCase.EuropeanWithDate : ParentCase.PctWithDate);
        var result = await IpInternationalFilingDateRule.CheckCreateAsync(
            new IpRuleRow("sprk_ipright", values), (t, i, c, ct) => reader(t, i, c, ct), CancellationToken.None);

        result.Refusal!.Code.Should().Be(code);
    }

    /// <summary>A parent that was opened without a date is asked of the application: one stored there, no answer and no reader are never "none recorded".</summary>
    [Theory]
    [InlineData("none", "admit")]
    [InlineData("stored", "undecided")]
    [InlineData("not read", "undecided")]
    [InlineData("no reader", "undecided")]
    public async Task ACreate_UnderAParentWithoutADateInTheCallersRead_GoesByWhetherOneIsStored(string application, string expected)
    {
        foreach (var (type, parent) in new[] { (TypeCase.Phase, ParentCase.PctWithoutDate), (TypeCase.Validation, ParentCase.EuropeanWithoutDate) })
        {
            var reader = Reader(type, parent);
            var asked = new List<Guid>();
            var row = new IpRuleRow("sprk_ipright", new Dictionary<string, object?> { ["sprk_filingtypeid"] = TypeId(type), ["sprk_parentrightid"] = ParentId })
            {
                StoredFilingDate = application == "no reader" ? null : (id, _) =>
                {
                    asked.Add(id);
                    return Task.FromResult<(long, DateOnly?)?>(application switch { "none" => (1, null), "stored" => (1, Recorded), _ => null });
                },
            };

            var result = await IpInternationalFilingDateRule.CheckCreateAsync(row, (t, i, c, ct) => reader(t, i, c, ct), CancellationToken.None);

            (result.Refusal is null ? "admit" : result.Refusal.IsUndecided ? "undecided" : result.Refusal.Code).Should().Be(expected);
            result.AdditionalColumns.Should().BeEmpty("what is stored is never used");
            asked.Should().Equal(application == "no reader" ? [] : new[] { ParentId });
        }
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
