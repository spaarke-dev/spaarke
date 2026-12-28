using FluentAssertions;
using Spaarke.Dataverse;
using Spaarke.Dataverse.FieldMapping;
using Sprk.Bff.Api.Api.FieldMappings;
using Sprk.Bff.Api.Services.Ai.Membership;
using Sprk.Bff.Api.Services.Dataverse.FieldMapping;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Dataverse.FieldMapping;

/// <summary>
/// field-mapping-server-write-path-r1 task 040 (FR-23, FR-34) — which rules of a profile a push applies: Copy rules set to
/// Manual Refresh, with the Assigned-To columns set apart (added only when asked for). The rest are counted, never an error.
/// </summary>
public class PushRuleSelectionTests
{
    private const string Target = "sprk_project";

    /// <summary>spaarke-ip-module-r1 (owner 2026-12-25): the rule is skipped and its target named; the rule beside it applies.</summary>
    [Theory]
    [InlineData("sprk_ipright", true)]
    [InlineData(" SPRK_IPRight ", true)]
    [InlineData("sprk_ipfamily", false)]
    [InlineData("sprk_matter", false)]
    public void ARuleThatReadsAColumnNeverCopiedFromTheSource_IsSkipped_AndItsTargetNamed(string source, bool skipped)
    {
        var copy = Rule("sprk_a");
        copy.SourceField = " SPRK_IsSecure ";
        var template = Rule("sprk_b", mappingType: CreateTimeFieldMapping.MappingTypeTemplate);
        template.SourceField = string.Empty;
        template.Expression = "{sprk_title}, {sprk_accesspermission}";
        var stage = Rule("sprk_c");
        stage.SourceField = "sprk_stageid";

        var selected = PushRuleSelection.Select([copy, template, stage], source, Target, includeAssignedTo: false, AssignedTo);

        selected.Rules.Should().Equal(skipped ? [stage] : [copy, stage]);
        selected.SkippedCount.Should().Be(skipped ? 2 : 1, "a push applies Copy rules only");
        selected.Warnings.Should().Equal(skipped
            ? [AccessModelSourceColumns.NotCopiedWarning("sprk_a"), AccessModelSourceColumns.NotCopiedWarning("sprk_b")]
            : []);
    }

    private static FieldMappingRuleEntity Rule(string target, int mappingType = CreateTimeFieldMapping.MappingTypeCopy, int syncMode = SyncMode.ManualRefresh) => new()
    {
        Id = Guid.NewGuid(),
        Name = target,
        SourceField = "sprk_source",
        TargetField = target,
        MappingType = mappingType,
        SyncMode = syncMode,
        IsActive = true,
    };

    private static readonly Func<string, string, bool> AssignedTo =
        (table, column) => table == Target && column.StartsWith("sprk_assigned", StringComparison.Ordinal);

    [Fact]
    public void ACopyRuleAtManualRefresh_IsApplied_AndEveryOtherRuleIsCountedNotApplied()
    {
        var applied = Rule("sprk_a");
        var oneTime = Rule("sprk_b", syncMode: SyncMode.OneTime);
        var asDefault = Rule("sprk_c", CreateTimeFieldMapping.MappingTypeDefault);
        var concat = Rule("sprk_d", CreateTimeFieldMapping.MappingTypeConcat);
        var template = Rule("sprk_e", CreateTimeFieldMapping.MappingTypeTemplate);

        var selected = PushRuleSelection.Select([applied, oneTime, asDefault, concat, template], "sprk_matter", Target, includeAssignedTo: false, AssignedTo);

        selected.Rules.Should().Equal(applied);
        selected.SkippedCount.Should().Be(4);
        // #2181: only the plain Copy rule at One-time is named; the Default, Concat and Template rules are create-time rules.
        selected.OneTimeRuleColumns.Should().Equal("sprk_b");
        selected.Warnings.Should().ContainSingle().Which.Should().Be(PushRuleSelection.OneTimeRuleWarning("sprk_b"));
    }

    [Fact]
    public void ARuleLeftWithoutASyncMode_ReadsAsOneTime_AndIsNotPushed()
    {
        var untouched = new FieldMappingRuleEntity { Name = "r", SourceField = "s", TargetField = "t", IsActive = true };

        var selected = PushRuleSelection.Select([untouched], "sprk_matter", Target, includeAssignedTo: false, AssignedTo);

        selected.Rules.Should().BeEmpty();
        selected.SkippedCount.Should().Be(1);
        // #2181, must fire: a rule with no sync mode set reads as One-time and is named by its target column.
        selected.OneTimeRuleColumns.Should().Equal("t");
        selected.Warnings.Should().ContainSingle().Which.Should().Contain("\"t\"").And.Contain("Manual Refresh");
    }

