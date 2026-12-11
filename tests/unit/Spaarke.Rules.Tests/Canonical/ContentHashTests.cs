using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Spaarke.Rules.Canonical;
using Spaarke.Rules.Model;
using Spaarke.Rules.Tests.Model;
using Xunit;

namespace Spaarke.Rules.Tests.Canonical;

/// <summary>
/// The content hash (task 101 acceptance criteria 1 to 4): stable across runs and cultures, blind to key order and whitespace,
/// sensitive to every value, and pinned by test vectors whose expected values were computed outside this code base.
/// </summary>
public class ContentHashTests
{
    // A rule document as an author might write it: indented, keys in reading order. This is the 001 Watch example, inline, so the
    // pinned vector below does not move when someone edits the examples folder.
    private const string WatchDocument = """
        {
          "schemaVersion": "1.0",
          "domain": "Docketing",
          "ruleKey": "US-DES-HAGUE-REFUSAL-WINDOW",
          "version": 1,
          "title": "Hague designation of the US: refusal window",
          "description": "Schema example only. Draft - not counsel-verified. A Watch whose period is a per-Contracting-Party parameter; it closes silently on the statement of grant, or lapses.",
          "ruleType": "Watch",
          "assurance": "authored-draft",
          "effective": { "from": "2015-05-13" },
          "governingDate": { "kind": "actionBaseDate" },
          "scope": { "offices": ["US"], "ipTypes": ["DESIGN"] },
          "match": {
            "trigger": "WO.DES.IR.PUBLISHED",
            "tests": [
              { "attr": "asset.filingType.routeCode", "test": "in", "values": ["HAGUE_DESIGNATION"] }
            ]
          },
          "hitPolicy": "Unique",
          "slot": "US-DES-HAGUE-REFUSAL",
          "watch": {
            "taskType": "DES.HAGUE.REFUSAL.WATCH",
            "class": "Recommended",
            "gate": "Auto",
            "closeMode": "quick",
            "formula": [
              { "op": "anchor", "kind": "actionBaseDate" },
              { "op": "plus", "param": "HAGUE.REFUSAL_PERIOD" },
              { "op": "roll", "mode": "none" }
            ],
            "confirmingActions": ["WO.DES.GRANT_STATEMENT.RECEIVED"],
            "lapseAction": "SYS.HAGUE.REFUSAL_PERIOD.LAPSED"
          },
          "sources": [
            { "authorityCode": "HAGUE-GENEVA-ACT", "part": "offset", "locator": "Geneva Act (1999) Art. 12(2); Common Regulations Rule 18(1)" }
          ]
        }
        """;

    // The canonical form of WatchDocument, written out by hand: keys in UTF-16 order, no whitespace.
    private const string WatchCanonical =
        "{\"assurance\":\"authored-draft\",\"description\":\"Schema example only. Draft - not counsel-verified. A Watch whose period is a per-Contracting-Party parameter; it closes silently on the statement of grant, or lapses.\"," +
        "\"domain\":\"Docketing\",\"effective\":{\"from\":\"2015-05-13\"},\"governingDate\":{\"kind\":\"actionBaseDate\"},\"hitPolicy\":\"Unique\"," +
        "\"match\":{\"tests\":[{\"attr\":\"asset.filingType.routeCode\",\"test\":\"in\",\"values\":[\"HAGUE_DESIGNATION\"]}],\"trigger\":\"WO.DES.IR.PUBLISHED\"}," +
        "\"ruleKey\":\"US-DES-HAGUE-REFUSAL-WINDOW\",\"ruleType\":\"Watch\",\"schemaVersion\":\"1.0\",\"scope\":{\"ipTypes\":[\"DESIGN\"],\"offices\":[\"US\"]}," +
        "\"slot\":\"US-DES-HAGUE-REFUSAL\",\"sources\":[{\"authorityCode\":\"HAGUE-GENEVA-ACT\",\"locator\":\"Geneva Act (1999) Art. 12(2); Common Regulations Rule 18(1)\",\"part\":\"offset\"}]," +
        "\"title\":\"Hague designation of the US: refusal window\",\"version\":1," +
        "\"watch\":{\"class\":\"Recommended\",\"closeMode\":\"quick\",\"confirmingActions\":[\"WO.DES.GRANT_STATEMENT.RECEIVED\"]," +
        "\"formula\":[{\"kind\":\"actionBaseDate\",\"op\":\"anchor\"},{\"op\":\"plus\",\"param\":\"HAGUE.REFUSAL_PERIOD\"},{\"mode\":\"none\",\"op\":\"roll\"}]," +
        "\"gate\":\"Auto\",\"lapseAction\":\"SYS.HAGUE.REFUSAL_PERIOD.LAPSED\",\"taskType\":\"DES.HAGUE.REFUSAL.WATCH\"}}";

