using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Spaarke.Dataverse.FieldMapping;
using Spaarke.Dataverse.Invariants;
using Sprk.Bff.Api.Tests.Domain.Dataverse.Invariants;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Dataverse.FieldMapping;

/// <summary>
/// data-onboarding task 015 slice 4d-4: the shared mapping member <see cref="FilingParentMapping.PlanFill"/> asked directly, on an event
/// filed under a matter. The Repair suites pin the same decisions end to end; here each rule kind, each reason and each input answers
/// on its own.
/// </summary>
public class FilingParentMappingTests
{
    private const int Copy = CreateTimeFieldMapping.MappingTypeCopy;
    private const int Default = CreateTimeFieldMapping.MappingTypeDefault;
    private const int Concat = CreateTimeFieldMapping.MappingTypeConcat;
    private const int Template = CreateTimeFieldMapping.MappingTypeTemplate;
    private const int Text = CreateTimeFieldMapping.FieldTypeText;
    private const int Lookup = CreateTimeFieldMapping.FieldTypeLookup;
    private const int Number = CreateTimeFieldMapping.FieldTypeNumber;

    private const string Event = "sprk_event";
    private static readonly Guid MatterId = Guid.Parse("0154d400-0000-4000-8000-000000000001");
    private static readonly Guid AreaId = Guid.Parse("0154d400-0000-4000-8000-000000000002");

    // ───────────────────────────── the rule kinds ─────────────────────────────

    [Fact]
    public void Copy_Default_Concat_AndTemplate_AreFilled_InOrdinalTargetOrder()
    {
        var result = Map(new Setup
        {
            Rules =
            [
                Rule("name", "z_copy"), Rule("", "y_default", Default, defaultValue: "set"),
                Rule("", "x_concat", Concat, expression: "{name} / {city}"), Rule("", "w_template", Template, expression: "At {city}"),
            ],
            Source = { ["name"] = "Alpha", ["city"] = "Oslo" },
            TargetColumns = Columns(TextColumn("z_copy"), TextColumn("y_default"), TextColumn("x_concat"), TextColumn("w_template")),
        });

        result.Fill.Should().Equal(new Dictionary<string, object>
        {
            ["w_template"] = "At Oslo",
            ["x_concat"] = "Alpha / Oslo",
            ["y_default"] = "set",
            ["z_copy"] = "Alpha",
        });
        result.Targets.Should().Equal(Filled("w_template"), Filled("x_concat"), Filled("y_default"), Filled("z_copy"));
        result.FaultedTargets.Should().BeEmpty();
    }

    [Fact]
    public void AnOptionCopiedIntoText_IsItsLabel()
    {
        var setup = new Setup { Rules = [Rule("stage", "a")], Source = { ["stage"] = new OptionSetValue(3) } };
        setup.Source.FormattedValues["stage"] = "Open";

        Map(setup).Fill.Should().Contain("a", "Open");
    }

    [Fact]
    public void ANumberForAMoneyColumn_IsAMoney_FromADefaultAndFromACopy()
    {
        var result = Map(new Setup
        {
            Rules = [Rule("", "a", Default, Number, defaultValue: "12.50"), Rule("fee", "b", Copy, Number)],
            Source = { ["fee"] = 7m },
            TargetColumns = Columns(
                Column("a", "Money") with { MinValue = 0, MaxValue = 100 }, Column("b", "Money") with { MinValue = 0, MaxValue = 100 }),
        });

        result.Fill["a"].Should().Be(new Money(12.50m));
        result.Fill["b"].Should().Be(new Money(7m));
    }

    [Fact]
    public void ALookup_IsCopied_ToATableItsColumnTakes_AndLeftOutOtherwise()
    {
        var setup = new Setup
        {
            Rules = [Rule("area", "a", Copy, Lookup), Rule("area", "b", Copy, Lookup)],
            Source = { ["area"] = new EntityReference("sprk_practicearea_ref", AreaId) },
            TargetColumns = Columns(
                Column("a", "Lookup") with { Targets = ["sprk_practicearea_ref"] }, Column("b", "Lookup") with { Targets = ["contact"] }),
        };

        var result = Map(setup);

        result.Fill["a"].Should().Be(new EntityReference("sprk_practicearea_ref", AreaId));
        result.Targets.Should().Equal(Filled("a"), LeftOut("b", FieldMappingReason.LookupTableNotAccepted));
    }

