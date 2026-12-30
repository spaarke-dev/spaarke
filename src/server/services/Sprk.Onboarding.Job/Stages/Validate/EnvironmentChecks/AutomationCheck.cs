using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Onboarding;
using Sprk.Onboarding.Job.Mapping;
using Sprk.Onboarding.Job.Registry;

namespace Sprk.Onboarding.Job.Stages.Validate.EnvironmentChecks;

/// <summary>
/// The section <c>environment.automations</c>: what is switched on in the environment and starts when the batch's rows are written, and what
/// the mapping says of each. A plug-in step that is not Microsoft's, a classic workflow, a business rule and a process flow each need a
/// disposition for exactly the item as it is now, and so does an active process of a category this check does not know. All cloud flows
/// together may be suppressed.
/// </summary>
/// <remarks>
/// <para>It holds no batch back: an automation can change after the approval, so the load asks again and refuses on anything but
/// <see cref="EnvironmentFindings.Passed"/>.</para>
/// <para>Of a step's secure configuration and of its handler outside Dataverse the fingerprint holds the id.</para>
/// <para>Component justification (CLAUDE.md section 11): Existing: none reads the environment's automations. Extension: none. Cost of doing
/// nothing: an import sets off, once per row, something nobody looked at.</para>
/// </remarks>
internal sealed class AutomationCheck(IGenericEntityService dataverse, SdkColumnReadPermissionSource identity) : IValidationCheck
{
    /// <summary>The mapping says nothing of an item.</summary>
    public const string NoDisposition = "no_disposition";

    /// <summary>The item is not the one the mapping speaks of any more.</summary>
    public const string Changed = "changed";

    /// <summary>There are cloud flows, and the mapping does not say that they are suppressed.</summary>
    public const string CloudFlowsOpen = "cloud_flows_open";

    /// <summary>A writer of a table of the batch starts cloud flows. It counts whatever the mapping says and with no flow listed, because the
    /// list has <see cref="FlowsOfSolutions"/> only.</summary>
    public const string FlowsNotSuppressed = "flows_not_suppressed";

    /// <summary>What the section says of the table of a cloud flow: its trigger cannot be read.</summary>
    public const string TableNotRead = "which table starts it: not read";

    /// <summary>What the section says of the flows it lists.</summary>
    public const string FlowsOfSolutions = "flows of solutions; others are not in this table";

    /// <summary>What the section says of the duplicate rules when they cannot be read whole.</summary>
    public const string NotRead = "not read";

    /// <summary>What the section says of the table of a step that runs for every table.</summary>
    public const string EveryTable = "every table";

    /// <summary>The only columns read of the table <c>workflow</c>: descriptive ones.</summary>
    public static readonly IReadOnlyList<string> WorkflowColumns =
    [
        "name", "category", "primaryentity", "scope", "mode", "statecode", "triggeroncreate", "triggeronupdateattributelist", "processtriggerscope", "modifiedon",
    ];

    private const string MicrosoftToken = "31bf3856ad364e35";
    private const string StepTable = "sdkmessageprocessingstep";
    private const string WorkflowTable = "workflow";
    private const string StateColumn = "statecode";
    private const string NameColumn = "name";
    private static readonly string[] Messages = ["Create", "CreateMultiple", "Update", "UpdateMultiple"];

    /// <summary>What writes a batch's rows.</summary>
    internal IReadOnlyList<LoadWriter> Writers { get; init; } = LoadWriters.All;

    public string SectionName => RequiredChecks.EnvironmentAutomations;