    /// <summary>#2181, must fire: a plain Copy rule at One-time is named in the warnings and in the columns, in rule order, once per column.</summary>
    [Fact]
    public void APlainCopyRuleAtOneTime_IsNamedByItsTargetColumn_InRuleOrder()
    {
        var first = Rule("sprk_second", syncMode: SyncMode.OneTime);
        var applied = Rule("sprk_applied");
        var repeated = Rule("SPRK_Second", syncMode: SyncMode.OneTime);
        var last = Rule("sprk_first", syncMode: SyncMode.OneTime);

        var selected = PushRuleSelection.Select([first, applied, repeated, last], "sprk_matter", Target, includeAssignedTo: false, AssignedTo);

        selected.Rules.Should().Equal(applied);
        selected.SkippedCount.Should().Be(3);
        selected.OneTimeRuleColumns.Should().Equal("sprk_second", "sprk_first");
        selected.Warnings.Should().HaveCount(3).And.OnlyContain(w =>
            w.Contains("Manual Refresh", StringComparison.Ordinal) && w.Contains("One-time", StringComparison.Ordinal));
        selected.Warnings[0].Should().Contain("\"sprk_second\"");
        selected.Warnings[2].Should().Contain("\"sprk_first\"");
    }

    /// <summary>#2181, must fire: a profile whose only rule is a One-time Copy rule still names it.</summary>
    [Fact]
    public void AProfileWithOnlyAOneTimeRule_NamesIt()
    {
        var selected = PushRuleSelection.Select([Rule("sprk_a", syncMode: SyncMode.OneTime)], "sprk_matter", Target, includeAssignedTo: false, AssignedTo);

        selected.Rules.Should().BeEmpty();
        selected.SkippedCount.Should().Be(1);
        selected.OneTimeRuleColumns.Should().Equal("sprk_a");
        selected.Warnings.Should().ContainSingle();
    }

    /// <summary>
    /// #2181, must not fire: a filing column (a typed filing lookup or the regarding pair) stays One-time by its class, so a rule
    /// onto one is skipped and counted as before but never told to become Manual Refresh. Must fire alongside: the plain rule of
    /// the same profile is named.
    /// </summary>
    [Theory]
    [InlineData("sprk_workassignment", "sprk_regardingmatter")]
    // Mixed case only: a stored target is trimmed once at load (slice 4b); padding is covered by MalformedMappingTargetTests.
    [InlineData("sprk_workassignment", "SPRK_RegardingProject")]
    [InlineData("sprk_project", "sprk_regardingrecordid")]
    [InlineData("sprk_project", "sprk_regardingrecordtype@odata.bind")]
    [InlineData("sprk_event", "sprk_regardingservicerequest")]
    public void AOneTimeRuleOntoAFilingColumn_IsSkipped_ButNotNamedAsOneTime(string table, string column)
    {
        var filing = Rule(column, syncMode: SyncMode.OneTime);
        var plain = Rule("sprk_description", syncMode: SyncMode.OneTime);

        var selected = PushRuleSelection.Select([filing, plain], "sprk_matter", table, includeAssignedTo: false, (_, _) => false);

        PushRuleSelection.IsFilingColumn(table, column).Should().BeTrue();
        selected.Rules.Should().BeEmpty();
        selected.SkippedCount.Should().Be(2, "selection is unchanged: the filing rule is still skipped and counted");
        selected.OneTimeRuleColumns.Should().Equal("sprk_description");
        selected.Warnings.Should().ContainSingle().Which.Should().Contain("\"sprk_description\"");
    }

    /// <summary>#2181, must not fire: a Manual Refresh rule, and a rule with no target column, are not named as One-time.</summary>
    [Fact]
    public void AManualRefreshRule_AndARuleWithNoTarget_AreNotNamedAsOneTime()
    {
        var manual = Rule("sprk_a");
        var noTarget = new FieldMappingRuleEntity { Name = "r", SourceField = "s", TargetField = string.Empty, IsActive = true };
        var blankTarget = Rule("  ", syncMode: SyncMode.OneTime);

        var selected = PushRuleSelection.Select([manual, noTarget, blankTarget], "sprk_matter", Target, includeAssignedTo: false, AssignedTo);

        selected.Rules.Should().Equal(manual);
        selected.SkippedCount.Should().Be(2);
        selected.OneTimeRuleColumns.Should().BeEmpty();
        selected.Warnings.Should().BeEmpty();
    }

