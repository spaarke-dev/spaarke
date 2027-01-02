using System.Globalization;
using FluentAssertions;
using Spaarke.Dataverse.Bulk;
using Sprk.Onboarding.Job.Mapping;
using Sprk.Onboarding.Job.Registry;
using Xunit;

namespace Sprk.Onboarding.Job.Tests.Mapping;

/// <summary>Task 032 (spec FR-06): a definition loads whole or not at all, and every error names its line.</summary>
public sealed class MappingDefinitionLoaderTests : IDisposable
{
    private readonly MappingFixture _fixture = new();

    public void Dispose() => _fixture.Dispose();

    private IReadOnlyList<MappingLoadError> ErrorsOf(string yaml)
    {
        var result = _fixture.Loader.Load(yaml);
        result.Definition.Should().BeNull("a definition with an error does not load");
        return result.Errors;
    }

    [Fact]
    public void Load_DefinitionWithEveryPart_GivesTheModel()
    {
        var result = _fixture.Loader.Load(MappingFixture.Definition);

        result.Errors.Should().BeEmpty();
        var mapping = result.Definition!;
        mapping.Name.Should().Be("Sample practice");
        mapping.Source.System.Should().Be("legacy-ipms");
        mapping.Source.Format.Should().Be("csv");
        mapping.Source.Options.Should().Equal(new Dictionary<string, string> { ["delimiter"] = ";", ["headerRows"] = "1" });

        mapping.Entities.Select(entity => (entity.Name, entity.Table)).Should().Equal(
            ("clients", "sprk_organization"), ("people", "contact"), ("sprk_event", "sprk_event"),
            ("patents", "sprk_matter"), ("trademarks", "sprk_matter"));
        var patents = mapping.Entities.Single(entity => entity.Name == "patents");
        patents.Source.Should().Be("CASES");
        patents.Filters.Should().BeEquivalentTo(
            [new SourceFilter("CASE_TYPE", ["PAT", "UM"], null), new SourceFilter("STATUS", null, ["DELETED", "9"])]);
        patents.Fields.Select(field => (field.Column, field.Rule.Function)).Should().Equal(
            ("sprk_assignedparalegal1", "user_ref"), ("sprk_highpriority", "parse_bool"), ("sprk_mattername", "concat"),
            ("sprk_openeddate", "parse_date"), ("sprk_sourceid", "source_key"));
        patents.Fields.Single(field => field.Column == "sprk_mattername").Rule.Arguments.Should().Equal(
            new TransformArgument(null, " - "), new TransformArgument("CASE_NO", null), new TransformArgument("TITLE", null));
        var people = mapping.Entities.Single(entity => entity.Name == "people");
        people.Fields.Single(field => field.Column == "firstname").Rule.Should().BeEquivalentTo(
            new TransformRule("copy", [new TransformArgument("First Name", null)]), "an entry of 'columns' is a copy");

        mapping.Relationships.Select(r => (r.Entity, r.Lookup, r.Parent, r.MatchOn, r.Rule.Function)).Should().Equal(
            ("patents", "sprk_assignedattorney1", "people", null, "parent_key"),
            ("patents", "sprk_assignedlawfirm1", "clients", null, "parent_key"),
            ("patents", "sprk_billingfirm", "clients", "sprk_organizationname", "lower"),
            ("sprk_event", "sprk_regardingmatter", "patents", null, "parent_key"));

        var status = mapping.CodeLists["status"];
        status.Target.Should().Be(new CodeListTarget(CodeListKind.Choice, "sprk_matter", "statuscode"));
        status.Values.Should().Equal(new Dictionary<string, object> { ["PEND"] = 1L, ["007"] = 2L });
        status.Default.Should().BeNull("'unmapped: reject' has no default");
        var matterType = mapping.CodeLists["matter_type"];
        matterType.Target.Should().Be(new CodeListTarget(CodeListKind.Reference, "sprk_mattertype_ref", "sprk_name"));
        matterType.Default.Should().Be("Other");
        matterType.IgnoreCase.Should().BeTrue();

        mapping.Users!.Map.Should().Equal(new Dictionary<string, MappedUser>
        {
            ["JSMITH"] = new(MappedUserKind.SystemUser, "j.smith@example.test"),
            ["AOLD"] = new(MappedUserKind.Contact, "P-100"),
            ["BGONE"] = new(MappedUserKind.Departed, (string)_fixture.Functions.Find("source_key")!.Apply(["ep", "P-200"]).Value!),
        });
        mapping.Users.Map.Should().ContainKey("jsmith", "user names are compared without regard to case");
        mapping.Users.Departed.PlaceholderUpn.Should().Be("departed@example.test");
        mapping.Users.Creators.Should().Equal(new Dictionary<string, string> { ["patents"] = "OPENED_BY" });

        mapping.QualityRules["patents"].Should().BeEquivalentTo(new EntityQuality(
            true,
            [new QualityCheck("name_required", "sample_required", ["sprk_mattername"])],
            [new DedupeKey("by_name", ["sprk_mattername", "sprk_openeddate"], SourceDuplicate.KeepFirst, ExistingDuplicate.Skip)]));
    }

    [Fact]
    public void Load_FourErrorsOfFourKinds_ReportsEachWithItsLineAndReason()
    {
        var yaml = MappingFixture.With("lastname: { fn: trim,", "lastname: { fn: shout,")
            .Replace("{ fn: copy, args: [ACTION] }", "{ fn: copy, args: [ACTION, REMARK] }", StringComparison.Ordinal)
            .Replace("sprk_highpriority: {", "sprk_nosuchcolumn: {", StringComparison.Ordinal)
            .Replace("ignoreCase: true", "ignoreCase: perhaps", StringComparison.Ordinal);

        ErrorsOf(yaml).Should().SatisfyRespectively(
            error => { error.Line.Should().Be(MappingFixture.LineOf(yaml, "shout")); error.Reason.Should().StartWith("There is no function 'shout'."); },
            error => { error.Line.Should().Be(MappingFixture.LineOf(yaml, "sprk_nosuchcolumn")); error.Reason.Should().Be("The table 'sprk_matter' has no column 'sprk_nosuchcolumn' that a mapping may fill."); },
            error => { error.Line.Should().Be(MappingFixture.LineOf(yaml, "REMARK")); error.Reason.Should().Be("The function 'copy' takes 1 argument(s), and 2 are given."); },
            error => { error.Line.Should().Be(MappingFixture.LineOf(yaml, "perhaps")); error.Reason.Should().Be("Value is \"string\" but should be \"boolean\"."); });
    }

