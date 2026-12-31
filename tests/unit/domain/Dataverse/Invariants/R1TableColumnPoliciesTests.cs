using System.Collections.Frozen;
using FluentAssertions;
using Spaarke.Dataverse.Invariants;
using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Services.RecordCreation;
using Sprk.Bff.Api.Services.Rules.Execution;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Dataverse.Invariants;

/// <summary>
/// The R1 tables' row-1 policies (<see cref="RecordColumnSets.R1TableColumnPolicies"/>, data-onboarding task 015 step 4a), the
/// shared sets they were moved from the BFF, and the registered entries (<see cref="RecordInvariants"/>).
/// </summary>
/// <remarks>
/// <para><b>Edits go to the owner.</b> Each <c>RecordTableRule</c> of the 6 tables is pinned equal to its policy, so an edit on
/// either side fails here until the other side follows. <c>RecordTableRules</c> is field-mapping-r1's; the event writer-only set is
/// rules-engine-r1's; the communication access column is uac-r2's.</para>
/// <para>Pure data, no I/O: <c>tests/unit/domain/**</c> (ADR-038 §2 path 6).</para>
/// </remarks>
public class R1TableColumnPoliciesTests
{
    private static readonly string[] R1Tables =
        ["contact", "sprk_matter", "sprk_project", "sprk_event", "sprk_communication", "sprk_document"];

    /// <summary>Slice 4c: the R1 tables with contract row 9 (search-indexed) and row 10 (a record number).</summary>
    private static readonly string[] RowNineTables = ["sprk_document", "sprk_event", "sprk_matter", "sprk_project"];

    private static readonly string[] RowTenTables = ["sprk_event", "sprk_matter", "sprk_project"];

    /// <summary>Slice 4d-1: the R1 tables with contract rows NEW-7 (type-only pair) and NEW-8 (regarding record URL).</summary>
    private static readonly string[] RegardingPairTables = ["sprk_communication", "sprk_event", "sprk_project"];

    /// <summary>Slice 4d-2: the R1 tables with contract row 4 (the core ancestor stamp): a derivation and a check each.</summary>
    private static readonly string[] CoreAncestorTables = ["sprk_communication", "sprk_event"];

    /// <summary>Slice 4d-3: the R1 tables with contract row 7 (the inherited Access Permission): a derivation and a check each.</summary>
    private static readonly string[] InheritingTables = ["sprk_communication", "sprk_document", "sprk_event"];

    /// <summary>Slice 4e: the R1 tables with a lookup that decides their owner.</summary>
    private static readonly string[] OwnedByParentTables = ["contact", "sprk_communication", "sprk_document", "sprk_event"];

    /// <summary>Rows 1 and 2 and the column supply on every R1 table, row 9 on four, row 10 on three, rows NEW-7 and NEW-8 on
    /// three, row 4's two entries on two, the private message rule on the communication, row 7's two entries on three,
    /// the email document rule on the document, slice 4e's rules: two on the tables with an ownership lookup, one on the project,
    /// and four on every table, and row 3's two entries on the three tables that are filed.</summary>
    private static readonly int EntryCount =
        (3 * R1Tables.Length) + RowNineTables.Length + RowTenTables.Length + (2 * RegardingPairTables.Length)
        + (2 * CoreAncestorTables.Length) + 1 + (2 * InheritingTables.Length) + 1
        + (2 * OwnedByParentTables.Length) + 1 + (4 * R1Tables.Length)
        + (2 * InheritingTables.Length);

    [Fact]
    public void ThePolicies_AreTheSixR1Tables_FrozenAndInAnyCase()
    {
        var policies = RecordColumnSets.R1TableColumnPolicies;
        policies.Keys.Should().BeEquivalentTo(R1Tables);
        policies.Should().BeAssignableTo<FrozenDictionary<string, TableColumnPolicy>>();
        policies.ContainsKey("SPRK_Matter").Should().BeTrue();
    }

    [Theory]
    [InlineData("contact")]
    [InlineData("sprk_matter")]
    [InlineData("sprk_project")]
    [InlineData("sprk_event")]
    [InlineData("sprk_communication")]
    [InlineData("sprk_document")]
    public void EachRecordTableRule_EqualsItsPolicy(string table)
    {
        var rule = RecordTableRules.Get(table);
        var policy = RecordColumnSets.R1TableColumnPolicies[table];

        policy.TableOwnedColumns.Should().BeEquivalentTo(rule.TableServerOwnedColumns, "{0}'s table-owned columns", table);
        policy.AutonumberColumn.Should().Be(rule.AutonumberColumn, "{0}'s autonumber column", table);
        policy.WriterOnlyColumns.Should().BeEquivalentTo(rule.WriterOnlyColumns, "{0}'s writer-only columns", table);
    }

