using System.Reflection;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Sprk.Bff.Api.Services.Ai.DurableWorkflows.Runner;
using Sprk.Bff.Api.Services.Ai.Nodes;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// ON-BEHALF-OF PRODUCERS (spaarke-ai-platform-consolidation-r1 task 063a; design <c>notes/task-063-design.md</c> §3.3; uac-r2 binding
/// 2026-12-10 in <c>tasks/063-extract-runner-core.poml</c>; FR-24a). "On behalf of" (<c>PlaybookRunRecord.OnBehalfOf</c>, written to
/// <c>sprk_onbehalfofuser</c>; <c>RunIdentity.OnBehalfOf</c> on a durable step) is set by the server only, from a server-recorded
/// principal, never from request JSON, run arguments, input context or a <c>RunIdentity</c> built from a request. This guard pins WHERE
/// it is set: the exact producer list, which only shrinks or grows by a reviewed edit (uac-r2 reviews each new entry).
/// </summary>
/// <remarks>
/// <para><b>What is a producer</b> (every <c>.cs</c> file under <c>src/</c>, comments removed by the C# parser):</para>
/// <list type="number">
/// <item>a match of <see cref="Assignment"/>, <c>\bOnBehalfOf\s*=(?!=)</c> (uac-r2's pattern, anywhere on a line): an object initializer,
/// a <c>with</c> expression, a property or field assignment, an expression-bodied <c>OnBehalfOf =&gt;</c> (fail closed: it reads as a
/// producer). Not <c>==</c>, not <c>!=</c>, not <c>OnBehalfOfScope =</c>;</item>
/// <item>an explicit <c>new RunIdentity(…)</c> whose on-behalf-of argument (the second positional argument, or the one named
/// <c>OnBehalfOf:</c>) is anything but <c>null</c> or <c>default</c>;</item>
/// <item>any other <c>RunIdentity(</c> in code that is not the record's declaration (an unknown shape, fail closed).</item>
/// </list>
/// <para>A producer is named <c>{file}::{member}</c>, the member being the method, constructor, property or field it sits in, and
/// each name is pinned once per site: a second assignment in a pinned method fails too.</para>
/// <para><b>The compiled twin.</b> A target-typed <c>new(a, b)</c> never names <c>RunIdentity</c> in source. So the BFF's IL is read
/// too: every call of an <c>OnBehalfOf</c> setter (any type) and every <c>newobj</c> of <c>RunIdentity</c>'s positional constructor
/// is pinned by calling type and method (<see cref="CompiledProducers"/>).</para>
/// <para><b>Replaces</b> the source check in <c>PlaybookRunOnBehalfOfTests.OnBehalfOf_HasExactlyTheAllowedSetSites</c>
/// (data-mutation, advisory tier), which matched only at the start of a line. That file is left unchanged until 063j removes its
/// check (design §3.3).</para>
/// <para><b>Growth (design §3.3).</b> 063g adds <c>DurableWorkflows/Runner/DurableRunRecorder.cs</c> (the intake run record's
/// server-stamped requester and the generic run's resolver value), the only new producer. <c>RunOnBehalfOfResolver.cs</c> (063f)
/// returns a value and assigns none, so it never appears here. An entry no site names fails as stale.</para>
/// <para><b>The raw column</b> (uac-r2 review of #4117, 2026-12-11). The typed producers do not cover a writer that names the column
/// itself, <c>entity["sprk_onbehalfofuser"]</c> or <c>entity[PlaybookRunRecordStore.OnBehalfOfColumn]</c>. So, over every <c>.cs</c> file
/// under <c>src/server</c> (parser tokens: comments are never seen): the literal, in any letter case, only at its one declaration
/// (<see cref="ColumnLiteralSites"/>); <c>OnBehalfOfColumn</c> outside <c>PlaybookRunRecordStore.cs</c> only where pinned
/// (<see cref="ColumnConstantSites"/>: <c>RecordTableRules</c>, which refuses the column to generic writers). The compiled twin
/// (<see cref="CompiledColumnSites"/>) reads every <c>ldstr</c> of the column outside the store, which covers both forms, because a
/// <c>const</c> is folded into its uses. No non-<c>.cs</c> file under <c>src/server</c> names the column. The Dataverse solution files
/// under <c>src/dataverse</c> define it; they are metadata and write no row.</para>
/// <para><b>Limits.</b> Reflection, a setter reached by a string, and a dependency in another assembly are not seen (K1).</para>
/// </remarks>
public sealed class OnBehalfOfProducerGuardTests
{
    /// <summary>uac-r2's pattern (2026-12-10), exactly.</summary>
    internal static readonly Regex Assignment = new(@"\bOnBehalfOf\s*=(?!=)", RegexOptions.CultureInvariant);

    /// <summary>A <c>RunIdentity(</c> anywhere in code (the record's declaration is the only one allowed without being a producer).</summary>
    internal static readonly Regex RunIdentityCall = new(@"\bRunIdentity\s*\(", RegexOptions.CultureInvariant);

