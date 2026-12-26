using System.Text.RegularExpressions;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-rules-engine-r1 task 405ag, rule 3: one of IP's own Actions is recognised by its id, a version 8 id, and by its creator, the application
/// (<c>IpCreatingActionWriter.IsIpAction</c>). That holds while the application gives no other <c>sprk_event</c> a version 8 id. This guard is the closed
/// list of the code that makes one, each with the table it is for and the reason.
/// </summary>
/// <remarks>
/// <para><b>How the scan works.</b> A source scan of <c>src/server/**</c>, comments stripped: a member that sets the version bits of an id to 8 (byte 6 of a
/// big-endian id, byte 7 of the <c>Guid</c> layout), or calls <c>CreateVersion8</c>. Ids of version 4 (random), 5 (name-based) and 7 (time-ordered) are
/// not looked at. Known limit: an id read from text, or bits set some other way, is not seen.</para>
/// <para><b>When this test fails.</b> New code makes a version 8 id. If the row is a <c>sprk_event</c>, use another version (5 for an id from a name, as
/// <c>RecordCreationService</c> does); IP's creating Actions are the only events with one. For another table, list it here with the table and the
/// reason. A listed member that is gone or renamed: update its entry.</para>
/// <para>Enforced by: this guard (ArchTests in CI and the Stop hook) and <c>EngineEventRegardingLockTests</c>.</para>
/// </remarks>
public class IpActionIdGuardTests
{
    private const string EventTable = "sprk_event";

    /// <summary>A member that makes a version 8 id: its file, its name, the table the id is for and why the version is right there.</summary>
    internal sealed record Maker(string File, string Method, string Table, string Reason);

    private static readonly IReadOnlyList<Maker> Makers =
    [
        new("src/server/api/Sprk.Bff.Api/Services/Ip/Engine/IpCreatingActionWriter.cs", "ActionIdOf", EventTable,
            "IP's creating Actions: the id this rule recognises them by"),
        new("src/server/api/Sprk.Bff.Api/Services/Ip/IpWizardLinkWriter.cs", "LinkIdOf", "sprk_iprightlink",
            "a wizard run's right link: another table"),
        new("src/server/shared/Spaarke.Dataverse/Ip/IpRenewalRowId.cs", "RowIdOf", "sprk_iprenewal",
            "a renewal period's row: another table"),
    ];

    private static readonly Regex Version8 = new(@"\[\s*[67]\s*\]\s*=[^;]*\|\s*0x80\b|\bCreateVersion8\s*\(", RegexOptions.Compiled);

    [Fact(DisplayName = "405ag: the code that makes a version 8 id is a closed list, and only IP's creating Action is an event with one")]
    public void VersionEightIds_AreAClosedList()
    {
        var found = SourceScan.ServerSourceFiles()
            .SelectMany(file => MakersIn(SourceScan.Relative(file).Replace('\\', '/'), SourceScan.ReadLines(file)))
            .ToList();

        var problems = Violations(found, Makers).ToList();

        Assert.True(problems.Count == 0, "See the maintenance steps in the file header:\n" + string.Join("\n", problems));
        Assert.Single(Makers, m => m.Table == EventTable);
        Assert.All(Makers, m => Assert.False(string.IsNullOrWhiteSpace(m.Reason)));
    }

    [Theory(DisplayName = "405ag controls: a version 8 id for an event fires, in both byte layouts; a version 5 id for an event and a listed version 8 id for a link do not")]
    [InlineData("bytes[6] = (byte)((bytes[6] & 0x0F) | 0x80);", false, true)]
    [InlineData("bytes[7] = (byte)((bytes[7] & 0x0F) | 0x80);", false, true)]
    [InlineData("var made = Guid.CreateVersion8(hash);", false, true)]
    [InlineData("bytes[6] = (byte)((bytes[6] & 0x0F) | 0x50);", false, false)] // version 5
    [InlineData("bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80);", false, false)] // the variant bits every id has
    [InlineData("// bytes[6] = (byte)((bytes[6] & 0x0F) | 0x80);", false, false)]
    [InlineData("bytes[6] = (byte)((bytes[6] & 0x0F) | 0x80);", true, false)] // a link, listed
    public void Detector(string statement, bool listedAsALink, bool fires)
    {
        const string file = "src/server/api/Sprk.Bff.Api/Services/Seeded/SeededWriter.cs";
        string[] source =
        [
            "namespace Seeded;", "", "internal static class SeededWriter", "{", "    internal static Guid RowIdOf(Guid key)", "    {",
            "        " + statement, "        return new Guid(bytes, bigEndian: true);", "    }", "}",
        ];
        IReadOnlyList<Maker> listed = listedAsALink ? [new(file, "RowIdOf", "sprk_iprightlink", "seeded")] : [];

        Assert.Equal(fires ? 1 : 0, Violations(MakersIn(file, source).ToList(), listed).Count());
    }

    [Fact(DisplayName = "405ag control: a listed member that no longer makes a version 8 id fires")]
    public void Detector_MustFireOnAStaleEntry() => Assert.Single(Violations([], [new("a.cs", "Gone", "sprk_iprightlink", "seeded")]));

    private static IEnumerable<(string File, string Method)> MakersIn(string file, IReadOnlyList<string> lines)
    {
        if (!lines.Any(line => Version8.IsMatch(line)))
            return [];

        var members = EngineEventRegardingLockCensusTests.MemberTexts(file, lines).Where(m => Version8.IsMatch(m.Text)).Select(m => (file, m.Member.Method)).ToList();
        var attributed = EngineEventRegardingLockCensusTests.MemberTexts(file, lines).Sum(m => Version8.Matches(m.Text).Count);
        var all = lines.Sum(line => Version8.Matches(SourceScan.StripLineComment(line)).Count);
        return attributed == all ? members : [.. members, (file, "(outside a member)")];
    }

    private static IEnumerable<string> Violations(IReadOnlyList<(string File, string Method)> found, IReadOnlyList<Maker> listed) =>
        found.Where(f => !listed.Any(m => m.File == f.File && m.Method == f.Method)).Select(f => $"{f.File} {f.Method}: makes a version 8 id and is not listed.")
            .Concat(listed.Where(m => !found.Contains((m.File, m.Method))).Select(m => $"{m.File} {m.Method}: listed, but it makes no version 8 id any more."));
}
