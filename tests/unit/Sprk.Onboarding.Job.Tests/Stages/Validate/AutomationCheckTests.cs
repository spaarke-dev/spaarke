using System.Text.Json.Nodes;
using FluentAssertions;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Onboarding;
using Sprk.Onboarding.Job.Mapping;
using Sprk.Onboarding.Job.Stages.Validate;
using Sprk.Onboarding.Job.Stages.Validate.EnvironmentChecks;
using Sprk.Onboarding.Job.Tests.Mapping.CodeLists;
using Xunit;

namespace Sprk.Onboarding.Job.Tests.Stages.Validate;

/// <summary>The section <c>environment.automations</c>: every item that starts for the batch's tables needs a disposition for itself as it is.</summary>
public sealed class AutomationCheckTests
{
    private const string Token = "31bf3856ad364e35";
    private const string Writer = "Sample.LaterPass";
    private static readonly Guid User = new("00000000-0000-0000-0000-0000000000a1");
    private static readonly Guid ReadWorkflows = new("00000000-0000-0000-0000-0000000000f1");
    private readonly List<Entity> _steps = [Step("Microsoft step", "none", assembly: "Microsoft.Crm.ObjectModel", token: Token, isManaged: true)];
    private readonly List<Entity> _workflows = [];
    private readonly List<QueryExpression> _asked = [];
    private readonly Dictionary<Guid, AutomationDisposition> _items = [];
    private readonly ReadOnlyDataverse _dataverse;
    private bool _suppressed;
    private IReadOnlyList<LoadWriter> _writers = LoadWriters.All;

    public AutomationCheckTests()
    {
        _dataverse = new ReadOnlyDataverse
        {
            Reads = Read,
            TablePrivileges = table => [new TablePrivilege(ReadWorkflows, "prvRead" + table, "Read")],
            TableAudit = _ => new TableAuditMetadata(1, true),
            UserPrivileges = (user, _) => user == User ? [new HeldPrivilege(ReadWorkflows, PrivilegeDepth.Global, false, User)] : [],
        };
        _dataverse.Column("sprk_matter", new ColumnMetadata("sprk_total", "Money", false, false, null, SourceType: ColumnMetadata.Rollup));
        _dataverse.Column("sprk_matter", new ColumnMetadata("sprk_age", "Integer", false, false, null, SourceType: ColumnMetadata.Calculated));
        _dataverse.Column("sprk_matter", new ColumnMetadata("sprk_name", "String", true, false, 100, IsAuditEnabled: true));
    }

    private EntityCollection Read(QueryExpression query)
    {
        _asked.Add(query);
        return new EntityCollection(query.EntityName switch
        {
            "systemuser" => [new Entity("systemuser", User)],
            "sdkmessageprocessingstep" => _steps,
            "workflow" => _workflows,
            "duplicaterule" => [Rule("Same name", "sprk_matter"), Rule("Another table", "account")],
            _ => throw new NotSupportedException(query.EntityName),
        });
    }

    private static Entity Rule(string name, string table) => new("duplicaterule", Guid.NewGuid()) { ["name"] = name, ["baseentityname"] = table };

    private static Entity Step(
        string name, string? table, string? assembly = "Sample.Plugins", string? token = "0000000000000000", bool isManaged = false, string message = "Create")
    {
        var step = new Entity("sdkmessageprocessingstep", Guid.NewGuid())
        {
            ["name"] = name,
            ["mode"] = new OptionSetValue(0),
            ["stage"] = new OptionSetValue(40),
            ["rank"] = 1,
            ["statecode"] = new OptionSetValue(0),
            ["filteringattributes"] = "sprk_name",
            ["configuration"] = "<planted-setting/>",
            ["impersonatinguserid"] = new EntityReference("systemuser", User),
            ["sdkmessageprocessingstepsecureconfigid"] = new EntityReference("sdkmessageprocessingstepsecureconfig", new Guid("00000000-0000-0000-0000-0000000000e1")),
            ["eventhandler"] = new EntityReference("plugintype", new Guid("00000000-0000-0000-0000-0000000000e2")),
            ["m.name"] = new AliasedValue("sdkmessage", "name", message),
        };
        if (table is not null)
        {
            step["f.primaryobjecttypecode"] = new AliasedValue("sdkmessagefilter", "primaryobjecttypecode", table);
        }

        if (assembly is not null)
        {
            step["p.typename"] = new AliasedValue("plugintype", "typename", assembly + ".OnCreate");
            step["p.assemblyname"] = new AliasedValue("plugintype", "assemblyname", assembly);
            step["p.publickeytoken"] = new AliasedValue("plugintype", "publickeytoken", token);
            step["p.version"] = new AliasedValue("plugintype", "version", "1.0.0.0");
            step["p.ismanaged"] = new AliasedValue("plugintype", "ismanaged", isManaged);
        }

        return step;
    }

