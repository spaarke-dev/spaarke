using System;
using System.Linq;
using FluentAssertions;
using Sprk.Bff.Api.Services.RecordCreation;
using Sprk.Bff.Api.Services.Records;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Records;

/// <summary>
/// spaarkeai-mcp-bff-api-r3 task 010 (spec FR-14): the Copilot field sets of a matter and a project, the resolver from a label
/// or synonym to a field, and the proof that every editable field is writable under <see cref="RecordTableRules"/>
/// (the guard asks RecordTableRules' own methods and sets; it copies none of their lists).
/// </summary>
/// <remarks>KEEP path: tests/unit/domain/** (ADR-038 §2, pure domain logic). No mocks.</remarks>
public class RecordFieldSetsTests
{
    private const string NotEditableCode = "record.field_not_editable";

    [Fact]
    public void Matter_defines_the_fr14_fields_with_their_logical_names_and_lookup_targets()
    {
        var set = RecordFieldSets.Get("matter")!;

        set.Table.Should().Be("sprk_matter");
        set.Fields.Select(f => (f.Label, f.LogicalName, f.Editable)).Should().Equal(
            ("Number", "sprk_matternumber", false),
            ("Title", "sprk_mattername", true),
            ("Description", "sprk_matterdescription", true),
            ("Matter Type", "sprk_mattertype", true),
            ("Practice Area", "sprk_practicearea", true),
            ("Assigned To", "sprk_assignedtointernal", true));
        LookupOf(set, "Matter Type").Should().Be(("sprk_mattertype_ref", "sprk_mattertypename"));
        LookupOf(set, "Practice Area").Should().Be(("sprk_practicearea_ref", "sprk_practiceareaname"));
        LookupOf(set, "Assigned To").Should().Be(("contact", "fullname"));
        AssignedToSearchColumns(set).Should().Equal("fullname", "emailaddress1");
    }

    [Fact]
    public void Project_defines_the_fr14_fields_with_their_logical_names_and_lookup_targets()
    {
        var set = RecordFieldSets.Get("project")!;

        set.Table.Should().Be("sprk_project");
        set.Fields.Select(f => (f.Label, f.LogicalName, f.Editable)).Should().Equal(
            ("Number", "sprk_projectnumber", false),
            ("Title", "sprk_projectname", true),
            ("Description", "sprk_projectdescription", true),
            ("Project Type", "sprk_projecttype_ref", true),
            ("Practice Area", "sprk_practicearea", true),
            ("Assigned To", "sprk_assignedtointernal", true));
        LookupOf(set, "Project Type").Should().Be(("sprk_projecttype_ref", "sprk_name"));
        LookupOf(set, "Practice Area").Should().Be(("sprk_practicearea_ref", "sprk_practiceareaname"));
        LookupOf(set, "Assigned To").Should().Be(("contact", "fullname"));
        AssignedToSearchColumns(set).Should().Equal("fullname", "emailaddress1");
    }

    // FR-14a: every editable field is writable under RecordTableRules' own checks, on the field set's own table.
    public static TheoryData<string, string, string> EditableFields()
    {
        var data = new TheoryData<string, string, string>();
        foreach (var set in RecordFieldSets.All)
            foreach (var field in set.EditableFields)
                data.Add(set.RecordType, set.Table, field.LogicalName);
        return data;
    }

    [Theory]
    [MemberData(nameof(EditableFields))]
    public void Every_editable_field_is_writable_under_RecordTableRules(string recordType, string table, string column)
    {
        var rule = RecordTableRules.Find(table);
        rule.Should().NotBeNull($"{table} must be a registered table");
        RecordFieldSets.Get(recordType)!.Table.Should().Be(table);

        RecordTableRules.RefuseFixedAfterCreateColumns(table, [column]).Should().BeNull($"{column} must not be fixed after create");
        RecordTableRules.RefuseWriterOnlyColumns(table, [column]).Should().BeNull($"{column} must not be writer-only");
        RecordTableRules.RefuseWriterOnlyTableUpdate(table).Should().BeNull($"{table} must not be a writer-only table");
        rule!.TableServerOwnedColumns.Should().NotContain(column, $"{column} must not be server-owned on {table}");
        rule.MappingProtectedColumns.Should().NotContain(column, $"{column} must not be mapping-protected on {table}");
        RecordTableRules.CommonServerOwnedColumns.Should().NotContain(column, $"{column} must not be server-owned on every table");
        column.Should().NotBe(rule.AutonumberColumn, $"{column} is the table's autonumber, which the server assigns");
    }

    [Theory]
    [InlineData("matter")]
    [InlineData("project")]
    public void The_read_only_number_is_the_tables_autonumber(string recordType)
    {
        var set = RecordFieldSets.Get(recordType)!;

        set.Fields.Single(f => !f.Editable).LogicalName.Should().Be(RecordTableRules.Find(set.Table)!.AutonumberColumn);
    }

    [Theory]
    [InlineData("title")]
    [InlineData("Name")]
    [InlineData("  matter name ")]
    [InlineData("MATTER   NAME")]
    public void Title_resolves_on_a_matter(string label)
    {
        var result = RecordFieldSets.Resolve("matter", label);

        result.Outcome.Should().Be(RecordFieldOutcome.Editable);
        result.Field!.LogicalName.Should().Be("sprk_mattername");
        result.ReasonCode.Should().BeNull();
    }

    [Theory]
    [InlineData("assigned to")]
    [InlineData("Assignee")]
    public void Assigned_To_resolves_on_a_matter(string label)
    {
        var result = RecordFieldSets.Resolve("matter", label);

        result.Outcome.Should().Be(RecordFieldOutcome.Editable);
        result.Field!.LogicalName.Should().Be("sprk_assignedtointernal");
    }