    [Theory]
    [InlineData("      default: Other\n", "      default: Other\n      unmapped: reject\n")]
    [InlineData("      default: Other\n", "")]
    public void Load_CodeListWithBothOrNeitherOfDefaultAndReject_FailsOnItsLine(string text, string replacement)
    {
        var yaml = MappingFixture.With(text, replacement);

        ErrorsOf(yaml).Should().Equal(new MappingLoadError(
            MappingFixture.LineOf(yaml, "matter_type:"), "A code list has exactly one of 'default' and 'unmapped: reject'."));
    }

    // Each row changes one place of the good definition. The third text marks the line of the error.
    [Theory]
    // Shape, from the schema.
    [InlineData("  description: Synthetic data for the tests\n", "  descriptoin: x\n", "descriptoin", "This member is not known here.")]
    [InlineData("  name: Sample practice\n", "", "mapping:\n", "Required properties [\"name\"] are not present.")]
    [InlineData("withinSource: keepFirst", "withinSource: keepBest", "keepBest", "The value must be one of: flag, keepFirst, keepLast.")]
    [InlineData("    status:\n", "    Status List:\n", "Status List", "The name does not have the form ^[a-z][a-z0-9_]{0,63}$.")]
    [InlineData("kind: contact, sourceKey: P-100", "kind: contact, upn: a@example.test", "a@example.test", "This member is not known here.")]
    [InlineData("kind: contact, sourceKey: P-100", "kind: contact", "AOLD", "Required properties [\"sourceKey\"] are not present.")]
    [InlineData("kind: departed, sourceKey: [ep, P-200]", "kind: departed, upn: b@example.test", "b@example.test", "This member is not known here.")]
    [InlineData("kind: systemuser, upn: j.smith@example.test", "kind: robot, upn: j.smith@example.test", "robot", "The value must be one of: systemuser, contact, departed.")]
    [InlineData("kind: systemuser, upn: j.smith@example.test", "kind: systemuser", "JSMITH", "Required properties [\"upn\"] are not present.")]
    [InlineData("    creators:\n", "    defaultPersonField: { sprk_matter: sprk_assignedattorney1 }\n    creators:\n", "defaultPersonField", "This member is not known here.")]
    // Tables and columns.
    [InlineData("table: sprk_organization", "table: account", "table: account", "The job loads no table 'account'.")]
    [InlineData("E-Mail: emailaddress1", "E-Mail: emailaddress9", "emailaddress9", "The table 'contact' has no column 'emailaddress9'")]
    [InlineData("sprk_eventname: {", "sprk_importbatch: {", "sprk_importbatch: {", "The column 'sprk_importbatch' is set by the load itself")]
    // The Don't Monitor column, in any letter case: as a copied column, a field, a parent, a code list's target and a rule's column.
    [InlineData("E-Mail: emailaddress1", "E-Mail: sprk_dontmonitor", "sprk_dontmonitor", "The column 'sprk_dontmonitor' is set by the load itself")]
    [InlineData("E-Mail: emailaddress1", "E-Mail: SPRK_DONTMONITOR", "SPRK_DONTMONITOR", "The column 'SPRK_DONTMONITOR' is set by the load itself")]
    [InlineData("sprk_highpriority: {", "sprk_dontmonitor: {", "sprk_dontmonitor: {", "The column 'sprk_dontmonitor' is set by the load itself")]
    [InlineData("sprk_highpriority: {", "Sprk_DontMonitor: {", "Sprk_DontMonitor: {", "The column 'Sprk_DontMonitor' is set by the load itself")]
    [InlineData("sprk_assignedlawfirm1: {", "Sprk_DontMonitor: {", "Sprk_DontMonitor: {", "Sprk_DontMonitor")]
    [InlineData("table: sprk_matter, column: statuscode", "table: sprk_matter, column: Sprk_DontMonitor", "Sprk_DontMonitor", "The table 'sprk_matter' has no column 'Sprk_DontMonitor'")]
    [InlineData("rule: sample_required, args: [sprk_mattername]", "rule: required, args: [sprk_dontmonitor]", "sprk_dontmonitor", "the table has no column 'sprk_dontmonitor'")]
    [InlineData("First Name: firstname", "First Name: lastname", "lastname: { fn: trim", "The column 'lastname' already has a rule in this entity.")]
    // The key.
    [InlineData("        sprk_sourceid: { fn: source_key, args: [ACTION_ID] }\n", "", "    sprk_event:\n      source", "The entity has no rule for 'sprk_sourceid'")]
    [InlineData("{ fn: source_key, args: [ACTION_ID] }", "{ fn: copy, args: [ACTION_ID] }", "[ACTION_ID]", "The column 'sprk_sourceid' takes the function 'source_key' only")]
    [InlineData("{ fn: copy, args: [ACTION] }", "{ fn: parent_key, args: [ACTION] }", "[ACTION]", "The function 'parent_key' stands under 'relationships'")]
    // The order of entities of one table.
    [InlineData("order: 2", "order: 1", "    trademarks:", "Several entities fill the table 'sprk_matter' with the same 'order': patents, trademarks.")]
    // Parents.
    [InlineData("parent: clients, fn: parent_key", "parent: customers, fn: parent_key", "customers", "The definition has no entity 'customers'.")]
    [InlineData("parent: clients, fn: parent_key", "parent: people, fn: parent_key", "sprk_assignedlawfirm1", "The lookup 'sprk_assignedlawfirm1' points at the table 'sprk_organization', and the entity 'people' fills 'contact'.")]
    [InlineData("sprk_assignedlawfirm1: {", "sprk_mattertype: {", "sprk_mattertype: {", "points at the reference table 'sprk_mattertype_ref'; a code list fills it.")]
    [InlineData("sprk_assignedlawfirm1: {", "sprk_mattername: {", "      sprk_mattername: { parent", "The column 'sprk_mattername' already has a rule in the entity 'patents'.")]
    [InlineData("fn: parent_key, args: [OFFICE, CASE_ID]", "fn: parent_key, args: [CASE_ID]", "sprk_regardingmatter", "The values do not match the key of the entity 'patents': it is made of 2 value(s)")]
    [InlineData("matchOn: sprk_organizationname, fn: lower", "matchOn: sprk_organizationname, fn: parent_key", "matchOn", "A parent is found by its source id with the function 'parent_key'")]
    [InlineData("matchOn: sprk_organizationname, ", "", "[BILL_TO]", "A parent is found by its source id with the function 'parent_key'")]
    [InlineData("matchOn: sprk_organizationname", "matchOn: sprk_organizationname9", "sprk_organizationname9", "The table 'sprk_organization' has no column 'sprk_organizationname9'")]
    // Nobody is found by a name or an email, and neither is the firm of a column that gives access.
    [InlineData("parent: people, fn: parent_key", "parent: people, matchOn: emailaddress1, fn: lower", "matchOn: emailaddress1", "The lookup 'sprk_assignedattorney1' points at a person, and nobody is found by the column of a record. The section 'users'")]
    [InlineData("parent: clients, fn: parent_key", "parent: clients, matchOn: sprk_organizationname, fn: trim", "sprk_assignedlawfirm1", "The lookup 'sprk_assignedlawfirm1' gives access to the record, so its parent is found by its source id only")]
    // Code lists, people and quality rules.
    [InlineData("table: sprk_matter, column: statuscode", "table: sprk_matter, column: status9", "status9", "The table 'sprk_matter' has no column 'status9'")]
    [InlineData("table: sprk_mattertype_ref", "table: sprk_other_ref", "sprk_other_ref", "points at a reference table 'sprk_other_ref'.")]
    // The users map (task 035).
    [InlineData("AOLD: {", "\" AOLD \": {", " AOLD ", "This user name has white space around it")]
    [InlineData("AOLD: {", "\"\": {", "\"\": {", "A user name is not empty")]
    [InlineData("AOLD: {", "jsmith: {", "jsmith", "in another case, and user names are compared without regard to case.")]
    [InlineData("sourceKey: [ep, P-200]", "sourceKey: [ep, \"  \"]", "[ep,", "missing or blank")]
    [InlineData("sourceKey: [ep, P-200]", "sourceKey: []", "[]", "Value should have at least 1 items.")]
    [InlineData("      patents: OPENED_BY", "      designs: OPENED_BY", "designs", "The definition has no entity 'designs'.")]
    [InlineData("sprk_assignedparalegal1: { fn: user_ref,", "sprk_mattername2: { fn: user_ref,", "sprk_mattername2", "has no column 'sprk_mattername2'")]
    [InlineData("sprk_assignedparalegal1: { fn: user_ref,", "sprk_assignedlawfirm2: { fn: user_ref,", "sprk_assignedlawfirm2", "The function 'user_ref' fills a lookup to a person, and the column 'sprk_assignedlawfirm2' of the table 'sprk_matter' is none.")]
    [InlineData("sprk_assignedparalegal1: { fn: user_ref,", "sprk_mattertype: { fn: user_ref,", "sprk_mattertype: {", "fills a lookup to a person")]
    [InlineData("sprk_assignedparalegal1: { fn: user_ref,", "sprk_matternumber: { fn: user_ref,", "sprk_matternumber", "fills a lookup to a person")]
    [InlineData("sprk_assignedparalegal1: { fn: user_ref,", "sprk_assignedparalegal1: { fn: copy,", "sprk_assignedparalegal1", "points at a record the job loads. Under 'fields' only 'user_ref' fills one, for a person")]
    [InlineData("sprk_assignedparalegal1: { fn: user_ref,", "sprk_assignedlawfirm2: { fn: copy,", "sprk_assignedlawfirm2", "points at a record the job loads. Under 'fields' only 'user_ref' fills one, for a person")]
    [InlineData("args: [PARALEGAL]", "args: [{ const: JSMITH }]", "const: JSMITH", "argument 1 must be a source column")]
    [InlineData("fn: parent_key, args: [CLIENT_ID]", "fn: user_ref, args: [CLIENT_ID]", "sprk_assignedlawfirm1", "The function 'user_ref' gives a person, not the name of a parent")]
    // Columns the server owns are in no descriptor, so no rule fills them.
    [InlineData("sprk_highpriority: {", "ownerid: {", "ownerid: {", "The table 'sprk_matter' has no column 'ownerid' that a mapping may fill.")]
    [InlineData("sprk_highpriority: {", "overriddencreatedon: {", "overriddencreatedon: {", "The table 'sprk_matter' has no column 'overriddencreatedon' that a mapping may fill.")]
    [InlineData("rule: sample_required", "rule: guess", "guess", "There is no quality rule 'guess'. The rules are: dateOrder, oneOf, range, required, sample_required.")]
    [InlineData("args: [sprk_mattername]", "args: [sprk_nosuchcolumn]", "sprk_nosuchcolumn", "The quality rule 'sample_required': it takes one column of the table.")]
    [InlineData("rule: sample_required, args: [sprk_mattername]", "rule: range, args: [sprk_nosuchcolumn, 1]", "sprk_nosuchcolumn", "The quality rule 'range': the table has no column 'sprk_nosuchcolumn'.")]
    [InlineData("rule: sample_required, args: [sprk_mattername]", "rule: range, args: [sprk_openeddate, 2026-02-01, 2026-01-01]", "2026-02-01", "The quality rule 'range': the lowest value is above the highest.")]
    [InlineData("rule: sample_required, args: [sprk_mattername]", "rule: range, args: [sprk_openeddate, \"\", soon]", "soon", "The quality rule 'range': argument 3 is neither a number nor a date such as 2026-01-31.")]
    [InlineData("rule: sample_required, args: [sprk_mattername]", "rule: range, severity: warn, args: [sprk_openeddate, 1]", "severity", "This member is not known here.")]
    [InlineData("rule: sample_required, args: [sprk_mattername]", "rule: oneOf, args: [sprk_mattername]", "oneOf", "The quality rule 'oneOf': it takes a column and at least one value.")]
    [InlineData("rule: sample_required, args: [sprk_mattername]", "rule: dateOrder, args: [sprk_openeddate, sprk_closed]", "sprk_closed", "The quality rule 'dateOrder': the table has no column 'sprk_closed'.")]
    // A rule names only a column that its entity fills: a mapped row has no other.
    [InlineData("rule: sample_required, args: [sprk_mattername]", "rule: sample_required, args: [sprk_closeddate]", "sprk_closeddate", "The quality rule 'sample_required': the entity 'patents' fills no column 'sprk_closeddate'.")]
    [InlineData("rule: sample_required, args: [sprk_mattername]", "rule: required, args: [sprk_mattername, sprk_closeddate]", "sprk_closeddate", "The quality rule 'required': the entity 'patents' fills no column 'sprk_closeddate'.")]
    [InlineData("rule: sample_required, args: [sprk_mattername]", "rule: range, args: [sprk_closeddate, 2026-01-01]", "sprk_closeddate", "The quality rule 'range': the entity 'patents' fills no column 'sprk_closeddate'.")]
    [InlineData("rule: sample_required, args: [sprk_mattername]", "rule: oneOf, args: [sprk_matternumber, A]", "sprk_matternumber", "The quality rule 'oneOf': the entity 'patents' fills no column 'sprk_matternumber'.")]
    [InlineData("rule: sample_required, args: [sprk_mattername]", "rule: dateOrder, args: [sprk_openeddate, sprk_closeddate]", "sprk_closeddate", "The quality rule 'dateOrder': the entity 'patents' fills no column 'sprk_closeddate'.")]
    [InlineData("rule: sample_required, args: [sprk_mattername]", "rule: required, args: [sprk_assignedlawfirm2]", "sprk_assignedlawfirm2", "The quality rule 'required': the entity 'patents' fills no column 'sprk_assignedlawfirm2'.")]
    [InlineData("key: [sprk_mattername,", "key: [sprk_nosuchcolumn,", "sprk_nosuchcolumn", "The table 'sprk_matter' has no column 'sprk_nosuchcolumn'")]
    [InlineData("  qualityRules:\n    patents:", "  qualityRules:\n    designs:", "    designs:", "The definition has no entity 'designs'.")]
    // Values a row's value is compared with, after trimming.
    [InlineData("values: { PEND: 1,", "values: { PEND: 1,\n        \"DONE \": 3,", "DONE", "This source value has white space around it")]
    [InlineData("values: { PEND: 1,", "values: { PEND: 1,\n        \"\\u00A0DONE\": 3,", "DONE", "This source value has white space around it")]
    [InlineData("values: { PAT: Patent,", "values: { PAT: Patent,\n        pat: Patent,", "pat: Patent", "in another case, and the list has 'ignoreCase: true'.")]
    [InlineData("values: { PAT: Patent,", "values: { \u00C9T: Patent,\n        \u00E9t: Patent,", "\u00E9t: Patent", "in another case, and the list has 'ignoreCase: true'.")]
    [InlineData("values: { PEND: 1,", "values: { PEND: 1,\n        \"\": 3,", "\"\": 3", "A code list has no entry for the empty text")]
    [InlineData("in: [TM]", "in: [TM,\n          ' SM']", "' SM'", "This source value has white space around it")]
    [InlineData("notIn: [DELETED, 9]", "notIn: [DELETED,\n          \"9\\t\"]", "\"9", "This source value has white space around it")]
    // Code lists: the list exists, fits the column it fills, and names no parent.
    [InlineData("sprk_highpriority: { fn: parse_bool, args: [URGENT, { const: [Y, 1] }, { const: [N, 0] }] }", "statuscode: { fn: code_list, args: [STATE, { const: states }] }", "const: states", "The definition has no code list 'states'.")]
    [InlineData("sprk_highpriority: { fn: parse_bool, args: [URGENT, { const: [Y, 1] }, { const: [N, 0] }] }", "sprk_billingstatus: { fn: code_list, args: [STATE, { const: status }] }", "sprk_billingstatus", "The code list 'status' is not for the column 'sprk_billingstatus' of the table 'sprk_matter'.")]
    [InlineData("sprk_eventname: { fn: copy, args: [ACTION] }", "statuscode: { fn: code_list, args: [ACTION, { const: status }] }", "const: status }]", "The code list 'status' is not for the column 'statuscode' of the table 'sprk_event'.")]
    [InlineData("sprk_highpriority: { fn: parse_bool, args: [URGENT, { const: [Y, 1] }, { const: [N, 0] }] }", "sprk_highpriority: { fn: code_list, args: [URGENT, { const: matter_type }] }", "sprk_highpriority", "The code list 'matter_type' is not for the column 'sprk_highpriority'")]
    [InlineData("sprk_highpriority: { fn: parse_bool, args: [URGENT, { const: [Y, 1] }, { const: [N, 0] }] }", "sprk_practicearea: { fn: code_list, args: [AREA, { const: matter_type }] }", "sprk_practicearea", "The code list 'matter_type' is not for the column 'sprk_practicearea'")]
    [InlineData("sprk_highpriority: { fn: parse_bool, args: [URGENT, { const: [Y, 1] }, { const: [N, 0] }] }", "statuscode: { fn: code_list, args: [STATE, status] }", "[STATE, status]", "argument 2, the list's name, must be a constant text")]
    [InlineData("sprk_highpriority: { fn: parse_bool, args: [URGENT, { const: [Y, 1] }, { const: [N, 0] }] }", "statuscode: { fn: code_list, args: [{ const: a }, { const: status }] }", "const: a", "argument 1 must be a source column")]
    [InlineData("fn: parent_key, args: [CLIENT_ID]", "fn: code_list, args: [CLIENT_ID, { const: status }]", "sprk_assignedlawfirm1", "The function 'code_list' gives a code, not the name of a parent")]
    [InlineData("fn: lower, args: [BILL_TO]", "fn: code_list, args: [BILL_TO, { const: status }]", "[BILL_TO", "The function 'code_list' gives a code, not the name of a parent")]
    // The source.
    [InlineData("system: legacy-ipms", "system: Legacy IPMS", "Legacy IPMS", "The source system must be a code of lower-case letters, digits and hyphens")]
    public void Load_OneMistake_ReportsItsLineAndReason(string text, string replacement, string marker, string reason)
    {
        var yaml = MappingFixture.With(text, replacement);

        ErrorsOf(yaml).Should().Contain(error => error.Line == MappingFixture.LineOf(yaml, marker) && error.Reason.Contains(reason, StringComparison.Ordinal));
    }