    private static Entity Workflow(string name, int category, string table = "sprk_matter", bool onCreate = true, string? onUpdate = null, int? trigger = null)
    {
        var workflow = new Entity("workflow", Guid.NewGuid())
        {
            ["name"] = name,
            ["category"] = new OptionSetValue(category),
            ["primaryentity"] = table,
            ["scope"] = new OptionSetValue(4),
            ["mode"] = new OptionSetValue(0),
            ["statecode"] = new OptionSetValue(1),
            ["triggeroncreate"] = onCreate,
            ["modifiedon"] = new DateTime(2026, 12, 1, 8, 0, 0, DateTimeKind.Utc),
        };
        if (onUpdate is not null)
        {
            workflow["triggeronupdateattributelist"] = onUpdate;
        }

        if (trigger is { } value)
        {
            workflow["processtriggerscope"] = new OptionSetValue(value);
        }

        return workflow;
    }

    private async Task<JsonObject> CheckAsync(CancellationToken ct = default)
    {
        var definition = ValidationContexts.Definition(ValidationContexts.Entity("matters", "sprk_matter")) with
        {
            Automations = new AutomationDispositions(_suppressed, _items),
        };
        var check = new AutomationCheck(_dataverse, new SdkColumnReadPermissionSource(_dataverse)) { Writers = _writers };
        check.SectionName.Should().Be(RequiredChecks.EnvironmentAutomations);
        var result = await check.CheckAsync(
            ValidationContexts.Of(Guid.NewGuid(), Guid.NewGuid(), definition), _ => throw new InvalidOperationException("The check judges no row."), ct);
        result.Blocks.Should().Be(result.Content["state"]!.GetValue<string>() != "passed");
        result.Content.ToJsonString().Should().NotContain(User.ToString(), "the section names no user").And.NotContain("planted-setting");
        _dataverse.Writes.Should().BeEmpty();
        return result.Content;
    }

    /// <summary>The section of an environment with a step, a process and a cloud flow without a disposition; the same at every call.</summary>
    internal static Task<JsonObject> SectionWithFindingsAsync()
    {
        var world = new AutomationCheckTests();
        world._steps.Add(Step("Sample step", "sprk_matter"));
        world._workflows.AddRange([Workflow("Sample process", 0), Workflow("Sample flow", 5)]);
        var number = 0;
        foreach (var item in world._steps.Concat(world._workflows))
        {
            item.Id = new Guid($"00000000-0000-0000-0000-000000000f0{++number}");
        }

        world._items[new Guid("00000000-0000-0000-0000-000000000f09")] = new("0", false, "Sample reason.", null, null);
        return world.CheckAsync();
    }

    private static string State(JsonObject section) => section["state"]!.GetValue<string>();

    private static List<JsonObject> Entries(JsonNode? list, bool isById = false) =>
        [.. (isById ? list!.AsObject().Select(member => member.Value) : list!["entries"]!.AsArray()).Select(entry => entry!.AsObject())];

    private static List<string> Codes(JsonObject section) => [.. Entries(section["gaps"]).Select(gap => gap["code"]!.GetValue<string>())];

    private async Task<string> FingerprintAsync() => Entries((await CheckAsync())["items"], isById: true).Should().ContainSingle().Which["fingerprint"]!.GetValue<string>();

    [Fact]
    public async Task OnlyMicrosoftsSteps_Passes_AndTellsTheFactsOfTheColumns()
    {
        var section = await CheckAsync();

        State(section).Should().Be("passed");
        section["microsoftSteps"]!.GetValue<int>().Should().Be(1);
        section["tables"]!["sprk_matter"]!.ToJsonString().Should().Be(
            """{"audit":true,"auditedColumns":1,"calculated":{"total":1,"entries":["sprk_age"]},"rollup":{"total":1,"entries":["sprk_total"]},"duplicateRules":{"total":1,"entries":["Same name"]}}""");
    }

