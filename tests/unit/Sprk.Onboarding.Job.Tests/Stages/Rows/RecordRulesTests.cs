using System.Collections.Frozen;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Spaarke.Dataverse.FieldMapping;
using Spaarke.Dataverse.Invariants;
using Sprk.Onboarding.Job.Registry;
using Sprk.Onboarding.Job.Stages.Rows;
using Sprk.Onboarding.Job.Stages.Rows.Facts;
using Sprk.Onboarding.Job.Stages.Validate;
using Sprk.Onboarding.Job.Stages.Validate.Checks;
using Sprk.Onboarding.Job.Tests.Stages.Validate;
using Xunit;

namespace Sprk.Onboarding.Job.Tests.Stages.Rows;

/// <summary>
/// What the validation takes for granted of the registered record rules (<see cref="RecordInvariants.Entries"/>). A rule that is added or moved
/// fails here until somebody has said what it means for a row whose parent has no record yet. All data is synthetic.
/// </summary>
public class RecordRulesTests
{
    private const string Contact = "contact";
    private const string Matter = "sprk_matter";
    private const string Project = "sprk_project";
    private const string Event = "sprk_event";
    private const string Message = "sprk_communication";
    private const string Document = "sprk_document";

    private static readonly Guid MatterId = Guid.Parse("03400000-0000-4000-8000-000000000101");
    private static readonly Guid OtherId = Guid.Parse("03400000-0000-4000-8000-000000000102");
    private static readonly Guid MatterType = Guid.Parse("03400000-0000-4000-8000-000000000103");
    private static readonly Guid Team = Guid.Parse("03400000-0000-4000-8000-000000000104");
    private static readonly Guid OtherTeam = Guid.Parse("03400000-0000-4000-8000-000000000105");
    private static readonly Guid Me = Guid.Parse("03400000-0000-4000-8000-000000000106");

    private static readonly InvariantPrincipal Validation = new InvariantPrincipal.SystemPrincipal("OnboardingValidation");
    private static readonly InvariantPrincipal Load = new InvariantPrincipal.Migration("migration", OtherId, OtherId, null);

    /// <summary>The tables whose rows may stand under a row that is loaded before them.</summary>
    public static readonly string[] Filed = [Document, Event, Message];

    /// <summary>What Dataverse says in a test: everything is ordinary unless the test says otherwise.</summary>
    private sealed record Facts
    {
        public Func<OwnerQuestion, OwnerAnswer>? Answer { get; init; }

        public InheritedPermission? Level { get; init; }

        public MappingPlan Plan { get; init; } = MappingPlan.NoProfile;

        public MappingParent? Parent { get; init; }

        public IReferenceFactLoader[] Loaders() =>
        [
            new Fixed<OwnerQuestion, OwnerAnswer>(OwnerAnswer.Fact, Answer ?? (question => OwnerAnswer.Owned(Team, question.Parents.Select(parent => (parent.Table, parent.Id))))),
            new Fixed<Guid, OwnerTeamScope>(OwnerScopeCheck.TeamScope, team => team == Team ? OwnerTeamScope.InScope : OwnerTeamScope.OutOfScope),
            new Fixed<InheritedPermissionKey, InheritedPermission>(InheritedPermission.Fact,
                _ => Level ?? InheritedPermission.FromTops([AccessPermissionLevels.Standard]) with { RowVersion = "1" }),
            new Fixed<Guid, string>(RegardingRecordUrlCheck.RecordTypeTable, _ => Matter),
            new Fixed<MappingPlanKey, MappingPlan>(MappingPlan.Fact, _ => Plan),
            new Fixed<MappingParentKey, MappingParent>(MappingParent.Fact, _ => Parent ?? MappingParent.Undetermined),
            new NoneTaken(),
        ];
    }

    private sealed class Fixed<TKey, TValue>(ReferenceFactKind<TKey, TValue> kind, Func<TKey, TValue> answer) : ReferenceFactLoader<TKey, TValue>
        where TKey : notnull
    {
        public override ReferenceFactKind<TKey, TValue> Kind => kind;

        protected override Task<IReadOnlyDictionary<TKey, TValue>> LoadAsync(IReadOnlyCollection<TKey> keys, InvariantWriteContext context, CancellationToken ct) =>
            Task.FromResult<IReadOnlyDictionary<TKey, TValue>>(keys.ToDictionary(key => key, answer, kind.KeyComparer));
    }

