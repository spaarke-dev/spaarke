using System.Collections.Frozen;
using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse.Invariants;
using Sprk.Bff.Api.Services.RecordCreation;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Dataverse.Invariants;

/// <summary>
/// Contract §2.5 parity for row 1 (server-owned columns, data-onboarding task 015 step 4a): each corpus row goes through the BFF
/// single path's step 2 (<see cref="RecordCreationService.CallerBlockedColumnRefusal"/>) AND the bulk path
/// (<see cref="RecordInvariantRegistry"/> over <see cref="RecordInvariants.Entries"/>). Both must give the expected decision, the
/// same code and the same column. The stated difference has its own test: the autonumber column (Q-F3). <c>ownerid</c> is
/// judged by provenance: the writer's own bind on a bulk Create is not the source's; a source naming it is refused.
/// </summary>
/// <remarks>
/// <para>Each row states its expected outcome, so a change to the shared rule that both paths follow (for example dropping the
/// common set) fails here too, not only a difference between the paths.</para>
/// <para>The bulk side is built as the Create seam builds it (<see cref="WithTheWritersOwnerBind"/>): the writer declares the
/// source's columns (<see cref="InvariantRow.SuppliedColumns"/>) and then binds <c>ownerid</c>, which the check therefore does
/// not judge. The BFF side keeps the payload as the caller sent it, because the BFF binds the owner after step 2.</para>
/// <para>Six tables (<see cref="RecordColumnSets.R1TableColumnPolicies"/>): <c>sprk_organization</c> has no
/// <c>RecordTableRule</c> yet (Q-F5), so it has no policy and is not in the corpus.</para>
/// <para>Route A (step 4 plan): until the writer-level parity tests land, the bulk side is the registry, not
/// <c>BulkRecordWriter</c>. Pure functions and an in-memory registry with no loaders: <c>tests/unit/domain/**</c>.</para>
/// </remarks>
public class InvariantParityTests
{
    private const string Blocked = ServerOwnedColumnRule.BlockedColumnCode;
    private const string WriterOnly = ServerOwnedColumnRule.WriterOnlyColumnCode;

    private static readonly InvariantWriteContext Context = new(
        new InvariantPrincipal.Migration("migration", Guid.Parse("30000000-0000-0000-0000-000000000003"),
            Guid.Parse("10000000-0000-0000-0000-000000000001"), null),
        "corr-parity");

    private static readonly RecordInvariantRegistry Registry = new(RecordInvariants.Entries, []);

    /// <summary>table, payload columns, expected code (null = accepted), expected column.</summary>
    public static TheoryData<string, string[], string?, string?> Corpus() => new()
    {
        // contact
        { "contact", ["firstname", "lastname", "emailaddress1"], null, null },
        { "contact", ["firstname", "owningteam"], Blocked, "owningteam" },
        { "contact", ["firstname", "sprk_createdbyperson"], Blocked, "sprk_createdbyperson" },

        // sprk_matter: table-owned (the secure-root columns), common, creator person.
        { "sprk_matter", ["sprk_mattername", "sprk_description"], null, null },
        { "sprk_matter", ["sprk_mattername", "sprk_containerid"], Blocked, "sprk_containerid" },
        { "sprk_matter", ["sprk_mattername", "sprk_securitybu"], Blocked, "sprk_securitybu" },
        { "sprk_matter", ["sprk_mattername", "sprk_accesspermission"], Blocked, "sprk_accesspermission" },
        { "sprk_matter", ["sprk_mattername", "modifiedby"], Blocked, "modifiedby" },
        { "sprk_matter", ["sprk_mattername", "sprk_createdbyperson"], Blocked, "sprk_createdbyperson" },
        { "sprk_matter", ["createdon", "sprk_containerid"], Blocked, "sprk_containerid" },

        // sprk_project
        { "sprk_project", ["sprk_projectname"], null, null },
        { "sprk_project", ["sprk_projectname", "sprk_accesspermission"], Blocked, "sprk_accesspermission" },
        { "sprk_project", ["sprk_projectname", "owningteam"], Blocked, "owningteam" },
        { "sprk_project", ["sprk_projectname", "sprk_createdbyperson"], Blocked, "sprk_createdbyperson" },

        // sprk_event: common, creator person, the engine's writer-only stamps.
        { "sprk_event", ["sprk_eventname", "sprk_duedate", "sprk_source"], null, null },
        { "sprk_event", ["sprk_eventname", "createdonbehalfby"], Blocked, "createdonbehalfby" },
        { "sprk_event", ["sprk_eventname", "sprk_createdbyperson"], Blocked, "sprk_createdbyperson" },
        { "sprk_event", ["sprk_eventname", "sprk_rulekey"], WriterOnly, "sprk_rulekey" },
        { "sprk_event", ["sprk_eventname", "sprk_officetimezone"], WriterOnly, "sprk_officetimezone" },
        { "sprk_event", ["sprk_rulekey", "modifiedon"], Blocked, "modifiedon" },

        // sprk_communication: its access record (table-owned), common, creator person, the BFF-owned columns.
        { "sprk_communication", ["sprk_subject", "sprk_body"], null, null },
        { "sprk_communication", ["sprk_subject", "sprk_accessinheritance"], Blocked, "sprk_accessinheritance" },
        { "sprk_communication", ["sprk_subject", "owninguser"], Blocked, "owninguser" },
        { "sprk_communication", ["sprk_subject", "sprk_createdbyperson"], Blocked, "sprk_createdbyperson" },
        { "sprk_communication", ["sprk_subject", "sprk_sentby"], Blocked, "sprk_sentby" },
        { "sprk_communication", ["sprk_subject", "sprk_communicationthread"], Blocked, "sprk_communicationthread" },
        { "sprk_communication", ["sprk_sentby", "sprk_accessinheritance"], Blocked, "sprk_accessinheritance" },

        // sprk_document: its access record, common, creator person.
        { "sprk_document", ["sprk_documentname", "sprk_accesspermission"], null, null },
        { "sprk_document", ["sprk_documentname", "sprk_accessinheritance"], Blocked, "sprk_accessinheritance" },
        { "sprk_document", ["sprk_documentname", "importsequencenumber"], Blocked, "importsequencenumber" },
        { "sprk_document", ["sprk_documentname", "sprk_createdbyperson"], Blocked, "sprk_createdbyperson" },
    };