    // SHA-256 of the UTF-8 bytes of WatchCanonical, computed with System.Security.Cryptography.SHA256 in a separate PowerShell
    // session from a hand-written copy of the canonical text (not produced by this code).
    private const string WatchHash = "sha256:55dbb59d32d97e112545f26d791684542156fe7ddceff18d62e58b02b6b60956";

    // A second vector that exercises number normalisation, string escaping and key order in one small document.
    private const string EscapesUnsorted =
        "{\"d\":{\"z\":[],\"y\":false,\"x\":true},\"c\":[1.0,-0,0.50,1E21,1e-7,1e2,-12.250],\"b\":1.0,\"a\":\"é\\n\\u0001\\\"\\\\\\/\"}";

    private const string EscapesCanonical = "{\"a\":\"é\\n\\u0001\\\"\\\\/\",\"b\":1,\"c\":[1,0,0.5,1e+21,1e-7,100,-12.25],\"d\":{\"x\":true,\"y\":false,\"z\":[]}}";

    private const string EscapesHash = "sha256:1f38868fbe107a8d25e9f6762d75d18c6cc0905cb1636c696b6a55c71fcc4b73";

    private const string EmptyObjectHash = "sha256:44136fa355b3678a1146ad16f7e8649e94fb4fc21fe77e8310c060f61caaff8a";

    public static IEnumerable<object[]> ValidExamples() => RuleTestContent.ValidRuleExampleRows();

    // ── Pinned vectors (criterion 4) ─────────────────────────────────────────────────────────────────────────────────────

    [Fact(DisplayName = "Pinned: the Watch document has the hand-written canonical form and the externally computed hash (model path)")]
    public void TheWatchDocumentMatchesItsPinnedVector()
    {
        var document = RuleJson.Parse(WatchDocument);

        Assert.Equal(WatchCanonical, Encoding.UTF8.GetString(CanonicalJson.Serialize(document)));
        Assert.Equal(WatchHash, ContentHash.Compute(document));
    }

    [Fact(DisplayName = "Pinned: the same Watch text hashes to the same value without a model (raw path)")]
    public void TheWatchTextMatchesItsPinnedVectorWithoutAModel()
    {
        Assert.Equal(WatchCanonical, CanonicalJson.CanonicalizeToString(WatchDocument));
        Assert.Equal(WatchHash, ContentHash.ComputeFromJson(WatchDocument));
        Assert.Equal(WatchHash, ContentHash.ComputeFromJson(Encoding.UTF8.GetBytes(WatchDocument)));
    }

    [Fact(DisplayName = "Pinned: number spellings, escapes and key order collapse to the one pinned form")]
    public void TheEscapesDocumentMatchesItsPinnedVector()
    {
        Assert.Equal(EscapesCanonical, CanonicalJson.CanonicalizeToString(EscapesUnsorted));
        Assert.Equal(EscapesHash, ContentHash.ComputeFromJson(EscapesUnsorted));
    }

