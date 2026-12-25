using System.Collections.Frozen;
using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse.Invariants;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.RecordCreation;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Dataverse.Invariants;

/// <summary>
/// Contract §2.5 parity for row 2 (access columns and NEW-3, data-onboarding task 015 slice 4b commit 4, Route A): for each R1
/// table, on Create and on Update, the BFF's <see cref="InheritedAccessPermission.RefuseAppOnlyWrite"/> as
/// <see cref="InheritedAccessPermission.WriteIdentity.AppOnly"/> and the bulk check (<see cref="AccessColumnsCheck"/>, asked
/// directly so row 1 and the registry's shape refusal do not answer first) give the same decision, the same code and the same
/// column.
/// </summary>
/// <remarks>
/// <para><b>Inputs.</b> Every member of every set the rule consults for the table (the narrowing columns and submission marker,
/// the D7 links, the document's and the communication's BFF-owned columns, the secure-root columns, the table's access and
/// writer-only columns, the owner and creator columns), every R1 table's access columns, a control column, the key forms the rule
/// normalises (case, <c>@odata.bind</c>, <c>_x_value</c>, surrounding spaces) on a sample, and the malformed forms of
/// <c>RefuseAppOnlyWriteCharacterizationTests.MalformedColumns</c> plus the empty and the blank key. Each alone, then all of a
/// table's in one payload, forwards and backwards (the precedence).</para>
/// <para><b>Column.</b> <see cref="RecordOwnerResolution"/> has no column member: every column arm's reason starts with the column
/// it names, and the malformed reason quotes the key (non-printable characters escaped).</para>
/// <para><b>What the BFF has that the bulk check does not, and why it cannot differ here.</b> The table-name check (every R1 table
/// is a plain identifier), the access-tables arm (no R1 table is an access table: asserted), and the playbook Assigned-To arm
/// (asked only as <see cref="InheritedAccessPermission.WriteIdentity.Playbook"/>; the bulk path is app-only). So every BFF refusal
/// here comes from a column arm or the malformed check, and the bulk check must match it.</para>
/// <para><b>Create and Update.</b> The BFF function has no operation; the bulk check judges a Create's declared columns and an
/// Update's payload. Each payload is asked as both. The Create here declares its own keys and carries no owner bind (the bind's
/// exemption has its own tests in <see cref="AccessColumnsCheckTests"/>).</para>
/// </remarks>
public class AccessColumnsParityTests
{
    private static readonly string[] R1Tables =
        ["contact", "sprk_matter", "sprk_project", "sprk_event", "sprk_communication", "sprk_document"];

    private static readonly InvariantWriteContext Context = new(
        new InvariantPrincipal.Migration("migration", Guid.Parse("30000000-0000-0000-0000-000000000003"),
            Guid.Parse("10000000-0000-0000-0000-000000000001"), null),
        "corr-row-2-parity");

    [Fact]
    public void NoR1Table_IsAnAccessTable_OrAnInvalidTableName()
    {
        foreach (var table in R1Tables)
        {
            InheritedAccessPermission.AccessTables.Contains(table).Should().BeFalse("{0} is not refused whole", table);
            Spaarke.Dataverse.DataverseIdentifier.IsTableName(table).Should().BeTrue();
        }
    }

    [Theory]
    [InlineData("contact")]
    [InlineData("sprk_matter")]
    [InlineData("sprk_project")]
    [InlineData("sprk_event")]
    [InlineData("sprk_communication")]
    [InlineData("sprk_document")]
    public void EachKeyAlone_OnCreateAndUpdate_GetsTheBffsCodeAndColumn(string table)
    {
        var check = new AccessColumnsCheck(table, RecordColumnSets.R1TableColumnPolicies[table]);
        var refusedSomewhere = 0;

        foreach (var key in Keys(table))
        {
            refusedSomewhere += AssertParity(check, table, [key]);
        }

        refusedSomewhere.Should().BeGreaterThan(0, "the corpus exercises the refusals, not only acceptances");
    }

    [Theory]
    [InlineData("contact")]
    [InlineData("sprk_matter")]
    [InlineData("sprk_project")]
    [InlineData("sprk_event")]
    [InlineData("sprk_communication")]
    [InlineData("sprk_document")]
    public void AllOfATablesColumnsInOnePayload_ForwardsAndBackwards_GetTheBffsCodeAndColumn(string table)
    {
        var check = new AccessColumnsCheck(table, RecordColumnSets.R1TableColumnPolicies[table]);
        var columns = Members(table).ToList();

        AssertParity(check, table, ["sprk_name", .. columns]).Should().Be(1);
        AssertParity(check, table, ["sprk_name", .. Enumerable.Reverse(columns)]).Should().Be(1);
        AssertParity(check, table, ["sprk_name", "sprk_description"]).Should().Be(0);
    }