    private sealed class NoneTaken : ReferenceFactLoader<RecordNumberKey, RecordNumberHolders>
    {
        public override ReferenceFactKind<RecordNumberKey, RecordNumberHolders> Kind => RecordNumberCheck.RecordNumberTaken;

        protected override Task<IReadOnlyDictionary<RecordNumberKey, RecordNumberHolders>> LoadAsync(
            IReadOnlyCollection<RecordNumberKey> keys, InvariantWriteContext context, CancellationToken ct) =>
            Task.FromResult<IReadOnlyDictionary<RecordNumberKey, RecordNumberHolders>>(new Dictionary<RecordNumberKey, RecordNumberHolders>());
    }

    /// <summary>One row that a rule refuses, the rule's code, and what Dataverse says.</summary>
    private sealed record Breach(string Code, InvariantRow Row, Facts? Facts = null);

    private static InvariantWriteContext Context(InvariantPrincipal principal) => new(principal, "sample") { LoadingIdentityId = Me };

    private static string MatterLookup(string table) => table == Document ? "sprk_matter" : "sprk_regardingmatter";

    /// <summary>A new row that every rule accepts; a filed one stands under a matter. A null value takes a column out.</summary>
    private static InvariantRow New(string table, params (string Column, object? Value)[] columns)
    {
        var row = new Entity(table);
        if (Filed.Contains(table))
        {
            row[MatterLookup(table)] = new EntityReference(Matter, MatterId);
        }

        if (KeyColumn.NumberOf(table) is { } number)
        {
            row[number.Column] = "L-1";
        }

        foreach (var (column, value) in columns)
        {
            row[column] = value;
        }

        foreach (var column in row.Attributes.Where(column => column.Value is null).Select(column => column.Key).ToList())
        {
            row.Attributes.Remove(column);
        }

        var supplied = row.Attributes.Keys.ToFrozenSet(StringComparer.OrdinalIgnoreCase);
        if (!row.Contains("ownerid"))
        {
            row["ownerid"] = new EntityReference("team", Team);
        }

        return new InvariantRow(row, InvariantOperation.Create) { SuppliedColumns = supplied, MappedCreatorId = OtherId };
    }

    /// <summary>A row that a load wrote and that is written again, with <paramref name="stored"/> in place of what the load left.</summary>
    private static InvariantRow Again(string table, (string Column, object? Value)[] payload, params (string Column, object? Value)[] stored)
    {
        var held = New(table).Row;
        held.Id = OtherId;
        held.RowVersion = "1";
        held["modifiedby"] = new EntityReference("systemuser", Me);
        foreach (var (column, value) in stored)
        {
            held[column] = value;
        }

        var row = new Entity(table);
        foreach (var (column, value) in payload)
        {
            row[column] = value;
        }

        return new InvariantRow(row, InvariantOperation.Update(held)) { MappedCreatorId = OtherId };
    }

    private static EntityReference TypeOfMatters() => new(RuleWorld.RecordTypes, MatterType);