    [Fact]
    public void AnAssignedToRule_IsLeftOutOfAnOrdinaryPush_WhateverItsSyncMode()
    {
        var ordinary = Rule("sprk_a");
        var assigned = Rule("sprk_assignedattorney", syncMode: SyncMode.ManualRefresh);

        var selected = PushRuleSelection.Select([ordinary, assigned], "sprk_matter", Target, includeAssignedTo: false, AssignedTo);

        selected.Rules.Should().Equal(ordinary);
        selected.SkippedCount.Should().Be(1);
        selected.OneTimeRuleColumns.Should().BeEmpty();
        selected.Warnings.Should().BeEmpty();
    }

    /// <summary>#2181, must not fire: an Assigned-To rule at One-time is never named as One-time, with the opt-in or without it.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnAssignedToRuleAtOneTime_IsNeverNamedAsOneTime(bool includeAssignedTo)
    {
        var assigned = Rule("sprk_assignedattorney", syncMode: SyncMode.OneTime);

        var selected = PushRuleSelection.Select([assigned], "sprk_matter", Target, includeAssignedTo, AssignedTo);

        selected.OneTimeRuleColumns.Should().BeEmpty();
        selected.Warnings.Should().BeEmpty();
        selected.SkippedCount.Should().Be(includeAssignedTo ? 0 : 1, "the selection itself is unchanged");
    }

    [Fact]
    public void WhenAskedFor_TheAssignedToCopyRulesAreAddedToTheOrdinaryOnes_WhateverTheirSyncMode()
    {
        var ordinary = Rule("sprk_a");
        var assignedOneTime = Rule("sprk_assignedattorney", syncMode: SyncMode.OneTime);
        var assignedDefault = Rule("sprk_assignedparalegal", CreateTimeFieldMapping.MappingTypeDefault);

        var selected = PushRuleSelection.Select([ordinary, assignedOneTime, assignedDefault], "sprk_matter", Target, includeAssignedTo: true, AssignedTo);

        selected.Rules.Should().Equal(ordinary, assignedOneTime);
        selected.SkippedCount.Should().Be(1, "an Assigned-To rule that is not a Copy rule is still not applied");
    }

    [Fact]
    public void TheAssignedToClassIsTheRegistrys_AColumnOnAnotherTable_IsOrdinary()
    {
        var sameName = Rule("sprk_assignedattorney");

        var selected = PushRuleSelection.Select([sameName], "sprk_matter", "sprk_event", includeAssignedTo: false, AssignedTo);

        selected.Rules.Should().ContainSingle().Which.Should().BeSameAs(sameName, "the registry says the column is Assigned-To on the project only");
    }

    // ── the columns a push may write at all (shared by the apply loop's refusals and the preview) ──

    [Theory]
    [InlineData("sprk_signal", "sprk_name")]
    [InlineData("sprk_decisionrecord", "sprk_name")]
    public void AColumnOfAWriterOnlyTable_IsNotWritable(string table, string column)
        => FieldMappingEndpoints.PushMayWrite(table, column).Should().BeFalse();

    [Theory]
    [InlineData("sprk_document", "sprk_accesspermission")]
    [InlineData("sprk_project", "ownerid")]
    [InlineData("sprk_project", "sprk_createdbyperson")]
    public void AColumnSpaarkeSets_IsNotWritable(string table, string column)
        => FieldMappingEndpoints.PushMayWrite(table, column).Should().BeFalse();

    [Fact]
    public void AnOrdinaryColumn_IsWritable_AndNoTableTakesItsAccessPermissionFromAPush()
    {
        FieldMappingEndpoints.PushMayWrite("sprk_event", "sprk_clientreference").Should().BeTrue();
        // Task 022c (unified-access-control-r2, 2026-11-12): an access column is never a mapping target, a matter's included.
        FieldMappingEndpoints.PushMayWrite("sprk_matter", "sprk_accesspermission").Should().BeFalse(
            "the access columns change only through the access endpoints and the stamp / reconcile path");
    }

    // ───────────────────── the one classifier (task 040 fix round 1) ─────────────────────

