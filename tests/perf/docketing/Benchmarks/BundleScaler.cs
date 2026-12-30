using System.Text;
using System.Text.Json.Nodes;

namespace Docketing.Benchmarks;

/// <summary>
/// Makes a larger release bundle by cloning real rule artifacts under new keys (<c>KEY~sN</c>, new slot, new path). The clones are the real
/// rules, so their shape, fan-out and size are real; their count is synthetic. Every dataset built here is labelled "scaled" wherever it is
/// reported. The real bundle is never changed on disk.
/// </summary>
internal static class BundleScaler
{
    /// <summary>The bundle with clones added until it holds <paramref name="targetRules"/> rule artifacts.</summary>
    internal static byte[] ToRuleCount(byte[] bundle, int targetRules) =>
        Scale(bundle, (rules, _) => rules.Count >= targetRules, _ => true);

    /// <summary>The bundle with clones added until its index holds <paramref name="targetEntries"/> entries (rule x office x IP type of an action-triggered rule), at least.</summary>
    internal static byte[] ToIndexEntries(byte[] bundle, int targetEntries) =>
        Scale(bundle, (_, entries) => entries >= targetEntries, _ => true);

    /// <summary>The bundle with clones of the rules that apply to (<paramref name="office"/>, <paramref name="ipType"/>) added until that key has <paramref name="targetCandidates"/> candidate rules.</summary>
    internal static byte[] ToKeyCandidates(byte[] bundle, string office, string ipType, int targetCandidates)
    {
        var count = 0;
        return Scale(
            bundle,
            (_, _) => count >= targetCandidates,
            source =>
            {
                var applies = Applies(source, office, ipType);
                return applies;
            },
            onKept: kept => count = kept,
            keyCount: (office, ipType));
    }

    private static byte[] Scale(
        byte[] bundle,
        Func<List<JsonObject>, long, bool> done,
        Func<JsonObject, bool> eligible,
        Action<int>? onKept = null,
        (string Office, string IpType)? keyCount = null)
    {
        var root = JsonNode.Parse(bundle)!.AsObject();
        var artifacts = root["artifacts"]!.AsArray();
        var rules = artifacts.OfType<JsonObject>().Where(a => (string?)a["kind"] == "rule").ToList();
        var sources = rules.Where(eligible).Where(r => r["content"]!["match"]!["trigger"] is JsonValue or JsonArray).ToList();
        long entries = rules.Sum(Entries);

        var candidates = keyCount is { } key ? rules.Count(r => Applies(r, key.Office, key.IpType) && r["content"]!["match"]!["trigger"] is JsonValue or JsonArray) : 0;
        onKept?.Invoke(candidates);

        var added = new List<JsonObject>();
        var all = new List<JsonObject>(rules);
        var n = 0;
        while (!done(all, entries) && sources.Count > 0)
        {
            var source = sources[n % sources.Count];
            var clone = (JsonObject)source.DeepClone();
            var suffix = "~s" + (n + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
            var content = clone["content"]!.AsObject();
            content["ruleKey"] = (string)content["ruleKey"]! + suffix;
            content["slot"] = (string)content["slot"]! + suffix;
            clone["path"] = ((string)clone["path"]!).Replace(".json", suffix + ".json", StringComparison.Ordinal);
            added.Add(clone);
            all.Add(clone);
            entries += Entries(clone);
            if (keyCount is { } k && Applies(clone, k.Office, k.IpType))
            {
                candidates++;
                onKept?.Invoke(candidates);
            }

            n++;
        }

        foreach (var clone in added)
        {
            artifacts.Add(clone);
        }

        return Encoding.UTF8.GetBytes(root.ToJsonString());
    }

    private static long Entries(JsonObject artifact)
    {
        var content = artifact["content"]!.AsObject();
        if (content["match"]!["trigger"] is not (JsonValue or JsonArray))
        {
            return 0;
        }

        return (long)content["scope"]!["offices"]!.AsArray().Count * content["scope"]!["ipTypes"]!.AsArray().Count;
    }

    private static bool Applies(JsonObject artifact, string office, string ipType)
    {
        var scope = artifact["content"]!["scope"]!;
        var offices = scope["offices"]!.AsArray().Select(o => (string?)o).ToList();
        var types = scope["ipTypes"]!.AsArray().Select(o => (string?)o).ToList();
        return (offices.Contains(office) || offices.Contains("ANY")) && types.Contains(ipType);
    }
}
