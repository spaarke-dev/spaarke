using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Invariants;
using Sprk.Onboarding.Job.Registry;
using Sprk.Onboarding.Job.Stages.Map;
using Sprk.Onboarding.Job.Stages.Rows;
using Sprk.Onboarding.Job.Stages.Validate;
using Sprk.Onboarding.Job.Staging;
using Sprk.Onboarding.Job.Tests.Stages.Validate;
using Xunit;

namespace Sprk.Onboarding.Job.Tests.Stages.Rows;

/// <summary>Task 034: a staged row becomes SDK values, or the column that cannot is refused with a code. All data is synthetic.</summary>
public class RowBinderTests
{
    private const string Id = "03400000-0000-4000-8000-0000000000f1";
    private const string TooLong = "record_repair.mapped_value_too_long";
    private const string WrongType = "record_repair.mapped_value_type_mismatch";
    private const string OutOfRange = "record_repair.mapped_value_out_of_range";
    private const string NoOption = "record_repair.mapped_option_not_accepted";
    private const string WrongTable = "record_repair.mapped_lookup_table_not_accepted";
    private const string NotWritable = "record_repair.mapped_column_not_updatable";
    private const string NoParent = "ONBOARDING_PARENT_MISSING";

    private static readonly Dictionary<string, ColumnMetadata> Columns = new[]
    {
        Column("sprk_text", "String", maxLength: 5),
        Column("sprk_memo", "Memo", maxLength: 100),
        Column("sprk_whole", "Integer", min: 0, max: 10),
        Column("sprk_big", "BigInt", min: 0, max: 9_000_000_000),
        Column("sprk_decimal", "Decimal", min: -100, max: 100),
        Column("sprk_double", "Double", min: -100, max: 100),
        Column("sprk_money", "Money", min: 0, max: 1000),
        Column("sprk_flag", "Boolean"),
        Column("sprk_choice", "Picklist", options: [1, 2]),
        Column("statecode", "State", options: [0, 1]),
        Column("statuscode", "Status", options: [1, 2]),
        Column("sprk_multiselect", "Virtual", options: [1, 2]),
        Column("sprk_day", "DateTime", behaviour: "DateOnly"),
        Column("sprk_moment", "DateTime", behaviour: "UserLocal"),
        Column("sprk_wallclock", "DateTime", behaviour: "TimeZoneIndependent"),
        Column("sprk_unstated", "DateTime"),
        Column("sprk_unknown", "DateTime", behaviour: "Another"),
        Column("sprk_mattertype", "Lookup", targets: ["sprk_mattertype_ref"]),
        Column("sprk_attorney", "Lookup", targets: ["contact"]),
        Column("sprk_firm", "Lookup", targets: ["account", "sprk_organization"]),
        Column("sprk_otherfirm", "Lookup", targets: ["account", "contact"]),
        Column("sprk_later", "Lookup", targets: ["sprk_organization"]),
        new ColumnMetadata("sprk_calculated", "String", true, false, 100, IsValidForCreate: false),
    }.ToDictionary(column => column.LogicalName);

    private static readonly Dictionary<string, ParentLookup> Lookups = new[]
    {
        Lookup("sprk_mattertype", "sprk_mattertype_ref", reference: true),
        Lookup("sprk_attorney", "contact"),
        Lookup("sprk_firm", "sprk_organization"),
        Lookup("sprk_otherfirm", "sprk_organization"),
        Lookup("sprk_later", "sprk_organization", deferred: true),
    }.ToDictionary(lookup => lookup.Column);

    private ParentTarget _parent;

    public static TheoryData<string, object, object> Bound => new()
    {
        { "sprk_text", "abc", "abc" },
        { "sprk_memo", "abc", "abc" },
        { "sprk_whole", 7L, 7 },
        { "sprk_whole", 7.0m, 7 },
        { "sprk_big", 5_000_000_000L, 5_000_000_000L },
        { "sprk_decimal", 2.5m, 2.5m },
        { "sprk_decimal", 3L, 3m },
        { "sprk_double", 2.5m, 2.5d },
        { "sprk_double", 3L, 3d },
        { "sprk_money", 2.5m, new Money(2.5m) },
        { "sprk_money", 5L, new Money(5m) },
        { "sprk_flag", false, false },
        { "sprk_choice", 2L, new OptionSetValue(2) },
        { "statecode", 0L, new OptionSetValue(0) },
        { "statuscode", 2L, new OptionSetValue(2) },
    };

    [Theory]
    [MemberData(nameof(Bound))]
    public void AValue_IsBoundAsTheColumnsSdkType(string column, object staged, object expected)
    {
        var row = Bind((column, staged));

        row.Refusals.Should().BeEmpty();
        var value = row.Columns[column];
        value.Should().BeOfType(expected.GetType());
        value.Should().Be(expected);
    }