    [Theory]
    [MemberData(nameof(Corpus))]
    public async Task BothPaths_GiveTheExpectedDecision_CodeAndColumn(
        string table, string[] columns, string? expectedCode, string? expectedColumn)
    {
        var row = Row(table, columns);

        var bff = RecordCreationService.CallerBlockedColumnRefusal(RecordTableRules.Get(table), table, row.Attributes.Keys.ToList());
        var bulk = (await Registry.EvaluateAsync(table, [WithTheWritersOwnerBind(row)], Context)).Single();

        if (expectedCode is null)
        {
            bff.Should().BeNull("the single path accepts the row");
            bulk.IsAccepted.Should().BeTrue("the bulk path accepts the row");
            return;
        }

        bff.Should().NotBeNull("the single path refuses the row");
        bff!.Kind.Should().Be(RecordCreationRefusalKind.BlockedColumn);
        bff.Code.Should().Be(expectedCode);
        bff.Detail.Should().Contain(expectedColumn!);

        bulk.IsAccepted.Should().BeFalse("the bulk path rejects the row");
        bulk.Code.Should().Be(bff.Code, "contract §2.5: the same code on both paths");
        bulk.Column.Should().Be(expectedColumn);
    }

    [Theory]
    [InlineData("sprk_matter", "sprk_matternumber")]
    [InlineData("sprk_project", "sprk_projectnumber")]
    [InlineData("sprk_event", "sprk_eventnumber")]
    public async Task TheAutonumberColumn_IsTheOneStatedDifference_RefusedOnTheBff_AcceptedOnTheBulkPath(string table, string number)
    {
        var row = Row(table, ["sprk_name", number]);

        var bff = RecordCreationService.CallerBlockedColumnRefusal(RecordTableRules.Get(table), table, row.Attributes.Keys.ToList());
        var bulk = (await Registry.EvaluateAsync(table, [WithTheWritersOwnerBind(row)], Context)).Single();

        bff.Should().NotBeNull("the platform fills the number on a single-path create");
        bff!.Code.Should().Be(Blocked);
        bff.Detail.Should().Contain(number);
        bulk.IsAccepted.Should().BeTrue("the bulk path keeps legacy numbers (Q-F3)");
    }

    [Fact]
    public async Task OnUpdate_ThePayloadIsJudged_NotTheStoredRowsServerOwnedColumns()
    {
        var stored = Row("sprk_matter", ["sprk_mattername", "createdon", "ownerid", "sprk_containerid"]);

        var ordinary = new InvariantRow(Row("sprk_matter", ["sprk_description"]), InvariantOperation.Update(stored));
        var naming = new InvariantRow(Row("sprk_matter", ["sprk_description", "createdon"]), InvariantOperation.Update(stored));
        var decisions = await Registry.EvaluateAsync("sprk_matter", [ordinary, naming], Context);

        decisions[0].IsAccepted.Should().BeTrue("the stored row's own server-owned columns are not this write's");
        decisions[1].Code.Should().Be(Blocked);
        decisions[1].Column.Should().Be("createdon");
    }