    private static Breach BreachOf(string table, int order) => order switch
    {
        EmailDocumentLinkCheck.Order => new(EmailDocumentLinkCheck.NoCommunicationCode, New(table, ("sprk_emailsubject", "x"))),
        ServerOwnedColumnsCheck.Order => new(ServerOwnedColumnRule.BlockedColumnCode, New(table, ("modifiedon", "x"))),
        ParentByIdCheck.Order => new(ParentByIdCheck.NotByIdCode, New(table, (OwnershipLookups.ByTable[table][0].Column,
            new EntityReference(OwnershipLookups.ByTable[table][0].Target, "sprk_sourceid", "1")))),
        UnchangedSinceLoadCheck.Order => new(UnchangedSinceLoadCheck.ChangedCode, Again(table, [("sprk_name", "x")], ("modifiedby", new EntityReference("systemuser", OtherId)))),
        FilingNotMovedCheck.Order when table == Contact => new(FilingNotMovedCheck.ReparentCode,
            Again(table, [("sprk_invoice", new EntityReference("sprk_invoice", OtherId))], ("sprk_invoice", new EntityReference("sprk_invoice", MatterId)))),
        FilingNotMovedCheck.Order => new(FilingNotMovedCheck.ReparentCode, Again(table, [(MatterLookup(table), new EntityReference(Matter, OtherId))])),
        AccessColumnsCheck.Order => table switch
        {
            Matter or Project => new(AppOnlyColumnRule.Codes.SecureRoot, New(table, ("sprk_issecure", true))),
            Document => new(AppOnlyColumnRule.Codes.DocumentLink, New(table, ("sprk_relatedcommunication", new EntityReference(Message, OtherId)))),
            _ => new(AppOnlyColumnRule.Codes.Creator, New(table, ("sprk_createdbycontact", new EntityReference(Contact, OtherId)))),
        },
        ColumnSupplyCheck.Order => new(ColumnSupplyCheck.NotFromSourceCode, New(table, (RecordColumnSupply.ContainerColumn, "x"))),
        SearchIndexColumnsCheck.Order => new(SearchIndexColumnsCheck.ServerOnlyCode, New(table, (RecordColumnSets.SearchIndexLegacyTextColumn, "x"))),
        RecordNumberCheck.Order => new(RecordNumberCheck.NumberRequiredCode, New(table, (KeyColumn.NumberOf(table)!.Column, null))),
        TypeOnlyRegardingPairCheck.Order => new(TypeOnlyRegardingPairCheck.TypeOnlyPairCode, New(table, (RecordColumnSets.RegardingPairTypeColumn, TypeOfMatters()))),
        RegardingRecordUrlCheck.Order => new(RegardingRecordUrlCheck.RecordUrlMismatchCode, New(table, (RecordColumnSets.RegardingRecordUrlColumn, "x"))),
        CoreAncestorStampCheck.Order => new(CoreAncestorStampCheck.StampMismatchCode,
            New(table, (RecordColumnSets.RegardingPairTypeColumn, TypeOfMatters()), (RecordColumnSets.RegardingPairIdColumn, OtherId.ToString("D")))),
        PrivateMessageNeverFiledCheck.Order => new(PrivateContextReference.NotFileableCode, New(table, (PrivateContextReference.Matter, new EntityReference(Matter, OtherId)))),
        SecureSinglePathCheck.Order => new(SecureSinglePathCheck.SecureCode, New(table),
            new Facts { Answer = question => OwnerAnswer.Secure(question.Parents.Select(parent => (parent.Table, parent.Id))) }),
        ProjectPairCheck.Order => new(ProjectPairCheck.RefileCode,
            New(table, (RecordColumnSets.RegardingPairTypeColumn, TypeOfMatters()), (RecordColumnSets.RegardingPairIdColumn, OtherId.ToString("D")))),
        InheritedAccessPermissionCheck.Order => new(InheritedAccessPermissionCheck.UndecidedCode, New(table), new Facts { Level = InheritedPermission.Undetermined }),
        OwnerCheck.Order => new(OwnerCheck.MismatchCode, New(table, ("ownerid", new EntityReference("team", OtherTeam)))),
        OwnerScopeCheck.Order => new(OwnerScopeCheck.OutOfScopeCode, New(table, ("ownerid", new EntityReference("team", OtherTeam))),
            new Facts { Answer = question => OwnerAnswer.Owned(OtherTeam, question.Parents.Select(parent => (parent.Table, parent.Id))) }),
        FieldMappingFromFilingParentCheck.Order => new(FieldMappingFromFilingParentCheck.UndecidedCode, New(table), new Facts { Plan = MappingPlan.Undetermined }),
        _ => throw new NotSupportedException($"No row is planted for the rule {order} of {table}."),
    };

    private static IEnumerable<InvariantEntry> EntriesOf(string table) => RecordInvariants.Entries.Where(entry => entry.TableLogicalName == table);

    private static async Task<InvariantRowDecision> DecideAsync(
        InvariantRow row, InvariantPrincipal principal, IEnumerable<InvariantEntry> entries, IEnumerable<IReferenceFactLoader> loaders) =>
        (await new RecordInvariantRegistry(entries, loaders).EvaluateAsync(row.Row.LogicalName, [row], Context(principal))).Single();

