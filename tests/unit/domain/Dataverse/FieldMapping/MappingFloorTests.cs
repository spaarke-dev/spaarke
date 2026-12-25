using System.Reflection;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Spaarke.Dataverse.FieldMapping;
using Spaarke.Dataverse.Invariants;
using Sprk.Bff.Api.Services.Ai.Membership;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.RecordCreation;
using Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Dataverse.FieldMapping;

/// <summary>
/// data-onboarding task 015 slice 4d-4: the shared member's fixed floor (<see cref="MappingFloor"/>) against what Repair leaves out,
/// per onboarding table and column by column. The two are EQUAL but for the access-conferring registry columns, which are the
/// caller's to add (<c>RecordCreationService.ColumnsRepairNeverMaps</c>); an email document's record links depend on the row and are
/// not in the fixed set.
/// </summary>
public class MappingFloorTests
{
    private readonly RepairWorld _world = new();

    public static TheoryData<string> R1Tables() => new(RecordInvariants.ClosedToLoads.Order(StringComparer.Ordinal));

    /// <summary>Every table with record rules that is not an onboarding table.</summary>
    public static TheoryData<string> OtherTables() => new(
        RecordOwnershipResolver.OwnershipParentEntities.Concat(["sprk_communicationthread", "sprk_signal", "sprk_invoicesubmission"])
            .Where(t => RecordTableRules.Find(t) is not null && !RecordInvariants.ClosedToLoads.Contains(t))
            .Order(StringComparer.Ordinal));

    [Fact]
    public void TheOnboardingTables_AreTheSix() =>
        RecordInvariants.ClosedToLoads.Should().BeEquivalentTo(
            "contact", "sprk_matter", "sprk_project", "sprk_event", "sprk_communication", "sprk_document");

    [Theory]
    [MemberData(nameof(R1Tables))]
    public void TheFloor_EqualsWhatRepairLeavesOut_LessTheConferringColumns(string table)
    {
        var expected = LeftOutByRepair(table);
        var universe = Universe(table);
        universe.Should().HaveCountGreaterThan(150, "premise: the comparison covers every known column and ordinary ones");

        universe.Where(c => MappingFloor.Holds(table, c)).Should().BeEquivalentTo(universe.Where(expected.Contains));
        universe.Where(c => !expected.Contains(c)).Should().Contain(["sprk_clientname", "statecode"], "premise: ordinary columns may be filled");
    }

    [Theory]
    [MemberData(nameof(R1Tables))]
    public void TheFloor_HoldsEveryColumnTheCreateProtects(string table)
    {
        RecordCreationService.ProtectedFromMapping(table, RecordTableRules.Get(table), serverSetLookupColumns: null)
            .Where(c => MappingFloor.ProtectedReason(table, c) is null).Should().BeEmpty();
    }

    [Theory]
    [MemberData(nameof(OtherTables))]
    public void OnAnotherTable_TheFloor_HoldsNothingRepairMayFill(string table)
    {
        var expected = LeftOutByRepair(table);

        Universe(table).Where(c => MappingFloor.Holds(table, c) && !expected.Contains(c)).Should().BeEmpty();
        MappingFloor.Holds(table, "ownerid").Should().BeTrue();
        MappingFloor.Holds(table, "sprk_issecure").Should().BeTrue();
        MappingFloor.Holds(table, "sprk_regardingrecordid").Should().BeTrue();
    }

    /// <summary>What Repair hands the engine as protected, unchanged on every table: the floor adds no column to it, so no engine
    /// warning is new.</summary>
    [Theory]
    [MemberData(nameof(R1Tables))]
    [MemberData(nameof(OtherTables))]
    public void TheEnginesProtectedColumns_AreRepairsOwn(string table)
    {
        var rule = RecordTableRules.Get(table);
        var passed = new HashSet<string>(RecordCreationService.ProtectedFromMapping(table, rule, null), StringComparer.OrdinalIgnoreCase);
        passed.UnionWith(_world.ColumnsRepairNeverMaps(table).Keys);
        passed.UnionWith(CreateTimeFieldMapping.RegardingPairAndResolverColumns);
        if (rule.SearchIndexed)
            passed.UnionWith(RecordColumnSets.SearchIndexColumns);

        Universe(table).Where(c => MappingFloor.ProtectedReason(table, c) is not null && !passed.Contains(c)).Should().BeEmpty();
    }

