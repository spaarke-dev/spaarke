using System.Reflection;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authorization;
using Sprk.Bff.Api.Api.Mcp;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// THE MCP CREDIT (spaarkeai-mcp-bff-api-r1 task 021; design §8 B-7, B-8; spec FR-01, FR-02, FR-07; ADR-028 Amendment A10).
///
/// <para>An MCP route (<c>app.MapMcp("/mcp/{area}")</c>) has no handler of its own and takes no record id: the SDK's transport
/// dispatches a JSON-RPC call to a TOOL, and the tool decides what is read, as the caller. So the route cannot earn Rule A's
/// per-resource credit, and a waiver would describe it wrongly. It is credited instead by two ledgers, judged together:</para>
/// <list type="number">
/// <item><b><see cref="McpRoutes"/></b> — the route is listed, is a <c>MapMcp</c> registration, is not anonymous, carries
/// <c>.RequireAuthorization()</c> with NO named policy (the default workforce scheme: never <c>ExternalCollaboration</c>) and
/// <c>.RequireMcpConnectorToken()</c> (the A10 token rule), and has no waiver.</item>
/// <item><b><see cref="McpTools"/></b> — every class tagged <c>[McpArea]</c> / <c>[McpAreaAttribute]</c> in the BFF is listed, is
/// not <c>partial</c>, and carries <c>[Authorize]</c> on the class with exactly the ledger's policy (none = the default policy; a
/// literal or an <c>AuthPolicies</c> constant, anything else is unreadable), a policy in production's
/// <c>McpToolAuthorization.AllowedToolPolicies</c>, no authentication scheme or roles and no <c>[AllowAnonymous]</c>; builds the
/// tool from an unqualified method of its own class and never sets <c>Metadata</c> (the SDK enforces the handler's declaring
/// class's <c>[Authorize]</c>, or <c>Metadata</c>); sets <c>ReadOnly = true|false</c> and <c>Title =</c> explicitly; injects no type
/// declared under <c>Services/Ai/**</c> outside <c>PublicContracts</c> (ADR-013); and names its declared caller seam. A reflection
/// cross-check over the compiled BFF assembly (<see cref="McpToolReflectionViolations"/>) holds the same set, policy and ADR-013
/// rules where text cannot see (an alias, a split partial). No SDK tool, prompt or resource route that bypasses the catalog
/// (<see cref="McpSdkToolRegistration"/>) exists anywhere.</item>
/// </list>
/// <para>Every <c>.MapMcp(</c> registration must be in <see cref="McpRoutes"/> (<see cref="UnlistedMapMcpRoutes"/>), so no MCP route is
/// credited by a waiver.</para>
/// <para>The route counts as declared for Rule A only while BOTH ledgers are clean (<see cref="McpCreditedRoutes"/>). A tool that
/// breaks its rule therefore turns the route itself red.</para>
/// <para><b>Maintenance.</b> Adding a tool: add its class to <see cref="McpTools"/> — in its area's partial,
/// <c>RouteAuthorizationGuardTests.Mcp.{Area}.cs</c> (spaarkeai-mcp-bff-api-r2 task 020), never in this file — with its policy (one of
/// <c>McpToolAuthorization.AllowedToolPolicies</c>: "" for the default or "SystemAdmin"; widening that set is a production change
/// with its own review), the seam it calls as the caller (e.g. <c>IDecisionCapability</c>) and a reason of 60+ characters.
/// Adding an area: add its route to <see cref="McpRoutes"/> with the same chain. Never credit an MCP route with a waiver.
/// <b>Limits, stated:</b> the checks read TEXT. A seam named but not called passes; what each tool does with it is the
/// reviewer's to read, and the A10 suite (<c>tests/integration/auth/Mcp/McpAuthTests.cs</c>) proves the runtime behaviour.</para>
/// </summary>
public partial class RouteAuthorizationGuardTests
{
    private sealed record McpRoute(string Route, string Area, string Reason);

    /// <summary>One MCP tool. <paramref name="Policy"/> "" means bare <c>[Authorize]</c> (the default policy).</summary>
    private sealed record McpTool(string Class, string Policy, string Seam, string Reason);

    /// <summary>
    /// The ONLY policies an MCP tool may name (FR-07, B-7), read from production (<see cref="McpToolAuthorization.AllowedToolPolicies"/>),
    /// so the guard and the catalog share one allow-list. "" is bare <c>[Authorize]</c> (the DefaultPolicy).
    /// </summary>
    private static IReadOnlySet<string> McpAllowedPolicies => McpToolAuthorization.AllowedToolPolicies;

    private static readonly IReadOnlyList<McpRoute> McpRoutes = new[]
    {
        new McpRoute("POST /mcp/legal-operations", "legal-operations",
            "ADR-028 A10 (spaarkeai-mcp-bff-api-r1 task 021, FR-01/FR-02): the stateless MCP endpoint of the legal-operations area. "
            + "RequireAuthorization() on the default workforce scheme, then RequireMcpConnectorToken (McpToolAuthorization.cs: Spaarke "
            + "tenant, exact v2 issuer, aud = the BFF app, user_impersonation, a user; CIAM and A9 home tokens refused with 401 before any "
            + "tool runs). It takes no record id; each tool reads as the caller through the seam McpTools names."),
    };

    /// <summary>
    /// Every MCP tool row: the concatenation of the per-area ledger partials (spaarkeai-mcp-bff-api-r2 task 020), one file per area,
    /// <c>RouteAuthorizationGuardTests.Mcp.{Area}.cs</c>, so parallel tool tasks each edit their own list and never this file. A tool
    /// added in a new area needs its partial and its line here; a tool whose partial is not concatenated here is "missing from McpTools"
    /// and fails the guard. Built on first use (after the type initializer), so the partials' initialization order across files does not
    /// matter.
    /// </summary>
    private static IReadOnlyList<McpTool> McpTools => McpToolLedger.Value;

    private static readonly Lazy<IReadOnlyList<McpTool>> McpToolLedger = new(() => McpToolPartials.SelectMany(p => p.Rows).ToArray(),
        LazyThreadSafetyMode.ExecutionAndPublication);

    /// <summary>The per-area ledger partials, by area name.</summary>
    private static IEnumerable<(string Area, IReadOnlyList<McpTool> Rows)> McpToolPartials =>
    [
        ("Decisions", McpToolsDecisions),
        ("Search", McpToolsSearch),
        ("Documents", McpToolsDocuments),
        ("Playbooks", McpToolsPlaybooks),
        ("Analysis", McpToolsAnalysis),
        ("Tasks", McpToolsTasks),
        ("Portfolio", McpToolsPortfolio),
        ("Briefing", McpToolsBriefing),
        ("MatterSummary", McpToolsMatterSummary),
        ("Finance", McpToolsFinance),
        ("Email", McpToolsEmail),
        ("RecordsView", McpToolsRecordsView),
        ("RecordsLookup", McpToolsRecordsLookup),
        ("RecordsCreate", McpToolsRecordsCreate),
        ("RecordsUpdate", McpToolsRecordsUpdate),
        ("Agreements", McpToolsAgreements),
        ("Rules", McpToolsRules), // spaarke-rules-engine-r1 task 604
        ("Intake", McpToolsIntake), // spaarke-intake-pipeline-r1 task 044
        ("CardTest", McpToolsCardTest), // throwaway test branch
    ];

    private static readonly Regex McpToolClass = new(
        @"(?<attrs>(?:\[[^\[\]]*\]\s*)+)(?:(?:public|internal|private|protected|sealed|static|partial|file)\s+)*class\s+(?<name>[A-Za-z_]\w*)",
        RegexOptions.Compiled);

    private static readonly Regex McpAuthorizeAttribute = new(@"\bAuthorize\s*(?:\((?<args>[^)]*)\))?\s*[\],]", RegexOptions.Compiled);

    /// <summary>
    /// Any SDK route to a tool, prompt or resource that bypasses <c>McpToolCatalog</c> (and so the per-tool rule): an SDK attribute
    /// (<c>[McpServerTool]</c>, <c>[McpServerPrompt]</c>, <c>[McpServerResource]</c>, their <c>*Type</c> forms); a builder call
    /// (<c>.WithTools*</c>, <c>.WithPrompts*</c>, <c>.WithResources*</c>, <c>.With*Handler</c>); a raw handler on the server options
    /// (<c>McpServerHandlers</c>, <c>Handlers.XHandler =</c>, <c>CallToolHandler =</c> and the other list/call/read handlers); or a
    /// prompt or resource collection. 020/021's own code (<c>WithHttpTransport</c>, <c>AddAuthorizationFilters</c>,
    /// <c>ConfigureSessionOptions</c>, <c>serverOptions.ToolCollection = tools</c>) passes (<see cref="McpToolRule_Controls"/>).
    /// </summary>
    private static readonly Regex McpSdkToolRegistration = new(
        @"\.\s*With(?:Tools\w*|\w+Handler|Prompts\w*|Resources\w*)\s*[<(]"
        + @"|\[\s*McpServer(?:Tool|Prompt|Resource)(?:Type)?\b"
        + @"|\bMcpServerHandlers\b"
        + @"|\bHandlers\s*\.\s*\w+Handler\s*=(?!=)"
        + @"|\b(?:ListTools|CallTool|ListPrompts|GetPrompt|ListResources|ListResourceTemplates|ReadResource)Handler\s*=(?!=)"
        + @"|\b(?:Prompt|Resource)Collection\s*=(?!=)"
        // Task 030 review F5: once a non-null collection exists, adding to it is the same bypass.
        + @"|\b(?:Prompt|Resource)Collection\s*(?:\?\?=|!?\s*(?:\?\s*)?\.\s*(?:Add|TryAdd|Insert|AddRange)\b)"
        // A resource or prompt built by hand: sanctioned only inside a widget resource class (McpSdkBypassIn).
        + @"|\bMcpServer(?:Resource|Prompt)\s*\.\s*Create\s*(?:<[^;{}()]*>)?\s*\(",
        RegexOptions.Compiled);

    /// <summary>
    /// The ONE sanctioned resource registration (task 030, FR-12): in <c>Infrastructure/DI/McpModule.cs</c> only,
    /// <c>ResourceCollection = new McpServerResourceCollection { XWidgetResource.Instance, ... };</c>, anchored at the bypass match.
    /// Each item must also pass <see cref="McpWidgetResourceProblem"/>: a widget page is static HTML with no data, so it needs no
    /// per-tool rule — but only while it stays that shape.
    /// </summary>
    private static readonly Regex McpWidgetResourceCollection = new(
        @"\GResourceCollection\s*=\s*new\s+McpServerResourceCollection\s*\{\s*"
        + @"(?<items>[A-Za-z_]\w*WidgetResource\s*\.\s*Instance(?:\s*,\s*[A-Za-z_]\w*WidgetResource\s*\.\s*Instance)*)\s*,?\s*\}\s*;",
        RegexOptions.Compiled);

