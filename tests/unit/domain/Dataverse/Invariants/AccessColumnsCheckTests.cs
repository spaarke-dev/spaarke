using System.Collections.Frozen;
using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse.Invariants;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.RecordCreation;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Dataverse.Invariants;

/// <summary>
/// Contract row 2 on the bulk path (<see cref="AccessColumnsCheck"/>, data-onboarding task 015 slice 4b commit 4): its per-table
/// inputs pinned against the BFF's, and the registered entries through <see cref="RecordInvariantRegistry"/>.
/// </summary>
/// <remarks>
/// <para><b>Inputs pinned (the job cannot reference the BFF).</b> <see cref="RecordColumnSets.R1SecureRootTables"/> equals the
/// BFF's <c>InheritedAccessPermission.SecureRootColumns</c> keys restricted to the R1 tables;
/// <see cref="RecordColumnSets.R1TableAccessColumns"/> equals the BFF's <c>InheritedAccessPermission.AccessColumns[table]</c> (or
/// the empty set) for each R1 table; each R1 policy's writer-only set equals the BFF's <c>RecordTableRule.WriterOnlyColumns</c>.
/// An edit on either side fails here until the other side follows.</para>
/// <para><b>Registry-level census stand-in (uac-r2 clarification b).</b> Until <c>BulkRecordWriter</c> reaches master, these tests
/// go through <c>new RecordInvariantRegistry(RecordInvariants.Entries, …)</c>: an R1 Create or Update naming a row-2 column is
/// refused with the row-2 code; a column row 1 owns keeps row 1's code (order); the Create seam's owner bind passes row 2; an
/// Update naming <c>ownerid</c> is refused.</para>
/// <para>Pure functions and an in-memory registry with no loaders: <c>tests/unit/domain/**</c> (ADR-038 §2 path 6).</para>
/// </remarks>
public class AccessColumnsCheckTests
{
    private static readonly string[] R1Tables =
        ["contact", "sprk_matter", "sprk_project", "sprk_event", "sprk_communication", "sprk_document"];

    private static readonly InvariantWriteContext Context = new(
        new InvariantPrincipal.Migration("migration", Guid.Parse("30000000-0000-0000-0000-000000000003"),
            Guid.Parse("10000000-0000-0000-0000-000000000001"), null),
        "corr-row-2")
    {
        LoadingIdentityId = OwnerFixture.LoadingIdentity,
    };

    // Slice 4c: every entry, with row 10's taken fact loaded (no event number is taken), so a Create of a number table that
    // carries a legacy number (Create) is decided by rows 1 and 2 here.
    private static readonly RecordInvariantRegistry Registry = RecordNumberFixture.Registry;

    // ── The per-table inputs, pinned against the BFF ──────────────────────────────────────────────────────────────────

    [Fact]
    public void TheR1SecureRootTables_AreTheBffsSecureRoots_RestrictedToTheR1Tables()
    {
        var bffRoots = InheritedAccessPermission.SecureRootColumns.Keys
            .Where(table => R1Tables.Contains(table, StringComparer.OrdinalIgnoreCase));

        RecordColumnSets.R1SecureRootTables.Should().BeEquivalentTo(bffRoots);
        RecordColumnSets.R1SecureRootTables.Should().BeEquivalentTo(["sprk_matter", "sprk_project"]);
        RecordColumnSets.R1SecureRootTables.Contains("SPRK_Matter").Should().BeTrue("tables match in any case");
    }

    [Theory]
    [InlineData("contact")]
    [InlineData("sprk_matter")]
    [InlineData("sprk_project")]
    [InlineData("sprk_event")]
    [InlineData("sprk_communication")]
    [InlineData("sprk_document")]
    public void EachR1TablesAccessColumns_EqualTheBffsEntry(string table)
    {
        var bff = InheritedAccessPermission.AccessColumns.TryGetValue(table, out var columns) ? columns : new HashSet<string>();

        RecordColumnSets.R1TableAccessColumns[table].Should().BeEquivalentTo(bff, "{0}'s access columns", table);
    }

