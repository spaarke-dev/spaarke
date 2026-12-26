using Sprk.Bff.Api.Services.Finance.Resolution;

namespace Sprk.Bff.Api.Services.Ip;

/// <summary>An existing inventor (<c>sprk_ipinventor</c>) as the matcher sees it: no personal data beyond the name (NFR-04).</summary>
/// <param name="Id">The inventor row.</param>
/// <param name="Name">The inventor's name as stored.</param>
/// <param name="EmployerId">The employer (<c>sprk_employerid</c>); <c>null</c> = none recorded.</param>
/// <param name="Status">The inventor status option (<c>sprk_inventorstatus</c>); <c>null</c> = not set.</param>
internal sealed record IpInventorCandidate(Guid Id, string Name, Guid? EmployerId, long? Status);

/// <summary>How an inventor matched, strongest first.</summary>
internal enum IpInventorMatchKind
{
    /// <summary>The same name apart from case and spacing.</summary>
    Exact = 1,

    /// <summary>The same person under the name normalisation: "Last, First" order, accents, punctuation, honorifics, middle initials.</summary>
    Normalized = 2,
}

/// <summary>One ranked match.</summary>
internal sealed record IpInventorMatch(IpInventorCandidate Inventor, IpInventorMatchKind Kind);

/// <summary>
/// spaarke-ip-module-r1 task 028 (FR-13): finds the existing inventors a new inventor may be the same person as, by employer and
/// normalised name, so the wizard and the import offer a match instead of creating a duplicate. Pure and deterministic.
/// </summary>
/// <remarks>
/// <para><b>Same method as the timekeeper match.</b> Stage 1 (exact, case-insensitive on the whitespace-collapsed name) and stage 2
/// (normalised, <see cref="TimekeeperNameParser.AreSameName"/>) of <see cref="TimekeeperMatcher"/>, using its parser, so one definition of
/// "the same name" serves both. There is no AI stage: an inventor's name is personal data and is never sent to a model (NFR-04), and the
/// endpoint offers candidates to a person, who decides. An initial is never guessed ("J. Smith" is not "John Smith").</para>
/// <para><b>Employer.</b> A candidate matches only when its employer equals the one asked for; no employer on both sides is the same
/// (an inventor with none recorded is found by a search with none). A candidate of another employer is never returned, so the endpoint
/// cannot be used to probe which employers an inventor has worked for.</para>
/// <para><b>All matches, ranked.</b> More than one inventor can match (two people with one name at one employer): every one is returned,
/// strongest kind first, then by name and id, so the order never depends on read order. The caller decides; the matcher never picks
/// one (unlike the roster match, which resolves a line and so must refuse an ambiguous answer).</para>
/// <para>ADR-010: a static class; no DI registration. ADR-015: nothing here logs, and a match carries no value but the candidate
/// the caller passed in.</para>
/// <para><b>Component justification (CLAUDE.md §11).</b> Existing: <see cref="TimekeeperMatcher"/> (reuse-scan row 5). Extension: it
/// matches billing-roster rows with rate-card and date eligibility and an AI stage, and is an instance class over an embedding facade;
/// extending it would add a second meaning to a finance type. Its name parser is reused as is. Cost of doing nothing: the inventor
/// create offers no match, and the same person is created again under each family (FR-13).</para>
/// </remarks>
internal static class IpInventorMatcher
{
    /// <summary>The candidates that match <paramref name="name"/> at <paramref name="employerId"/>, strongest first.</summary>
    internal static IReadOnlyList<IpInventorMatch> Match(
        string? name, Guid? employerId, IEnumerable<IpInventorCandidate> candidates)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        if (string.IsNullOrWhiteSpace(name))
            return [];

        var key = Key(name);
        var parsed = TimekeeperNameParser.Parse(name);
        var matches = new List<IpInventorMatch>();
        foreach (var candidate in candidates)
        {
            if (candidate.EmployerId != employerId || string.IsNullOrWhiteSpace(candidate.Name))
                continue;

            if (Key(candidate.Name) == key)
                matches.Add(new IpInventorMatch(candidate, IpInventorMatchKind.Exact));
            else if (TimekeeperNameParser.AreSameName(parsed, TimekeeperNameParser.Parse(candidate.Name)))
                matches.Add(new IpInventorMatch(candidate, IpInventorMatchKind.Normalized));
        }

        return matches
            .OrderBy(m => m.Kind)
            .ThenBy(m => m.Inventor.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(m => m.Inventor.Id)
            .ToList();
    }

    /// <summary>The name with its whitespace collapsed and its case folded (stage 1 of the timekeeper match).</summary>
    private static string Key(string name) =>
        string.Join(' ', name.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).ToUpperInvariant();
}