    [Fact(DisplayName = "Pinned: the empty object")]
    public void TheEmptyObjectMatchesItsPinnedVector()
    {
        Assert.Equal(EmptyObjectHash, ContentHash.ComputeFromJson("{}"));
        Assert.Equal(EmptyObjectHash, ContentHash.ComputeFromJson("  {\r\n}\t"));
    }

    // ── Format ───────────────────────────────────────────────────────────────────────────────────────────────────────────

    [Theory(DisplayName = "Format: sha256: and 64 lowercase hex digits (71 characters), for every valid example")]
    [MemberData(nameof(ValidExamples))]
    public void TheHashHasTheStampFormat(string file)
    {
        var hash = ContentHash.Compute(RuleJson.Parse(RuleTestContent.ReadExample(file)));

        Assert.Equal(71, hash.Length);
        Assert.StartsWith("sha256:", hash, StringComparison.Ordinal);
        Assert.True(ContentHash.IsWellFormed(hash));
        Assert.Equal(hash.ToLowerInvariant(), hash);
    }

    [Theory(DisplayName = "Format: what IsWellFormed accepts and refuses")]
    [InlineData("sha256:55dbb59d32d97e112545f26d791684542156fe7ddceff18d62e58b02b6b60956", true)]
    [InlineData("sha256:0000000000000000000000000000000000000000000000000000000000000000", true)]
    [InlineData("sha256:55DBB59D32D97E112545F26D791684542156FE7DDCEFF18D62E58B02B6B60956", false)]   // upper case
    [InlineData("SHA256:55dbb59d32d97e112545f26d791684542156fe7ddceff18d62e58b02b6b60956", false)]   // prefix case
    [InlineData("55dbb59d32d97e112545f26d791684542156fe7ddceff18d62e58b02b6b60956", false)]          // no prefix
    [InlineData("sha256:55dbb59d32d97e112545f26d791684542156fe7ddceff18d62e58b02b6b6095", false)]    // 63 digits
    [InlineData("sha256:55dbb59d32d97e112545f26d791684542156fe7ddceff18d62e58b02b6b609560", false)]  // 65 digits
    [InlineData("sha256:55dbb59d32d97e112545f26d791684542156fe7ddceff18d62e58b02b6b6095g", false)]   // not hex
    [InlineData("sha256: 5dbb59d32d97e112545f26d791684542156fe7ddceff18d62e58b02b6b60956", false)]  // space
    [InlineData("", false)]
    [InlineData(null, false)]
    public void IsWellFormedChecksTheFormat(string? value, bool expected)
    {
        Assert.Equal(expected, ContentHash.IsWellFormed(value));
    }

    [Fact(DisplayName = "OfCanonicalBytes hashes the bytes as given and does not canonicalise them")]
    public void OfCanonicalBytesHashesTheBytesAsGiven()
    {
        Assert.Equal(EmptyObjectHash, ContentHash.OfCanonicalBytes("{}"u8));
        Assert.NotEqual(EmptyObjectHash, ContentHash.OfCanonicalBytes("{ }"u8));
    }

    // ── Stability (criterion 1) ──────────────────────────────────────────────────────────────────────────────────────────

    [Theory(DisplayName = "Stable: loading and hashing a valid example twice gives the same bytes and hash, equal to the hash of its raw text")]
    [MemberData(nameof(ValidExamples))]
    public void TheHashIsStableAcrossRuns(string file)
    {
        var text = RuleTestContent.ReadExample(file);

        var first = RuleJson.Parse(text);
        var second = RuleJson.Parse(text);

        Assert.Equal(CanonicalJson.Serialize(first), CanonicalJson.Serialize(second));
        Assert.Equal(ContentHash.Compute(first), ContentHash.Compute(second));
        Assert.Equal(ContentHash.ComputeFromJson(text), ContentHash.Compute(first));
        Assert.Equal(ContentHash.Compute(first), ContentHash.Compute(first));
    }

