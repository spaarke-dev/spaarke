using System;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse.Invariants;
using Spaarke.Dataverse.Ip;
using Spaarke.Dataverse.Ip.Registration;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Dataverse.Invariants;

/// <summary>
/// The registry's own rules (data-onboarding task 015, contract §2): admission, derivations before checks, one fact load per
/// kind, and fail closed on a fault, a missing loader or a derivation conflict.
/// </summary>
public class RecordInvariantRegistryTests
{
    private const string Table = "sprk_matter";

    private static readonly ReferenceFactKind<Guid, bool> SecureParents = new("test.secure-parent");

    private static readonly InvariantWriteContext Context = new(
        new InvariantPrincipal.Migration("migration", Guid.Parse("30000000-0000-0000-0000-000000000003"),
            Guid.Parse("10000000-0000-0000-0000-000000000001"), null),
        "corr-1");

    [Fact]
    public void GetTableAdmission_RegisteredTable_IsAdmitted_AndAnyOtherIsUnregistered()
    {
        var registry = Registry([new InvariantEntry("sprk_organization", 1, new RejectWhen("c", _ => false))]);

        registry.GetTableAdmission("SPRK_ORGANIZATION").Should().Be(RecordTableAdmission.Admitted);
        registry.GetTableAdmission("sprk_project").Should().Be(RecordTableAdmission.Unregistered);
    }

    [Theory]
    [InlineData("sprk_matter")]
    [InlineData("SPRK_EVENT")]
    public void GetTableAdmission_ATableClosedToLoads_IsRulesIncomplete_WhateverEntriesTheRegistryHas(string table)
    {
        var registry = Registry([new InvariantEntry(table, 1, new RejectWhen("c", _ => false))]);

        registry.GetTableAdmission(table).Should().Be(RecordTableAdmission.RulesIncomplete);
    }

    /// <summary>uac-r2, 2026-12-25: a load writes no IP table until slice 4f, also when a host adds the IP module's entries to its registry.</summary>
    [Fact]
    public void GetTableAdmission_AnIpTable_IsNeverAdmitted_AlsoWithTheIpEntriesRegistered()
    {
        var shared = new RecordInvariantRegistry(RecordInvariants.Entries, []);
        var withIp = new RecordInvariantRegistry([.. RecordInvariants.Entries, .. IpInvariantRegistration.Entries], []);

        IpLanding.Tables.Should().Contain(["sprk_ipfamily", "sprk_ipright"], "premise: the list is read");
        foreach (var table in IpLanding.Tables.Concat(IpInvariantRegistration.Entries.Select(e => e.TableLogicalName)).Distinct())
        {
            shared.GetTableAdmission(table).Should().Be(RecordTableAdmission.Unregistered, table);
            withIp.GetTableAdmission(table.ToUpperInvariant()).Should().BeOneOf([RecordTableAdmission.RulesIncomplete, RecordTableAdmission.Unregistered], table);
        }

        withIp.GetTableAdmission("sprk_ipright").Should().Be(RecordTableAdmission.RulesIncomplete);
    }

    [Fact]
    public async Task Evaluate_RunsDerivationsBeforeChecks_WhateverTheRegistrationOrder()
    {
        // The check is registered first and at a lower order, but it must see the derived value.
        var registry = Registry(
        [
            new InvariantEntry(Table, 1, new RejectWhen("needs-derived", r => r.Row.GetAttributeValue<string>("sprk_derived") != "set")),
            new InvariantEntry(Table, 9, new Sets("sprk_derived", "set")),
        ]);

        var decisions = await registry.EvaluateAsync(Table, [CreateRow()], Context);

        decisions.Single().IsAccepted.Should().BeTrue();
        decisions.Single().DerivedValues.Should().ContainKey("sprk_derived").WhoseValue.Should().Be("set");
    }

    [Fact]
    public async Task Evaluate_ARejectingCheck_RejectsTheRowWithItsCodeAndColumn()
    {
        var registry = Registry([new InvariantEntry(Table, 1, new RejectWhen("blocked", _ => true))]);

        var decision = (await registry.EvaluateAsync(Table, [CreateRow()], Context)).Single();

        decision.IsAccepted.Should().BeFalse();
        decision.Code.Should().Be("test.blocked");
        decision.Column.Should().Be("sprk_column");
    }

    [Fact]
    public async Task Evaluate_TwoDerivationsSettingOneColumnDifferently_Rejects()
    {
        var registry = Registry(
        [
            new InvariantEntry(Table, 1, new Sets("sprk_x", "a")),
            new InvariantEntry(Table, 2, new Sets("sprk_x", "b")),
        ]);

        var decision = (await registry.EvaluateAsync(Table, [CreateRow()], Context)).Single();

        decision.Code.Should().Be(RecordInvariantRegistry.DerivationConflictCode);
        decision.Column.Should().Be("sprk_x");
    }

    [Fact]
    public async Task Evaluate_TwoDerivationsAgreeingOnAColumn_Accept()
    {
        var registry = Registry(
        [
            new InvariantEntry(Table, 1, new Sets("sprk_x", "a")),
            new InvariantEntry(Table, 2, new Sets("sprk_x", "a")),
        ]);

        (await registry.EvaluateAsync(Table, [CreateRow()], Context)).Single().IsAccepted.Should().BeTrue();
    }

    [Fact]
    public async Task Evaluate_AnInvariantThatThrows_RejectsItsRowAsAFault_NeverPassesIt()
    {
        var registry = Registry([new InvariantEntry(Table, 1, new RejectWhen("throws", _ => throw new InvalidOperationException()))]);

        var decision = (await registry.EvaluateAsync(Table, [CreateRow()], Context)).Single();

        decision.IsAccepted.Should().BeFalse();
        decision.Code.Should().Be(RecordInvariantRegistry.FaultCode);
    }

    [Fact]
    public async Task Evaluate_LoadsEachFactKindOnce_ForTheWholeChunk()
    {
        var loader = new SecureParentLoader(secure: []);
        var registry = Registry([new InvariantEntry(Table, 1, new SecureParentCheck())], [loader]);

        var rows = Enumerable.Range(0, 3).Select(_ => CreateRow(Guid.NewGuid())).ToList();
        var decisions = await registry.EvaluateAsync(Table, rows, Context);

        loader.Calls.Should().Be(1);
        loader.Keys.Should().HaveCount(3);
        decisions.Should().OnlyContain(d => d.IsAccepted);
    }

    [Fact]
    public async Task Evaluate_AFactLoadedAsPresent_DrivesTheCheck()
    {
        var parent = Guid.NewGuid();
        var registry = Registry([new InvariantEntry(Table, 1, new SecureParentCheck())], [new SecureParentLoader([parent])]);

        var decision = (await registry.EvaluateAsync(Table, [CreateRow(parent)], Context)).Single();

        decision.Code.Should().Be("test.secure");
    }