    /// <summary>Asks both paths for <paramref name="keys"/>, as a Create and as an Update; returns 1 when the BFF refused, else 0.</summary>
    private static int AssertParity(AccessColumnsCheck check, string table, IReadOnlyList<string> keys)
    {
        var bff = InheritedAccessPermission.RefuseAppOnlyWrite(table, keys, InheritedAccessPermission.WriteIdentity.AppOnly);
        var because = $"{table} [{string.Join(", ", keys.Select(k => $"'{k}'"))}]";

        foreach (var (operation, bulk) in new[]
                 {
                     ("Create", check.Check(Create(table, keys), Context, ReferenceSnapshot.Empty)),
                     ("Update", check.Check(Update(table, keys), Context, ReferenceSnapshot.Empty)),
                 })
        {
            if (bff is null)
            {
                bulk.IsAccepted.Should().BeTrue("the BFF accepts {0} ({1})", because, operation);
                continue;
            }

            bulk.IsAccepted.Should().BeFalse("the BFF refuses {0} ({1})", because, operation);
            bulk.Code.Should().Be(bff.RefusalCode, "contract §2.5: the same code, {0} ({1})", because, operation);
            if (bulk.Code == AppOnlyColumnRule.Codes.Malformed)
            {
                keys.Should().Contain(bulk.Column!, "the malformed key is named as given");
                if (bulk.Column!.All(c => c is >= ' ' and <= '~'))
                    bff.Reason.Should().Contain($"('{bulk.Column}')", "the same key, {0} ({1})", because, operation);
            }
            else
            {
                bff.Reason.Should().StartWith(bulk.Column + " ", "the same column, {0} ({1})", because, operation);
            }
        }

        return bff is null ? 0 : 1;
    }

    /// <summary>Every member of every set the rule consults for <paramref name="table"/>, and every R1 table's access columns.</summary>
    private static IEnumerable<string> Members(string table) =>
        new IEnumerable<string>[]
        {
            [RecordColumnSets.AccessPermissionColumn, RecordColumnSets.DocumentAccessRecordColumn, RecordColumnSets.SubmissionMarkerColumn],
            RecordColumnSets.DocumentLinkColumns, RecordColumnSets.BffOwnedDocumentColumns, RecordColumnSets.SecureRootColumns,
            RecordColumnSets.OwnerColumns, RecordColumnSets.CreatorColumns,
            RecordColumnSets.R1TableColumnPolicies[table].WriterOnlyColumns,
            RecordTableRules.Get(table).WriterOnlyColumns,
            InheritedAccessPermission.AccessColumns.TryGetValue(table, out var access) ? access : [],
        }
        .Concat(RecordColumnSets.R1TableAccessColumns.Values)
        .Concat(RecordColumnSets.BffOwnedCommunicationColumns.Values)
        .SelectMany(set => set)
        .Distinct(StringComparer.Ordinal)
        .Order(StringComparer.Ordinal);

    /// <summary><see cref="Members"/>, a control column, the normalised forms of a sample and the malformed forms.</summary>
    private static IEnumerable<string> Keys(string table)
    {
        var members = Members(table).ToList();
        var sample = new[] { "sprk_issecure", "sprk_standinggrant", "sprk_isinternalonly", "sprk_parentdocument", "sprk_sentby", "ownerid", "sprk_createdbycontact" };
        var forms = sample.SelectMany(column => new[]
        {
            column.ToUpperInvariant(), column + "@odata.bind", "_" + column + "_value", " " + column + " ",
        });
        return members
            .Concat(["sprk_name", "sprk_description"])
            .Concat(forms)
            .Concat(Sprk.Bff.Api.Tests.DataMutation.ChildAccessPermission.RefuseAppOnlyWriteCharacterizationTests.MalformedColumns)
            .Concat(["", " ", "sprk_name@odata.type"])
            .Distinct(StringComparer.Ordinal);
    }

    private static InvariantRow Create(string table, IEnumerable<string> keys)
    {
        var row = new Entity(table);
        foreach (var key in keys)
            row[key] = "value";
        return new InvariantRow(row, InvariantOperation.Create)
        {
            SuppliedColumns = row.Attributes.Keys.ToFrozenSet(StringComparer.OrdinalIgnoreCase),
        };
    }

    private static InvariantRow Update(string table, IEnumerable<string> keys)
    {
        var stored = new Entity(table) { ["sprk_name"] = "stored", ["ownerid"] = new EntityReference("systemuser", Guid.NewGuid()) };
        var payload = new Entity(table);
        foreach (var key in keys)
            payload[key] = "value";
        return new InvariantRow(payload, InvariantOperation.Update(stored));
    }
}