    [Theory]
    [MemberData(nameof(R1Tables))]
    public void ACallerThatAddsOnlyTheConferringColumns_GetsNoFloorColumn_AndCannotTakeOneOut(string table)
    {
        var columns = LeftOutByRepair(table).Where(c => c == c.ToLowerInvariant()).Order(StringComparer.Ordinal).ToArray();
        var rules = columns.Append("sprk_clientname").Select((c, i) => new FieldMappingRuleEntity
        {
            Id = Guid.NewGuid(),
            Name = c,
            SourceField = "name",
            TargetField = c,
            TargetFieldType = CreateTimeFieldMapping.FieldTypeText,
            MappingType = CreateTimeFieldMapping.MappingTypeCopy,
            ExecutionOrder = i,
            IsActive = true,
        }).ToList();

        var result = FilingParentMapping.PlanFill(
            new FilingParentMappingInput
            {
                Table = table,
                Row = new Entity(table, Guid.NewGuid()),
                SourceTable = "sprk_invoice",
                Source = new Entity("sprk_invoice", Guid.NewGuid()) { ["name"] = "Alpha" },
                Rules = rules,
                SourceColumns = Metadata(["name"]),
                TargetColumns = Metadata(columns.Append("sprk_clientname")),
                Operation = MappedValueOperation.Create,
                AlsoNeverFill = ConferringColumns.Added.MissingFrom(table, []).ToDictionary(c => c, _ => "caller.gives_access"),
                Conferring = ConferringColumns.Added, // no floor column is among them: the floor alone answers for the rest
                AlsoRefused = new Dictionary<string, string>(),
                AlsoFilingColumns = new HashSet<string>(),
                IsEmailDocument = false,
                CopyDecision = MappingSourceCopyDecision.Allowed,
                SourceAccess = MappingSourceAccess.NoColumn,
                RowIsRestricted = false,
            },
            [], NullLogger.Instance);

        result.Fill.Keys.Should().Equal("sprk_clientname");
    }

    /// <summary>uac-r2 condition 4.7: on every table Repair maps, by its own rules, the columns it says it added are all there. The
    /// member stops otherwise, and Repair would map nothing into that table.</summary>
    [Fact]
    public void OnEveryTableRepairMaps_ItNamesEveryColumnTheMemberAsksFor()
    {
        var mapped = RecordTableRules.All.Where(r => r.MappingApplies).Select(r => r.Table).ToArray();

        mapped.Should().Contain(RecordColumnSets.AccessConferringColumns.Keys, "premise: every table of the list is one Repair maps");
        foreach (var table in mapped)
        {
            ConferringColumns.Added.MissingFrom(table, []).Should().Equal(
                MembershipOptionsDefaults.CanonicalAccessConferringRegistry.TryGetValue(table, out var listed) ? listed.Select(c => c.Field) : [],
                $"{table}: the member asks for the registry's columns");
            ConferringColumns.Added.MissingFrom(table, _world.ColumnsRepairNeverMaps(table).Keys).Should().BeEmpty(table);
        }
    }

