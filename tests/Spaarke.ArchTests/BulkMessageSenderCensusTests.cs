using System.Collections.Frozen;
using System.Text.RegularExpressions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Bulk;
using Spaarke.Dataverse.Invariants;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-data-onboarding-r1 (uac-r2 merge condition 1, task 015 slice 4b condition 5): every member of <c>src/server</c> that sends a
/// Dataverse bulk message is listed here with its tables, and a bulk write of an onboarding R1 table (<see cref="R1Tables"/>) is sent by
/// <see cref="BulkRecordWriter"/> only, which runs the invariant registry on the rows first (<see cref="BulkRecordWriterSendGuardTests"/>
/// proves that half).
/// </summary>
/// <remarks>
/// <para><b>What is read.</b> The compiled code of every production project under <c>src/server</c>
/// (<see cref="RouteAuthorizationGuardTests.ServerProductionAssemblies"/>, which fails closed on one that is not built), through
/// <see cref="IlCallScan.FileUses"/>. A member sends a bulk message when it calls a wrapper (<see cref="Wrapper"/>, on any receiver),
/// touches an SDK request of <c>CreateMultiple</c>, <c>UpdateMultiple</c>, <c>UpsertMultiple</c> or <c>ExecuteMultiple</c>, builds an
/// <c>OrganizationRequest</c> by one of those names, or holds the name as a Web API action. A lambda, a local function and a state machine
/// count as the member they are written in.</para>
/// <para><b>The list is exact.</b> A member that is not listed fails, with a listed one whose messages changed or that sends none any
/// more. Each kind has its own rule (<see cref="Problems"/>): a transport is itself found by its callers' scan, a read batch holds no
/// create or update, a writer of other tables names them and none is an R1 table, and only <see cref="BulkRecordWriter"/> may be listed as
/// running the registry.</para>
/// <para><b>Known limits.</b> The tables of a writer are what its reviewer listed: the scan sees that a member sends, not the table of a
/// value. A message name built at run time, a message name read from a static field, and a send by reflection are not seen. Out of scope,
/// because they are other messages: an all-or-nothing <c>ExecuteTransaction</c> (<c>ExecuteTransactionAsync</c>, <c>BulkUpdateAsync</c>,
/// <c>BulkUpdateIfRowVersionsMatchAsync</c>), a Web API <c>$batch</c>, and one-row writes.</para>
/// <para><b>Component justification (CLAUDE.md §11).</b> Existing: <see cref="BulkRecordWriterSendGuardTests"/> reads the writer's one file.
/// Extension: its rules are that file's shapes; who else sends is a question about every assembly. Cost of doing nothing: a second bulk
/// sender could write an R1 table with no registered check run. Enforced by: this ArchTest (CI and the Stop hook).</para>
/// </remarks>
public class BulkMessageSenderCensusTests
{
    /// <summary>The seven onboarding R1 tables.</summary>
    private static readonly FrozenSet<string> R1Tables = new[]
    {
        "sprk_organization", "contact", "sprk_matter", "sprk_project", "sprk_event", "sprk_communication", "sprk_document",
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>What a listed member does with the message.</summary>
    internal enum SenderKind
    {
        /// <summary>The Dataverse client's own wrapper, or its request builder: it sends the rows its caller hands it.</summary>
        Transport,

        /// <summary>A batch of reads.</summary>
        ReadsOnly,

        /// <summary>A writer that runs the invariant registry on the rows before it sends them.</summary>
        RunsTheRegistry,

        /// <summary>A writer of the named tables, none of them an R1 table.</summary>
        WritesOtherTables,
    }

    /// <summary>One listed member: "Namespace.Type.Member", the messages it sends, the tables and the reason it may.</summary>
    internal sealed record Sender(string Member, string[] Messages, SenderKind Kind, string[] Tables, string Reason);

    private const string Client = "Spaarke.Dataverse.DataverseServiceClientImpl";
    private const string Writer = "Spaarke.Dataverse.Bulk.BulkRecordWriter";
    private const string Create = "CreateMultiple";
    private const string Upsert = "UpsertMultiple";
    private const string Execute = "ExecuteMultiple";

    private static readonly Sender[] Census =
    [
        new($"{Client}.CreateMultipleAsync", [Create], SenderKind.Transport, [], "The client's CreateMultiple; its callers are listed."),
        new($"{Client}.BuildCreateMultipleRequest", [Create], SenderKind.Transport, [], "Builds the CreateMultiple request for CreateMultipleAsync."),
        new($"{Client}.UpsertMultipleAsync", [Upsert], SenderKind.Transport, [], "The client's UpsertMultiple; its callers are listed (none)."),
        new($"{Client}.BuildUpsertMultipleRequest", [Upsert], SenderKind.Transport, [], "Builds the UpsertMultiple request for UpsertMultipleAsync."),
        new($"{Client}.ExecuteMultipleContinueOnErrorAsync", [Execute], SenderKind.Transport, [], "The client's continue-on-error ExecuteMultiple; its callers are listed."),
        new($"{Client}.BuildExecuteMultipleContinueOnErrorRequest", [Execute], SenderKind.Transport, [], "Builds the ExecuteMultiple request for ExecuteMultipleContinueOnErrorAsync."),
        new($"{Client}.BatchQueryKpiAssessmentsAsync", [Execute], SenderKind.ReadsOnly, ["sprk_kpiassessment"], "One RetrieveMultiple per performance area."),
        new($"{Writer}.SendCreatesAsync", [Create], SenderKind.RunsTheRegistry, [.. R1Tables], "The onboarding load's creates, of the request's table."),
        new($"{Writer}.SendCreatesRowByRowAsync", [Execute], SenderKind.RunsTheRegistry, [.. R1Tables], "The same creates, one request per row, so that a bad row is named."),
        new($"{Writer}.SendUpdatesAsync", [Execute], SenderKind.RunsTheRegistry, [.. R1Tables], "The onboarding load's updates, each on the row version that was read."),
    ];

    /// <summary>The types whose every send follows the registry, each proven by its own guard.</summary>
    private static readonly FrozenSet<string> ProvenByTheSendGuard = new[] { Writer }.ToFrozenSet(StringComparer.Ordinal);

    /// <summary>A bulk wrapper of a Dataverse client or a builder of its request, by name, on any type.</summary>
    private static readonly Regex Wrapper = new(
        "^(?<message>(?:Create|Update|Upsert|Execute)Multiple)\\w*Async$|^Build(?<message>(?:Create|Update|Upsert|Execute)Multiple)\\w*Request$",
        RegexOptions.CultureInvariant);

    private static readonly Regex SdkRequest = new(
        @"^Microsoft\.Xrm\.Sdk\.Messages\.(?<message>(?:Create|Update|Upsert|Execute)Multiple)Request$", RegexOptions.CultureInvariant);

    /// <summary>A message by its bare name: a bulk send when the member also builds a request by name.</summary>
    private static readonly Regex MessageName = new("^(?<message>(?:Create|Update|Upsert|Execute)Multiple)$", RegexOptions.CultureInvariant);

    /// <summary>A Web API bulk action in a path.</summary>
    private static readonly Regex WebApiAction = new(
        @"(?:Microsoft\.Dynamics\.CRM\.|/)(?<message>(?:Create|Update|Upsert)Multiple)(?!\w)", RegexOptions.CultureInvariant);

    /// <summary>The name in a compiler-generated type or method (<c>&lt;SendAsync&gt;d__4</c>, <c>&lt;&lt;SendAsync&gt;b__0&gt;d</c>).</summary>
    private static readonly Regex GeneratedFrom = new("<(?<name>[^<>]+)>", RegexOptions.CultureInvariant);

    /// <summary>What the compiled code of one member does: the bulk messages it sends, and whether it touches a row write request.</summary>
    internal sealed record Site(string Member, string[] Messages, bool HoldsARowWrite);

    private static readonly Lazy<IReadOnlyList<Site>> ServerSites = new(() =>
        [.. RouteAuthorizationGuardTests.ServerProductionAssemblies().SelectMany(a => SitesIn(a.Path))]);

    /// <summary>Every member of the assembly at <paramref name="path"/> that sends a bulk message, in ordinal order.</summary>
    internal static IReadOnlyList<Site> SitesIn(string path)
    {
        var messages = new Dictionary<string, SortedSet<string>>(StringComparer.Ordinal);
        var rowWrites = new HashSet<string>(StringComparer.Ordinal);
        var byName = new HashSet<string>(StringComparer.Ordinal);
        void Add(string member, Match match)
        {
            if (!match.Success)
            {
                return;
            }

            if (!messages.TryGetValue(member, out var found))
            {
                messages[member] = found = new SortedSet<string>(StringComparer.Ordinal);
            }

            found.Add(match.Groups["message"].Value);
        }

        foreach (var use in IlCallScan.FileUses(path))
        {
            if (use.Target is not { } target)
            {
                continue;
            }

            var member = MemberOf(use.Method);
            Add(member, Wrapper.Match(target.Member));
            Add(member, SdkRequest.Match(target.Type));
            if (target.Type is "Microsoft.Xrm.Sdk.Messages.CreateRequest" or "Microsoft.Xrm.Sdk.Messages.UpdateRequest"
                or "Microsoft.Xrm.Sdk.Messages.UpsertRequest")
            {
                rowWrites.Add(member);
            }

            if (target is { Type: "Microsoft.Xrm.Sdk.OrganizationRequest", Member: ".ctor" or "set_RequestName" })
            {
                byName.Add(member);
            }
        }

        foreach (var load in IlCallScan.FileLoads(path).Where(l => l.OpCode == "ldstr"))
        {
            var member = MemberOf(load.Method);
            Add(member, WebApiAction.Match(load.Value));
            if (byName.Contains(member))
            {
                Add(member, MessageName.Match(load.Value));
            }
        }

        return [.. messages.OrderBy(m => m.Key, StringComparer.Ordinal).Select(m => new Site(m.Key, [.. m.Value], rowWrites.Contains(m.Key)))];
    }

    /// <summary>"Namespace.Type.Member" of a compiled "Type+Nested::Method": the outermost type, and the member a generated body was written in.</summary>
    private static string MemberOf(string method)
    {
        var separator = method.IndexOf("::", StringComparison.Ordinal);
        var type = method[..separator];
        var nested = type.IndexOf('+', StringComparison.Ordinal);
        var outermost = nested < 0 ? type : type[..nested];
        var generated = GeneratedFrom.Match(method, outermost.Length);
        return $"{outermost}.{(generated.Success ? generated.Groups["name"].Value : method[(separator + 2)..])}";
    }

    /// <summary>What is wrong between the members found and the list.</summary>
    internal static IReadOnlyList<string> Problems(IReadOnlyCollection<Site> sites, IReadOnlyCollection<Sender> census)
    {
        var problems = new List<string>();
        var listed = census.ToDictionary(s => s.Member, StringComparer.Ordinal);
        foreach (var site in sites)
        {
            if (!listed.TryGetValue(site.Member, out var sender))
            {
                problems.Add($"{site.Member} sends {string.Join(", ", site.Messages)} and is not listed");
            }
            else if (!site.Messages.SequenceEqual(sender.Messages.Order(StringComparer.Ordinal)))
            {
                problems.Add($"{site.Member} sends {string.Join(", ", site.Messages)}, listed with {string.Join(", ", sender.Messages)}");
            }
            else if (sender.Kind == SenderKind.ReadsOnly && (site.HoldsARowWrite || !site.Messages.SequenceEqual([Execute])))
            {
                problems.Add($"{site.Member} is listed as a batch of reads and sends a create or an update");
            }
        }

        foreach (var sender in census)
        {
            if (sites.All(s => s.Member != sender.Member))
            {
                problems.Add($"{sender.Member} is listed and sends no bulk message");
            }

            if (string.IsNullOrWhiteSpace(sender.Reason))
            {
                problems.Add($"{sender.Member} is listed without a reason");
            }

            var r1 = sender.Tables.Where(R1Tables.Contains).ToList();
            problems.AddRange(sender.Kind switch
            {
                SenderKind.Transport when !Wrapper.IsMatch(sender.Member[(sender.Member.LastIndexOf('.') + 1)..]) =>
                    [$"{sender.Member} is listed as a transport under a name this scan does not find its callers by"],
                SenderKind.RunsTheRegistry when !ProvenByTheSendGuard.Contains(sender.Member[..sender.Member.LastIndexOf('.')]) =>
                    [$"{sender.Member} is listed as running the registry, and no send guard proves it"],
                SenderKind.WritesOtherTables when sender.Tables.Length == 0 => [$"{sender.Member} is listed as a writer without its tables"],
                SenderKind.WritesOtherTables when r1.Count > 0 =>
                    [$"{sender.Member} writes {string.Join(", ", r1)}, an onboarding R1 table, without the invariant registry"],
                _ => Array.Empty<string>(),
            });
        }

        return problems;
    }

    [Fact(DisplayName = "Merge condition 1: every sender of a Dataverse bulk message is listed, and only the registry-checked writer writes an R1 table")]
    public void EveryBulkMessageSender_IsListed()
    {
        var problems = Problems(ServerSites.Value, Census);

        Assert.True(problems.Count == 0,
            "A bulk write of an onboarding R1 table goes through BulkRecordWriter, which runs the invariant registry first (uac-r2). List any other "
            + "sender of CreateMultiple, UpdateMultiple, UpsertMultiple or ExecuteMultiple with its tables and its reason:\n" + string.Join("\n", problems));
    }

    [Fact(DisplayName = "Merge condition 1: the scan reads the BFF, the onboarding job and the shared Dataverse library, and the R1 tables are the registry's and the organisation")]
    public void TheScan_ReadsEveryHost_AndKnowsTheTables()
    {
        var assemblies = RouteAuthorizationGuardTests.ServerProductionAssemblies().Select(a => a.Assembly).ToList();
        Assert.Subset(assemblies.ToHashSet(StringComparer.Ordinal), new HashSet<string>(["Sprk.Bff.Api", "Sprk.Onboarding.Job", "Spaarke.Dataverse"]));

        Assert.Equal(
            RecordColumnSets.R1TableColumnPolicies.Keys.Append("sprk_organization").Order(StringComparer.Ordinal),
            R1Tables.Order(StringComparer.Ordinal));
        Assert.Equal(Writer, typeof(BulkRecordWriter).FullName);
        Assert.Equal(Client, typeof(DataverseServiceClientImpl).FullName);
    }

    [Theory(DisplayName = "Merge condition 1 control (must fire): each way to send a bulk message is found in the member it is written in")]
    [InlineData(nameof(BulkSenderFixture.ThroughTheWrapper), "CreateMultiple")]
    [InlineData(nameof(BulkSenderFixture.InAnAsyncLambda), "UpsertMultiple")]
    [InlineData(nameof(BulkSenderFixture.InALocalFunction), "ExecuteMultiple")]
    [InlineData(nameof(BulkSenderFixture.AsAMethodGroup), "CreateMultiple")]
    [InlineData(nameof(BulkSenderFixture.BuildsTheSdkRequest), "UpdateMultiple")]
    [InlineData(nameof(BulkSenderFixture.BatchOfUpdates), "ExecuteMultiple")]
    [InlineData(nameof(BulkSenderFixture.ByMessageName), "UpsertMultiple")]
    [InlineData(nameof(BulkSenderFixture.ByWebApiAction), "CreateMultiple")]
    public void Control_ASend_IsFoundAndNotListed(string member, string message)
    {
        var site = Assert.Single(FixtureSites(), s => s.Member == $"{typeof(BulkSenderFixture).FullName}.{member}");

        Assert.Equal(message, Assert.Single(site.Messages));
        Assert.Contains(Problems([site], []), p => p.Contains(member, StringComparison.Ordinal) && p.EndsWith("is not listed", StringComparison.Ordinal));
    }

    [Fact(DisplayName = "Merge condition 1 control (must not fire): a read, a one-row write, a transaction, a metric and a name in a text send no bulk message")]
    public void Control_AnotherCall_IsNotFound() =>
        Assert.DoesNotContain(FixtureSites(), s => s.Member.StartsWith(typeof(NotABulkSenderFixture).FullName!, StringComparison.Ordinal));

    [Fact(DisplayName = "Merge condition 1 control: each wrong list entry is reported, and a writer of other tables listed with them is not")]
    public void Control_TheListsOwnRules()
    {
        const string member = "Some.Type.Send";
        var site = new Site(member, ["ExecuteMultiple"], HoldsARowWrite: true);
        var other = new Sender(member, ["ExecuteMultiple"], SenderKind.WritesOtherTables, ["sprk_kpiassessment"], "why");

        Assert.Empty(Problems([site], [other]));                                                                      // must not fire
        Assert.Empty(Problems([site with { HoldsARowWrite = false }], [other with { Kind = SenderKind.ReadsOnly }])); // must not fire

        foreach (var table in R1Tables)
        {
            Assert.Contains(Problems([site], [other with { Tables = ["sprk_kpiassessment", table.ToUpperInvariant()] }]),
                p => p.Contains("without the invariant registry", StringComparison.Ordinal));
        }

        Assert.Contains(Problems([site], [other with { Tables = [] }]), p => p.Contains("without its tables", StringComparison.Ordinal));
        Assert.Contains(Problems([site], [other with { Reason = " " }]), p => p.Contains("without a reason", StringComparison.Ordinal));
        Assert.Contains(Problems([site], [other with { Messages = ["CreateMultiple"] }]), p => p.Contains("listed with CreateMultiple", StringComparison.Ordinal));
        Assert.Contains(Problems([], [other]), p => p.Contains("sends no bulk message", StringComparison.Ordinal));
        Assert.Contains(Problems([site], [other with { Kind = SenderKind.ReadsOnly }]), p => p.Contains("a batch of reads", StringComparison.Ordinal));
        Assert.Contains(Problems([site], [other with { Kind = SenderKind.Transport }]), p => p.Contains("does not find its callers", StringComparison.Ordinal));
        Assert.Contains(Problems([site], [other with { Kind = SenderKind.RunsTheRegistry }]), p => p.Contains("no send guard proves it", StringComparison.Ordinal));
    }

    private static IReadOnlyList<Site> FixtureSites() => SitesIn(typeof(BulkSenderFixture).Assembly.Location);
}

/// <summary>Compiled must-fire fixtures for <see cref="BulkMessageSenderCensusTests"/>: one way to send a bulk message each. Never called.</summary>
internal static class BulkSenderFixture
{
    internal static Task ThroughTheWrapper(IGenericEntityService entities) => entities.CreateMultipleAsync([new Entity("sprk_matter")], suppressFlows: false);