    [Theory(DisplayName = "Stable: the canonical form of a canonical form is itself, so a stored canonical document hashes to the same value")]
    [MemberData(nameof(ValidExamples))]
    public void TheCanonicalFormIsAFixedPoint(string file)
    {
        var canonical = CanonicalJson.Serialize(RuleJson.Parse(RuleTestContent.ReadExample(file)));

        Assert.Equal(canonical, CanonicalJson.Canonicalize(canonical));
        Assert.Equal(ContentHash.OfCanonicalBytes(canonical), ContentHash.ComputeFromJson(canonical));
    }

    [Theory(DisplayName = "Stable: the hash is the same under every thread culture")]
    [MemberData(nameof(ValidExamples))]
    public void TheHashDoesNotDependOnTheCulture(string file)
    {
        var text = RuleTestContent.ReadExample(file);
        var expected = ContentHash.Compute(RuleJson.Parse(text));

        foreach (var culture in new[] { "sv-SE", "ar-SA", "fa-IR", "th-TH", "de-DE", "fr-FR", "tr-TR", "he-IL", "hi-IN", "ja-JP", string.Empty })
        {
            var actual = CultureScope.Run(culture, () => ContentHash.Compute(RuleJson.Parse(text)));
            Assert.True(expected == actual, $"The hash under culture '{culture}' differs from the invariant one.");
        }
    }

    [Fact(DisplayName = "Stable: the pinned vectors hold under cultures that write numbers and dates differently")]
    public void ThePinnedVectorsHoldUnderOtherCultures()
    {
        foreach (var culture in new[] { "sv-SE", "ar-SA", "fa-IR", "th-TH", "de-DE" })
        {
            var (watch, escapes) = CultureScope.Run(culture, () => (ContentHash.Compute(RuleJson.Parse(WatchDocument)), ContentHash.ComputeFromJson(EscapesUnsorted)));

            Assert.Equal(WatchHash, watch);
            Assert.Equal(EscapesHash, escapes);
        }
    }

    // ── Key order and whitespace (criterion 2) ───────────────────────────────────────────────────────────────────────────

    [Theory(DisplayName = "Invariant: reversing every object's keys, and re-indenting, gives the same hash (raw and model path)")]
    [MemberData(nameof(ValidExamples))]
    public void KeyOrderAndWhitespaceDoNotChangeTheHash(string file)
    {
        var original = RuleTestContent.ReadExample(file);
        var node = JsonNode.Parse(original)!;
        var reversed = ReverseKeys(node)!;
        var compact = reversed.ToJsonString();
        var indented = reversed.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
        var spaced = original.Replace(",", " ,\r\n\t", StringComparison.Ordinal).Replace(":", " : ", StringComparison.Ordinal);

        Assert.NotEqual(original, compact); // the transformation really changed the text
        var expected = ContentHash.ComputeFromJson(original);

        foreach (var variant in new[] { compact, indented })
        {
            Assert.Equal(expected, ContentHash.ComputeFromJson(variant));
            Assert.Equal(expected, ContentHash.Compute(RuleJson.Parse(variant)));
        }

        // Padding the separators changes whitespace only if no string value holds a comma or a colon. Compare only then.
        if (IsSameValue(original, spaced))
        {
            Assert.Equal(expected, ContentHash.ComputeFromJson(spaced));
        }
    }

    [Fact(DisplayName = "Invariant: the Watch document in two key orders and three layouts has one hash")]
    public void TheWatchDocumentHasOneHashInEveryLayout()
    {
        var node = JsonNode.Parse(WatchDocument)!;
        var variants = new[]
        {
            WatchDocument,
            ReverseKeys(node)!.ToJsonString(),
            ReverseKeys(node)!.ToJsonString(new JsonSerializerOptions { WriteIndented = true }),
            WatchDocument.Replace("\n", "\r\n", StringComparison.Ordinal),
            WatchCanonical,
        };

        Assert.All(variants, v => Assert.Equal(WatchHash, ContentHash.ComputeFromJson(v)));
        Assert.All(variants, v => Assert.Equal(WatchHash, ContentHash.Compute(RuleJson.Parse(v))));
    }

