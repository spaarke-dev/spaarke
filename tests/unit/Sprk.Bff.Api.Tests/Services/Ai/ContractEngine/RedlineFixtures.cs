using System.Text;
using System.Text.Json.Nodes;
using Sprk.Bff.Api.Services.Ai.ContractEngine;
using Sprk.Bff.Api.Tests.Seam.Finance;

namespace Sprk.Bff.Api.Tests.Services.Ai.ContractEngine;

/// <summary>
/// The golden markup fixtures of task 021 (<c>tests/fixtures/intake/agreement-redline-summary/*.markup.json</c>): each is the output of RUNNING
/// <c>src/accelerators/core/engines/markup_reader.py</c> on a synthetic corpus file (see the README beside them), never a hand-written change list.
/// </summary>
internal static class RedlineFixtures
{
    public const string Msa = "msa-01-text-markup";
    public const string Services = "svc-01-text-markup";
    public const string Dpa = "dpa-01-text-markup";
    public const string Licence = "lic-01-text-markup";
    public const string Nda = "nda-02-bluefin-harbor-counterparty-markup";

    /// <summary>The reader's output for a tracked-changes .docx that carries ONE formatting-only change among four substantive ones.</summary>
    public const string MsaWithFormatOnly = "msa-01-redline";

    /// <summary>The five text-markup / counterparty-markup fixtures the brief names, as (practice, side, fixture) rows.</summary>
    public static readonly IReadOnlyList<(string Practice, string Side, string Fixture, int Substantive)> Required =
    [
        ("msa", "customer", Msa, 4),
        ("svc", "customer", Services, 4),
        ("dpa", "controller", Dpa, 4),
        ("lic", "licensee", Licence, 4),
        ("nda", "mutual", Nda, 2),
    ];

    /// <summary>
    /// Every code of the <c>markup-changes</c> schema's warning enum. Each has a document in <c>warnings/</c> that is the REAL reader's output for a tiny synthetic input that
    /// makes it raise exactly that code (see the README beside them).
    /// </summary>
    public static readonly IReadOnlyList<string> ReaderWarningCodes =
    [
        "revisions-outside-body", "unpaired-move", "inserted-then-deleted", "comment-not-anchored", "comment-state-not-read", "clause-topics-unmatched", "hidden-text", "unmatched-markup",
    ];

    public static IEnumerable<object[]> ReaderWarningCodeRows() => ReaderWarningCodes.Select(c => new object[] { c });

    public static string WarningJson(string code) =>
        File.ReadAllText(System.IO.Path.Combine(AuthoredActionMirror.RepoRoot(), "tests", "fixtures", "intake", "agreement-redline-summary", "warnings", $"{code}.markup.json"));

    public static ContractRedlineMarkupRead ReadWarning(string code) => ContractRedlineMarkup.Read(BinaryData.FromString(WarningJson(code)));

    /// <summary>A real fixture with its <c>warnings</c> member replaced (or removed when <paramref name="warnings"/> is null). A VARIANT, not a reader output: it exists for the closed-set rules the reader cannot be made to trigger.</summary>
    public static BinaryData WithWarnings(string fixture, JsonNode? warnings)
    {
        var doc = JsonNode.Parse(Json(fixture))!.AsObject();
        if (warnings is null)
        {
            doc.Remove("warnings");
        }
        else
        {
            doc["warnings"] = warnings;
        }

        return BinaryData.FromString(doc.ToJsonString());
    }

    public static string Path(string name) =>
        System.IO.Path.Combine(AuthoredActionMirror.RepoRoot(), "tests", "fixtures", "intake", "agreement-redline-summary", $"{name}.markup.json");

    public static string Json(string name) => File.ReadAllText(Path(name));

    public static BinaryData Data(string name) => BinaryData.FromBytes(Encoding.UTF8.GetBytes(Json(name)));

    public static ContractRedlineMarkupRead Read(string name) => ContractRedlineMarkup.Read(Data(name));

    /// <summary>
    /// A document in the reader's own shape with <paramref name="substantive"/> substantive and <paramref name="formatOnly"/> format-only changes, for the bounds the real
    /// fixtures are too small to reach. NOT a golden fixture: every change is a copy of a change the reader wrote (the first substantive and the format one of the two real
    /// fixtures) with a new id, so the shape is the reader's and only the count is synthetic.
    /// </summary>
    public static BinaryData Synthesized(int substantive, int formatOnly)
    {
        var doc = JsonNode.Parse(Json(Msa))!.AsObject();
        var substantiveTemplate = doc["changes"]!.AsArray().First(c => !c!["format_only"]!.GetValue<bool>())!.DeepClone();
        var formatTemplate = JsonNode.Parse(Json(MsaWithFormatOnly))!["changes"]!.AsArray().First(c => c!["format_only"]!.GetValue<bool>())!.DeepClone();
        var changes = new JsonArray();
        var id = 0;
        for (var i = 0; i < substantive; i++)
        {
            var change = substantiveTemplate.DeepClone();
            change["id"] = "c" + (++id);
            changes.Add(change);
        }

        for (var i = 0; i < formatOnly; i++)
        {
            var change = formatTemplate.DeepClone();
            change["id"] = "c" + (++id);
            changes.Add(change);
        }

        doc["changes"] = changes;
        return BinaryData.FromString(doc.ToJsonString());
    }
}