    /// <summary>A bound and a list keep the form the file writes: a date is no moment, and 1.50 is a number.</summary>
    [Theory]
    [InlineData("rule: range, args: [sprk_openeddate, 2026-01-01, 2026-12-31]", "sprk_openeddate|2026-01-01|2026-12-31")]
    [InlineData("rule: range, args: [sprk_openeddate, \"\", 1.50]", "sprk_openeddate||1.50")]
    [InlineData("rule: oneOf, args: [sprk_mattername, 007, no, true]", "sprk_mattername|007|no|true")]
    [InlineData("rule: dateOrder, args: [sprk_openeddate, sprk_closeddate]", "sprk_openeddate|sprk_closeddate")]
    // Filled by a field and by a relationship; a listed value is no column, also when a column has its name.
    [InlineData("rule: required, args: [sprk_mattername, sprk_assignedlawfirm1, sprk_billingfirm]", "sprk_mattername|sprk_assignedlawfirm1|sprk_billingfirm")]
    [InlineData("rule: oneOf, args: [sprk_mattername, sprk_matternumber]", "sprk_mattername|sprk_matternumber")]
    public void Load_AQualityRule_TakesItsArgumentsAsTheFileWritesThem(string rule, string arguments)
    {
        var yaml = MappingFixture.With("rule: sample_required, args: [sprk_mattername]", rule)
            .Replace("sprk_highpriority: {", "sprk_closeddate: { fn: copy, args: [CLOSED] }\n        sprk_highpriority: {", StringComparison.Ordinal);

        var result = _fixture.Loader.Load(yaml);

        result.Errors.Should().BeEmpty();
        result.Definition!.QualityRules["patents"].Checks.Should().ContainSingle().Which.Arguments.Should().Equal(arguments.Split('|'));
    }