    [Fact]
    public void TheOrganization_HasARuleButNoPolicyYet_SoTheRegistryLeavesItUnregistered()
    {
        // Q-F5: the organization has its RecordTableRule. Its policy, pinned to that rule like the others, comes with its entry in
        // RecordInvariants (task 015); until then no load writes the table.
        RecordTableRules.Find("sprk_organization").Should().NotBeNull("the organization has its RecordTableRule (Q-F5)");
        RecordColumnSets.R1TableColumnPolicies.ContainsKey("sprk_organization").Should().BeFalse();
        RecordInvariants.Entries.Should().NotContain(e => string.Equals(e.TableLogicalName, "sprk_organization", StringComparison.OrdinalIgnoreCase));
        new RecordInvariantRegistry(RecordInvariants.Entries, []).GetTableAdmission("sprk_organization")
            .Should().Be(RecordTableAdmission.Unregistered);
    }

    [Fact]
    public void TheEventRule_HoldsTheSharedWriterOnlySet_AndTheMonitoringFlag() =>
        // EventWriterOnlyColumnsRefusalOnlyGuardTests pins that the rule names the shared set, so this is not a copy of it.
        RecordTableRules.Get("sprk_event").WriterOnlyColumns.Should().BeEquivalentTo(
            [.. RecordColumnSets.EventWriterOnlyColumns, RecordColumnSets.MonitoringFlagColumn]);

    [Fact]
    public void TheEventWriterOnlySet_EqualsEngineEventColumns() =>
        StampSetDifferences(RecordColumnSets.EventWriterOnlyColumns, EngineEventColumns.WriterOnly)
            .Should().BeEmpty("a stamp added on either side only is a drift (rules-engine-r1 owns EngineEventColumns.WriterOnly)");

    [Fact]
    public void TheStampSetComparison_MustFire_OnAnExtraMember_AMissingMember_AndAWrongComparer()
    {
        var original = EngineEventColumns.WriterOnly;

        StampSetDifferences(original.Append("sprk_newstamp").ToFrozenSet(StringComparer.OrdinalIgnoreCase), original)
            .Should().Contain(d => d.Contains("sprk_newstamp") && d.StartsWith("extra"), "a member only the shared set has");
        StampSetDifferences(original.Skip(1).ToFrozenSet(StringComparer.OrdinalIgnoreCase), original)
            .Should().Contain(d => d.StartsWith("missing"), "a member only the engine list has");
        StampSetDifferences(original.ToFrozenSet(StringComparer.Ordinal), original)
            .Should().Contain("comparer");
        StampSetDifferences(original.ToFrozenSet(StringComparer.OrdinalIgnoreCase), original)
            .Should().BeEmpty("the same members, count and comparer do not fire");
        StampSetDifferences(original.ToFrozenSet(StringComparer.OrdinalIgnoreCase), [.. original, original[0]])
            .Should().Contain("count", "the engine list holding a duplicate is not the set");
    }

    /// <summary>What differs between the shared writer-only set and the engine's list: comparer, count, and members either side lacks.</summary>
    private static string[] StampSetDifferences(IReadOnlySet<string> shared, IReadOnlyList<string> engine)
    {
        var differences = new List<string>();
        if (shared is not FrozenSet<string> frozen || !ReferenceEquals(frozen.Comparer, StringComparer.OrdinalIgnoreCase))
            differences.Add("comparer");
        if (shared.Count != engine.Count)
            differences.Add("count");
        differences.AddRange(engine.Where(e => !shared.Contains(e)).Select(e => "missing " + e));
        differences.AddRange(shared.Where(s => !engine.Contains(s, StringComparer.OrdinalIgnoreCase)).Select(s => "extra " + s));
        return [.. differences];
    }

    [Fact]
    public void TheCommunicationAccessRecordColumn_EqualsAccessInheritances() =>
        RecordColumnSets.CommunicationAccessRecordColumn.Should().Be(AccessInheritance.Column);