    /// <summary>
    /// The source producers, <c>{path under src/}::{member}</c> → reason. Exact; one entry per site. Shrink-only except by a
    /// uac-r2-reviewed edit (063g adds the runner core's recorder).
    /// </summary>
    internal static readonly IReadOnlyDictionary<string, string> Producers = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["server/api/Sprk.Bff.Api/Services/Ai/PlaybookOrchestrationService.cs::BuildRunRecord"] =
            "the engine's run record (task 062, FR-24a): a Person run's verified run user (context.UserId); null for any other start",
        ["server/api/Sprk.Bff.Api/Services/Ai/PlaybookRuns/DetachedPlaybookRunner.cs::WriteBindingRunRecordAsync"] =
            "the detached coded run's record (task 062, FR-24a): the caller, the same verified user as the starter (target.SystemUserId)",
        ["server/api/Sprk.Bff.Api/Services/Ai/DurableWorkflows/Runner/DurableRunRecorder.cs::CreateRunningAsync"] =
            "a durable run's record at its start (task 063g, FR-24a): RunOnBehalfOfResolver's decision over the host's server-recorded "
            + "principal and the subject the row is written with (decision.UserId); an end never sets it",
    };

    /// <summary>
    /// The compiled producers, <c>{outermost calling type}::{source method}</c> → reason: every call of an <c>OnBehalfOf</c> setter and
    /// every <c>newobj</c> of <c>RunIdentity</c>'s positional constructor in the BFF assembly. Exact, same growth rule as
    /// <see cref="Producers"/>.
    /// </summary>
    internal static readonly IReadOnlyDictionary<string, string> CompiledProducers = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["set_OnBehalfOf: Sprk.Bff.Api.Services.Ai.PlaybookOrchestrationService::BuildRunRecord"] = Producers.Values.First(),
        ["set_OnBehalfOf: Sprk.Bff.Api.Services.Ai.PlaybookRuns.DetachedPlaybookRunner::WriteBindingRunRecordAsync"] = Producers.Values.ElementAt(1),
        ["set_OnBehalfOf: Sprk.Bff.Api.Services.Ai.DurableWorkflows.Runner.DurableRunRecorder::CreateRunningAsync"] = Producers.Values.Last(),
        ["new RunIdentity: Sprk.Bff.Api.Services.Ai.PublicContracts.DurableStepContext::.ctor"] =
            "the contract's default Identity, new(null, null): no on-behalf-of (task 061). Not a producer, pinned because IL cannot tell null apart",
        ["new RunIdentity: Sprk.Bff.Api.Services.Ai.DurableWorkflows.Runner.DurableRunJobHandler::RunStepsAsync"] =
            "a workflow step's Identity (task 063h): the run's starter and a null on-behalf-of. Not a producer, pinned because IL cannot tell null apart",
    };

    // =============================================================================================
    // The guard
    // =============================================================================================

    [Fact(DisplayName = "Task 063a: OnBehalfOf is set, and RunIdentity built with one, only at the pinned producers (source)")]
    public void Sources_OnBehalfOfProducers_AreExactlyThePinnedList()
    {
        var srcRoot = Path.Combine(SourceScan.RepoRoot, "src");
        var files = Directory.EnumerateFiles(srcRoot, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                        && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .ToList();
        // Only a file that names either identifier can hold a site; the rest are not parsed.
        var found = files
            .Select(f => (File: f, Text: SourceScan.ReadText(f)))
            .Where(f => f.Text.Contains("OnBehalfOf", StringComparison.Ordinal) || f.Text.Contains("RunIdentity", StringComparison.Ordinal))
            .SelectMany(f => FindSites(Path.GetRelativePath(srcRoot, f.File).Replace('\\', '/'), f.Text))
            .ToList();

        var problems = Drift(found.Select(s => (s.Producer, s.Where)).ToList(), Producers);
        Assert.True(
            problems.Count == 0,
            "\"On behalf of\" is set by the server only, from a server-recorded principal (FR-24a; uac-r2 binding 2026-12-10): never from "
            + "request JSON, run arguments, input context or a RunIdentity built from a request. A new producer needs uac-r2's review and a "
            + "pinned entry with its reason (design §3.3).\n" + string.Join("\n", problems));

        Assert.True(files.Count > 1000, $"Only {files.Count} source files were read; the scan is broken.");
    }

    [Fact(DisplayName = "Task 063a: OnBehalfOf setters and RunIdentity's positional constructor are called only by the pinned producers (compiled)")]
    public void BffAssembly_OnBehalfOfProducers_AreExactlyThePinnedList()
    {
        var found = FindCompiledSites(typeof(Program).Assembly.GetTypes());

        var problems = Drift(found, CompiledProducers);
        Assert.True(
            problems.Count == 0,
            "The compiled code sets OnBehalfOf or builds a RunIdentity outside the pinned producers (a target-typed new(...) included). "
            + "A new producer needs uac-r2's review and a pinned entry (design §3.3).\n" + string.Join("\n", problems));
    }

    [Fact(DisplayName = "Task 063a: every pinned producer names a reason")]
    public void Producers_EveryEntry_HasAReason() =>
        Assert.All(Producers.Concat(CompiledProducers), kv => Assert.True(kv.Value.Trim().Length >= 20, $"{kv.Key} needs a written reason."));

    [Fact(DisplayName = "Task 063g: RunOnBehalfOfResolver is registered once, scoped (the access evaluator it asks is one per scope)")]
    public void Resolver_IsRegisteredOnce_Scoped()
    {
        var root = Path.Combine(SourceScan.RepoRoot, "src", "server", "api", "Sprk.Bff.Api");
        var lifetimes = Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                        && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Select(SourceScan.ReadText)
            .Where(t => t.Contains("RunOnBehalfOfResolver", StringComparison.Ordinal))
            .SelectMany(ResolverLifetimes)
            .ToList();

        Assert.Equal(["Scoped"], lifetimes);
    }

    [Fact(DisplayName = "Task 063g must-fire: a singleton, transient or typeof registration of the resolver is read as what it is; a comment is not one")]
    public void ResolverLifetimes_PlantedRegistrations_AreRead()
    {
        const string fixture = """
            // services.AddScoped<RunOnBehalfOfResolver>();
            internal static class Planted
            {
                internal static void Add(IServiceCollection services)
                {
                    services.AddSingleton<Sprk.Bff.Api.Services.Ai.DurableWorkflows.Runner.RunOnBehalfOfResolver>();
                    services.TryAddTransient<RunOnBehalfOfResolver>(sp => null!);
                    services.AddSingleton(typeof(RunOnBehalfOfResolver));
                    services.AddSingleton<Other>();
                }
            }
            """;

        Assert.Equal(["Singleton", "Transient", "Singleton"], ResolverLifetimes(fixture));
    }

    /// <summary>The callers of <see cref="NotificationRecipientAccess.CheckReadAsync"/>, which writes no notification log, each with its reason. Exact.</summary>
    private static readonly IReadOnlyDictionary<Type, string> ReadChecks = new Dictionary<Type, string>
    {
        [typeof(RunOnBehalfOfResolver)] = "how far the person a run acts for may read its subject, once, when the run's record is made",
        [typeof(DurableRunAccessCheck)] = "whether the person who started a run may read its documents, before each step and each stored result; it logs the run id, the outcome and the reason code only",
    };

    [Fact(DisplayName = "Tasks 063g and 063h: NotificationRecipientAccess.CheckReadAsync, the check that logs no notification, is called by exactly the pinned types")]
    public void CheckReadAsync_IsCalledByThePinnedTypesOnly()
    {
        Assert.Equal(
            ReadChecks.Keys.Select(t => t.FullName).Order(StringComparer.Ordinal),
            ReadCheckCallers(typeof(Program).Assembly.GetTypes()).Select(t => t.FullName).Order(StringComparer.Ordinal));
        Assert.All(ReadChecks.Values, reason => Assert.True(reason.Trim().Length >= 20));
    }

    [Fact(DisplayName = "Task 063g must-fire: a planted caller of CheckReadAsync is reported; a caller of CheckAsync is not")]
    public void ReadCheckCallers_PlantedCaller_IsReported()
    {
        Assert.Equal([typeof(PlantedReadCheck)], ReadCheckCallers(IlCallScan.WithNested(typeof(PlantedReadCheck))));
        Assert.Empty(ReadCheckCallers(IlCallScan.WithNested(typeof(PlantedNotificationCheck))));
    }

    private static List<Type> ReadCheckCallers(IEnumerable<Type> types) =>
        IlCallScan.MethodReferences(types)
            .Where(r => r.Target.DeclaringType == typeof(NotificationRecipientAccess) && r.Target.Name == nameof(NotificationRecipientAccess.CheckReadAsync))
            .Select(r => Outermost(r.Caller, typeof(OnBehalfOfProducerGuardTests)))
            .Distinct()
            .ToList();

    /// <summary>The type that holds a compiled helper (an async state machine, a closure); a fixture nested in this class is itself.</summary>
    private static Type Outermost(Type type, Type stopBelow)
    {
        while (type.DeclaringType is { } outer && outer != stopBelow)
        {
            type = outer;
        }

        return type;
    }

    private sealed class PlantedReadCheck
    {
        internal static async Task<bool> Ask(NotificationRecipientAccess access) =>
            (await access.CheckReadAsync(Guid.Empty, "sprk_document", Guid.Empty, CancellationToken.None)).Decision == NotificationRecipientDecision.Allowed;
    }

    private sealed class PlantedNotificationCheck
    {
        internal static async Task<bool> Ask(NotificationRecipientAccess access) =>
            await access.CheckAsync(Guid.Empty, "sprk_document", Guid.Empty, CancellationToken.None) == NotificationRecipientDecision.Allowed;
    }

    private static IEnumerable<string> ResolverLifetimes(string source) =>
        Regex.Matches(
                RunnerCoreDependencyDirectionTests.WithoutComments(source),
                @"\b(?:Try)?Add(Scoped|Singleton|Transient)\s*(?:<[^;()]*\bRunOnBehalfOfResolver\s*>|\(\s*typeof\s*\([^)]*\bRunOnBehalfOfResolver\s*\))")
            .Select(m => m.Groups[1].Value);

    // =============================================================================================
    // Must fire
    // =============================================================================================

    [Fact(DisplayName = "Task 063a must-fire: a planted OnBehalfOf = request.X (initializer, with, member assignment) is reported by member")]
    public void FindSites_PlantedAssignments_AreReported()
    {
        const string fixture = """
            internal sealed class Planted
            {
                internal PlaybookRunRecord FromRequest(StartRequest request) =>
                    new() { RunId = request.Id, OnBehalfOf = request.OnBehalfOf, State = PlaybookRunState.Running, StartedAt = default };

                internal PlaybookRunRecord Rewrite(PlaybookRunRecord run, StartRequest request) => run with { OnBehalfOf= request.UserId };

                internal void Assign(Holder h, StartRequest request)
                {
                    h.OnBehalfOf =request.UserId;
                }

                internal Guid? OnBehalfOf => Guid.Empty;
            }
            """;

        var sites = FindSites("fixture.cs", fixture);

        Assert.Equal(
            ["fixture.cs::Assign", "fixture.cs::FromRequest", "fixture.cs::OnBehalfOf", "fixture.cs::Rewrite"],
            sites.Select(s => s.Producer).Order(StringComparer.Ordinal));
        Assert.Equal(4, sites.First(s => s.Producer == "fixture.cs::FromRequest").Line);
    }

    [Fact(DisplayName = "Task 063a must-fire: a planted new RunIdentity(a, b) (positional or named) and an unknown RunIdentity( shape are reported")]
    public void FindSites_PlantedRunIdentity_IsReported()
    {
        const string fixture = """
            internal static class Planted
            {
                internal static RunIdentity A(Guid a, Guid b) => new RunIdentity(a, b);
                internal static RunIdentity B(StartRequest r) => new Sprk.Bff.Api.Services.Ai.PublicContracts.RunIdentity(StartedBy: null, OnBehalfOf: r.UserId);
                internal static RunIdentity C(Guid b) => new RunIdentity(OnBehalfOf: b, StartedBy: null);
                internal static object D(Guid b) => RunIdentity(b);
            }
            """;

        var sites = FindSites("fixture.cs", fixture);

        Assert.Equal(["fixture.cs::A", "fixture.cs::B", "fixture.cs::C", "fixture.cs::D"], sites.Select(s => s.Producer).Order(StringComparer.Ordinal));
    }

    [Fact(DisplayName = "Task 063a must-fire: compiled setters, a target-typed new(a, b) and a with-expression are reported by caller")]
    public void FindCompiledSites_PlantedProducers_AreReported()
    {
        var found = FindCompiledSites(IlCallScan.WithNested(typeof(RunnerCoreFixtures.OnBehalfOf.PlantedProducer))).Select(f => f.Producer).ToList();

        Assert.Contains("new RunIdentity: Spaarke.ArchTests.RunnerCoreFixtures.OnBehalfOf.PlantedProducer::TargetTyped", found);
        Assert.Contains("set_OnBehalfOf: Spaarke.ArchTests.RunnerCoreFixtures.OnBehalfOf.PlantedProducer::WithExpression", found);
        Assert.Contains("set_OnBehalfOf: Spaarke.ArchTests.RunnerCoreFixtures.OnBehalfOf.PlantedProducer::Record", found);
        Assert.Contains("set_OnBehalfOf: Spaarke.ArchTests.RunnerCoreFixtures.OnBehalfOf.PlantedProducer::RecordAsync", found);
        Assert.DoesNotContain(found, f => f.EndsWith("::Compare", StringComparison.Ordinal));
    }

    [Fact(DisplayName = "Task 063a must-fire: a new producer and a stale entry are both reported against the pinned list")]
    public void Drift_NewAndStale_AreReported()
    {
        var problems = Drift([("a.cs::M", "a.cs:3"), ("a.cs::M", "a.cs:9")], new Dictionary<string, string> { ["a.cs::M"] = "reason", ["b.cs::N"] = "reason" });

        Assert.Contains(problems, p => p.StartsWith("NEW PRODUCER", StringComparison.Ordinal) && p.Contains("a.cs:9", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.StartsWith("STALE", StringComparison.Ordinal) && p.Contains("b.cs::N", StringComparison.Ordinal));
    }

    // =============================================================================================
    // Must not fire
    // =============================================================================================

    [Fact(DisplayName = "Task 063a must-not-fire: == and != comparisons, comments, doc comments, OnBehalfOfScope, and a null or default RunIdentity")]
    public void FindSites_ComparisonsCommentsAndNullIdentity_AreNotReported()
    {
        const string fixture = """
            /// <summary>Sets <c>OnBehalfOf = caller</c> (doc comment).</summary>
            internal sealed class Clean
            {
                // OnBehalfOf = request.UserId (line comment)
                /* OnBehalfOf = request.UserId; new RunIdentity(a, b) (block comment) */
                internal bool Same(PlaybookRunRecord r, Guid g) => r.OnBehalfOf == g || r.OnBehalfOf != null || r.OnBehalfOf== g;

                internal object Scope() => new { OnBehalfOfScope = "status" };

                internal RunIdentity None(Guid a) => new RunIdentity(a, null);

                internal RunIdentity Default(Guid a) => new RunIdentity(StartedBy: a, OnBehalfOf: default);

                internal RunIdentity Typed(Guid a) => new RunIdentity(a, default(Guid?));

                internal string Name => nameof(RunIdentity.OnBehalfOf) + "OnBehalfOf: value";
            }

            /// <summary>The record's own declaration is not a construction.</summary>
            public sealed record RunIdentity(Guid? StartedBy, Guid? OnBehalfOf);
            """;

        Assert.Empty(FindSites("fixture.cs", fixture));
    }

    // =============================================================================================
    // The scans
    // =============================================================================================

    internal sealed record Site(string Producer, string Where, int Line);

    /// <summary>The producer sites of one file (see the type remarks).</summary>
    internal static List<Site> FindSites(string file, string text)
    {
        var tree = CSharpSyntaxTree.ParseText(text, new CSharpParseOptions(LanguageVersion.Latest));
        var root = tree.GetRoot();
        var code = RunnerCoreDependencyDirectionTests.WithoutComments(text);
        var sites = new List<Site>();

        void Add(int position)
        {
            var line = RunnerCoreDependencyDirectionTests.LineOf(code, position);
            sites.Add(new Site($"{file}::{MemberAt(root, position)}", $"{file}:{line}", line));
        }

        foreach (Match m in Assignment.Matches(code))
        {
            Add(m.Index);
        }

        var creations = root.DescendantNodes().OfType<ObjectCreationExpressionSyntax>()
            .Where(c => RightmostName(c.Type) == "RunIdentity")
            .ToList();
        foreach (var creation in creations.Where(c => !IsNullOnBehalfOf(c.ArgumentList)))
        {
            Add(creation.SpanStart);
        }

        // Any other RunIdentity( in code: not an explicit creation and not the record's declaration. Fail closed.
        var known = creations.Select(c => c.Type.Span.Start)
            .Concat(root.DescendantNodes().OfType<RecordDeclarationSyntax>().Where(r => r.Identifier.ValueText == "RunIdentity").Select(r => r.Identifier.SpanStart))
            .ToHashSet();
        foreach (Match m in RunIdentityCall.Matches(code))
        {
            var start = m.Index;
            var qualified = creations.Any(c => c.Type.Span.Start <= start && start < c.Type.Span.End);
            if (!known.Contains(start) && !qualified)
            {
                Add(start);
            }
        }

        return sites;
    }

    /// <summary>The on-behalf-of argument (positional index 1, or named <c>OnBehalfOf</c>) is a <c>null</c> or <c>default</c> literal.</summary>
    private static bool IsNullOnBehalfOf(ArgumentListSyntax? arguments)
    {
        if (arguments is null)
        {
            return false;
        }

        var named = arguments.Arguments.FirstOrDefault(a => a.NameColon?.Name.Identifier.ValueText == "OnBehalfOf");
        var argument = named ?? (arguments.Arguments.Count > 1 && arguments.Arguments.Take(2).All(a => a.NameColon is null) ? arguments.Arguments[1] : null);
        return argument?.Expression is { } e
               && (e.IsKind(SyntaxKind.NullLiteralExpression) || e.IsKind(SyntaxKind.DefaultLiteralExpression) || e is DefaultExpressionSyntax);
    }

    private static string? RightmostName(TypeSyntax type) => type switch
    {
        IdentifierNameSyntax id => id.Identifier.ValueText,
        QualifiedNameSyntax q => q.Right.Identifier.ValueText,
        AliasQualifiedNameSyntax a => a.Name.Identifier.ValueText,
        _ => null,
    };

    /// <summary>The member (method, constructor, property, field, ...) the position sits in; <c>&lt;type&gt;</c> outside any member.</summary>
    private static string MemberAt(SyntaxNode root, int position)
    {
        var node = root.FindToken(position).Parent;
        var member = node?.AncestorsAndSelf().OfType<MemberDeclarationSyntax>()
            .FirstOrDefault(m => m is not BaseTypeDeclarationSyntax and not BaseNamespaceDeclarationSyntax);
        return member switch
        {
            MethodDeclarationSyntax m => m.Identifier.ValueText,
            ConstructorDeclarationSyntax => ".ctor",
            PropertyDeclarationSyntax p => p.Identifier.ValueText,
            IndexerDeclarationSyntax => "this[]",
            FieldDeclarationSyntax f => string.Join(",", f.Declaration.Variables.Select(v => v.Identifier.ValueText)),
            EventFieldDeclarationSyntax e => string.Join(",", e.Declaration.Variables.Select(v => v.Identifier.ValueText)),
            OperatorDeclarationSyntax o => "op_" + o.OperatorToken.ValueText,
            ConversionOperatorDeclarationSyntax => "op_Conversion",
            null => "<type>",
            _ => member.Kind().ToString(),
        };
    }

    /// <summary>
    /// The compiled producer sites of <paramref name="types"/>: each call of an <c>OnBehalfOf</c> setter and each <c>newobj</c> of
    /// <see cref="RunIdentity"/>'s positional constructor, as (<c>{kind}: {outermost type}::{source method}</c>, the compiled body).
    /// </summary>
    internal static List<(string Producer, string Where)> FindCompiledSites(IEnumerable<Type> types)
    {
        var positional = typeof(RunIdentity).GetConstructor([typeof(Guid?), typeof(Guid?)])
            ?? throw new InvalidOperationException("RunIdentity's positional constructor was not found; the compiled scan is broken.");

        var sites = new List<(string, string)>();
        foreach (var (caller, method, target) in IlCallScan.MethodReferences(types))
        {
            string? kind = target.Name == "set_OnBehalfOf"
                ? "set_OnBehalfOf"
                : target is ConstructorInfo && target.HasSameMetadataDefinitionAs(positional) ? "new RunIdentity" : null;
            if (kind is null)
            {
                continue;
            }

            var outermost = IlCallScan.Outermost(caller);
            sites.Add(($"{kind}: {outermost.FullName}::{IlCallScan.SourceMethodName(caller, method)}", $"{caller.FullName}.{method.Name}"));
        }

        return sites;
    }

    /// <summary>
    /// Every site whose producer is not pinned, or that repeats a pinned producer (one site per entry), as <c>NEW PRODUCER</c>; every
    /// pinned entry no site names, as <c>STALE</c>.
    /// </summary>
    internal static List<string> Drift(IReadOnlyList<(string Producer, string Where)> found, IReadOnlyDictionary<string, string> pinned)
    {
        var problems = new List<string>();
        foreach (var group in found.GroupBy(f => f.Producer, StringComparer.Ordinal))
        {
            var extra = pinned.ContainsKey(group.Key) ? group.Skip(1) : group;
            problems.AddRange(extra.Select(f => $"NEW PRODUCER {f.Producer} at {f.Where}"));
        }

        problems.AddRange(pinned.Keys
            .Where(k => !found.Any(f => f.Producer == k))
            .Select(k => $"STALE {k}: no site sets OnBehalfOf there any more; delete the entry"));
        return problems.Order(StringComparer.Ordinal).ToList();
    }

    // =============================================================================================
    // The raw column (uac-r2 review of #4117, 2026-12-11)
    // =============================================================================================

    /// <summary>The run row's on-behalf-of column, as Dataverse names it.</summary>
    internal const string Column = "sprk_onbehalfofuser";

    /// <summary>The only file and type that may name the column freely: the run-record store, its one writer.</summary>
    internal const string ColumnOwnerFile = "server/api/Sprk.Bff.Api/Services/Ai/PlaybookRuns/PlaybookRunRecordStore.cs";

    internal const string ColumnOwnerType = "Sprk.Bff.Api.Services.Ai.PlaybookRuns.PlaybookRunRecordStore";

    private const string RecordTableRulesReason =
        "names the column only to REFUSE it to every generic writer (WriterOnlyColumns on sprk_playbookrun, task 062, uac-r2 review "
        + "2026-12-10); it writes nothing";

    /// <summary>
    /// Where the literal <c>sprk_onbehalfofuser</c> may appear in code under <c>src/server</c> (comments are not code): its one
    /// declaration. Exact, one site per entry. <c>RecordTableRules</c> and <c>RunArguments</c> carry it in comments only.
    /// </summary>
    internal static readonly IReadOnlyDictionary<string, string> ColumnLiteralSites = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        [ColumnOwnerFile + "::OnBehalfOfColumn"] =
            "the column's one declaration, internal const string OnBehalfOfColumn (task 062); every other use names the constant",
    };

    /// <summary>
    /// Where <c>OnBehalfOfColumn</c> may be named OUTSIDE <see cref="ColumnOwnerFile"/> (inside it, any member may). Exact, one site per
    /// entry; each entry needs uac-r2's review.
    /// </summary>
    internal static readonly IReadOnlyDictionary<string, string> ColumnConstantSites = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["server/api/Sprk.Bff.Api/Services/RecordCreation/RecordTableRules.cs::All"] = RecordTableRulesReason,
    };

    /// <summary>
    /// The compiled twin. A <c>const</c> is folded into each use, so every use of the literal OR the constant is an <c>ldstr</c> of the
    /// column in the user's own IL. Pinned by outermost type and source method, outside <see cref="ColumnOwnerType"/>.
    /// </summary>
    internal static readonly IReadOnlyDictionary<string, string> CompiledColumnSites = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["Sprk.Bff.Api.Services.RecordCreation.RecordTableRules::.cctor"] = RecordTableRulesReason,
    };

    [Fact(DisplayName = "Task 063a (uac-r2): the literal sprk_onbehalfofuser, and OnBehalfOfColumn outside the run-record store, appear only at the pinned sites (source)")]
    public void Sources_OnBehalfOfColumn_IsNamedOnlyAtThePinnedSites()
    {
        var serverRoot = Path.Combine(SourceScan.RepoRoot, "src", "server");
        var files = Directory.EnumerateFiles(serverRoot, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                        && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .ToList();
        var sites = files
            .Select(f => (File: Path.GetRelativePath(Path.Combine(SourceScan.RepoRoot, "src"), f).Replace('\\', '/'), Text: SourceScan.ReadText(f)))
            .Where(f => f.Text.Contains("onbehalfofuser", StringComparison.OrdinalIgnoreCase) || f.Text.Contains("OnBehalfOfColumn", StringComparison.Ordinal))
            .SelectMany(f => FindColumnSites(f.File, f.Text))
            .ToList();

        var problems = ColumnDrift(sites.Where(s => s.Kind == ColumnSiteKind.Literal).Select(s => (s.Site, s.Where)).ToList(), ColumnLiteralSites, "literal")
            .Concat(ColumnDrift(
                sites.Where(s => s.Kind == ColumnSiteKind.Constant && !s.Site.StartsWith(ColumnOwnerFile + "::", StringComparison.Ordinal))
                    .Select(s => (s.Site, s.Where)).ToList(),
                ColumnConstantSites,
                "OnBehalfOfColumn"))
            .ToList();
        Assert.True(
            problems.Count == 0,
            "sprk_onbehalfofuser is written only by PlaybookRunRecordStore, from the typed PlaybookRunRecord.OnBehalfOf a pinned producer set "
            + "(FR-24a; uac-r2 binding). Name the column nowhere else: set PlaybookRunRecord.OnBehalfOf at a reviewed producer instead. A new "
            + "site needs uac-r2's review and a pinned entry with its reason.\n" + string.Join("\n", problems));

        // Non-vacuous: the tree was read, and the store's own uses were seen.
        Assert.True(files.Count > 1000, $"Only {files.Count} source files were read; the scan is broken.");
        Assert.Contains(sites, s => s.Kind == ColumnSiteKind.Constant && s.Site.StartsWith(ColumnOwnerFile + "::", StringComparison.Ordinal));
    }

    [Fact(DisplayName = "Task 063a (uac-r2): no compiled code outside the run-record store loads sprk_onbehalfofuser (literal or folded constant) except the pinned sites")]
    public void BffAssembly_OnBehalfOfColumn_IsLoadedOnlyAtThePinnedSites()
    {
        var loads = FindCompiledColumnLoads(typeof(Program).Assembly.GetTypes());

        var problems = ColumnDrift(loads.Where(l => !l.Owner).Select(l => (l.Site, l.Where)).ToList(), CompiledColumnSites, "compiled load");
        Assert.True(
            problems.Count == 0,
            "Compiled code outside PlaybookRunRecordStore loads the sprk_onbehalfofuser column name (the literal, or OnBehalfOfColumn folded "
            + "into it). Only the run-record store writes the column (FR-24a; uac-r2 binding).\n" + string.Join("\n", problems));
        Assert.Contains(loads, l => l.Owner);
    }

    [Fact(DisplayName = "Task 063a (uac-r2) must-fire: a planted raw column write (literal, constant, upper case, interpolated, using static) is reported by member")]
    public void FindColumnSites_PlantedRawWrites_AreReported()
    {
        const string fixture = """
            using static Sprk.Bff.Api.Services.Ai.PlaybookRuns.PlaybookRunRecordStore;
            using Store = Sprk.Bff.Api.Services.Ai.PlaybookRuns.PlaybookRunRecordStore;

            internal sealed class Planted
            {
                internal void Literal(Entity e, Guid u) => e["sprk_onbehalfofuser"] = new EntityReference("systemuser", u);
                internal void Constant(Entity e, Guid u) => e[PlaybookRunRecordStore.OnBehalfOfColumn] = new EntityReference("systemuser", u);
                internal void Upper(Entity e, Guid u) => e["SPRK_OnBehalfOfUser"] = u;
                internal void Interpolated(Entity e, Guid u, string p) => e[$"sprk_onbehalfofuser{p}"] = u;
                internal void Bare(Entity e, Guid u) => e[OnBehalfOfColumn] = u;
                internal void Aliased(Entity e, Guid u) => e[Store.OnBehalfOfColumn] = u;
                private const string Mine = "sprk_onbehalfofuser";
            }
            """;

        var sites = FindColumnSites("planted.cs", fixture).Select(s => $"{s.Kind} {s.Site}").ToList();

        Assert.Contains("Literal planted.cs::Literal", sites);
        Assert.Contains("Constant planted.cs::Constant", sites);
        Assert.Contains("Literal planted.cs::Upper", sites);
        Assert.Contains("Literal planted.cs::Interpolated", sites);
        Assert.Contains("Constant planted.cs::Bare", sites);
        Assert.Contains("Constant planted.cs::Aliased", sites);
        Assert.Contains("Literal planted.cs::Mine", sites);

        var problems = ColumnDrift(
            FindColumnSites("planted.cs", fixture).Where(s => s.Kind == ColumnSiteKind.Literal).Select(s => (s.Site, s.Where)).ToList(),
            ColumnLiteralSites,
            "literal");
        Assert.Contains(problems, p => p.StartsWith("NEW literal SITE planted.cs::Literal", StringComparison.Ordinal));
        // The real declaration is absent from the fixture, so its entry reads as stale.
        Assert.Contains(problems, p => p.StartsWith("STALE", StringComparison.Ordinal));
    }

    [Fact(DisplayName = "Task 063a (uac-r2) must-fire: a planted compiled writer (literal or folded constant) outside the store is reported by caller")]
    public void FindCompiledColumnLoads_PlantedWriters_AreReported()
    {
        var loads = FindCompiledColumnLoads(IlCallScan.WithNested(typeof(RunnerCoreFixtures.OnBehalfOf.PlantedColumnWriter))).ToList();
        var sites = loads.Select(l => l.Site).ToList();

        Assert.Contains("Spaarke.ArchTests.RunnerCoreFixtures.OnBehalfOf.PlantedColumnWriter::ByLiteral", sites);
        Assert.Contains("Spaarke.ArchTests.RunnerCoreFixtures.OnBehalfOf.PlantedColumnWriter::ByConstant", sites);
        Assert.Contains("Spaarke.ArchTests.RunnerCoreFixtures.OnBehalfOf.PlantedColumnWriter::ByConstantAsync", sites);
        Assert.DoesNotContain(loads, l => l.Owner);
        var problems = ColumnDrift(loads.Select(l => (l.Site, l.Where)).ToList(), CompiledColumnSites, "compiled load");
        Assert.Contains(problems, p => p.StartsWith("NEW compiled load SITE Spaarke.ArchTests.RunnerCoreFixtures.OnBehalfOf.PlantedColumnWriter::ByConstant", StringComparison.Ordinal));
    }

    [Fact(DisplayName = "Task 063a (uac-r2) must-not-fire: comments, doc comments, a neighbouring identifier and the typed property are not column sites")]
    public void FindColumnSites_CommentsAndNeighbours_AreNotReported()
    {
        const string fixture = """
            /// <summary>Reads <c>sprk_onbehalfofuser</c> and <see cref="PlaybookRunRecordStore.OnBehalfOfColumn"/> (doc comment).</summary>
            internal sealed class Clean
            {
                // e["sprk_onbehalfofuser"] = u; (line comment)
                /* e[PlaybookRunRecordStore.OnBehalfOfColumn] = u; (block comment) */
                internal Guid? Typed(PlaybookRunRecord r) => r.OnBehalfOf;
                internal string Other => OnBehalfOfColumnName + "sprk_triggeredby";
                private const string OnBehalfOfColumnName = "sprk_onbehalfof";
            }
            """;

        Assert.Empty(FindColumnSites("clean.cs", fixture));
    }

    internal enum ColumnSiteKind
    {
        Literal,
        Constant,
    }

    /// <summary>
    /// The column sites of one file, from the C# parser's tokens (comments are trivia, never tokens): every token whose text holds the
    /// column name in any letter case (a string, an interpolated or raw string part, fail closed for anything else), and every identifier
    /// <c>OnBehalfOfColumn</c>.
    /// </summary>
    internal static List<(ColumnSiteKind Kind, string Site, string Where)> FindColumnSites(string file, string text)
    {
        var root = CSharpSyntaxTree.ParseText(text, new CSharpParseOptions(LanguageVersion.Latest)).GetRoot();
        var sites = new List<(ColumnSiteKind, string, string)>();
        foreach (var token in root.DescendantTokens())
        {
            ColumnSiteKind? kind = token.IsKind(SyntaxKind.IdentifierToken) && token.ValueText == "OnBehalfOfColumn"
                ? ColumnSiteKind.Constant
                : token.Text.Contains(Column, StringComparison.OrdinalIgnoreCase) ? ColumnSiteKind.Literal : null;
            if (kind is { } found)
            {
                var line = token.GetLocation().GetLineSpan().StartLinePosition.Line + 1;
                sites.Add((found, $"{file}::{MemberAt(root, token.SpanStart)}", $"{file}:{line}"));
            }
        }

        return sites;
    }

    /// <summary>
    /// Every <c>ldstr</c> of the column name (any letter case) in <paramref name="types"/>, as (<c>{outermost type}::{source method}</c>,
    /// the compiled body, whether the outermost type is <see cref="ColumnOwnerType"/>).
    /// </summary>
    internal static List<(string Site, string Where, bool Owner)> FindCompiledColumnLoads(IEnumerable<Type> types) =>
        IlCallScan.StringLoads(types)
            .Where(l => l.Value.Contains(Column, StringComparison.OrdinalIgnoreCase))
            .Select(l =>
            {
                var outermost = IlCallScan.Outermost(l.Caller);
                return ($"{outermost.FullName}::{IlCallScan.SourceMethodName(l.Caller, l.CallerMethod)}", $"{l.Caller.FullName}.{l.CallerMethod.Name}",
                    outermost.FullName == ColumnOwnerType);
            })
            .ToList();

    /// <summary>As <see cref="Drift"/>, for column sites: <c>NEW {what} SITE</c> for an unpinned or repeated site, <c>STALE</c> for an unused entry.</summary>
    internal static List<string> ColumnDrift(IReadOnlyList<(string Site, string Where)> found, IReadOnlyDictionary<string, string> pinned, string what)
    {
        var problems = new List<string>();
        foreach (var group in found.GroupBy(f => f.Site, StringComparer.Ordinal))
        {
            var extra = pinned.ContainsKey(group.Key) ? group.Skip(1) : group;
            problems.AddRange(extra.Select(f => $"NEW {what} SITE {f.Site} at {f.Where}"));
        }

        problems.AddRange(pinned.Keys
            .Where(k => !found.Any(f => f.Site == k))
            .Select(k => $"STALE {what} entry {k}: nothing names the column there any more; delete the entry"));
        return problems.Order(StringComparer.Ordinal).ToList();
    }
}