    /// <summary>Every lookup of the shipped descriptors to a table that holds people or that gives access takes no <c>matchOn</c>; every other
    /// one does.</summary>
    [Fact]
    public void Load_MatchOn_IsRefusedOnEveryPersonAndEveryAccessGivingColumn_AndOnNoOther()
    {
        var tables = _fixture.Get<TableDescriptorRegistry>();
        var (refused, taken, late) = (new List<string>(), new List<string>(), new List<string>());
        foreach (var (table, lookup) in tables.All.SelectMany(table => table.ParentLookups.Where(l => !l.Reference).Select(l => (table, l))))
        {
            var result = _fixture.Loader.Load($$"""
                mapping:
                  name: Sample parents
                  source: { system: legacy-ipms, format: csv }
                  entities:
                    children: { table: {{table.Table}}, source: C, fields: { sprk_sourceid: { fn: source_key, args: [ID] } } }
                    parents: { table: {{lookup.TargetTable}}, source: P, order: 1, fields: { sprk_sourceid: { fn: source_key, args: [ID] } } }
                  relationships:
                    children:
                      {{lookup.Column}}: { parent: parents, matchOn: {{tables.Find(lookup.TargetTable)!.Columns[0]}}, fn: trim, args: [NAME] }
                """);
            var errors = result.Errors.Where(error => error.Code != BulkWriteCodes.DeferredColumnRefused).ToList();
            if (errors.Count < result.Errors.Count)
            {
                late.Add($"{table.Table}.{lookup.Column}");
            }

            (errors.Count == 0 ? taken : refused).Add($"{table.Table}.{lookup.Column}");
            result.Errors.Where(error => error.Line != 9).Should().BeEmpty();
        }

        var people = tables.All.SelectMany(table => table.ParentLookups.Where(l => l.TargetTable == "contact").Select(l => $"{table.Table}.{l.Column}"));
        var access = Spaarke.Dataverse.Invariants.RecordColumnSets.AccessConferringColumns
            .SelectMany(table => table.Value.Select(column => (table.Key, column.Column)))
            .Where(column => tables.Find(column.Key)?.Holds(column.Column) == true).Select(column => $"{column.Key}.{column.Column}");
        refused.Should().BeEquivalentTo(people.Union(access)).And.Contain("sprk_matter.sprk_assignedlawfirm1");
        taken.Should().Contain(["sprk_matter.sprk_billingfirm", "sprk_event.sprk_regardingmatter"]);
        late.Should().BeEquivalentTo(
            ["sprk_event.sprk_regardingevent", "sprk_event.sprk_regardingcommunication"],
            "every shipped lookup of the second pass that files its row is refused, and the organisation's contacts are not");
    }

