using System.Collections.Frozen;
using System.Text.RegularExpressions;
using Spaarke.Dataverse.Onboarding;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-data-onboarding-r1 task 034 (slice 9): who writes to Dataverse in an import, and that the writers of loaded rows start no cloud
/// flow when <see cref="LoadWriters"/> says so. A mapping's "suppressed" rests on this list.
/// </summary>
/// <remarks>
/// <para>Read from the compiled code: the whole job, and in the server's other assemblies every namespace with "Onboarding" in it and the
/// bulk writer's. A type there that calls a write of a Dataverse client is a line of <see cref="LoadWriters.All"/> or of
/// <see cref="Bookkeeping"/>; there is no third kind.</para>
/// <para><b>Known limits.</b> A pass written in another namespace is not seen, nor is a write by reflection or by a client of its own. The
/// tasks of such passes carry the rule instead (import-staging-plan D1; tasks 037, 061 and 062).</para>
/// <para><b>Component justification (CLAUDE.md section 11).</b> Existing: <see cref="BulkMessageSenderCensusTests"/> lists who sends bulk
/// messages. Extension: a second pass may write one row at a time, which that census does not count. Cost of doing nothing: a new pass starts
/// a flow per row under a mapping that says none starts.</para>
/// </remarks>
public class LoadWriterCensusTests
{
    private const string Shared = "Spaarke.Dataverse.Onboarding.";

    /// <summary>The types that write the import's own records, never a loaded row.</summary>
    private static readonly FrozenSet<string> Bookkeeping = new[]
    {
        Shared + "ImportBatchStore",
        Shared + "ImportBatchStageRuns",
        Shared + "ImportBatchSignalClaim",
        "Sprk.Bff.Api.Services.Onboarding.OnboardingBatchCreateService", // the batch
        "Sprk.Bff.Api.Services.Onboarding.OnboardingStageRunCreator", // a stage run
    }.ToFrozenSet(StringComparer.Ordinal);