    /// <summary>Every table of the registry, not only the three roots: an event, a to-do, an analysis.</summary>
    [Theory]
    [InlineData("sprk_matter", "sprk_assignedattorney1")]
    [InlineData("sprk_project", "sprk_assignedlawfirm1")]
    [InlineData("sprk_workassignment", "sprk_assignedto")]
    [InlineData("sprk_event", "sprk_assignedattorney1")]
    [InlineData("sprk_event", "sprk_assignedto2")]
    [InlineData("sprk_todo", "sprk_assignedto")]
    [InlineData("sprk_analysis", "sprk_assignedparalegal2")]
    [InlineData("SPRK_EVENT", " sprk_AssignedAttorney1 ")]
    [InlineData("sprk_event", "sprk_assignedattorney1@odata.bind")]
    public void TheClassifier_ReadsTheRegistryForAnyTable(string table, string column)
    {
        PushRuleSelection.AssignedToColumnsOf(Bound())(table, column).Should().BeTrue();
    }

    [Theory]
    [InlineData("sprk_event", "sprk_clientreference")]
    [InlineData("sprk_reportcard", "sprk_assignedattorney1")] // the registry lists no report card column
    [InlineData("sprk_invoice", "sprk_assignedattorney1")]    // the invoice's columns are named sprk_assignedto*
    [InlineData("sprk_invoice", "sprk_assignedtoattorney1")]  // task 032b-1: a display copy, not Assigned-To (U3 (c))
    [InlineData("sprk_invoice", "sprk_assignedto1")]          // task 032b-1: sprk_invoice has no registry entry
    public void TheClassifier_AnswersNo_ForAColumnTheRegistryDoesNotList(string table, string column)
    {
        PushRuleSelection.AssignedToColumnsOf(Bound())(table, column).Should().BeFalse();
    }

    [Fact]
    public void AnOperatorRegistry_IsTheAnswer_NotTheCanonicalSeed()
    {
        var registry = new AccessConferringRegistry();
        registry.Entities["sprk_event"] = [new AccessConferringColumn { Field = "sprk_custom", IdentityType = "Contact" }];

        var classify = PushRuleSelection.AssignedToColumnsOf(registry);

        classify("sprk_event", "sprk_custom").Should().BeTrue();
        classify("sprk_event", "sprk_assignedattorney1").Should().BeFalse("an operator registry replaces the seed cleanly");
    }

    [Fact]
    public void AnUnboundRegistry_ReadsAsTheCanonicalOne_NeverAsNone()
    {
        PushRuleSelection.AssignedToColumnsOf(new AccessConferringRegistry())("sprk_event", "sprk_assignedattorney1").Should().BeTrue();
        PushRuleSelection.AssignedToColumnsOf(null)("sprk_todo", "sprk_assignedto").Should().BeTrue();
    }

    [Fact]
    public void AnEntryWithAnUnknownIdentityType_StillCounts_SoAColumnIsNeverPlainDataByAccident()
    {
        var registry = new AccessConferringRegistry();
        registry.Entities["sprk_event"] = [new AccessConferringColumn { Field = "sprk_assignedx", IdentityType = "Team" }];

        PushRuleSelection.AssignedToColumnsOf(registry)("sprk_event", "sprk_assignedx").Should().BeTrue();
    }

    // ───────────── display copies (task 032b-1; U3 (c): the invoice copies confer nothing and are never re-pushed) ─────────────

    private const string Invoice = "sprk_invoice";

    /// <summary>
    /// Must-fire: a Copy rule onto an invoice display copy is not pushed — not at Manual Refresh in an ordinary push, not when
    /// the request asks for the Assigned-To rules — and it is counted with the skipped rules, so the preview says so.
    /// </summary>
    [Theory]
    [InlineData("sprk_assignedtoattorney1", false)]
    [InlineData("sprk_assignedtoattorney2", true)]
    [InlineData("sprk_assignedtoparalegal1", false)]
    [InlineData("SPRK_AssignedToParalegal2@odata.bind", true)]
    public void ADisplayCopyRule_IsNeverPushed_WhateverItsSyncMode_AndIsCounted(string column, bool includeAssignedTo)
    {
        var plain = Rule("sprk_description");
        var manualRefresh = Rule(column, syncMode: SyncMode.ManualRefresh);
        var oneTime = Rule(column, syncMode: SyncMode.OneTime);

        var selected = PushRuleSelection.Select(
            [plain, manualRefresh, oneTime], "sprk_matter", Invoice, includeAssignedTo, PushRuleSelection.AssignedToColumnsOf(Bound()));

        selected.Rules.Should().Equal([plain], "a display copy is written only by the create; a push never re-maps it");
        selected.SkippedCount.Should().Be(2);
        // #2181, must not fire: a display copy at One-time is never named as One-time.
        selected.OneTimeRuleColumns.Should().BeEmpty();
        selected.Warnings.Should().BeEmpty();
    }

