using System.Text.RegularExpressions;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// data-onboarding task 015 slice 4d-3: the shared writer of an access record's text (<c>AccessInheritanceText.Write</c> over
/// <c>AccessInheritanceFacts</c>) takes the two markers on an own value, so who may call it is held here. The markers' own guards
/// (<see cref="AccessInheritanceProvisionalMarkerGuardTests"/>, <see cref="AccessInheritanceUntilReturnMarkerGuardTests"/>) watch
/// the BFF's record, and a caller that built the shared facts itself would go round them.
/// </summary>
/// <remarks>
/// A source scan of <c>src/server/**</c> code text (line comments stripped): <c>AccessInheritanceFacts</c> is constructed only in
/// the shared file and in the BFF record's <c>Serialize</c>; no other file calls <c>AccessInheritanceText.Write</c>; a
/// target-typed <c>new(…)</c> passed to it is a call of it, so it is seen, and so is a <c>using static</c> or an alias of either
/// type, which would hide the call. A load calls <c>PlainInherited</c>, which takes no
/// marker.
/// </remarks>
public sealed class AccessInheritanceTextWriterGuardTests
{
    private const string SharedFile = "src/server/shared/Spaarke.Dataverse/Invariants/AccessInheritanceText.cs";
    private const string RecordFile = "src/server/api/Sprk.Bff.Api/Services/Access/SecureRootInheritance.Cascade.cs";

    private static readonly Regex Use = new(
        @"\busing\s+(?:static\s+|\w+\s*=\s*)[\w.:]*\bAccessInheritance(?:Text|Facts)\s*;|" +
        @"\bAccessInheritanceText\s*\.\s*Write\b|\bnew\s+(?:[\w.]+\.)?AccessInheritanceFacts\b|\bAccessInheritanceFacts\b[^;{}]*\bwith\s*\{",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>The writer uses in <paramref name="source"/> that are not in its method <paramref name="allowed"/>.</summary>
    private static int UsesOutside(string source, string? allowed)
    {
        var all = Use.Matches(SourceScan.CodeText(source.Split('\n'))).Count;
        var body = allowed is null ? null : DocumentCreateStagesCommunicationFieldsGuardTests.MethodBody(source, allowed);
        return all - (body is null ? 0 : Use.Matches(body).Count);
    }

    [Fact(DisplayName = "4d-3: only the BFF record's Serialize and the shared file write an access record's text")]
    public void TheSharedWriter_IsCalledOnlyByTheRecord()
    {
        var problems = new List<string>();
        var seen = 0;
        foreach (var file in SourceScan.ServerSourceFiles())
        {
            var relative = SourceScan.Relative(file).Replace('\\', '/');
            if (relative == SharedFile)
                continue;
            var source = SourceScan.ReadText(file);
            seen += Use.Matches(SourceScan.CodeText(source.Split('\n'))).Count;
            var outside = UsesOutside(source, relative == RecordFile ? "Serialize" : null);
            if (outside != 0)
                problems.Add($"{relative}: {outside}");
        }

        Assert.True(seen == 2, $"{RecordFile} Serialize should write once (the call and its facts): found {seen}, so the scan lost its signal.");
        Assert.True(problems.Count == 0,
            "An access record's text is written by AccessInheritance.Serialize, or by AccessInheritanceText.PlainInherited for a row " +
            "that only inherits:\n" + string.Join("\n", problems));
    }

    [Fact(DisplayName = "4d-3 guard controls: a write or built facts elsewhere are counted; PlainInherited, Parse and comments are not")]
    public void Controls()
    {
        Assert.Equal(1, UsesOutside("void M()\n{\n    var t = AccessInheritanceText.Write(new(p, false, f, false, o, true, false));\n}\n", null));
        Assert.Equal(1, UsesOutside("void M()\n{\n    var f = new Spaarke.Dataverse.Invariants.AccessInheritanceFacts(p, false, f, false, o, true, false);\n}\n", null));
        Assert.Equal(1, UsesOutside("void M(AccessInheritanceFacts f)\n{\n}\nAccessInheritanceFacts N(AccessInheritanceFacts f) => f with { OwnProvisional = true };\n", null));
        Assert.Equal(1, UsesOutside("using static Spaarke.Dataverse.Invariants.AccessInheritanceText;\n", null));
        Assert.Equal(1, UsesOutside("using Text = Spaarke.Dataverse.Invariants.AccessInheritanceText;\n", null));
        Assert.Equal(0, UsesOutside("using Spaarke.Dataverse.Invariants;\n", null));
        Assert.Equal(0, UsesOutside("void M()\n{\n    // AccessInheritanceText.Write(facts);\n    var t = AccessInheritanceText.PlainInherited(p, f);\n    var (v, u) = AccessInheritanceText.Parse(t);\n}\n", null));
    }
}