    /// <summary>Every check that is registered, by table and order.</summary>
    public static TheoryData<string, int> Checks()
    {
        var data = new TheoryData<string, int>();
        foreach (var entry in RecordInvariants.Entries.Where(entry => entry.Invariant is IRowCheck))
        {
            data.Add(entry.TableLogicalName, entry.Order);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Checks))]
    public async Task EveryRule_RefusesItsPlantedRow_UnderTheValidationAsUnderTheLoad(string table, int order)
    {
        var breach = BreachOf(table, order);
        var loaders = (breach.Facts ?? new Facts()).Loaders();

        // The rule by itself with the derivations before it, so that no earlier rule hides it; and then all of them.
        var alone = EntriesOf(table).Where(entry => entry.Order == order || (entry.Invariant is IRowDerivation && entry.Order < order)).ToList();
        foreach (var principal in new[] { Validation, Load })
        {
            (await DecideAsync(breach.Row, principal, alone, loaders)).Code.Should().Be(breach.Code);
        }

        var (validation, load) = (await DecideAsync(breach.Row, Validation, RecordInvariants.Entries, loaders),
            await DecideAsync(breach.Row, Load, RecordInvariants.Entries, loaders));
        (validation.IsAccepted, validation.Code, validation.Column).Should().Be((false, load.Code, load.Column));
    }

    [Theory]
    [InlineData(Contact)]
    [InlineData(Matter)]
    [InlineData(Project)]
    [InlineData(Event)]
    [InlineData(Message)]
    [InlineData(Document)]
    public async Task ACleanRow_IsAccepted_UnderTheValidationAsUnderTheLoad(string table)
    {
        foreach (var principal in new[] { Validation, Load })
        {
            var decision = await DecideAsync(New(table), principal, RecordInvariants.Entries, new Facts().Loaders());

            decision.IsAccepted.Should().BeTrue($"{decision.Code} {decision.Column}");
        }
    }

    [Fact]
    public void TheTablesWithRules_AreTheOnesTestedHere()
    {
        RecordInvariants.Entries.Select(entry => entry.TableLogicalName).Distinct().Should().BeEquivalentTo(Contact, Matter, Project, Event, Message, Document);
        RecordFilingLookups.ByTable.Keys.Should().BeEquivalentTo(Filed);
    }

    // ── A row whose parent is a row of the batch ──────────────────────────────────────────────────────────────────────

    [Fact]
    public void TheRulesFromTheSecureOneOn_AreTheOnesThatTheReportNames()
    {
        foreach (var table in Filed)
        {
            var from = EntriesOf(table).Where(entry => entry.Order >= SecureSinglePathCheck.Order && entry.Invariant is IRowCheck).Select(entry => entry.Order);
            from.Should().Equal(275, 280, 300, 310, 320);
            EntriesOf(table).Where(entry => entry.Order >= SecureSinglePathCheck.Order).Select(entry => entry.Order).Distinct()
                .Should().OnlyContain(order => InvariantCheck.Waiting.ContainsKey(order));
        }

        InvariantCheck.Waiting.Keys.Should().Equal(260, 275, 280, 290, 300, 310, 320);
    }

    [Fact]
    public async Task TheDerivations_AreTheKnownThree_AndNoneRefusesWhenNothingIsRead()
    {
        foreach (var table in Filed)
        {
            var derivations = EntriesOf(table).Where(entry => entry.Invariant is IRowDerivation).ToList();
            derivations.Select(entry => entry.Order).Should().BeSubsetOf([260, 280, 290]).And.Contain([280, 290]);

            var decision = await DecideAsync(New(table), Validation, derivations, []);

            decision.IsAccepted.Should().BeTrue($"{table} {decision.Code}");
        }
    }

    [Theory]
    [InlineData(Event, RecordNumberCheck.Order)]
    [InlineData(Event, RegardingRecordUrlCheck.Order)]
    [InlineData(Message, RegardingRecordUrlCheck.Order)]
    [InlineData(Event, CoreAncestorStampCheck.Order)]
    [InlineData(Message, CoreAncestorStampCheck.Order)]
    public async Task AFactThatIsMissingBeforeTheSecureRule_RejectsTheRow_AndIsNotLeftToTheLoad(string table, int order)
    {
        (string, object?)[] pair = [(RecordColumnSets.RegardingPairTypeColumn, TypeOfMatters()), (RecordColumnSets.RegardingPairIdColumn, OtherId.ToString("D"))];
        var row = order == RegardingRecordUrlCheck.Order ? New(table, [.. pair, (RecordColumnSets.RegardingRecordUrlColumn, "https://sample.example.test/main.aspx")]) : New(table, pair);

        var decision = await DecideAsync(row, Validation, EntriesOf(table).Where(entry => entry.Order == order), []);

        decision.IsAccepted.Should().BeFalse();
        (decision.Code, decision.Column).Should().NotBe((OwnerCheck.UndecidedCode, "ownerid"));
    }

    [Theory]
    [MemberData(nameof(Checks))]
    public async Task NoRuleBeforeTheSecureOne_SaysThatTheOwnerIsUndecided(string table, int order)
    {
        if (order >= SecureSinglePathCheck.Order)
        {
            return;
        }

        var breach = BreachOf(table, order);
        foreach (var loaders in new[] { [], RecordRuleRegistries.WithoutOwner((breach.Facts ?? new Facts()).Loaders()) })
        {
            var decision = await DecideAsync(breach.Row, Validation, EntriesOf(table).Where(entry => entry.Order == order), loaders);

            (decision.IsAccepted, decision.Code == OwnerCheck.UndecidedCode).Should().Be((false, false));
        }
    }

    [Fact]
    public async Task WhatTheOwnerCannotBeAskedAbout_NamesAnotherColumn_AndRejects()
    {
        InvariantRow[] rows =
        [
            New(Message, ("sprk_communicationthread", new EntityReference(RecordFilingLookups.ThreadTable, OtherId))),
            New(Event, (RecordColumnSets.RegardingPairIdColumn, OtherId.ToString("D"))),
            New(Event, (RecordColumnSets.RegardingPairTypeColumn, TypeOfMatters()), (RecordColumnSets.RegardingPairIdColumn, "x")),
        ];
        foreach (var row in rows)
        {
            var secure = EntriesOf(row.Row.LogicalName).Where(entry => entry.Order == SecureSinglePathCheck.Order);

            var decision = await DecideAsync(row, Validation, secure, []);

            decision.Code.Should().Be(OwnerCheck.UndecidedCode);
            decision.Column.Should().NotBe("ownerid");
        }
    }

    [Fact]
    public async Task WithoutTheOwnersAnswer_ACleanRowOfEachFiledTable_StopsAtTheOwner_AndAtNothingElse()
    {
        foreach (var table in Filed)
        {
            var loaders = new Facts().Loaders().Where(loader => loader.Kind != OwnerAnswer.Fact && loader.Kind != OwnerScopeCheck.TeamScope);

            var decision = await DecideAsync(New(table), Validation, RecordInvariants.Entries, loaders);

            (decision.Code, decision.Column).Should().Be((OwnerCheck.UndecidedCode, "ownerid"), table);
        }
    }

    // ── The loaders ───────────────────────────────────────────────────────────────────────────────────────────────────

    private static Task<RecordRules> RulesAsync()
    {
        var world = new RuleWorld();
        return new RecordRuleRegistries(world.Dataverse, Options.Create(world.Units), NullLoggerFactory.Instance).OfRunAsync(
            (questions, _) => Task.FromResult<IReadOnlyDictionary<OwnerQuestion, OwnerAnswer>>(questions.ToDictionary(question => question, _ => OwnerAnswer.Undecided)),
            _ => null, CancellationToken.None);
    }

    [Fact]
    public async Task EveryFactThatARuleAsksFor_HasALoader_ButTheOneThatWaitsForTheWalk()
    {
        var asked = new HashSet<ReferenceFactKind>();
        foreach (var entry in RecordInvariants.Entries)
        {
            foreach (var principal in new[] { Validation, Load })
            {
                List<InvariantRow> rows =
                [
                    New(entry.TableLogicalName), .. entry.Invariant is IRowCheck ? [BreachOf(entry.TableLogicalName, entry.Order).Row] : Array.Empty<InvariantRow>(),
                    .. OwnershipLookups.ByTable[entry.TableLogicalName].Select(lookup => New(entry.TableLogicalName, (lookup.Column, new EntityReference(lookup.Target, OtherId)))),
                    .. RecordColumnSets.R1RegardingPairTables.Contains(entry.TableLogicalName)
                        ? [New(entry.TableLogicalName, (RecordColumnSets.RegardingPairTypeColumn, TypeOfMatters()), (RecordColumnSets.RegardingPairIdColumn, OtherId.ToString("D")))]
                        : Array.Empty<InvariantRow>(),
                ];
                asked.UnionWith(rows.SelectMany(row => entry.Invariant.FactsNeeded(row, Context(principal))).Select(request => request.Kind));
            }
        }

        var loaded = (await RulesAsync()).Loaders.Select(loader => loader.Kind).ToList();

        asked.Except(loaded).Should().Equal([CoreAncestorStampCheck.IntermediateRow], "its loader comes with the walk of task 037");
        loaded.Should().OnlyHaveUniqueItems();
    }

    [Fact]
    public async Task TheSecondSet_IsTheFirstWithoutTheOwnersTwo()
    {
        var loaders = (await RulesAsync()).Loaders;

        var second = RecordRuleRegistries.WithoutOwner(loaders);

        loaders.Except(second).Select(loader => loader.GetType()).Should().BeEquivalentTo([typeof(OwnerAnswerLoader), typeof(OwnerTeamScopeLoader)]);
        second.Except(loaders).Should().BeEmpty();
    }

    [Fact]
    public async Task ANumbersHolder_IsOneOrSeveral_AndARecordWithANumberNobodyAskedFor_IsNotPassedOver()
    {
        var world = new RuleWorld();
        var one = world.Record(Event, null, ("sprk_eventnumber", "e-1 "));
        world.Record(Event, null, ("sprk_eventnumber", "E-2"));
        world.Record(Event, null, ("sprk_eventnumber", "E-2"));
        RecordNumberKey[] keys = [.. new[] { "E-1", "E-2", "E-3" }.Select(number => RecordNumberCheck.NumberKey(Event, number))];
        IReferenceFactLoader loader = new RecordNumberTakenLoader(world.Dataverse);
        var snapshot = new ReferenceSnapshot.Builder();

        await loader.LoadIntoAsync([.. keys.Cast<object>()], Context(Validation), snapshot, default);

        var found = snapshot.Build();
        found.Lookup(RecordNumberCheck.RecordNumberTaken, keys[0]).Value.Should().Be(RecordNumberHolders.One(one));
        found.Lookup(RecordNumberCheck.RecordNumberTaken, keys[1]).Value.Should().Be(RecordNumberHolders.Several);
        found.Lookup(RecordNumberCheck.RecordNumberTaken, keys[2]).State.Should().Be(FactState.Absent);

        world.Dataverse.Reads = _ => new EntityCollection([new Entity(Event, Guid.NewGuid()) { ["sprk_eventnumber"] = "E-9" }]);
        await loader.Awaiting(l => l.LoadIntoAsync([keys[0]], Context(Validation), new ReferenceSnapshot.Builder(), default)).Should().ThrowAsync<InvalidDataException>();
    }

    [Fact]
    public async Task ThePermissionThatAnotherParentHandsDown_IsUndetermined_AndNeverNoParent()
    {
        var world = new RuleWorld();
        var type = new Entity(RuleWorld.RecordTypes, Guid.NewGuid()) { ["sprk_recordlogicalname"] = "sprk_workassignment" };
        world.Records.Add(type);
        var (matter, gone, assignment) = (world.Record(Matter), Guid.NewGuid(), world.Record("sprk_workassignment"));
        var restricted = world.Record(Matter, null, ("sprk_accesspermission", new OptionSetValue(AccessPermissionLevels.Restricted)));
        var rules = await new RecordRuleRegistries(world.Dataverse, Options.Create(world.Units), NullLoggerFactory.Instance)
            .OfRunAsync((_, _) => throw new NotSupportedException(), _ => null, CancellationToken.None);
        InheritedPermissionKey[] keys =
        [
            InheritedPermissionKey.OfRecord(Matter, matter), InheritedPermissionKey.OfRecord(Matter, restricted), InheritedPermissionKey.OfRecord(Matter, gone),
            InheritedPermissionKey.OfRecord("sprk_workassignment", assignment), InheritedPermissionKey.OfPair(type.Id, assignment), InheritedPermissionKey.OfPair(Guid.NewGuid(), assignment),
        ];
        var snapshot = new ReferenceSnapshot.Builder();

        await rules.Loaders.Single(loader => loader.Kind == InheritedPermission.Fact).LoadIntoAsync([.. keys.Cast<object>()], Context(Validation), snapshot, default);

        var found = snapshot.Build();
        var answers = keys.Select(key => found.Lookup(InheritedPermission.Fact, key)).ToList();
        answers[0].Value.Should().Be(InheritedPermission.FromTops([AccessPermissionLevels.Standard]) with { RowVersion = "7001" });
        answers[1].Value.Should().Be(InheritedPermission.FromTops([AccessPermissionLevels.Restricted]) with { RowVersion = "7001" });
        answers[2].State.Should().Be(FactState.Absent);
        answers.Skip(3).Should().OnlyContain(answer => answer.Value.Equals(InheritedPermission.Undetermined));
    }
}