    [Fact]
    public async Task DuplicateRulesThatCannotBeReadWhole_AreSaidToBeNotRead_AndHoldNothingBack()
    {
        _dataverse.UserPrivileges = (_, names) => names.Single() == "prvReadworkflow" ? [new HeldPrivilege(ReadWorkflows, PrivilegeDepth.Global, false, User)] : [];

        var section = await CheckAsync();

        State(section).Should().Be("passed");
        section["tables"]!["sprk_matter"]!["duplicateRules"]!.GetValue<string>().Should().Be("not read");
        _asked.Should().NotContain(query => query.EntityName == "duplicaterule");
    }

    [Theory]
    [InlineData("Sample.Plugins", Token, true)]
    [InlineData("Microsoft.Sample", "0000000000000000", true)]
    [InlineData("Microsoft.Sample", Token, false)]
    [InlineData("MicrosoftSample", Token, true)]
    [InlineData(null, null, false)]
    public async Task AStepThatIsNotClearlyMicrosofts_NeedsADisposition(string? assembly, string? token, bool isManaged)
    {
        _steps.Add(Step("Other step", "sprk_matter", assembly, token, isManaged));

        var section = await CheckAsync();

        State(section).Should().Be("gaps");
        Codes(section).Should().Equal("no_disposition");
        Entries(section["items"], isById: true).Should().ContainSingle().Which["name"]!.GetValue<string>().Should().Be("Other step");
    }

    [Theory]
    [InlineData("sprk_matter", "sprk_matter")]
    [InlineData("none", "every table")]
    [InlineData(null, "every table")]
    [InlineData("account", null)]
    public async Task AStepCounts_ForItsTable_OrForEveryTable(string? table, string? shown)
    {
        _steps.Add(Step("Other step", table));

        Entries((await CheckAsync())["items"], isById: true).Select(item => item["table"]!.GetValue<string>()).Should().Equal(shown is null ? [] : [shown]);
    }

    [Fact]
    public async Task ADispositionForExactlyThisItem_Passes_AndIsShown()
    {
        _steps.Add(Step("Other step", "sprk_matter"));
        _items[_steps[^1].Id] = new(await FingerprintAsync(), true, "It writes a log row.", "The log rows are written.", "post-load pass");

        var section = await CheckAsync();

        State(section).Should().Be("passed");
        var item = Entries(section["items"], isById: true).Single();
        new[] { "disposition", "reason", "later", "step", "starts" }.Select(name => item[name]!.GetValue<string>())
            .Should().Equal("deferred", "It writes a log row.", "The log rows are written.", "post-load pass", "Create");
    }

    public static TheoryData<string, object> StepFacts => new()
    {
        { "mode", new OptionSetValue(1) },
        { "stage", new OptionSetValue(20) },
        { "rank", 2 },
        { "filteringattributes", "sprk_other" },
        { "configuration", "other" },
        { "impersonatinguserid", new EntityReference("systemuser", Guid.NewGuid()) },
        { "sdkmessageprocessingstepsecureconfigid", new EntityReference("sdkmessageprocessingstepsecureconfig", Guid.NewGuid()) },
        { "eventhandler", new EntityReference("plugintype", Guid.NewGuid()) },
        { "m.name", new AliasedValue("sdkmessage", "name", "Update") },
        { "p.typename", new AliasedValue("plugintype", "typename", "Sample.Plugins.Other") },
        { "p.version", new AliasedValue("plugintype", "version", "1.0.0.1") },
        { "f.primaryobjecttypecode", new AliasedValue("sdkmessagefilter", "primaryobjecttypecode", "none") },
    };

    [Theory]
    [MemberData(nameof(StepFacts))]
    public async Task AChangedStep_HasNoDispositionAnyMore(string fact, object value)
    {
        _steps.Add(Step("Other step", "sprk_matter"));
        _items[_steps[^1].Id] = new(await FingerprintAsync(), false, "Harmless.", null, null);

        _steps[^1][fact] = value;

        Codes(await CheckAsync()).Should().Equal("changed");
    }