    [Fact]
    public void TheR1TableAccessColumns_AreExactlyTheR1Tables_AndTheContactsAndCommunicationsSetsAreTheSharedOnes()
    {
        RecordColumnSets.R1TableAccessColumns.Keys.Should().BeEquivalentTo(R1Tables);
        RecordColumnSets.R1TableAccessColumns.ContainsKey("sprk_organization").Should().BeFalse("not an R1 table (Q-F5)");
        RecordColumnSets.R1TableAccessColumns["contact"].Should().BeSameAs(RecordColumnSets.ContactAccessColumns);
        RecordColumnSets.R1TableAccessColumns["sprk_communication"].Should().BeSameAs(RecordColumnSets.CommunicationAccessColumns);
        RecordColumnSets.CommunicationAccessColumns.Should().BeEquivalentTo(
            [Sprk.Bff.Api.Services.Communication.CommunicationInternalOnlyFloor.InternalOnlyField, RecordColumnSets.MonitoringFlagColumn]);
    }

    [Theory]
    [InlineData("contact")]
    [InlineData("sprk_matter")]
    [InlineData("sprk_project")]
    [InlineData("sprk_event")]
    [InlineData("sprk_communication")]
    [InlineData("sprk_document")]
    public void EachR1PolicysWriterOnlySet_EqualsTheBffsRecordTableRule(string table) =>
        RecordColumnSets.R1TableColumnPolicies[table].WriterOnlyColumns
            .Should().BeEquivalentTo(RecordTableRules.Get(table).WriterOnlyColumns, "{0}'s writer-only columns", table);

    // ── The check itself ──────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void TheOrder_IsAfterRowOne_AndCollidesWithNoOtherCheck()
    {
        AccessColumnsCheck.Order.Should().BeGreaterThan(ServerOwnedColumnsCheck.Order);
        RecordInvariants.Entries.GroupBy(e => (e.TableLogicalName, e.Kind, e.Order)).Should().OnlyContain(g => g.Count() == 1);
    }

    [Fact]
    public void ATableWithNoAccessColumnEntry_IsRefusedUndecided_NeverAccepted()
    {
        // Fail closed: the organization has no R1 entry (Q-F5), so the rule cannot decide.
        var check = new AccessColumnsCheck("sprk_organization", TableColumnPolicy.None);

        var result = check.Check(Create("sprk_organization", "name"), Context, ReferenceSnapshot.Empty);

        result.IsAccepted.Should().BeFalse();
        result.Code.Should().Be(AppOnlyColumnRule.Codes.Undecided);
    }

    [Fact]
    public void TheReason_NamesNoRowValue()
    {
        var row = Create("contact", "firstname", "sprk_standinggrant");
        row.Row["sprk_standinggrant"] = "SECRET-VALUE";

        var result = Check("contact").Check(row, Context, ReferenceSnapshot.Empty);

        result.Code.Should().Be(AppOnlyColumnRule.Codes.AccessColumn);
        result.Column.Should().Be("sprk_standinggrant");
        result.Reason.Should().NotContain("SECRET-VALUE");
    }

    [Fact]
    public void AMalformedKey_IsPassedAsGiven_AndRefusedWithTheKeyAsItsColumn()
    {
        // Outside the registry (which refuses a non-canonical key on its shape first): the rule sees the raw key.
        var padded = Create("contact", "firstname", "sprk_name@odata.type");
        var blank = Create("contact", "firstname", " ");

        var paddedResult = Check("contact").Check(padded, Context, ReferenceSnapshot.Empty);
        var blankResult = Check("contact").Check(blank, Context, ReferenceSnapshot.Empty);

        paddedResult.Code.Should().Be(AppOnlyColumnRule.Codes.Malformed);
        paddedResult.Column.Should().Be("sprk_name@odata.type");
        blankResult.Code.Should().Be(AppOnlyColumnRule.Codes.Malformed, "a blank key names no column, and is not written");
        blankResult.Column.Should().Be(" ");
    }

    [Fact]
    public void APaddedProtectedKey_KeepsItsArmsCode_NotTheMalformedOne()
    {
        var row = Create("sprk_matter", "sprk_name", " sprk_issecure");

        var result = Check("sprk_matter").Check(row, Context, ReferenceSnapshot.Empty);

        result.Code.Should().Be(AppOnlyColumnRule.Codes.SecureRoot);
        result.Column.Should().Be("sprk_issecure");
    }

    [Fact]
    public void ADeclaredColumnTheRowDoesNotCarry_IsJudged_AfterThePayloadsKeys()
    {
        var row = new InvariantRow(new Entity("contact") { ["firstname"] = "a", ["sprk_createdbycontact"] = "b" }, InvariantOperation.Create)
        {
            SuppliedColumns = new[] { "firstname", "sprk_createdbycontact", "sprk_standinggrant" }.ToFrozenSet(StringComparer.OrdinalIgnoreCase),
        };

        var result = Check("contact").Check(row, Context, ReferenceSnapshot.Empty);

        result.Code.Should().Be(AppOnlyColumnRule.Codes.AccessColumn, "the access arm precedes the creator arm, whatever the order");
        result.Column.Should().Be("sprk_standinggrant");
    }