    [Fact]
    public void TheEntries_AreRowsOneAndTwoPerR1Table_ThenRowsNineTenNewSevenAndNewEightWhereTheTableHasThem()
    {
        // Slice 4b commit 4: per table (ordinal order), row 1 at 200 then row 2 at 210. Slice 4c: then row 9 at 220 on the four
        // search-indexed tables, and row 10 at 230 on the three number tables. Slice 4d-1: then row NEW-7 at 240 and row NEW-8 at
        // 250 on the three regarding-pair tables.
        var entries = RecordInvariants.Entries;
        entries.Should().HaveCount(EntryCount);
        var expected = new List<(string, int, string)>();
        foreach (var table in R1Tables.Order(StringComparer.Ordinal))
        {
            if (table == "sprk_document")
                expected.Add((table, EmailDocumentLinkCheck.Order, EmailDocumentLinkCheck.InvariantName));
            expected.Add((table, ServerOwnedColumnsCheck.Order, ServerOwnedColumnsCheck.InvariantName));
            if (OwnedByParentTables.Contains(table))
                expected.Add((table, ParentByIdCheck.Order, ParentByIdCheck.InvariantName));
            expected.Add((table, UnchangedSinceLoadCheck.Order, UnchangedSinceLoadCheck.InvariantName));
            if (OwnedByParentTables.Contains(table))
                expected.Add((table, FilingNotMovedCheck.Order, FilingNotMovedCheck.InvariantName));
            expected.Add((table, AccessColumnsCheck.Order, AccessColumnsCheck.InvariantName));
            expected.Add((table, ColumnSupplyCheck.Order, ColumnSupplyCheck.InvariantName));
            if (RowNineTables.Contains(table))
                expected.Add((table, SearchIndexColumnsCheck.Order, SearchIndexColumnsCheck.InvariantName));
            if (RowTenTables.Contains(table))
                expected.Add((table, RecordNumberCheck.Order, RecordNumberCheck.InvariantName));
            if (RegardingPairTables.Contains(table))
            {
                expected.Add((table, TypeOnlyRegardingPairCheck.Order, TypeOnlyRegardingPairCheck.InvariantName));
                expected.Add((table, RegardingRecordUrlCheck.Order, RegardingRecordUrlCheck.InvariantName));
            }

            if (CoreAncestorTables.Contains(table))
            {
                expected.Add((table, CoreAncestorStampDerivation.Order, CoreAncestorStampCheck.InvariantName));
                expected.Add((table, CoreAncestorStampCheck.Order, CoreAncestorStampCheck.InvariantName));
            }

            if (table == "sprk_communication")
                expected.Add((table, PrivateMessageNeverFiledCheck.Order, PrivateMessageNeverFiledCheck.InvariantName));

            expected.Add((table, SecureSinglePathCheck.Order, SecureSinglePathCheck.InvariantName));
            if (table == "sprk_project")
                expected.Add((table, ProjectPairCheck.Order, ProjectPairCheck.InvariantName));
            if (InheritingTables.Contains(table))
            {
                expected.Add((table, InheritedAccessPermissionDerivation.Order, InheritedAccessPermissionCheck.InvariantName));
                expected.Add((table, InheritedAccessPermissionCheck.Order, InheritedAccessPermissionCheck.InvariantName));
                expected.Add((table, FieldMappingFromFilingParentDerivation.Order, FieldMappingFromFilingParentCheck.InvariantName));
            }

            expected.Add((table, OwnerCheck.Order, OwnerCheck.InvariantName));
            expected.Add((table, OwnerScopeCheck.Order, OwnerScopeCheck.InvariantName));
            if (InheritingTables.Contains(table)) // slice 4d-4: row 3 on the tables that are filed, and on no matter, project or contact
                expected.Add((table, FieldMappingFromFilingParentCheck.Order, FieldMappingFromFilingParentCheck.InvariantName));
        }

        entries.Select(e => (e.TableLogicalName, e.Order, e.Invariant.Name)).Should().Equal(expected);
        entries.Where(e => e.Kind == InvariantKind.Derivation).Select(e => (e.TableLogicalName, e.Invariant.GetType())).Should().BeEquivalentTo(
            CoreAncestorTables.Select(t => (t, typeof(CoreAncestorStampDerivation)))
                .Concat(InheritingTables.Select(t => (t, typeof(InheritedAccessPermissionDerivation))))
                .Concat(InheritingTables.Select(t => (t, typeof(FieldMappingFromFilingParentDerivation)))));
        (FieldMappingFromFilingParentDerivation.Order, FieldMappingFromFilingParentCheck.Order).Should().Be((290, 320));
        (ParentByIdCheck.Order, UnchangedSinceLoadCheck.Order, FilingNotMovedCheck.Order).Should().Be((205, 207, 209));
        (SecureSinglePathCheck.Order, ProjectPairCheck.Order, OwnerCheck.Order, OwnerScopeCheck.Order).Should().Be((275, 276, 300, 310));
        OwnedByParentTables.Should().BeEquivalentTo(OwnershipLookups.ByTable.Where(t => t.Value.Count > 0).Select(t => t.Key));
        OwnershipLookups.ByTable.Keys.Should().BeEquivalentTo(R1Tables);
        InheritingTables.Should().BeEquivalentTo(RecordFilingLookups.ByTable.Keys);
        CoreAncestorTables.Should().BeEquivalentTo(RecordColumnSets.R1CoreAncestorColumns.Keys);
        entries.Where(e => e.Order == ServerOwnedColumnsCheck.Order).Should().AllSatisfy(e => e.Invariant.Should().BeOfType<ServerOwnedColumnsCheck>());
        entries.Where(e => e.Order == AccessColumnsCheck.Order).Should().AllSatisfy(e => e.Invariant.Should().BeOfType<AccessColumnsCheck>());
        entries.Where(e => e.Order == SearchIndexColumnsCheck.Order).Should().AllSatisfy(e => e.Invariant.Should().BeOfType<SearchIndexColumnsCheck>());
        entries.Where(e => e.Order == RecordNumberCheck.Order).Should().AllSatisfy(e => e.Invariant.Should().BeOfType<RecordNumberCheck>());
        AccessColumnsCheck.InvariantName.Should().Be("AccessColumnsServerOnly");
        AccessColumnsCheck.Order.Should().Be(210);
        SearchIndexColumnsCheck.Order.Should().Be(220);
        RecordNumberCheck.Order.Should().Be(230);
        entries.Where(e => e.Order == TypeOnlyRegardingPairCheck.Order).Should().AllSatisfy(e => e.Invariant.Should().BeOfType<TypeOnlyRegardingPairCheck>());
        entries.Where(e => e.Order == RegardingRecordUrlCheck.Order).Should().AllSatisfy(e => e.Invariant.Should().BeOfType<RegardingRecordUrlCheck>());
        TypeOnlyRegardingPairCheck.Order.Should().Be(240);
        RegardingRecordUrlCheck.Order.Should().Be(250);
        RegardingPairTables.Should().BeEquivalentTo(RecordColumnSets.R1RegardingPairTables);
        RegardingPairTables.Should().BeEquivalentTo(RecordColumnSets.R1RegardingRecordUrlTables);
        RowNineTables.Should().BeEquivalentTo(RecordColumnSets.R1SearchIndexedTables);
        RowTenTables.Should().BeEquivalentTo(RecordColumnSets.R1RecordNumberPrefixes.Keys);
    }