    public static TheoryData<string, object, string> Refused => new()
    {
        { "sprk_text", "123456", TooLong },
        { "sprk_text", 5L, WrongType },
        { "sprk_memo", true, WrongType },
        { "sprk_whole", 7.5m, WrongType },
        { "sprk_whole", 11L, OutOfRange },
        { "sprk_decimal", 101L, OutOfRange },
        { "sprk_decimal", "1", WrongType },
        { "sprk_double", 101m, OutOfRange },
        { "sprk_double", double.PositiveInfinity, WrongType },
        { "sprk_money", 1001L, OutOfRange },
        { "sprk_flag", "true", WrongType },
        { "sprk_flag", 1L, WrongType },
        { "sprk_choice", 3L, NoOption },
        { "sprk_choice", "2", WrongType },
        { "statecode", 2L, NoOption },
        { "statuscode", 3L, NoOption },
        { "sprk_multiselect", 1L, WrongType },
        { "sprk_multiselect", "1;2", WrongType },
        { "sprk_day", "2026-03-01", WrongType },
        { "sprk_moment", 20260301L, WrongType },
        { "sprk_unstated", "2026-03-01T00:00:00+00:00", NotWritable },
        { "sprk_unknown", "2026-03-01T00:00:00+00:00", NotWritable },
        { "sprk_calculated", "a", NotWritable },
        { "sprk_nosuchcolumn", "a", NotWritable },
        { "sprk_mattertype", "PAT", WrongType },
        { "sprk_firm", 10L, WrongType },
        { "sprk_otherfirm", "client-10", WrongTable },
    };

    [Theory]
    [MemberData(nameof(Refused))]
    public void AValueTheColumnDoesNotTake_IsRefused_AndNotBound(string column, object staged, string code)
    {
        var row = Bind((column, staged));

        row.Refusals.Should().Equal((column, code));
        row.Columns.Should().BeEmpty();
        (row.BatchParents.Count + row.Deferred.Count).Should().Be(0);
    }

    [Theory]
    // A date-only column: the day as written, on both sides of midnight in UTC.
    [InlineData("sprk_day", "2026-03-01T23:30:00-05:00", "2026-03-01T00:00:00", DateTimeKind.Unspecified)]
    [InlineData("sprk_day", "2026-03-01T00:30:00+05:00", "2026-03-01T00:00:00", DateTimeKind.Unspecified)]
    // A user-local column: the moment, in UTC.
    [InlineData("sprk_moment", "2026-03-01T23:30:00-05:00", "2026-03-02T04:30:00", DateTimeKind.Utc)]
    [InlineData("sprk_moment", "2026-03-01T00:30:00+05:00", "2026-02-28T19:30:00", DateTimeKind.Utc)]
    // A time-zone-independent column: the time as written.
    [InlineData("sprk_wallclock", "2026-03-01T23:30:00-05:00", "2026-03-01T23:30:00", DateTimeKind.Unspecified)]
    [InlineData("sprk_wallclock", "2026-03-01T00:30:00+05:00", "2026-03-01T00:30:00", DateTimeKind.Unspecified)]
    public void ADate_IsBoundByTheColumnsBehaviour(string column, string staged, string expected, DateTimeKind kind)
    {
        var row = Bind((column, staged));

        row.Refusals.Should().BeEmpty();
        var date = row.Columns[column].Should().BeOfType<DateTime>().Subject;
        date.Should().Be(DateTime.Parse(expected, System.Globalization.CultureInfo.InvariantCulture));
        date.Kind.Should().Be(kind);
    }

    [Theory]
    [InlineData("sprk_day", "1753-01-01T00:00:00+02:00", true)]
    [InlineData("sprk_day", "1752-12-31T23:00:00-05:00", false)]
    [InlineData("sprk_day", "9999-12-30T20:00:00-05:00", true)]
    [InlineData("sprk_day", "9999-12-31T00:00:00+14:00", false)]
    [InlineData("sprk_moment", "1753-01-01T00:00:00+02:00", false)]
    [InlineData("sprk_moment", "1752-12-31T20:00:00-05:00", true)]
    [InlineData("sprk_moment", "9999-12-30T20:00:00-05:00", false)]
    [InlineData("sprk_moment", "9999-12-31T00:00:00+14:00", true)]
    [InlineData("sprk_wallclock", "1753-01-01T00:00:00+02:00", true)]
    [InlineData("sprk_wallclock", "1752-12-31T23:00:00-05:00", false)]
    [InlineData("sprk_wallclock", "9999-12-30T23:59:59-05:00", true)]
    [InlineData("sprk_wallclock", "9999-12-31T00:00:00+14:00", false)]
    public void TheDateRange_IsJudgedOnTheValueTheColumnGets(string column, string staged, bool fits)
    {
        var row = Bind((column, staged));

        row.Refusals.Should().Equal(fits ? [] : [(column, OutOfRange)]);
        row.Columns.ContainsKey(column).Should().Be(fits);
    }