    [Theory]
    [InlineData("sprk_parentdocument")]
    [InlineData("sprk_relatedcommunication")]
    public void ADocumentsLinkColumn_IsRowTwosToo_ThoughTheEmailRuleAnswersFirst(string column)
    {
        var result = Check("sprk_document").Check(Create("sprk_document", "sprk_name", column), Context, ReferenceSnapshot.Empty);

        (result.Code, result.Column).Should().Be((AppOnlyColumnRule.Codes.DocumentLink, column));
        EmailDocumentLinkCheck.Order.Should().BeLessThan(AccessColumnsCheck.Order);
    }

    // ── Through the registry over RecordInvariants.Entries ───────────────────────────────────────────────────────────────

    /// <summary>table, a column only row 2 refuses on it, the row-2 code.</summary>
    public static TheoryData<string, string, string> RowTwoOnly() => new()
    {
        { "contact", "sprk_externalobjectid", AppOnlyColumnRule.Codes.AccessColumn },
        { "contact", "sprk_standinggrant", AppOnlyColumnRule.Codes.AccessColumn },
        { "contact", "sprk_identitycollisionon", AppOnlyColumnRule.Codes.AccessColumn },
        { "contact", "sprk_createdbycontact", AppOnlyColumnRule.Codes.Creator },
        { "sprk_matter", "sprk_issecure", AppOnlyColumnRule.Codes.SecureRoot },
        { "sprk_matter", "sprk_accessinheritance", AppOnlyColumnRule.Codes.SecureRoot },
        { "sprk_matter", "sprk_requestedby", AppOnlyColumnRule.Codes.Creator },
        { "sprk_project", "sprk_issecure", AppOnlyColumnRule.Codes.SecureRoot },
        { "sprk_project", "sprk_createdbycontact", AppOnlyColumnRule.Codes.Creator },
        { "sprk_event", "sprk_createdbycontact", AppOnlyColumnRule.Codes.Creator },
        { "sprk_communication", "sprk_isinternalonly", AppOnlyColumnRule.Codes.AccessColumn },
        { "sprk_communication", "sprk_accesspermission", AppOnlyColumnRule.Codes.Narrowing },
        { "sprk_document", "sprk_accesspermission", AppOnlyColumnRule.Codes.Narrowing },
        { "sprk_document", "sprk_restrictedbysubmission", AppOnlyColumnRule.Codes.Narrowing },
        { "sprk_document", "sprk_graphdriveid", AppOnlyColumnRule.Codes.DocumentBffColumn },
    };

    [Theory]
    [MemberData(nameof(RowTwoOnly))]
    public async Task AnR1CreateAndAnR1Update_NamingARowTwoColumn_AreRefusedWithTheRowTwoCode(string table, string column, string code)
    {
        var create = WithOwnerBind(Create(table, "sprk_name", column));
        var update = Update(table, "sprk_name", column);

        var decisions = await Registry.EvaluateAsync(table, [create, update], Context);

        decisions[0].Code.Should().Be(code, "the Create names {0}", column);
        decisions[0].Column.Should().Be(column);
        decisions[1].Code.Should().Be(code, "the Update payload names {0}", column);
        decisions[1].Column.Should().Be(column);
    }

    [Fact(DisplayName = "rules-engine task 405h: an import's create or update of an event naming the engine seal is refused with the writer-only code; the same row without it is not")]
    public async Task AnEventRow_NamingTheEngineSeal_IsRefused()
    {
        var decisions = await Registry.EvaluateAsync("sprk_event",
            [WithOwnerBind(Create("sprk_event", "sprk_name", "sprk_engineseal")), Update("sprk_event", "sprk_name", "sprk_engineseal")], Context);

        decisions.Should().HaveCount(2).And.AllSatisfy(d =>
        {
            d.Code.Should().Be(ServerOwnedColumnRule.WriterOnlyColumnCode);
            d.Column.Should().Be("sprk_engineseal");
        });

        var rowTwoAlone = Check("sprk_event").Check(Create("sprk_event", "sprk_name", "sprk_engineseal"), Context, ReferenceSnapshot.Empty);
        (rowTwoAlone.IsAccepted, rowTwoAlone.Column).Should().Be((false, "sprk_engineseal"));
        Check("sprk_event").Check(Create("sprk_event", "sprk_name"), Context, ReferenceSnapshot.Empty).IsAccepted.Should().BeTrue();
    }