    public async Task<ValidationCheckResult> CheckAsync(ValidationContext context, Func<RowFinding, ValueTask> report, CancellationToken ct)
    {
        var findings = new EnvironmentFindings();
        string[] tables = [.. context.Definition.Entities.Select(entity => entity.Table).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];
        var steps = await findings.AskAsync("the plug-in steps", () => StepsAsync(tables, ct), ct).ConfigureAwait(false);
        var workflows = await findings.AskAsync("the workflows and cloud flows", () => WorkflowsAsync(ct), ct).ConfigureAwait(false);

        List<Item> items = [.. steps?.Items ?? [], .. workflows?.Where(workflow => StartsFor(workflow, tables)).Select(ItemOf) ?? []];
        var said = context.Definition.Automations.Items;
        var flows = CloudFlows(workflows ?? [], context.Definition.Automations.SuppressesCloudFlows, tables, findings);
        var duplicateRules = await DuplicateRulesAsync(tables, ct).ConfigureAwait(false);
        var facts = new JsonObject();
        foreach (var table in tables)
        {
            var columns = await findings.AskAsync($"the columns of {table}", () => dataverse.GetColumnMetadataAsync(table, ct), ct).ConfigureAwait(false);
            var audit = await findings.AskAsync($"the audit setting of {table}", () => dataverse.GetTableAuditMetadataAsync(table, ct), ct).ConfigureAwait(false);
            facts[table] = FactsOf(columns?.Values ?? [], audit, duplicateRules?[table]);
        }

        // Listing the items judges them, so it comes before the state is told. They stand by id and not in a list, which would stop at a number.
        var listed = new JsonObject(items.OrderBy(item => item.Kind, StringComparer.Ordinal).ThenBy(item => item.Name, StringComparer.Ordinal).ThenBy(item => item.Id)
            .Select(item => KeyValuePair.Create(item.Id.ToString(), (JsonNode?)Judged(item))));
        return new ValidationCheckResult(
            findings.ToJson(
                ("items", listed),
                ("cloudFlows", flows),
                ("microsoftSteps", steps?.Microsoft),
                ("notFound", Listed(said.Keys.Except(items.Select(item => item.Id)).Order(), id => id.ToString())),
                ("tables", facts)),
            findings.State != EnvironmentFindings.Passed);

        JsonNode Judged(Item item)
        {
            var disposition = said.GetValueOrDefault(item.Id);
            if (disposition?.Fingerprint != item.Fingerprint)
            {
                findings.Gap(disposition is null ? NoDisposition : Changed, ("kind", item.Kind), ("id", item.Id.ToString()), ("name", item.Name));
            }

            return new JsonObject
            {
                ["kind"] = item.Kind,
                [NameColumn] = item.Name,
                ["table"] = item.Table,
                ["starts"] = item.Starts,
                ["fingerprint"] = item.Fingerprint,
                ["disposition"] = disposition is null ? null : disposition.IsDeferred ? "deferred" : "harmless",
                ["reason"] = disposition?.Reason,
                ["later"] = disposition?.Later,
                ["step"] = disposition?.Step,
            };
        }
    }

    private JsonObject CloudFlows(List<Entity> workflows, bool areSuppressed, string[] tables, EnvironmentFindings findings)
    {
        List<Entity> flows = [.. workflows.Where(workflow => KindOf(workflow) == Kind.CloudFlow)];
        if (flows.Count > 0 && !areSuppressed)
        {
            findings.Gap(CloudFlowsOpen, ("flows", flows.Count.ToString(CultureInfo.InvariantCulture)));
        }

        foreach (var (table, writer) in tables.SelectMany(table => LoadWriters.ThatStartFlows(Writers, table).Select(writer => (table, writer))))
        {
            findings.Gap(FlowsNotSuppressed, ("table", table), ("writer", writer.Writer));
        }

        return new JsonObject
        {
            ["disposition"] = areSuppressed ? "suppressed" : null,
            ["listed"] = FlowsOfSolutions,
            ["total"] = flows.Count,
            ["flows"] = new JsonObject(flows.OrderBy(NameOf, StringComparer.Ordinal).ThenBy(flow => flow.Id)
                .Select(flow => KeyValuePair.Create(flow.Id.ToString(), (JsonNode?)new JsonObject { [NameColumn] = NameOf(flow), ["table"] = TableNotRead }))),
        };
    }

    /// <summary>The steps that run when one of <paramref name="tables"/> is written: the number of Microsoft's, and the others. All tables are
    /// read and filtered here, because Dataverse filters this column by a number that differs per environment.</summary>
    private async Task<Steps> StepsAsync(string[] tables, CancellationToken ct)
    {
        var query = new QueryExpression(StepTable)
        {
            ColumnSet = new ColumnSet(
                NameColumn, "mode", "stage", "rank", StateColumn, "filteringattributes", "configuration", "impersonatinguserid", "sdkmessageprocessingstepsecureconfigid", "eventhandler"),
        };
        query.Criteria.AddCondition(StateColumn, ConditionOperator.Equal, 0);
        var message = query.AddLink("sdkmessage", "sdkmessageid", "sdkmessageid");
        message.EntityAlias = "m";
        message.Columns = new ColumnSet(NameColumn);
        message.LinkCriteria.AddCondition(NameColumn, ConditionOperator.In, [.. Messages]);
        var filter = query.AddLink("sdkmessagefilter", "sdkmessagefilterid", "sdkmessagefilterid", JoinOperator.LeftOuter);
        filter.EntityAlias = "f";
        filter.Columns = new ColumnSet("primaryobjecttypecode");
        var type = query.AddLink("plugintype", "eventhandler", "plugintypeid", JoinOperator.LeftOuter);
        type.EntityAlias = "p";
        type.Columns = new ColumnSet("typename", "assemblyname", "publickeytoken", "version", "ismanaged");

        var (any, microsoft, items) = (false, 0, new List<Item>());
        await foreach (var step in WholeAnswer.ReadAsync(dataverse, query, ct).ConfigureAwait(false))
        {
            any = true;
            var table = TextOf(step, "f.primaryobjecttypecode") is { Length: > 0 } one && one != "none" ? one : EveryTable;
            if (table != EveryTable && !tables.Contains(table))
            {
                continue;
            }

            if (IsMicrosofts(step))
            {
                microsoft++;
                continue;
            }

            items.Add(new Item(Kind.Step, step.Id, NameOf(step), table, TextOf(step, "m.name"), Fingerprint(
                Kind.Step, TextOf(step, "m.name"), table, TextOf(step, "mode"), TextOf(step, "stage"), TextOf(step, "rank"), TextOf(step, StateColumn),
                TextOf(step, "filteringattributes"), TextOf(step, "configuration"), TextOf(step, "impersonatinguserid"), TextOf(step, "sdkmessageprocessingstepsecureconfigid"),
                TextOf(step, "eventhandler"), TextOf(step, "p.typename"), TextOf(step, "p.assemblyname"), TextOf(step, "p.version"))));
        }

        return any ? new Steps(microsoft, items) : throw new InvalidDataException("No step is shown, and the platform has some.");
    }

