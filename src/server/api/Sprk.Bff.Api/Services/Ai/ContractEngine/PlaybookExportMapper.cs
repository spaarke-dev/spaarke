using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Sprk.Bff.Api.Services.Ai.AgentProfiles;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Services.Intake.Engine;

namespace Sprk.Bff.Api.Services.Ai.ContractEngine;

/// <summary>
/// The closed refusal codes of the playbook export's producer (specialist-legal-agents-contracts-r2 task 025). A start refuses with one of these
/// (or one of the profile and practice codes the mapper passes through) before anything is staged or sent. Closed text only (ADR-015).
/// </summary>
public static class PlaybookExportCodes
{
    /// <summary>The mapped <c>playbook.json</c> does not meet <c>legal-playbook.schema.json</c> (or the renderer's own needs); nothing was staged.</summary>
    public const string PlaybookInvalid = "contract.export_playbook_invalid";

    /// <summary>The mapped <c>catalogue.json</c> is not the topics catalogue the renderer reads; nothing was staged.</summary>
    public const string CatalogueInvalid = "contract.export_catalogue_invalid";

    /// <summary>A mapped file is empty or over <see cref="ContractEngineLimits.MaxExportPlaybookFileBytes"/>, or both are over <see cref="ContractEngineLimits.MaxExportPlaybookTotalInputBytes"/> together.</summary>
    public const string TooLarge = "contract.export_too_large";
}

/// <summary>The result of <see cref="PlaybookExportMapper.Map(CompiledAgentProfile, string, string, IReadOnlyDictionary{string, string}?)"/>: the two staged files, or a closed code.</summary>
public sealed record PlaybookExportMapped
{
    /// <summary>A <see cref="PlaybookExportCodes"/>, <see cref="ContractReviewCodes"/> or <see cref="AgentProfileResolutionCodes"/> value; null when mapped.</summary>
    public string? Code { get; init; }

    /// <summary><c>playbook.json</c> (UTF-8, line breaks as LF); null when refused.</summary>
    public byte[]? PlaybookJson { get; init; }

    /// <summary><c>catalogue.json</c> (UTF-8, line breaks as LF); null when refused.</summary>
    public byte[]? CatalogueJson { get; init; }

    /// <summary>The topics (rows) in the playbook; 0 when refused.</summary>
    public int TopicCount { get; init; }

    public bool IsMapped => Code is null && PlaybookJson is not null && CatalogueJson is not null;

    internal static PlaybookExportMapped Refused(string code) => new() { Code = code };
}