    /// <summary>Must-not-fire: on the same invoice profile, a plain Manual Refresh column still pushes, with or without the opt-in.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void APlainColumnOfTheSameInvoiceProfile_StillPushes(bool includeAssignedTo)
    {
        var description = Rule("sprk_description");
        var priority = Rule("sprk_highpriority");

        var selected = PushRuleSelection.Select(
            [description, priority], "sprk_matter", Invoice, includeAssignedTo, PushRuleSelection.AssignedToColumnsOf(Bound()));

        selected.Rules.Should().Equal(description, priority);
        selected.SkippedCount.Should().Be(0);
    }

    /// <summary>The display-copy skip is the invoice's: the same column name on another table is decided by its own class.</summary>
    [Fact]
    public void TheSameColumnNameOnAnotherTable_IsNotADisplayCopy()
    {
        var sameName = Rule("sprk_assignedtoattorney1");

        var selected = PushRuleSelection.Select([sameName], "sprk_matter", "sprk_reportcard", includeAssignedTo: false, PushRuleSelection.AssignedToColumnsOf(Bound()));

        selected.Rules.Should().Equal(sameName);
    }

    /// <summary>
    /// DI-053 (#3326), must fire: a rule aimed at an invoice's firm hold, firm or billed total (columns only their typed writers
    /// write) is never selected — whatever its type, its sync mode and the opt-in — is counted with the skipped rules, and is named
    /// by its target column in a warning that carries no value. Must not fire: the plain column of the same profile is selected.
    /// </summary>
    [Theory]
    [InlineData("sprk_firmhold", false)]
    [InlineData("sprk_vendororg", true)]
    [InlineData(" SPRK_TotalAmount ", false)]
    public void ARuleOntoATypedWriterColumn_IsNeverSelected_AndIsNamedInAWarning(string column, bool includeAssignedTo)
    {
        var plain = Rule("sprk_description");
        var manualRefresh = Rule(column, syncMode: SyncMode.ManualRefresh);
        var asDefault = Rule(column, CreateTimeFieldMapping.MappingTypeDefault);

        var selected = PushRuleSelection.Select(
            [plain, manualRefresh, asDefault], "sprk_matter", Invoice, includeAssignedTo, PushRuleSelection.AssignedToColumnsOf(Bound()));

        selected.Rules.Should().Equal([plain], $"{column.Trim()} of an invoice is written only by its typed writers (must fire)");
        selected.SkippedCount.Should().Be(2);
        selected.Warnings.Should().HaveCount(2).And.OnlyContain(w =>
            w.Contains($"\"{column}\"", StringComparison.Ordinal) && w.Contains("managed by the server", StringComparison.Ordinal));
        selected.OneTimeRuleColumns.Should().BeEmpty();
    }

    /// <summary>#2181, must not fire: a typed-writer target at One-time keeps its own warning only, never the One-time one.</summary>
    [Fact]
    public void ATypedWriterTargetAtOneTime_KeepsItsOwnWarningOnly()
    {
        var oneTime = Rule("sprk_firmhold", syncMode: SyncMode.OneTime);

        var selected = PushRuleSelection.Select([oneTime], "sprk_matter", Invoice, includeAssignedTo: false, PushRuleSelection.AssignedToColumnsOf(Bound()));

        selected.Rules.Should().BeEmpty();
        selected.SkippedCount.Should().Be(1);
        selected.Warnings.Should().ContainSingle().Which.Should().Contain("managed by the server").And.NotContain("One-time");
        selected.OneTimeRuleColumns.Should().BeEmpty();
    }

    /// <summary>DI-053, must not fire: the same column name on a table where it is not a typed-writer column is selected.</summary>
    [Theory]
    [InlineData("sprk_matter", "sprk_totalamount")]
    [InlineData("sprk_billingevent", "sprk_vendororg")]
    public void TheSameColumnNameOnAnotherTable_IsNotATypedWriterColumn(string table, string column)
    {
        var sameName = Rule(column);

        var selected = PushRuleSelection.Select([sameName], "sprk_matter", table, includeAssignedTo: false, PushRuleSelection.AssignedToColumnsOf(Bound()));

        selected.Rules.Should().Equal(sameName);
        selected.Warnings.Should().BeEmpty();
        PushRuleSelection.TypedWriterTargetRefusal(table, column).Should().BeNull();
    }

    /// <summary>The registry as the BFF binds it: empty, then seeded by the defaults' post-configure.</summary>
    private static AccessConferringRegistry Bound()
    {
        var options = new MembershipOptions();
        new MembershipOptionsDefaults().PostConfigure(null, options);
        return options.AccessConferringRoles;
    }
}