    /// <summary>Whether a step runs Microsoft's own code: the name, the key and the managed state of its assembly all say so. A step whose code
    /// is not shown, or lies outside Dataverse, is not Microsoft's.</summary>
    private static bool IsMicrosofts(Entity step) =>
        TextOf(step, "p.assemblyname").StartsWith("Microsoft.", StringComparison.Ordinal)
        && string.Equals(TextOf(step, "p.publickeytoken"), MicrosoftToken, StringComparison.OrdinalIgnoreCase)
        && ValueOf(step, "p.ismanaged") is true;

    /// <summary>Every active process. A user sees only part of the table without an error, so the right to see it whole is proven first.</summary>
    private async Task<List<Entity>> WorkflowsAsync(CancellationToken ct)
    {
        if (!await SeesWholeAsync(WorkflowTable, ct).ConfigureAwait(false))
        {
            throw new UnauthorizedAccessException("The identity does not see every process.");
        }

        var query = new QueryExpression(WorkflowTable) { ColumnSet = new ColumnSet([.. WorkflowColumns]) };
        query.Criteria.AddCondition("type", ConditionOperator.Equal, 1); // the definition, not its running copy
        query.Criteria.AddCondition(StateColumn, ConditionOperator.Equal, 1);
        var found = new List<Entity>();
        await foreach (var workflow in WholeAnswer.ReadAsync(dataverse, query, ct).ConfigureAwait(false))
        {
            found.Add(workflow);
        }

        return found;
    }

    private async Task<bool> SeesWholeAsync(string table, CancellationToken ct)
    {
        var me = await identity.ReadOwnUserIdAsync(ct).ConfigureAwait(false) ?? throw new InvalidDataException("No user.");
        var read = (await dataverse.GetTablePrivilegesAsync(table, ct).ConfigureAwait(false)).First(privilege => privilege.Right == "Read");
        var held = await dataverse.GetHeldPrivilegesAsync(me, [read.Name], ct).ConfigureAwait(false);
        return RoleCheck.SeesAll(held.Where(line => line.Id == read.Id));
    }

    /// <summary>The published duplicate rules by table, or null when they cannot be read whole. They are a fact without a disposition, and the
    /// planned role has no right to read them, so the section then says "not read" and is no less checked.</summary>
    private async Task<ILookup<string, string>?> DuplicateRulesAsync(string[] tables, CancellationToken ct)
    {
        const string Rules = "duplicaterule";
        const string BaseTable = "baseentityname";
        try
        {
            if (!await SeesWholeAsync(Rules, ct).ConfigureAwait(false))
            {
                return null;
            }

            var query = new QueryExpression(Rules) { ColumnSet = new ColumnSet(NameColumn, BaseTable) };
            query.Criteria.AddCondition(StateColumn, ConditionOperator.Equal, 1);
            var found = new List<Entity>();
            await foreach (var rule in WholeAnswer.ReadAsync(dataverse, query, ct).ConfigureAwait(false))
            {
                found.Add(rule);
            }

            return found.Where(rule => tables.Contains(TextOf(rule, BaseTable))).ToLookup(rule => TextOf(rule, BaseTable), NameOf, StringComparer.Ordinal);
        }
        catch (Exception ex) when (!(ex is OperationCanceledException && ct.IsCancellationRequested))
        {
            return null;
        }
    }