    // ── Rules of the load ────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>A lookup of the second pass that files the row: refused whichever way the mapping fills it.</summary>
    [Theory]
    [InlineData("sprk_regardingevent", "sprk_event")]
    [InlineData("sprk_regardingcommunication", "sprk_communication")]
    public void Load_ADeferredLookupThatFilesTheRow_IsRefusedWithItsCode(string lookup, string target)
    {
        var yaml = $$"""
            mapping:
              name: Sample parents
              source: { system: legacy-ipms, format: csv }
              entities:
                children: { table: sprk_event, source: C, fields: { sprk_sourceid: { fn: source_key, args: [ID] } } }
                parents: { table: {{target}}, source: P, order: 1, fields: { sprk_sourceid: { fn: source_key, args: [ID] } } }
              relationships:
                children:
                  {{lookup}}: { parent: parents, fn: parent_key, args: [PARENT] }
            """;

        ErrorsOf(yaml).Should().Equal(new MappingLoadError(
            9, $"The lookup '{lookup}' of the table 'sprk_event' waits for the second pass, and only the first pass may fill it: it says what the record is filed under.",
            "onboarding.deferred_column_refused"));
    }

    /// <summary>No shipped descriptor leaves a column to the second pass that a trigger policy may test, so the test has one of its own. Both
    /// ways to fill it: a relationship, and a person by <c>user_ref</c>.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Load_ADeferredLookupThatATriggerPolicyMayTest_IsRefusedWithItsCode(bool isAField)
    {
        TableDescriptorFile[] files = [.. TableDescriptorFile.Embedded().Select(file => file.Name != "sprk_organization.json" ? file : file with
        {
            Json = file.Json.Replace("\"codeColumns\": [", "\"codeColumns\": [\"sprk_billingcontact\",", StringComparison.Ordinal),
        })];
        var loader = new MappingDefinitionLoader(
            new TableDescriptorRegistry(files, Spaarke.Dataverse.Invariants.RecordInvariants.Entries), _fixture.Functions, _fixture.Get<QualityRuleRegistry>());
        string Yaml(string column) => $$"""
            mapping:
              name: Sample parents
              source: { system: legacy-ipms, format: csv }
              entities:
                firms: { table: sprk_organization, source: F, fields: { sprk_sourceid: { fn: source_key, args: [ID] }{{(isAField ? $", {column}: {{ fn: user_ref, args: [CONTACT] }}" : "")}} } }
                people: { table: contact, source: P, fields: { sprk_sourceid: { fn: source_key, args: [ID] } } }
            {{(isAField
                ? "  users: { departedPolicy: { kind: placeholder, upn: departed@example.test }, map: { AOLD: { kind: contact, sourceKey: P-100 } } }"
                : $"  relationships: {{ firms: {{ {column}: {{ parent: people, fn: parent_key, args: [CONTACT] }} }} }}")}}
            """;

        var (tested, other) = (loader.Load(Yaml("sprk_billingcontact")).Errors, loader.Load(Yaml("sprk_primarycontact1")).Errors);

        tested.Should().ContainSingle().Which.Should().Match<MappingLoadError>(error =>
            error.Code == "onboarding.deferred_policy_column_refused" && error.Line == (isAField ? 5 : 7) && error.Reason.Contains("'sprk_billingcontact'"));
        other.Should().BeEmpty();
    }