    [Theory]
    [InlineData("contact")]
    [InlineData("sprk_matter")]
    [InlineData("sprk_event")]
    public async Task OwnerId_IsJudgedByProvenance_TheWritersBindPasses_ASourceNamingItIsRefusedOnCreateAndUpdate(string table)
    {
        var source = Row(table, ["sprk_name"]);
        var named = Row(table, ["sprk_name", "ownerid"]);

        RecordCreationService.CallerBlockedColumnRefusal(RecordTableRules.Get(table), table, named.Attributes.Keys.ToList())!
            .Code.Should().Be(Blocked, "a caller's payload never names the owner");

        var bound = (await Registry.EvaluateAsync(table, [WithTheWritersOwnerBind(source)], Context)).Single();
        bound.IsAccepted.Should().BeTrue("the writer's own ownerid bind is not in the declared source columns");

        var sourceNamed = (await Registry.EvaluateAsync(table, [WithTheWritersOwnerBind(named)], Context)).Single();
        sourceNamed.Code.Should().Be(Blocked, "the source named ownerid, so it is in the declared source columns");
        sourceNamed.Column.Should().Be("ownerid");

        var undeclared = (await Registry.EvaluateAsync(
            table, [WithTheWritersOwnerBind(source) with { SuppliedColumns = null }], Context)).Single();
        undeclared.Code.Should().Be(Blocked, "fail closed: a Create with no declaration judges every key, the bind included");
        undeclared.Column.Should().Be("ownerid");

        var update = (await Registry.EvaluateAsync(
            table, [new InvariantRow(named, InvariantOperation.Update(Row(table, ["sprk_name"])))], Context)).Single();
        update.Code.Should().Be(Blocked, "the Update builder never binds ownerid, so a payload naming it is refused");
        update.Column.Should().Be("ownerid");
    }

    [Fact]
    public void AnInjectedRuleWithAWriterOnlyColumnTheRegistrysLacks_IsRefused_NotAccepted()
    {
        // The shared rule is asked over the injected rule's policy and reports WriterOnly; RecordTableRules.RefuseWriterOnlyColumns
        // asks the registry's rule, which lacks the column and answers null. Fail closed: refuse, with the shared writer-only code.
        var injected = RecordTableRules.Get("sprk_matter") with
        {
            WriterOnlyColumns = new HashSet<string>(["sprk_injectedstamp"], StringComparer.OrdinalIgnoreCase),
        };
        RecordTableRules.RefuseWriterOnlyColumns("sprk_matter", ["sprk_injectedstamp"]).Should().BeNull("the registry's own rule lacks it");

        var refusal = RecordCreationService.CallerBlockedColumnRefusal(injected, "matter", ["sprk_mattername", "sprk_InjectedStamp"]);

        refusal.Should().NotBeNull("a writer-only hit is never accepted");
        refusal!.Kind.Should().Be(RecordCreationRefusalKind.BlockedColumn);
        refusal.Code.Should().Be(ServerOwnedColumnRule.WriterOnlyColumnCode);
        refusal.Detail.Should().Contain("sprk_injectedstamp");
    }

    [Fact]
    public void AnInjectedRuleThatLeavesOutTheTablesWriterOnlyColumns_StillRefusesThem()
    {
        // field-mapping-r1 review F1: as before the move, the registry's writer-only check is asked whatever rule is passed, so an
        // injected sprk_event rule with no WriterOnlyColumns still refuses an engine stamp, with the registry's writer-only code.
        var injected = RecordTableRules.Get("sprk_event") with
        {
            WriterOnlyColumns = new HashSet<string>(StringComparer.OrdinalIgnoreCase),
        };
        var expected = RecordTableRules.RefuseWriterOnlyColumns("sprk_event", ["sprk_runid"]);
        expected.Should().NotBeNull("sprk_runid is an engine stamp the registry's event rule refuses");

        var refusal = RecordCreationService.CallerBlockedColumnRefusal(injected, "event", ["sprk_eventname", "sprk_runid"]);

        refusal.Should().NotBeNull("an engine stamp is never accepted, whatever rule was injected");
        refusal!.Kind.Should().Be(RecordCreationRefusalKind.BlockedColumn);
        refusal.Code.Should().Be(expected!.RefusalCode);
    }

    /// <summary>
    /// The Create seam's row, as the writer builds it: it declares the source's columns
    /// (<see cref="InvariantRow.SuppliedColumns"/>, the source's keys) FIRST, then copies them and binds its own <c>ownerid</c>.
    /// </summary>
    private static InvariantRow WithTheWritersOwnerBind(Entity source)
    {
        var supplied = source.Attributes.Keys.ToFrozenSet(StringComparer.OrdinalIgnoreCase);
        var row = new Entity(source.LogicalName);
        foreach (var attribute in source.Attributes)
            row[attribute.Key] = attribute.Value;
        row["ownerid"] = new EntityReference("systemuser", Guid.Parse("10000000-0000-0000-0000-000000000001"));
        return new InvariantRow(row, InvariantOperation.Create) { SuppliedColumns = supplied };
    }

    private static Entity Row(string table, IEnumerable<string> columns)
    {
        var row = new Entity(table);
        foreach (var column in columns)
            row[column] = "value";
        return row;
    }
}