    /// <summary>table, a column both rows refuse with different codes, row 1's code. (A writer-only column, such as an event's
    /// <c>sprk_rulekey</c>, has the one shared writer-only code on both rows, so it cannot show which row decided.)</summary>
    public static TheoryData<string, string, string> BothRows() => new()
    {
        { "contact", "owningteam", ServerOwnedColumnRule.BlockedColumnCode },
        { "sprk_matter", "sprk_securitybu", ServerOwnedColumnRule.BlockedColumnCode },
        { "sprk_matter", "sprk_containerid", ServerOwnedColumnRule.BlockedColumnCode },
        { "sprk_project", "sprk_accesspermission", ServerOwnedColumnRule.BlockedColumnCode },
        { "sprk_event", "owninguser", ServerOwnedColumnRule.BlockedColumnCode },
        { "sprk_communication", "sprk_accessinheritance", ServerOwnedColumnRule.BlockedColumnCode },
        { "sprk_communication", "sprk_sentby", ServerOwnedColumnRule.BlockedColumnCode },
        { "sprk_document", "sprk_accessinheritance", ServerOwnedColumnRule.BlockedColumnCode },
        { "sprk_document", "sprk_createdbyperson", ServerOwnedColumnRule.BlockedColumnCode },
    };

    [Theory]
    [MemberData(nameof(BothRows))]
    public async Task AColumnRowOneRefuses_KeepsRowOnesCode_RowOneRunsFirst(string table, string column, string code)
    {
        var rowTwoAlone = Check(table).Check(Create(table, "sprk_name", column), Context, ReferenceSnapshot.Empty);
        rowTwoAlone.IsAccepted.Should().BeFalse("row 2 refuses {0} too", column);
        rowTwoAlone.Code.Should().NotBe(code, "so the code tells which row decided");

        var decisions = await Registry.EvaluateAsync(table, [WithOwnerBind(Create(table, "sprk_name", column)), Update(table, "sprk_name", column)], Context);

        decisions.Should().AllSatisfy(d =>
        {
            d.Code.Should().Be(code);
            d.Column.Should().Be(column);
        });
    }

    [Theory]
    [InlineData("contact")]
    [InlineData("sprk_matter")]
    [InlineData("sprk_project")]
    [InlineData("sprk_event")]
    [InlineData("sprk_communication")]
    [InlineData("sprk_document")]
    public async Task TheCreateSeamsOwnerBind_IsNotRefusedByRowTwo_AndAnUpdateNamingOwnerId_IsRefused(string table)
    {
        var rowTwo = new RecordInvariantRegistry(RecordInvariants.Entries.Where(e => e.Invariant is AccessColumnsCheck), []);
        var bound = WithOwnerBind(Create(table, "sprk_name"));
        var update = Update(table, "sprk_name", "ownerid");

        var alone = await rowTwo.EvaluateAsync(table, [bound, update], Context);
        var both = await Registry.EvaluateAsync(table, [bound, update], Context);

        alone[0].IsAccepted.Should().BeTrue("the bind (ordinal ownerid, declared columns naming no owner) is not judged by row 2");
        alone[1].Code.Should().Be(AppOnlyColumnRule.Codes.Owner, "an Update has no exemption: row 2 refuses the owner");
        alone[1].Column.Should().Be("ownerid");
        both[0].IsAccepted.Should().BeTrue("neither row judges the seam's own bind");
        both[1].Code.Should().Be(ServerOwnedColumnRule.BlockedColumnCode, "row 1 refuses it first");
        both[1].Column.Should().Be("ownerid");
    }

    [Theory]
    [InlineData("contact")]
    [InlineData("sprk_matter")]
    [InlineData("sprk_event")]
    public async Task ACreateWhoseDeclarationNamesTheOwner_IsRefusedByRowTwoToo(string table)
    {
        var rowTwo = new RecordInvariantRegistry(RecordInvariants.Entries.Where(e => e.Invariant is AccessColumnsCheck), []);
        var named = WithOwnerBind(Create(table, "sprk_name", "ownerid"));
        var undeclared = WithOwnerBind(Create(table, "sprk_name")) with { SuppliedColumns = null };

        var decisions = await rowTwo.EvaluateAsync(table, [named, undeclared], Context);

        decisions.Should().AllSatisfy(d => d.Code.Should().Be(AppOnlyColumnRule.Codes.Owner));
    }