    /// <summary>A captured message is never updated because a row matches it. Leaving it as it is, or asking a person, stays possible, and
    /// so does an update of another table.</summary>
    [Theory]
    [InlineData("sprk_communication", "update", true)]
    [InlineData("sprk_communication", "skip", false)]
    [InlineData("sprk_communication", "flag", false)]
    [InlineData("sprk_matter", "update", false)]
    public void Load_AnUpdateByAMatch_IsRefusedOnTheTablesThatNeverTakeOne(string table, string onMatch, bool isRefused)
    {
        var name = _fixture.Get<TableDescriptorRegistry>().Find(table)!.NameColumns[0];
        var yaml = $$"""
            mapping:
              name: Sample match
              source: { system: legacy-ipms, format: csv }
              entities:
                rows: { table: {{table}}, source: R, fields: { sprk_sourceid: { fn: source_key, args: [ID] }, {{name}}: { fn: trim, args: [NAME] } } }
              qualityRules:
                rows:
                  dedupe:
                    by_name: { key: [{{name}}], withinSource: flag, againstDataverse: {{onMatch}} }
            """;

        var errors = _fixture.Loader.Load(yaml).Errors;

        errors.Select(error => (error.Line, error.Code)).Should().Equal(isRefused ? [(9, "onboarding.match_update_refused")] : Array.Empty<(int, string?)>());
        Spaarke.Dataverse.Invariants.RecordInvariants.NeverUpdatedByAMatch.Should().Equal("sprk_communication");
    }

    /// <summary>A lookup to a user or a team, which no shipped descriptor has: whatever rule names it, the mapping is refused.</summary>
    [Theory]
    [InlineData("systemuser", "relationship: parent_key")]
    [InlineData("systemuser", "relationship: matchOn")]
    [InlineData("team", "relationship: parent_key")]
    [InlineData("team", "relationship: matchOn")]
    [InlineData("systemuser", "code list")]
    [InlineData("team", "code list")]
    [InlineData("systemuser", "field")]
    [InlineData("systemuser", "columns")]
    [InlineData("team", "field")]
    public void Load_LookupToAUserOrATeam_IsFilledByNoRule(string principal, string rule)
    {
        var files = TableDescriptorFile.Embedded().Select(file => file.Name != "sprk_matter.json" ? file : file with
        {
            Json = file.Json.Replace("\"parentLookups\": [", $$"""
                "parentLookups": [
                  { "column": "sprk_leadlawyer", "navigationProperty": "sprk_LeadLawyer", "targetTable": "{{principal}}", "targetEntitySet": "{{principal}}s", "reference": true },
                """, StringComparison.Ordinal),
        });
        var tables = new TableDescriptorRegistry(files, Spaarke.Dataverse.Invariants.RecordInvariants.Entries);
        tables.Find("sprk_matter")!.Holds("sprk_leadlawyer").Should().BeTrue();
        var how = rule == "relationship: matchOn" ? "matchOn: lastname, fn: trim" : "fn: parent_key";
        var yaml = $$"""
            mapping:
              name: Sample principals
              source: { system: legacy-ipms, format: csv }
              entities:
                people: { table: contact, source: P, fields: { sprk_sourceid: { fn: source_key, args: [ID] } } }
                matters: { table: sprk_matter, source: M, fields: { sprk_sourceid: { fn: source_key, args: [ID] } } }
            """ + "\n" + (rule == "code list"
                ? $$"""
                  codeLists:
                    lawyers: { target: { kind: reference, table: {{principal}}, matchColumn: domainname }, values: { A: a@example.test }, unmapped: reject }
                """
                : rule is "field" or "columns"
                ? $$"""
                    more:
                      { table: sprk_matter, source: M, order: 1, {{(rule == "field"
                            ? "fields: { sprk_sourceid: { fn: source_key, args: [ID] }, sprk_leadlawyer: { fn: copy, args: [LAWYER] } }"
                            : "fields: { sprk_sourceid: { fn: source_key, args: [ID] } }, columns: { LAWYER: sprk_leadlawyer }")}} }
                """
                : $$"""
                  relationships:
                    matters: { sprk_leadlawyer: { parent: people, {{how}}, args: [LAWYER] } }
                """);

        var result = new MappingDefinitionLoader(tables, _fixture.Functions, _fixture.Get<QualityRuleRegistry>()).Load(yaml);

        result.Definition.Should().BeNull();
        result.Errors.Should().ContainSingle().Which.Should().Match<MappingLoadError>(error => error.Line == 8)
            .And.Match<MappingLoadError>(error => error.Reason.Contains("no ", StringComparison.Ordinal) && error.Reason.Contains("The section 'users'", StringComparison.Ordinal));
    }

    [Fact]
    public void Load_UserRefWithoutAUsersSection_FailsOnItsLine()
    {
        var all = MappingFixture.Definition;
        var yaml = all[..all.IndexOf("  users:\n", StringComparison.Ordinal)] + all[all.IndexOf("  qualityRules:\n", StringComparison.Ordinal)..];

        ErrorsOf(yaml).Should().Equal(new MappingLoadError(
            MappingFixture.LineOf(yaml, "[PARALEGAL]"), "The function 'user_ref' needs the 'users' section, which the definition does not have."));
    }

    [Fact]
    public void Load_DepartedUserWithoutASourceKey_NeedsThePlaceholderPolicy()
    {
        var placeholder = MappingFixture.With("kind: departed, sourceKey: [ep, P-200]", "kind: departed");
        var contact = placeholder.Replace("{ kind: placeholder, upn: departed@example.test }", "{ kind: contact }", StringComparison.Ordinal);

        var loaded = _fixture.Loader.Load(placeholder);
        loaded.Errors.Should().BeEmpty();
        loaded.Definition!.Users!.Map["BGONE"].Should().Be(new MappedUser(MappedUserKind.Departed, null));
        ErrorsOf(contact).Should().Equal(new MappingLoadError(
            MappingFixture.LineOf(contact, "BGONE"), "The departed policy gives a contact, so this departed user needs a 'sourceKey'."));
    }

    [Fact]
    public void Load_PlaceholderPolicyWithoutAUpn_ReportsTheUpnOnly()
    {
        var yaml = MappingFixture.With("kind: departed, sourceKey: [ep, P-200]", "kind: departed")
            .Replace("{ kind: placeholder, upn: departed@example.test }", "{ kind: placeholder }", StringComparison.Ordinal);

        ErrorsOf(yaml).Should().ContainSingle().Which.Reason.Should().Contain("upn");
    }

