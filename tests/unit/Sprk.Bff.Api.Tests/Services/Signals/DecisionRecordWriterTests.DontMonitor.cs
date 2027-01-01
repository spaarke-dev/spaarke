using System.Text.Json;
using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Bulk;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Signals;
using Sprk.Bff.Api.Services.Signals.Actions;
using Sprk.Bff.Api.Services.Workspace;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Signals;

/// <summary>
/// spaarke-data-onboarding-r1 task 046: the Decision Record of a Don't Monitor decision, through the real core-ancestor resolver and its
/// <c>StampAsync</c>: what it is filed under, what refuses it before the flag is written, and which record a repeat finds.
/// </summary>
public sealed partial class DecisionRecordWriterTests
{
    private static readonly Guid DmRecord = Guid.Parse("00460000-0000-4000-8000-0000000000a1");
    private static readonly Guid DmBudget = Guid.Parse("00460000-0000-4000-8000-0000000000a2");
    private static readonly Guid DmPerson = Guid.Parse("00460000-0000-4000-8000-0000000000b1");
    private static readonly Guid DmRequest = Guid.Parse("00460000-0000-4000-8000-0000000000c1");

    /// <summary>Every table that has the flag, and the lookup by which a row of it names its matter; null for a core record.</summary>
    public static TheoryData<string, string?> FlaggedTables() => new()
    {
        { "sprk_matter", null }, { "sprk_project", null }, { "sprk_workassignment", null }, { "sprk_servicerequest", null },
        { "sprk_communication", "sprk_regardingmatter" }, { "sprk_event", "sprk_regardingmatter" }, { "sprk_todo", "sprk_regardingmatter" },
        { "sprk_invoice", "sprk_matter" }, { "sprk_budget", "sprk_matter" }, { "sprk_budgetrevision", null },
    };

    private static DontMonitorDecisionRecordRequest DontMonitor(
        string table = "sprk_matter", bool value = true, Guid? request = null, Guid? person = null, string reason = "Agreed with the client") =>
        new(new DecisionRecordRef(table, DmRecord), request ?? DmRequest, value, reason, person ?? DmPerson);

    private static EntityReference Link(string table, Guid id) => new(table, id);

    /// <summary>A revision of a budget; each link is left out when null.</summary>
    private static Harness DmHarness(
        Guid? budgetMatter = null, Guid? budgetProject = null, Guid? ownMatter = null, bool withBudget = true, IRecordOwnershipResolver? owners = null)
    {
        var h = WithBillingLookups(new Harness(realResolver: owners));
        var revision = new Entity("sprk_budgetrevision", DmRecord);
        if (withBudget) revision["sprk_budget"] = Link("sprk_budget", DmBudget);
        if (ownMatter is { } own) revision["sprk_matter"] = Link("sprk_matter", own);
        h.Rows[("sprk_budgetrevision", DmRecord)] = revision;
        foreach (var id in new[] { DmBudget, DmRecord })
        {
            var budget = new Entity("sprk_budget", id);
            if (budgetMatter is { } matter) budget["sprk_matter"] = Link("sprk_matter", matter);
            if (budgetProject is { } project) budget["sprk_project"] = Link("sprk_project", project);
            h.Rows[("sprk_budget", id)] = budget;
        }

        return h;
    }

    private static async Task<DecisionRecordWriteResult> WriteAsync(Harness h, DontMonitorDecisionRecordRequest request) =>
        await h.Writer.WriteDontMonitorDecisionAsync(request, await h.Writer.PreflightDontMonitorDecisionAsync(request));

    private static JsonElement DmFacts(Entity row)
    {
        using var snapshot = JsonDocument.Parse(row.GetAttributeValue<string>("sprk_factsnapshot"));
        return snapshot.RootElement.GetProperty("facts").Clone();
    }

    private static async Task<DecisionRecordRefusedException> RefusedAsync(Func<Task> act) =>
        (await act.Should().ThrowAsync<DecisionRecordRefusedException>()).Which;