    /// <summary>The shared filing lists are the BFF's, on every onboarding table (<see cref="FilingParentMapping.WouldFileTheRow"/>).</summary>
    [Theory]
    [MemberData(nameof(R1Tables))]
    public void TheSharedFilingColumns_AreTheBffsFilingLookups(string table)
    {
        var universe = Universe(table);
        bool Stamp(string c) => CoreAncestorTaxonomy.CoreAncestorLookups.Any(l => l.LookupAttribute.Equals(c, StringComparison.OrdinalIgnoreCase));
        // A project's regarding pair files it too; the floor holds the pair on every table, so it never reaches this question.
        bool Pair(string c) => MappingFloor.ProtectedReason(table, c) == FieldMappingReason.ValueWouldRefilePair;

        universe.Where(c => FilingParentMapping.WouldFileTheRow(table, c, "x", isFilingColumn: false))
            .Should().BeEquivalentTo(universe.Where(c => (RecordCreationService.IsFilingLookup(table, c) && !Pair(c)) || Stamp(c)));
    }

    // ───────────────────────────── the two sides ─────────────────────────────

    private HashSet<string> LeftOutByRepair(string table)
    {
        var rule = RecordTableRules.Get(table);
        var left = new HashSet<string>(RecordCreationService.ProtectedFromMapping(table, rule, null), StringComparer.OrdinalIgnoreCase);
        left.UnionWith(_world.ColumnsRepairNeverMaps(table)
            .Where(c => c.Value != RecordRepairReason.MappedValueAssignsAccess).Select(c => c.Key));
        left.UnionWith(CreateTimeFieldMapping.RegardingPairAndResolverColumns); // refused by the engine for every caller
        if (rule.SearchIndexed)
            left.UnionWith(RecordColumnSets.SearchIndexColumns);
        left.UnionWith(Universe(table).Where(c => InheritedAccessPermission.RefuseAppOnlyWrite(table, [c]) is not null));
        return left;
    }

    /// <summary>Every column the shared lists, the BFF's access columns, the table's rules and the access-conferring registry name,
    /// its filing lookups, and ordinary columns.</summary>
    private string[] Universe(string table)
    {
        var shared = typeof(RecordColumnSets).GetFields(BindingFlags.Public | BindingFlags.Static)
            .Select(f => f.GetValue(null))
            .SelectMany(v => v switch
            {
                string name => [name],
                IEnumerable<string> names => names,
                _ => Enumerable.Empty<string>(),
            })
            .Concat(RecordColumnSets.R1TableColumnPolicies.Values.SelectMany(p =>
                p.TableOwnedColumns.Concat(p.WriterOnlyColumns).Append(p.AutonumberColumn ?? "statecode")))
            .Concat(RecordColumnSets.BffOwnedCommunicationColumns.Values.SelectMany(c => c))
            .Concat(RecordColumnSets.DisplayCopyColumns.Values.SelectMany(c => c));
        return shared
            .Concat(InheritedAccessPermission.AccessColumns.Values.SelectMany(c => c))
            .Concat(RecordCreationService.ProtectedFromMapping(table, RecordTableRules.Get(table), null))
            .Concat(_world.ColumnsRepairNeverMaps(table).Keys)
            .Concat(MembershipOptionsDefaults.CanonicalAccessConferringRegistry.Values.SelectMany(c => c).Select(c => c.Field))
            .Concat(CreateTimeFieldMapping.RegardingPairAndResolverColumns)
            .Concat(DocumentLinkFields.LogicalNames)
            .Concat(RecordFilingLookups.ByTable.Values.Concat(OwnershipLookups.ByTable.Values).SelectMany(l => l).Select(l => l.Column))
            .Concat(["sprk_currentversionid", "sprk_clientname", "statecode", "statuscode", "sprk_description", "sprk_practicearea", "name",
                "SPRK_IsSecure", "OwnerId"])
            .Select(c => c.Trim())
            .Where(c => c.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
    }

    private static Dictionary<string, ColumnMetadata> Metadata(IEnumerable<string> columns) =>
        columns.ToDictionary(c => c, c => new ColumnMetadata(c, "String", true, false, null, IsValidForCreate: true), StringComparer.OrdinalIgnoreCase);
}