    public static TheoryData<string, object> WorkflowFacts => new()
    {
        { "scope", new OptionSetValue(1) },
        { "mode", new OptionSetValue(1) },
        { "triggeronupdateattributelist", "sprk_name" },
        { "modifiedon", new DateTime(2026, 12, 1, 8, 0, 1, DateTimeKind.Utc) },
    };

    [Theory]
    [MemberData(nameof(WorkflowFacts))]
    public async Task AChangedWorkflow_HasNoDispositionAnyMore(string fact, object value)
    {
        _workflows.Add(Workflow("Classic", 0));
        _items[_workflows[0].Id] = new(await FingerprintAsync(), false, "Harmless.", null, null);
        State(await CheckAsync()).Should().Be("passed");

        _workflows[0][fact] = value;

        Codes(await CheckAsync()).Should().Equal("changed");
    }

    [Fact]
    public async Task TheProcessesThatStartByThemselves_NeedADisposition_AndNoOther()
    {
        _workflows.AddRange(
        [
            Workflow("Classic on create", 0),
            Workflow("Classic on update", 0, onCreate: false, onUpdate: "sprk_name"),
            Workflow("Classic on demand", 0, onCreate: false),
            Workflow("Classic of another table", 0, table: "account"),
            Workflow("Rule of the table", 2, onCreate: false, trigger: 2),
            Workflow("Rule of unknown scope", 2, onCreate: false),
            Workflow("Rule of one form", 2, onCreate: false, trigger: 1),
            Workflow("Process flow", 4, onCreate: false),
            Workflow("Action", 3),
            Workflow("Desktop flow", 6),
        ]);

        var section = await CheckAsync();

        Entries(section["items"], isById: true).Select(item => item["name"]!.GetValue<string>()).Should().BeEquivalentTo(
            "Classic on create", "Classic on update", "Rule of the table", "Rule of unknown scope", "Process flow");
        Codes(section).Should().HaveCount(5).And.OnlyContain(code => code == "no_disposition");
        section["cloudFlows"]!["total"]!.GetValue<int>().Should().Be(0);
    }

    [Theory]
    [InlineData(7)]
    [InlineData(99)]
    public async Task AProcessOfAnUnknownCategory_NeedsItsOwnDisposition_AlsoWhenFlowsAreSuppressed(int category)
    {
        _suppressed = true;
        _workflows.Add(Workflow("New kind", category, table: "none", onCreate: false));

        Codes(await CheckAsync()).Should().Equal("no_disposition");
        _items[_workflows[0].Id] = new(await FingerprintAsync(), false, "Harmless.", null, null);
        State(await CheckAsync()).Should().Be("passed");
    }

    [Fact]
    public async Task EveryItemAndEveryFlowIsShown_AlsoInALongList()
    {
        _workflows.AddRange(Enumerable.Range(0, 250).SelectMany(number => new[] { Workflow($"Flow {number}", 5), Workflow($"Classic {number}", 0) }));

        var section = ReportList.Bounded(await CheckAsync())!.AsObject();

        section["items"]!.AsObject().Should().HaveCount(250);
        section["cloudFlows"]!["flows"]!.AsObject().Should().HaveCount(250);
    }

    [Fact]
    public async Task CloudFlows_AreListedWithoutTheirTable_AndPassOnlyWhenSuppressed()
    {
        _workflows.Add(Workflow("Flow", 5, table: "none"));

        var open = await CheckAsync();
        _suppressed = true;
        var suppressed = await CheckAsync();

        Codes(open).Should().Equal("cloud_flows_open");
        State(suppressed).Should().Be("passed");
        suppressed["cloudFlows"]!["disposition"]!.GetValue<string>().Should().Be("suppressed");
        Entries(suppressed["cloudFlows"]!["flows"], isById: true).Should().ContainSingle().Which["table"]!.GetValue<string>().Should().Be("which table starts it: not read");
    }