    [Fact]
    public void ADecimalThatIsWhole_IsBound_HoweverStagingGivesItBack()
    {
        using var stream = new MemoryStream();
        StagingRowCodec.WriteLine(stream, new Dictionary<string, object?> { ["sprk_decimal"] = 4m, ["sprk_whole"] = 4.0m, ["sprk_money"] = 4m });
        var staged = StagingRowCodec.ReadLine(System.Text.Encoding.UTF8.GetString(stream.ToArray()));

        var row = Bind([.. staged.Select(member => (member.Key, member.Value))]);

        staged["sprk_decimal"].Should().BeOfType<long>();
        row.Refusals.Should().BeEmpty();
        (row.Columns["sprk_decimal"], row.Columns["sprk_whole"], row.Columns["sprk_money"]).Should().Be((4m, 4, new Money(4m)));
    }

    [Fact]
    public void AReferenceId_AndAContactsId_AreBoundAsTheyAre_WhateverTheParentsAre()
    {
        _parent = new ParentTarget(Guid.NewGuid(), null);

        var row = Bind(("sprk_mattertype", Id), ("sprk_attorney", Id), ("$userkind.sprk_attorney", "contact"));

        row.Refusals.Should().BeEmpty();
        row.Columns["sprk_mattertype"].Should().Be(new EntityReference("sprk_mattertype_ref", Guid.Parse(Id)));
        row.Columns["sprk_attorney"].Should().Be(new EntityReference("contact", Guid.Parse(Id)));
    }

    [Fact]
    public void AContactsId_ThatIsNoId_IsRefused()
    {
        var row = Bind(("sprk_attorney", "person-7"), ("$userkind.sprk_attorney", "contact"));

        row.Refusals.Should().Equal(("sprk_attorney", WrongType));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("parent")]
    public void AKeyOfARecord_IsBoundByItsId_NeverByAlternateKey(string? kind)
    {
        var record = Guid.NewGuid();
        _parent = new ParentTarget(record, null);

        var row = Bind(("sprk_attorney", " person-7"), ("$userkind.sprk_attorney", kind));

        row.Refusals.Should().BeEmpty();
        var reference = row.Columns["sprk_attorney"].Should().BeOfType<EntityReference>().Subject;
        (reference.LogicalName, reference.Id, reference.KeyAttributes.Count).Should().Be(("contact", record, 0));
    }

    [Fact]
    public void AKeyOfARowOfTheBatch_IsGivenApart()
    {
        _parent = new ParentTarget(null, new BatchParentId(41));

        var row = Bind(("sprk_firm", "client-10"), ("sprk_text", "a"));

        row.Refusals.Should().BeEmpty();
        row.BatchParents.Should().Equal(new BoundParent("sprk_firm", "sprk_organization", _parent));
        row.Columns.Keys.Should().Equal("sprk_text");
        row.Deferred.Should().BeEmpty();
    }

    public static TheoryData<Guid?, int?> NoOneParent => new()
    {
        { null, null },
        { Guid.Empty, null },
        { Guid.Parse(Id), 3 },
    };

