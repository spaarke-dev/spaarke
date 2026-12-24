using FluentAssertions;
using ModelContextProtocol.Server;
using Sprk.Bff.Api.Api.Mcp;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Mcp;

/// <summary>
/// The rule behind the per-caller tool list (specialist-legal-agents-contracts-r2 task 011; spec FR-16, ADR-039): a caller's agent
/// profile can hide a tool the catalogue lists, and can never list one the catalogue does not. Pure domain logic over real
/// <see cref="McpServerTool"/> instances (ADR-038 domain-logic KEEP category): no host, no mocks.
///
/// In scope: whatever a profile names, the narrowed list is a subsequence of the catalogue's list (nothing added, order kept); a name
/// the catalogue does not list adds nothing; a governed tool the profile does not name is hidden; every refusal code hides every
/// governed tool and no other; a resolved caller with an empty list hides every governed tool; a tool not marked profile-governed is
/// listed whatever the profile says; tool names match exactly (case matters), so a near-miss never lists a tool.
/// </summary>
public class McpProfileNarrowingRuleTests
{
    private static readonly string[] Governed = ["review_nda", "review_contract", "export_playbook"];
    private static readonly string[] Ungoverned = ["show_decisions", "search_documents"];

    private static McpServerTool Tool(string name) =>
        McpServerTool.Create(() => "ok", new McpServerToolCreateOptions { Name = name, Title = name, ReadOnly = true });

    private static IReadOnlyList<McpServerTool> Catalogue() =>
        [Tool("show_decisions"), Tool("review_nda"), Tool("search_documents"), Tool("review_contract"), Tool("export_playbook")];

    private static IReadOnlySet<string> GovernedSet() => new HashSet<string>(Governed, StringComparer.Ordinal);

    private static string[] Names(IEnumerable<McpServerTool> tools) => tools.Select(t => t.ProtocolTool.Name).ToArray();

    [Fact]
    public void Narrow_AllowedToolsNamedByTheProfile_ListsExactlyThoseGovernedToolsAndEveryUngovernedOne()
    {
        var catalogue = Catalogue();

        var narrowed = McpProfileNarrowing.Narrow(catalogue, GovernedSet(), AgentProfileToolAccessResult.Resolved(["review_nda"]));

        Names(narrowed).Should().Equal("show_decisions", "review_nda", "search_documents");
    }

    [Fact]
    public void Narrow_WhateverTheProfileNames_NeverListsAToolTheCatalogueDidNotList()
    {
        var catalogue = Catalogue();
        string[] named = [.. Governed, .. Ungoverned, "not_in_the_catalogue", "export_playbook_v2", "legal-operations/review_nda"];

        // Every subset of the names a profile could state (12 names, 4096 profiles), not a hand-picked few.
        for (var mask = 0; mask < 1 << named.Length; mask++)
        {
            var allowed = named.Where((_, i) => (mask & (1 << i)) != 0).ToArray();

            var narrowed = McpProfileNarrowing.Narrow(catalogue, GovernedSet(), AgentProfileToolAccessResult.Resolved(allowed));

            // A subsequence of the catalogue's own list: nothing added, nothing reordered, nothing duplicated.
            var offered = Names(catalogue).ToList();
            var position = -1;
            foreach (var tool in narrowed)
            {
                var found = offered.IndexOf(tool.ProtocolTool.Name);
                found.Should().BeGreaterThan(position, $"the narrowed list is a subsequence of the catalogue's (profile {string.Join(",", allowed)})");
                position = found;
            }

            narrowed.Select(t => t.ProtocolTool.Name).Should().OnlyHaveUniqueItems();
            narrowed.Should().OnlyContain(t => catalogue.Contains(t), "every tool listed is the catalogue's own instance");

            // A governed tool is listed exactly when the profile names it; an ungoverned tool is always listed.
            foreach (var name in Governed)
            {
                Names(narrowed).Contains(name).Should().Be(allowed.Contains(name), $"governed tool {name}, profile {string.Join(",", allowed)}");
            }

            foreach (var name in Ungoverned)
            {
                Names(narrowed).Should().Contain(name, "a profile never hides a tool that is not profile-governed");
            }
        }
    }

