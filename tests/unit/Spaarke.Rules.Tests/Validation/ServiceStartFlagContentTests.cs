using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Spaarke.Rules.Tests.Model;
using Xunit;

namespace Spaarke.Rules.Tests.Validation;

/// <summary>
/// Task 405i: no rule under <c>content/docketing</c> sets <c>paidOtherChannelBeforeServiceStart</c>: not a curated rule, not a draft, not a rule of
/// a built release. The schema folder is left out: it defines the flag, and its Helios example shows every parameter.
/// </summary>
public sealed class ServiceStartFlagContentTests
{
    private const string Flag = "paidOtherChannelBeforeServiceStart";

    private static readonly string Content = Path.GetDirectoryName(Path.GetDirectoryName(RuleTestContent.SchemaPath("rule.schema.json")))!;

    [Fact(DisplayName = "405i: no file under content/docketing outside the schema folder sets the service-start flag")]
    public void NoContentSetsTheFlag()
    {
        var schema = Path.Combine(Content, "schema") + Path.DirectorySeparatorChar;
        var files = Directory.EnumerateFiles(Content, "*.json", SearchOption.AllDirectories)
            .Where(f => !f.StartsWith(schema, StringComparison.OrdinalIgnoreCase))
            .ToList();
        foreach (var folder in new[] { "rules", "drafts", "releases" })
        {
            Assert.Contains(files, f => f.StartsWith(Path.Combine(Content, folder) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));
        }

        Assert.Empty(files.Where(f => Sets(File.ReadAllBytes(f))).Select(f => Path.GetRelativePath(Content, f)));
    }

    [Fact(DisplayName = "405i (control): the flag is found when it is added to any curated cycle rule, alone or inside a release bundle, and however its name is escaped")]
    public void TheFlagIsFoundWhereverItIsAdded()
    {
        var cycles = Directory.EnumerateFiles(Path.Combine(Content, "rules"), "*.json", SearchOption.AllDirectories)
            .Select(f => JsonNode.Parse(File.ReadAllText(f))!.AsObject())
            .Where(r => r["cycle"] is not null)
            .ToList();
        Assert.NotEmpty(cycles);
        foreach (var rule in cycles)
        {
            Assert.False(Sets(Utf8(rule)));
            rule["cycle"]![Flag] = true;
            Assert.True(Sets(Utf8(rule)), rule["ruleKey"]!.GetValue<string>());
            Assert.True(Sets(Utf8(new JsonObject { ["artifacts"] = new JsonArray(new JsonObject { ["content"] = rule.DeepClone() }) })));
        }

        Assert.True(Sets("{\"cycle\":{\"\\u0070aidOtherChannelBeforeServiceStart\":true}}"u8.ToArray()));
        Assert.False(Sets("{\"description\":\"paidOtherChannelBeforeServiceStart\"}"u8.ToArray()));
    }

    private static byte[] Utf8(JsonNode node) => Encoding.UTF8.GetBytes(node.ToJsonString());

    /// <summary>True when any object of the JSON text has a property named like the flag.</summary>
    private static bool Sets(byte[] json)
    {
        var bytes = json.AsSpan();
        var reader = new Utf8JsonReader(bytes.StartsWith("\uFEFF"u8) ? bytes[3..] : bytes);
        while (reader.Read())
        {
            if (reader.TokenType == JsonTokenType.PropertyName && reader.ValueTextEquals(Flag))
            {
                return true;
            }
        }

        return false;
    }
}
