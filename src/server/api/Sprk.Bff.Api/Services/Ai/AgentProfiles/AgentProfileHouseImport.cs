using System.Text.RegularExpressions;

namespace Sprk.Bff.Api.Services.Ai.AgentProfiles;

// =============================================================================
// legal-profile.md "## House positions" reader (specialist-legal-agents-contracts-r2 task 030 · FR-26, D-A15).
//
// COMPONENT JUSTIFICATION (CLAUDE.md section 11).
//   Existing: the accelerator's playbook_parse.house_positions (src/accelerators/core/engines, Python) reads this section for the skills, and
//     scripts/legal-agents/positions_seed_lint.py maps it onto AgentPosition for the seed lint. Neither runs inside the BFF, and the BFF has
//     no reader of the section.
//   Extension: it ports playbook_parse's line rules (heading, section end, notes, list markers, setup markers, "none" lines, the id shape,
//     the practice prefixes) and the lint's mapping (one position per line, for the side the caller names). It does NOT validate positions:
//     the result goes through the same compiler checks as a put (AgentProfileWriter), which is the one validity rule.
//   Cost of doing nothing: an attorney's existing legal-profile.md cannot be brought into the server profile (FR-26 "imports legal-profile.md").
//
// Import is one-way (D-A15): the server profile never writes legal-profile.md back.
//
// KNOWN LIMITS of the port (K5; none changes what the compiler accepts, only what this reader can tell the attorney):
//   - No topic catalogue: a well-formed id with a known practice prefix is stored even when no such topic exists (an unknown id never matches a
//     review topic, so it is inert, not harmful). The accelerator checks ids against topics.yaml.
//   - One side for the whole import: the side the caller names is applied to every topic, as the seed lint does; a topic that should differ by side
//     is imported once per side.
//   - A repeated topic keeps its FIRST place and its LAST text, so the position order in the stored layer can differ from the accelerator's.
//   - Unmapped lines are returned to the author who sent them (in the import response, cut and capped), never logged and never stored.
// =============================================================================

/// <summary>What <see cref="AgentProfileHouseImport.Read"/> found in a <c>legal-profile.md</c>.</summary>
/// <param name="SectionFound">The file has a <c>## House positions</c> heading.</param>
/// <param name="Positions">One person-layer position per usable line, in file order (a repeated topic keeps its first place and its last text).</param>
/// <param name="Unmapped">Lines that name no usable topic id (no id, or an id whose prefix is no accelerator practice), for the attorney to place by hand. Each is cut to <see cref="AgentProfileHouseImport.MaxUnmappedLength"/> characters; at most <see cref="AgentProfileHouseImport.MaxUnmappedLines"/> are listed.</param>
/// <param name="UnmappedCount">How many lines were unmapped (can exceed the list).</param>
/// <param name="DuplicateTopics">Topic ids stated more than once (the later line was used). Ids only.</param>
public sealed record HouseImportResult(
    bool SectionFound,
    IReadOnlyList<AgentPosition> Positions,
    IReadOnlyList<string> Unmapped,
    int UnmappedCount,
    IReadOnlyList<string> DuplicateTopics);

/// <summary>
/// Reads the "## House positions" section of an attorney's <c>legal-profile.md</c> into person-layer positions (one per line,
/// <c>&lt;topic id&gt;: &lt;position&gt;</c>), for one side. Pure: no I/O, no Dataverse; never throws for any text.
/// </summary>
public static partial class AgentProfileHouseImport
{
    /// <summary>The practices the accelerator ships (topics.yaml id prefixes); the Spaarke profile holds every practice's positions in one layer.</summary>
    internal static readonly string[] PracticePrefixes = ["nda", "lh", "msa", "svc", "lic", "dpa"];

    /// <summary>Most characters of an unmapped line returned to the caller.</summary>
    public const int MaxUnmappedLength = 200;

    /// <summary>Most unmapped lines returned to the caller.</summary>
    public const int MaxUnmappedLines = 20;

