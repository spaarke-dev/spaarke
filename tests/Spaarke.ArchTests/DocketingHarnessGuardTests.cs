using System.Text.RegularExpressions;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-rules-engine-r1 task 511: the docketing intake harness matches a document to a right and does nothing else. It calls no model, and a
/// match from a text is always weak, so a person compares it with the document. Enforced by: this guard (CI and the Stop hook).
/// </summary>
/// <remarks><b>Limit.</b> A source scan of the harness folder: a class elsewhere that calls a model for it is not seen, and a creation
/// without the type's name is not seen in a file that also has a right one.</remarks>
public sealed class DocketingHarnessGuardTests
{
    private const string Folder = "/Services/Intake/Harnesses/Docketing/";

    private static readonly Regex Model = new(
        @"\bServices\.Ai\b|\bAi\.PublicContracts\b|\b\w*(?:Interpreter|Interpretation|OpenAi|ActionRunner|ChatClient|ChatCompletion)\w*\b", RegexOptions.CultureInvariant);

    private static readonly Regex Quality = new(@"\bRightMatch\s*\.\s*(?!Weak\b)\w", RegexOptions.CultureInvariant);

    /// <summary>Both types take a match as exact when nothing is said, so each creation has to say it.</summary>
    private static readonly Regex Creation = new(
        @"\bnew\s+(?:\w+\s*\.\s*)*(?:CandidateSignal|DocketCandidate)\b(?!\s*(?:\([^()]*\)\s*)?\{[^{}]*\bRightMatch\s*=\s*(?:\w+\s*\.\s*)*RightMatch\s*\.\s*Weak\b)",
        RegexOptions.CultureInvariant);

    /// <summary>For a creation without the type's name (<c>CandidateSignal s = new() { … }</c>).</summary>
    private static readonly Regex Gated = new(@"\b(?:CandidateSignal|DocketCandidate)\b", RegexOptions.CultureInvariant);

    private static readonly Regex SaysWeak = new(@"\bRightMatch\s*=\s*(?:\w+\s*\.\s*)*RightMatch\s*\.\s*Weak\b", RegexOptions.CultureInvariant);

    [Fact(DisplayName = "Docketing harness: no model call and no match but a weak one")]
    public void TheFolderHasNeither()
    {
        var files = SourceScan.ServerSourceFiles().Where(f => f.Replace('\\', '/').Contains(Folder, StringComparison.Ordinal)).ToList();

        Assert.NotEmpty(files);
        Assert.All(files, f => Assert.False(Fires(SourceScan.ReadText(f)), f));
    }

    [Theory(DisplayName = "Docketing harness (controls)")]
    [InlineData("using Sprk.Bff.Api.Services.Ai.PublicContracts;", true)]
    [InlineData("private readonly IDocketSignalInterpreter _interpreter;", true)]
    [InlineData("IOpenAiClient client", true)]
    [InlineData("new DocketInterpretationRequest()", true)]
    [InlineData("RightMatch = RightMatch.Exact,", true)]
    [InlineData("Ai.PublicContracts.IDocketExtractionAi ai", true)]
    [InlineData("new CandidateSignal { Source = source, RightId = id }", true)]
    [InlineData("new Gate.DocketCandidate { RightMatch = item.RightMatch ?? default }", true)]
    [InlineData("CandidateSignal signal = new() { RightId = id }", true)]
    [InlineData("CandidateSignal signal = new() { RightMatch = RightMatch.Weak }", false)]
    [InlineData("new CandidateSignal { RightId = id, RightMatch = RightMatch.Weak }", false)]
    [InlineData("new Gate.DocketCandidate { RightMatch = Gate.RightMatch.Weak, RightId = id }", false)]
    [InlineData("Gate.RightMatch.Weak", false)]
    [InlineData("public RightMatch? RightMatch => null;", false)]
    [InlineData("using Sprk.Bff.Api.Services.Ip;", false)]
    public void Controls(string source, bool fires) => Assert.Equal(fires, Fires(source));

    private static bool Fires(string source) => Model.IsMatch(source) || Quality.IsMatch(source) || Creation.IsMatch(source)
        || (Gated.IsMatch(source) && !SaysWeak.IsMatch(source));
}
