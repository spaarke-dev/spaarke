using System.Text.Json;
using System.Text.RegularExpressions;
using Spaarke.Rules.Model;
using Xunit;

namespace Spaarke.Rules.Tests.Model;

/// <summary>
/// Review finding F2: an escaped lone surrogate (<c>"\ud800"</c>) in a content file made GetString / JsonProperty.Name throw
/// InvalidOperationException out of the loaders, which aborted a whole <see cref="CatalogSet.Load"/>. Content files are authored data:
/// every loader returns an <c>INVALID-STRING</c> diagnostic instead and never throws.
/// </summary>
public class ContentLoneSurrogateTests
{
    private const string Escaped = @"\ud800";

    private static readonly Regex FirstStringValue = new(@"(""[A-Za-z]+""\s*:\s*"")", RegexOptions.CultureInvariant);
    private static readonly Regex FirstKey = new(@"""([A-Za-z]+)""(?=\s*:)", RegexOptions.CultureInvariant);

    /// <summary>Puts a lone surrogate at the start of the first string value of the text.</summary>
    private static string SurrogateInValue(string json) => FirstStringValue.Replace(json, "$1" + Escaped, 1);

    /// <summary>Puts a lone surrogate inside the first property name of the text.</summary>
    private static string SurrogateInKey(string json) => FirstKey.Replace(json, "\"$1" + Escaped + "\"", 1);

    private static string CycleText(string file)
    {
        using var document = JsonDocument.Parse(CatalogExampleFiles.Read(file));
        return document.RootElement.GetProperty("cycle").GetRawText();
    }

    /// <summary>What a test needs of a load result, whatever the document type.</summary>
    public sealed record Outcome(bool Succeeded, IReadOnlyList<ContentDiagnostic> Errors);

    public static IEnumerable<object[]> Loaders()
    {
        yield return ["catalog", (Func<string, Outcome>)(json => Of(CatalogLoader.Load(json, "catalog.json"))), "catalog.valid.us-pat.json"];
        yield return ["signal-map", (Func<string, Outcome>)(json => Of(SignalMapLoader.Load(json, "signal-map.json"))), "signal-map.valid.us-pat.json"];
        yield return ["parameters", (Func<string, Outcome>)(json => Of(ParametersLoader.Load(json, "parameters.json"))), "parameters.valid.treaty-periods.json"];
    }

    private static Outcome Of<T>(ContentLoadResult<T> result)
        where T : class =>
        new(result.Succeeded, result.Errors.ToList());
    [Theory(DisplayName = "F2: a lone surrogate in a string value is an INVALID-STRING diagnostic at its pointer, not an exception")]
    [MemberData(nameof(Loaders))]
    public void ALoneSurrogateInAValueIsADiagnostic(string kind, Func<string, Outcome> load, string file)
    {
        var result = load(SurrogateInValue(CatalogExampleFiles.Read(file)));

        Assert.False(result.Succeeded, kind);
        var error = Assert.Single(result.Errors, e => e.Id == "INVALID-STRING");
        Assert.StartsWith("/", error.Pointer, StringComparison.Ordinal);
        Assert.NotEqual("/", error.Pointer);
    }

    [Theory(DisplayName = "F2: a lone surrogate in a property name is an INVALID-STRING diagnostic, not an exception")]
    [MemberData(nameof(Loaders))]
    public void ALoneSurrogateInAKeyIsADiagnostic(string kind, Func<string, Outcome> load, string file)
    {
        var result = load(SurrogateInKey(CatalogExampleFiles.Read(file)));

        Assert.False(result.Succeeded, kind);
        Assert.Contains(result.Errors, e => e.Id == "INVALID-STRING");
    }

    [Fact(DisplayName = "F2: the cycle loader reports a lone surrogate, from text and from an element the caller parsed")]
    public void TheCycleLoaderReportsALoneSurrogate()
    {
        const string File = "rule.valid.cycle-schedule-helios.json";

        foreach (var text in new[] { SurrogateInValue(CycleText(File)), SurrogateInKey(CycleText(File)) })
        {
            using var document = JsonDocument.Parse(text);
            var fromElement = ParametersCycleScheduleLoader.Load(document.RootElement, File);

            Assert.False(fromElement.Succeeded);
            Assert.Contains(fromElement.Errors, e => e.Id == "INVALID-STRING");

            var fromText = ParametersCycleScheduleLoader.Load(text, File);

            Assert.False(fromText.Succeeded);
            Assert.Contains(fromText.Errors, e => e.Id == "INVALID-STRING");
        }
    }

    [Fact(DisplayName = "F2: one catalog with a lone surrogate gives diagnostics for the release instead of aborting CatalogSet.Load")]
    public void TheCatalogSetReportsInsteadOfAborting()
    {
        var valid = CatalogExampleFiles.Read("catalog.valid.us-pat.json");

        var result = CatalogSet.Load([new CatalogSource("good.json", valid), new CatalogSource("bad.json", SurrogateInValue(valid))]);

        Assert.False(result.Succeeded);
        var error = Assert.Single(result.Errors, e => e.Id == "INVALID-STRING");
        Assert.Equal("bad.json", error.Source);
    }

    [Fact(DisplayName = "F2: a valid file is unaffected: the same text without the surrogate loads")]
    public void AValidFileStillLoads()
    {
        Assert.True(CatalogLoader.Load(CatalogExampleFiles.Read("catalog.valid.us-pat.json")).Succeeded);
        Assert.True(SignalMapLoader.Load(CatalogExampleFiles.Read("signal-map.valid.us-pat.json")).Succeeded);
        Assert.True(ParametersLoader.Load(CatalogExampleFiles.Read("parameters.valid.treaty-periods.json")).Succeeded);
    }
}