    [Theory(DisplayName = "Invariant: a number spelled 1, 1.0, 1e0 or 10e-1 is the same value and the same hash")]
    [InlineData("1", "1.0")]
    [InlineData("1", "1e0")]
    [InlineData("1", "10e-1")]
    [InlineData("1", "1.000")]
    [InlineData("0.5", "5e-1")]
    [InlineData("0.5", "0.50")]
    [InlineData("100", "1e2")]
    public void NumberSpellingsHaveOneHash(string left, string right)
    {
        Assert.Equal(
            ContentHash.ComputeFromJson("{\"version\":" + left + "}"),
            ContentHash.ComputeFromJson("{\"version\":" + right + "}"));
    }

    // ── Value sensitivity (criterion 3) ──────────────────────────────────────────────────────────────────────────────────

    [Theory(DisplayName = "Sensitive: changing any one leaf value of an example changes the hash, and no two changes collide")]
    [MemberData(nameof(ValidExamples))]
    public void EveryLeafValueChangesTheHash(string file)
    {
        var original = RuleTestContent.ReadExample(file);
        var originalHash = ContentHash.ComputeFromJson(original);
        var leaves = LeafPaths(JsonNode.Parse(original)!).ToList();
        Assert.NotEmpty(leaves);

        var hashes = new HashSet<string> { originalHash };
        foreach (var path in leaves)
        {
            var node = JsonNode.Parse(original)!;
            Mutate(node, path);

            var hash = ContentHash.ComputeFromJson(node.ToJsonString());

            Assert.True(hash != originalHash, $"Changing {string.Join('/', path)} did not change the hash.");
            Assert.True(hashes.Add(hash), $"Changing {string.Join('/', path)} gave a hash another change already gave.");
        }
    }

    [Theory(DisplayName = "Sensitive: removing any one property or array element changes the hash")]
    [MemberData(nameof(ValidExamples))]
    public void EveryRemovalChangesTheHash(string file)
    {
        var original = RuleTestContent.ReadExample(file);
        var originalHash = ContentHash.ComputeFromJson(original);
        var removable = AllPaths(JsonNode.Parse(original)!).Where(p => p.Length > 0).ToList();

        foreach (var path in removable)
        {
            var node = JsonNode.Parse(original)!;
            Remove(node, path);

            Assert.True(
                ContentHash.ComputeFromJson(node.ToJsonString()) != originalHash,
                $"Removing {string.Join('/', path)} did not change the hash.");
        }
    }

    [Theory(DisplayName = "Sensitive: reordering the elements of any array with two different elements changes the hash")]
    [MemberData(nameof(ValidExamples))]
    public void ArrayOrderChangesTheHash(string file)
    {
        AssertEveryReorderingChangesTheHash(file);
    }

    [Fact(DisplayName = "Sensitive: the guard above is not vacuous, the deadline-family example has arrays that can be reordered")]
    public void TheFamilyExampleHasReorderableArrays()
    {
        Assert.True(AssertEveryReorderingChangesTheHash("rule.valid.deadline-family.json") >= 3);
    }

    private static int AssertEveryReorderingChangesTheHash(string file)
    {
        var original = RuleTestContent.ReadExample(file);
        var originalHash = ContentHash.ComputeFromJson(original);
        var reordered = 0;

        foreach (var path in AllPaths(JsonNode.Parse(original)!))
        {
            var node = JsonNode.Parse(original)!;
            if (Navigate(node, path) is not JsonArray array || array.Select(e => e?.ToJsonString()).Distinct().Count() < 2)
            {
                continue;
            }

            var items = array.Select(e => e!.DeepClone()).Reverse().ToList();
            array.Clear();
            foreach (var item in items)
            {
                array.Add(item);
            }

            Assert.NotEqual(originalHash, ContentHash.ComputeFromJson(node.ToJsonString()));
            reordered++;
        }

        return reordered;
    }