    [Fact]
    public void Load_ShippedDescriptors_HoldNoColumnTheServerOwns()
    {
        var owned = Spaarke.Dataverse.Invariants.RecordColumnSets.CommonServerOwnedColumns;

        owned.Should().Contain(["ownerid", "overriddencreatedon"]);
        _fixture.Get<TableDescriptorRegistry>().All.Should().OnlyContain(table => !owned.Any(table.Holds));
    }

    [Fact]
    public void Load_CodeListsForTheirColumns_AreARuleOfTheField()
    {
        var yaml = MappingFixture.With(
            "sprk_highpriority: { fn: parse_bool, args: [URGENT, { const: [Y, 1] }, { const: [N, 0] }] }",
            "statuscode: { fn: code_list, args: [STATE, { const: status }] }\n        sprk_mattertype: { fn: code_list, args: [TYPE, { const: matter_type }] }");

        var result = _fixture.Loader.Load(yaml);

        result.Errors.Should().BeEmpty();
        result.Definition!.Entities.Single(entity => entity.Name == "patents").Fields
            .Where(field => field.Rule.Function == "code_list").Select(field => field.Column).Should().Equal("sprk_mattertype", "statuscode");
    }

    [Fact]
    public void Load_CodeListKeys_AreFoundByTheListsOwnComparison()
    {
        var yaml = MappingFixture.With("values: { PEND: 1,", "values: { PEND: 1, pend: 3, 1.0: 4,");

        var result = _fixture.Loader.Load(yaml);

        result.Errors.Should().BeEmpty("the list compares exactly");
        var exact = result.Definition!.CodeLists["status"].Values;
        exact["pend"].Should().Be(3L);
        exact["1.0"].Should().Be(4L);
        exact.ContainsKey("1").Should().BeFalse();
        result.Definition.CodeLists["matter_type"].Values["pat"].Should().Be("Patent", "the list has 'ignoreCase: true'");
    }

    [Fact]
    public void Load_FileWithAByteOrderMark_IsTheSameDefinition()
    {
        var bad = MappingFixture.With("fn: trim", "fn: shout");

        _fixture.Loader.Load("\uFEFF" + MappingFixture.Definition).Errors.Should().BeEmpty();
        ErrorsOf("\uFEFF" + bad).Should().Equal(ErrorsOf(bad));
        ErrorsOf("\uFEFF").Should().Equal(new MappingLoadError(1, "The file is empty."));
    }

    [Fact]
    public void Load_ParentKeyWithAnotherConstantThanTheParentsKey_IsAnError()
    {
        const string key = "sprk_sourceid: { fn: source_key, args: [{ const: EP }, CLIENT_ID] }";
        var good = MappingFixture.With("sprk_sourceid: { fn: source_key, args: [CLIENT_ID] }", key)
            .Replace("fn: parent_key, args: [CLIENT_ID]", "fn: parent_key, args: [{ const: EP }, CLIENT_ID]", StringComparison.Ordinal);
        var bad = good.Replace("fn: parent_key, args: [{ const: EP }", "fn: parent_key, args: [{ const: US }", StringComparison.Ordinal);

        _fixture.Loader.Load(good).Errors.Should().BeEmpty();
        ErrorsOf(bad).Should().ContainSingle().Which.Line.Should().Be(MappingFixture.LineOf(bad, "const: US"));
    }

    private const string Automated = "00000000-0000-0000-0000-0000000000a1";

    private static string WithAutomations(string section) => MappingFixture.With("  qualityRules:\n", $"  automations: {section}\n\n  qualityRules:\n");

    private static string OneAutomation(string rest, string id = Automated, string? fingerprint = null) =>
        WithAutomations($"{{ items: {{ {id}: {{ fingerprint: {fingerprint ?? new string('a', 64)}, {rest} }} }} }}");

    [Fact]
    public void Load_Automations_AreReadByTheirIds_AndAbsentMeansNothingIsSaid()
    {
        const string Later = "00000000-0000-0000-0000-0000000000a2";
        var hash = new string('a', 64);

        var result = _fixture.Loader.Load(WithAutomations(
            $"{{ cloudFlows: suppressed, items: {{ {Automated}: {{ fingerprint: {hash}, disposition: harmless, reason: It fills a free text. }}, "
            + $"{Later}: {{ fingerprint: {hash}, disposition: deferred, reason: It sends a notice., later: One notice for the batch., step: post-load pass }} }} }}"));

        result.Errors.Should().BeEmpty();
        result.Definition!.Automations.SuppressesCloudFlows.Should().BeTrue();
        result.Definition.Automations.Items.Should().BeEquivalentTo(new Dictionary<Guid, AutomationDisposition>
        {
            [new Guid(Automated)] = new(hash, false, "It fills a free text.", null, null),
            [new Guid(Later)] = new(hash, true, "It sends a notice.", "One notice for the batch.", "post-load pass"),
        });
        _fixture.Loader.Load(MappingFixture.Definition).Definition!.Automations.Should().BeSameAs(AutomationDispositions.None);
    }

    [Theory]
    [InlineData("{ cloudFlows: harmless }")]
    [InlineData("{ cloudFlows: true }")]
    [InlineData("{ all: harmless }")]
    [InlineData("{}")]
    public void Load_AutomationsInAnotherShape_AreRefused(string section) => ErrorsOf(WithAutomations(section)).Should().NotBeEmpty();

    [Theory]
    [InlineData("disposition: suppressed, reason: x")]
    [InlineData("disposition: harmless")]
    [InlineData("disposition: harmless, reason: ' '")]
    [InlineData("disposition: harmless, reason: x, later: y")]
    [InlineData("disposition: harmless, reason: x, step: y")]
    [InlineData("disposition: deferred, reason: x")]
    [InlineData("disposition: deferred, reason: x, later: y")]
    [InlineData("disposition: deferred, reason: x, step: y")]
    [InlineData("disposition: deferred, reason: x, later: ' ', step: y")]
    [InlineData("reason: x")]
    public void Load_AnAutomationWithoutAWholeAnswer_IsRefused(string answer) => ErrorsOf(OneAutomation(answer)).Should().NotBeEmpty();

    [Theory]
    [InlineData("'*'", null)]
    [InlineData("00000000-0000-0000-0000-0000000000A1", null)]
    [InlineData(Automated, "abc")]
    public void Load_AnAutomationWithoutAnIdOrAFingerprint_IsRefused(string id, string? fingerprint) =>
        ErrorsOf(OneAutomation("disposition: harmless, reason: x", id, fingerprint)).Should().NotBeEmpty();