    [Fact]
    public async Task Evaluate_AFactKindWithNoLoader_StaysNotLoaded_AndTheCheckRejectsUndecided()
    {
        var registry = Registry([new InvariantEntry(Table, 1, new SecureParentCheck())]);

        var decision = (await registry.EvaluateAsync(Table, [CreateRow(Guid.NewGuid())], Context)).Single();

        decision.Code.Should().Be("test.undecided");
    }

    [Fact]
    public async Task Evaluate_ALoaderThatThrows_EndsTheCall_AndDecidesNoRow()
    {
        var registry = Registry([new InvariantEntry(Table, 1, new SecureParentCheck())], [new ThrowingLoader()]);

        var act = () => registry.EvaluateAsync(Table, [CreateRow(Guid.NewGuid())], Context);

        await act.Should().ThrowAsync<TimeoutException>();
    }

    [Fact]
    public async Task Evaluate_FactsNeededThatThrows_FaultsThatRowOnly()
    {
        var registry = Registry([new InvariantEntry(Table, 1, new ThrowsOnFactsFor("bad"))]);

        var good = CreateRow();
        var bad = CreateRow();
        bad.Row["sprk_name"] = "bad";
        var decisions = await registry.EvaluateAsync(Table, [good, bad], Context);

        decisions[0].IsAccepted.Should().BeTrue();
        decisions[1].Code.Should().Be(RecordInvariantRegistry.FaultCode);
    }

    [Fact]
    public async Task Evaluate_AnUnregisteredTable_Throws()
    {
        var registry = Registry([new InvariantEntry(Table, 1, new RejectWhen("c", _ => false))]);

        var act = () => registry.EvaluateAsync("sprk_project", [CreateRow()], Context);

        await act.Should().ThrowAsync<InvalidOperationException>();
    }