    [Fact]
    public void TheEntries_CannotBeCastBackToAMutableList()
    {
        // uac-r2 condition iv: no caller can add, remove or replace a registered invariant through a downcast.
        var entries = RecordInvariants.Entries;
        var extra = new InvariantEntry("sprk_matter", 1, new ServerOwnedColumnsCheck("sprk_matter", TableColumnPolicy.None));

        entries.Should().NotBeAssignableTo<List<InvariantEntry>>();
        entries.Should().NotBeAssignableTo<InvariantEntry[]>();
        if (entries is IList<InvariantEntry> list)
        {
            list.IsReadOnly.Should().BeTrue();
            var add = () => list.Add(extra);
            add.Should().Throw<NotSupportedException>();
            var replace = () => list[0] = extra;
            replace.Should().Throw<NotSupportedException>();
        }

        if (entries is System.Collections.IList untyped)
        {
            var add = () => untyped.Add(extra);
            add.Should().Throw<NotSupportedException>();
        }

        entries.Should().HaveCount(EntryCount, "nothing was added");
    }

    [Fact]
    public void ThePolicies_HoldFrozenSets_EvenWhenBuiltFromAHashSet_AndKeepItsComparer()
    {
        // uac-r2 condition iv: a policy's sets are frozen; one built from a hash set (the BFF's RecordTableRule) keeps its comparer.
        foreach (var policy in RecordColumnSets.R1TableColumnPolicies.Values)
        {
            policy.TableOwnedColumns.Should().BeAssignableTo<FrozenSet<string>>();
            policy.WriterOnlyColumns.Should().BeAssignableTo<FrozenSet<string>>();
        }

        var source = new HashSet<string>(["sprk_a"], StringComparer.OrdinalIgnoreCase);
        var built = new TableColumnPolicy(source, null, new HashSet<string>(["sprk_b"], StringComparer.Ordinal));
        source.Add("sprk_later");

        built.TableOwnedColumns.Should().BeEquivalentTo(["sprk_a"], "a later change to the source set does not reach the policy");
        built.TableOwnedColumns.Contains("SPRK_A").Should().BeTrue("the hash set's case-insensitive comparer is kept");
        built.WriterOnlyColumns.Contains("SPRK_B").Should().BeFalse("the hash set's ordinal comparer is kept");
        var unknown = () => new TableColumnPolicy(new SortedSet<string>(["sprk_a"]), null, FrozenSet<string>.Empty);
        unknown.Should().Throw<ArgumentException>("a set whose comparer cannot be read is refused, not copied in a guessed one");
    }

