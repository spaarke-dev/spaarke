using System.Collections.Frozen;
using System.Globalization;
using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse.Bulk;
using Spaarke.Dataverse.Invariants;
using Sprk.Onboarding.Job.Registry;
using Xunit;

namespace Sprk.Onboarding.Job.Tests.Registry;

/// <summary>
/// Task 030 (spec FR-11): every table descriptor agrees with the table's metadata in the solution source, and names no column the bulk
/// path refuses. Both rules are pure functions over a descriptor, so the negative cases feed them a changed one.
/// </summary>
public class TableDescriptorMetadataTests
{
    /// <summary>The document column that says its file was not loaded. The job sets it on every document, so no source supplies it.</summary>
    private const string ContentNotMigratedColumn = "sprk_contentnotmigrated";

    /// <summary>
    /// The columns of a platform table that a descriptor may use though the solution source does not hold them. The export of a platform
    /// table carries only the columns we added to it, so its own columns cannot be checked there; this list is closed and named.
    /// </summary>
    private static readonly Dictionary<string, string[]> PlatformColumns = new(StringComparer.Ordinal)
    {
        ["contact"] =
        [
            "firstname", "lastname", "jobtitle", "emailaddress1", "telephone1", "mobilephone",
            "address1_line1", "address1_line2", "address1_city", "address1_stateorprovince", "address1_postalcode", "address1_country",
        ],
    };

    private static readonly TableDescriptorRegistry Descriptors = new(TableDescriptorFile.Embedded(), RecordInvariants.Entries);

    public static IEnumerable<object[]> Tables => Descriptors.Tables.Select(table => new object[] { table });

    private static TableDescriptor Descriptor(string table) => Descriptors.Find(table)!;

    [Theory]
    [MemberData(nameof(Tables))]
    public void Descriptor_AgreesWithTheSolution(string table) =>
        Disagreements(Descriptor(table), SolutionSource.Table(table)).Should().BeEmpty();

    [Theory]
    [MemberData(nameof(Tables))]
    public void Descriptor_NamesNoColumnTheBulkPathRefuses(string table) => Refused(Descriptor(table)).Should().BeEmpty();

    [Theory]
    [InlineData("sprk_nosuchcolumn")] // not in the table
    [InlineData("sprk_accesspermission")] // field-secured
    [InlineData("statecode")] // not set at create
    [InlineData("sprk_mattertype")] // a lookup, which belongs under parentLookups
    public void Descriptor_WithAColumnThatDoesNotFit_IsReportedByTableAndColumn(string column)
    {
        var matter = Descriptor("sprk_matter");

        var found = Disagreements(matter with { Columns = [.. matter.Columns, column] }, SolutionSource.Table("sprk_matter"));

        found.Should().ContainSingle().Which.Should().StartWith($"sprk_matter.{column}:");
    }

    [Theory]
    [InlineData("contact", "middlename")] // a platform column that is not on the list
    [InlineData("sprk_matter", "firstname")] // a platform column of another table
    public void Descriptor_WithAPlatformColumnOutsideTheClosedList_IsReported(string table, string column)
    {
        var descriptor = Descriptor(table);

        Disagreements(descriptor with { Columns = [.. descriptor.Columns, column] }, SolutionSource.Table(table))
            .Should().ContainSingle().Which.Should().StartWith($"{table}.{column}:");
    }

    public static TheoryData<string, Func<ParentLookup, ParentLookup>> ChangedLookups => new()
    {
        { "sprk_nosuchlookup", l => l with { Column = "sprk_nosuchlookup" } },
        { "sprk_mattername", l => l with { Column = "sprk_mattername" } },
        { "sprk_mattertype", l => l with { TargetTable = "sprk_practicearea_ref", TargetEntitySet = "sprk_practicearea_refs" } },
        { "sprk_mattertype", l => l with { NavigationProperty = "sprk_mattertype" } },
        { "sprk_mattertype", l => l with { TargetEntitySet = "sprk_mattertypes" } },
    };

    [Theory]
    [MemberData(nameof(ChangedLookups))]
    public void Descriptor_WithALookupThatDoesNotFit_IsReportedByTableAndColumn(string column, Func<ParentLookup, ParentLookup> change)
    {
        var matter = Descriptor("sprk_matter");
        var lookups = matter.ParentLookups.Select(l => l.Column == "sprk_mattertype" ? change(l) : l).ToList();
        lookups.Should().NotEqual(matter.ParentLookups);

        Disagreements(matter with { ParentLookups = lookups }, SolutionSource.Table("sprk_matter"))
            .Should().ContainSingle().Which.Should().StartWith($"sprk_matter.{column}:");
    }