    // ── The record ───────────────────────────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [MemberData(nameof(FlaggedTables))]
    public async Task DontMonitor_EveryTableWithTheFlag_HasOneRecordUnderTheRow(string table, string? matterColumn)
    {
        var h = DmHarness(budgetMatter: MatterId);
        if (matterColumn is not null)
            h.Rows[(table, DmRecord)] = new Entity(table, DmRecord) { [matterColumn] = Link("sprk_matter", MatterId) };
        else if (table == "sprk_servicerequest")
            h.Rows[(table, DmRecord)] = new Entity(table, DmRecord) { ["owningteam"] = Link("team", Guid.NewGuid()) };

        var written = await WriteAsync(h, DontMonitor(table));

        var row = h.Row;
        row.Id.Should().Be(written.RecordId).And.NotBe(Guid.Empty);
        row.GetAttributeValue<EntityReference>(TodoRegardingBuilder.DecisionRecordRegardingLookupByEntity[table])
            .Should().BeEquivalentTo(Link(table, DmRecord), o => o.Including(r => r.LogicalName).Including(r => r.Id));
        row.GetAttributeValue<EntityReference>("sprk_confirmedby").Id.Should().Be(DmPerson);
        row.GetAttributeValue<string>("sprk_actioncode").Should().Be("monitoring.flag.set");
        row.GetAttributeValue<string>("sprk_reason").Should().Be("Agreed with the client");
        h.OwnerAsks.Should().ContainSingle("the owner comes from what the record is filed under, never from a person");
        if (matterColumn is not null || table is "sprk_matter" or "sprk_budgetrevision")
            (row.GetAttributeValue<EntityReference>("sprk_matter")?.Id).Should().Be(table == "sprk_matter" ? DmRecord : MatterId);
    }

    [Fact]
    public void DontMonitor_TheTablesOfTheseTests_AreThoseWithTheFlag() =>
        FlaggedTables().Select(row => (string)row[0]).Should().BeEquivalentTo(SignalGuardTerms.FlagTables);

    [Theory]
    [InlineData("sprk_memo")]
    [InlineData("sprk_billingevent")]
    [InlineData("sprk_document")]
    public async Task DontMonitor_ATableWithoutTheFlag_IsRefused(string table)
    {
        var h = DmHarness();

        (await RefusedAsync(() => WriteAsync(h, DontMonitor(table)))).Reason.Should().Be(DecisionRecordRefusalReason.ReviewInvalid);
        h.Created.Should().BeEmpty();
    }

