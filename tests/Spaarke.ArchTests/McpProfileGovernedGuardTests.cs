using System.Reflection;
using ModelContextProtocol.Server;
using Sprk.Bff.Api.Api.Mcp;
using Xunit;

namespace Spaarke.ArchTests
{
    /// <summary>
    /// Every MCP tool of the contracts agent is profile-governed (specialist-legal-agents-contracts-r2 task 020; FR-16, FR-09, ADR-039).
    /// </summary>
    /// <remarks>
    /// <para><b>The rule.</b> A tool class in the contracts folder's namespace (<see cref="ContractsNamespace"/> and below) must carry
    /// <see cref="McpProfileGovernedAttribute"/>: the catalog then lists it, and lets it be called, only for a caller whose compiled agent profile names
    /// it in <c>allowedTools</c>. A contracts tool without the attribute would be listed to every caller whatever the firm's profile excludes, and would
    /// run for a caller whose profile cannot be resolved (FR-09: fail closed).</para>
    /// <para><b>Enforced by:</b> this reflection guard (<c>Stop</c> hook and CI); a type cannot enforce it because the attribute is a marker on a
    /// class the catalog's scan finds. Controls: a fixture tool in the scope without the attribute MUST fire; a governed one, one outside the scope,
    /// one in a sibling namespace that merely shares the scope's prefix, and a non-tool class in the scope must NOT. The real-assembly test also
    /// requires that the scan SEES the contracts tools, so it cannot pass vacuously (a namespace move fails it instead of silently emptying it).</para>
    /// </remarks>
    public class McpProfileGovernedGuardTests
    {
        /// <summary>The namespace the contracts agent's MCP tools live in (<c>Api/Mcp/LegalOperations/Agreements</c>).</summary>
        private const string ContractsNamespace = "Sprk.Bff.Api.Api.Mcp.LegalOperations.Agreements";

        private const string FixtureScope = "Spaarke.ArchTests.McpProfileGovernedFixtures.Contracts";

        /// <summary>The tools of the area today. A tool added to the folder is added here and carries the attribute.</summary>
        private static readonly string[] ContractsToolClasses = ["ReviewAgreementTool", "GetAgreementReviewTool", "SummarizeRedlineTool"];

        /// <summary>The MCP tool classes in <paramref name="scope"/> (the namespace and below) that do not carry <see cref="McpProfileGovernedAttribute"/>, by full name.</summary>
        private static IReadOnlyList<string> Violations(IEnumerable<Type> types, string scope) =>
            ToolsIn(types, scope)
                .Where(t => t.GetCustomAttribute<McpProfileGovernedAttribute>(inherit: false) is null)
                .Select(t => t.FullName!)
                .Order(StringComparer.Ordinal)
                .ToList();

        private static IEnumerable<Type> ToolsIn(IEnumerable<Type> types, string scope) =>
            types.Where(t => t is { IsClass: true, IsAbstract: false }
                             && typeof(McpToolDefinition).IsAssignableFrom(t)
                             && t.Namespace is { } ns
                             && (ns == scope || ns.StartsWith(scope + ".", StringComparison.Ordinal)));

        [Fact(DisplayName = "task 020 FR-16: every MCP tool in the contracts namespace carries [McpProfileGoverned]")]
        public void EveryContractsTool_IsProfileGoverned()
        {
            var types = typeof(McpToolDefinition).Assembly.GetTypes();

            Assert.Empty(Violations(types, ContractsNamespace));
        }

        [Fact(DisplayName = "task 020 FR-16: the scan sees the contracts tools (it cannot pass vacuously)")]
        public void TheContractsScan_SeesTheContractsTools()
        {
            var seen = ToolsIn(typeof(McpToolDefinition).Assembly.GetTypes(), ContractsNamespace).Select(t => t.Name).Order(StringComparer.Ordinal).ToArray();

            Assert.Equal(ContractsToolClasses.Order(StringComparer.Ordinal).ToArray(), seen);
        }

        [Fact(DisplayName = "task 020 controls (must fire): a tool in scope without the attribute is named, and only that one")]
        public void Control_AnUngovernedToolInScope_IsNamed()
        {
            var fixtures = new[]
            {
                typeof(McpProfileGovernedFixtures.Contracts.UngovernedFixtureTool),
                typeof(McpProfileGovernedFixtures.Contracts.GovernedFixtureTool),
                typeof(McpProfileGovernedFixtures.Other.UngovernedOutsideScopeTool),
            };

            var violations = Violations(fixtures, FixtureScope);

            Assert.Equal([typeof(McpProfileGovernedFixtures.Contracts.UngovernedFixtureTool).FullName!], violations);
        }

        [Fact(DisplayName = "task 020 controls (must fire): a tool in a nested namespace of the scope is in scope")]
        public void Control_ANestedNamespaceIsInScope()
        {
            var violations = Violations([typeof(McpProfileGovernedFixtures.Contracts.Nested.UngovernedNestedTool)], FixtureScope);

            Assert.Equal([typeof(McpProfileGovernedFixtures.Contracts.Nested.UngovernedNestedTool).FullName!], violations);
        }

        [Fact(DisplayName = "task 020 controls (must not fire): a governed tool, a tool outside the scope, a sibling namespace sharing the prefix, a non-tool class")]
        public void Control_GovernedOutOfScopeAndNonToolTypes_AreNotNamed()
        {
            Assert.Empty(Violations([typeof(McpProfileGovernedFixtures.Contracts.GovernedFixtureTool)], FixtureScope));
            Assert.Empty(Violations([typeof(McpProfileGovernedFixtures.Other.UngovernedOutsideScopeTool)], FixtureScope));
            Assert.Empty(Violations([typeof(McpProfileGovernedFixtures.ContractsSibling.UngovernedSiblingTool)], FixtureScope));
            Assert.Empty(Violations([typeof(McpProfileGovernedFixtures.Contracts.NotATool)], FixtureScope));
        }
    }
}

// Fixture tools: never built, never registered (the catalog scans the BFF assembly, not this one). Create is never called.
namespace Spaarke.ArchTests.McpProfileGovernedFixtures.Contracts
{
    [McpProfileGoverned]
    internal sealed class GovernedFixtureTool : McpToolDefinition
    {
        public override McpServerTool Create(IServiceProvider services) => throw new NotSupportedException();
    }

    internal sealed class UngovernedFixtureTool : McpToolDefinition
    {
        public override McpServerTool Create(IServiceProvider services) => throw new NotSupportedException();
    }

    internal sealed class NotATool;
}

namespace Spaarke.ArchTests.McpProfileGovernedFixtures.Contracts.Nested
{
    internal sealed class UngovernedNestedTool : McpToolDefinition
    {
        public override McpServerTool Create(IServiceProvider services) => throw new NotSupportedException();
    }
}

namespace Spaarke.ArchTests.McpProfileGovernedFixtures.Other
{
    internal sealed class UngovernedOutsideScopeTool : McpToolDefinition
    {
        public override McpServerTool Create(IServiceProvider services) => throw new NotSupportedException();
    }
}

namespace Spaarke.ArchTests.McpProfileGovernedFixtures.ContractsSibling
{
    internal sealed class UngovernedSiblingTool : McpToolDefinition
    {
        public override McpServerTool Create(IServiceProvider services) => throw new NotSupportedException();
    }
}
