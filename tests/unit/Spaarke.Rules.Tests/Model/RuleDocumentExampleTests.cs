using Spaarke.Rules.Canonical;
using Spaarke.Rules.Model;
using Xunit;

namespace Spaarke.Rules.Tests.Model;

/// <summary>
/// Every valid schema v1 example (task 001) loads into the typed model and writes back to the same canonical bytes (FR-01). That
/// round trip is what shows the model mirrors the schema one to one: any property the model dropped, renamed or normalised would
/// change the bytes.
/// </summary>
public class RuleDocumentExampleTests
{
    public static IEnumerable<object[]> ValidExamples() => RuleTestContent.ValidRuleExampleRows();

    [Fact(DisplayName = "The manifest lists the valid rule examples this suite relies on (guards against an empty theory)")]
    public void ManifestListsValidRuleExamples()
    {
        // 001 ships 8 valid rule examples, one per rule type plus the closed-by-action, Helios and synthetic ones.
        Assert.True(RuleTestContent.RuleExamples("valid").Count >= 8, "expected the 8 valid rule examples of task 001");
    }

    [Theory(DisplayName = "A valid 001 example loads into the model")]
    [MemberData(nameof(ValidExamples))]
    public void ValidExampleLoads(string file)
    {
        var document = RuleJson.Parse(RuleTestContent.ReadExample(file));

        Assert.Equal(RuleDocument.SupportedSchemaVersion, document.SchemaVersion);
        Assert.Equal(RuleDomainName.Docketing, document.Domain);
        Assert.NotEmpty(document.RuleKey);
    }

    [Theory(DisplayName = "A valid 001 example: deserialise, then canonical serialise, gives the canonical bytes of the file")]
    [MemberData(nameof(ValidExamples))]
    public void ValidExampleRoundTripsToTheCanonicalBytesOfTheFile(string file)
    {
        var json = RuleTestContent.ReadExample(file);

        var fromFile = CanonicalJson.Canonicalize(json);
        var fromModel = CanonicalJson.Serialize(RuleJson.Parse(json));

        Assert.Equal(fromFile, fromModel);
    }

    [Theory(DisplayName = "A valid 001 example gives the same canonical bytes and hash on two runs")]
    [MemberData(nameof(ValidExamples))]
    public void ValidExampleIsStableAcrossRuns(string file)
    {
        var json = RuleTestContent.ReadExample(file);

        var first = CanonicalJson.Serialize(RuleJson.Parse(json));
        var second = CanonicalJson.Serialize(RuleJson.Parse(json));

        Assert.Equal(first, second);
        Assert.Equal(ContentHash.Compute(RuleJson.Parse(json)), ContentHash.Compute(RuleJson.Parse(json)));
    }

    [Theory(DisplayName = "A valid 001 example has no marker: nothing reserved and no open-set surprise")]
    [MemberData(nameof(ValidExamples))]
    public void ValidExampleHasNoMarkers(string file)
    {
        var document = RuleJson.Parse(RuleTestContent.ReadExample(file));

        Assert.Empty(RuleMarkers.Find(document));
    }
}