    [GeneratedRegex(@"^##\s+House positions\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex HeadingPattern();

    // A '###' line inside the section is a note, not the end of it.
    [GeneratedRegex(@"^#{1,2}\s", RegexOptions.CultureInvariant)]
    private static partial Regex SectionEndPattern();

    // The id may come wrapped in Markdown emphasis or code (`nda.x`, **nda.x**) and in any case; it is normalised.
    [GeneratedRegex(@"^[`*_]*(?<id>[A-Za-z][A-Za-z0-9]*\.[A-Za-z0-9][A-Za-z0-9-]*)[`*_]*\s*:\s*(?<text>\S.*)$", RegexOptions.CultureInvariant)]
    private static partial Regex LinePattern();

    [GeneratedRegex(@"^(?:[-*•]|\d+[.)])\s+", RegexOptions.CultureInvariant)]
    private static partial Regex ListMarkerPattern();

    [GeneratedRegex(@"\s*\[(?:DEFAULT|PENDING)\]\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SetupMarkerPattern();

    // Python's str.splitlines boundaries, so the line rules see the same lines the accelerator sees.
    [GeneratedRegex(@"\r\n|[\n\r\v\f\u001c\u001d\u001e\u0085\u2028\u2029]", RegexOptions.CultureInvariant)]
    private static partial Regex LineBreakPattern();

    private static readonly HashSet<string> NoneLines = new(StringComparer.Ordinal)
    {
        "(none)", "none", "n/a", "-", "[pending]", "[default]",
    };

    /// <summary>Reads <paramref name="markdown"/> into positions for <paramref name="side"/> (one of the ten sides; the caller checks it).</summary>
    public static HouseImportResult Read(string markdown, string side)
    {
        var byTopic = new Dictionary<string, int>(StringComparer.Ordinal);
        var positions = new List<AgentPosition>();
        var unmapped = new List<string>();
        var unmappedCount = 0;
        var duplicates = new SortedSet<string>(StringComparer.Ordinal);
        var inside = false;
        var found = false;

        foreach (var raw in LineBreakPattern().Split(markdown ?? string.Empty))
        {
            var line = raw.Trim();
            if (HeadingPattern().IsMatch(line))
            {
                inside = true;
                found = true;
                continue;
            }

            if (!inside)
            {
                continue;
            }

            if (SectionEndPattern().IsMatch(line))
            {
                break; // the next section ends it
            }

            if (line.StartsWith('>') || line.StartsWith('#'))
            {
                continue; // a note (the template's explanation) or a sub-heading, never a position
            }

            line = ListMarkerPattern().Replace(line, string.Empty, 1).Trim();
            line = SetupMarkerPattern().Replace(line, string.Empty).Trim();
            if (line.Length == 0 || NoneLines.Contains(line.ToLowerInvariant()))
            {
                continue;
            }

            var match = LinePattern().Match(line);
            if (!match.Success)
            {
                Unmapped(line);
                continue;
            }

            var id = match.Groups["id"].Value.ToLowerInvariant();
            var text = match.Groups["text"].Value.Trim();
            var prefix = id[..id.IndexOf('.', StringComparison.Ordinal)];
            if (!PracticePrefixes.Contains(prefix, StringComparer.Ordinal))
            {
                Unmapped(line); // a typo in the prefix: the attorney places it by hand
                continue;
            }

            var position = new AgentPosition { TopicId = id, OnBehalfOf = side, Text = text, Locked = false, Source = "person" };
            if (byTopic.TryGetValue(id, out var index))
            {
                duplicates.Add(id);
                positions[index] = position;
            }
            else
            {
                byTopic[id] = positions.Count;
                positions.Add(position);
            }
        }

        return new HouseImportResult(found, positions, unmapped, unmappedCount, duplicates.ToList());

        void Unmapped(string line)
        {
            unmappedCount++;
            if (unmapped.Count < MaxUnmappedLines)
            {
                // Never cut between the halves of a surrogate pair.
                var cut = line.Length <= MaxUnmappedLength ? line.Length
                    : char.IsHighSurrogate(line[MaxUnmappedLength - 1]) ? MaxUnmappedLength - 1 : MaxUnmappedLength;
                unmapped.Add(line[..cut]);
            }
        }
    }
}