    public static TheoryData<string, Func<TableDescriptor, TableDescriptor>> ChangedFacts => new()
    {
        { "entity set", d => d with { EntitySet = "sprk_matter" } },
        { "primary key", d => d with { PrimaryKey = "sprk_id" } },
        { "alternate key", d => d with { AlternateKeyName = "sprk_nosuchkey" } },
        { "alternate key", d => d with { AlternateKeyName = "sprk_matternumber" } }, // a key, over another column
        { "source choice", d => d with { HasSourceChoice = true } },
        { "sprk_mattername", d => d with { TriggerPolicy = d.TriggerPolicy! with { DateColumns = ["sprk_mattername"] } } },
        { "sprk_openeddate", d => d with { TriggerPolicy = d.TriggerPolicy! with { CodeColumns = ["sprk_openeddate"] } } },
        { "sprk_billingstatus", d => d with { TriggerPolicy = d.TriggerPolicy! with { StatusColumn = "sprk_billingstatus", ActiveStatusCodes = [], InactiveStatusCodes = [] } } },
        { "status code 2", d => d with { TriggerPolicy = d.TriggerPolicy! with { ActiveStatusCodes = [2], InactiveStatusCodes = [] } } },
        { "status code 1", d => d with { TriggerPolicy = d.TriggerPolicy! with { ActiveStatusCodes = [], InactiveStatusCodes = [1] } } },
        { "status code 77", d => d with { TriggerPolicy = d.TriggerPolicy! with { ActiveStatusCodes = [77] } } },
    };

    [Theory]
    [MemberData(nameof(ChangedFacts))]
    public void Descriptor_WithAFactThatDoesNotFit_IsReported(string subject, Func<TableDescriptor, TableDescriptor> change) =>
        Disagreements(change(Descriptor("sprk_matter")), SolutionSource.Table("sprk_matter"))
            .Should().Contain(found => found.Contains(subject));

    [Fact]
    public void Descriptor_OfATableTheSolutionDoesNotHold_IsReported() =>
        Disagreements(Descriptor("sprk_matter") with { Table = "sprk_nosuchtable" }, SolutionSource.Table("sprk_nosuchtable"))
            .Should().ContainSingle().Which.Should().StartWith("sprk_nosuchtable:");

    [Fact]
    public void Solution_TableWithoutALandingColumnOrItsKey_IsReported()
    {
        var solution = SolutionSource.Table("sprk_matter")!;
        var without = solution with
        {
            Columns = solution.Columns.Where(c => c.Key != LandingColumns.SourceEtag).ToDictionary(),
            AlternateKeys = solution.AlternateKeys.ToDictionary(k => k.Key, _ => (IReadOnlyList<string>)[LandingColumns.SourceId]),
        };

        Disagreements(Descriptor("sprk_matter"), without).Should().HaveCount(2)
            .And.Contain(f => f.StartsWith($"sprk_matter.{LandingColumns.SourceEtag}:"))
            .And.Contain(f => f.Contains("alternate key"));
    }

    [Theory]
    [InlineData("sprk_matter", "sprk_mattertype", true, "it cannot be set at create.")]
    [InlineData("sprk_organization", "sprk_primarycontact1", false, "it cannot be set at update.")] // a deferred lookup is filled by an update
    public void Solution_LookupTheLoadCannotSet_IsReported(string table, string column, bool canUpdate, string reason)
    {
        var solution = SolutionSource.Table(table)!;
        var changed = solution.Columns[column] with { CanCreate = !canUpdate, CanUpdate = canUpdate };

        Disagreements(Descriptor(table), solution with { Columns = new Dictionary<string, SolutionColumn>(solution.Columns) { [column] = changed } })
            .Should().Equal($"{table}.{column}: {reason}");
    }

    [Fact] // a second target may be a person, and the descriptor would not say so
    public void Solution_LookupWithSeveralTargets_IsReported()
    {
        var solution = SolutionSource.Table("sprk_matter")!;
        var changed = solution.Lookups["sprk_billingfirm"] with { Targets = 2 };

        Disagreements(Descriptor("sprk_matter"), solution with { Lookups = new Dictionary<string, SolutionLookup>(solution.Lookups) { ["sprk_billingfirm"] = changed } })
            .Should().Equal("sprk_matter.sprk_billingfirm: it can point at several tables, and a descriptor states one.");
    }