/// <summary>
/// Maps the caller's compiled agent profile, for one practice and one side, to the two files the <c>export-playbook</c> engine operation renders as
/// Microsoft's four-column Word playbook (<c>playbook.json</c> per <c>src/accelerators/core/schemas/legal-playbook.schema.json</c> and
/// <c>catalogue.json</c> as <c>render_word_playbook.py</c> reads it), and gates both with the schema's rules before anything is staged (task 025, FR-22).
/// </summary>
/// <remarks>
/// <para><b>Layers.</b> The input is the COMPILED profile: each position is the one in force after the ratchet, so a person-layer override of a firm position
/// is the text exported, never the firm's. The layers that were compiled are named in the playbook's <c>meta.status</c> (the header line of the Word file).</para>
/// <para><b>What a row carries.</b> A position is one plain-text statement, so it is the topic's <c>preferred</c> position (the Instructions column); what
/// follows <see cref="FallbackLabel"/> in it is the topic's <c>fallback</c> (the Compromise Positions column). The Example Text column is empty because a compiled position has
/// no model language. Priority is required by the schema and
/// is not rendered; every row says <c>Medium</c>. No <c>silent_topics</c> and no <c>intro</c> (the schema has no such member): the catalogue's other topics are not known here.</para>
/// <para><b>Topic titles.</b> The BFF holds no topic catalogue (the titles live in the accelerator's <c>topics.yaml</c>), so a row's title is the optional lookup's, or
/// else the topic id's slug in words (<c>nda.term-of-agreement</c> reads "Term of agreement"). The topic id is never shown in the table (<c>--topic-ids none</c>).</para>
/// <para><b>Producer gate (014-C known limit).</b> A renderer exception outside its handled set exits 1, which is a contract error and a dead-letter page, so
/// <see cref="Finish"/> validates both files before staging (the schema's required members, closed members, enums, id pattern and types, plus what the renderer and python-docx
/// need: non-blank text, no control characters), normalises every CR and CRLF to LF, and holds the staging bounds. A refusal is a closed code and nothing is staged.</para>
/// <para><b>Size.</b> The files are written with the default JSON encoder, which writes every non-ASCII character as an escape: 6 bytes for a character in the Basic Multilingual
/// Plane (a worst case of 200 positions of 1,500 such characters, for example CJK, fits the 2 MB bound), but 12 bytes for one outside it. A profile whose text is largely outside the
/// BMP (emoji, rare CJK extensions) can therefore be refused as too large (<see cref="PlaybookExportCodes.TooLarge"/>) well before its 1,500-character limit.</para>
/// <para><b>Version.</b> <c>meta.version</c> is a hash of this export's side, rows and titles (see <c>VersionOf</c>): the same content gives the same version.</para>
/// <para>ADR-015: nothing here logs, and a code never carries position text.</para>
/// <para>§11: <i>Existing</i> - <c>render_word_playbook.py</c> and its schema (reused through the engine job), <see cref="AgentProfileResolver"/>'s compiled profile and
/// <see cref="AgreementPracticeMap"/>. <i>Extension</i> - nothing maps a compiled position to the playbook shape; the dispatch service stages bytes only and the accelerator's
/// own parser reads Markdown, which the BFF does not have. <i>Cost of doing nothing</i> - the engine would be sent an unchecked file, and a malformed one is a dead-letter page.</para>
/// </remarks>
internal static class PlaybookExportMapper
{
    /// <summary>The topic id rule of the schema (<c>^[a-z]+\.[a-z0-9-]+$</c>); <c>\z</c> because .NET's <c>$</c> also matches before a final line feed.</summary>
    private static readonly Regex TopicId = new(
        @"^[a-z]+\.[a-z0-9-]+\z", RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    private static readonly string[] PlaybookMembers = ["title", "meta", "topics", "silent_topics"];
    private static readonly string[] MetaMembers = ["version", "owner", "effective", "jurisdiction_default", "side", "status"];
    /// <summary>The words that set off a position's fallback in its text, as build_firm_layer.py writes them and the position prompts read them.</summary>
    internal const string FallbackLabel = "Acceptable fallback:";

    private static readonly string[] TopicMembers = ["id", "preferred", "fallback", "escalate", "model_language", "model_language_na", "rationale", "priority"];
    private static readonly string[] NullableTexts = ["fallback", "escalate", "model_language", "rationale"];
    private static readonly string[] Priorities = ["High", "Medium", "Low"];

    private static readonly JsonSerializerOptions WriteOptions = new() { WriteIndented = false };

    /// <summary>The practices' words in a title (the practice keys of <see cref="AgreementPracticeMap"/>).</summary>
    private static string PracticeLabel(string practice) => practice switch
    {
        "nda" => "NDA",
        "msa" => "Master services agreement",
        "svc" => "Services agreement",
        "lic" => "Licence agreement",
        "dpa" => "Data processing agreement",
        _ => practice.ToUpperInvariant(),
    };

    /// <summary>
    /// The entry for a caller whose profile has just been resolved: a refusal of the resolver (<c>NO_PROFILE</c>, <c>CALLER_UNRESOLVED</c>, <c>PROFILE_INVALID</c>,
    /// <c>PROFILE_UNAVAILABLE</c>) is returned as its code, with no default profile.
    /// </summary>
    internal static PlaybookExportMapped Map(
        AgentProfileResolution resolution, string? practice, string? side, IReadOnlyDictionary<string, string>? titles = null)
    {
        ArgumentNullException.ThrowIfNull(resolution);
        return resolution.IsResolved
            ? Map(resolution.Profile, practice, side, titles)
            : PlaybookExportMapped.Refused(resolution.RefusalCode ?? AgentProfileResolutionCodes.ProfileUnavailable);
    }

    /// <summary>Maps the positions of <paramref name="practice"/> written for <paramref name="side"/> (see the type remarks), then <see cref="Finish"/>es them.</summary>
    internal static PlaybookExportMapped Map(
        CompiledAgentProfile profile, string? practice, string? side, IReadOnlyDictionary<string, string>? titles = null)
    {
        ArgumentNullException.ThrowIfNull(profile);
        var practiceKey = practice?.Trim();
        if (!AgreementPracticeMap.TryGetType(practiceKey, out _))
        {
            return PlaybookExportMapped.Refused(ContractReviewCodes.PracticeUnknown);
        }

        var sideKey = side?.Trim();
        if (string.IsNullOrEmpty(sideKey) || !AgentProfileCompiler.Sides.Contains(sideKey))
        {
            return PlaybookExportMapped.Refused(ContractReviewCodes.InvalidInput);
        }

        var ofPractice = profile.Positions
            .Where(p => string.Equals(AgreementPracticeMap.PracticeOfTopic(p.TopicId), practiceKey, StringComparison.Ordinal))
            .ToList();
        if (ofPractice.Count == 0)
        {
            return PlaybookExportMapped.Refused(ContractReviewCodes.NoPositionsForType);
        }

        var ofSide = ofPractice.Where(p => string.Equals(p.Side, sideKey, StringComparison.Ordinal)).ToList();
        if (ofSide.Count == 0)
        {
            return PlaybookExportMapped.Refused(ContractReviewCodes.SideMismatch);
        }

        var topics = new JsonArray();
        var catalogue = new JsonArray();
        foreach (var position in ofSide)
        {
            // Checked here too, before any serialisation: the JSON writer throws on an unpaired surrogate, and a refusal must be a code, never an exception.
            if (!IsText(position.Text, nonBlank: true))
            {
                return PlaybookExportMapped.Refused(PlaybookExportCodes.PlaybookInvalid);
            }

            if (!IsText(TitleOf(position.TopicId, titles), nonBlank: true))
            {
                return PlaybookExportMapped.Refused(PlaybookExportCodes.CatalogueInvalid);
            }

            var (preferred, fallback) = SplitFallback(position.Text);
            topics.Add(new JsonObject
            {
                ["id"] = position.TopicId,
                ["preferred"] = preferred,
                ["fallback"] = fallback,
                ["escalate"] = null,
                ["model_language"] = null,
                ["rationale"] = null,
                ["priority"] = "Medium",
            });
            catalogue.Add(new JsonObject { ["id"] = position.TopicId, ["title"] = TitleOf(position.TopicId, titles) });
        }

        var layers = string.Join(", ", profile.Layers.Select(AgentProfileCompiler.LayerName));
        var playbook = new JsonObject
        {
            ["title"] = $"{PracticeLabel(practiceKey!)} playbook - {sideKey}",
            ["meta"] = new JsonObject
            {
                ["version"] = VersionOf(sideKey, topics, catalogue),
                ["side"] = sideKey,
                ["status"] = $"Positions in force (layers: {layers})",
            },
            ["topics"] = topics,
            ["silent_topics"] = new JsonArray(),
        };

        return Finish(playbook.ToJsonString(WriteOptions), new JsonObject { ["topics"] = catalogue }.ToJsonString(WriteOptions));
    }

    /// <summary>A position's text without its fallback, and the fallback. The whole text and null when it has no label, or nothing on one side of it.</summary>
    private static (string Preferred, string? Fallback) SplitFallback(string text)
    {
        var at = text.IndexOf(FallbackLabel, StringComparison.Ordinal);
        var preferred = at < 0 ? "" : text[..at].TrimEnd();
        var fallback = at < 0 ? "" : text[(at + FallbackLabel.Length)..].TrimStart();
        return preferred.Length == 0 || fallback.Length == 0 ? (text, null) : (preferred, fallback);
    }

    /// <summary>
    /// The one gate before staging: parses both files, normalises every CR and CRLF in every string to LF, validates them (<see cref="ValidatePlaybook"/>,
    /// <see cref="ValidateCatalogue"/>), and holds the staging bounds. Returns the bytes to stage, or a closed code with nothing to stage. Pure.
    /// </summary>
    internal static PlaybookExportMapped Finish(string playbookJson, string catalogueJson)
    {
        JsonNode? playbook;
        JsonNode? catalogue;
        try
        {
            playbook = Normalised(JsonNode.Parse(playbookJson, documentOptions: new JsonDocumentOptions { MaxDepth = 16 }));
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException or InvalidOperationException)
        {
            return PlaybookExportMapped.Refused(PlaybookExportCodes.PlaybookInvalid);
        }

        try
        {
            catalogue = Normalised(JsonNode.Parse(catalogueJson, documentOptions: new JsonDocumentOptions { MaxDepth = 16 }));
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException or InvalidOperationException)
        {
            return PlaybookExportMapped.Refused(PlaybookExportCodes.CatalogueInvalid);
        }

        if (ValidatePlaybook(playbook) is not { } topicCount)
        {
            return PlaybookExportMapped.Refused(PlaybookExportCodes.PlaybookInvalid);
        }

        if (!ValidateCatalogue(catalogue))
        {
            return PlaybookExportMapped.Refused(PlaybookExportCodes.CatalogueInvalid);
        }

        var playbookBytes = Encoding.UTF8.GetBytes(playbook!.ToJsonString(WriteOptions));
        var catalogueBytes = Encoding.UTF8.GetBytes(catalogue!.ToJsonString(WriteOptions));
        var size = new[] { playbookBytes.Length, catalogueBytes.Length };
        if (size.Any(n => n < 1 || n > ContractEngineLimits.MaxExportPlaybookFileBytes)
            || (long)playbookBytes.Length + catalogueBytes.Length > ContractEngineLimits.MaxExportPlaybookTotalInputBytes)
        {
            return PlaybookExportMapped.Refused(PlaybookExportCodes.TooLarge);
        }

        return new PlaybookExportMapped { PlaybookJson = playbookBytes, CatalogueJson = catalogueBytes, TopicCount = topicCount };
    }

    /// <summary>
    /// <c>legal-playbook.schema.json</c>'s rules, plus the renderer's: the four members and no other; <c>meta</c> with <c>version</c> and a <c>side</c> of the ten; each topic
    /// with an id of the schema's pattern (once), a non-blank <c>preferred</c> and a <c>priority</c> of High, Medium or Low, optional text members string or null, and
    /// <c>model_language_na</c> only as <c>true</c>; <c>silent_topics</c> ids not repeated from the topics; at least one row; no control character in any text.
    /// Returns the number of rows, or null when the file breaks a rule.
    /// </summary>
    internal static int? ValidatePlaybook(JsonNode? node)
    {
        if (node is not JsonObject root || !OnlyMembers(root, PlaybookMembers) || PlaybookMembers.Any(m => !root.ContainsKey(m)))
        {
            return null;
        }

        if (!IsText(root["title"], nonBlank: true) || root["meta"] is not JsonObject meta || !OnlyMembers(meta, MetaMembers)
            || !IsText(meta["version"], nonBlank: true)
            || meta["side"] is not JsonValue sideValue || !sideValue.TryGetValue<string>(out var side) || !AgentProfileCompiler.Sides.Contains(side))
        {
            return null;
        }

        foreach (var optional in new[] { "owner", "effective", "jurisdiction_default", "status" })
        {
            if (meta.ContainsKey(optional) && !IsText(meta[optional], nonBlank: false))
            {
                return null;
            }
        }

        if (root["topics"] is not JsonArray topics || root["silent_topics"] is not JsonArray silent)
        {
            return null;
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in topics)
        {
            if (item is not JsonObject topic || !OnlyMembers(topic, TopicMembers)
                || !IsId(topic["id"], out var id) || !seen.Add(id)
                || !IsText(topic["preferred"], nonBlank: true)
                || topic["priority"] is not JsonValue priority || !priority.TryGetValue<string>(out var priorityText) || !Priorities.Contains(priorityText, StringComparer.Ordinal))
            {
                return null;
            }

            foreach (var name in NullableTexts)
            {
                if (topic.ContainsKey(name) && topic[name] is not null && !IsText(topic[name], nonBlank: false))
                {
                    return null;
                }
            }

            if (topic.ContainsKey("model_language_na")
                && !(topic["model_language_na"] is JsonValue na && na.TryGetValue<bool>(out var naValue) && naValue))
            {
                return null;
            }
        }

        foreach (var item in silent)
        {
            if (!IsId(item, out var id) || !seen.Add(id))
            {
                return null;
            }
        }

        return topics.Count + silent.Count >= 1 ? topics.Count + silent.Count : null;
    }

    /// <summary>
    /// The catalogue as the renderer reads it: an object whose <c>topics</c> is an array of objects, each with an <c>id</c> of the schema's pattern and a non-blank
    /// <c>title</c> (no control character); an id once. Other members the topics.yaml-as-JSON shape carries are not read by the renderer and are allowed.
    /// </summary>
    internal static bool ValidateCatalogue(JsonNode? node)
    {
        if (node is not JsonObject root || root["topics"] is not JsonArray topics || topics.Count == 0)
        {
            return false;
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in topics)
        {
            if (item is not JsonObject topic || !IsId(topic["id"], out var id) || !seen.Add(id) || !IsText(topic["title"], nonBlank: true))
            {
                return false;
            }
        }

        return true;
    }

    private static bool OnlyMembers(JsonObject node, string[] allowed) => node.All(p => allowed.Contains(p.Key, StringComparer.Ordinal));

    private static bool IsId(JsonNode? node, out string id)
    {
        id = string.Empty;
        if (node is not JsonValue value || !value.TryGetValue<string>(out var text) || !TopicId.IsMatch(text))
        {
            return false;
        }

        id = text;
        return true;
    }

    /// <summary>A JSON string with no character python-docx cannot write: a control character other than LF and tab (CR is gone by now), U+FFFE, U+FFFF or an unpaired surrogate.</summary>
    private static bool IsText(JsonNode? node, bool nonBlank) =>
        node is JsonValue value && value.TryGetValue<string>(out var text) && IsText(text, nonBlank);

    private static bool IsText(string text, bool nonBlank)
    {
        if (nonBlank && string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if ((c < ' ' && c != '\n' && c != '\t') || c is '\uFFFE' or '\uFFFF')
            {
                return false;
            }

            if (char.IsHighSurrogate(c))
            {
                if (i + 1 >= text.Length || !char.IsLowSurrogate(text[i + 1]))
                {
                    return false;
                }

                i++;
            }
            else if (char.IsLowSurrogate(c))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>A copy of <paramref name="node"/> with every CRLF and every lone CR in a string (a value or a member name) replaced by LF.</summary>
    private static JsonNode? Normalised(JsonNode? node) => node switch
    {
        null => null,
        JsonObject o => new JsonObject(o.Select(p => KeyValuePair.Create(Lf(p.Key), Normalised(p.Value)))),
        JsonArray a => new JsonArray(a.Select(Normalised).ToArray()),
        JsonValue v when v.TryGetValue<string>(out var s) => JsonValue.Create(Lf(s)),
        _ => node.DeepClone(),
    };

    private static string Lf(string text) => text.Contains('\r', StringComparison.Ordinal) ? text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n') : text;

    /// <summary>The topic's title: the lookup's (when it has a non-blank one), else the id's slug in words.</summary>
    private static string TitleOf(string topicId, IReadOnlyDictionary<string, string>? titles)
    {
        if (titles is not null && titles.TryGetValue(topicId, out var known) && !string.IsNullOrWhiteSpace(known))
        {
            return known.Trim();
        }

        var slug = topicId[(topicId.IndexOf('.', StringComparison.Ordinal) + 1)..].Replace('-', ' ');
        return slug.Length == 0 ? topicId : string.Concat(char.ToUpper(slug[0], CultureInfo.InvariantCulture).ToString(), slug.AsSpan(1));
    }

    /// <summary>
    /// The playbook's version: the first 12 hex characters of SHA-256 over the UTF-8 bytes of the side, the rows and the catalogue (before the version is written into
    /// the file), so it describes THIS export: the same rows and titles give the same version, and an unrelated profile change (another practice or side) does not change it.
    /// </summary>
    private static string VersionOf(string side, JsonArray topics, JsonArray catalogue) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(side + "\n" + topics.ToJsonString(WriteOptions) + "\n" + catalogue.ToJsonString(WriteOptions))))[..12];
}