    /// <summary>
    /// Null when <paramref name="name"/> is a sanctioned widget resource: a <c>static class</c> under <c>Api/Mcp/</c> whose only
    /// <c>McpServerResource.Create</c> takes its own parameterless <c>Read</c> method, and which names no request, caller or service
    /// (so the page it serves cannot carry caller data). Otherwise the reason it is not.
    /// </summary>
    private static string? McpWidgetResourceProblem(IReadOnlyList<SourceUnit> bffUnits, string name)
    {
        var hits = bffUnits.SelectMany(u => u.Types.Where(t => t.Name == name).Select(t => (Unit: u, Type: t))).ToList();
        if (hits.Count != 1)
        {
            return $"{name} is declared {hits.Count} times in the BFF (expected once)";
        }

        var (unit, type) = hits[0];
        var body = unit.Code[type.BodyStart..type.BodyEnd];
        if (!unit.Path.StartsWith("Api/Mcp/", StringComparison.Ordinal))
        {
            return $"{name} is not under Api/Mcp/";
        }

        if (!Regex.IsMatch(unit.Code, @"\bstatic\s+(?:\w+\s+)*class\s+" + Regex.Escape(name) + @"\b"))
        {
            return $"{name} is not a static class";
        }

        var creates = McpServerResourceCreateCall.Matches(body);
        if (creates.Count != 1 || !Regex.IsMatch(body[(creates[0].Index + creates[0].Length)..], @"^\s*Read\s*,"))
        {
            return $"{name} must build exactly one McpServerResource.Create(Read, ...)";
        }

        var reads = unit.Methods.Where(m => m.Name == "Read" && m.NameIndex > type.BodyStart && m.NameIndex < type.BodyEnd).ToList();
        if (reads.Count != 1 || reads[0].Params.Count != 0)
        {
            return $"{name}.Read must be one parameterless method (a parameter is how the SDK injects the request, caller or services)";
        }

        foreach (var token in new[] { "HttpContext", "IHttpContextAccessor", "IServiceProvider", "RequestServices", "GetService", "GetRequiredService", "ClaimsPrincipal", "RequestContext" })
        {
            if (ContainsToken(body, token))
            {
                return $"{name} names {token}; a widget resource serves a static page and reads nothing as anyone";
            }
        }

        return null;
    }

    private static readonly Regex McpServerResourceCreateCall = new(@"\bMcpServerResource\s*\.\s*Create\s*\(", RegexOptions.Compiled);

    /// <summary>The first SDK bypass in <paramref name="unit"/> that is not the sanctioned widget collection, with its reason.</summary>
    private static (Match Match, string? Why)? McpSdkBypassIn(SourceUnit unit, IReadOnlyList<SourceUnit> bffUnits)
    {
        foreach (Match sdk in McpSdkToolRegistration.Matches(unit.Code))
        {
            // McpServerResource.Create inside a type that is itself a sanctioned widget resource is the widget's own page.
            if (sdk.Value.StartsWith("McpServerResource", StringComparison.Ordinal)
                && unit.TypeAt(sdk.Index) is { } owner
                && owner.Name.EndsWith("WidgetResource", StringComparison.Ordinal)
                && McpWidgetResourceProblem(bffUnits, owner.Name) is null)
            {
                continue;
            }

            var widget = unit.Path == "Infrastructure/DI/McpModule.cs" ? McpWidgetResourceCollection.Match(unit.Code, sdk.Index) : Match.Empty;
            if (!widget.Success)
            {
                return (sdk, null);
            }

            var items = Regex.Matches(widget.Groups["items"].Value, @"(?<name>[A-Za-z_]\w*WidgetResource)\s*\.\s*Instance").Select(i => i.Groups["name"].Value);
            if (items.Select(n => McpWidgetResourceProblem(bffUnits, n)).FirstOrDefault(p => p is not null) is { } problem)
            {
                return (sdk, problem);
            }
        }

        return null;
    }

    /// <summary>A tool class carrying the area attribute, in either spelling (an alias is caught by <see cref="McpToolReflectionViolations"/>).</summary>
    private static readonly Regex McpAreaAttributeUse = new(@"\bMcpArea(?:Attribute)?\s*\(", RegexOptions.Compiled);

    /// <summary>The handler argument of <c>McpServerTool.Create(...)</c>.</summary>
    private static readonly Regex McpServerToolCreateCall = new(@"\bMcpServerTool\s*\.\s*Create\s*\(", RegexOptions.Compiled);

    /// <summary>The <c>const string X = "...";</c> members of every type named <c>AuthPolicies</c> in <paramref name="units"/>.</summary>
    private static IReadOnlyDictionary<string, string> AuthPolicyConstantsOf(IEnumerable<SourceUnit> units)
    {
        var constants = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var unit in units)
        {
            foreach (var type in unit.Types.Where(t => t.Name == "AuthPolicies"))
            {
                foreach (Match c in AuthPolicyConstant.Matches(unit.Text[type.BodyStart..type.BodyEnd]))
                {
                    constants[c.Groups["name"].Value] = c.Groups["value"].Value;
                }
            }
        }