    [Fact]
    public void Solution_SourceChoiceWithoutTheMigrationOption_IsReported()
    {
        var solution = SolutionSource.Table("sprk_event")!;
        var changed = solution.Columns[LandingColumns.Source] with { Options = new HashSet<string> { "0", "1", "2", "3", "5" } };

        Disagreements(Descriptor("sprk_event"), solution with { Columns = new Dictionary<string, SolutionColumn>(solution.Columns) { [LandingColumns.Source] = changed } })
            .Should().ContainSingle().Which.Should().StartWith($"sprk_event.{LandingColumns.Source}:");
    }

    /// <summary>A map that could fill one of these would need it among the guarded columns of the dedupe section.</summary>
    [Theory]
    [MemberData(nameof(Tables))]
    public void Descriptor_HoldsNoRegardingPair(string table) =>
        Descriptor(table).Columns.Concat(Descriptor(table).ParentLookups.Select(lookup => lookup.Column))
            .Should().NotContain([RecordColumnSets.RegardingPairIdColumn, RecordColumnSets.RegardingPairTypeColumn]);

    [Theory]
    [InlineData("sprk_matter", "sprk_containerid")]
    [InlineData("sprk_event", "sprk_rulekey")]
    [InlineData("sprk_event", "ownerid")]
    [InlineData("sprk_communication", "sprk_communicationthread")]
    [InlineData("sprk_communication", "sprk_isinternalonly")]
    [InlineData("sprk_document", "sprk_graphitemid")]
    [InlineData("sprk_document", "sprk_emailsubject")]
    [InlineData("sprk_document", "sprk_relationshiptype")]
    [InlineData("sprk_document", ContentNotMigratedColumn)]
    [InlineData("sprk_document", "sprk_searchindexname")]
    [InlineData("sprk_document", "sprk_relatedipright")]
    [InlineData("sprk_event", "sprk_regardingipright")]
    [InlineData("contact", "sprk_identityplane")]
    [InlineData("sprk_organization", "sprk_standinggrant")]
    public void Descriptor_WithAColumnTheBulkPathRefuses_IsReported(string table, string column)
    {
        var descriptor = Descriptor(table);

        Refused(descriptor with { Columns = [.. descriptor.Columns, column] }).Should().Equal(column);
    }

