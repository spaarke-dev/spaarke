namespace Sprk.Bff.Api.Services.Ip;

/// <summary>One member the family-wizard preview asks the rules engine about: its run member key and what it would be.</summary>
/// <param name="MemberKey">The member's wizard member key (unique in the run).</param>
/// <param name="OfficeCode">The member's office (ST.3 code).</param>
/// <param name="FilingTypeCode">The member's filing type code.</param>
/// <param name="Purpose">The member's Field Mapping purpose key.</param>
internal sealed record IpEngineMemberQuery(string MemberKey, string OfficeCode, string FilingTypeCode, string Purpose);

/// <summary>One task the rules engine would create for a member: its code, its name and its due date when the engine can compute one.</summary>
internal sealed record IpEngineTaskPreview(string Code, string Name, DateOnly? DueDate);

/// <summary>
/// spaarke-ip-module-r1 task 036 (ownership split 2026-12-08, notes/ownership-split-rules-engine-2026-12.md §1): the rules engine's
/// part of the family-wizard preview, the tasks each member would get. The IP preview asks; the engine owns the content.
/// </summary>
/// <remarks>
/// <para>In-process seam (owner OQ-2, 2026-12-08): the engine is called in the user's request with the basis right and family the BFF has
/// already authorized; it returns tasks only for the members it was asked about.</para>
/// <para><b>Component justification (CLAUDE.md §11; ADR-010 seam).</b> Existing: none; task 062 adds <c>IIpRulesEngineGateway</c> for the
/// creating-Action raise and may absorb this member. Extension: nothing to extend yet. A genuine seam: the engine is not live (R1 runs
/// on the no-engine default, tests on a stub). Cost of doing nothing: the preview could not show the tasks the engine owns (ownership
/// split §1), and task 062 would have to change the preview's contract to add them.</para>
/// </remarks>
internal interface IIpEngineTasksPreview
{
    /// <summary>The tasks the engine would create per member, by member key; a member the engine says nothing about is absent.</summary>
    Task<IReadOnlyDictionary<string, IReadOnlyList<IpEngineTaskPreview>>> PreviewTasksAsync(
        Guid basisRightId, IReadOnlyList<IpEngineMemberQuery> members, CancellationToken ct);
}

/// <summary>The no-engine default (R1): no engine is configured, so no member has a tasks preview and nothing errors.</summary>
internal sealed class NoEngineTasksPreview : IIpEngineTasksPreview
{
    private static readonly IReadOnlyDictionary<string, IReadOnlyList<IpEngineTaskPreview>> None =
        new Dictionary<string, IReadOnlyList<IpEngineTaskPreview>>(StringComparer.Ordinal);

    /// <inheritdoc/>
    public Task<IReadOnlyDictionary<string, IReadOnlyList<IpEngineTaskPreview>>> PreviewTasksAsync(
        Guid basisRightId, IReadOnlyList<IpEngineMemberQuery> members, CancellationToken ct) => Task.FromResult(None);
}