    // The file comes from a customer: whatever it holds, the outcome is a line and a reason.
    [Theory]
    [InlineData("mapping: !!python/object:os.system x", 1, "A type tag (!) is not allowed.")]
    [InlineData("a: 1\nmapping: !local {}", 2, "A type tag (!) is not allowed.")]
    [InlineData("a: &x [1]\nb: 1", 1, "An anchor (&) or alias (*) is not allowed.")]
    [InlineData("a: 1\nb: *x", 2, "An anchor (&) or alias (*) is not allowed.")]
    [InlineData("a: 1\nb: 2\na: 3", 3, "This key already stands on line 1.")]
    [InlineData("a: 1\n---\nb: 2", 2, "The file holds a second YAML document")]
    [InlineData("a: 1\n[b, c]: 2", 2, "A key must be a single value.")]
    [InlineData("a: 1\nb: [1, 2", 2, "The YAML cannot be read.")]
    [InlineData("a: 1\nb: \"\\UFFFFFFFF\"", 2, "The YAML cannot be read.")]
    [InlineData("a: 1\nb: [ #x]\nc: 2", 2, "The YAML cannot be read.")]
    [InlineData("a: 1\nb: x\0c: y", 2, "The file holds a NUL character")]
    [InlineData("a: 1\nb: \"\\uD83D\"", 2, "The YAML cannot be read.")]
    [InlineData("", 1, "The file is empty.")]
    [InlineData("# only a comment\n---\n", 1, "The file is empty.")]
    [InlineData("just a sentence", 1, "Value is \"string\" but should be \"object\".")]
    public void Load_FileThatIsNoPlainYaml_ReportsItsLineAndNeverThrows(string yaml, int line, string reason) =>
        ErrorsOf(yaml).Should().Contain(error => error.Line == line && error.Reason.StartsWith(reason, StringComparison.Ordinal));

    // An attribute cannot hold half a pair, so < and > stand for the two halves.
    [Theory]
    [InlineData("a: 1\nb: x<\nc: y", 2)]
    [InlineData("a: 1\nb: >", 2)]
    [InlineData("a: 1\nb: 1\nc: ><", 3)]
    [InlineData("a: <>\nb: <<>", 2)]
    public void Load_HalfASurrogatePair_ReportsItsLine(string yaml, int line) =>
        ErrorsOf(yaml.Replace('<', '\uD83D').Replace('>', '\uDE00')).Should().Equal(
            new MappingLoadError(line, "The file holds one half of a surrogate pair, so it is not a UTF-8 text file."));

    [Fact]
    public void Load_CharacterOfTwoHalves_IsText() =>
        _fixture.Loader.Load(MappingFixture.With("Sample practice", "\U0001F600 \U0001F600")).Definition!.Name.Should().Be("\U0001F600 \U0001F600");

    [Fact]
    public void Load_AliasesThatWouldExpandWithoutBoundOrDeepNesting_AreRefusedAtOnce()
    {
        var bomb = "a0: &a0 [x, x]\n" + string.Concat(Enumerable.Range(1, 60).Select(i => $"a{i}: &a{i} [*a{i - 1}, *a{i - 1}, *a{i - 1}]\n"));
        var deep = "a:\n" + new string('[', 100_000);

        ErrorsOf(bomb).Should().Contain(error => error.Line == 61 && error.Reason.StartsWith("An anchor (&)", StringComparison.Ordinal));
        ErrorsOf(deep).Should().ContainSingle().Which.Should().Be(new MappingLoadError(2, "The YAML cannot be read. It is nested deeper than 32 levels."));
    }

    [Fact]
    public void Load_MistakesAtCustomerValues_NameTheLineAndNeverTheValue()
    {
        const string value = "Confidential Client";
        var yaml = MappingFixture.With("JSMITH: { kind: systemuser, upn: j.smith@example.test }", $"\"{value}\": {{ kind: \"{value}\", upn: \"{value}\" }}")
            .Replace("AOLD: { kind: contact, sourceKey: P-100 }", $"\"{value}\": {{ kind: contact }}", StringComparison.Ordinal)
            .Replace("PEND: 1", $"\"{value}\": [\"{value}\"]", StringComparison.Ordinal)
            .Replace("in: [TM]", $"in: \"{value}\"", StringComparison.Ordinal)
            .Replace("{ const: UTC }", $"{{ const: \"{value}\" }}", StringComparison.Ordinal)
            .Replace("name: Sample practice", $"name: [\"{value}\"]", StringComparison.Ordinal);

        var errors = ErrorsOf(yaml);

        errors.Should().HaveCountGreaterThanOrEqualTo(6);
        errors.Should().OnlyContain(error => !error.Reason.Contains("Confidential", StringComparison.OrdinalIgnoreCase));
        ErrorsOf(yaml + "\n\"" + value).Should().OnlyContain(error => !error.Reason.Contains("Confidential", StringComparison.OrdinalIgnoreCase));
        _fixture.Logs.Lines.Should().BeEmpty();
    }

    [Theory]
    [InlineData("007", "007")]
    [InlineData("no", "no")]
    [InlineData("2026-01-02", "2026-01-02")]
    [InlineData("1e3", "1e3")]
    [InlineData("\"12\"", "12")]
    [InlineData("true", true)]
    [InlineData("12", 12L)]
    [InlineData("12.0", 12L)]
    public void Load_ConstantOfAnyForm_KeepsACodeAsTheFileWritesIt(string written, object expected)
    {
        var yaml = MappingFixture.With("{ fn: copy, args: [ACTION] }", $"{{ fn: constant, args: [{{ const: {written} }}] }}");

        var result = _fixture.Loader.Load(yaml);

        result.Errors.Should().BeEmpty();
        result.Definition!.Entities.Single(entity => entity.Name == "sprk_event").Fields.Single(field => field.Column == "sprk_eventname")
            .Rule.Arguments.Should().Equal(new TransformArgument(null, expected));
    }

    [Fact]
    public void Load_ManyAtOnceInAnotherCulture_GivesEachItsOwnErrors()
    {
        var bad = MappingFixture.With("ignoreCase: true", "ignoreCase: 1.5");
        var expected = ErrorsOf(bad);

        var results = Enumerable.Range(0, 64).AsParallel().WithDegreeOfParallelism(8).Select(i =>
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("tr-TR");
            return (Good: i % 2 == 0, Result: _fixture.Loader.Load(i % 2 == 0 ? MappingFixture.Definition : bad));
        }).ToList();

        results.Should().OnlyContain(r => r.Good ? r.Result.Errors.Count == 0 : r.Result.Errors.SequenceEqual(expected));
    }
}
