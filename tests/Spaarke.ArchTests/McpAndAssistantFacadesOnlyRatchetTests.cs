using System.Reflection;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Xunit;

namespace Spaarke.ArchTests
{
    /// <summary>
    /// ADR-013 / spaarke-ai-platform-consolidation-r1 FR-08 (#3664, guard part): an MCP tool and an Assistant tool handler must
    /// not reach a COMPONENT that has a <c>Services/Ai/PublicContracts/</c> facade counterpart by its AI-internal type. That
    /// is how the same capability ended up in two components (document search, record lookup, briefing: the Copilot side is
    /// on the facade, the Assistant handler is not).
    ///
    /// <para><b>Rule scope (owner decision, 2026-12-08).</b> The literal "facades only" rule was dropped. Assistant handlers ARE
    /// the AI layer's tool implementations (they live under <c>Services/Ai/Handlers</c> and <c>Services/Ai/Tools</c>), so
    /// "any non-facade <c>Services.Ai.*</c> dependency" made 567 raw / 153 allow-listed pairs of ordinary AI-layer use
    /// (<c>IOpenAiClient</c>, prompt rendering, Foundry, Memory, ...). The rule is a DENY-LIST of components that have a
    /// facade counterpart (<see cref="Denied"/>), in the shape of <see cref="ADR013_ComposeFacadeTests"/>; tasks 051 and 052
    /// add the components they find duplicated. Census: <c>projects/spaarke-ai-platform-consolidation-r1/notes/021-facades-only-census.md</c>.</para>
    ///
    /// <para><b>Scope</b> (two type sets, nothing else): (1) every type declared under <c>Sprk.Bff.Api.Api.Mcp</c>; (2) every
    /// type implementing <see cref="IToolHandler"/> (or <see cref="IStreamingAnalysisToolHandler"/>, which extends it), wherever
    /// it lives (today <c>Services/Ai/Handlers/**</c> and <c>Services/Ai/Tools/**</c>). A nested or compiler-generated type
    /// (closure, state machine) belongs to its outermost type.</para>
    ///
    /// <para><b>What counts as a dependency</b>: a base type or interface, a field, a method / constructor / accessor signature
    /// (parameters and return type), a local variable, a type argument at any depth (<c>IEnumerable&lt;IRagService&gt;</c>,
    /// <c>GetRequiredService&lt;IRagService&gt;()</c>), and every type an IL instruction references (a call target's declaring
    /// type, a <c>typeof</c>, a cast). IL is read through <see cref="IlCallScan"/>, the one IL reader in this project.</para>
    ///
    /// <para><b>Ratchet.</b> A dependency on a type in <see cref="Denied"/> is a violation, reported as the pair
    /// "consumer -> component" (a component is one denied type plus its companion types, so a handler that uses the retriever
    /// and its result types is ONE entry). The pair is a violation unless it is in <see cref="Baseline"/>. A NEW violation
    /// fails and is never added to the baseline: use the facade. A baseline pair that no longer occurs fails too (STALE), so
    /// the baseline only shrinks; tasks 050 to 052 (and mcp-r2 for the MCP tools) delete entries in the change that removes
    /// the dependency.</para>
    ///
    /// <para><b>Not covered</b>: a type reached only through a string (a handler id, a registry key) or chosen by reflection at
    /// run time; a type the consumer reaches through a third, non-AI type that itself depends on the denied one; and an
    /// AI-internal component that is not in <see cref="Denied"/> yet (add it when its facade lands).</para>
    /// </summary>
    public sealed class McpAndAssistantFacadesOnlyRatchetTests
    {
        private const string AiNamespace = "Sprk.Bff.Api.Services.Ai";
        private const string FacadeNamespace = AiNamespace + ".PublicContracts";
        private const string McpNamespace = "Sprk.Bff.Api.Api.Mcp";
        private const int MinReasonLength = 20;

        private const BindingFlags Declared =
            BindingFlags.DeclaredOnly | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;