    [Theory]
    [InlineData("contact")]
    [InlineData("sprk_matter")]
    [InlineData("sprk_project")]
    [InlineData("sprk_event")]
    [InlineData("sprk_communication")]
    [InlineData("sprk_document")]
    public async Task EverySetMember_OnCreateAndUpdate_GetsRowOnesAnswerElseRowTwosElseTheSupplyTables(string table)
    {
        // The email document rule runs before row 1: its marks get that rule's answer, never "omit it" (EmailDocumentLinkCheckTests).
        string[] marks = table == "sprk_document" ? ["sprk_emailmessageid", "sprk_isemailarchive", "sprk_relatedcommunication"] : [];
        marks.Should().BeSubsetOf(Candidates(table));
        foreach (var column in marks)
        {
            var refused = await Registry.EvaluateAsync(
                table, [WithOwnerBind(Create(table, "sprk_name", column)), Update(table, "sprk_name", column)], Context);
            refused.Should().AllSatisfy(d => d.Code.Should().Be(EmailDocumentLinkCheck.NoCommunicationCode)); // read, and it holds no communication
        }

        if (table == "sprk_document")
        {
            marks = [.. marks, "sprk_parentdocument"];
            (await Registry.EvaluateAsync(table, [WithOwnerBind(Create(table, marks[^1])), Update(table, marks[^1])], Context))
                .Should().AllSatisfy(d => d.Code.Should().Be(EmailDocumentLinkCheck.ParentDocumentCode));
        }

        var policy = RecordColumnSets.R1TableColumnPolicies[table];
        foreach (var column in Candidates(table).Except(marks))
        {
            var expected = ServerOwnedColumnRule.FirstServerOwnedColumn(table, policy, [column], numberAllowed: true) is { } rowOne
                ? (rowOne.Code, rowOne.Column)
                : AppOnlyColumnRule.FirstRefusal(table, [column], appOnly: true,
                    RecordColumnSets.R1SecureRootTables.Contains(table), RecordColumnSets.R1TableAccessColumns[table],
                    policy.WriterOnlyColumns) is { } rowTwo
                    ? (rowTwo.Code, rowTwo.Column)
                    : RecordColumnSupply.For(table, column) is { FromSource: false }
                        ? (ColumnSupplyCheck.NotFromSourceCode, column)
                        : ((string?)null, (string?)null);

            var decisions = await Registry.EvaluateAsync(
                table, [WithOwnerBind(Create(table, "sprk_name", column)), Update(table, "sprk_name", column)], Context);

            decisions.Should().AllSatisfy(d =>
            {
                d.Code.Should().Be(expected.Item1, "{0}.{1}", table, column);
                d.Column.Should().Be(expected.Item2, "{0}.{1}", table, column);
            });
        }
    }

    /// <summary>A value that says fewer people may see the record is never answered with "omit it" (uac-r2 ruling, 2026-12-23).</summary>
    [Theory]
    [InlineData("sprk_communication", "sprk_isinternalonly", "internal")]
    [InlineData("sprk_matter", "sprk_issecure", "Secure")]
    [InlineData("sprk_project", "sprk_issecure", "Secure")]
    public async Task ARowThatSaysItIsClosed_StaysOut_AndAnExplicitNoIsOmitted(string table, string column, string says)
    {
        async Task<string> Reason(object value)
        {
            var row = Create(table, "sprk_name", column);
            row.Row[column] = value;
            var decision = (await Registry.EvaluateAsync(table, [WithOwnerBind(row)], Context)).Single();
            decision.Column.Should().Be(column);
            return decision.Reason!;
        }

        (await Reason(true)).Should().Contain(says).And.Contain("leave this row out of the file").And.NotContain("omit");
        (await Reason("x")).Should().Contain("leave this row out of the file");
        (await Reason(false)).Should().Contain("omit it from the source row").And.NotContain("leave this row out");
    }