    [Theory]
    [InlineData("matter", "matter type", "sprk_mattertype")]
    [InlineData("matter", "type", "sprk_mattertype")]
    [InlineData("project", "project type", "sprk_projecttype_ref")]
    [InlineData("project", "type", "sprk_projecttype_ref")]
    [InlineData("project", "project name", "sprk_projectname")]
    [InlineData("matter", "description", "sprk_matterdescription")]
    [InlineData("project", "Practice Area", "sprk_practicearea")]
    public void Each_type_resolves_its_own_words(string recordType, string label, string column)
    {
        var result = RecordFieldSets.Resolve(recordType, label);

        result.Outcome.Should().Be(RecordFieldOutcome.Editable);
        result.Field!.LogicalName.Should().Be(column);
    }

    [Theory]
    [InlineData("matter", "project name")]
    [InlineData("project", "matter name")]
    [InlineData("project", "matter type")]
    public void A_word_of_the_other_record_type_does_not_resolve(string recordType, string label) =>
        RecordFieldSets.Resolve(recordType, label).Outcome.Should().Be(RecordFieldOutcome.NotFound);

    [Theory]
    [InlineData("assigned attorney")]
    [InlineData("attorney")]
    [InlineData("paralegal")]
    [InlineData("law firm")]
    [InlineData("outside counsel")]
    [InlineData("assigned to external")]
    [InlineData("external")]
    [InlineData("number")]
    [InlineData("Matter Number")]
    public void A_field_outside_the_editable_set_is_not_editable_and_names_the_editable_fields(string label)
    {
        var result = RecordFieldSets.Resolve("matter", label);

        result.Outcome.Should().Be(RecordFieldOutcome.NotEditable);
        result.ReasonCode.Should().Be(NotEditableCode);
        result.Field!.Editable.Should().BeFalse();
        result.EditableLabels.Should().Equal("Title", "Description", "Matter Type", "Practice Area", "Assigned To");
    }

    [Fact]
    public void The_project_not_editable_answer_names_the_project_labels()
    {
        var result = RecordFieldSets.Resolve("project", "assigned attorney");

        result.ReasonCode.Should().Be(NotEditableCode);
        result.EditableLabels.Should().Equal("Title", "Description", "Project Type", "Practice Area", "Assigned To");
    }

    [Theory]
    [InlineData("owner")]
    [InlineData("assigned owner")]
    [InlineData("tittle")]
    public void Owner_and_near_misses_do_not_resolve_to_an_editable_field(string label)
    {
        var result = RecordFieldSets.Resolve("matter", label);

        result.Outcome.Should().Be(RecordFieldOutcome.NotFound);
        result.Field.Should().BeNull();
        result.EditableLabels.Should().NotBeEmpty("an unknown field is still answered with the editable fields");
    }

    [Theory]
    [InlineData("Matter")]
    [InlineData(" PROJECT ")]
    [InlineData("sprk_matter")]
    public void The_record_type_is_matched_ignoring_case_and_whitespace(string recordType) =>
        RecordFieldSets.Get(recordType).Should().NotBeNull();

    [Theory]
    [InlineData(null, "title")]
    [InlineData("", "title")]
    [InlineData("invoice", "title")]
    [InlineData("matter", null)]
    [InlineData("matter", "")]
    [InlineData("matter", "   ")]
    [InlineData("nope", "")]
    public void An_unknown_record_type_or_an_empty_label_is_not_found_and_does_not_throw(string? recordType, string? label)
    {
        var act = () => RecordFieldSets.Resolve(recordType, label);

        act.Should().NotThrow();
        var result = act();
        result.Outcome.Should().Be(RecordFieldOutcome.NotFound);
        result.Field.Should().BeNull();
        result.ReasonCode.Should().BeNull();
    }

    [Fact]
    public void An_unknown_record_type_has_no_field_set() => RecordFieldSets.Get("invoice").Should().BeNull();

    [Theory]
    [InlineData("matter")]
    [InlineData("project")]
    public void No_word_names_two_fields_and_the_not_editable_columns_stay_out_of_the_card_fields(string recordType)
    {
        var set = RecordFieldSets.Get(recordType)!;

        var fieldsByTerm = set.Fields.Concat(set.NotEditableFields)
            .SelectMany(f => f.Synonyms.Prepend(f.Label).Select(t => (Term: RecordFieldSets.Normalize(t), Field: f)))
            .GroupBy(x => x.Term, x => x.Field.LogicalName);
        fieldsByTerm.Should().OnlyContain(g => g.Distinct().Count() == 1);
        set.NotEditableFields.Should().OnlyContain(f => !f.Editable);
        set.NotEditableFields.Select(f => f.LogicalName).Should().BeEquivalentTo(
            "sprk_assignedtoexternal", "sprk_assignedattorney1", "sprk_assignedattorney2", "sprk_assignedparalegal1",
            "sprk_assignedparalegal2", "sprk_assignedlawfirm1", "sprk_assignedlawfirm2");
        set.Fields.Select(f => f.LogicalName).Should().NotIntersectWith(set.NotEditableFields.Select(f => f.LogicalName));
    }

    /// <summary>A person is found by name or email, as the Console's picker finds one (<c>userLookup.ts</c>).</summary>
    private static IReadOnlyList<string> AssignedToSearchColumns(RecordFieldSet set) =>
        set.Fields.Single(f => f.Label == "Assigned To").Lookup!.SearchColumns;

    private static (string Target, string SearchColumn) LookupOf(RecordFieldSet set, string label)
    {
        var lookup = set.Fields.Single(f => f.Label == label).Lookup;
        lookup.Should().NotBeNull();
        return (lookup!.TargetEntity, lookup.SearchColumns[0]);
    }
}