        /// <summary>
        /// The denied AI-internal types, each mapped to the COMPONENT it belongs to (a component is one primary type plus its
        /// companion option / result types: a handler using the retriever and its result types is one violation, not five).
        /// Add a component here when a facade for it lands and a duplicate is found (tasks 051 and 052 add theirs); a type
        /// that is ordinary AI-layer plumbing for a handler (<c>IOpenAiClient</c>, prompt rendering) is NOT listed.
        /// </summary>
        private static readonly IReadOnlyDictionary<string, string> Denied = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [AiNamespace + ".IRagService"] = RagComponent,
            [AiNamespace + ".RagSearchOptions"] = RagComponent,
            [AiNamespace + ".RagSearchResponse"] = RagComponent,
            [AiNamespace + ".RagSearchResult"] = RagComponent,
            [AiNamespace + ".ReadableRagSearch"] = RagComponent,
        };

        private const string RagComponent = "IRagService";

        /// <summary>Why each denied component is denied (what the Copilot side reaches instead).</summary>
        private static readonly IReadOnlyDictionary<string, string> Components = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [RagComponent] = "document search / retrieval: the Copilot side already reaches the converged component; the Assistant reaching IRagService directly is the #3664 document-search pair (task 050)",
        };

        /// <summary>
        /// Today's violations, one entry per "consumer -> component" pair. May shrink, never grow: a new pair is a new failure
        /// (use the facade). Each reason names the task that removes the pair. Delete an entry in the change that removes the
        /// dependency; the guard fails on a stale entry.
        /// </summary>
        private static readonly IReadOnlyDictionary<string, string> Baseline = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [AiNamespace + ".Handlers.DocumentSearchHandler -> " + RagComponent] =
                "discovery moved to the Copilot component in task 050; only SearchDocuments (playbook knowledge-source scope, no equivalent on the as-caller search) still reads IRagService; a task 050 follow-up removes it",
            [AiNamespace + ".Handlers.KnowledgeRetrievalHandler -> " + RagComponent] =
                "knowledge retrieval over the same index; task 050 converges document discovery and removes this dependency",
            [AiNamespace + ".Handlers.RecallSessionFileHandler -> " + RagComponent] =
                "session-file recall searches the index directly; task 050 decides its path (facade member or kept), then removes the entry",
            [AiNamespace + ".Tools.DocumentClassifierHandler -> " + RagComponent] =
                "classification example lookup reads the index directly; task 050 moves it onto the document-search component",
        };

        /// <summary>A baseline reason must name who removes the entry.</summary>
        private static readonly Regex NamesARemover = new(@"\b(050|051|052|mcp-r2)\b", RegexOptions.CultureInvariant);

        // =============================================================================================

        [Fact(DisplayName = "FR-08: MCP tools and Assistant handlers reach no denied AI component directly (beyond the filed baseline)")]
        public void McpToolsAndAssistantHandlersCallFacadesOnly()
        {
            var scope = ScopeTypes(typeof(Program).Assembly.GetTypes(), McpNamespace);
            var problems = FindDrift(Violations(scope), Baseline);

            Assert.True(
                problems.Count == 0,
                "ADR-013 / FR-08: an MCP tool (Sprk.Bff.Api.Api.Mcp.*) or an Assistant tool handler (an IToolHandler) must not "
                + "depend on a denied AI-internal component (see Denied in this file); it reaches that capability through the "
                + "Services/Ai/PublicContracts/ facade.\n"
                + "NEW VIOLATION: do not add a baseline entry; call the PublicContracts facade (add a member to it if it lacks "
                + "one; root CLAUDE.md §6.5 if the facade must change shape).\n"
                + "STALE BASELINE: the dependency is gone; delete its entry from Baseline in this file.\n\n"
                + string.Join("\n", problems));
        }

        [Fact(DisplayName = "FR-08: every denied component and baseline entry carries a reason, and a baseline reason names who removes it")]
        public void EveryEntryHasAReason()
        {
            var unexplained = UnexplainedEntries(Components, requireRemover: false)
                .Concat(UnexplainedEntries(Baseline, requireRemover: true))
                .ToList();

            Assert.True(
                unexplained.Count == 0,
                $"Entries need a written reason of at least {MinReasonLength} characters; a baseline reason must name the task "
                + "(050, 051, 052) or the project (mcp-r2) that removes it: " + string.Join(", ", unexplained));
        }

        [Fact(DisplayName = "FR-08: every denied type is a real non-facade Services.Ai type with a documented component")]
        public void EveryDeniedTypeIsRealAndItsComponentIsDocumented()
        {
            var assembly = typeof(Program).Assembly;
            var problems = new List<string>();

            foreach (var (name, component) in Denied)
            {
                var type = assembly.GetType(name);
                if (type is null)
                {
                    problems.Add($"{name}: no such type (renamed or removed: fix or delete the entry)");
                }
                else if (!IsAiInternal(type))
                {
                    problems.Add($"{name}: a facade type is not deniable; the facade is the sanctioned path");
                }

                if (!Components.ContainsKey(component))
                {
                    problems.Add($"{name}: component '{component}' has no entry in Components (no reason)");
                }
            }

            Assert.True(problems.Count == 0, "Wrong deny-list entries:\n" + string.Join("\n", problems));
        }

        [Fact(DisplayName = "FR-08: the scope is not vacuous (it finds MCP types and handlers, so a silent scan cannot pass)")]
        public void Scope_FindsBothTypeSets()
        {
            var scope = ScopeTypes(typeof(Program).Assembly.GetTypes(), McpNamespace);

            // Floors, not exact counts: the sets shrink and grow with the product. A scan that matched nothing would also
            // report every baseline entry as stale and point at the wrong cause.
            Assert.True(scope.Count(t => typeof(IToolHandler).IsAssignableFrom(t)) >= 10, "Fewer than 10 IToolHandler types found.");
            Assert.True(scope.Count(t => t.Namespace?.StartsWith(McpNamespace, StringComparison.Ordinal) == true) >= 10, "Fewer than 10 MCP types found.");
        }

        // =============================================================================================
        // Must-fire controls: the detector reports a seeded violation, by name
        // =============================================================================================

        private const string Fixtures = "Spaarke.ArchTests.FacadesOnlyFixtures";

        [Fact(DisplayName = "FR-08 must-fire: an Api.Mcp type with a denied-component constructor parameter is reported by name")]
        public void MustFire_McpTypeWithDeniedConstructorParameter()
        {
            var scope = ScopeTypes(FixtureTypes(), FixtureMcpNamespace);

            var violations = Violations(scope);

            Assert.Contains($"{Fixtures}.Api.Mcp.McpToolWithAiInternalConstructor -> {RagComponent}", violations);
        }

        [Fact(DisplayName = "FR-08 must-fire: an IToolHandler with a denied type argument in a field is reported by name")]
        public void MustFire_HandlerWithDeniedFieldTypeArgument()
        {
            var violations = Violations(new[] { typeof(FacadesOnlyFixtures.Handlers.HandlerWithAiInternalField) });

            Assert.Equal(new[] { $"{Fixtures}.Handlers.HandlerWithAiInternalField -> {RagComponent}" }, violations);
        }

        [Fact(DisplayName = "FR-08 must-fire: an IToolHandler that reaches a denied type only at a call site (GetRequiredService<T>) is reported by name")]
        public void MustFire_HandlerWithDeniedTypeOnlyAtACallSite()
        {
            var violations = Violations(new[] { typeof(FacadesOnlyFixtures.Handlers.HandlerResolvingAiInternalAtCallTime) });

            Assert.Equal(new[] { $"{Fixtures}.Handlers.HandlerResolvingAiInternalAtCallTime -> {RagComponent}" }, violations);
        }

        [Fact(DisplayName = "FR-08 must-fire: a companion type alone (RagSearchResult) reports the component, and a handler using several of its types reports it once")]
        public void MustFire_CompanionTypeReportsTheComponentOnce()
        {
            var companionOnly = Violations(new[] { typeof(FacadesOnlyFixtures.Handlers.HandlerUsingOnlyACompanionType) });
            var several = Violations(new[] { typeof(FacadesOnlyFixtures.Handlers.HandlerUsingTheRetrieverAndItsResultTypes) });

            Assert.Equal(new[] { $"{Fixtures}.Handlers.HandlerUsingOnlyACompanionType -> {RagComponent}" }, companionOnly);
            Assert.Equal(new[] { $"{Fixtures}.Handlers.HandlerUsingTheRetrieverAndItsResultTypes -> {RagComponent}" }, several);
        }

        [Fact(DisplayName = "FR-08 must-fire: a seeded violation outside the baseline is a NEW VIOLATION naming the consumer and the component")]
        public void MustFire_SeededViolationIsReportedAsNew()
        {
            var violations = Violations(new[] { typeof(FacadesOnlyFixtures.Handlers.HandlerWithAiInternalField) });

            var problems = FindDrift(violations, new Dictionary<string, string>(StringComparer.Ordinal));

            var problem = Assert.Single(problems);
            Assert.StartsWith("NEW VIOLATION", problem, StringComparison.Ordinal);
            Assert.Contains(nameof(FacadesOnlyFixtures.Handlers.HandlerWithAiInternalField), problem, StringComparison.Ordinal);
            Assert.Contains(RagComponent, problem, StringComparison.Ordinal);
        }

        [Fact(DisplayName = "FR-08 must-fire: a stale baseline entry is reported, and an entry with a short or remover-less reason is reported")]
        public void MustFire_StaleBaselineEntryAndWeakReasons()
        {
            var staleBaseline = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [$"{AiNamespace}.Handlers.GoneHandler -> {RagComponent}"] = "was converged onto the facade by task 050",
            };

            var problems = FindDrift(Array.Empty<string>(), staleBaseline);
            Assert.Contains(problems, p => p.StartsWith("STALE BASELINE", StringComparison.Ordinal) && p.Contains("GoneHandler", StringComparison.Ordinal));

            var weak = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["a -> b"] = "task 050",                                            // short
                ["c -> d"] = "kept because the handler needs it for now, honestly", // long enough, names nobody
                ["e -> f"] = "converges onto the document search facade in task 050", // fine
            };

            var unexplained = UnexplainedEntries(weak, requireRemover: true);
            Assert.Equal(new[] { "a -> b", "c -> d" }, unexplained.OrderBy(k => k, StringComparer.Ordinal).ToArray());
        }

        // =============================================================================================
        // Must-not-fire controls: the detector stays silent on the sanctioned shape
        // =============================================================================================

        [Fact(DisplayName = "FR-08 must-not-fire: a handler using only PublicContracts, framework types and other AI-layer plumbing (IOpenAiClient) is not reported")]
        public void MustNotFire_HandlerUsingOnlyFacadesAndNonDeniedAiTypes()
        {
            var violations = Violations(new[]
            {
                typeof(FacadesOnlyFixtures.Handlers.FixtureHandlerBase),
                typeof(FacadesOnlyFixtures.Handlers.HandlerUsingOnlyFacades),
                typeof(FacadesOnlyFixtures.Handlers.HandlerUsingNonDeniedAiInternal),
            });

            Assert.Empty(violations);
        }

        [Fact(DisplayName = "FR-08 must-not-fire: an Api.Mcp type using only a PublicContracts facade is not reported")]
        public void MustNotFire_McpTypeUsingOnlyAFacade()
        {
            var violations = Violations(new[] { typeof(FacadesOnlyFixtures.Api.Mcp.McpToolUsingOnlyAFacade) });

            Assert.Empty(violations);
        }

        [Fact(DisplayName = "FR-08 must-not-fire: a type that is neither under Api.Mcp nor an IToolHandler is out of scope even when it depends on a denied type")]
        public void MustNotFire_TypeOutsideBothSetsIsNotSelected()
        {
            var scope = ScopeTypes(FixtureTypes(), FixtureMcpNamespace);

            Assert.DoesNotContain(typeof(FacadesOnlyFixtures.Other.NotAToolUsingAiInternal), scope);
            Assert.Contains(typeof(FacadesOnlyFixtures.Handlers.HandlerWithAiInternalField), scope);
            Assert.Contains(typeof(FacadesOnlyFixtures.Api.Mcp.McpToolWithAiInternalConstructor), scope);
        }

        [Fact(DisplayName = "FR-08 must-not-fire: a baseline pair that still occurs reports nothing")]
        public void MustNotFire_BaselinedPairStillOccurringIsSilent()
        {
            var violations = Violations(new[] { typeof(FacadesOnlyFixtures.Handlers.HandlerWithAiInternalField) });
            var baseline = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [$"{Fixtures}.Handlers.HandlerWithAiInternalField -> {RagComponent}"] = "converges in task 050",
            };

            Assert.Empty(FindDrift(violations, baseline));
        }

        // =============================================================================================
        // Machinery
        // =============================================================================================

        /// <summary>The namespace the control fixtures stand in for <c>Sprk.Bff.Api.Api.Mcp</c> with.</summary>
        private const string FixtureMcpNamespace = "Spaarke.ArchTests.FacadesOnlyFixtures.Api.Mcp";

        private static IEnumerable<Type> FixtureTypes() =>
            typeof(McpAndAssistantFacadesOnlyRatchetTests).Assembly.GetTypes()
                .Where(t => t.Namespace?.StartsWith("Spaarke.ArchTests.FacadesOnlyFixtures", StringComparison.Ordinal) == true);

        /// <summary>
        /// The consumers: outermost, non-interface types under <paramref name="mcpNamespace"/>, plus every outermost type
        /// implementing <see cref="IToolHandler"/>, in a stable order.
        /// </summary>
        private static List<Type> ScopeTypes(IEnumerable<Type> candidates, string mcpNamespace) =>
            candidates
                .Where(t => t.DeclaringType is null && !t.IsInterface)
                .Where(t => IsUnderNamespace(t, mcpNamespace) || typeof(IToolHandler).IsAssignableFrom(t))
                .OrderBy(t => t.FullName, StringComparer.Ordinal)
                .ToList();

        private static bool IsUnderNamespace(Type type, string prefix) =>
            type.Namespace is { } ns && (ns == prefix || ns.StartsWith(prefix + ".", StringComparison.Ordinal));

        /// <summary>An AI-internal type: in <c>Sprk.Bff.Api.Services.Ai</c> (any depth) but not under <c>PublicContracts</c>.</summary>
        private static bool IsAiInternal(Type type) =>
            IsUnderNamespace(type, AiNamespace) && !IsUnderNamespace(type, FacadeNamespace);

        /// <summary>"consumer -> component" for every denied component a type of <paramref name="scope"/> depends on, once each.</summary>
        private static List<string> Violations(IEnumerable<Type> scope)
        {
            var pairs = new List<string>();
            foreach (var consumer in scope)
            {
                var components = AiInternalDependencies(consumer)
                    .Where(Denied.ContainsKey)
                    .Select(d => Denied[d])
                    .Distinct(StringComparer.Ordinal);
                foreach (var component in components)
                {
                    pairs.Add($"{consumer.FullName} -> {component}");
                }
            }

            pairs.Sort(StringComparer.Ordinal);
            return pairs;
        }

        /// <summary>
        /// The drift between today's violations and the baseline: a pair in <paramref name="violations"/> but not in
        /// <paramref name="baseline"/> is a NEW VIOLATION; a baseline entry that does not occur is a STALE BASELINE.
        /// </summary>
        private static List<string> FindDrift(IReadOnlyCollection<string> violations, IReadOnlyDictionary<string, string> baseline)
        {
            var problems = new List<string>();
            var found = new HashSet<string>(violations, StringComparer.Ordinal);

            foreach (var pair in violations.Where(v => !baseline.ContainsKey(v)))
            {
                problems.Add($"NEW VIOLATION: {pair}");
            }

            foreach (var entry in baseline.Keys.Where(k => !found.Contains(k)).OrderBy(k => k, StringComparer.Ordinal))
            {
                problems.Add($"STALE BASELINE: {entry} no longer occurs. Delete its Baseline entry.");
            }

            return problems;
        }

        private static List<string> UnexplainedEntries(IReadOnlyDictionary<string, string> entries, bool requireRemover) =>
            entries
                .Where(kv => kv.Value.Trim().Length < MinReasonLength || (requireRemover && !NamesARemover.IsMatch(kv.Value)))
                .Select(kv => kv.Key)
                .ToList();

        /// <summary>
        /// The full names of the AI-internal types <paramref name="consumer"/> (with its nested and compiler-generated types)
        /// depends on, each named by its outermost type. See the class remarks for what counts.
        /// </summary>
        private static SortedSet<string> AiInternalDependencies(Type consumer)
        {
            var own = IlCallScan.WithNested(consumer).ToList();
            var seen = new HashSet<Type>();

            foreach (var type in own)
            {
                AddType(seen, type.BaseType);
                foreach (var @interface in type.GetInterfaces())
                {
                    AddType(seen, @interface);
                }

                foreach (var field in type.GetFields(Declared))
                {
                    AddType(seen, field.FieldType);
                }

                foreach (var body in IlCallScan.DeclaredBodies(type))
                {
                    AddSignature(seen, body);
                    foreach (var local in body.GetMethodBody()?.LocalVariables ?? [])
                    {
                        AddType(seen, local.LocalType);
                    }
                }
            }

            foreach (var reference in IlCallScan.MethodReferences(own))
            {
                AddSignature(seen, reference.Target);
            }

            foreach (var reference in IlCallScan.TypeReferences(own))
            {
                AddType(seen, reference.Target);
            }

            var names = new SortedSet<string>(StringComparer.Ordinal);
            foreach (var type in seen.Where(IsAiInternal))
            {
                var outermost = IlCallScan.Outermost(type);
                if (outermost != consumer)
                {
                    names.Add(outermost.FullName!);
                }
            }

            return names;
        }

        private static void AddSignature(ISet<Type> into, MethodBase method)
        {
            AddType(into, method.DeclaringType);
            foreach (var parameter in method.GetParameters())
            {
                AddType(into, parameter.ParameterType);
            }

            if (method is MethodInfo info)
            {
                AddType(into, info.ReturnType);
            }

            if (method.IsGenericMethod && !method.IsGenericMethodDefinition)
            {
                foreach (var argument in method.GetGenericArguments())
                {
                    AddType(into, argument);
                }
            }
        }

        /// <summary>Adds <paramref name="type"/> and, for an array, a by-ref or a generic instantiation, what it is made of.</summary>
        private static void AddType(ISet<Type> into, Type? type)
        {
            if (type is null)
            {
                return;
            }

            if (type.HasElementType)
            {
                AddType(into, type.GetElementType());
            }
            else if (type.IsGenericType && !type.IsGenericTypeDefinition)
            {
                AddType(into, type.GetGenericTypeDefinition());
                foreach (var argument in type.GetGenericArguments())
                {
                    AddType(into, argument);
                }
            }
            else if (!type.IsGenericParameter)
            {
                into.Add(type);
            }
        }
    }
}