    [Theory]
    [InlineData("sprk_matter", true, true)]
    [InlineData(null, true, true)]
    [InlineData("sprk_matter", false, true)] // no flow is listed, and one outside a solution would not be
    [InlineData("sprk_project", true, false)]
    public async Task AWriterThatStartsFlows_IsAGapForItsTables(string? table, bool isSuppressed, bool isGap)
    {
        _suppressed = isSuppressed;
        _writers = [.. LoadWriters.All, new LoadWriter(Writer, table is null ? null : [table], SuppressesFlows: false)];

        var section = await CheckAsync();

        Entries(section["gaps"]).Select(gap => $"{gap["code"]} {gap["table"]} {gap["writer"]}").Should().Equal(isGap ? [$"flows_not_suppressed sprk_matter {Writer}"] : []);
    }

    [Fact]
    public async Task ADispositionForAnItemThatIsNotThere_IsShown_AndIsNoGap()
    {
        var gone = Guid.NewGuid();
        _items[gone] = new(new string('a', 64), false, "Harmless.", null, null);

        var section = await CheckAsync();

        State(section).Should().Be("passed");
        section["notFound"]!["entries"]!.AsArray().Select(id => id!.GetValue<string>()).Should().Equal(gone.ToString());
    }

    [Theory]
    [InlineData(PrivilegeDepth.Deep, false)]
    [InlineData(PrivilegeDepth.Global, true)]
    [InlineData(null, false)]
    public async Task WithoutTheRightToSeeEveryProcess_NothingIsSaidOfThem(PrivilegeDepth? depth, bool isFiltered)
    {
        _dataverse.UserPrivileges = (_, _) => depth is { } held ? [new HeldPrivilege(ReadWorkflows, held, isFiltered, User)] : [];

        var section = await CheckAsync();

        State(section).Should().Be("could not be checked");
        Entries(section["unread"]).Should().ContainSingle().Which["what"]!.GetValue<string>().Should().Be("the workflows and cloud flows");
        _asked.Should().NotContain(query => query.EntityName == "workflow", "part of the table would read like the whole of it");
    }

    [Fact]
    public async Task NoStepAtAll_IsNotChecked()
    {
        _steps.Clear();

        var section = await CheckAsync();

        State(section).Should().Be("could not be checked");
        section["microsoftSteps"].Should().BeNull();
    }

    [Fact]
    public async Task AGapBesideAFailedRead_IsStillListed()
    {
        _workflows.Add(Workflow("Classic", 0));
        _steps.Clear();

        var section = await CheckAsync();

        State(section).Should().Be("could not be checked");
        Codes(section).Should().Equal("no_disposition");
    }

    [Fact]
    public async Task OnlyDescriptiveColumnsOfAProcessAreRead_AndOnlyActiveItems()
    {
        await CheckAsync();

        var workflows = _asked.Single(query => query.EntityName == "workflow");
        workflows.ColumnSet.AllColumns.Should().BeFalse();
        workflows.ColumnSet.Columns.Should().Equal(AutomationCheck.WorkflowColumns).And.Equal(
            "name", "category", "primaryentity", "scope", "mode", "statecode", "triggeroncreate", "triggeronupdateattributelist", "processtriggerscope", "modifiedon");
        workflows.ColumnSet.Columns.Should().NotContain(
            ["clientdata", "xaml", "uidata", "inputparameters", "outputs", "inputs", "definition", "connectionreferences", "metadata", "schemaversion", "dependencies", "clientdataiscompressed", "description"]);
        workflows.LinkEntities.Should().BeEmpty();
        workflows.Criteria.Conditions.Select(condition => $"{condition.AttributeName} {condition.Values.Single()}").Should().Equal("type 1", "statecode 1");
        var steps = _asked.Single(query => query.EntityName == "sdkmessageprocessingstep");
        steps.Criteria.Conditions.Select(condition => $"{condition.AttributeName} {condition.Values.Single()}").Should().Equal("statecode 0");
        steps.LinkEntities.Single(link => link.LinkToEntityName == "sdkmessage").LinkCriteria.Conditions.Single().Values
            .Should().Equal("Create", "CreateMultiple", "Update", "UpdateMultiple");
        steps.LinkEntities.Where(link => link.LinkToEntityName != "sdkmessage").Should().OnlyContain(link => link.JoinOperator == JoinOperator.LeftOuter);
    }

    [Fact]
    public async Task ACancelledRunEnds()
    {
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        _dataverse.Reads = _ => throw new OperationCanceledException(cancelled.Token);

        await FluentActions.Awaiting(() => CheckAsync(cancelled.Token)).Should().ThrowAsync<OperationCanceledException>();
    }
}