    [Fact(DisplayName = "Sensitive: the same offices written in another order are another document")]
    public void OfficeOrderIsSignificant()
    {
        var us = ContentHash.ComputeFromJson("{\"scope\":{\"offices\":[\"US\",\"EP\"]}}");
        var ep = ContentHash.ComputeFromJson("{\"scope\":{\"offices\":[\"EP\",\"US\"]}}");

        Assert.NotEqual(us, ep);
    }

    [Theory(DisplayName = "Sensitive: a change to a value through the model changes the hash")]
    [InlineData("title")]
    [InlineData("version")]
    [InlineData("effective")]
    [InlineData("governingDate")]
    [InlineData("scope")]
    [InlineData("hitPolicy")]
    [InlineData("assurance")]
    [InlineData("slot")]
    public void AModelChangeChangesTheHash(string property)
    {
        var node = JsonNode.Parse(WatchDocument)!;
        switch (property)
        {
            case "title":
                node["title"] = "Hague designation of the US: refusal window.";
                break;
            case "version":
                node["version"] = 2;
                break;
            case "effective":
                node["effective"]!["from"] = "2015-05-14";
                break;
            case "governingDate":
                node["governingDate"]!["kind"] = "assetDate";
                node["governingDate"]!["fact"] = "asset.dates.filing";
                break;
            case "scope":
                node["scope"]!["offices"] = new JsonArray("US", "EP");
                break;
            case "hitPolicy":
                node["hitPolicy"] = "Priority";
                node["priority"] = 10;
                break;
            case "assurance":
                node["assurance"] = "helios-draft";
                break;
            case "slot":
                node["slot"] = "US-DES-HAGUE-REFUSAL-2";
                break;
        }

        var changed = RuleJson.Parse(node.ToJsonString());

        Assert.NotEqual(WatchHash, ContentHash.Compute(changed));
        Assert.Equal(ContentHash.ComputeFromJson(node.ToJsonString()), ContentHash.Compute(changed));
    }

    [Fact(DisplayName = "Sensitive: 'with' on the typed model changes the hash; an equal document has the same hash")]
    public void AWithExpressionChangesTheHash()
    {
        var document = RuleJson.Parse(WatchDocument);

        Assert.Equal(WatchHash, ContentHash.Compute(document with { }));
        Assert.NotEqual(WatchHash, ContentHash.Compute(document with { Version = 2 }));
        Assert.NotEqual(WatchHash, ContentHash.Compute(document with { Title = document.Title + " " }));
    }

    [Fact(DisplayName = "Sensitive: a trailing space or a changed letter in a string is a different document")]
    public void StringsAreCompared()
    {
        var baseline = ContentHash.ComputeFromJson("{\"title\":\"a\"}");

        Assert.NotEqual(baseline, ContentHash.ComputeFromJson("{\"title\":\"a \"}"));
        Assert.NotEqual(baseline, ContentHash.ComputeFromJson("{\"title\":\"A\"}"));
        Assert.NotEqual(baseline, ContentHash.ComputeFromJson("{\"title\":\"а\"}")); // Cyrillic a
        Assert.NotEqual(baseline, ContentHash.ComputeFromJson("{\"Title\":\"a\"}"));
    }

    [Fact(DisplayName = "Sensitive: 1, 1.5, true, \"1\", null, [1] and {\"a\":1} are seven documents")]
    public void ValueKindsAreDistinct()
    {
        var hashes = new[] { "1", "1.5", "true", "\"1\"", "null", "[1]", "{\"a\":1}" }
            .Select(v => ContentHash.ComputeFromJson("{\"x\":" + v + "}"))
            .ToList();

        Assert.Equal(hashes.Count, hashes.Distinct().Count());
    }

    // ── Agreement between the raw path and the model path ────────────────────────────────────────────────────────────────

    [Theory(DisplayName = "Agree: the raw-JSON hash and the model hash are equal for every valid example")]
    [MemberData(nameof(ValidExamples))]
    public void TheRawAndModelPathsAgree(string file)
    {
        var text = RuleTestContent.ReadExample(file);

        Assert.Equal(ContentHash.ComputeFromJson(text), ContentHash.Compute(RuleJson.Parse(text)));
        Assert.Equal(CanonicalJson.Canonicalize(text), CanonicalJson.Serialize(RuleJson.Parse(text)));
    }