    [Fact]
    public void EveryRecordTableRule_BuildsItsRowOnePolicy_SoTheBffsStepTwoNeverThrows()
    {
        // uac-r2 pass 2 item 5: TableColumnPolicy refuses a set whose comparer it cannot read (not a frozen, hash or immutable
        // hash set). The BFF builds one from every rule it asks step 2 for (RecordCreationService.ColumnPolicyOf), so every
        // registered rule must hold readable sets, or a create of that table would throw instead of being decided.
        RecordTableRules.All.Should().NotBeEmpty();
        foreach (var rule in RecordTableRules.All)
        {
            var build = () => new TableColumnPolicy(rule.TableServerOwnedColumns, rule.AutonumberColumn, rule.WriterOnlyColumns);
            build.Should().NotThrow("{0}'s sets must be frozen, hash or immutable hash sets", rule.Table);

            var ask = () => RecordCreationService.CallerBlockedColumnRefusal(rule, rule.Table, ["sprk_name"]);
            ask.Should().NotThrow("the BFF's step 2 builds {0}'s policy through ColumnPolicyOf", rule.Table);
        }
    }

    [Fact]
    public void TheRegistry_OverTheEntries_KnowsExactlyTheR1Tables_AndAdmitsNoneBeforeItsLastRow()
    {
        var registry = new RecordInvariantRegistry(RecordInvariants.Entries, []);
        foreach (var table in R1Tables)
            registry.GetTableAdmission(table.ToUpperInvariant()).Should().Be(RecordTableAdmission.RulesIncomplete, "{0} waits for its remaining contract rows", table);
        registry.GetTableAdmission("sprk_invoice").Should().Be(RecordTableAdmission.Unregistered);
        registry.GetTableAdmission("sprk_organization").Should().Be(RecordTableAdmission.Unregistered, "no rule yet (Q-F5)");
    }

    /// <summary>
    /// The contract §4 rows a table still needs before a load may write it: row 11, what a person's create defaults. Row 3, the field
    /// mapping from the filing parent, is registered (slice 4d-4); a matter and a project have no filing parent on this path. A table
    /// leaves <see cref="RecordInvariants.ClosedToLoads"/> only with its line here empty and the fact loaders and the owner answers'
    /// route in, for which the contact and the document still wait.
    /// </summary>
    private static readonly Dictionary<string, string[]> RowsStillNeeded = new(StringComparer.Ordinal)
    {
        ["contact"] = [],
        ["sprk_matter"] = ["row 11"],
        ["sprk_project"] = ["row 11"],
        ["sprk_event"] = ["row 11"],
        ["sprk_communication"] = ["row 11"],
        ["sprk_document"] = [],
    };

    [Fact]
    public void EveryTable_IsClosed_WhileARowItNeedsIsNotRegistered()
    {
        RowsStillNeeded.Keys.Should().BeEquivalentTo(R1Tables);
        RecordInvariants.ClosedToLoads.Should().BeEquivalentTo(R1Tables, "slice 4d-4 opens no table");
        foreach (var (table, rows) in RowsStillNeeded)
        {
            if (rows.Length > 0)
                RecordInvariants.ClosedToLoads.Should().Contain(table, "it still needs {0}", string.Join(" and ", rows));
        }
    }
}