    [Fact]
    public void Narrow_ProfileNamesAToolTheCatalogueDoesNotList_AddsNothing()
    {
        var catalogue = Catalogue();

        var narrowed = McpProfileNarrowing.Narrow(
            catalogue, GovernedSet(), AgentProfileToolAccessResult.Resolved(["review_nda", "delete_everything", "review_contract_secret"]));

        Names(narrowed).Should().Equal("show_decisions", "review_nda", "search_documents");
    }

    [Theory]
    [InlineData(AgentProfileResolutionCodes.CallerUnresolved)]
    [InlineData(AgentProfileResolutionCodes.CallerExternal)]
    [InlineData(AgentProfileResolutionCodes.NoProfile)]
    [InlineData(AgentProfileResolutionCodes.ProfileInvalid)]
    [InlineData(AgentProfileResolutionCodes.ProfileUnavailable)]
    public void Narrow_RefusedAccess_HidesEveryGovernedToolAndNoOther(string refusalCode)
    {
        var narrowed = McpProfileNarrowing.Narrow(Catalogue(), GovernedSet(), AgentProfileToolAccessResult.Refused(refusalCode));

        Names(narrowed).Should().Equal("show_decisions", "search_documents");
    }

    [Fact]
    public void Narrow_RefusedAccessCarryingAToolList_StillHidesEveryGovernedTool()
    {
        // A refusal that somehow carries names (it never should) must not list them: IsResolved decides, not the list.
        var refusedWithNames = new AgentProfileToolAccessResult
        {
            IsResolved = false,
            AllowedTools = Governed,
            RefusalCode = AgentProfileResolutionCodes.NoProfile,
        };

        var narrowed = McpProfileNarrowing.Narrow(Catalogue(), GovernedSet(), refusedWithNames);

        Names(narrowed).Should().Equal("show_decisions", "search_documents");
    }

    [Fact]
    public void Narrow_ResolvedCallerWithAnEmptyToolList_HidesEveryGovernedTool()
    {
        var narrowed = McpProfileNarrowing.Narrow(Catalogue(), GovernedSet(), AgentProfileToolAccessResult.Resolved([]));

        Names(narrowed).Should().Equal("show_decisions", "search_documents");
    }

    [Fact]
    public void Narrow_NoToolIsGoverned_ReturnsEveryToolWhateverTheAccessSays()
    {
        var catalogue = Catalogue();
        var none = new HashSet<string>(StringComparer.Ordinal);

        McpProfileNarrowing.Narrow(catalogue, none, AgentProfileToolAccessResult.Refused(AgentProfileResolutionCodes.NoProfile))
            .Should().Equal(catalogue);
        McpProfileNarrowing.Narrow(catalogue, none, AgentProfileToolAccessResult.Resolved([]))
            .Should().Equal(catalogue);
    }

    [Theory]
    [InlineData("REVIEW_NDA")]
    [InlineData("Review_Nda")]
    [InlineData(" review_nda")]
    [InlineData("review_nda ")]
    public void Narrow_ANearMissOfAToolName_DoesNotListTheTool(string nearMiss)
    {
        var narrowed = McpProfileNarrowing.Narrow(Catalogue(), GovernedSet(), AgentProfileToolAccessResult.Resolved([nearMiss]));

        Names(narrowed).Should().NotContain("review_nda", "names match exactly: an unrecognised spelling fails closed");
    }

    [Fact]
    public void Narrow_TwoCallersAgainstOneCatalogue_EachGetsOnlyTheirOwnList()
    {
        var catalogue = Catalogue();

        var forA = McpProfileNarrowing.Narrow(catalogue, GovernedSet(), AgentProfileToolAccessResult.Resolved(["review_nda"]));
        var forB = McpProfileNarrowing.Narrow(catalogue, GovernedSet(), AgentProfileToolAccessResult.Resolved(["review_contract", "export_playbook"]));
        var forAAgain = McpProfileNarrowing.Narrow(catalogue, GovernedSet(), AgentProfileToolAccessResult.Resolved(["review_nda"]));

        Names(forA).Should().Equal("show_decisions", "review_nda", "search_documents");
        Names(forB).Should().Equal("show_decisions", "search_documents", "review_contract", "export_playbook");
        Names(forAAgain).Should().Equal(Names(forA), "the narrowing keeps nothing between calls: B's list left no trace");
        Names(catalogue).Should().HaveCount(5, "the catalogue's own list is untouched");
    }
}