    [Fact]
    public void Constructor_TwoChecksAtOneOrder_Throws()
    {
        var act = () => Registry(
        [
            new InvariantEntry(Table, 1, new RejectWhen("a", _ => false)),
            new InvariantEntry(Table, 1, new RejectWhen("b", _ => false)),
        ]);

        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void Constructor_TwoLoadersForOneKind_Throws()
    {
        var act = () => Registry(
            [new InvariantEntry(Table, 1, new SecureParentCheck())],
            [new SecureParentLoader([]), new SecureParentLoader([])]);

        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public async Task Evaluate_DoesNotChangeTheSuppliedRow()
    {
        var registry = Registry([new InvariantEntry(Table, 1, new Sets("sprk_x", "a"))]);
        var row = CreateRow();

        await registry.EvaluateAsync(Table, [row], Context);

        row.Row.Contains("sprk_x").Should().BeFalse();
    }

    [Fact]
    public async Task Evaluate_JudgedColumns_AreTheRowAsHandedIn_NotTheDerivedColumns_AndMatchInAnyCase()
    {
        var seen = new CapturesSuppliedColumns();
        var registry = Registry(
        [
            new InvariantEntry(Table, 1, seen),
            new InvariantEntry(Table, 9, new Sets("sprk_derived", "set")),
        ]);

        var decision = (await registry.EvaluateAsync(Table, [CreateRow()], Context)).Single();

        decision.IsAccepted.Should().BeTrue();
        seen.Supplied.Should().BeNull("the registry passes the writer's declaration through unchanged, and none was made");
        seen.Judged.Should().NotBeNull("the registry sets row 1's columns for every check it runs");
        seen.Judged.Should().BeEquivalentTo(["sprk_name"]);
        seen.Judged!.Contains("SPRK_NAME").Should().BeTrue("matched in any case");
        seen.WorkingColumns.Should().Contain("sprk_derived", "the check still sees the derived value in the working row");
    }

    [Fact]
    public void JudgedColumns_CannotBeSetByAWriter()
    {
        // uac-r2 pass 2 F1: the setter is internal to Spaarke.Dataverse. That is not the protection (the bulk writer lives in the
        // same library): the registry always recomputes the set (Evaluate_ACallerSetJudgedColumns_IsIgnored_TheRegistryRecomputesIt).
        var setter = typeof(InvariantRow).GetProperty(nameof(InvariantRow.JudgedColumns))!.SetMethod!;

        setter.IsPublic.Should().BeFalse();
        setter.IsAssembly.Should().BeTrue("internal to Spaarke.Dataverse");
    }

    // ── uac-r2 pass 2 F1: the declaration is checked against the row ─────────────────────────────────────────────

    [Fact]
    public async Task Evaluate_RowOne_ProbeA_AnEmptyDeclaration_DoesNotHideTheRowsServerOwnedColumns()
    {
        var row = WithOwnerBind(CreateRow(), declared: []);
        row.Row["sprk_securitybu"] = new EntityReference("businessunit", Guid.NewGuid());
        row.Row["overriddencreatedon"] = DateTime.UtcNow;
        var onlyOverride = WithOwnerBind(CreateRow(), declared: []);
        onlyOverride.Row["overriddencreatedon"] = DateTime.UtcNow;

        var decisions = await RowOneRegistry().EvaluateAsync(Table, [row, onlyOverride], Context);

        decisions[0].Code.Should().Be(ServerOwnedColumnRule.BlockedColumnCode, "the row carries it, whatever is declared");
        decisions[0].Column.Should().Be("sprk_securitybu");
        decisions[1].Code.Should().Be(ServerOwnedColumnRule.BlockedColumnCode);
        decisions[1].Column.Should().Be("overriddencreatedon");
    }

    [Fact]
    public async Task Evaluate_RowOne_ProbeB_AnUpdateWhoseDeclarationLeavesOutThePayloadsOwnerId_IsRefused()
    {
        var stored = new Entity(Table) { ["sprk_name"] = "stored" };
        var payload = new Entity(Table) { ["sprk_description"] = "d", ["ownerid"] = new EntityReference("systemuser", Guid.NewGuid()) };
        var update = new InvariantRow(payload, InvariantOperation.Update(stored))
        {
            SuppliedColumns = new[] { "sprk_description" }.ToFrozenSet(StringComparer.OrdinalIgnoreCase),
        };

        var decision = (await RowOneRegistry().EvaluateAsync(Table, [update], Context)).Single();

        decision.Code.Should().Be(ServerOwnedColumnRule.BlockedColumnCode, "an Update has no owner-bind exemption");
        decision.Column.Should().Be("ownerid");
    }

    [Fact]
    public async Task Evaluate_RowOne_ProbeC_ADeclarationWithATrailingSpace_StillJudgesTheColumn()
    {
        var carried = WithOwnerBind(CreateRow(), declared: ["sprk_name", "createdon "]);
        carried.Row["createdon"] = DateTime.UtcNow;
        var declaredOnly = WithOwnerBind(CreateRow(), declared: ["sprk_name", "createdon "]);

        var decisions = await RowOneRegistry().EvaluateAsync(Table, [carried, declaredOnly], Context);

        decisions[0].Code.Should().Be(ServerOwnedColumnRule.BlockedColumnCode);
        decisions[0].Column.Should().Be("createdon");
        decisions[1].Code.Should().Be(ServerOwnedColumnRule.BlockedColumnCode, "the declared column is trimmed before it is judged");
        decisions[1].Column.Should().Be("createdon");
    }

    [Fact]
    public async Task Evaluate_RowOne_ProbeD_AnUndeclaredColumnTheRowCarries_IsJudged()
    {
        var row = WithOwnerBind(CreateRow(), declared: ["sprk_name"]);
        row.Row["owningbusinessunit"] = new EntityReference("businessunit", Guid.NewGuid());

        var decision = (await RowOneRegistry().EvaluateAsync(Table, [row], Context)).Single();

        decision.Code.Should().Be(ServerOwnedColumnRule.BlockedColumnCode);
        decision.Column.Should().Be("owningbusinessunit");
    }

    [Fact]
    public async Task Evaluate_RowOne_TheSeamsOwnerBind_PassesOnlyWithADeclarationThatNamesNoOwner()
    {
        var declared = WithOwnerBind(CreateRow(), declared: ["sprk_name"]);
        var undeclared = WithOwnerBind(CreateRow(), declared: ["sprk_name"]) with { SuppliedColumns = null };
        var bindForm = WithOwnerBind(CreateRow(), declared: ["sprk_name", "OwnerId@odata.bind"]);

        var decisions = await RowOneRegistry().EvaluateAsync(Table, [declared, undeclared, bindForm], Context);

        decisions[0].IsAccepted.Should().BeTrue("declared without ownerid: the bind is the seam's own (row 5 proves it)");
        decisions[1].Code.Should().Be(ServerOwnedColumnRule.BlockedColumnCode, "undeclared: fail closed");
        decisions[1].Column.Should().Be("ownerid");
        decisions[2].Code.Should().Be(ServerOwnedColumnRule.BlockedColumnCode, "a declaration naming any form of ownerid keeps it judged");
        decisions[2].Column.Should().Be("ownerid");
    }

    // ── uac-r2 pass 2 item 2 and conditions a, c: derived keys are judged by the registry ──────────────────────

    [Fact]
    public async Task Evaluate_ADerivedServerOwnedColumn_IsAcceptedWhenItsDerivationDeclaresIt_AndRefusedWhenItDoesNot()
    {
        // A document's access record: row 1 refuses it to a source, and row 7's derivation is its one bulk-path writer.
        const string table = RecordColumnSets.DocumentTable;
        const string column = RecordColumnSets.DocumentAccessRecordColumn;
        var rowOne = new InvariantEntry(
            table, ServerOwnedColumnsCheck.Order, new ServerOwnedColumnsCheck(table, RecordColumnSets.R1TableColumnPolicies[table]));
        InvariantRow Row() => new(new Entity(table) { ["sprk_name"] = "n" }, InvariantOperation.Create);
        var declaring = Registry([rowOne, new InvariantEntry(table, 1, new Sets(column, "v", declares: [column]))]);
        var undeclaring = Registry([rowOne, new InvariantEntry(table, 1, new Sets(column, "v"))]);

        var accepted = (await declaring.EvaluateAsync(table, [Row()], Context)).Single();
        accepted.IsAccepted.Should().BeTrue("the derivation that proposed it declares it");
        accepted.DerivedValues.Should().ContainKey(column);

        var refused = (await undeclaring.EvaluateAsync(table, [Row()], Context)).Single();
        refused.Code.Should().Be(ServerOwnedColumnRule.BlockedColumnCode, "an undeclared derivation may not set a server-owned column");
        refused.Column.Should().Be(column);

        var named = Row();
        named.Row[column] = "v";
        var sourceNamed = (await declaring.EvaluateAsync(table, [named], Context)).Single();
        sourceNamed.Code.Should().Be(ServerOwnedColumnRule.BlockedColumnCode, "the source named it: a declaration covers derived values only");
        sourceNamed.Column.Should().Be(column);
    }

    [Fact]
    public async Task Evaluate_ADerivationProposingTheSecureBusinessUnitWithoutDeclaringIt_IsRefused()
    {
        var registry = Registry([new InvariantEntry(Table, 1, new Sets("sprk_securitybu", Guid.NewGuid()))]);

        var decision = (await registry.EvaluateAsync(Table, [CreateRow()], Context)).Single();

        decision.IsAccepted.Should().BeFalse();
        decision.Code.Should().Be(RecordInvariantRegistry.DerivedHardColumnCode);
        decision.Column.Should().Be("sprk_securitybu");
    }

    public static TheoryData<string> NeverDerived()
    {
        var data = new TheoryData<string>();
        foreach (var column in RecordColumnSets.NeverDerivedColumns.Order(StringComparer.Ordinal))
            data.Add(column);
        return data;
    }

    [Theory]
    [MemberData(nameof(NeverDerived))]
    public async Task Evaluate_ADerivationProposingANeverDerivedColumn_IsRefused_EvenWhenItDeclaresIt(string column)
    {
        var registry = Registry([RowOneEntry(), new InvariantEntry(Table, 1, new Sets(column, "v", declares: [column]))]);
        var upper = Registry([new InvariantEntry(Table, 1, new Sets(column.ToUpperInvariant() + "@odata.bind", "v", declares: [column]))]);

        var decision = (await registry.EvaluateAsync(Table, [CreateRow()], Context)).Single();
        var bindForm = (await upper.EvaluateAsync(Table, [CreateRow()], Context)).Single();

        decision.Code.Should().Be(RecordInvariantRegistry.DerivedHardColumnCode, "no declaration covers a column of the hard set");
        decision.Column.Should().Be(column);
        bindForm.Code.Should().Be(RecordInvariantRegistry.NonCanonicalColumnCode, "uac-r2 pass 3: a non-canonical derived key is refused first");
        bindForm.Column.Should().Be(column.ToUpperInvariant() + "@odata.bind");
    }

    // ── uac-r2 pass 3 F2: non-canonical key forms ───────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("ownerid @odata.bind")]
    [InlineData("sprk_securitybu @odata.bind")]
    [InlineData("sprk_rulekey @odata.bind")]
    [InlineData("_owningbusinessunit _value")]
    [InlineData("sprk_accesspermission @odata.bind")]
    [InlineData("OwnerId")]
    [InlineData(" ownerid ")]
    public async Task Evaluate_ANonCanonicalDerivedKey_IsRefused_OnACreateDeclaringOnlyTheName(string key)
    {
        var registry = Registry([RowOneEntry(), new InvariantEntry(Table, 1, new Sets(key, "v"))]);

        var decision = (await registry.EvaluateAsync(Table, [WithOwnerBind(CreateRow(), declared: ["sprk_name"])], Context)).Single();

        decision.IsAccepted.Should().BeFalse("a derived key that is not a canonical logical name is never written");
        decision.Code.Should().Be(RecordInvariantRegistry.NonCanonicalColumnCode);
        decision.Column.Should().Be(key);
    }

    [Theory]
    [InlineData("sprk_securitybu @odata.bind", "sprk_securitybu")]
    [InlineData("sprk_accesspermission @odata.bind", "sprk_accesspermission")]
    public async Task Evaluate_ANonCanonicalDerivedKey_IsRefused_EvenWhenItsDerivationDeclaresTheColumn(string key, string column)
    {
        var registry = Registry([RowOneEntry(), new InvariantEntry(Table, 1, new Sets(key, "v", declares: [column]))]);

        var decision = (await registry.EvaluateAsync(Table, [WithOwnerBind(CreateRow(), declared: ["sprk_name"])], Context)).Single();

        decision.Code.Should().Be(RecordInvariantRegistry.NonCanonicalColumnCode);
        decision.Column.Should().Be(key);
    }

    [Theory]
    [InlineData("OwnerId")]
    [InlineData(" ownerid ")]
    [InlineData("ownerid @odata.bind")]
    [InlineData("_ownerid_value")]
    [InlineData("Sprk_Description")]
    public async Task Evaluate_ANonCanonicalRowKey_BesideTheSeamsOwnerBind_IsRefusedOnItsShape(string key)
    {
        var row = WithOwnerBind(CreateRow(), declared: ["sprk_name"]);
        row.Row[key] = new EntityReference("systemuser", Guid.NewGuid());
        var judged = new CapturesSuppliedColumns();

        var decision = (await Registry([RowOneEntry(), new InvariantEntry(Table, 1, judged)]).EvaluateAsync(Table, [row], Context)).Single();

        decision.Code.Should().Be(RecordInvariantRegistry.NonCanonicalColumnCode);
        decision.Column.Should().Be(key);
        judged.Calls.Should().Be(0, "a shape-refused row reaches no invariant");
    }

    [Fact]
    public async Task Evaluate_ADeclarationNamingABindFormOfOwnerIdWithASpace_KeepsTheBindJudged()
    {
        var row = WithOwnerBind(CreateRow(), declared: ["sprk_name", "ownerid @odata.bind"]);

        var decision = (await RowOneRegistry().EvaluateAsync(Table, [row], Context)).Single();

        decision.Code.Should().Be(ServerOwnedColumnRule.BlockedColumnCode, "the declaration names a form of ownerid, trimmed");
        decision.Column.Should().Be("ownerid");
    }

    [Fact]
    public async Task Evaluate_ACanonicalRowWithTheSeamsOwnerBind_IsStillAccepted()
    {
        var row = WithOwnerBind(CreateRow(), declared: ["sprk_name", "sprk_description", RecordColumnSets.MatterNumberColumn]);
        row.Row["sprk_description"] = "d";
        row.Row[RecordColumnSets.MatterNumberColumn] = RecordNumberFixture.LegacyNumber; // slice 4c: row 10 requires it

        var registry = new RecordInvariantRegistry(RecordInvariants.Entries, OwnerFixture.Loaders()); // slice 4e: and its owner's answer
        var decision = (await registry.EvaluateAsync(Table, [RecordNumberFixture.WithOwnerBind(row)], Context)).Single();

        decision.IsAccepted.Should().BeTrue("the SDK's lowercase logical names, and the seam's own ownerid bind, pass");
    }

    [Theory]
    [InlineData("OwnerId")]
    [InlineData(" ownerid ")]
    [InlineData("ownerid@odata.bind")]
    [InlineData("_ownerid_value")]
    public void TheCheck_ExemptsOnlyTheOrdinalOwnerIdKey_AndNotWhenAnotherKeyNamesTheOwner(string other)
    {
        // Outside the registry (no shape refusal): the exemption itself must not drop a second owner key.
        var check = new ServerOwnedColumnsCheck(Table, RecordColumnSets.R1TableColumnPolicies[Table]);
        var row = WithOwnerBind(CreateRow(), declared: ["sprk_name"]);
        row.Row[other] = new EntityReference("systemuser", Guid.NewGuid());
        var onlyOther = new InvariantRow(new Entity(Table) { ["sprk_name"] = "row", [other] = "x" }, InvariantOperation.Create)
        {
            SuppliedColumns = new[] { "sprk_name" }.ToFrozenSet(StringComparer.OrdinalIgnoreCase),
        };

        var beside = check.Check(row, Context, ReferenceSnapshot.Empty);

        beside.IsAccepted.Should().BeFalse("a second key naming the owner cancels the seam's exemption");
        beside.Code.Should().Be(ServerOwnedColumnRule.BlockedColumnCode);
        ServerOwnedColumnsCheck.JudgedColumnsOf(onlyOther).Should().Contain(other.Trim(), "only the ordinal key ownerid is the seam's bind");
    }

    [Fact]
    public void TheCheck_ExemptsTheSeamsOrdinalOwnerIdBind_WhenItIsTheOnlyOwnerKey()
    {
        var row = WithOwnerBind(CreateRow(), declared: ["sprk_name"]);

        ServerOwnedColumnsCheck.JudgedColumnsOf(row).Should().BeEquivalentTo(["sprk_name"]);
    }

    // ── uac-r2 pass 3 F3: a caller-set JudgedColumns is ignored ─────────────────────────────────────────────────────

    [Fact]
    public async Task Evaluate_ACallerSetJudgedColumns_IsIgnored_TheRegistryRecomputesIt()
    {
        var stored = new Entity(Table) { ["sprk_name"] = "stored" };
        var payload = new Entity(Table) { ["sprk_description"] = "d", ["ownerid"] = new EntityReference("systemuser", Guid.NewGuid()) };
        var update = new InvariantRow(payload, InvariantOperation.Update(stored)) { JudgedColumns = FrozenSet<string>.Empty };

        var decision = (await RowOneRegistry().EvaluateAsync(Table, [update], Context)).Single();

        decision.Code.Should().Be(ServerOwnedColumnRule.BlockedColumnCode, "an empty caller-set JudgedColumns cannot hide the payload's ownerid");
        decision.Column.Should().Be("ownerid");
    }

    [Fact]
    public async Task Evaluate_AColumnDeclaredByOneDerivationButProposedByAnother_IsRefused()
    {
        var declaresOnly = new Sets("sprk_name2", "x", declares: [RecordColumnSets.MatterNumberColumn]);
        var proposesOnly = new Sets(RecordColumnSets.MatterNumberColumn, 1);
        var both = new Sets(RecordColumnSets.MatterNumberColumn, 1, declares: [RecordColumnSets.MatterNumberColumn]);

        var xy = Registry([new InvariantEntry(Table, 1, declaresOnly), new InvariantEntry(Table, 2, proposesOnly)]);
        var agreeing = Registry([new InvariantEntry(Table, 1, both), new InvariantEntry(Table, 2, proposesOnly)]);

        var refused = (await xy.EvaluateAsync(Table, [CreateRow()], Context)).Single();
        refused.Code.Should().Be(ServerOwnedColumnRule.BlockedColumnCode, "the declaration is the proposer's own, not any derivation's");
        refused.Column.Should().Be(RecordColumnSets.MatterNumberColumn);

        var alsoRefused = (await agreeing.EvaluateAsync(Table, [CreateRow()], Context)).Single();
        alsoRefused.Code.Should().Be(ServerOwnedColumnRule.BlockedColumnCode, "every proposer must declare it, even one that agrees on the value");
    }

    [Fact]
    public async Task Evaluate_TheSameDerivationTypeDeclaringForAnotherTable_DoesNotCoverThisTable()
    {
        // A derivation is registered per table (InvariantEntry); the registration scopes its declaration. The project's instance
        // declares the column; the matter's instance of the same type does not, so the matter refuses it.
        const string project = "sprk_project";
        var registry = Registry(
        [
            new InvariantEntry(project, 1, new Sets(RecordColumnSets.MatterNumberColumn, 1, declares: [RecordColumnSets.MatterNumberColumn])),
            new InvariantEntry(Table, 1, new Sets(RecordColumnSets.MatterNumberColumn, 1)),
        ]);

        var onProject = (await registry.EvaluateAsync(
            project, [new InvariantRow(new Entity(project) { ["sprk_name"] = "row" }, InvariantOperation.Create)], Context)).Single();
        var onMatter = (await registry.EvaluateAsync(Table, [CreateRow()], Context)).Single();

        onProject.IsAccepted.Should().BeTrue("the project's registration declares it");
        onMatter.Code.Should().Be(ServerOwnedColumnRule.BlockedColumnCode, "the declaration registered for the project does not cover the matter");
        onMatter.Column.Should().Be(RecordColumnSets.MatterNumberColumn);
    }

    [Fact]
    public async Task Evaluate_ADerivedNonServerOwnedColumn_NeedsNoDeclaration()
    {
        var registry = Registry([RowOneEntry(), new InvariantEntry(Table, 1, new Sets("sprk_description", "d"))]);

        (await registry.EvaluateAsync(Table, [CreateRow()], Context)).Single().IsAccepted.Should().BeTrue();
    }

    [Fact]
    public async Task Evaluate_ADerivationWhoseDeclarationIsNull_FaultsTheRow()
    {
        var registry = Registry([new InvariantEntry(Table, 1, new NullDeclaration())]);

        var decision = (await registry.EvaluateAsync(Table, [CreateRow()], Context)).Single();

        decision.Code.Should().Be(RecordInvariantRegistry.FaultCode, "a declaration that cannot be read fails closed");
    }

    // ── Slice 4d-1: derived keys and row 9 (whatever is declared) ─────────────────────────────────────────────────────

    [Theory]
    [InlineData("sprk_matter", "sprk_ai_search_index")]
    [InlineData("sprk_matter", "sprk_searchindexname")]
    [InlineData("contact", "sprk_ai_search_index")]
    [InlineData("sprk_madeup", "sprk_ai_search_index")]
    public async Task Evaluate_ADerivedSearchIndexColumn_IsRefused_DeclaredOrNot_OnEveryTable(string table, string column)
    {
        var undeclared = await DecideDerived(table, new Sets(column, "v"));
        var declared = await DecideDerived(table, new Sets(column, "v", declares: [column]));

        foreach (var decision in new[] { undeclared, declared })
        {
            decision.IsAccepted.Should().BeFalse();
            decision.Code.Should().Be(SearchIndexColumnsCheck.ServerOnlyCode);
            decision.Column.Should().Be(column);
        }
    }

    [Fact]
    public async Task Evaluate_ADerivedColumnNamedLikeTheSearchIndex_IsAccepted() =>
        (await DecideDerived(Table, new Sets("sprk_searchindexed", true))).IsAccepted.Should().BeTrue("a similar name is another column");

    // ── Slice 4d-1: derived keys and row 2 (exempt only when every proposer declares) ─────────────────────────────────

    /// <summary>table, derived column, row 2's code: columns row 1 does not hold, one or more per arm row 2 alone answers.</summary>
    public static TheoryData<string, string, string> RowTwoOnlyColumns() => new()
    {
        { "sprk_document", "sprk_accesspermission", AppOnlyColumnRule.Codes.Narrowing },
        { "sprk_communication", "sprk_accesspermission", AppOnlyColumnRule.Codes.Narrowing },
        { "sprk_document", "sprk_parentdocument", AppOnlyColumnRule.Codes.DocumentLink },
        { "sprk_document", "sprk_filepath", AppOnlyColumnRule.Codes.DocumentBffColumn },
        { "sprk_matter", "sprk_issecure", AppOnlyColumnRule.Codes.SecureRoot },
        { "sprk_project", "sprk_accessinheritance", AppOnlyColumnRule.Codes.SecureRoot },
        { "contact", "sprk_standinggrant", AppOnlyColumnRule.Codes.AccessColumn },
        { "sprk_communication", "sprk_isinternalonly", AppOnlyColumnRule.Codes.AccessColumn },
        { "sprk_event", "sprk_createdbycontact", AppOnlyColumnRule.Codes.Creator },
    };

    [Theory]
    [MemberData(nameof(RowTwoOnlyColumns))]
    public async Task Evaluate_ADerivedRowTwoColumn_IsRefusedUndeclared_WithRowTwosCode_AndDeclaredOnlyWhereOneIsNamed(
        string table, string column, string code)
    {
        var refused = await DecideDerived(table, new Sets(column, "v"));
        var accepted = await DecideDerived(table, new Sets(column, "v", declares: [column]));

        refused.IsAccepted.Should().BeFalse("no check judges a derived key, so the registry asks row 2's rule");
        refused.Code.Should().Be(code);
        refused.Column.Should().Be(column);
        if (RecordColumnSupply.For(table, column) is { Derivations.Count: 0 })
        {
            accepted.Code.Should().Be(ColumnSupplyCheck.NotFromDerivationCode, "no derivation is named for it, whatever it declares");
        }
        else
        {
            accepted.IsAccepted.Should().BeTrue("the derivation that proposed it declares it");
            accepted.DerivedValues.Should().ContainKey(column);
        }

        var named = new InvariantRow(new Entity(table) { [column] = "v" }, InvariantOperation.Create);
        new AccessColumnsCheck(table, RecordColumnSets.R1TableColumnPolicies[table]).Check(named, Context, ReferenceSnapshot.Empty)
            .Code.Should().Be(code, "the source naming it gets the same answer from the same inputs");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Evaluate_ADerivedRowTwoColumnWithTwoProposers_OneOfWhichDoesNotDeclareIt_IsRefused_InEitherOrder(bool declaringFirst)
    {
        const string column = "sprk_accesspermission";
        var declaring = new Sets(column, 1, declares: [column]);
        var silent = new Sets(column, 1);

        var mixed = await DecideDerived("sprk_document", declaringFirst ? [declaring, silent] : [silent, declaring]);
        var agreed = await DecideDerived("sprk_document", declaring, new Sets(column, 1, declares: [column]));

        mixed.Code.Should().Be(AppOnlyColumnRule.Codes.Narrowing, "every proposer must declare it");
        mixed.Column.Should().Be(column);
        agreed.IsAccepted.Should().BeTrue("both declare it");
    }

    [Fact]
    public async Task Evaluate_ADerivedKeyThatIsNotAWellFormedName_IsRefusedMalformed()
    {
        // Canonical (equal to its own normalised form), so the first arm passes it; row 2's last arm does not.
        var decision = await DecideDerived(Table, new Sets("sprk description", "v"));

        decision.Code.Should().Be(AppOnlyColumnRule.Codes.Malformed);
        decision.Column.Should().Be("sprk description");
    }

    [Fact]
    public async Task Evaluate_OnATableWithNoR1Policy_EveryDerivedKeyIsRefusedUndecided_DeclaredOrNot_AfterRowOne()
    {
        const string madeUp = "sprk_madeup";

        var ordinary = await DecideDerived(madeUp, new Sets("sprk_description", "d"));
        var declared = await DecideDerived(madeUp, new Sets("sprk_description", "d", declares: ["sprk_description"]));
        var rowOne = await DecideDerived(madeUp, new Sets("sprk_createdbyperson", "p"));

        foreach (var decision in new[] { ordinary, declared })
        {
            decision.Code.Should().Be(AppOnlyColumnRule.Codes.Undecided, "row 2 has no inputs for the table: fail closed, never exempt");
            decision.Column.Should().Be("sprk_description");
        }

        rowOne.Code.Should().Be(ServerOwnedColumnRule.BlockedColumnCode, "the row-1 arm answers first, as before");
    }

    // ── Slice 4d-1: a declaration is a canonical logical name, or the row faults ──────────────────────────────────────

    [Theory]
    [InlineData("Sprk_AccessPermission")]
    [InlineData(" sprk_accesspermission ")]
    [InlineData("sprk_accesspermission@odata.bind")]
    [InlineData("_sprk_accesspermission_value")]
    [InlineData("sprk access")]
    [InlineData("")]
    [InlineData(" ")]
    public async Task Evaluate_ADeclarationThatIsNotACanonicalLogicalName_FaultsTheRow_WhateverTheProposedKey(string declaration)
    {
        var protectedKey = await DecideDerived("sprk_document", new Sets("sprk_accesspermission", 1, declares: [declaration]));
        var ordinaryKey = await DecideDerived("sprk_document", new Sets("sprk_description", "d", declares: [declaration]));
        var besideACanonicalOne = await DecideDerived(
            "sprk_document", new Sets("sprk_filepath", "p", declares: ["sprk_filepath", declaration]));
        var secondProposer = await DecideDerived(
            "sprk_document", new Sets("sprk_accesspermission", 1), new Sets("sprk_accesspermission", 1, declares: [declaration]));

        foreach (var decision in new[] { protectedKey, ordinaryKey, besideACanonicalOne, secondProposer })
            decision.Code.Should().Be(RecordInvariantRegistry.FaultCode, "a declaration is never trimmed or lower-cased into a match");
    }

    [Fact]
    public async Task Evaluate_ACanonicalDeclarationOfAColumnNotProposed_IsNoFault() =>
        (await DecideDerived("sprk_document", new Sets("sprk_description", "d", declares: ["sprk_accesspermission"])))
            .IsAccepted.Should().BeTrue();

    // ── Slice 4d-1: every derived key is judged, not only the first, and a record number is one of them ───────────────

    [Theory]
    [InlineData("sprk_matter", RecordColumnSets.MatterNumberColumn, ServerOwnedColumnRule.BlockedColumnCode)] // row 1
    [InlineData("sprk_matter", "sprk_issecure", AppOnlyColumnRule.Codes.SecureRoot)] // row 2
    [InlineData("sprk_document", "sprk_filepath", AppOnlyColumnRule.Codes.DocumentBffColumn)] // row 2
    public async Task Evaluate_AHarmlessDerivedKeySortingFirst_DoesNotCoverAProtectedUndeclaredOne(
        string table, string protectedColumn, string code)
    {
        const string harmless = "sprk_description";
        string.CompareOrdinal(harmless, protectedColumn).Should().BeNegative("the harmless key is judged first");

        var decision = await DecideDerived(table, new SetsSeveral(harmless, protectedColumn));

        decision.IsAccepted.Should().BeFalse();
        decision.Code.Should().Be(code);
        decision.Column.Should().Be(protectedColumn);
    }

    [Theory]
    [InlineData("sprk_matter", RecordColumnSets.MatterNumberColumn)]
    [InlineData("sprk_project", RecordColumnSets.ProjectNumberColumn)]
    [InlineData("sprk_event", RecordColumnSets.EventNumberColumn)]
    public async Task Evaluate_ADerivedRecordNumber_IsRefusedUndeclared_WithRowOnesCode(string table, string column)
    {
        // Row 1's CHECK lets a source keep a legacy number (Q-F3); a derivation gets no such allowance.
        var undeclared = await DecideDerived(table, new Sets(column, "LEGACY-0042"));
        var declared = await DecideDerived(table, new Sets(column, "LEGACY-0042", declares: [column]));

        undeclared.Code.Should().Be(ServerOwnedColumnRule.BlockedColumnCode);
        undeclared.Column.Should().Be(column);
        declared.IsAccepted.Should().BeTrue("the refusal is for the undeclared derivation");
    }

    /// <summary>The decision on one plain Create of <paramref name="table"/> with only <paramref name="derivations"/> registered.</summary>
    private static async Task<InvariantRowDecision> DecideDerived(string table, params IRowDerivation[] derivations) =>
        (await Registry(derivations.Select((derivation, i) => new InvariantEntry(table, i + 1, derivation)))
            .EvaluateAsync(table, [new InvariantRow(new Entity(table) { ["sprk_name"] = "row" }, InvariantOperation.Create)], Context))
        .Single();

    [Fact]
    public async Task Evaluate_ACallerSetSuppliedColumns_IsUsedAsGiven_NotRecomputedFromTheRow()
    {
        var seen = new CapturesSuppliedColumns();
        var registry = Registry([new InvariantEntry(Table, 1, seen)]);
        var declared = new[] { "sprk_name" }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);
        var row = CreateRow() with { SuppliedColumns = declared };
        row.Row["ownerid"] = new EntityReference("systemuser", Guid.NewGuid());

        await registry.EvaluateAsync(Table, [row], Context);

        seen.Supplied.Should().BeSameAs(declared, "the registry never overwrites the caller's declaration");
        seen.WorkingColumns.Should().Contain("ownerid", "the bind is still in the row the writer sends");
    }

    [Fact]
    public async Task Evaluate_RowOneOnACreate_WithTheSourceColumnsDeclared_DoesNotJudgeTheWritersOwnerBind()
    {
        var registry = RowOneRegistry();

        var bound = WithOwnerBind(CreateRow(), declared: ["sprk_name"]);
        var boundAndNamed = WithOwnerBind(CreateRow(), declared: ["sprk_name", "createdon"]);
        boundAndNamed.Row["createdon"] = DateTime.UtcNow;

        var decisions = await registry.EvaluateAsync(Table, [bound, boundAndNamed], Context);

        decisions[0].IsAccepted.Should().BeTrue("the bind is not in the declared source columns");
        decisions[1].Code.Should().Be(ServerOwnedColumnRule.BlockedColumnCode, "the source's other columns are still judged");
        decisions[1].Column.Should().Be("createdon");
    }

    [Fact]
    public async Task Evaluate_RowOneOnACreate_WhoseSourceNamedOwnerId_IsRefused()
    {
        var decision = (await RowOneRegistry().EvaluateAsync(
            Table, [WithOwnerBind(CreateRow(), declared: ["sprk_name", "OwnerId"])], Context)).Single();

        decision.Code.Should().Be(ServerOwnedColumnRule.BlockedColumnCode, "the source named ownerid: provenance, not name, decides");
        decision.Column.Should().Be("ownerid");
    }

    [Fact]
    public async Task Evaluate_RowOneOnACreate_WithNoDeclaration_JudgesTheOwnerBind_AndRefuses()
    {
        // Fail closed: the writer must declare its source columns; undeclared, the registry judges every key it was handed.
        var undeclared = CreateRow();
        undeclared.Row["ownerid"] = new EntityReference("systemuser", Guid.NewGuid());

        var decision = (await RowOneRegistry().EvaluateAsync(Table, [undeclared], Context)).Single();

        decision.Code.Should().Be(ServerOwnedColumnRule.BlockedColumnCode);
        decision.Column.Should().Be("ownerid");
    }

    [Fact]
    public async Task Evaluate_RowOneOnAnUpdate_APayloadNamingOwnerId_IsRefused()
    {
        var stored = new Entity(Table) { ["sprk_name"] = "stored", ["ownerid"] = new EntityReference("systemuser", Guid.NewGuid()) };
        var payload = new Entity(Table) { ["sprk_description"] = "d", ["ownerid"] = new EntityReference("systemuser", Guid.NewGuid()) };

        var decision = (await RowOneRegistry().EvaluateAsync(
            Table, [new InvariantRow(payload, InvariantOperation.Update(stored))], Context)).Single();

        decision.Code.Should().Be(ServerOwnedColumnRule.BlockedColumnCode);
        decision.Column.Should().Be("ownerid");
    }

    [Fact]
    public async Task Evaluate_RowOne_JudgesADeclaredColumnTheRowDoesNotCarry()
    {
        // "Exactly the declared columns": a declared source column is judged even when the target no longer carries it.
        var decision = (await RowOneRegistry().EvaluateAsync(
            Table, [WithOwnerBind(CreateRow(), declared: ["sprk_name", "sprk_containerid"])], Context)).Single();

        decision.Code.Should().Be(ServerOwnedColumnRule.BlockedColumnCode);
        decision.Column.Should().Be("sprk_containerid");
    }

    [Theory]
    [InlineData("contact")]
    [InlineData("sprk_project")]
    public async Task Evaluate_ARowOfAnotherTable_IsRefusedAsATableMismatch_AndJudgedByNoInvariant(string rowTable)
    {
        var judged = new CapturesSuppliedColumns();
        var registry = Registry([new InvariantEntry(Table, 1, judged)]);
        var mismatched = new InvariantRow(new Entity(rowTable) { ["sprk_name"] = "row" }, InvariantOperation.Create);

        var decisions = await registry.EvaluateAsync(Table, [mismatched, CreateRow()], Context);

        decisions[0].Code.Should().Be(RecordInvariantRegistry.TableMismatchCode);
        decisions[1].IsAccepted.Should().BeTrue("only the mismatched row is refused");
        judged.Calls.Should().Be(1, "the mismatched row reaches no invariant");
    }

    [Fact]
    public async Task Evaluate_AMatterRowEvaluatedUnderContact_IsRefusedAsATableMismatch()
    {
        var registry = new RecordInvariantRegistry(RecordInvariants.Entries, []);

        var decision = (await registry.EvaluateAsync("contact", [CreateRow()], Context)).Single();

        decision.IsAccepted.Should().BeFalse();
        decision.Code.Should().Be(RecordInvariantRegistry.TableMismatchCode);
    }

    [Fact]
    public async Task Evaluate_TheTableMatch_IsTrimmedAndInAnyCase()
    {
        var registry = Registry([new InvariantEntry(Table, 1, new RejectWhen("c", _ => false))]);
        var row = new InvariantRow(new Entity(" SPRK_Matter ") { ["sprk_name"] = "row" }, InvariantOperation.Create);

        (await registry.EvaluateAsync(Table, [row], Context)).Single().IsAccepted.Should().BeTrue();
    }

    [Fact]
    public async Task Evaluate_AMatterRowWithARelatedChildNamingCreatedOn_IsRefused_AsADeepInsert()
    {
        var registry = new RecordInvariantRegistry(RecordInvariants.Entries, []);
        var row = CreateRow();
        var child = new Entity("sprk_event") { ["sprk_eventname"] = "child", ["createdon"] = DateTime.UtcNow };
        row.Row.RelatedEntities[new Relationship("sprk_matter_sprk_event")] = new EntityCollection([child]);

        var decision = (await registry.EvaluateAsync(Table, [row], Context)).Single();

        decision.IsAccepted.Should().BeFalse("the child's columns would be written unjudged");
        decision.Code.Should().Be(RecordInvariantRegistry.RelatedEntitiesRefusedCode);
    }

    [Fact]
    public async Task Evaluate_ARowWithKeyAttributes_IsRefused()
    {
        var registry = Registry([new InvariantEntry(Table, 1, new RejectWhen("c", _ => false))]);
        var row = CreateRow();
        row.Row.KeyAttributes["sprk_matternumber"] = "MAT-000001";

        var decision = (await registry.EvaluateAsync(Table, [row], Context)).Single();

        decision.Code.Should().Be(RecordInvariantRegistry.KeyAttributesRefusedCode);
    }

    [Fact]
    public async Task Evaluate_AShapeRefusedRow_AsksNoFacts()
    {
        var loader = new SecureParentLoader(secure: []);
        var registry = Registry([new InvariantEntry(Table, 1, new SecureParentCheck())], [loader]);
        var mismatched = new InvariantRow(
            new Entity("contact") { ["sprk_parent"] = new EntityReference("sprk_project", Guid.NewGuid()) }, InvariantOperation.Create);

        await registry.EvaluateAsync(Table, [mismatched], Context);

        loader.Calls.Should().Be(0);
    }

    [Fact]
    public async Task Evaluate_TheDecisionsAndTheDerivedValues_CannotBeCastBackAndChanged()
    {
        var registry = Registry([new InvariantEntry(Table, 1, new Sets("sprk_x", "a"))]);

        var decisions = await registry.EvaluateAsync(Table, [CreateRow()], Context);

        decisions.Should().NotBeAssignableTo<InvariantRowDecision[]>();
        decisions.Should().NotBeAssignableTo<List<InvariantRowDecision>>();
        var replace = () => ((IList<InvariantRowDecision>)decisions)[0] = InvariantRowDecision.Accept();
        replace.Should().Throw<NotSupportedException>();
        decisions[0].DerivedValues.Should().NotBeAssignableTo<Dictionary<string, object?>>();
        var change = () => ((IDictionary<string, object?>)decisions[0].DerivedValues)["sprk_x"] = "b";
        change.Should().Throw<NotSupportedException>();
    }

    private static RecordInvariantRegistry RowOneRegistry() => Registry([RowOneEntry()]);

    private static InvariantEntry RowOneEntry() => new(
        Table, ServerOwnedColumnsCheck.Order, new ServerOwnedColumnsCheck(Table, RecordColumnSets.R1TableColumnPolicies[Table]));

    /// <summary>The Create seam: the writer declares <paramref name="declared"/> as the source's columns, then binds <c>ownerid</c>.</summary>
    private static InvariantRow WithOwnerBind(InvariantRow row, string[] declared)
    {
        var withDeclaration = row with { SuppliedColumns = declared.ToFrozenSet(StringComparer.OrdinalIgnoreCase) };
        withDeclaration.Row["ownerid"] = new EntityReference("systemuser", Guid.NewGuid());
        return withDeclaration;
    }

    private sealed class CapturesSuppliedColumns : IRowCheck
    {
        public IReadOnlySet<string>? Supplied { get; private set; }

        public IReadOnlySet<string>? Judged { get; private set; }

        public List<string> WorkingColumns { get; } = [];

        public int Calls { get; private set; }

        public string Name => "captures-supplied";

        public CheckResult Check(InvariantRow row, InvariantWriteContext context, IReferenceSnapshot refs)
        {
            Calls++;
            Supplied = row.SuppliedColumns;
            Judged = row.JudgedColumns;
            WorkingColumns.AddRange(row.Row.Attributes.Keys);
            return CheckResult.Accept;
        }
    }

    private static RecordInvariantRegistry Registry(
        IEnumerable<InvariantEntry> entries, IEnumerable<IReferenceFactLoader>? loaders = null) =>
        new(entries, loaders ?? []);

    private static InvariantRow CreateRow(Guid? parent = null)
    {
        var entity = new Entity(Table) { ["sprk_name"] = "row" };
        if (parent is { } id)
        {
            entity["sprk_parent"] = new EntityReference("sprk_project", id);
        }

        return new InvariantRow(entity, InvariantOperation.Create);
    }

    private sealed class RejectWhen(string name, Func<InvariantRow, bool> reject) : IRowCheck
    {
        public string Name => name;

        public CheckResult Check(InvariantRow row, InvariantWriteContext context, IReferenceSnapshot refs) =>
            reject(row) ? CheckResult.Reject($"test.{name}", "sprk_column", "rejected") : CheckResult.Accept;
    }

    private sealed class Sets(string column, object value, string[]? declares = null) : IRowDerivation
    {
        /// <summary>A governed column keeps the name of the derivation it belongs to, so these tests reach the declaration arm
        /// (<see cref="RecordColumnSupplyTests"/> holds the name arm).</summary>
        public string Name => column is RecordColumnSets.AccessPermissionColumn or RecordColumnSets.DocumentAccessRecordColumn
            ? InheritedAccessPermissionCheck.InvariantName
            : $"sets-{column}";

        public IReadOnlySet<string> DerivesServerOwnedColumns { get; } =
            (declares ?? []).ToFrozenSet(StringComparer.OrdinalIgnoreCase);

        public DerivationResult Derive(InvariantRow row, InvariantWriteContext context, IReferenceSnapshot refs) =>
            DerivationResult.Propose(new Dictionary<string, object?> { [column] = value });
    }

    /// <summary>One derivation that proposes every column of <paramref name="columns"/> and declares none.</summary>
    private sealed class SetsSeveral(params string[] columns) : IRowDerivation
    {
        public string Name => "sets-several";

        public DerivationResult Derive(InvariantRow row, InvariantWriteContext context, IReferenceSnapshot refs) =>
            DerivationResult.Propose(columns.ToDictionary(column => column, _ => (object?)"v"));
    }

    private sealed class NullDeclaration : IRowDerivation
    {
        public string Name => "null-declaration";

        public IReadOnlySet<string> DerivesServerOwnedColumns => null!;

        public DerivationResult Derive(InvariantRow row, InvariantWriteContext context, IReferenceSnapshot refs) =>
            DerivationResult.Propose(new Dictionary<string, object?> { ["sprk_accesspermission"] = 1 });
    }

    private sealed class SecureParentCheck : IRowCheck
    {
        public string Name => "secure-parent";

        public IEnumerable<ReferenceFactRequest> FactsNeeded(InvariantRow row, InvariantWriteContext context) =>
            row.Row.GetAttributeValue<EntityReference>("sprk_parent") is { } parent ? [SecureParents.For(parent.Id)] : [];

        public CheckResult Check(InvariantRow row, InvariantWriteContext context, IReferenceSnapshot refs)
        {
            if (row.Row.GetAttributeValue<EntityReference>("sprk_parent") is not { } parent)
            {
                return CheckResult.Accept;
            }

            var fact = refs.Lookup(SecureParents, parent.Id);
            return fact.State switch
            {
                FactState.NotLoaded => CheckResult.Reject("test.undecided", "sprk_parent", "not loaded"),
                FactState.Present when fact.Value => CheckResult.Reject("test.secure", "sprk_parent", "secure"),
                _ => CheckResult.Accept,
            };
        }
    }

    private sealed class ThrowsOnFactsFor(string badName) : IRowCheck
    {
        public string Name => "throws-on-facts";

        public IEnumerable<ReferenceFactRequest> FactsNeeded(InvariantRow row, InvariantWriteContext context) =>
            row.Row.GetAttributeValue<string>("sprk_name") == badName ? throw new FormatException() : [];

        public CheckResult Check(InvariantRow row, InvariantWriteContext context, IReferenceSnapshot refs) => CheckResult.Accept;
    }

    private sealed class SecureParentLoader(IReadOnlyCollection<Guid> secure) : ReferenceFactLoader<Guid, bool>
    {
        public int Calls { get; private set; }

        public List<Guid> Keys { get; } = [];

        public override ReferenceFactKind<Guid, bool> Kind => SecureParents;

        protected override Task<IReadOnlyDictionary<Guid, bool>> LoadAsync(
            IReadOnlyCollection<Guid> keys, InvariantWriteContext context, CancellationToken ct)
        {
            Calls++;
            Keys.AddRange(keys);
            return Task.FromResult<IReadOnlyDictionary<Guid, bool>>(keys.ToDictionary(k => k, secure.Contains));
        }
    }

    private sealed class ThrowingLoader : ReferenceFactLoader<Guid, bool>
    {
        public override ReferenceFactKind<Guid, bool> Kind => SecureParents;

        protected override Task<IReadOnlyDictionary<Guid, bool>> LoadAsync(
            IReadOnlyCollection<Guid> keys, InvariantWriteContext context, CancellationToken ct) =>
            throw new TimeoutException();
    }
}