    [Theory]
    [MemberData(nameof(NoOneParent))]
    public void AKeyWithoutOneParent_IsRefused(Guid? record, int? batchRow)
    {
        _parent = new ParentTarget(record, batchRow is { } number ? new BatchParentId(number) : null);

        var row = Bind(("sprk_firm", "client-10"));

        row.Refusals.Should().Equal(("sprk_firm", NoParent));
        row.Columns.Should().BeEmpty();
        row.BatchParents.Should().BeEmpty();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ALookupOfTheSecondPass_IsGivenApart(bool isBatchRow)
    {
        _parent = isBatchRow ? new ParentTarget(null, new BatchParentId(2)) : new ParentTarget(Guid.NewGuid(), null);

        var row = Bind(("sprk_later", "client-10"));

        row.Deferred.Should().Equal(new BoundParent("sprk_later", "sprk_organization", _parent));
        row.Columns.Should().BeEmpty();
        row.BatchParents.Should().BeEmpty();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void ABlankValue_IsLeftOut(string? blank)
    {
        var row = Bind(("sprk_text", blank), ("sprk_whole", blank), ("sprk_day", blank), ("sprk_firm", blank));

        row.Refusals.Should().BeEmpty();
        row.Columns.Should().BeEmpty();
    }

    [Fact]
    public void ARowWithARefusal_HasNoColumns()
    {
        var row = Bind(("sprk_text", "a"), ("sprk_whole", "b"));

        row.Refusals.Should().Equal(("sprk_whole", WrongType));
        row.Columns.Should().BeEmpty();
    }

    /// <summary>The keys of a row are read as the parents were asked for: by the column the mapping names, without the blanks around them.</summary>
    [Fact]
    public void AParentNamedByAnotherColumn_IsBound_AlsoWithBlanksAroundItsValue()
    {
        var definition = ValidationContexts.Definition(ValidationContexts.Entity("hearings", "sprk_event"), ValidationContexts.Entity("matters", "sprk_matter")) with
        {
            Relationships = [ParentScene.Parent("hearings", "sprk_regardingmatter", "matters", "sprk_mattername")],
        };
        var given = ValidationContexts.Of(Guid.NewGuid(), Guid.NewGuid(), definition);
        var context = new ValidationContext(
            given.BatchId, definition, given.Mapping with { Tables = [new MappedTableCounts("sprk_event", 1, 1, [])] }, given.Extract, []);
        var descriptors = new TableDescriptorRegistry(TableDescriptorFile.Embedded(), RecordInvariants.Entries);
        Dictionary<string, object?> staged = new() { ["$entity"] = "hearings", ["sprk_regardingmatter"] = "  Lynx " };
        var record = Guid.NewGuid();

        var named = new ParentKeys(context, descriptors).Of("sprk_event", staged).Should().ContainSingle().Subject;
        var row = RowBinder.Bind(
            staged,
            new Dictionary<string, ColumnMetadata> { ["sprk_regardingmatter"] = Column("sprk_regardingmatter", "Lookup", targets: ["sprk_matter"]) },
            descriptors.Find("sprk_event")!.ParentLookups.ToDictionary(lookup => lookup.Column),
            new Dictionary<string, ParentTarget> { [named.Lookup.Column] = new(record, null) });

        (named.Column.Column, named.Key).Should().Be(("sprk_mattername", "Lynx"));
        row.Refusals.Should().BeEmpty();
        row.Columns["sprk_regardingmatter"].Should().Be(new EntityReference("sprk_matter", record));
    }

    [Fact]
    public void TheRowsOwnMembers_AndTheWritersColumns_AreNotBound()
    {
        var row = Bind(
            ("$entity", "matters"), ("$row", 1L), ("$rule.sprk_text", "a rule"), ("sprk_sourceid", "1"), ("sprk_sourcesystem", "a"),
            ("sprk_sourceetag", "a"), ("sprk_sourceasof", "a"), ("sprk_importbatch", "a"), ("sprk_source", 4L), ("sprk_text", "a"));

        row.Refusals.Should().BeEmpty();
        row.Columns.Keys.Should().Equal("sprk_text");
        row.Creator.Should().BeNull();
    }

    [Fact]
    public void AFieldThatCouldNotBeMapped_IsRefusedUnderTheMapsCode()
    {
        var row = Bind(("$error.sprk_day", "date-invalid"));

        row.Refusals.Should().Equal(("sprk_day", "date-invalid"));
    }

    [Fact]
    public void TheMappedCreator_IsGiven()
    {
        Bind(("$creatorid", Id)).Creator.Should().Be(Guid.Parse(Id));
        Bind(("$creatorid", null)).Creator.Should().BeNull();
    }

    [Fact]
    public void AParentOfTheBatch_DoesNotStateItsRowInItsText()
    {
        var parent = new BatchParentId(9137);

        parent.ToString().Should().Be("BatchParentId");
        new ParentTarget(null, parent).ToString().Should().NotContain("9137");
    }

    private BoundRow Bind(params (string Member, object? Value)[] members) => RowBinder.Bind(
        members.ToDictionary(member => member.Member, member => member.Value), Columns, Lookups,
        Lookups.Keys.ToDictionary(column => column, _ => _parent));

    private static ColumnMetadata Column(
        string name, string type, int? maxLength = null, decimal? min = null, decimal? max = null, int[]? options = null, string[]? targets = null,
        string? behaviour = null) =>
        new(name, type, true, false, maxLength, min, max, targets, options, IsValidForCreate: true, DateTimeBehavior: behaviour);

    private static ParentLookup Lookup(string column, string target, bool reference = false, bool deferred = false) => new()
    {
        Column = column,
        NavigationProperty = column,
        TargetTable = target,
        TargetEntitySet = $"{target}s",
        Reference = reference,
        Deferred = deferred,
    };
}