    // ───────────────────────────── the source's columns ─────────────────────────────

    [Fact]
    public void AFieldSecuredSourceColumn_IsCopied_AndNamedByRuleColumnAndTarget()
    {
        var rule = Rule("name", "a");
        var result = Map(new Setup
        {
            Rules = [rule, Rule("city", "b")],
            Source = { ["name"] = "Alpha", ["city"] = "Oslo" },
            SourceColumns = Columns(TextColumn("name") with { IsSecured = true }, TextColumn("city")),
        });

        result.Fill.Should().Contain("a", "Alpha");
        result.SecuredCopies.Should().ContainSingle().Which.Should().BeEquivalentTo(new SecuredSourceCopy(rule.Id, ["name"], "a"));
    }

    /// <summary>#4673: two rules on one column. Only the rule whose value the column holds is named, a secured one or not.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void OfTwoRulesOnOneColumn_OnlyTheOneWhoseValueIsHeldIsNamed(bool securedLast)
    {
        var secured = Rule("name", "a");
        secured.ExecutionOrder = securedLast ? 2 : 1;
        var open = Rule("city", " a ");
        open.ExecutionOrder = securedLast ? 1 : 2;

        var result = Map(new Setup
        {
            Rules = [secured, open],
            Source = { ["name"] = "Alpha", ["city"] = "Oslo" },
            SourceColumns = Columns(TextColumn("name") with { IsSecured = true }, TextColumn("city")),
        });

        result.Fill.Should().Contain("a", securedLast ? "Alpha" : "Oslo");
        result.SecuredCopies.Select(c => c.RuleId).Should().Equal(securedLast ? [secured.Id] : Array.Empty<Guid>());
    }