    /// <summary>The suppressing writers whose every send a rule of this class reads.</summary>
    private static readonly IReadOnlyDictionary<string, string> Proven = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["Spaarke.Dataverse.Bulk.BulkRecordWriter"] = "BulkRecordWriter.cs",
    };

    private static readonly Regex Write = new(
        "^(?:Create|Update|Upsert|BulkUpdate|Associate|ExecuteTransaction|(?:Create|Update|Upsert|Execute)Multiple)\\w*(?:Async)?$|^Execute(?:Async)?$|^(?:Post|Patch|Put)\\w*Async$|^SendAsync$",
        RegexOptions.CultureInvariant);

    private static bool IsAClient(IlCallScan.FileMemberRef target) =>
        target.Type is "Spaarke.Dataverse.IGenericEntityService" or "Spaarke.Dataverse.DataverseServiceClientImpl" or "Microsoft.Xrm.Sdk.IOrganizationService"
        || Regex.IsMatch(target.Type, @"^Spaarke\.Dataverse\.I\w*DataverseService$", RegexOptions.CultureInvariant)
        || target.Type.StartsWith("Microsoft.PowerPlatform.Dataverse.Client.", StringComparison.Ordinal);

    private static bool IsOfAnImport(string assembly, string type) =>
        assembly == "Sprk.Onboarding.Job" || type.Contains("Onboarding", StringComparison.Ordinal) || type.StartsWith("Spaarke.Dataverse.Bulk.", StringComparison.Ordinal);

    /// <summary>The types that call a write, by the outermost type's full name, with the calls.</summary>
    private static SortedDictionary<string, SortedSet<string>> WritersIn(string assembly, IEnumerable<IlCallScan.FileUse> uses)
    {
        var found = new SortedDictionary<string, SortedSet<string>>(StringComparer.Ordinal);
        foreach (var use in uses)
        {
            var type = use.Method[..use.Method.IndexOf("::", StringComparison.Ordinal)].Split('+')[0];
            if (use.Target is { } target && IsAClient(target) && Write.IsMatch(target.Member) && IsOfAnImport(assembly, type))
            {
                (found.TryGetValue(type, out var calls) ? calls : found[type] = new SortedSet<string>(StringComparer.Ordinal)).Add(target.Member);
            }
        }

        return found;
    }

    [Fact(DisplayName = "Task 034: every type of the import that writes to Dataverse is a listed load writer or keeps the import's own records")]
    public void EveryWriterOfAnImport_IsListed()
    {
        var assemblies = RouteAuthorizationGuardTests.ServerProductionAssemblies();
        var found = assemblies.SelectMany(a => WritersIn(a.Assembly, IlCallScan.FileUses(a.Path))).ToDictionary(w => w.Key, w => string.Join(", ", w.Value), StringComparer.Ordinal);
        var listed = LoadWriters.All.Select(w => w.Writer).Concat(Bookkeeping).ToList();

        Assert.Contains(assemblies, a => a.Assembly == "Sprk.Onboarding.Job");
        Assert.True(found.Keys.Order(StringComparer.Ordinal).SequenceEqual(listed.Order(StringComparer.Ordinal)),
            "A new writer of an import is a line of LoadWriters.All (it writes loaded rows, and says whether it suppresses cloud flows) or of Bookkeeping. "
            + "Found:\n  " + string.Join("\n  ", found.Select(w => $"{w.Key}: {w.Value}")) + "\nListed:\n  " + string.Join("\n  ", listed));
    }

    [Fact(DisplayName = "Task 034: a load writer listed as suppressing cloud flows does so on every write it sends")]
    public void ASuppressingWriter_SuppressesOnEverySend()
    {
        foreach (var writer in LoadWriters.All.Where(w => w.SuppressesFlows))
        {
            Assert.True(Proven.TryGetValue(writer.Writer, out var file), $"{writer.Writer} is listed as suppressing cloud flows and no rule here reads its sends");
            var path = SourceScan.ServerSourceFiles().Single(f => Path.GetFileName(f) == file);
            Assert.Empty(FlowProblems(SourceScan.CodeText(File.ReadAllLines(path))));
        }
    }

    private static readonly Regex RowRequest = new(@"(?<before>[\w(]*)\bnew\s+(?:[\w:.]+\.)?(?:Create|Update|Upsert)Request\b", RegexOptions.CultureInvariant);

    private static readonly Regex TargetTypedRequest = new(@"\b(?:Create|Update|Upsert)Request\s+\w+\s*=\s*new\s*\(", RegexOptions.CultureInvariant);

    private static readonly Regex BulkSend = new(@"\b(?<call>CreateMultipleAsync|UpsertMultipleAsync|UpdateMultipleAsync)\s*\((?<rest>[^;]*)", RegexOptions.CultureInvariant);

    private static readonly Regex OtherSend = new(
        @"\b_entities\s*\.\s*(?<call>(?!Retrieve|Get|CreateMultipleAsync\b|ExecuteMultipleContinueOnErrorAsync\b)\w+)\s*\(", RegexOptions.CultureInvariant);

    private static readonly Regex Suppressing = new(
        @"OrganizationRequest\s+WithoutFlows\s*\(\s*OrganizationRequest\s+request\s*\)\s*\{\s*request\.Parameters\s*\[\s*WriteRequestParameters\.SuppressFlows\s*\]\s*=\s*true\s*;\s*return\s+request\s*;\s*\}",
        RegexOptions.CultureInvariant);

    /// <summary>What sends a row in <paramref name="code"/> without the suppression.</summary>
    private static List<string> FlowProblems(string code)
    {
        List<string> problems =
        [
            .. RowRequest.Matches(code).Where(m => m.Groups["before"].Value != "WithoutFlows(").Select(m => $"a row request outside WithoutFlows( (line {SourceScan.LineOf(code, m.Index)})"),
            .. TargetTypedRequest.Matches(code).Select(m => $"a row request outside WithoutFlows( (line {SourceScan.LineOf(code, m.Index)})"),
            .. BulkSend.Matches(code).Where(m => !Regex.IsMatch(m.Groups["rest"].Value, @"\bsuppressFlows\s*:\s*true\b"))
                .Select(m => $"{m.Groups["call"].Value} without suppressFlows: true (line {SourceScan.LineOf(code, m.Index)})"),
            .. OtherSend.Matches(code).Select(m => $"{m.Groups["call"].Value} cannot carry the suppression (line {SourceScan.LineOf(code, m.Index)})"),
        ];
        if (!Suppressing.IsMatch(code))
        {
            problems.Add("WithoutFlows does not set the parameter to true");
        }

        return problems;
    }

    private const string WellFormed = """
        await _entities.CreateMultipleAsync(rows, suppressFlows: true, token);
        await _entities.ExecuteMultipleContinueOnErrorAsync(rows.Select(r => WithoutFlows(new CreateRequest { Target = r })).ToList(), token);
        await _entities.ExecuteMultipleContinueOnErrorAsync(rows.Select(r => WithoutFlows(new UpdateRequest { Target = r })).ToList(), token);
        var found = await _entities.RetrieveMultipleAsync(query, token);
        private static OrganizationRequest WithoutFlows(OrganizationRequest request)
        {
            request.Parameters[WriteRequestParameters.SuppressFlows] = true;
            return request;
        }
        """;

    [Fact(DisplayName = "Task 034 guard control (must not fire): a writer that suppresses on every send")]
    public void Control_AWellFormedWriter_Passes() => Assert.Empty(FlowProblems(WellFormed));

    [Theory(DisplayName = "Task 034 guard control (must fire): a send without the suppression")]
    [InlineData("WithoutFlows(new UpdateRequest { Target = r })", "new UpdateRequest { Target = r }")]
    [InlineData("WithoutFlows(new CreateRequest { Target = r })", "(OrganizationRequest)new CreateRequest { Target = r }")]
    [InlineData("var found =", "UpdateRequest later = new() { Target = row }; var found =")]
    [InlineData("suppressFlows: true", "suppressFlows: false")]
    [InlineData("suppressFlows: true, ", "")]
    [InlineData("SuppressFlows] = true", "SuppressFlows] = false")]
    [InlineData("_entities.RetrieveMultipleAsync(query", "_entities.UpdateIfRowVersionMatchesAsync(row")]
    public void Control_ASendWithoutTheSuppression_IsFound(string from, string to)
    {
        Assert.Contains(from, WellFormed, StringComparison.Ordinal);
        Assert.NotEmpty(FlowProblems(WellFormed.Replace(from, to, StringComparison.Ordinal)));
    }

    [Theory(DisplayName = "Task 034 guard control: a write is found in the job and in an onboarding namespace, a read and another namespace are not")]
    [InlineData("Sprk.Onboarding.Job", "Sprk.Onboarding.Job.Stages.Load.SecondPass+<RunAsync>d__1::MoveNext", "Spaarke.Dataverse.IGenericEntityService", "UpdateAsync", true)]
    [InlineData("Sprk.Bff.Api", "Sprk.Bff.Api.Services.Onboarding.LaterPass::Run", "Microsoft.PowerPlatform.Dataverse.Client.ServiceClient", "ExecuteAsync", true)]
    [InlineData("Sprk.Onboarding.Job", "Sprk.Onboarding.Job.Stages.Load.SecondPass::Run", "Spaarke.Dataverse.IEventDataverseService", "UpdateEventStatusAsync", true)]
    [InlineData("Sprk.Onboarding.Job", "Sprk.Onboarding.Job.Stages.Load.SecondPass::Run", "Spaarke.Dataverse.IGenericEntityService", "RetrieveMultipleAsync", false)]
    [InlineData("Sprk.Bff.Api", "Sprk.Bff.Api.Services.Finance.Writer::Run", "Spaarke.Dataverse.IGenericEntityService", "UpdateAsync", false)]
    public void Control_TheScan_SeesWritesOfAnImport(string assembly, string method, string client, string member, bool isFound) =>
        Assert.Equal(isFound, WritersIn(assembly, [new IlCallScan.FileUse("x.dll", method, "callvirt", new IlCallScan.FileMemberRef(client, "Spaarke.Dataverse", member))]).Count == 1);
}