    /// <summary>Where <paramref name="descriptor"/> and the solution disagree: "table.column: reason", or "table: reason".</summary>
    private static List<string> Disagreements(TableDescriptor descriptor, SolutionTable? solution)
    {
        if (solution is null)
        {
            return [$"{descriptor.Table}: the solution source does not hold the table."];
        }

        var found = new List<string>();
        void Expect(bool holds, string reason, string? column = null)
        {
            if (!holds)
            {
                found.Add($"{descriptor.Table}{(column is null ? string.Empty : $".{column}")}: {reason}");
            }
        }

        Expect(descriptor.EntitySet == solution.EntitySet, $"the entity set is '{solution.EntitySet}'.");
        Expect(descriptor.PrimaryKey == (solution.PrimaryKey ?? $"{descriptor.Table}id"), "another column is the primary key.");
        Expect(
            solution.AlternateKeys.TryGetValue(descriptor.AlternateKeyName, out var key)
                && key.ToHashSet().SetEquals([LandingColumns.SourceSystem, LandingColumns.SourceId]),
            "the alternate key does not exist over the source system and the source id.");
        Expect(descriptor.HasSourceChoice == solution.Columns.ContainsKey(LandingColumns.Source), "the source choice is stated wrongly.");
        Expect(
            !descriptor.HasSourceChoice || solution.Columns.GetValueOrDefault(LandingColumns.Source) is not { } choice
                || choice.Options.Contains(LandingColumns.SourceMigrationValue.ToString(CultureInfo.InvariantCulture)),
            "the choice has no Migration option.", LandingColumns.Source);
        foreach (var landing in LandingColumns.WriterOwned.Where(c => c != LandingColumns.Source))
        {
            Expect(solution.Columns.ContainsKey(landing), "the landing column does not exist.", landing);
        }

        Expect(
            solution.Lookups.TryGetValue(LandingColumns.ImportBatch, out var batch) && batch.TargetTable == LandingColumns.ImportBatchTable,
            "it does not point at the import batch.", LandingColumns.ImportBatch);

        foreach (var name in descriptor.Columns)
        {
            var isPlatform = solution.PrimaryKey is null && PlatformColumns.GetValueOrDefault(descriptor.Table, []).Contains(name);
            if (!solution.Columns.TryGetValue(name, out var column))
            {
                Expect(isPlatform, "the column does not exist.", name);
                continue;
            }

            Expect(column.Type is not ("lookup" or "customer" or "owner"), "it is a lookup.", name);
            Expect(column.CanCreate, "it cannot be set at create.", name);
            Expect(!column.IsSecured, "it is field-secured.", name);
        }

        foreach (var lookup in descriptor.ParentLookups)
        {
            if (!solution.Columns.TryGetValue(lookup.Column, out var column) || column.Type != "lookup"
                || !solution.Lookups.TryGetValue(lookup.Column, out var actual))
            {
                Expect(false, "it is not a lookup of the table.", lookup.Column);
                continue;
            }

            Expect(column.CanCreate, "it cannot be set at create.", lookup.Column);
            Expect(column.CanUpdate || !lookup.Deferred, "it cannot be set at update.", lookup.Column);
            Expect(!column.IsSecured, "it is field-secured.", lookup.Column);
            Expect(actual.Targets == 1, "it can point at several tables, and a descriptor states one.", lookup.Column);
            Expect(lookup.TargetTable == actual.TargetTable, $"it points at '{actual.TargetTable}'.", lookup.Column);
            Expect(lookup.NavigationProperty == actual.NavigationProperty, $"the navigation property is '{actual.NavigationProperty}'.", lookup.Column);
            Expect(lookup.TargetEntitySet == SolutionSource.Table(lookup.TargetTable)?.EntitySet, "the entity set of the target is another.", lookup.Column);
        }

        if (descriptor.TriggerPolicy is { } policy)
        {
            string? TypeOf(string column) => solution.Columns.GetValueOrDefault(column)?.Type;
            if (policy.StatusColumn is { } status)
            {
                Expect(TypeOf(status) == "status", "it is not a status column.", status);
            }

            policy.CodeColumns.Where(c => TypeOf(c) is not ("picklist" or "lookup")).ToList().ForEach(c => Expect(false, "it is not a choice or a lookup.", c));
            policy.DateColumns.Where(c => TypeOf(c) != "datetime").ToList().ForEach(c => Expect(false, "it is not a date.", c));

            var states = policy.StatusColumn is { } s && solution.Columns.TryGetValue(s, out var known) ? known.StateByStatus : new Dictionary<int, int>();
            policy.ActiveStatusCodes.Where(code => states.GetValueOrDefault(code, -1) != 0).ToList()
                .ForEach(code => Expect(false, $"the status code {code} is not of the active state."));
            policy.InactiveStatusCodes.Where(code => states.GetValueOrDefault(code, -1) != 1).ToList()
                .ForEach(code => Expect(false, $"the status code {code} is not of the inactive state."));
        }

        return found;
    }

    /// <summary>
    /// The columns of <paramref name="descriptor"/> that the bulk path refuses from a source on every row, or sets itself: the invariants'
    /// own rules, asked column by column, so a rule that gains a column is met here first.
    /// </summary>
    private static List<string> Refused(TableDescriptor descriptor)
    {
        var table = descriptor.Table;
        var policy = RecordColumnSets.R1TableColumnPolicies.GetValueOrDefault(table, TableColumnPolicy.None);
        var access = RecordColumnSets.R1TableAccessColumns.GetValueOrDefault(table, RecordColumnSets.OrganizationAccessColumns);
        var unsupported = RecordColumnSets.R1UnsupportedRegardingLookups.GetValueOrDefault(table, FrozenSet<string>.Empty);

        return [.. descriptor.Columns.Concat(descriptor.ParentLookups.Select(l => l.Column)).Where(column =>
            ServerOwnedColumnRule.FirstServerOwnedColumn(table, policy, [column], numberAllowed: true) is not null
            || AppOnlyColumnRule.FirstRefusal(table, [column], appOnly: true, RecordColumnSets.R1SecureRootTables.Contains(table), access, policy.WriterOnlyColumns) is not null
            || RecordColumnSupply.For(table, column) is { FromSource: false }
            || RecordColumnSets.SearchIndexColumns.Contains(column)
            || unsupported.Contains(column)
            || (table == RecordColumnSets.DocumentTable && (column == ContentNotMigratedColumn || MarksAnEmail(column))))];
    }

    /// <summary>Whether a document that supplies <paramref name="column"/> is refused as one that comes from an email, whatever the value. The
    /// value asked with is an option that means no email where a choice can mean one.</summary>
    private static bool MarksAnEmail(string column) =>
        !new EmailDocumentLinkCheck()
            .Check(new InvariantRow(new Entity(RecordColumnSets.DocumentTable) { [column] = new OptionSetValue(-1) }, InvariantOperation.Create), null!, null!)
            .IsAccepted;
}