    [Fact]
    public void ASecuredColumnWhoseTargetIsNotFilled_IsNoCopy()
    {
        Map(new Setup
        {
            Rules = [Rule("name", "a")],
            Row = { ["a"] = "held" },
            Source = { ["name"] = "Alpha" },
            SourceColumns = Columns(TextColumn("name") with { IsSecured = true }),
        }).SecuredCopies.Should().BeEmpty();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AnAccessModelSourceColumn_IsNeverCopied_FieldSecuredOrNot(bool secured)
    {
        var setup = new Setup
        {
            Rules = [Rule("sprk_issecure", "a"), Rule("", "b", Template, expression: "{sprk_vendororg}")],
            Source = { ["sprk_issecure"] = "yes", ["sprk_vendororg"] = "Firm" },
            SourceColumns = Columns(
                TextColumn("sprk_issecure") with { IsSecured = secured }, TextColumn("sprk_vendororg") with { IsSecured = secured }),
        };

        var result = Map(setup);

        result.Fill.Should().BeEmpty();
        result.AccessModelColumns.Should().BeEquivalentTo("sprk_issecure", "sprk_vendororg");
        var plan = FilingParentMapping.PlanSource("sprk_matter", setup.Rules, setup.SourceColumns!);
        plan.Copyable.Should().BeEmpty();
        plan.AccessModelTargets.Should().Equal("a", "b");
    }

    [Fact]
    public void ASourceColumnWhoseSecurityIsNotStated_MapsNothing()
    {
        var result = Map(new Setup
        {
            Rules = [Rule("name", "a"), Rule("", "b", Default, defaultValue: "set")],
            Source = { ["name"] = "Alpha" },
            SourceColumns = Columns(TextColumn("name") with { IsSecured = null }),
        });

        result.Fill.Should().BeEmpty();
        result.Targets.Should().Equal(
            LeftOut("a", FieldMappingReason.SourceMetadataUnavailable), LeftOut("b", FieldMappingReason.SourceMetadataUnavailable));
    }

    public static TheoryData<MappingSourceCopyDecision, MappingSourceAccess, bool, string?> SourceAnswers() => new()
    {
        { MappingSourceCopyDecision.Allowed, MappingSourceAccess.NoColumn, false, null },
        { MappingSourceCopyDecision.Allowed, MappingSourceAccess.NotRestricted, false, null },
        { MappingSourceCopyDecision.Allowed, MappingSourceAccess.Restricted, true, null },
        { MappingSourceCopyDecision.Allowed, MappingSourceAccess.Unreadable, true, null },
        { MappingSourceCopyDecision.Allowed, MappingSourceAccess.Restricted, false, FieldMappingReason.SourceRestricted },
        { MappingSourceCopyDecision.Allowed, MappingSourceAccess.Unreadable, false, FieldMappingReason.SourceRestricted },
        { MappingSourceCopyDecision.Secure, MappingSourceAccess.NoColumn, true, FieldMappingReason.SourceSecure },
        { MappingSourceCopyDecision.Unknown("x"), MappingSourceAccess.NoColumn, true, FieldMappingReason.SourceSecure },
    };

    [Theory]
    [MemberData(nameof(SourceAnswers))]
    public void TheSourcesOwnAnswers_DecideWhetherAnythingIsMapped(
        MappingSourceCopyDecision decision, MappingSourceAccess access, bool rowIsRestricted, string? reason)
    {
        var result = Map(new Setup
        {
            Rules = [Rule("name", "a")],
            Source = { ["name"] = "Alpha" },
            CopyDecision = decision,
            SourceAccess = access,
            RowIsRestricted = rowIsRestricted,
        });

        result.Targets.Should().Equal(reason is null ? Filled("a") : LeftOut("a", reason));
        result.Fill.Should().HaveCount(reason is null ? 1 : 0);
    }

    // ───────────────────────────── the row's columns ─────────────────────────────

    [Fact]
    public void AValueTheRowHolds_IsNeverOverwritten()
    {
        var setup = new Setup { Rules = [Rule("name", "a")], Row = { ["a"] = "held" }, Source = { ["name"] = "Alpha" } };

        var result = Map(setup);

        result.Fill.Should().BeEmpty();
        result.Targets.Should().Equal(new MappedTargetOutcome("a", MappedTargetState.AlreadyPresent));
        setup.Row["a"].Should().Be("held");
    }

    [Fact]
    public void ABlankText_IsNoValue_InTheRowAndFromTheSource_AndTheRowIsNotChanged()
    {
        var setup = new Setup
        {
            Rules = [Rule("name", "a"), Rule("blank", "b"), Rule("absent", "c")],
            Row = { ["a"] = "  " },
            Source = { ["name"] = "Alpha", ["blank"] = "   " },
        };

        var result = Map(setup);

        result.Fill.Should().Equal(new Dictionary<string, object> { ["a"] = "Alpha" });
        result.Targets.Should().Equal(
            Filled("a"), LeftOut("b", FieldMappingReason.NoValue), LeftOut("c", FieldMappingReason.NoValue));
        setup.Row["a"].Should().Be("  ");
    }

    [Theory]
    [InlineData(MappedValueOperation.Create)]
    [InlineData(MappedValueOperation.Update)]
    public void AValueItsColumnCannotTake_IsLeftOut_WithItsReason(MappedValueOperation operation)
    {
        var result = Map(new Setup
        {
            Rules = [Rule("name", "a"), Rule("name", "b"), Rule("name", "c"), Rule("name", "d")],
            Source = { ["name"] = "Alpha" },
            TargetColumns = Columns(TextColumn("a") with { MaxLength = 3 }, Column("b", "Boolean"), TextColumn("c")),
            Operation = operation,
        });

        result.Fill.Should().Equal(new Dictionary<string, object> { ["c"] = "Alpha" });
        result.Targets.Should().Equal(
            LeftOut("a", FieldMappingReason.ValueTooLong), LeftOut("b", FieldMappingReason.ValueTypeMismatch), Filled("c"),
            LeftOut("d", FieldMappingReason.ColumnNotWritable));
    }

    [Theory]
    [InlineData(MappedValueOperation.Create, "createonly")]
    [InlineData(MappedValueOperation.Update, "updateonly")]
    public void AColumnIsFilled_OnlyWhereTheOperationMaySetIt_AndAnUnstatedFlagIsNot(MappedValueOperation operation, string filled)
    {
        var result = Map(new Setup
        {
            Rules = [Rule("name", "createonly"), Rule("name", "unstated"), Rule("name", "updateonly")],
            Source = { ["name"] = "Alpha" },
            TargetColumns = Columns(
                TextColumn("createonly") with { IsValidForUpdate = false }, TextColumn("updateonly") with { IsValidForCreate = false },
                TextColumn("unstated") with { IsValidForUpdate = null, IsValidForCreate = null }),
            Operation = operation,
        });

        result.Fill.Keys.Should().Equal(filled);
        result.Targets.Where(t => t.State == MappedTargetState.LeftOut).Should().HaveCount(2)
            .And.OnlyContain(t => t.Reason == FieldMappingReason.ColumnNotWritable);
    }

    // ───────────────────────────── what is never filled ─────────────────────────────

    [Theory]
    [InlineData("sprk_containerid", FieldMappingReason.ValueConfersAccess)]
    [InlineData("sprk_regardingrecordid", FieldMappingReason.ValueWouldRefilePair)]
    [InlineData("sprk_eventnumber", FieldMappingReason.NoValue)]
    [InlineData("sprk_source", FieldMappingReason.NoValue)]
    [InlineData("sprk_searchindexname", FieldMappingReason.NoValue)]
    [InlineData("ownerid", "sdap.access.owner_server_only")]
    public void AFloorColumn_IsNotFilled_ThoughTheCallerNamesNone(string column, string reason)
    {
        var result = Map(new Setup
        {
            Rules = [Rule("name", column), Rule("name", "a")],
            Source = { ["name"] = "Alpha" },
            TargetColumns = Columns(TextColumn(column), TextColumn("a")),
        });

        result.Fill.Keys.Should().Equal("a");
        result.Targets.Should().Contain(LeftOut(column, reason));
    }

    [Fact]
    public void TheCallersNeverFillColumns_AreLeftOut_WithTheCallersReason_AndPresentOnesSaySo()
    {
        var result = Map(new Setup
        {
            Rules = [Rule("name", "a"), Rule("name", "b")],
            Row = { ["b"] = "held" },
            Source = { ["name"] = "Alpha" },
            AlsoNeverFill = new() { ["A"] = "caller.reason", ["b"] = "caller.reason" },
        });

        result.Fill.Should().BeEmpty();
        result.Targets.Should().Equal(LeftOut("a", "caller.reason"), new MappedTargetOutcome("b", MappedTargetState.AlreadyPresent));
    }

    [Fact]
    public void ACallersRefusedColumn_IsLeftOutWithItsCode_EvenWhereTheRowHoldsAValue()
    {
        Map(new Setup
        {
            Rules = [Rule("name", "a")],
            Row = { ["a"] = "held" },
            Source = { ["name"] = "Alpha" },
            AlsoRefused = new() { ["a"] = "caller.code" },
        }).Targets.Should().Equal(LeftOut("a", "caller.code"));
    }

    [Theory]
    [InlineData("sprk_regardingproject", "sprk_project", false)] // a filing lookup, and a stamp column
    [InlineData("a", "sprk_matter", false)]                      // any other lookup to an ownership parent
    [InlineData("a", "sprk_practicearea_ref", true)]             // the caller says the column files the row
    public void AValueThatWouldFileTheRow_IsLeftOut(string column, string table, bool callerSaysFiling)
    {
        Map(new Setup
        {
            Rules = [Rule("link", column, Copy, Lookup)],
            Source = { ["link"] = new EntityReference(table, AreaId) },
            TargetColumns = Columns(Column(column, "Lookup") with { Targets = [table] }),
            AlsoFilingColumns = callerSaysFiling ? [column] : [],
        }).Targets.Should().Equal(LeftOut(column, FieldMappingReason.ValueWouldRefile));
    }

    // ───────────────────────────── email documents ─────────────────────────────

    [Theory]
    [InlineData(false, false, true)]
    [InlineData(true, false, false)]  // the caller says so
    [InlineData(false, true, false)]  // the row says so, whatever the caller says
    public void AnEmailDocumentsRecordLink_IsNotFilled(bool callerSays, bool rowSays, bool filled)
    {
        const string link = "sprk_relatedcontact";
        DocumentLinkFields.LogicalNames.Should().Contain(link, "premise");
        var setup = new Setup
        {
            Table = "sprk_document",
            Rules = [Rule("person", link, Copy, Lookup), Rule("name", "a")],
            Source = { ["person"] = new EntityReference("contact", AreaId), ["name"] = "Alpha" },
            TargetColumns = Columns(Column(link, "Lookup") with { Targets = ["contact"] }, TextColumn("a")),
            IsEmailDocument = callerSays,
        };
        if (rowSays)
            setup.Row["sprk_isemailarchive"] = true;

        Map(setup).Targets.Should().Equal(
            Filled("a"), filled ? Filled(link) : LeftOut(link, FieldMappingReason.ValueEmailDocumentLink));
    }

    // ───────────────────────────── faults ─────────────────────────────

    [Fact]
    public void ARuleThatFaults_IsNamed_AndTheOthersAreStillFilled()
    {
        var warnings = new List<string>();
        var result = Map(new Setup
        {
            Rules = [Rule("bad", "a"), Rule("name", "b")],
            Source = { ["bad"] = new Unprintable(), ["name"] = "Alpha" },
        }, warnings);

        result.FaultedTargets.Should().BeEquivalentTo("a");
        result.Targets.Should().Equal(LeftOut("a", FieldMappingReason.NoValue), Filled("b"));
        warnings.Should().ContainSingle().Which.Should().Contain("failed and was skipped");
    }

    [Fact]
    public void ApplyFillOnly_NamesAFaultedTarget_OnlyWhenAsked()
    {
        var source = new Entity("sprk_matter") { ["bad"] = new Unprintable() };
        var faulted = new HashSet<string>();
        List<string> asked = [], notAsked = [];

        CreateTimeFieldMapping.ApplyFillOnly([Rule("bad", " a ")], new Entity(Event), source, new HashSet<string>(), asked,
            NullLogger.Instance, faultedColumns: faulted);
        CreateTimeFieldMapping.ApplyFillOnly([Rule("bad", " a ")], new Entity(Event), source, new HashSet<string>(), notAsked,
            NullLogger.Instance);

        faulted.Should().Equal("a");
        asked.Should().Equal(notAsked);
    }

    // ───────────────────────────── helpers ─────────────────────────────

    private sealed class Unprintable
    {
        public override string ToString() => throw new InvalidOperationException("simulated value that cannot be read");
    }

    // ───────────────────────────── names in another form ─────────────────────────────

    [Fact]
    public void ATargetInAnotherCase_IsTheRowsOwnColumn_AndItsValueIsKept()
    {
        var setup = new Setup { Rules = [Rule(" NAME ", " Held ")], Source = { ["name"] = "Alpha" } };
        setup.Row["held"] = "kept";

        var result = Map(setup);

        result.Fill.Should().BeEmpty();
        result.Targets.Should().Equal(new MappedTargetOutcome("held", MappedTargetState.AlreadyPresent));
    }

    [Theory]
    [InlineData("sprk_event")]
    [InlineData(" SPRK_Event ")]
    public void ATableInAnotherForm_HasTheSameFloor(string table)
    {
        var result = Map(new Setup
        {
            Table = table,
            Rules = [Rule("name", RecordColumnSets.EventSourceColumn)],
            Source = { ["name"] = "Alpha" },
        });

        result.Fill.Should().BeEmpty();
        result.Targets.Should().Equal(LeftOut(RecordColumnSets.EventSourceColumn, FieldMappingReason.NoValue));
    }

    /// <summary>spaarke-ip-module-r1 (owner 2026-12-25): the column is not planned and need not be described; from a family it is as before.</summary>
    [Fact]
    public void AColumnNeverCopiedFromARight_IsNotPlanned_AndItsRuleIsNotApplied()
    {
        var mixed = Rule("sprk_issecure", "sprk_flag");
        var plain = Rule("name", "held");
        var columns = Columns([TextColumn("name"), TextColumn("sprk_issecure") with { IsSecured = null }]);

        var right = FilingParentMapping.PlanSource("sprk_ipright", [mixed, plain], columns);
        right.Copyable.Should().Equal("name");
        right.AppliedRules.Should().Equal(plain);
        right.AccessModelColumns.Should().Equal("sprk_issecure");
        right.AccessModelTargets.Should().Equal("sprk_flag");

        var family = FilingParentMapping.PlanSource("sprk_ipfamily", [mixed, plain], columns);
        (family.Copyable, family.UnknownColumn).Should().Be((null, "sprk_issecure"));
        family.AppliedRules.Should().Equal(mixed, plain);
    }

    private sealed class Setup
    {
        public string Table { get; init; } = Event;
        public Entity Row { get; } = new(Event, Guid.Parse("0154d400-0000-4000-8000-000000000009"));
        public string SourceTable { get; init; } = "sprk_matter";
        public Entity Source { get; } = new("sprk_matter", MatterId);
        public List<FieldMappingRuleEntity> Rules { get; init; } = [];
        public Dictionary<string, ColumnMetadata>? SourceColumns { get; init; }
        public Dictionary<string, ColumnMetadata>? TargetColumns { get; init; }
        public MappedValueOperation Operation { get; init; } = MappedValueOperation.Update;
        public Dictionary<string, string> AlsoNeverFill { get; init; } = [];
        public bool NamesTheConferringColumns { get; init; } = true;
        public ConferringColumns Conferring { get; init; } = ConferringColumns.Added;
        public Dictionary<string, string> AlsoRefused { get; init; } = [];
        public HashSet<string> AlsoFilingColumns { get; init; } = [];
        public bool IsEmailDocument { get; init; }
        public MappingSourceCopyDecision CopyDecision { get; init; } = MappingSourceCopyDecision.Allowed;
        public MappingSourceAccess SourceAccess { get; init; } = MappingSourceAccess.NotRestricted;
        public bool RowIsRestricted { get; init; }
    }

    private static FilingParentMappingResult Map(Setup setup, List<string>? warnings = null) => FilingParentMapping.PlanFill(
        new FilingParentMappingInput
        {
            Table = setup.Table,
            Row = setup.Row,
            SourceTable = setup.SourceTable,
            Source = setup.Source,
            Rules = setup.Rules,
            SourceColumns = setup.SourceColumns ?? Columns([.. setup.Source.Attributes.Keys.Select(TextColumn)]),
            TargetColumns = setup.TargetColumns ?? Columns([.. setup.Rules.Select(r => TextColumn(r.TargetField)).DistinctBy(c => c.LogicalName)]),
            Operation = setup.Operation,
            AlsoNeverFill = setup.NamesTheConferringColumns ? WithTheConferringColumns(setup) : setup.AlsoNeverFill,
            Conferring = setup.Conferring,
            AlsoRefused = setup.AlsoRefused,
            AlsoFilingColumns = setup.AlsoFilingColumns,
            IsEmailDocument = setup.IsEmailDocument,
            CopyDecision = setup.CopyDecision,
            SourceAccess = setup.SourceAccess,
            RowIsRestricted = setup.RowIsRestricted,
        },
        warnings ?? [], NullLogger.Instance);

    private static Dictionary<string, string> WithTheConferringColumns(Setup setup)
    {
        var never = new Dictionary<string, string>(setup.AlsoNeverFill, StringComparer.OrdinalIgnoreCase);
        foreach (var column in ConferringColumnsOf(setup.Table.Trim()))
            never.TryAdd(column, "caller.gives_access");
        return never;
    }

    private static string[] ConferringColumnsOf(string table) =>
        RecordColumnSets.AccessConferringColumns.TryGetValue(table, out var columns) ? [.. columns.Select(c => c.Column)] : [];

    // ───────────────────────────── the columns that give access ─────────────────────────────

    public static TheoryData<string> TablesOfTheConferringList() => new(RecordColumnSets.AccessConferringColumns.Keys);

    /// <summary>uac-r2 condition 4.4: a caller that says it added the columns that give access has added every one of the canonical
    /// list, or nothing is mapped.</summary>
    [Theory]
    [MemberData(nameof(TablesOfTheConferringList))]
    public void StatedToBeAdded_EveryColumnThatGivesAccessIsNamed_OrNothingRuns(string table)
    {
        foreach (var missing in ConferringColumnsOf(table))
        {
            foreach (var operation in Enum.GetValues<MappedValueOperation>())
            {
                var warnings = new List<string>();
                var map = () => Map(new Setup
                {
                    Table = table,
                    Rules = [Rule("bad", "sprk_b")],
                    Source = { ["bad"] = new Unprintable() },
                    Operation = operation,
                    NamesTheConferringColumns = false,
                    AlsoNeverFill = ConferringColumnsOf(table).Where(c => c != missing).ToDictionary(c => c, _ => "caller.gives_access"),
                }, warnings);

                map.Should().Throw<InvalidOperationException>().Which.Message.Should()
                    .Contain($"The columns of a {table} ").And.Contain($"do not name {missing}, which", "only the missing one is named");
                warnings.Should().BeEmpty("it stops before a rule runs");
            }
        }
    }

    [Theory]
    [InlineData("sprk_event")]
    [InlineData(" SPRK_Event ")]
    public void TheColumnsThatGiveAccess_AreComparedInAnyCase_ForATableInAnyForm(string table)
    {
        Setup With(IEnumerable<string> named) => new()
        {
            Table = table,
            Rules = [Rule("name", "a")],
            Source = { ["name"] = "Alpha" },
            NamesTheConferringColumns = false,
            AlsoNeverFill = named.ToDictionary(c => c.ToUpperInvariant(), _ => "caller.gives_access", StringComparer.Ordinal),
        };

        Map(With(ConferringColumnsOf(Event))).Fill.Keys.Should().Equal("a");
        FluentActions.Invoking(() => Map(With(ConferringColumnsOf(Event).Skip(1)))).Should().Throw<InvalidOperationException>()
            .WithMessage($"*{Event}*{ConferringColumnsOf(Event)[0]}*");
    }

    [Theory]
    [InlineData("sprk_document")]
    [InlineData("sprk_communication")]
    [InlineData("sprk_invoice")]
    [InlineData("contact")]
    public void ATableWithoutAnEntry_HasNoColumnToName(string table)
    {
        RecordColumnSets.AccessConferringColumns.Should().NotContainKey(table, "premise");
        FluentActions.Invoking(() => Map(new Setup { Table = table, Rules = [Rule("sprk_a", "sprk_b")] })).Should().NotThrow();
    }

    /// <summary>uac-r2 condition 4.5: with the proof, only a column that was read and is empty may be missing.</summary>
    [Fact]
    public void WithTheProof_OnlyAColumnItAllowsMayBeMissing()
    {
        const string held = "sprk_assignedattorney2", unread = "sprk_assignedlawfirm1";
        var proof = SameBatchRefill.Of(
            FieldMappingFixture.OfThisBatch(FieldMappingFixture.StoredUnderTheMatter(
                Event, [], [(held, new EntityReference("contact", AreaId))], unread: [unread])),
            new FieldMappingFixture().Context with { BatchReleased = false }, ReferenceSnapshot.Empty)!;
        FilingParentMappingResult With(params string[] named) => Map(new Setup
        {
            Rules = [Rule("name", "a")],
            Source = { ["name"] = "Alpha" },
            Conferring = ConferringColumns.AddedUnlessRefilled(proof),
            NamesTheConferringColumns = false,
            AlsoNeverFill = named.ToDictionary(c => c, _ => "caller.gives_access"),
        });

        With(held, unread).Fill.Keys.Should().Equal("a");
        FluentActions.Invoking(() => With(held)).Should().Throw<InvalidOperationException>().WithMessage($"*do not name {unread}, which*");
        FluentActions.Invoking(() => With(unread)).Should().Throw<InvalidOperationException>().WithMessage($"*do not name {held}, which*");
    }

    /// <summary>uac-r2 rulings 0a.2 and 0c: the member runs without the access-conferring columns for an event, a communication and a
    /// document only, and there on a create, or on an update with the proof that this batch created the row and is not released.</summary>
    [Theory]
    [InlineData("sprk_event", true)]
    [InlineData("sprk_communication", true)]
    [InlineData("sprk_document", true)]
    [InlineData(" SPRK_Event ", true)]
    [InlineData("sprk_matter", false)]
    [InlineData("sprk_project", false)]
    [InlineData("sprk_workassignment", false)]
    [InlineData("sprk_todo", false)]
    [InlineData("contact", false)]
    public void WithoutTheConferringColumns_ItRunsOnlyWhereTheyGiveNobodyAccess(string table, bool runs)
    {
        Action With(ConferringColumns stated, MappedValueOperation operation) =>
            () => Map(new Setup { Table = table, Rules = [Rule("sprk_a", "sprk_b")], Conferring = stated, Operation = operation });
        void Runs(Action map, bool expected)
        {
            if (expected)
                map.Should().NotThrow();
            else
                map.Should().Throw<InvalidOperationException>();
        }

        var refill = ConferringColumns.AddedUnlessRefilled(Refill());
        Runs(With(ConferringColumns.NoneOnCreate, MappedValueOperation.Create), runs);
        Runs(With(ConferringColumns.NoneOnCreate, MappedValueOperation.Update), false);
        Runs(With(refill, MappedValueOperation.Update), runs);
        Runs(With(refill, MappedValueOperation.Create), false);
        Runs(With(ConferringColumns.Added, MappedValueOperation.Create), true);
        Runs(With(ConferringColumns.Added, MappedValueOperation.Update), true);
        FluentActions.Invoking(() => ConferringColumns.AddedUnlessRefilled(null!)).Should().Throw<ArgumentNullException>();
    }

    private static SameBatchRefill Refill() => SameBatchRefill.Of(
        FieldMappingFixture.OfThisBatch(FieldMappingFixture.StoredUnderTheMatter(Event, [])),
        new FieldMappingFixture().Context with { BatchReleased = false }, ReferenceSnapshot.Empty)!;

    private static MappedTargetOutcome Filled(string column) => new(column, MappedTargetState.Filled);

    private static MappedTargetOutcome LeftOut(string column, string reason) => new(column, MappedTargetState.LeftOut, reason);

    private static ColumnMetadata Column(string name, string type) =>
        new(name, type, IsValidForUpdate: true, IsSecured: false, MaxLength: null, IsValidForCreate: true);

    private static ColumnMetadata TextColumn(string name) => Column(name, "String");

    private static Dictionary<string, ColumnMetadata> Columns(params ColumnMetadata[] columns) =>
        columns.ToDictionary(c => c.LogicalName, StringComparer.OrdinalIgnoreCase);

    private static FieldMappingRuleEntity Rule(
        string source, string target, int type = Copy, int targetType = Text, string? defaultValue = null, string? expression = null) => new()
        {
            Id = Guid.NewGuid(),
            Name = target,
            SourceField = source,
            TargetField = target,
            TargetFieldType = targetType,
            MappingType = type,
            DefaultValue = defaultValue,
            Expression = expression,
            IsActive = true,
        };
}