// =================================================================================================
// Control fixtures: real compiled types, so the detector is proved on the same IL the guard reads.
// Each stands in for a scope member; none is registered or used by the product.
// =================================================================================================

namespace Spaarke.ArchTests.FacadesOnlyFixtures.Handlers
{
    using Sprk.Bff.Api.Services.Ai;
    using Sprk.Bff.Api.Services.Ai.PublicContracts;

    /// <summary>A minimal <see cref="IToolHandler"/>: only framework types in its signatures (a clean handler).</summary>
    internal class FixtureHandlerBase : IToolHandler
    {
        public string HandlerId => "fixture";

        public ToolHandlerMetadata Metadata => throw new NotSupportedException();

        public IReadOnlyList<ToolType> SupportedToolTypes => Array.Empty<ToolType>();

        public ToolValidationResult Validate(ToolExecutionContext context, AnalysisTool tool) => ToolValidationResult.Success();

        public Task<ToolResult> ExecuteAsync(ToolExecutionContext context, AnalysisTool tool, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    /// <summary>Violation by a FIELD whose type argument is AI-internal.</summary>
    internal sealed class HandlerWithAiInternalField : FixtureHandlerBase
    {
        public List<IRagService> Retrievers { get; } = new();
    }

    /// <summary>Violation visible only at a CALL SITE: no field, parameter or local names the type.</summary>
    internal sealed class HandlerResolvingAiInternalAtCallTime : FixtureHandlerBase
    {
        public object Resolve(IServiceProvider services) => services.GetRequiredService<IRagService>();
    }

    /// <summary>Violation by a companion type alone (a search result type), without the retriever itself.</summary>
    internal sealed class HandlerUsingOnlyACompanionType : FixtureHandlerBase
    {
        public RagSearchResult? Last { get; set; }
    }

    /// <summary>The retriever and two of its result types: one component, so ONE violation.</summary>
    internal sealed class HandlerUsingTheRetrieverAndItsResultTypes : FixtureHandlerBase
    {
        public IRagService? Retriever { get; set; }

        public RagSearchOptions? Options { get; set; }

        public RagSearchResponse? Response { get; set; }
    }

    /// <summary>Ordinary AI-layer plumbing that is NOT a denied component: the deny-list is not the literal "facades only" rule.</summary>
    internal sealed class HandlerUsingNonDeniedAiInternal : FixtureHandlerBase
    {
        public IOpenAiClient? Client { get; set; }

        public IScopeResolverService? Scopes { get; set; }
    }

    /// <summary>Sanctioned shape: a PublicContracts facade by constructor, field and call site.</summary>
    internal sealed class HandlerUsingOnlyFacades : FixtureHandlerBase
    {
        private readonly IBriefingAi _briefing;

        public HandlerUsingOnlyFacades(IBriefingAi briefing)
        {
            _briefing = briefing;
        }

        public IBriefingAi Briefing => _briefing;

        public object Resolve(IServiceProvider services) => services.GetRequiredService<IBriefingAi>();
    }
}

namespace Spaarke.ArchTests.FacadesOnlyFixtures.Api.Mcp
{
    using Sprk.Bff.Api.Services.Ai;
    using Sprk.Bff.Api.Services.Ai.PublicContracts;

    /// <summary>Violation by a constructor parameter, in a namespace the scope selector treats as the MCP namespace.</summary>
    internal sealed class McpToolWithAiInternalConstructor
    {
        public McpToolWithAiInternalConstructor(IRagService retriever)
        {
            _ = retriever;
        }
    }

    internal sealed class McpToolUsingOnlyAFacade
    {
        public McpToolUsingOnlyAFacade(IBriefingAi briefing)
        {
            _ = briefing;
        }
    }
}

namespace Spaarke.ArchTests.FacadesOnlyFixtures.Other
{
    using Sprk.Bff.Api.Services.Ai;

    /// <summary>Depends on an AI-internal type but is neither an MCP type nor a handler: the guard does not select it.</summary>
    internal sealed class NotAToolUsingAiInternal
    {
        public NotAToolUsingAiInternal(IRagService retriever)
        {
            _ = retriever;
        }
    }
}