    internal static Func<Task> InAnAsyncLambda(IGenericEntityService entities, List<Entity> rows) =>
        async () => await entities.UpsertMultipleAsync(rows);

    internal static Task InALocalFunction(IGenericEntityService entities, List<OrganizationRequest> requests)
    {
        return Send();
        async Task Send() => await entities.ExecuteMultipleContinueOnErrorAsync(requests);
    }

    internal static Func<IReadOnlyList<Entity>, bool, CancellationToken, Task<BulkMessageResult>> AsAMethodGroup(DataverseServiceClientImpl client) =>
        client.CreateMultipleAsync;

    internal static OrganizationRequest BuildsTheSdkRequest(EntityCollection rows) => new UpdateMultipleRequest { Targets = rows };

    internal static OrganizationRequest BatchOfUpdates(Entity row) =>
        new ExecuteMultipleRequest { Requests = [new UpdateRequest { Target = row }] };

    internal static OrganizationRequest ByMessageName(EntityCollection rows) => new("UpsertMultiple") { ["Targets"] = rows };

    internal static Task ByWebApiAction(HttpClient client, HttpContent rows) =>
        client.PostAsync("sprk_matters/Microsoft.Dynamics.CRM.CreateMultiple", rows);
}

/// <summary>Compiled must-not-fire fixtures for <see cref="BulkMessageSenderCensusTests"/>. Never called.</summary>
internal static class NotABulkSenderFixture
{
    internal static Task Reads(IGenericEntityService entities) => entities.RetrieveMultipleAsync(new Microsoft.Xrm.Sdk.Query.QueryExpression("contact"));

    internal static Task WritesOneRow(IGenericEntityService entities) => entities.CreateAsync(new Entity("sprk_kpiassessment"));

    internal static Task SendsATransaction(IGenericEntityService entities, List<OrganizationRequest> requests) => entities.ExecuteTransactionAsync(requests);

    internal static void CountsASend(SendCounter counter) => counter.ExecuteMultipleRequest();

    internal static string NamesItInAText() => "CreateMultiple is not supported; " + nameof(IGenericEntityService.CreateMultipleAsync);

    internal static OrganizationRequest AnotherMessageByName() => new("WhoAmI");

    internal sealed class SendCounter
    {
        internal int Count { get; private set; }

        internal void ExecuteMultipleRequest() => Count++;
    }
}