    [Fact]
    public async Task DontMonitor_TheFacts_StateTheDecision_AndTheCountsOfThePass()
    {
        var h = DmHarness();

        await WriteAsync(h, DontMonitor(value: false) with { Pass = new DontMonitorPassCounts(1, 2, 3, 4) });

        h.Row.GetAttributeValue<string>("sprk_actioncode").Should().Be("monitoring.flag.clear");
        var facts = DmFacts(h.Row);
        facts.EnumerateObject().Select(f => f.Name).Should().BeEquivalentTo(
            "table", "recordId", "dontMonitor", "person", "flagChanged", "willRaise", "refused", "standAsBaselinedWhenCleared", "passedOverPolicies");
        facts.GetProperty("table").GetString().Should().Be("sprk_matter");
        facts.GetProperty("recordId").GetGuid().Should().Be(DmRecord);
        facts.GetProperty("dontMonitor").GetBoolean().Should().BeFalse();
        facts.GetProperty("person").GetGuid().Should().Be(DmPerson);
        facts.GetProperty("flagChanged").GetBoolean().Should().BeTrue();
        new[] { "willRaise", "refused", "standAsBaselinedWhenCleared", "passedOverPolicies" }.Select(n => facts.GetProperty(n).GetInt32()).Should().Equal(1, 2, 3, 4);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DontMonitor_AFlagThatHadTheValue_IsNotSaidToBeThisPersonsChange(bool value)
    {
        var h = DmHarness();

        await WriteAsync(h, DontMonitor(value: value) with { FlagChanged = false });

        var facts = DmFacts(h.Row);
        facts.GetProperty("note").GetString().Should().Be("the flag already had this value when this request ran");
        facts.GetProperty("flagChanged").GetBoolean().Should().BeFalse();
        facts.EnumerateObject().Select(f => f.Name).Should().NotContain("willRaise", "no baseline ran, so there is no number of one");
        if (!value) facts.GetProperty("baselineRan").GetBoolean().Should().BeFalse();
        h.Row.GetAttributeValue<string>("sprk_steps").Should().Contain("Unchanged");
    }

    // ── A budget and its revision ────────────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("sprk_budget")]
    [InlineData("sprk_budgetrevision")]
    public async Task DontMonitor_ABudgetAndItsRevision_CarryTheBudgetsCore(string table)
    {
        foreach (var (matter, project) in new (Guid?, Guid?)[] { (MatterId, null), (null, ProjectId) })
        {
            var h = DmHarness(matter, project);

            await WriteAsync(h, DontMonitor(table));
            await WriteAsync(h, DontMonitor(table, value: false, request: Guid.NewGuid()));

            h.Created.Should().HaveCount(2);
            foreach (var row in h.Created)
            {
                (row.GetAttributeValue<EntityReference>("sprk_regardingmatter")?.Id).Should().Be(matter);
                (row.GetAttributeValue<EntityReference>("sprk_regardingproject")?.Id).Should().Be(project);
                row.GetAttributeValue<string>("sprk_corerecordid").Should().Be((matter ?? project)!.Value.ToString());
                (row.GetAttributeValue<EntityReference>("sprk_matter")?.Id).Should().Be(matter);
                (row.GetAttributeValue<EntityReference>("sprk_project")?.Id).Should().Be(project);
            }
        }
    }

    [Theory]
    [InlineData("sprk_budget")]
    [InlineData("sprk_budgetrevision")]
    public async Task DontMonitor_ABudgetWithAMatterAndAProject_IsFiledUnderBoth_WithoutOneCore(string table)
    {
        var h = DmHarness(MatterId, ProjectId, ownMatter: MatterId);

        await WriteAsync(h, DontMonitor(table));

        h.Row.GetAttributeValue<EntityReference>("sprk_regardingmatter").Id.Should().Be(MatterId);
        h.Row.GetAttributeValue<EntityReference>("sprk_regardingproject").Id.Should().Be(ProjectId);
        h.Row.Contains("sprk_corerecordid").Should().BeFalse();
        h.OwnerAsks.Should().ContainSingle().Which.Parents.Should().Contain(
            [new RecordOwnershipParent("sprk_matter", MatterId), new RecordOwnershipParent("sprk_project", ProjectId)]);
    }

    public static TheoryData<string, string> Unfileable() => new()
    {
        { "sprk_budgetrevision", "missing" },
        { "sprk_budgetrevision", "no budget" },
        { "sprk_budgetrevision", "another matter than the budget" },
        { "sprk_budgetrevision", "a matter and the budget has a project" },
        { "sprk_budgetrevision", "a matter and the budget has nothing" },
        { "sprk_budgetrevision", "the budget has nothing" },
        { "sprk_budget", "the budget has nothing" },
    };

    [Theory]
    [MemberData(nameof(Unfileable))]
    public async Task DontMonitor_ABudgetOrRevisionWithoutACoreOfItsOwn_IsRefused(string table, string shape)
    {
        var h = shape switch
        {
            "missing" => DmHarness(MatterId),
            "no budget" => DmHarness(MatterId, ownMatter: MatterId, withBudget: false),
            "another matter than the budget" => DmHarness(MatterId, ownMatter: ProjectId),
            "a matter and the budget has a project" => DmHarness(budgetProject: ProjectId, ownMatter: MatterId),
            "a matter and the budget has nothing" => DmHarness(ownMatter: MatterId),
            _ => DmHarness(),
        };
        if (shape == "missing") h.Rows.Remove(("sprk_budgetrevision", DmRecord));

        var refused = await RefusedAsync(() => h.Writer.PreflightDontMonitorDecisionAsync(DontMonitor(table)));

        refused.Reason.Should().Be(DecisionRecordRefusalReason.SubjectUnfileable);
        refused.SubjectIsUnfiled.Should().Be(shape == "the budget has nothing" ? table == "sprk_budget" : null, "only then does filing a record help");
        h.Created.Should().BeEmpty();
    }

    [Fact]
    public async Task DontMonitor_ARevisionThatCannotBeRead_IsAFault_AndNotUnfileable()
    {
        var h = DmHarness(MatterId);
        h.QueryFault = (query, _) => query.EntityName == "sprk_budgetrevision" ? new TimeoutException() : null;

        (await RefusedAsync(() => h.Writer.PreflightDontMonitorDecisionAsync(DontMonitor("sprk_budgetrevision"))))
            .Reason.Should().Be(DecisionRecordRefusalReason.DontMonitorLookupFailed);
    }

    [Theory]
    [InlineData("sprk_budget", true)]
    [InlineData("sprk_budget", false)]
    [InlineData("sprk_budgetrevision", true)]
    [InlineData("sprk_budgetrevision", false)]
    public async Task DontMonitor_TheOwnerOfABudgetOrRevisionsRecord_IsThatOfItsMatter(string table, bool secure)
    {
        var directory = OwnershipDirectory.Standard();
        directory = secure ? directory.WithSecureRoot("sprk_matter", MatterId) : directory.WithOrdinaryRoot("sprk_matter", MatterId);
        foreach (var id in new[] { DmBudget, DmRecord })
            directory.WithRecord("sprk_budget", id, OwnershipDirectory.GeneralBu, extra: new() { ["sprk_matter"] = Link("sprk_matter", MatterId) });
        directory.WithRecord("sprk_budgetrevision", DmRecord, OwnershipDirectory.GeneralBu, extra: new() { ["sprk_budget"] = Link("sprk_budget", DmBudget) });
        var h = DmHarness(MatterId, owners: directory.Resolver());
        h.ReadBackTeam = OwnershipDirectory.SecureNamedTeam;

        await WriteAsync(h, DontMonitor(table));

        h.Row.GetAttributeValue<EntityReference>("ownerid").Id
            .Should().Be(secure ? OwnershipDirectory.SecureNamedTeam : OwnershipDirectory.ChildTeam);
    }

    [Theory]
    [InlineData("sprk_budget")]
    [InlineData("sprk_budgetrevision")]
    public async Task DontMonitor_AMatterAndAProjectOfWhichOneIsSecure_AreOwnedAsSecure(string table)
    {
        var directory = OwnershipDirectory.Standard().WithOrdinaryRoot("sprk_matter", MatterId).WithSecureRoot("sprk_project", ProjectId);
        foreach (var id in new[] { DmBudget, DmRecord })
        {
            directory.WithRecord("sprk_budget", id, OwnershipDirectory.GeneralBu,
                extra: new() { ["sprk_matter"] = Link("sprk_matter", MatterId), ["sprk_project"] = Link("sprk_project", ProjectId) });
        }

        directory.WithRecord("sprk_budgetrevision", DmRecord, OwnershipDirectory.GeneralBu, extra: new() { ["sprk_budget"] = Link("sprk_budget", DmBudget) });
        var h = DmHarness(MatterId, ProjectId, owners: directory.Resolver());
        h.ReadBackTeam = OwnershipDirectory.SecureNamedTeam;

        await WriteAsync(h, DontMonitor(table));

        h.Row.GetAttributeValue<EntityReference>("ownerid").Id.Should().Be(OwnershipDirectory.SecureNamedTeam);
    }

    // ── What the record that gave the owner is filed under ───────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(null)] // an ordinary answer that names no record
    [InlineData("sprk_importbatch")] // a table on neither side
    public async Task DontMonitor_AnOrdinaryOwnerFromNoKnownRecord_IsRefused(string? table)
    {
        var owner = RecordOwnerResolution.Owned(Guid.NewGuid()) with { OrdinaryParent = table is null ? null : new RecordOwnershipParent(table, Guid.NewGuid()) };
        var h = WithBillingLookups(new Harness(owner));

        var refused = await RefusedAsync(() => h.Writer.PreflightDontMonitorDecisionAsync(DontMonitor()));

        (refused.Reason, refused.SubjectIsUnfiled).Should().Be((DecisionRecordRefusalReason.SubjectUnfileable, false));
    }

    [Theory]
    [InlineData("sprk_matter")]
    [InlineData("sprk_project")]
    [InlineData("sprk_workassignment")]
    [InlineData("sprk_invoice")]
    [InlineData("sprk_ipfamily")]
    [InlineData("sprk_budget")]
    [InlineData("sprk_budgetrevision")]
    public async Task DontMonitor_AnOwnerFromATableOfTheClosedList_IsTaken_WithoutAReadOfIt(string table)
    {
        var gaveTheOwner = new RecordOwnershipParent(table, Guid.NewGuid());
        var h = WithBillingLookups(new Harness(RecordOwnerResolution.Owned(Guid.NewGuid()) with { OrdinaryParent = gaveTheOwner }));

        await h.Writer.PreflightDontMonitorDecisionAsync(DontMonitor());

        h.Lookups.Should().NotContain(q => q.EntityName == table);
    }

    [Fact]
    public async Task DontMonitor_ASecureOwner_IsTaken_AndNamesNoRecord()
    {
        var directory = OwnershipDirectory.Standard().WithSecureRoot("sprk_matter", DmRecord);
        var h = DmHarness(owners: directory.Resolver());

        var filing = await h.Writer.PreflightDontMonitorDecisionAsync(DontMonitor());

        filing.Owner.Resolution.Should().Match<RecordOwnerResolution>(r => r.IsSecureOwner && r.OrdinaryParent == null);
    }

    // ── What the preflight asks ──────────────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("request")]
    [InlineData("person")]
    [InlineData("record")]
    [InlineData("blank reason")]
    [InlineData("long reason")]
    public async Task DontMonitor_ARequestThatIsNotWhole_IsRefused_ByThePreflight(string wrong)
    {
        var h = DmHarness();
        var request = wrong switch
        {
            "request" => DontMonitor(request: Guid.Empty),
            "person" => DontMonitor(person: Guid.Empty),
            "record" => DontMonitor() with { Subject = new DecisionRecordRef("sprk_matter", Guid.Empty) },
            "blank reason" => DontMonitor(reason: " "),
            _ => DontMonitor(reason: new string('x', 5000)),
        };

        (await RefusedAsync(() => h.Writer.PreflightDontMonitorDecisionAsync(request))).Reason.Should().Be(DecisionRecordRefusalReason.ReviewInvalid);
    }

    [Fact]
    public async Task DontMonitor_AnOwnerThatIsRefused_IsToldByThePreflight_AndTheWriteAsksNoOwner()
    {
        var refused = WithBillingLookups(new Harness(RecordOwnerResolution.Refused(RecordOwnerRefusal.ParentUnresolved, "no unit")));
        (await RefusedAsync(() => refused.Writer.PreflightDontMonitorDecisionAsync(DontMonitor()))).Reason.Should().Be(DecisionRecordRefusalReason.OwnerRefused);

        var h = DmHarness(MatterId);
        var filing = await h.Writer.PreflightDontMonitorDecisionAsync(DontMonitor("sprk_budgetrevision"));
        var (asks, reads) = (h.OwnerAsks.Count, h.Lookups.Count);
        await h.Writer.WriteDontMonitorDecisionAsync(DontMonitor("sprk_budgetrevision"), filing);

        h.OwnerAsks.Should().HaveCount(asks);
        h.Lookups.Should().HaveCount(reads, "nothing that could still refuse the record is read after the flag");
    }

    // ── A repeat ─────────────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task DontMonitor_TheSameRequest_FindsItsRecord_WhateverThePassCountedThen()
    {
        var h = DmHarness();
        (await h.Writer.FindDontMonitorDecisionAsync(DontMonitor(value: false))).Should().BeNull();
        var written = await WriteAsync(h, DontMonitor(value: false) with { Pass = new DontMonitorPassCounts(1, 0, 5, 0) });

        (await h.Writer.FindDontMonitorDecisionAsync(DontMonitor(value: false))).Should().Be(written.RecordId);
        var concurrent = await WriteAsync(h, DontMonitor(value: false) with { FlagChanged = false });

        concurrent.AlreadyRecorded.Should().BeTrue();
        concurrent.RecordId.Should().Be(written.RecordId);
        h.Created.Should().ContainSingle();
    }

    [Theory]
    [InlineData("value")]
    [InlineData("reason")]
    [InlineData("person")]
    public async Task DontMonitor_TheSameRequestIdWithOtherContent_IsToldApart(string other)
    {
        var h = DmHarness();
        await WriteAsync(h, DontMonitor());
        var request = other switch
        {
            "value" => DontMonitor(value: false),
            "reason" => DontMonitor(reason: "Another good reason"),
            _ => DontMonitor(person: Guid.NewGuid()),
        };

        (await RefusedAsync(() => h.Writer.FindDontMonitorDecisionAsync(request))).IsOtherContent.Should().BeTrue();
        (await RefusedAsync(() => WriteAsync(h, request))).IsOtherContent.Should().BeTrue();
        h.Created.Should().ContainSingle();
    }

    [Fact]
    public async Task DontMonitor_AnotherRequestId_IsAnotherRecord()
    {
        var h = DmHarness();
        await WriteAsync(h, DontMonitor());

        (await h.Writer.FindDontMonitorDecisionAsync(DontMonitor(request: Guid.NewGuid()))).Should().BeNull();
        await WriteAsync(h, DontMonitor(request: Guid.NewGuid()));

        h.Created.Should().HaveCount(2);
    }

    [Fact]
    public async Task DontMonitor_ALookupThatFaults_IsAFault_AndNotNoDecision()
    {
        var h = DmHarness();
        h.LookupFault = new TimeoutException();

        (await RefusedAsync(() => h.Writer.FindDontMonitorDecisionAsync(DontMonitor()))).Reason.Should().Be(DecisionRecordRefusalReason.DontMonitorLookupFailed);
    }

    // ── The two walls ────────────────────────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("monitoring.flag.set")]
    [InlineData("monitoring.flag.clear")]
    public void DontMonitor_ItsCodes_AreMonitoringCodesOnly(string code)
    {
        DecisionActionCatalog.TryGetMonitoring(code, out var definition).Should().BeTrue();
        definition.Gate.Should().NotBeNull();
        DecisionActionCatalog.TryGet(code, out _).Should().BeFalse();
        DecisionActionCatalog.TryGetBilling(code, out _).Should().BeFalse();
        DecisionActionCatalog.TryGetRecordProcedure(code, out _).Should().BeFalse();
        DecisionActionCatalog.TryGetOnboarding(code, out _).Should().BeFalse();
        DecisionActionCatalog.TryGetMonitoring("mark-complete", out _).Should().BeFalse();
    }

    [Fact]
    public void DontMonitor_TheBudgetLookups_AreOfTheDecisionRecordOnly()
    {
        foreach (var table in new[] { "sprk_budget", "sprk_budgetrevision" })
        {
            TodoRegardingBuilder.DecisionRecordRegardingLookupByEntity.Should().ContainKey(table);
            TodoRegardingBuilder.SignalAndDecisionRecordRegardingLookupByEntity.Should().NotContainKey(table);
        }
    }
}