        return constants;
    }

    /// <summary>
    /// The simple names of every type declared under the BFF's <c>Services/Ai/**</c>, <c>PublicContracts</c> excepted (ADR-013).
    /// C# keywords are dropped: the shared scanner's type header reads a local named <c>record</c> followed by a keyword
    /// (<c>if (record is null)</c>, <c>record with { }</c>) as a declaration named <c>is</c> / <c>with</c>, and every tool body that
    /// wrote <c>x is null</c> then "used an AI-internal type" (task 023/024 finding F2, 2026-11-14). No type can be named a reserved
    /// keyword, and no Services/Ai type is named a contextual one, so nothing real is lost.
    /// </summary>
    private static IReadOnlySet<string> AiInternalTypeNames(IEnumerable<SourceUnit> bffUnits) =>
        bffUnits.Where(u => u.Path.StartsWith("Services/Ai/", StringComparison.Ordinal)
                            && !u.Path.StartsWith("Services/Ai/PublicContracts/", StringComparison.Ordinal))
            .SelectMany(u => u.Types.Select(t => t.Name))
            .Where(n => !IsCSharpKeyword(n))
            .ToHashSet(StringComparer.Ordinal);

    private static bool IsCSharpKeyword(string name) =>
        Microsoft.CodeAnalysis.CSharp.SyntaxFacts.GetKeywordKind(name) != Microsoft.CodeAnalysis.CSharp.SyntaxKind.None
        || Microsoft.CodeAnalysis.CSharp.SyntaxFacts.GetContextualKeywordKind(name) != Microsoft.CodeAnalysis.CSharp.SyntaxKind.None;

    /// <summary>
    /// Every violation of the MCP tool rule over <paramref name="bffUnits"/> (paths relative to the BFF root). The names of the tool
    /// classes the text finds go to <paramref name="found"/> when given (the reflection cross-check compares them).
    /// </summary>
    private static List<string> McpToolViolations(
        IReadOnlyList<SourceUnit> bffUnits, IReadOnlyList<McpTool> ledger, IReadOnlySet<string> aiTypeNames, ISet<string>? found = null)
    {
        var violations = new List<string>();
        found ??= new HashSet<string>(StringComparer.Ordinal);
        var policyConstants = AuthPolicyConstantsOf(bffUnits);

        foreach (var unit in bffUnits)
        {
            if (McpSdkBypassIn(unit, bffUnits) is { } bypass)
            {
                violations.Add($"{unit.Path}:{unit.LineOf(bypass.Match.Index)}: an SDK tool, prompt or resource registration ([McpServerTool], WithTools/WithPrompts/"
                               + "WithResources, With*Handler, server Handlers) bypasses McpToolCatalog and its per-tool rule; build the tool as an "
                               + "[McpArea] McpToolDefinition instead"
                               + (bypass.Why is null
                                   ? ". (A static widget page may be registered only as McpModule's ResourceCollection of XWidgetResource.Instance items.)"
                                   : $"; it is not a sanctioned widget resource: {bypass.Why}."));
            }

            foreach (Match m in McpToolClass.Matches(unit.Code))
            {
                var attrsCode = m.Groups["attrs"].Value;
                if (!McpAreaAttributeUse.IsMatch(attrsCode))
                {
                    continue;
                }

                var name = m.Groups["name"].Value;
                var at = $"{unit.Path}:{unit.LineOf(m.Index)} {name}";
                found.Add(name);
                var attrsText = unit.Text.Substring(m.Groups["attrs"].Index, m.Groups["attrs"].Length);
                var decl = unit.Types.FirstOrDefault(t => t.Name == name && t.BodyStart > m.Index);
                var body = decl is null ? string.Empty : unit.Code[decl.BodyStart..decl.BodyEnd];

                var entry = ledger.FirstOrDefault(t => t.Class == name);
                if (entry is null)
                {
                    violations.Add($"{at}: an MCP tool missing from McpTools — add it with its policy, caller seam and reason.");
                    continue;
                }

                // A split partial class could carry a second [Authorize] or the handler in a part this rule never reads.
                if (decl is { IsPartial: true } || Regex.IsMatch(m.Value, @"\bpartial\b"))
                {
                    violations.Add($"{at}: an MCP tool class may not be partial; declare it in one file so the rule reads all of it.");
                }

                var authorize = McpAuthorizeAttribute.Matches(attrsCode).ToList();
                if (authorize.Count != 1)
                {
                    violations.Add($"{at}: needs exactly one [Authorize] on the tool class (B-7); found {authorize.Count}.");
                }
                else
                {
                    var argsGroup = authorize[0].Groups["args"];
                    var argsText = attrsText.Substring(argsGroup.Index, argsGroup.Length);
                    var policy = McpToolPolicyOf(argsText, policyConstants, out var problem);
                    if (problem is not null)
                    {
                        violations.Add($"{at}: {problem}");
                    }
                    else if (!McpAllowedPolicies.Contains(policy!))
                    {
                        violations.Add($"{at}: [Authorize] names \"{policy}\", which is not in McpToolAuthorization.AllowedToolPolicies (FR-07, B-7).");
                    }
                    else if (!string.Equals(policy, entry.Policy, StringComparison.Ordinal))
                    {
                        violations.Add($"{at}: [Authorize] policy \"{policy}\" is not the ledger's \"{entry.Policy}\".");
                    }
                }

                if (ContainsToken(attrsCode, "AllowAnonymous") || ContainsToken(body, "AllowAnonymous"))
                {
                    violations.Add($"{at}: [AllowAnonymous] on an MCP tool (FR-02).");
                }

                // The SDK enforces the [Authorize] of the handler's DECLARING class, or McpServerToolCreateOptions.Metadata: either
                // could make it enforce a policy other than the class's own (the runtime check, ValidateTool, refuses the same).
                if (Regex.Match(body, @"\bMetadata\s*=(?!=)") is { Success: true } metadata)
                {
                    violations.Add($"{at}: sets McpServerToolCreateOptions.Metadata (line {unit.LineOf(decl!.BodyStart + metadata.Index)}); the SDK would "
                                   + "enforce that metadata instead of the class's [Authorize] (B-7).");
                }

                foreach (Match create in McpServerToolCreateCall.Matches(body))
                {
                    var open = create.Index + create.Length - 1;
                    var close = MatchClose(body, open);
                    var spans = close > open ? SplitTopLevel(body, open + 1, close) : new List<(int Start, int End)>();
                    var handler = spans.Count > 0 ? body[spans[0].Start..spans[0].End].Trim() : string.Empty;
                    var ownMethod = Regex.IsMatch(handler, @"^[A-Za-z_]\w*$")
                                    && unit.Methods.Any(x => x.Name == handler && x.NameIndex > decl!.BodyStart && x.NameIndex < decl.BodyEnd);
                    if (!ownMethod)
                    {
                        violations.Add($"{at}: McpServerTool.Create's handler '{handler}' is not an unqualified method group of {name}; the SDK takes "
                                       + "[Authorize] from the handler's declaring class, so a helper class's method (X.Method) or a lambda changes the policy (B-7).");
                    }
                }

                if (!Regex.IsMatch(body, @"\bReadOnly\s*=\s*(?:true|false)\b"))
                {
                    violations.Add($"{at}: does not set ReadOnly = true|false explicitly (FR-03, B-8).");
                }

                if (!Regex.IsMatch(body, @"\bTitle\s*="))
                {
                    violations.Add($"{at}: does not set a Title (FR-03, B-8).");
                }

                foreach (var aiType in aiTypeNames.Where(t => ContainsToken(body, t)).OrderBy(t => t, StringComparer.Ordinal))
                {
                    violations.Add($"{at}: uses {aiType}, an AI-internal type (Services/Ai/**); go through Services/Ai/PublicContracts (ADR-013).");
                }

                if (!ContainsToken(body, entry.Seam))
                {
                    violations.Add($"{at}: never names its ledger seam {entry.Seam}.");
                }
            }
        }

        foreach (var entry in ledger)
        {
            if (!found.Contains(entry.Class))
            {
                violations.Add($"McpTools {entry.Class}: no [McpArea] class of that name — delete the stale entry.");
            }

            if (entry.Reason.Trim().Length < 60)
            {
                violations.Add($"McpTools {entry.Class}: the reason is under 60 characters.");
            }

            if (!McpAllowedPolicies.Contains(entry.Policy))
            {
                violations.Add($"McpTools {entry.Class}: the ledger names \"{entry.Policy}\", which is not in McpToolAuthorization.AllowedToolPolicies (FR-07).");
            }
        }

        return violations;
    }

    /// <summary>
    /// The policy one <c>[Authorize(...)]</c> argument list names: "" for none, a string literal, or an <c>AuthPolicies.X</c>
    /// constant resolved from <paramref name="constants"/> (the way Rule A's sign-in resolver reads it). Anything else — another
    /// constant, an expression, <c>Roles</c>, <c>AuthenticationSchemes</c> — sets <paramref name="problem"/> and returns null, so a
    /// policy the guard cannot read never passes as the default policy.
    /// </summary>
    private static string? McpToolPolicyOf(string argsText, IReadOnlyDictionary<string, string> constants, out string? problem)
    {
        problem = null;
        string? policyExpression = null;
        foreach (var (start, end) in SplitTopLevel(argsText, 0, argsText.Length))
        {
            var arg = argsText[start..end].Trim();
            var named = Regex.Match(arg, @"^(?<name>[A-Za-z_]\w*)\s*=(?!=)\s*(?<expr>.*)$", RegexOptions.Singleline);
            if (!named.Success)
            {
                policyExpression = arg;
                continue;
            }

            switch (named.Groups["name"].Value)
            {
                case "Policy":
                    policyExpression = named.Groups["expr"].Value;
                    break;
                case "AuthenticationSchemes":
                    problem = "[Authorize] names an authentication scheme; MCP tools run on the A10 workforce scheme only.";
                    return null;
                default:
                    problem = $"[Authorize] sets {named.Groups["name"].Value}; an MCP tool's [Authorize] may name only a Policy (FR-07, B-7).";
                    return null;
            }
        }

        if (policyExpression is null)
        {
            return string.Empty;
        }

        var policy = ResolvePolicyName(policyExpression, constants);
        if (policy is null)
        {
            problem = $"[Authorize] policy '{policyExpression.Trim()}' is not a policy the guard can read; name it as a string literal or an AuthPolicies constant.";
        }

        return policy;
    }

    /// <summary>
    /// The reflection half of the tool rule, over the COMPILED types (<paramref name="types"/>; production: the BFF assembly): the
    /// types carrying <see cref="McpAreaAttribute"/> must be exactly the classes the text rule found (<paramref name="textFound"/>; an
    /// alias such as <c>using Area = ...McpAreaAttribute;</c> hides a tool from the text) and the ledger; each carries exactly one
    /// <c>[Authorize]</c> with the ledger's allow-listed policy, no scheme and no roles, and no anonymity attribute (a split partial
    /// class merges its parts' attributes here); and no parameter, field or property of the tool (or its nested types, such as
    /// closures) is a type from <c>Sprk.Bff.Api.Services.Ai</c> outside <c>PublicContracts</c> (ADR-013).
    /// </summary>
    private static List<string> McpToolReflectionViolations(IEnumerable<Type> types, IReadOnlySet<string> textFound, IReadOnlyList<McpTool> ledger)
    {
        var violations = new List<string>();
        var tagged = types.Where(t => t.GetCustomAttribute<McpAreaAttribute>(inherit: false) is not null).ToList();
        var taggedNames = tagged.Select(t => t.Name).ToHashSet(StringComparer.Ordinal);

        foreach (var name in taggedNames.Except(textFound).OrderBy(n => n, StringComparer.Ordinal))
        {
            violations.Add($"{name}: carries McpAreaAttribute in the compiled assembly, but the source rule cannot see it (an alias, or an "
                           + "attribute form the text rule does not read); tag it as [McpArea(...)] on the class.");
        }

        foreach (var name in textFound.Except(taggedNames).OrderBy(n => n, StringComparer.Ordinal))
        {
            violations.Add($"{name}: the source rule reads it as an [McpArea] tool, but no compiled type of that name carries McpAreaAttribute.");
        }

        foreach (var type in tagged.OrderBy(t => t.FullName, StringComparer.Ordinal))
        {
            var at = $"{type.FullName} (reflection)";
            var entry = ledger.FirstOrDefault(e => e.Class == type.Name);
            if (entry is null)
            {
                violations.Add($"{at}: an MCP tool missing from McpTools.");
            }

            var authorize = type.GetCustomAttributes(inherit: false).OfType<IAuthorizeData>().ToList();
            if (authorize.Count != 1)
            {
                violations.Add($"{at}: carries {authorize.Count} [Authorize] attributes; exactly one (B-7).");
            }
            else
            {
                var data = authorize[0];
                var policy = data.Policy ?? string.Empty;
                if (!string.IsNullOrEmpty(data.AuthenticationSchemes) || !string.IsNullOrEmpty(data.Roles))
                {
                    violations.Add($"{at}: [Authorize] names a scheme or roles; an MCP tool's [Authorize] may name only a Policy.");
                }

                if (!McpAllowedPolicies.Contains(policy))
                {
                    violations.Add($"{at}: [Authorize] names \"{policy}\", which is not in McpToolAuthorization.AllowedToolPolicies.");
                }
                else if (entry is not null && !string.Equals(policy, entry.Policy, StringComparison.Ordinal))
                {
                    violations.Add($"{at}: [Authorize] policy \"{policy}\" is not the ledger's \"{entry.Policy}\".");
                }
            }

            if (type.GetCustomAttributes(inherit: true).OfType<IAllowAnonymous>().Any())
            {
                violations.Add($"{at}: carries anonymity metadata (FR-02).");
            }

            foreach (var ai in McpToolMemberTypes(type).Where(IsAiInternal).Select(t => t.FullName).Distinct().OrderBy(n => n, StringComparer.Ordinal))
            {
                violations.Add($"{at}: uses {ai}, an AI-internal type (Services/Ai/**); go through Services/Ai/PublicContracts (ADR-013).");
            }
        }

        return violations;
    }

    private const BindingFlags McpDeclared = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly;

    /// <summary>Every type a tool's methods, constructors, fields and properties mention (generic arguments, arrays and refs unwrapped), nested types included.</summary>
    private static IEnumerable<Type> McpToolMemberTypes(Type type)
    {
        var mentioned = type.GetMethods(McpDeclared).SelectMany(m => m.GetParameters().Select(p => p.ParameterType).Append(m.ReturnType))
            .Concat(type.GetConstructors(McpDeclared).SelectMany(c => c.GetParameters().Select(p => p.ParameterType)))
            .Concat(type.GetFields(McpDeclared).Select(f => f.FieldType))
            .Concat(type.GetProperties(McpDeclared).Select(p => p.PropertyType));
        return mentioned.SelectMany(Unwrap).Concat(type.GetNestedTypes(McpDeclared).SelectMany(McpToolMemberTypes));

        static IEnumerable<Type> Unwrap(Type t)
        {
            if (t.HasElementType)
            {
                return Unwrap(t.GetElementType()!);
            }

            return t.IsGenericType ? t.GetGenericArguments().SelectMany(Unwrap).Prepend(t) : new[] { t };
        }
    }

    private static bool IsAiInternal(Type t)
    {
        var ns = t.Namespace ?? string.Empty;
        const string ai = "Sprk.Bff.Api.Services.Ai";
        const string contracts = ai + ".PublicContracts";
        var underAi = ns == ai || ns.StartsWith(ai + ".", StringComparison.Ordinal);
        var underContracts = ns == contracts || ns.StartsWith(contracts + ".", StringComparison.Ordinal);
        return underAi && !underContracts;
    }

    // ── ADR-013 across the WHOLE Api/Mcp tree (spaarkeai-mcp-bff-api-r2 task 022, verifier finding F2, 2026-11-26) ───────────────────
    // The tool rule above reads only [McpArea] classes, so a helper class beside the tools (SearchToolSupport) could use the AI-internal
    // ISemanticSearchService / IRecordSearchService and no rule saw it. Two scans close that, over EVERY .cs file and type under Api/Mcp:
    //   1. text: any mention of the Sprk.Bff.Api.Services.Ai namespace other than ...Services.Ai.PublicContracts, in a using, a
    //      `global using`, a `using static`, an alias (`using X = ...`), a relative `using Services.Ai...` or an inline qualified name;
    //   2. reflection: no parameter, field, property or return type of any type there (nested and closure types included) is a Services.Ai
    //      type outside PublicContracts (what text cannot see: a type reached through an alias or a global alias).
    // Baseline: none. The scan found no existing hit in r1's decision files (Api/Mcp/**); the only hits were task 022's own helper, now clean.
    // Enforced by: this scan (RealMcpToolViolations, which the MCP route credit depends on).

    /// <summary>
    /// The Services/Ai namespace, qualified from the BFF root (<c>Sprk.Bff.Api.Services.Ai</c>) or relative (<c>Services.Ai</c> inside
    /// the BFF's own namespace tree), NOT followed by <c>.PublicContracts</c>. <c>Services.AiFoo</c> is not the namespace.
    /// </summary>
    private static readonly Regex McpAiNamespaceReference = new(
        @"(?:(?<![\w.])Sprk\s*\.\s*Bff\s*\.\s*Api\s*\.\s*|(?<![\w.]))Services\s*\.\s*Ai\b(?!\s*\.\s*PublicContracts\b)",
        RegexOptions.Compiled);

    private static bool IsUnderMcpTree(string path) => path.StartsWith("Api/Mcp/", StringComparison.Ordinal);

    /// <summary>Every mention of the Services/Ai namespace (PublicContracts excepted) in a file under <c>Api/Mcp/</c> (comments and string literals are blanked by the lexer).</summary>
    private static List<string> McpAiNamespaceViolations(IEnumerable<SourceUnit> bffUnits)
    {
        var violations = new List<string>();
        foreach (var unit in bffUnits.Where(u => IsUnderMcpTree(u.Path)))
        {
            foreach (Match m in McpAiNamespaceReference.Matches(unit.Code))
            {
                violations.Add($"{unit.Path}:{unit.LineOf(m.Index)}: names the AI-internal namespace Services/Ai ('{Regex.Replace(m.Value, @"\s+", string.Empty)}'); "
                               + "nothing under Api/Mcp may, a helper class included: go through Services/Ai/PublicContracts, or have the REST-side filter resolve it (ADR-013).");
            }
        }

        return violations;
    }

    /// <summary>The types the widened reflection scan reads: every top-level type declared in <c>Sprk.Bff.Api.Api.Mcp</c> or below that is not itself a tool (tools have their own rule).</summary>
    private static List<Type> McpHelperTypesOf(IEnumerable<Type> assemblyTypes) =>
        assemblyTypes.Where(t => t.DeclaringType is null
                                 && (t.Namespace == "Sprk.Bff.Api.Api.Mcp" || (t.Namespace ?? string.Empty).StartsWith("Sprk.Bff.Api.Api.Mcp.", StringComparison.Ordinal))
                                 && t.GetCustomAttribute<McpAreaAttribute>(inherit: false) is null)
            .OrderBy(t => t.FullName, StringComparer.Ordinal)
            .ToList();

    /// <summary>Violations of "no AI-internal type in any member of <paramref name="helperTypes"/>" (see <see cref="McpHelperTypesOf"/>).</summary>
    private static List<string> McpHelperReflectionViolations(IEnumerable<Type> helperTypes)
    {
        var violations = new List<string>();
        foreach (var type in helperTypes)
        {
            foreach (var ai in McpToolMemberTypes(type).Where(IsAiInternal).Select(t => t.FullName).Distinct().OrderBy(n => n, StringComparer.Ordinal))
            {
                violations.Add($"{type.FullName} (reflection): uses {ai}, an AI-internal type (Services/Ai/**); nothing under Api/Mcp may (ADR-013).");
            }
        }

        return violations;
    }

    /// <summary>The live routes registered by <c>.MapMcp(</c> whose key <paramref name="ledger"/> does not list (none may sit under a waiver).</summary>
    private static List<string> UnlistedMapMcpRoutes(IEnumerable<Assessment> assessments, IReadOnlyList<McpRoute> ledger) =>
        assessments.Where(a => IsMapMcpRegistration(a.Route) && ledger.All(r => r.Route != a.Key))
            .Select(a => $"{a.Key} at {a.Route.File}:{a.Route.Line}")
            .ToList();

    private static bool IsMapMcpRegistration(RouteRegistration route)
    {
        var line = route.Unit is null ? string.Empty : route.Unit.Code.Split('\n').ElementAtOrDefault(route.Line - 1) ?? string.Empty;
        return Regex.IsMatch(line, @"\.\s*MapMcp\s*\(");
    }

    /// <summary>Null when <paramref name="assessment"/> earns the MCP credit under <paramref name="ledger"/>; otherwise why not.</summary>
    private static string? McpRouteCreditProblem(Assessment assessment, IReadOnlyList<McpRoute> ledger, int toolViolations, IReadOnlyList<Waiver> waivers)
    {
        var route = assessment.Route;
        var entry = ledger.FirstOrDefault(r => r.Route == route.Key);
        if (entry is null)
        {
            return "not in McpRoutes";
        }

        if (!IsMapMcpRegistration(route))
        {
            return "not a MapMcp registration";
        }

        if (route.Anonymous)
        {
            return "anonymous";
        }

        if (!route.Forms.Contains("RequireAuthorization()"))
        {
            return "no .RequireAuthorization() (the default workforce scheme)";
        }

        if (route.Forms.Any(f => NamedPolicyForm.IsMatch(f)))
        {
            return "a named policy on the route (MCP routes use the default workforce policy only; never ExternalCollaboration, FR-07)";
        }

        if (!route.Forms.Contains("RequireMcpConnectorToken"))
        {
            return "no .RequireMcpConnectorToken() (the ADR-028 A10 token rule)";
        }

        if (!route.Forms.Contains("RequireMcpOriginCheck"))
        {
            return "no .RequireMcpOriginCheck() (ISS-007 Host/Origin check, MCP transport DNS-rebinding guard)";
        }

        if (waivers.Any(w => w.Route == route.Key))
        {
            return "it also carries a waiver; an MCP route is declared by McpRoutes alone";
        }

        if (entry.Reason.Trim().Length < 60 || !entry.Reason.Contains("A10", StringComparison.Ordinal))
        {
            return "the McpRoutes reason must be 60+ characters and cite ADR-028 A10";
        }

        return toolViolations == 0 ? null : $"{toolViolations} MCP tool violation(s) (McpToolViolations)";
    }

    // The text rule over the BFF source, then the reflection cross-check over the compiled BFF assembly.
    private static readonly Lazy<IReadOnlyList<string>> RealMcpToolViolations = new(() =>
    {
        var found = new HashSet<string>(StringComparer.Ordinal);
        var violations = McpToolViolations(Real.Set.Units, McpTools, AiInternalTypeNames(Real.Set.Units), found);
        violations.AddRange(McpToolReflectionViolations(typeof(McpToolDefinition).Assembly.GetTypes(), found, McpTools));
        violations.AddRange(McpAiNamespaceViolations(Real.Set.Units));
        violations.AddRange(McpHelperReflectionViolations(McpHelperTypesOf(typeof(McpToolDefinition).Assembly.GetTypes())));
        return violations;
    }, LazyThreadSafetyMode.ExecutionAndPublication);

    /// <summary>The live routes the MCP credit holds for — what Rule A counts as declared.</summary>
    private static readonly Lazy<IReadOnlySet<string>> McpCreditedRoutes = new(() =>
        RealAssessments.Value
            .Where(a => McpRouteCreditProblem(a, McpRoutes, RealMcpToolViolations.Value.Count, Waivers) is null)
            .Select(a => a.Key)
            .ToHashSet(StringComparer.Ordinal), LazyThreadSafetyMode.ExecutionAndPublication);

    // ── the real ledgers ────────────────────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "spaarkeai-mcp-bff-api-r1 task 021: every MCP route and tool is in its ledger, and the MCP credit holds for every listed route")]
    public void EveryMcpRouteAndToolIsDeclared()
    {
        var violations = RealMcpToolViolations.Value.ToList();

        // Every MapMcp registration is in McpRoutes, so none can be credited by a waiver instead (fix round 1, K1).
        violations.AddRange(UnlistedMapMcpRoutes(RealAssessments.Value, McpRoutes)
            .Select(r => $"{r}: a MapMcp route missing from McpRoutes — list it there; never credit an MCP route with a waiver."));

        foreach (var entry in McpRoutes)
        {
            var live = RealAssessments.Value.Where(a => a.Key == entry.Route).ToList();
            if (live.Count != 1)
            {
                violations.Add($"McpRoutes {entry.Route}: {live.Count} live registrations (expected exactly 1).");
                continue;
            }

            if (McpRouteCreditProblem(live[0], McpRoutes, RealMcpToolViolations.Value.Count, Waivers) is { } why)
            {
                violations.Add($"McpRoutes {entry.Route} at {live[0].Route.File}:{live[0].Route.Line}: the MCP credit does not hold — {why}.");
            }
        }

        Assert.True(violations.Count == 0, "MCP routes and tools (B-7, B-8, FR-07):\n" + string.Join("\n", violations));
        Assert.Equal(McpRoutes.Select(r => r.Route).OrderBy(r => r, StringComparer.Ordinal), McpCreditedRoutes.Value.OrderBy(r => r, StringComparer.Ordinal));
        Assert.DoesNotContain(Waivers, w => w.Route.StartsWith("POST /mcp/", StringComparison.Ordinal));
    }

    // ── controls ──────────────────────────────────────────────────────────────────────────────────────────────

    private const string McpRouteFixtureKey = "POST /mcp/zz-fixture";

    private static readonly IReadOnlyList<McpRoute> McpRouteFixtureLedger = new[]
    {
        new McpRoute(McpRouteFixtureKey, "zz-fixture",
            "Seeded by the MCP credit controls: ADR-028 A10 fixture route, RequireAuthorization() then RequireMcpConnectorToken."),
    };

    private static Assessment McpFixtureRoute(string chain)
    {
        var routes = ScanFixtures(new[]
        {
            ("Api/Mcp/FakeMcpEndpoints.cs",
                "public static class FakeMcpEndpoints\n{\n    public const string Route = \"/mcp/zz-fixture\";\n\n"
                + "    public static void MapFakeMcp(this WebApplication app)\n    {\n"
                + "        app.MapMcp(Route)" + chain + ";\n    }\n}"),
            ("Program.cs", "var app = builder.Build();\napp.MapFakeMcp();"),
        }, "Api/Mcp/FakeMcpEndpoints.cs");
        var route = Assert.Single(routes);
        Assert.False(route.Unparseable, route.Problem);
        return Assess(route, Array.Empty<HandlerDecision>());
    }

    [Fact(DisplayName = "task 021 controls: the MCP route credit holds only for MapMcp + RequireAuthorization() + RequireMcpConnectorToken, no named policy, no waiver, clean tools")]
    public void McpRouteCredit_Controls()
    {
        const string sanctioned = ".RequireAuthorization().RequireMcpConnectorToken().RequireMcpOriginCheck().AddEndpointFilter(DisableResponseBufferingAsync)";

        // MUST NOT FIRE: the real chain shape, listed, clean tools, no waiver.
        Assert.Null(McpRouteCreditProblem(McpFixtureRoute(sanctioned), McpRouteFixtureLedger, 0, Array.Empty<Waiver>()));

        // MUST FIRE, one cause each.
        Assert.Equal("not in McpRoutes", McpRouteCreditProblem(McpFixtureRoute(sanctioned), Array.Empty<McpRoute>(), 0, Array.Empty<Waiver>()));
        Assert.StartsWith("no .RequireAuthorization()", McpRouteCreditProblem(McpFixtureRoute(".RequireMcpConnectorToken().RequireMcpOriginCheck()"), McpRouteFixtureLedger, 0, Array.Empty<Waiver>()));
        Assert.StartsWith("no .RequireMcpConnectorToken()", McpRouteCreditProblem(McpFixtureRoute(".RequireAuthorization().RequireMcpOriginCheck()"), McpRouteFixtureLedger, 0, Array.Empty<Waiver>()));
        // ISS-007 (#2835): a MapMcp chain without the Host/Origin check is refused (must fire); the sanctioned chain above carries it (must not fire).
        Assert.Equal(
            "no .RequireMcpOriginCheck() (ISS-007 Host/Origin check, MCP transport DNS-rebinding guard)",
            McpRouteCreditProblem(McpFixtureRoute(".RequireAuthorization().RequireMcpConnectorToken().AddEndpointFilter(DisableResponseBufferingAsync)"),
                McpRouteFixtureLedger, 0, Array.Empty<Waiver>()));
        Assert.StartsWith("a named policy", McpRouteCreditProblem(
            McpFixtureRoute(".RequireAuthorization(\"ExternalCollaboration\").RequireAuthorization().RequireMcpConnectorToken().RequireMcpOriginCheck()"),
            McpRouteFixtureLedger, 0, Array.Empty<Waiver>()));
        Assert.StartsWith("it also carries a waiver", McpRouteCreditProblem(McpFixtureRoute(sanctioned), McpRouteFixtureLedger, 0,
            new[] { Pending(McpRouteFixtureKey, "UNOWNED-NEW", Gap.NoDecision, "Seeded by McpRouteCredit_Controls: a waiver beside the MCP ledger entry.") }));
        Assert.Contains("MCP tool violation", McpRouteCreditProblem(McpFixtureRoute(sanctioned), McpRouteFixtureLedger, 1, Array.Empty<Waiver>()));
        Assert.Contains("cite ADR-028 A10", McpRouteCreditProblem(McpFixtureRoute(sanctioned),
            new[] { new McpRoute(McpRouteFixtureKey, "zz-fixture", "A reason long enough to pass the length rule but citing no amendment at all.") }, 0, Array.Empty<Waiver>()));

        // RequireMcpConnectorToken is classified (NotAuthorizationForms) and is not a credited per-resource form: without the MCP
        // credit the route is still Credit.None, so Rule A names it.
        Assert.Equal(Credit.None, McpFixtureRoute(sanctioned).Credit);
    }

    [Fact(DisplayName = "task 021 seeding proof: removing any of the three gates from the REAL McpEndpoints.cs chain makes the MCP credit fail")]
    public void McpRouteCredit_SeedingProof_OnTheRealSource()
    {
        var raw = ReadRepoFile("src/server/api/Sprk.Bff.Api/Api/Mcp/McpEndpoints.cs")!;
        Assert.Contains(".RequireMcpConnectorToken()", raw, StringComparison.Ordinal);
        Assert.Contains(".RequireMcpOriginCheck()", raw, StringComparison.Ordinal);

        string? ProblemFor(string source)
        {
            var route = Assert.Single(
                ScanFixtures(new[] { ("Api/Mcp/McpEndpoints.cs", source), ("Program.cs", "var app = builder.Build();\napp.MapMcpEndpoints();") }, "Api/Mcp/McpEndpoints.cs"),
                r => r.Key == "POST /mcp/legal-operations");
            return McpRouteCreditProblem(Assess(route, Array.Empty<HandlerDecision>()), McpRoutes, 0, Array.Empty<Waiver>());
        }

        Assert.Null(ProblemFor(raw));
        Assert.StartsWith("no .RequireMcpConnectorToken()", ProblemFor(raw.Replace(".RequireMcpConnectorToken()", string.Empty, StringComparison.Ordinal)));
        Assert.StartsWith("no .RequireMcpOriginCheck()", ProblemFor(raw.Replace(".RequireMcpOriginCheck()", string.Empty, StringComparison.Ordinal)));
        Assert.StartsWith("no .RequireAuthorization()", ProblemFor(Regex.Replace(raw, @"\.RequireAuthorization\(\)\s*", string.Empty)));
    }

    private const string McpToolFixtureHeader = "using Microsoft.AspNetCore.Authorization;\nnamespace Sprk.Bff.Api.Api.Mcp.LegalOperations;\n\n";

    private static string McpToolFixture(
        string attributes, string options = "ReadOnly = true, Title = \"Show\"", string parameters = "IDecisionCapability capability",
        string handler = "Run", string modifiers = "internal sealed") =>
        McpToolFixtureHeader
        + attributes + "\n" + modifiers + " class FakeShowTool : McpToolDefinition\n{\n"
        + "    public override McpServerTool Create(IServiceProvider services) =>\n"
        + "        McpServerTool.Create(" + handler + ", new McpServerToolCreateOptions { Services = services, Name = \"fake_show\", " + options + " });\n\n"
        + "    private static string Run(" + parameters + ") => \"x\";\n}\n";

    private static List<string> McpToolFixtureViolations(string source, string policy = "", IReadOnlyList<SourceUnit>? extra = null)
    {
        var units = new List<SourceUnit> { new("Api/Mcp/LegalOperations/FakeShowTool.cs", source) };
        units.AddRange(extra ?? Array.Empty<SourceUnit>());
        var ai = AiInternalTypeNames(units);
        return McpToolViolations(units, new[] { new McpTool("FakeShowTool", policy, "IDecisionCapability",
            "Seeded by the MCP tool controls: reads the caller's decisions through IDecisionCapability as the caller.") }, ai);
    }

    private static void Fires(List<string> violations, string expected) =>
        Assert.True(violations.Any(v => v.Contains(expected, StringComparison.Ordinal)),
            $"expected a violation containing '{expected}'; got:\n" + string.Join("\n", violations));

    // A property, not a static field: the scanner's regexes are static fields of other partial files, and static initialisation
    // order across partial files is undefined (a field here ran before them: NullReferenceException in the type initializer).
    private static SourceUnit McpFixtureAuthPolicies => new("Infrastructure/Authentication/AuthPolicies.cs",
        "namespace X;\npublic static class AuthPolicies\n{\n    public const string ExternalCollaboration = \"ExternalCollaboration\";\n"
        + "    public const string AdminAlias = \"SystemAdmin\";\n}\n");

    [Fact(DisplayName = "task 021 controls: the tool rule fires on each broken shape and not on the sanctioned one")]
    public void McpToolRule_Controls()
    {
        const string area = "[McpArea(McpEndpoints.LegalOperationsArea)]\n";
        var aiUnit = new SourceUnit("Services/Ai/Chat/ChatSessionManager.cs", "namespace X;\npublic sealed class ChatSessionManager { }\n");
        var publicContract = new SourceUnit("Services/Ai/PublicContracts/IAiSummaryFacade.cs", "namespace X;\npublic interface IAiSummaryFacade { }\n");

        // MUST NOT FIRE: [Authorize] (default policy) or the allow-listed SystemAdmin (as a literal, positionally, or through an
        // AuthPolicies constant); explicit ReadOnly and Title; the handler an unqualified method of the class; the seam; a
        // PublicContracts facade.
        Assert.Empty(McpToolFixtureViolations(McpToolFixture(area + "[Authorize]")));
        Assert.Empty(McpToolFixtureViolations(McpToolFixture(area + "[Authorize(Policy = \"SystemAdmin\")]"), policy: "SystemAdmin"));
        Assert.Empty(McpToolFixtureViolations(McpToolFixture(area + "[Authorize(\"SystemAdmin\")]"), policy: "SystemAdmin"));
        Assert.Empty(McpToolFixtureViolations(McpToolFixture(area + "[Authorize(Policy = AuthPolicies.AdminAlias)]"), policy: "SystemAdmin",
            extra: new[] { McpFixtureAuthPolicies }));
        Assert.Empty(McpToolFixtureViolations(McpToolFixture("[McpAreaAttribute(McpEndpoints.LegalOperationsArea)]\n[Authorize]")));
        Assert.Empty(McpToolFixtureViolations(McpToolFixture(area + "[Authorize]", parameters: "IDecisionCapability capability, IAiSummaryFacade summary"),
            extra: new[] { aiUnit, publicContract }));

        // F2 (2026-11-14): a Services/Ai local named `record` before `is` / `with` must not make `is` / `with` an AI-internal type,
        // so a tool body using `x is null` or `x with { }` passes. The keyword-bearing unit is seeded; the real type in it still fires.
        var recordLocal = new SourceUnit("Services/Ai/Chat/RecordLocalHolder.cs",
            "namespace X;\npublic sealed class RecordLocalHolder\n{\n    public static bool Run(object? record)\n    {\n"
            + "        var ok = record is { } r;\n        var copy = record with { };\n        return ok;\n    }\n}\n");
        Assert.Contains(recordLocal.Types, t => t.Name == "is");   // the scanner's misread this guards against is really seeded
        Assert.DoesNotContain("is", AiInternalTypeNames(new[] { recordLocal }));
        Assert.DoesNotContain("with", AiInternalTypeNames(new[] { recordLocal }));
        Assert.Contains("RecordLocalHolder", AiInternalTypeNames(new[] { recordLocal }));
        Assert.Empty(McpToolFixtureViolations(
            McpToolFixture(area + "[Authorize]").Replace("=> \"x\";", "=> capability is null ? \"x\" : \"y\";", StringComparison.Ordinal),
            extra: new[] { recordLocal }));
        Fires(McpToolFixtureViolations(McpToolFixture(area + "[Authorize]", parameters: "IDecisionCapability capability, RecordLocalHolder h"),
            extra: new[] { recordLocal }), "uses RecordLocalHolder, an AI-internal type");

        // MUST FIRE, one cause each.
        Fires(McpToolFixtureViolations(McpToolFixture(area)), "needs exactly one [Authorize]");
        Fires(McpToolFixtureViolations(McpToolFixture(area + "[Authorize]\n[AllowAnonymous]")), "[AllowAnonymous]");
        Fires(McpToolFixtureViolations(McpToolFixture(area + "[Authorize(Policy = \"ExternalCollaboration\")]"), policy: "ExternalCollaboration"),
            "not in McpToolAuthorization.AllowedToolPolicies");
        Fires(McpToolFixtureViolations(McpToolFixture(area + "[Authorize(Policy = AuthPolicies.ExternalCollaboration)]"), extra: new[] { McpFixtureAuthPolicies }),
            "names \"ExternalCollaboration\", which is not in McpToolAuthorization.AllowedToolPolicies");
        Fires(McpToolFixtureViolations(McpToolFixture(area + "[Authorize(AuthenticationSchemes = \"Ciam\")]")), "authentication scheme");
        Fires(McpToolFixtureViolations(McpToolFixture(area + "[Authorize(Policy = \"SystemAdmin\")]")), "is not the ledger's");
        Fires(McpToolFixtureViolations(McpToolFixture(area + "[Authorize]", options: "Title = \"Show\"")), "ReadOnly = true|false");
        Fires(McpToolFixtureViolations(McpToolFixture(area + "[Authorize]", options: "ReadOnly = true")), "does not set a Title");
        Fires(McpToolFixtureViolations(McpToolFixture(area + "[Authorize]", parameters: "IDecisionCapability capability, ChatSessionManager chat"),
            extra: new[] { aiUnit }), "uses ChatSessionManager, an AI-internal type");
        Fires(McpToolFixtureViolations(McpToolFixture(area + "[Authorize]", parameters: "IHttpContextAccessor accessor")), "never names its ledger seam");
        Fires(McpToolViolations(new[] { new SourceUnit("Api/Mcp/LegalOperations/FakeShowTool.cs", McpToolFixture(area + "[Authorize]")) },
            Array.Empty<McpTool>(), new HashSet<string>()), "missing from McpTools");
        Fires(McpToolViolations(Array.Empty<SourceUnit>(), new[] { new McpTool("GoneTool", "", "IDecisionCapability",
            "Seeded by the MCP tool controls: a ledger entry whose tool class no longer exists in source.") }, new HashSet<string>()), "stale entry");

        // Fix round 1, F4 (item 1): the SDK enforces the handler's DECLARING class's [Authorize], or Metadata.
        Fires(McpToolFixtureViolations(McpToolFixture(area + "[Authorize(Policy = \"SystemAdmin\")]", handler: "Helpers.Run"), policy: "SystemAdmin"),
            "is not an unqualified method group of FakeShowTool");
        Fires(McpToolFixtureViolations(McpToolFixture(area + "[Authorize]", handler: "() => \"x\"")), "is not an unqualified method group of FakeShowTool");
        Fires(McpToolFixtureViolations(McpToolFixture(area + "[Authorize]", handler: "Missing")), "is not an unqualified method group of FakeShowTool");
        Fires(McpToolFixtureViolations(McpToolFixture(area + "[Authorize(Policy = \"SystemAdmin\")]",
            options: "ReadOnly = true, Title = \"Show\", Metadata = [new AuthorizeAttribute()]"), policy: "SystemAdmin"), "sets McpServerToolCreateOptions.Metadata");

        // Fix round 1, F3 (item 2): the long attribute spelling is a tool; a partial tool class is refused.
        Fires(McpToolViolations(new[] { new SourceUnit("Api/Mcp/LegalOperations/FakeShowTool.cs",
            McpToolFixture("[McpAreaAttribute(McpEndpoints.LegalOperationsArea)]\n[Authorize]")) }, Array.Empty<McpTool>(), new HashSet<string>()), "missing from McpTools");
        Fires(McpToolFixtureViolations(McpToolFixture(area + "[Authorize]", modifiers: "internal sealed partial")), "may not be partial");

        // Fix round 1, F3 (item 3): a policy the guard cannot read never passes as the default policy.
        Fires(McpToolFixtureViolations(McpToolFixture(area + "[Authorize(Policy = SomeConst)]")), "is not a policy the guard can read");
        Fires(McpToolFixtureViolations(McpToolFixture(area + "[Authorize(Policy = AuthPolicies.ExternalCollaboration)]")), "is not a policy the guard can read");
        Fires(McpToolFixtureViolations(McpToolFixture(area + "[Authorize(Roles = \"SystemAdmin\")]")), "may name only a Policy");

        // Fix round 1, F4 (item 4): an allow-list, read from production, on the class and on the ledger.
        Fires(McpToolFixtureViolations(McpToolFixture(area + "[Authorize(Policy = \"SomeOtherWorkforcePolicy\")]"), policy: "SomeOtherWorkforcePolicy"),
            "names \"SomeOtherWorkforcePolicy\", which is not in McpToolAuthorization.AllowedToolPolicies");
        Fires(McpToolFixtureViolations(McpToolFixture(area + "[Authorize(Policy = \"SomeOtherWorkforcePolicy\")]"), policy: "SomeOtherWorkforcePolicy"),
            "McpTools FakeShowTool: the ledger names \"SomeOtherWorkforcePolicy\"");

        // A class without [McpArea] is not a tool (the A10 suite's tool-shape fixtures live in tests, never in the BFF).
        Assert.Empty(McpToolViolations(new[] { new SourceUnit("Api/Mcp/Other.cs", "[Authorize]\ninternal sealed class NotATool { }\n") },
            Array.Empty<McpTool>(), new HashSet<string>()));
    }

    [Fact(DisplayName = "task 021 fix round 1 controls: every SDK route to a tool, prompt or resource outside McpToolCatalog fires; 020/021's own MCP code does not")]
    public void McpSdkBypass_Controls()
    {
        static List<string> Scan(string path, string source) =>
            McpToolViolations(new[] { new SourceUnit(path, source) }, Array.Empty<McpTool>(), new HashSet<string>());

        // MUST FIRE, one shape each.
        foreach (var bypass in new[]
                 {
                     "public static class Bad\n{\n    [McpServerTool(ReadOnly = true)]\n    public static string Run() => \"x\";\n}\n",
                     "[McpServerToolType]\npublic static class Bad { }\n",
                     "public static class Bad\n{\n    [McpServerPrompt]\n    public static string Prompt() => \"x\";\n}\n",
                     "public static class Bad\n{\n    [McpServerResource(UriTemplate = \"x://y\")]\n    public static string Res() => \"x\";\n}\n",
                     "services.AddMcpServer().WithToolsFromAssembly();",
                     "services.AddMcpServer().WithTools<BadTools>();",
                     "services.AddMcpServer().WithPrompts<BadPrompts>();",
                     "services.AddMcpServer().WithPromptsFromAssembly();",
                     "services.AddMcpServer().WithResources<BadResources>();",
                     "services.AddMcpServer().WithCallToolHandler((ctx, ct) => default);",
                     "services.AddMcpServer().WithListToolsHandler((ctx, ct) => default);",
                     "o.Handlers.CallToolHandler = (ctx, ct) => default;",
                     "o.Handlers = new McpServerHandlers();",
                     "o.Handlers = new() { CallToolHandler = (ctx, ct) => default };",
                     "serverOptions.PromptCollection = prompts;",
                     // Task 030 review F5: adding to an existing collection, or building a resource or prompt by hand.
                     "serverOptions.ResourceCollection.Add(McpServerResource.Create((RequestContext<ReadResourceRequestParams> r, IServiceProvider sp) => \"x\"));",
                     "serverOptions.ResourceCollection ??= resources;",
                     "serverOptions.ResourceCollection!.TryAdd(resource);",
                     "serverOptions.ResourceCollection?.Add(resource);",
                     "serverOptions.PromptCollection ??= prompts;",
                     "serverOptions.PromptCollection.Add(prompt);",
                     "var r = McpServerResource.Create(Read, new McpServerResourceCreateOptions());",
                     "var p = McpServerPrompt.Create(() => \"x\");",
                     "var g = McpServerResource.Create<FakeResourceType>(new McpServerResourceCreateOptions());",
                 })
        {
            Fires(Scan("Infrastructure/DI/Bad.cs", bypass), "bypasses McpToolCatalog");
        }

        // MUST NOT FIRE: the real McpModule (WithHttpTransport, AddAuthorizationFilters, ConfigureSessionOptions, ToolCollection, and
        // task 030's ResourceCollection of the real DecisionsWidgetResource and, since r2 task 034, BriefingWidgetResource and, since task 035, SearchResultsWidgetResource and, since task 037c, PlaybookRunWidgetResource and, since task 040, EmailComposeWidgetResource and, since r3 task 012, RecordCardWidgetResource and, since r3 task 029, RecordCreateWidgetResource and, since intake task 044, SubmitRequestWidgetResource), the catalog, the endpoints and
        // the widget classes themselves.
        var widgetUnits = new[]
        {
            "Api/Mcp/LegalOperations/DecisionsWidgetResource.cs",
            "Api/Mcp/LegalOperations/Briefing/BriefingWidgetResource.cs",
            "Api/Mcp/LegalOperations/Search/SearchResultsWidgetResource.cs",
            "Api/Mcp/LegalOperations/Playbooks/PlaybookRunWidgetResource.cs",
            "Api/Mcp/LegalOperations/Email/EmailComposeWidgetResource.cs",
            "Api/Mcp/LegalOperations/Records/RecordCardWidgetResource.cs",
            "Api/Mcp/LegalOperations/Records/RecordCreateWidgetResource.cs",
            "Api/Mcp/LegalOperations/Intake/SubmitRequestWidgetResource.cs",
            "Api/Mcp/LegalOperations/CardTest/CardTestWidgetResource.cs", // throwaway test branch
        }
            .Select(p => new SourceUnit(p, ReadRepoFile("src/server/api/Sprk.Bff.Api/" + p)!))
            .ToArray();
        foreach (var path in new[] { "Infrastructure/DI/McpModule.cs", "Api/Mcp/McpToolCatalog.cs", "Api/Mcp/McpEndpoints.cs", "Api/Mcp/McpToolAuthorization.cs" })
        {
            var source = ReadRepoFile("src/server/api/Sprk.Bff.Api/" + path)!;
            Assert.Empty(McpToolViolations(new[] { new SourceUnit(path, source) }.Concat(widgetUnits).ToArray(), Array.Empty<McpTool>(), new HashSet<string>()));
        }

        Assert.Contains("ConfigureSessionOptions", ReadRepoFile("src/server/api/Sprk.Bff.Api/Infrastructure/DI/McpModule.cs")!, StringComparison.Ordinal);
        Assert.Matches(@"ResourceCollection = new McpServerResourceCollection\s*\{\s*DecisionsWidgetResource\.Instance,\s*BriefingWidgetResource\.Instance,\s*SearchResultsWidgetResource\.Instance,\s*PlaybookRunWidgetResource\.Instance,\s*EmailComposeWidgetResource\.Instance,\s*RecordCardWidgetResource\.Instance,\s*RecordCreateWidgetResource\.Instance,\s*SubmitRequestWidgetResource\.Instance,\s*CardTestWidgetResource\.Instance,?\s*\}",
            ReadRepoFile("src/server/api/Sprk.Bff.Api/Infrastructure/DI/McpModule.cs")!);

        // Task 030 widget exception (2026-11-14). Sanctioned: McpModule, a static Api/Mcp class, one Create(Read, ...), Read().
        const string module = "o.ResourceCollection = new McpServerResourceCollection { FakeWidgetResource.Instance };";
        static string Widget(string modifiers = "public static", string read = "private static string Read() => \"<html/>\";",
            string create = "McpServerResource.Create(Read, new McpServerResourceCreateOptions { UriTemplate = \"ui://x\" })") =>
            "namespace X;\n" + modifiers + " class FakeWidgetResource\n{\n    public static McpServerResource Instance { get; } = " + create + ";\n\n    "
            + read + "\n}\n";
        List<string> WithWidget(string modulePath, string moduleSource, string widgetSource, string path = "Api/Mcp/LegalOperations/FakeWidgetResource.cs") =>
            McpToolViolations(new[] { new SourceUnit(modulePath, moduleSource), new SourceUnit(path, widgetSource) }, Array.Empty<McpTool>(), new HashSet<string>());

        Assert.Empty(WithWidget("Infrastructure/DI/McpModule.cs", module, Widget()));

        // MUST FIRE: each way out of the static-page shape.
        Fires(WithWidget("Infrastructure/DI/OtherModule.cs", module, Widget()), "bypasses McpToolCatalog");
        Fires(WithWidget("Infrastructure/DI/McpModule.cs", "o.ResourceCollection = resources;", Widget()), "bypasses McpToolCatalog");
        Fires(WithWidget("Infrastructure/DI/McpModule.cs",
            "o.ResourceCollection = new McpServerResourceCollection { FakeWidgetResource.Instance, OtherResource.Instance };", Widget()), "bypasses McpToolCatalog");
        Fires(WithWidget("Infrastructure/DI/McpModule.cs", module, Widget(modifiers: "public sealed")), "is not a static class");
        Fires(WithWidget("Infrastructure/DI/McpModule.cs", module, Widget(), path: "Services/Widgets/FakeWidgetResource.cs"), "is not under Api/Mcp/");
        Fires(WithWidget("Infrastructure/DI/McpModule.cs", module,
            Widget(read: "private static string Read(RequestContext<ReadResourceRequestParams> request) => \"<html/>\";")), "must be one parameterless method");
        Fires(WithWidget("Infrastructure/DI/McpModule.cs", module,
            Widget(create: "McpServerResource.Create((IServiceProvider sp) => \"x\", new McpServerResourceCreateOptions())")), "exactly one McpServerResource.Create(Read");
        Fires(WithWidget("Infrastructure/DI/McpModule.cs", module,
            Widget(read: "private static string Read() => Accessor.HttpContext!.User.Identity!.Name!;")), "names HttpContext");
        Fires(WithWidget("Infrastructure/DI/McpModule.cs", module, "namespace X;\npublic static class SomethingElse { }\n"), "declared 0 times");
    }

    // ── reflection fixtures (compiled into THIS assembly, which no catalog or BFF scan reads) ──────────────────────

    [McpArea("zz-fixture")]
    [Authorize]
    private sealed class McpReflectionSanctionedTool : McpToolDefinition
    {
        public override ModelContextProtocol.Server.McpServerTool Create(IServiceProvider services) => throw new NotSupportedException();

        private static string Run(Sprk.Bff.Api.Services.Ai.PublicContracts.IActionSeam seam) => "x";
    }

    [McpArea("zz-fixture")]
    [Authorize]
    private sealed class McpReflectionAiInternalTool : McpToolDefinition
    {
        public override ModelContextProtocol.Server.McpServerTool Create(IServiceProvider services) => throw new NotSupportedException();

        private static string Run(IEnumerable<Sprk.Bff.Api.Services.Ai.Chat.ChatSessionManager> chats) => "x";
    }

    // What a split partial class compiles to: both parts' [Authorize] on one type.
    [McpArea("zz-fixture")]
    [Authorize]
    [Authorize(Policy = "SystemAdmin")]
    private sealed class McpReflectionTwoAuthorizeTool : McpToolDefinition
    {
        public override ModelContextProtocol.Server.McpServerTool Create(IServiceProvider services) => throw new NotSupportedException();
    }

    [McpArea("zz-fixture")]
    [Authorize(Policy = "SomeOtherWorkforcePolicy")]
    private sealed class McpReflectionUnlistedPolicyTool : McpToolDefinition
    {
        public override ModelContextProtocol.Server.McpServerTool Create(IServiceProvider services) => throw new NotSupportedException();
    }

    [McpArea("zz-fixture")]
    [Authorize]
    [AllowAnonymous]
    private sealed class McpReflectionAnonymousTool : McpToolDefinition
    {
        public override ModelContextProtocol.Server.McpServerTool Create(IServiceProvider services) => throw new NotSupportedException();
    }

    // Helper classes (not tools) beside the tools, as SearchToolSupport is: what the widened ADR-013 reflection scan reads.
    private static class McpReflectionAiInternalHelper
    {
        public static Func<string, Task<string>> Index(IEnumerable<Sprk.Bff.Api.Services.Ai.Chat.ChatSessionManager> chats) => _ => Task.FromResult("x");
    }

    private static class McpReflectionPublicContractsHelper
    {
        public static string Run(Sprk.Bff.Api.Services.Ai.PublicContracts.IActionSeam seam) => "x";
    }

    private static McpTool McpReflectionEntry(Type type, string policy = "") =>
        new(type.Name, policy, "IActionSeam", "Seeded by the MCP reflection controls: a compiled fixture tool in the ArchTests assembly only.");

    [Fact(DisplayName = "task 021 fix round 1 controls: the reflection cross-check fires on a tool the text cannot see, a merged second [Authorize], an unlisted policy, anonymity and an AI-internal parameter")]
    public void McpToolReflection_Controls()
    {
        static HashSet<string> Seen(params Type[] types) => types.Select(t => t.Name).ToHashSet(StringComparer.Ordinal);

        // MUST NOT FIRE: the text saw it, the ledger lists it, bare [Authorize], a PublicContracts parameter. The real cross-check is
        // given the tools the real source scan found (task 023: the BFF has production tools, so an empty "seen" set would be a violation).
        var sanctioned = typeof(McpReflectionSanctionedTool);
        Assert.Empty(McpToolReflectionViolations(new[] { sanctioned }, Seen(sanctioned), new[] { McpReflectionEntry(sanctioned) }));
        var realSeen = new HashSet<string>(StringComparer.Ordinal);
        McpToolViolations(Real.Set.Units, McpTools, AiInternalTypeNames(Real.Set.Units), realSeen);
        Assert.Empty(McpToolReflectionViolations(typeof(McpToolDefinition).Assembly.GetTypes(), realSeen, McpTools));

        // MUST FIRE, one cause each.
        Fires(McpToolReflectionViolations(new[] { sanctioned }, new HashSet<string>(), new[] { McpReflectionEntry(sanctioned) }),
            "the source rule cannot see it");
        Fires(McpToolReflectionViolations(Array.Empty<Type>(), Seen(sanctioned), new[] { McpReflectionEntry(sanctioned) }),
            "no compiled type of that name carries McpAreaAttribute");
        Fires(McpToolReflectionViolations(new[] { sanctioned }, Seen(sanctioned), Array.Empty<McpTool>()), "missing from McpTools");
        Fires(McpToolReflectionViolations(new[] { sanctioned }, Seen(sanctioned), new[] { McpReflectionEntry(sanctioned, "SystemAdmin") }), "is not the ledger's");

        var ai = typeof(McpReflectionAiInternalTool);
        Fires(McpToolReflectionViolations(new[] { ai }, Seen(ai), new[] { McpReflectionEntry(ai) }),
            "uses Sprk.Bff.Api.Services.Ai.Chat.ChatSessionManager, an AI-internal type");

        var two = typeof(McpReflectionTwoAuthorizeTool);
        Fires(McpToolReflectionViolations(new[] { two }, Seen(two), new[] { McpReflectionEntry(two) }), "carries 2 [Authorize] attributes");

        var unlisted = typeof(McpReflectionUnlistedPolicyTool);
        Fires(McpToolReflectionViolations(new[] { unlisted }, Seen(unlisted), new[] { McpReflectionEntry(unlisted, "SomeOtherWorkforcePolicy") }),
            "not in McpToolAuthorization.AllowedToolPolicies");

        var anonymous = typeof(McpReflectionAnonymousTool);
        Fires(McpToolReflectionViolations(new[] { anonymous }, Seen(anonymous), new[] { McpReflectionEntry(anonymous) }), "carries anonymity metadata");
    }

    // ── ADR-013 across the whole Api/Mcp tree: controls (spaarkeai-mcp-bff-api-r2 task 022, verifier finding F2) ───────────────────────

    private static List<string> McpAiNamespaceFixture(string path, string source) =>
        McpAiNamespaceViolations(new[] { new SourceUnit(path, source) });

    private const string McpHelperPath = "Api/Mcp/LegalOperations/Search/FakeSupport.cs";

    private static string McpHelperSource(string usings, string body = "") =>
        usings + "\nnamespace Sprk.Bff.Api.Api.Mcp.LegalOperations.Search;\n\ninternal static class FakeSupport\n{\n" + body + "}\n";

    [Fact(DisplayName = "r2 task 022 F2 must-fire: a helper class (not a tool) under Api/Mcp that names Services/Ai fires, in every using form and inline")]
    public void McpAiNamespaceScan_MustFire_ForAHelperClass()
    {
        // The shape task 022's SearchToolSupport had: a plain helper class, no [McpArea], a Services.Ai using.
        Fires(McpAiNamespaceFixture(McpHelperPath, McpHelperSource("using Sprk.Bff.Api.Services.Ai.SemanticSearch;")),
            "names the AI-internal namespace Services/Ai ('Sprk.Bff.Api.Services.Ai')");
        Assert.Contains(":1:", Assert.Single(McpAiNamespaceFixture(McpHelperPath, McpHelperSource("using Sprk.Bff.Api.Services.Ai.RecordSearch;"))));

        // Every form of the directive and the inline name.
        foreach (var source in new[]
                 {
                     McpHelperSource("global using Sprk.Bff.Api.Services.Ai.SemanticSearch;"),
                     McpHelperSource("using static Sprk.Bff.Api.Services.Ai.SemanticSearch.SemanticSearchService;"),
                     McpHelperSource("using Index = Sprk.Bff.Api.Services.Ai.SemanticSearch.ISemanticSearchService;"),
                     McpHelperSource("global using Index = Sprk.Bff.Api.Services.Ai.RecordSearch.IRecordSearchService;"),
                     McpHelperSource("using Services.Ai.RecordSearch;"),
                     McpHelperSource("using Sprk . Bff . Api . Services . Ai . RecordSearch ;"),
                     McpHelperSource(string.Empty, "    static object Index(IServiceProvider p) => p.GetService(typeof(Sprk.Bff.Api.Services.Ai.SemanticSearch.ISemanticSearchService));\n"),
                     McpHelperSource("using Sprk.Bff.Api.Services.Ai;"),
                 })
        {
            Assert.NotEmpty(McpAiNamespaceFixture(McpHelperPath, source));
        }

        // Any file under Api/Mcp, at any depth, not only the tool folders.
        Assert.NotEmpty(McpAiNamespaceFixture("Api/Mcp/McpText.cs", McpHelperSource("using Sprk.Bff.Api.Services.Ai.Chat;")));
        Assert.NotEmpty(McpAiNamespaceFixture("Api/Mcp/LegalOperations/Decisions/Deep/Er/Helper.cs", McpHelperSource("using Sprk.Bff.Api.Services.Ai.Chat;")));
    }

    [Fact(DisplayName = "r2 task 022 F2 must-not-fire: PublicContracts, comments, strings, look-alike names and files outside Api/Mcp do not fire")]
    public void McpAiNamespaceScan_MustNotFire_ForPublicContractsAndLookAlikes()
    {
        Assert.Empty(McpAiNamespaceFixture(McpHelperPath, McpHelperSource("using Sprk.Bff.Api.Services.Ai.PublicContracts;")));
        Assert.Empty(McpAiNamespaceFixture(McpHelperPath, McpHelperSource("global using Sprk.Bff.Api.Services.Ai.PublicContracts;")));
        Assert.Empty(McpAiNamespaceFixture(McpHelperPath, McpHelperSource("using static Sprk.Bff.Api.Services.Ai.PublicContracts.IActionSeam;")));
        Assert.Empty(McpAiNamespaceFixture(McpHelperPath, McpHelperSource("using Seam = Sprk.Bff.Api.Services.Ai.PublicContracts.IActionSeam;")));
        Assert.Empty(McpAiNamespaceFixture(McpHelperPath, McpHelperSource("using Services.Ai.PublicContracts;")));

        // A comment or a string literal that mentions the namespace is not a use of it.
        Assert.Empty(McpAiNamespaceFixture(McpHelperPath, McpHelperSource(
            "// the filter resolves Sprk.Bff.Api.Services.Ai.SemanticSearch.ISemanticSearchService itself\n/* using Sprk.Bff.Api.Services.Ai.Chat; */",
            "    const string Doc = \"Sprk.Bff.Api.Services.Ai.SemanticSearch\";\n")));

        // Look-alikes: another namespace, a member access, a longer name.
        Assert.Empty(McpAiNamespaceFixture(McpHelperPath, McpHelperSource("using Sprk.Bff.Api.Services.AiAssist;\nusing Sprk.Bff.Api.Models.Ai.SemanticSearch;\nusing Sprk.Bff.Api.Services.Signals;")));
        Assert.Empty(McpAiNamespaceFixture(McpHelperPath, McpHelperSource(string.Empty, "    static object X(Foo options) => options.Services.Ai;\n")));

        // The same text outside Api/Mcp is another rule's business (the REST filters name these services on purpose).
        Assert.Empty(McpAiNamespaceFixture("Api/Filters/SemanticSearchAuthorizationFilter.cs", McpHelperSource("using Sprk.Bff.Api.Services.Ai.SemanticSearch;")));
        Assert.Empty(McpAiNamespaceFixture("Infrastructure/DI/McpModule.cs", McpHelperSource("using Sprk.Bff.Api.Services.Ai.SemanticSearch;")));
    }

    [Fact(DisplayName = "r2 task 022 F2: the real Api/Mcp tree, text and reflection, names no AI-internal type (no baseline: no hit outside the task-022 helper, now clean)")]
    public void McpAiNamespaceScan_RealTree_IsClean()
    {
        Assert.Empty(McpAiNamespaceViolations(Real.Set.Units));
        Assert.Empty(McpHelperReflectionViolations(McpHelperTypesOf(typeof(McpToolDefinition).Assembly.GetTypes())));

        // The scan really reads the helper classes and the tool files (a scan of nothing would pass).
        Assert.Contains(Real.Set.Units, u => u.Path == "Api/Mcp/LegalOperations/Search/SearchToolSupport.cs");
        Assert.True(Real.Set.Units.Count(u => IsUnderMcpTree(u.Path)) >= 20);
        var helpers = McpHelperTypesOf(typeof(McpToolDefinition).Assembly.GetTypes()).Select(t => t.Name).ToList();
        Assert.Contains("SearchToolSupport", helpers);
        Assert.DoesNotContain("SearchDocumentsTool", helpers);
    }

    [Fact(DisplayName = "r2 task 022 F2 controls: the reflection scan of helper classes fires on an AI-internal member type and not on PublicContracts")]
    public void McpHelperReflection_Controls()
    {
        Fires(McpHelperReflectionViolations(new[] { typeof(McpReflectionAiInternalHelper) }),
            "uses Sprk.Bff.Api.Services.Ai.Chat.ChatSessionManager, an AI-internal type");
        Assert.Empty(McpHelperReflectionViolations(new[] { typeof(McpReflectionPublicContractsHelper) }));

        // The selector keeps helpers and drops tools and nested types.
        var all = typeof(McpToolDefinition).Assembly.GetTypes();
        var selected = McpHelperTypesOf(all);
        Assert.All(selected, t => Assert.Null(t.DeclaringType));
        Assert.All(selected, t => Assert.Null(t.GetCustomAttribute<McpAreaAttribute>(inherit: false)));
        Assert.DoesNotContain(selected, t => t.Namespace?.StartsWith("Sprk.Bff.Api.Services", StringComparison.Ordinal) == true);
    }

    // ── the per-area ledger split (spaarkeai-mcp-bff-api-r2 task 020) ─────────────────────────────────────────────────────────────────

    /// <summary>Every tool class listed more than once across <paramref name="partials"/> (the guard reads only the first row of a
    /// class, so a second row with another policy or seam would be silently ignored).</summary>
    private static List<string> McpToolLedgerDuplicates(IEnumerable<(string Area, IReadOnlyList<McpTool> Rows)> partials) =>
        partials
            .SelectMany(p => p.Rows.Select(r => (p.Area, r.Class)))
            .GroupBy(x => x.Class, StringComparer.Ordinal)
            .Where(g => g.Count() > 1)
            .Select(g => $"{g.Key}: listed {g.Count()} times ({string.Join(", ", g.Select(x => x.Area))}); keep one row in its area's partial.")
            .ToList();

    [Fact(DisplayName = "r2 task 020: every MCP tool class is in exactly one ledger partial, once")]
    public void McpToolLedger_EachClassIsInExactlyOnePartial()
    {
        Assert.Empty(McpToolLedgerDuplicates(McpToolPartials));
        Assert.Equal(McpToolPartials.Sum(p => p.Rows.Count), McpTools.Count);
    }

    [Fact(DisplayName = "r2 task 020 controls: a class listed twice (across partials or in one) is named; distinct classes are not")]
    public void McpToolLedgerDuplicates_Controls()
    {
        static McpTool Row(string cls) => new(cls, "", "IActionSeam", "Seeded by the ledger-split controls: a fixture row, never a real tool.");

        // MUST NOT FIRE: distinct classes in distinct partials.
        Assert.Empty(McpToolLedgerDuplicates(new (string, IReadOnlyList<McpTool>)[] { ("Search", new[] { Row("A") }), ("Email", new[] { Row("B") }) }));

        // MUST FIRE: the same class in two partials, and twice in one.
        var across = McpToolLedgerDuplicates(new (string, IReadOnlyList<McpTool>)[] { ("Search", new[] { Row("A") }), ("Email", new[] { Row("A") }) });
        Assert.Equal("A: listed 2 times (Search, Email); keep one row in its area's partial.", Assert.Single(across));
        Assert.Single(McpToolLedgerDuplicates(new (string, IReadOnlyList<McpTool>)[] { ("Tasks", new[] { Row("A"), Row("A") }) }));
    }

    [Theory(DisplayName = "r2 task 020 must-fire: a real r1 tool absent from every ledger partial fails the guard, text and reflection")]
    [InlineData("CompleteDecisionTool")]
    [InlineData("GetDecisionPlanTool")]
    [InlineData("SearchDecisionLookupTool")]
    [InlineData("ShowDecisionsTool")]
    [InlineData("ListDecisionPageTool")]
    public void McpToolLedger_ARealToolInNoPartial_FailsTheGuard(string toolClass)
    {
        Assert.Contains(McpToolsDecisions, t => t.Class == toolClass);
        var withoutIt = McpToolPartials.SelectMany(p => p.Rows).Where(t => t.Class != toolClass).ToList();

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var text = McpToolViolations(Real.Set.Units, withoutIt, AiInternalTypeNames(Real.Set.Units), seen);
        var reflection = McpToolReflectionViolations(typeof(McpToolDefinition).Assembly.GetTypes(), seen, withoutIt);

        Assert.Single(text);
        Assert.Contains($" {toolClass}: an MCP tool missing from McpTools", text[0], StringComparison.Ordinal);
        Assert.Single(reflection);
        Assert.EndsWith($".{toolClass} (reflection): an MCP tool missing from McpTools.", reflection[0], StringComparison.Ordinal);
    }

    [Fact(DisplayName = "r2 task 020 must-not-fire: with every partial concatenated, every r1 tool passes the guard, text and reflection")]
    public void McpToolLedger_EveryPartialConcatenated_EveryR1ToolPasses()
    {
        var r1Tools = new[] { "CompleteDecisionTool", "GetDecisionPlanTool", "SearchDecisionLookupTool", "ShowDecisionsTool", "ListDecisionPageTool" };
        Assert.All(r1Tools, c => Assert.Contains(McpTools, t => t.Class == c));

        var seen = new HashSet<string>(StringComparer.Ordinal);
        Assert.Empty(McpToolViolations(Real.Set.Units, McpTools, AiInternalTypeNames(Real.Set.Units), seen));
        Assert.Empty(McpToolReflectionViolations(typeof(McpToolDefinition).Assembly.GetTypes(), seen, McpTools));
        Assert.Superset(r1Tools.ToHashSet(StringComparer.Ordinal), seen);
    }

    [Fact(DisplayName = "task 021 fix round 1 controls: a MapMcp route missing from McpRoutes is named, a listed one is not")]
    public void UnlistedMapMcpRoutes_Controls()
    {
        var route = McpFixtureRoute(".RequireAuthorization().RequireMcpConnectorToken()");

        Assert.Empty(UnlistedMapMcpRoutes(new[] { route }, McpRouteFixtureLedger));
        Assert.Single(UnlistedMapMcpRoutes(new[] { route }, Array.Empty<McpRoute>()), r => r.StartsWith(McpRouteFixtureKey, StringComparison.Ordinal));
    }
}