    /// <summary>
    /// A private message stays out whichever of its columns is refused: "omit" for one of the others would drop the row's meaning
    /// only on the next try.
    /// </summary>
    [Theory]
    [InlineData("sprk_privatecontextmatter", null)]
    [InlineData("sprk_privatecontextproject", null)]
    [InlineData("sprk_privatecontextworkassignment", null)]
    [InlineData("sprk_privatecontextmatter", "sprk_directrecipient")]
    [InlineData("sprk_privatecontextmatter", "sprk_accesspermission")]
    public async Task APrivateMessage_StaysOut_WhicheverColumnIsRefused(string reference, string? other)
    {
        async Task<string> Reason(object? value)
        {
            var row = Create("sprk_communication", other is null ? ["sprk_name", reference] : ["sprk_name", reference, other]);
            row.Row[reference] = value;
            return (await Registry.EvaluateAsync("sprk_communication", [WithOwnerBind(row)], Context)).Single().Reason!;
        }

        foreach (var value in new[]
                 {
                     new EntityReference("sprk_matter", Guid.NewGuid()),
                     new EntityReference("sprk_matter", "sprk_matternumber", "M-1"),
                 })
        {
            (await Reason(value)).Should()
                .Contain("private message").And.Contain("leave this row out of the file").And.NotContain("omit");
        }

        if (other is not null)
            (await Reason(null)).Should().Contain("omit").And.NotContain("private message");
    }

    [Theory]
    [InlineData("sprk_event", "takes the level of the records it is filed under")]
    [InlineData("sprk_communication", "takes the level of the records it is filed under")]
    [InlineData("sprk_document", "takes the level of the records it is filed under")]
    [InlineData("sprk_matter", "leave this row out of the file if it must be stricter")]
    [InlineData("sprk_project", "leave this row out of the file if it must be stricter")]
    public async Task ASuppliedAccessPermission_IsToldWhatTheRecordGetsWithoutIt(string table, string advice)
    {
        var decision = (await Registry.EvaluateAsync(
            table, [WithOwnerBind(Create(table, "sprk_name", "sprk_accesspermission"))], Context)).Single();

        (decision.Column, decision.IsAccepted).Should().Be(("sprk_accesspermission", false));
        decision.Reason.Should().Contain(advice);
    }

    /// <summary>Every member of every set either row consults for <paramref name="table"/>, and a control column.</summary>
    private static IEnumerable<string> Candidates(string table) =>
        new[]
        {
            RecordColumnSets.CommonServerOwnedColumns, RecordColumnSets.RootServerOwnedColumns, RecordColumnSets.SecureRootColumns,
            RecordColumnSets.DocumentLinkColumns, RecordColumnSets.BffOwnedDocumentColumns, RecordColumnSets.OwnerColumns,
            RecordColumnSets.CreatorColumns, RecordColumnSets.ContactAccessColumns, RecordColumnSets.OrganizationAccessColumns,
            RecordColumnSets.CommunicationAccessColumns, RecordColumnSets.EventWriterOnlyColumns,
            RecordColumnSets.R1TableColumnPolicies[table].WriterOnlyColumns,
            RecordColumnSets.R1TableColumnPolicies[table].TableOwnedColumns,
        }
        .SelectMany(set => set)
        .Concat(RecordColumnSets.BffOwnedCommunicationColumns.Values.SelectMany(set => set))
        .Concat([RecordColumnSets.AccessPermissionColumn, RecordColumnSets.SubmissionMarkerColumn, "sprk_description"])
        .Where(column => !string.Equals(column, "ownerid", StringComparison.Ordinal))
        .Distinct(StringComparer.Ordinal)
        .Order(StringComparer.Ordinal);

    private static AccessColumnsCheck Check(string table) => new(table, RecordColumnSets.R1TableColumnPolicies[table]);

    private static InvariantRow Create(string table, params string[] columns)
    {
        var row = new Entity(table);
        foreach (var column in columns)
            row[column] = OwnerFixture.ValueFor(table, column);
        // Slice 4c: a number table's Create carries a legacy number, as the source must (row 10).
        return RecordNumberFixture.WithLegacyNumber(new InvariantRow(row, InvariantOperation.Create)
        {
            SuppliedColumns = columns.ToFrozenSet(StringComparer.OrdinalIgnoreCase),
        });
    }

    private static InvariantRow Update(string table, params string[] columns)
    {
        var stored = new Entity(table) { ["sprk_name"] = "stored" };
        var payload = new Entity(table);
        foreach (var column in columns)
            payload[column] = OwnerFixture.ValueFor(table, column);
        return OwnerFixture.AsLoaded(new InvariantRow(payload, InvariantOperation.Update(stored)));
    }

    /// <summary>The Create seam: the source's columns stay declared, then the writer binds its own <c>ownerid</c>.</summary>
    private static InvariantRow WithOwnerBind(InvariantRow row) => RecordNumberFixture.WithOwnerBind(row);
}