    [Theory(DisplayName = "Agree: different valid examples have different hashes")]
    [MemberData(nameof(ValidExamples))]
    public void ExamplesDoNotCollide(string file)
    {
        var mine = ContentHash.ComputeFromJson(RuleTestContent.ReadExample(file));

        foreach (var other in RuleTestContent.RuleExamples("valid").Where(f => f != file))
        {
            Assert.NotEqual(mine, ContentHash.ComputeFromJson(RuleTestContent.ReadExample(other)));
        }
    }

    // ── Helpers ──────────────────────────────────────────────────────────────────────────────────────────────────────────

    private static JsonNode? ReverseKeys(JsonNode? node) => node switch
    {
        null => null,
        JsonObject o => new JsonObject(Enumerable.Reverse(o.ToList()).Select(p => KeyValuePair.Create(p.Key, ReverseKeys(p.Value)))),
        JsonArray a => new JsonArray(a.Select(ReverseKeys).ToArray()),
        _ => node.DeepClone(),
    };

    private static bool IsSameValue(string left, string right)
    {
        try
        {
            return CanonicalJson.Canonicalize(left).SequenceEqual(CanonicalJson.Canonicalize(right));
        }
        catch (CanonicalJsonException)
        {
            return false;
        }
    }

    /// <summary>Every path (property names and array indexes) to a value that is not an object or an array.</summary>
    private static IEnumerable<string[]> LeafPaths(JsonNode node) => AllPaths(node).Where(p => Navigate(node, p) is not (JsonObject or JsonArray));

    /// <summary>Every path to a value, the root (the empty path) included.</summary>
    private static IEnumerable<string[]> AllPaths(JsonNode node)
    {
        yield return [];
        switch (node)
        {
            case JsonObject o:
                foreach (var property in o)
                {
                    if (property.Value is null)
                    {
                        continue;
                    }

                    foreach (var path in AllPaths(property.Value))
                    {
                        yield return [property.Key, .. path];
                    }
                }

                break;
            case JsonArray a:
                for (var i = 0; i < a.Count; i++)
                {
                    foreach (var path in AllPaths(a[i]!))
                    {
                        yield return [i.ToString(System.Globalization.CultureInfo.InvariantCulture), .. path];
                    }
                }

                break;
        }
    }

    private static JsonNode? Navigate(JsonNode root, string[] path)
    {
        var current = root;
        foreach (var token in path)
        {
            current = current is JsonArray array
                ? array[int.Parse(token, System.Globalization.CultureInfo.InvariantCulture)]
                : current![token];
        }

        return current;
    }

    private static void Mutate(JsonNode root, string[] path)
    {
        var leaf = Navigate(root, path)!.AsValue();
        JsonNode changed = leaf.GetValueKind() switch
        {
            JsonValueKind.String => leaf.GetValue<string>() + "~",
            JsonValueKind.Number => leaf.GetValue<double>() + 1,
            JsonValueKind.True => false,
            JsonValueKind.False => true,
            _ => throw new InvalidOperationException("Unexpected leaf kind " + leaf.GetValueKind()),
        };

        var parent = Navigate(root, path[..^1])!;
        if (parent is JsonArray array)
        {
            array[int.Parse(path[^1], System.Globalization.CultureInfo.InvariantCulture)] = changed;
        }
        else
        {
            parent[path[^1]] = changed;
        }
    }

    private static void Remove(JsonNode root, string[] path)
    {
        var parent = Navigate(root, path[..^1])!;
        if (parent is JsonArray array)
        {
            array.RemoveAt(int.Parse(path[^1], System.Globalization.CultureInfo.InvariantCulture));
        }
        else
        {
            ((JsonObject)parent).Remove(path[^1]);
        }
    }
}