    /// <summary>Whether a process other than a cloud flow starts by itself when a row of one of <paramref name="tables"/> is written. Of an
    /// unknown category nothing is known, so it counts for every table.</summary>
    private static bool StartsFor(Entity workflow, string[] tables) =>
        KindOf(workflow) == Kind.Unknown || tables.Contains(TextOf(workflow, "primaryentity")) && KindOf(workflow) switch
        {
            Kind.Workflow => ValueOf(workflow, "triggeroncreate") is true || TextOf(workflow, "triggeronupdateattributelist").Length > 0,
            Kind.BusinessRule => TextOf(workflow, "processtriggerscope") != "1", // 1: on one form only
            Kind.ProcessFlow => true,
            _ => false,
        };

    private static Item ItemOf(Entity workflow)
    {
        var (kind, table) = (KindOf(workflow)!, TextOf(workflow, "primaryentity"));
        string[] starts = [.. ValueOf(workflow, "triggeroncreate") is true ? ["Create"] : Array.Empty<string>(), .. TextOf(workflow, "triggeronupdateattributelist").Length > 0 ? ["Update"] : Array.Empty<string>()];
        return new Item(kind, workflow.Id, NameOf(workflow), table, string.Join(", ", starts), Fingerprint(
            kind, table, TextOf(workflow, StateColumn), TextOf(workflow, "scope"), TextOf(workflow, "mode"), TextOf(workflow, "triggeroncreate"),
            TextOf(workflow, "triggeronupdateattributelist"), TextOf(workflow, "processtriggerscope"), TextOf(workflow, "modifiedon")));
    }

    /// <summary>What a process is, or null for one that only a person or another process starts.</summary>
    private static string? KindOf(Entity workflow) => TextOf(workflow, "category") switch
    {
        "0" => Kind.Workflow,
        "2" => Kind.BusinessRule,
        "4" => Kind.ProcessFlow,
        "5" => Kind.CloudFlow,
        "1" or "3" or "6" => null, // a dialog, an action, a desktop flow
        _ => Kind.Unknown,
    };

    /// <summary>What Dataverse does by itself with a table's rows: facts, which nobody has to answer for.</summary>
    private static JsonObject FactsOf(IEnumerable<ColumnMetadata> columns, TableAuditMetadata? audit, IEnumerable<string>? duplicateRules)
    {
        var all = columns.OrderBy(column => column.LogicalName, StringComparer.Ordinal).ToList();
        return new JsonObject
        {
            ["audit"] = audit?.IsAuditEnabled,
            ["auditedColumns"] = all.Count(column => column.IsAuditEnabled is true),
            ["calculated"] = Listed(all.Where(column => column.SourceType == ColumnMetadata.Calculated), column => column.LogicalName),
            ["rollup"] = Listed(all.Where(column => column.SourceType == ColumnMetadata.Rollup), column => column.LogicalName),
            ["duplicateRules"] = duplicateRules is null ? NotRead : Listed(duplicateRules.Order(StringComparer.Ordinal), name => name),
        };
    }

    private static JsonObject Listed<T>(IEnumerable<T> entries, Func<T, JsonNode?> entry)
    {
        var list = new ReportList();
        foreach (var one in entries)
        {
            list.Add(entry(one));
        }

        return list.ToJson();
    }

    /// <summary>The hash of the facts in their order. A user stands in it, and only in it.</summary>
    private static string Fingerprint(params string[] facts) =>
        Convert.ToHexStringLower(SHA256.HashData(CanonicalJson.Write(new JsonArray([.. facts.Select(fact => JsonValue.Create(fact))]))));

    private static string NameOf(Entity row) => TextOf(row, NameColumn);

    private static object? ValueOf(Entity row, string column) => row.GetAttributeValue<object>(column) is AliasedValue aliased ? aliased.Value : row.GetAttributeValue<object>(column);

    private static string TextOf(Entity row, string column) => ValueOf(row, column) switch
    {
        null => string.Empty,
        string text => text,
        OptionSetValue choice => choice.Value.ToString(CultureInfo.InvariantCulture),
        EntityReference reference => $"{reference.LogicalName}:{reference.Id}",
        DateTime time => time.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture),
        var other => Convert.ToString(other, CultureInfo.InvariantCulture) ?? string.Empty,
    };

    private static class Kind
    {
        public const string Step = "step";
        public const string Workflow = "workflow";
        public const string BusinessRule = "businessRule";
        public const string ProcessFlow = "processFlow";
        public const string CloudFlow = "cloudFlow";
        public const string Unknown = "unknownProcess";
    }

    private sealed record Item(string Kind, Guid Id, string Name, string Table, string Starts, string Fingerprint);

    private sealed record Steps(int Microsoft, List<Item> Items);
}
