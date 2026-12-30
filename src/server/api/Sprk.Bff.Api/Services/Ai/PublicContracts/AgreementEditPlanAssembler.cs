using System.Collections.Frozen;
using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml;
using Json.Schema;
using Sprk.Bff.Api.Services.Ai.AgentProfiles;

namespace Sprk.Bff.Api.Services.Ai.PublicContracts;

/// <summary>Raised by <see cref="AgreementEditPlanAssembler"/>; carries a reason code and the JSON path that failed, never content.</summary>
internal sealed class AgreementOutputRefusal(string reasonCode, string path) : Exception($"Refused at '{path}'.")
{
    public string ReasonCode { get; } = reasonCode;

    public string Path { get; } = path;
}

/// <summary>
/// Turns the <c>agreement-edit-plan</c> Action's output (topic-keyed edits) into the complete plan the redline engines take, and
/// refuses anything that is not safe to hand them (spaarke-intake-pipeline-r1 task 004, FR-02, NFR-09).
/// </summary>
/// <remarks>
/// <para>
/// <b>Who writes what.</b> The model writes only the edits: where (<c>para</c>, <c>find</c>/<c>after</c>), what
/// (<c>old</c>, <c>replace</c>, <c>insert</c>), why (<c>comment</c>), which topic, and the words of its summary row. This class
/// writes <c>author</c>, <c>initials</c>, <c>date</c>, <c>provenance</c>, <c>agreement</c>, <c>review_basis</c> (the pinned standard's
/// version, with <c>source</c> "spaarke-baseline" and <c>playbook</c> null: the pinned standard is the Spaarke baseline, not a customer's
/// tailored playbook, so the provenance line says "Spaarke baseline positions (not tailored)" as the accelerator's
/// <c>baseline_standards_line</c> does, and the engine's summary intro (<c>fill_intro</c>, which reads <c>playbook</c> first) prints the
/// baseline wording with the version rather than naming a playbook; the name stays on <see cref="AgreementEditPlan.StandardName"/>), the bookmarks and the summary numbering and links. A bookmark name or an <c>n</c> from a model could collide or
/// skip a number and the engines refuse the plan, so neither is ever asked of it.
/// </para>
/// <para>
/// <b>Structured Outputs.</b> The Action's output schema is the strict-mode subset: every member required, optional ones nullable,
/// no <c>oneOf</c>, <c>format</c>, <c>pattern</c> or length bound. The rules that subset cannot express (an edit is a replacement or a
/// pure insertion, never both; a pattern on the topic id; the date format) are enforced here by validating the assembled plan
/// against the accelerator's own <c>edit-plan.schema.json</c>, plus the topic check against the pinned standard.
/// </para>
/// <para>
/// <b>Anchoring = a closed para_key list plus an exact-match pre-check; there is no fuzzy matching anywhere.</b> See
/// <see cref="AgreementSegmentation"/>. An edit whose anchors do not fit is listed as refused with a closed-set code and left out of the plan.
/// </para>
/// <para>
/// <b>One edit's fault never costs the plan.</b> A malformed edit (a missing member, a topic outside the pinned standard, a shape the
/// engine's <c>validate_plan</c> rejects) is refused on its own as <see cref="AgreementRefusalCodes.EditInvalid"/>. Only faults of the
/// output as a whole are thrown: not an object, no <c>edits</c> or <c>unplaceable</c> array, or an <c>unplaceable</c> finding that names
/// no section or no pinned topic. The summary row is one nullable object in the model's schema (<c>summaryRow</c>), so the model cannot
/// write half a row (live run 2026-11-26, D1).
/// </para>
/// <para>
/// <b>Refusals carry no content</b> (ADR-015): a reason code and a JSON path only. Schema errors are reduced to the instance location.
/// </para>
/// </remarks>
internal static class AgreementEditPlanAssembler
{
    /// <summary>The skill named on the plan's provenance line: the Action's code.</summary>
    internal const string SkillName = "agreement-edit-plan";

    /// <summary>The Action's <c>$version</c>; a contract test pins it to <c>agreement-edit-plan.action.json</c>.</summary>
    internal const string SkillVersion = "1";

    private static readonly JsonSerializerOptions PlanJson = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private static readonly Lazy<JsonSchema> EditPlanSchema = new(
        () => JsonSchema.FromText(PinnedNdaStandard.ReadResource(PinnedNdaStandard.EditPlanSchemaResource)));

    // JsonSchema.Net 7.3.4's Evaluate is not safe for concurrent calls on one schema instance (measured in
    // RuleBodySchemaValidator, which serialises the same way); a false IsValid here would send a malformed plan to the engines.
    private static readonly object EvaluationGate = new();

    /// <summary>
    /// Builds the plan from the model's <c>edits</c>. <paramref name="segmentation"/> is the closed list of anchors: an edit whose
    /// <c>para</c> or quotes do not fit it exactly is refused (<see cref="AgreementEditPlan.RefusedEdits"/>), never re-anchored to other text.
    /// </summary>
    public static AgreementEditPlan Assemble(
        JsonElement output, AgreementSegmentation segmentation, AgreementEditPlanRequest request, DateTimeOffset reviewedAt) =>
        AssembleCore(output, segmentation, reviewedAt, new PlanFrame(
            request.Author,
            request.Initials,
            request.FileName,
            PinnedNdaStandard.TopicIds,
            $"Standards: Spaarke baseline positions (not tailored) v{PinnedNdaStandard.Version} · Skill: {SkillName} v{SkillVersion}",
            () => new JsonObject
            {
                ["playbook"] = null,
                ["version"] = PinnedNdaStandard.Version,
                ["source"] = "spaarke-baseline",
                ["side"] = "mutual",
                ["posture"] = "balanced",
            },
            PinnedNdaStandard.Name,
            PinnedNdaStandard.Version));

    // ── Positions plan (specialist-legal-agents-contracts-r2 task 010) ──────────────────────────────────────────────

    /// <summary>The skill named on a positions plan's provenance line: the sibling Action's code.</summary>
    internal const string PositionSkillName = "agreement-position-plan";

    /// <summary>The sibling Action's <c>$version</c>; a contract test pins it to <c>agreement-position-plan.action.json</c>.</summary>
    internal const string PositionSkillVersion = "1";

    /// <summary>
    /// The sides <c>edit-plan.schema.json</c>'s <c>review_basis.side</c> accepts: all ten sides of <c>legal-playbook.schema.json</c>
    /// <c>meta.side</c> since accelerator PR #3945 (a release-gate test keeps the two enums equal). Any other side is omitted, which the schema
    /// allows.
    /// </summary>
    internal static readonly FrozenSet<string> ReviewBasisSides = FrozenSet.ToFrozenSet(
        ["mutual", "disclosing", "receiving", "customer", "supplier", "provider", "licensor", "licensee", "controller", "processor"],
        StringComparer.Ordinal);

    /// <summary>
    /// Builds a positions plan: the same plan completion, per-edit refusal and schema validation as <see cref="Assemble"/>, with the request's
    /// position topics as the closed topic set and the profile as the review basis (<c>source</c> "customer": the firm's own positions, not the
    /// Spaarke baseline), then the per-position outcomes (FR-07). The positions were checked by the facade before the run (one per topic, all for
    /// <see cref="AgreementPositionPlanRequest.PartySide"/>).
    /// </summary>
    public static AgreementPositionPlan AssemblePositionPlan(
        JsonElement output, AgreementSegmentation segmentation, AgreementPositionPlanRequest request, DateTimeOffset reviewedAt)
    {
        var topics = request.Positions.Select(p => p.TopicId).ToFrozenSet(StringComparer.Ordinal);
        var side = request.PartySide.Trim();
        var plan = AssembleCore(output, segmentation, reviewedAt, new PlanFrame(
            request.Author,
            request.Initials,
            request.FileName,
            topics,
            $"Standards: {AgreementPositionPlanRequest.StandardName} positions ({request.ContractType.Trim()}, {side}) {request.ProfileVersion.Trim()} · Skill: {PositionSkillName} v{PositionSkillVersion}",
            () =>
            {
                var basis = new JsonObject
                {
                    ["playbook"] = AgreementPositionPlanRequest.StandardName,
                    ["version"] = request.ProfileVersion.Trim(),
                    ["source"] = "customer",
                };
                if (ReviewBasisSides.Contains(side))
                {
                    basis["side"] = side;
                }

                basis["posture"] = "balanced";
                return basis;
            },
            AgreementPositionPlanRequest.StandardName,
            request.ProfileVersion.Trim()));

        // The rewrite path (ReplanRefusedEditsAsync) rewrites against the pinned NDA standard. A positions refusal on an nda.* topic would be
        // rewritten to the Spaarke baseline instead of the attorney's position, so positions refusals carry no content and CanRewrite is false
        // for them. The content is kept apart, on a type the NDA rewrite does not accept (AgreementPositionRefusedEdit), for the positions
        // rewrite (ReplanRefusedPositionEditsAsync, task 020).
        var replannable = plan.RefusedEdits
            .Where(r => r.Content is not null)
            .Select(r => new AgreementPositionRefusedEdit(r.Index, r.Code, r.TopicId, r.Content!))
            .ToList();
        plan = plan with { RefusedEdits = plan.RefusedEdits.Select(r => r with { Content = null }).ToList() };

        return new AgreementPositionPlan
        {
            Plan = plan,
            PositionOutcomes = ReadOutcomes(RequireObject(output, "$"), request.Positions, plan),
            RefusedForReplan = replannable,
        };
    }

    /// <summary>
    /// One outcome per position, in the request's order. The plan decides the three <c>deviates_*</c> codes (a kept edit, else only refused edits,
    /// else an unplaceable finding on the topic); the model's <c>outcomes</c> decide only between <c>meets</c> and <c>meets_clause_absent</c> for a
    /// position the plan does not touch. Fail closed (FR-07): the model's list must name every position and nothing else, with one outcome each (the same
    /// outcome repeated is one outcome), and a position the model calls <c>deviates</c> with nothing in the plan to show for it is a contradiction, never read as met.
    /// </summary>
    private static List<AgreementPositionOutcome> ReadOutcomes(JsonElement root, IReadOnlyList<AgentPosition> positions, AgreementEditPlan plan)
    {
        var topics = positions.Select(p => p.TopicId).ToHashSet(StringComparer.Ordinal);
        var stated = new Dictionary<string, (string Outcome, string Path)>(StringComparer.Ordinal);
        var index = -1;
        foreach (var item in RequireArray(root, "outcomes", "$"))
        {
            index++;
            var path = $"$.outcomes[{index}]";
            var source = RequireObject(item, path);
            var topic = RequireString(source, "topic", path);
            if (!topics.Contains(topic))
            {
                throw new AgreementOutputRefusal(AgreementAiException.OutputInvalid, $"{path}.topic");
            }

            var outcome = RequireString(source, "outcome", path);
            if (outcome is not ("meets" or "clause_absent" or "deviates"))
            {
                throw new AgreementOutputRefusal(AgreementAiException.OutputInvalid, $"{path}.outcome");
            }

            if (stated.TryGetValue(topic, out var first))
            {
                if (first.Outcome != outcome)
                {
                    throw new AgreementOutputRefusal(AgreementAiException.OutputInvalid, $"{path}.topic");
                }

                continue; // the same outcome said twice; a position left out is still caught by the count below
            }

            stated[topic] = (outcome, $"{path}.outcome");
        }

        if (stated.Count != topics.Count)
        {
            throw new AgreementOutputRefusal(AgreementAiException.OutputInvalid, "$.outcomes");
        }

        var edited = plan.TopicIds.ToHashSet(StringComparer.Ordinal);
        var refused = plan.RefusedEdits.Select(r => r.TopicId).ToHashSet(StringComparer.Ordinal);
        var unplaceable = plan.UnplaceableFindings.Select(u => u.TopicId).ToHashSet(StringComparer.Ordinal);

        return positions.Select(p =>
        {
            var code = edited.Contains(p.TopicId) ? AgreementPositionOutcomeCodes.DeviatesEdited
                : refused.Contains(p.TopicId) ? AgreementPositionOutcomeCodes.DeviatesRefused
                : unplaceable.Contains(p.TopicId) ? AgreementPositionOutcomeCodes.DeviatesUnplaceable
                : stated[p.TopicId].Outcome switch
                {
                    "meets" => AgreementPositionOutcomeCodes.Meets,
                    "clause_absent" => AgreementPositionOutcomeCodes.MeetsClauseAbsent,
                    _ => throw new AgreementOutputRefusal(AgreementAiException.OutputInvalid, stated[p.TopicId].Path),
                };
            return new AgreementPositionOutcome(p.TopicId, p.Side, code);
        }).ToList();
    }

    /// <summary>
    /// What differs between an intake NDA plan and a positions plan: the closed topic set, the provenance line, the review basis and the standard
    /// named on the result. Everything else (anchoring, refusal, completion, schema validation) is shared.
    /// </summary>
    private sealed record PlanFrame(
        string? Author,
        string? Initials,
        string? FileName,
        IReadOnlySet<string> Topics,
        string Provenance,
        Func<JsonObject> ReviewBasis,
        string StandardName,
        string StandardVersion);

    private static AgreementEditPlan AssembleCore(
        JsonElement output, AgreementSegmentation segmentation, DateTimeOffset reviewedAt, PlanFrame frame)
    {
        var root = RequireObject(output, "$");

        var builder = new PlanBuilder(segmentation.BeginPlan());
        var refused = new List<AgreementRefusedEdit>();
        var index = -1;

        foreach (var item in RequireArray(root, "edits", "$"))
        {
            index++;

            // A fault in one edit refuses that edit only; the rest of the plan is kept (live run 2026-11-26, D1).
            var e = ReadEdit(item, $"$.edits[{index}]", frame.Topics, out var pinnedTopic);
            if (e is null)
            {
                refused.Add(new AgreementRefusedEdit(index, AgreementRefusalCodes.EditInvalid, pinnedTopic ?? string.Empty)
                {
                    Content = pinnedTopic is null ? null : RawContent(item),
                });
                continue;
            }

            // Exact-match anchor pre-check, in plan order against the clause as the kept edits leave it. No closest match, and no repair of a
            // quote that is not found; only the full stop at an insertion's anchor is moved over (FitToFullStop).
            var code = builder.TryAdd(e);
            if (code is not null)
            {
                refused.Add(new AgreementRefusedEdit(index, code, e.Topic) { Content = ContentOf(e) });
            }
        }

        var edits = builder.Edits;
        var bookmarks = builder.Bookmarks;
        var topicIds = builder.TopicIds;
        var unplaceable = ReadUnplaceable(root, segmentation, frame.Topics);

        var plan = new JsonObject
        {
            ["author"] = string.IsNullOrWhiteSpace(frame.Author) ? AgreementEditPlanRequest.DefaultAuthor : frame.Author.Trim(),
            ["initials"] = string.IsNullOrWhiteSpace(frame.Initials) ? AgreementEditPlanRequest.DefaultInitials : frame.Initials.Trim(),
            ["date"] = reviewedAt.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture),
            ["provenance"] = frame.Provenance,
        };

        if (!string.IsNullOrWhiteSpace(frame.FileName))
        {
            plan["agreement"] = new JsonObject { ["file_name"] = frame.FileName.Trim() };
        }

        plan["review_basis"] = frame.ReviewBasis();

        if (bookmarks.Count > 0)
        {
            plan["bookmarks"] = bookmarks;
        }

        plan["edits"] = edits;

        ValidateAgainstSchema(plan);

        return new AgreementEditPlan
        {
            PlanJson = plan.ToJsonString(PlanJson),
            StandardName = frame.StandardName,
            StandardVersion = frame.StandardVersion,
            TopicIds = topicIds,
            EditCount = edits.Count,
            RefusedEdits = refused,
            UnplaceableFindings = unplaceable,
        };
    }

    // ── Rewrite of refused edits (spaarke-intake-pipeline-r1 task 015b) ─────────────────────────────────────────────

    /// <summary>True when a refused edit can be sent for a rewrite: it kept its content and names a topic of the pinned standard.</summary>
    internal static bool CanRewrite(AgreementRefusedEdit refused) =>
        refused.Content is not null && PinnedNdaStandard.TopicIds.Contains(refused.TopicId);

    /// <summary>
    /// Reads the kept plan (the first-pass plan without the refused edits) and checks it is a plan the engines would accept. A caller bug, so
    /// an <see cref="ArgumentException"/> that names no content.
    /// </summary>
    internal static JsonObject ParseKeptPlan(string keptPlanJson, AgreementSegmentation segmentation)
    {
        JsonObject? plan;
        try
        {
            plan = JsonNode.Parse(keptPlanJson) as JsonObject;
        }
        catch (JsonException)
        {
            plan = null;
        }

        if (plan is null || plan["edits"] is not JsonArray)
        {
            throw new ArgumentException("The kept plan is not an edit plan.", nameof(keptPlanJson));
        }

        try
        {
            ValidateAgainstSchema(plan);
        }
        catch (AgreementOutputRefusal)
        {
            throw new ArgumentException("The kept plan does not validate against the edit plan schema.", nameof(keptPlanJson));
        }

        // Replay now, before any model call: a kept edit that does not fit the segmentation is a caller bug, and a rewrite cannot be checked against it.
        _ = PlanBuilder.FromKeptPlan(segmentation, plan);
        return plan;
    }

    /// <summary>
    /// The kept plan's edits as the rewrite prompt shows them: the words each one changed, so a rewrite does not quote words an earlier kept
    /// edit already replaced (live run 2026-11-26, D2). No comment or summary text.
    /// </summary>
    internal static IReadOnlyList<object> KeptEditsForPrompt(JsonObject keptPlan) =>
        keptPlan["edits"]!.AsArray().OfType<JsonObject>().Select(e => (object)new
        {
            para = (string?)e["para"],
            find = (string?)e["find"],
            old = (string?)e["old"],
            replace = (string?)e["replace"],
            after = (string?)e["after"],
            insert = (string?)e["insert"],
        }).ToList();

    /// <summary>
    /// Turns the rewrite Action's output (at most one edit per refused edit, each with the <c>refused_index</c> it replaces) into the kept plan
    /// with the accepted rewrites appended. Every rewrite goes through the SAME per-edit rules and the SAME exact-match anchor pre-check as a first-pass edit,
    /// against the clause as the kept edits and the earlier accepted rewrites leave it; one that fails is reported as still refused with the
    /// pre-check's code. Never repairs, never asks again.
    /// </summary>
    /// <param name="refused">Every refused edit of the request (those <see cref="CanRewrite"/> refuses are returned untouched).</param>
    public static AgreementReplanResult AssembleReplan(
        JsonElement output, AgreementSegmentation segmentation, JsonObject keptPlan, IReadOnlyList<AgreementRefusedEdit> refused) =>
        AssembleReplan(output, segmentation, keptPlan, refused, PinnedNdaStandard.TopicIds);

    /// <summary>
    /// The same rewrite assembly against any topic set: the pinned NDA standard's (the overload above), or a positions review's own
    /// (<see cref="IAgreementAi.ReplanRefusedPositionEditsAsync"/>). A refused edit is rewritable when it kept its content and names a topic of
    /// <paramref name="topicIds"/>; a rewrite must keep the topic of the edit it replaces and belong to <paramref name="topicIds"/> too.
    /// </summary>
    internal static AgreementReplanResult AssembleReplan(
        JsonElement output, AgreementSegmentation segmentation, JsonObject keptPlan, IReadOnlyList<AgreementRefusedEdit> refused, IReadOnlySet<string> topicIds)
    {
        var root = RequireObject(output, "$");
        var rewritable = refused.Where(r => r.Content is not null && topicIds.Contains(r.TopicId)).ToDictionary(r => r.Index);

        // The first rewrite of an index wins; a second one for it, or one for an index that was not asked for, is dropped.
        var byIndex = new SortedDictionary<int, JsonElement>();
        var position = -1;
        foreach (var item in RequireArray(root, "edits", "$"))
        {
            position++;
            var path = $"$.edits[{position}]";
            if (RequireObject(item, path).TryGetProperty("refused_index", out var indexElement)
                && indexElement.ValueKind == JsonValueKind.Number && indexElement.TryGetInt32(out var refusedIndex))
            {
                if (rewritable.ContainsKey(refusedIndex))
                {
                    byIndex.TryAdd(refusedIndex, item);
                }
            }
            else
            {
                throw new AgreementOutputRefusal(AgreementAiException.OutputInvalid, $"{path}.refused_index");
            }
        }

        var builder = PlanBuilder.FromKeptPlan(segmentation, keptPlan);
        var replacements = new List<AgreementEditReplacement>();
        var stillRefused = refused.Where(r => !rewritable.ContainsKey(r.Index)).ToList();

        foreach (var original in rewritable.Values.OrderBy(r => r.Index))
        {
            if (!byIndex.TryGetValue(original.Index, out var item))
            {
                stillRefused.Add(original); // the model wrote no rewrite: the refusal and its code stand
                continue;
            }

            // The same per-edit rules; a rewrite must keep the topic of the edit it replaces.
            var e = ReadEdit(item, $"$.edits[{original.Index}]", topicIds, out _);
            var code = e is null || !string.Equals(e.Topic, original.TopicId, StringComparison.Ordinal)
                ? AgreementRefusalCodes.EditInvalid
                : builder.TryAdd(e);
            if (code is null)
            {
                replacements.Add(new AgreementEditReplacement(original.Index, original.TopicId));
            }
            else
            {
                stillRefused.Add(new AgreementRefusedEdit(original.Index, code, original.TopicId) { Content = original.Content });
            }
        }

        // The kept plan may have lost the edits the engine refused (their summary rows with them), so its numbers can have a gap that the
        // engine's summary table does not accept (rows must be 1..N in plan order): renumber the merged plan.
        builder.RenumberSummaries();

        var plan = (JsonObject)keptPlan.DeepClone();
        plan["edits"] = builder.Edits;
        if (builder.Bookmarks.Count > 0)
        {
            plan["bookmarks"] = builder.Bookmarks;
        }

        ValidateAgainstSchema(plan);

        return new AgreementReplanResult
        {
            PlanJson = plan.ToJsonString(PlanJson),
            EditCount = builder.Edits.Count,
            Replacements = replacements,
            StillRefused = stillRefused.OrderBy(r => r.Index).ToList(),
        };
    }

    /// <summary>
    /// The edits of one plan under construction and the exact-match anchor check they are made against. First-pass edits and rewrites both
    /// go through <see cref="TryAdd"/>, so a rewrite is checked by exactly the rules (and numbered and bookmarked by exactly the code) of an edit of the first pass.
    /// </summary>
    private sealed class PlanBuilder
    {
        private readonly AgreementSegmentation.AnchorChecker _anchors;
        private int _summaryNumber;

        public PlanBuilder(AgreementSegmentation.AnchorChecker anchors) => _anchors = anchors;

        public JsonArray Edits { get; } = new();

        public JsonObject Bookmarks { get; private set; } = new();

        public List<string> TopicIds { get; } = [];

        /// <summary>
        /// Starts from the kept plan: its edits are replayed through the anchor check (so the clause is as the kept edits leave it), its
        /// bookmarks are kept, and summary numbering continues after its highest <c>n</c>.
        /// </summary>
        public static PlanBuilder FromKeptPlan(AgreementSegmentation segmentation, JsonObject keptPlan)
        {
            var builder = new PlanBuilder(segmentation.BeginPlan());
            if (keptPlan["bookmarks"] is JsonObject bookmarks)
            {
                builder.Bookmarks = (JsonObject)bookmarks.DeepClone();
            }

            var i = -1;
            foreach (var node in keptPlan["edits"]!.AsArray())
            {
                i++;
                var edit = node as JsonObject ?? throw new ArgumentException("The kept plan has an edit that is not an object.", "keptPlanJson");
                var code = builder._anchors.Check(
                    (string)edit["para"]!, (string?)edit["find"], (string?)edit["old"], (string?)edit["replace"], (string?)edit["after"], (string?)edit["insert"]);
                if (code is not null)
                {
                    // Never the text: the index and the engine's code only.
                    throw new ArgumentException($"Kept plan edit {i} does not fit the segmentation ({code}).", "keptPlanJson");
                }

                builder.Edits.Add(edit.DeepClone());
                if ((string?)edit["topic"] is { } topic && !builder.TopicIds.Contains(topic, StringComparer.Ordinal))
                {
                    builder.TopicIds.Add(topic);
                }

                if (edit["summary"]?["n"] is JsonValue n && n.TryGetValue<int>(out var number))
                {
                    builder._summaryNumber = Math.Max(builder._summaryNumber, number);
                }
            }

            return builder;
        }

        /// <summary>Numbers the summary rows 1..k in plan order (only edits that carry a summary), as the engine's summary table requires.</summary>
        public void RenumberSummaries()
        {
            var n = 0;
            foreach (var edit in Edits)
            {
                if (edit?["summary"] is JsonObject summary)
                {
                    summary["n"] = ++n;
                }
            }

            _summaryNumber = n;
        }

        /// <summary>
        /// The insertion with its anchor on the right side of the full stop. The model quotes the end of a sentence with or without its
        /// full stop, whatever it inserts, so a fragment can land after the stop ("jurisdiction. except that...") and a new sentence before
        /// it ("secret The Recipient tells no one.."). A fragment moves before the stop, a whole sentence after it, and words that stay
        /// before a stop do not bring a second one. The anchor only moves over that one stop, and only when the model's own quote is
        /// found; the clause's own words never change.
        /// </summary>
        private ModelEdit FitToFullStop(ModelEdit e)
        {
            if (string.IsNullOrWhiteSpace(e.After) || string.IsNullOrWhiteSpace(e.Insert) || _anchors.Around(e.Para, e.After) is not var (before, following))
            {
                return e;
            }

            var insert = e.Insert.Trim();
            var quote = e.After.TrimEnd();
            if (quote.EndsWith('.'))
            {
                var next = following.TrimStart();
                var endsSentence = (next.Length == 0 || !char.IsLower(next[0])) && !Abbreviation.IsMatch(quote);
                if (!endsSentence || !Fragment.IsMatch(insert))
                {
                    return e;
                }

                // Without its full stop the quote may stand elsewhere too: take in the words before it until it is unique again. When none
                // is, the edit is refused like any other quote that is not unique.
                var text = before + quote[..^1];
                var start = before.Length;
                while (_anchors.Around(e.Para, text[start..]) is null && start > 0)
                {
                    start = start < 2 ? 0 : text.LastIndexOf(' ', start - 2) + 1;
                }

                return e with { After = text[start..], Insert = (CommaBefore.IsMatch(insert) ? ", " : string.Empty) + WithoutFinalStop(insert) };
            }

            if (!following.StartsWith('.') || (following.Length > 1 && !char.IsWhiteSpace(following[1])))
            {
                return e;
            }

            return WholeSentence.IsMatch(insert)
                ? e with { After = e.After + ".", Insert = insert }
                : e with { Insert = WithoutFinalStop(e.Insert.TrimEnd()) };
        }

        private static string WithoutFinalStop(string insert) => insert.Length > 1 && insert.EndsWith('.') ? insert[..^1] : insert;

        /// <summary>Checks one well-formed edit against the clause and, when it fits, appends it. Returns the refusal code, or null when it was added.</summary>
        public string? TryAdd(ModelEdit e)
        {
            e = FitToFullStop(e);
            e = e with { Insert = SpacedInsert(e.After, e.Insert) };
            var code = _anchors.Check(e.Para, e.Find, e.Old, e.Replace, e.After, e.Insert);
            if (code is not null)
            {
                return code;
            }

            var para = e.Para;
            var edit = new JsonObject { ["para"] = para };
            AddIfPresent(edit, "find", e.Find);
            AddIfPresent(edit, "old", e.Old);
            AddIfPresent(edit, "replace", e.Replace);
            AddIfPresent(edit, "after", e.After);
            AddIfPresent(edit, "insert", e.Insert);
            AddIfPresent(edit, "comment", e.Comment);
            edit["topic"] = e.Topic;

            if (e.Summary is { } row)
            {
                if (Bookmarks[para] is null)
                {
                    var taken = Bookmarks.Select(b => (string?)b.Value).ToHashSet(StringComparer.Ordinal);
                    var next = Bookmarks.Count + 1;
                    while (taken.Contains($"NDA_Sec{next}"))
                    {
                        next++;
                    }

                    Bookmarks[para] = $"NDA_Sec{next}";
                }

                edit["summary"] = new JsonObject
                {
                    ["n"] = ++_summaryNumber,
                    ["section"] = row.Section,
                    ["bookmark"] = Bookmarks[para]!.GetValue<string>(),
                    ["issue"] = row.Issue,
                    ["revision"] = row.Revision,
                    ["priority"] = row.Priority,
                };
            }

            Edits.Add(edit);
            if (!TopicIds.Contains(e.Topic, StringComparer.Ordinal))
            {
                TopicIds.Add(e.Topic);
            }

            return null;
        }
    }

    /// <summary>A quote whose last full stop belongs to a short form ("Acme Inc.", "U.S."), not only to the sentence. "Exhibit A." is none.</summary>
    private static readonly Regex Abbreviation = new(
        @"\b(?:Inc|INC|Ltd|LTD|Corp|CORP|Co|CO|Pty|PTY|Bros|No|Nos|Art|Sec|etc|(?<!\b(?:Exhibit|Schedule|Annex|Appendix|Attachment|Part|Party)\s)\p{L})\.$",
        RegexOptions.CultureInvariant);

    /// <summary>A fragment of the sentence before it: a lower-case word (also in brackets) or a comma, but not a list item ("c. ...", "ii) ...").</summary>
    private static readonly Regex Fragment = new(@"^(?!(?:[a-z]|[ivx]{1,5})[.)]\s)(?:\p{Ll}|[,;]|\(\p{Ll}+\s)", RegexOptions.CultureInvariant);

    /// <summary>A fragment that a comma separates from the words it qualifies.</summary>
    private static readonly Regex CommaBefore = new(@"^(?:except|provided(?=,|\s+(?:that|however)\b)|but|including|which|unless)\b", RegexOptions.CultureInvariant);

    /// <summary>
    /// Words that end in a full stop and start with a capital (after an opening quote or an item number): at least four, so not a name such
    /// as "County.", or three when the first one opens a sentence.
    /// </summary>
    private static readonly Regex WholeSentence = new(
        @"^(?:(?:\([a-z0-9]{1,4}\)|\d+\.(?:\d+\.?)*|[a-z][.)])\s+)?[""'\u201C\u2018]?(?:\p{Lu}\S*(?:\s+\S+){2,}|(?:The|This|These|Each|Any|All|No|Neither|Either|Such|Nothing)(?:\s+\S+){1,})\s+\S*\.[""'\u201D\u2019)]?$",
        RegexOptions.CultureInvariant);

    /// <summary>
    /// The insertion with the space that belongs between it and the words around it. The engine writes <c>insert</c> exactly as given,
    /// right after the anchor, and the Action asks for the standard's sentences word for word, so a model leaves that space out
    /// ("...this Agreement.The..."). A space goes before the new words, or after them when the anchor ends in the space (or in an opening
    /// bracket or quote). None is added where one is there already or none belongs: "Section 9" + "(a)", "Affiliate" + "(s)", a hyphen,
    /// punctuation that attaches to the word before it.
    /// </summary>
    private static string? SpacedInsert(string? after, string? insert)
    {
        if (string.IsNullOrEmpty(after) || string.IsNullOrEmpty(insert))
        {
            return insert;
        }

        const string Closing = ".,;:!?)]%\"'\u201D\u2019";
        var (last, first, end) = (after[^1], insert[0], insert[^1]);
        if (char.IsWhiteSpace(last) || "([\u201C\u2018".Contains(last))
        {
            return char.IsLetterOrDigit(end) || Closing.Contains(end) ? insert + " " : insert;
        }

        var separates = first switch
        {
            _ when char.IsLetterOrDigit(first) => char.IsLetterOrDigit(last) || Closing.Contains(last),
            '(' or '[' => (char.IsLetter(last) || (Closing.Contains(last) && last is not (')' or ']'))) && insert is not ("(s)" or "(es)" or "(ies)"),
            '"' or '\u201C' or '\u2018' or '$' or '\u00A7' => char.IsLetterOrDigit(last) || Closing.Contains(last),
            _ => false,
        };
        return separates ? " " + insert : insert;
    }

    /// <summary>The refused edit as the rewrite Action's edit item (topic, para, find, old, replace, after, insert, comment, summaryRow).</summary>
    private static AgreementEditContent ContentOf(ModelEdit e)
    {
        var item = new JsonObject
        {
            ["topic"] = e.Topic,
            ["para"] = e.Para,
            ["find"] = e.Find,
            ["old"] = e.Old,
            ["replace"] = e.Replace,
            ["after"] = e.After,
            ["insert"] = e.Insert,
            ["comment"] = e.Comment,
            ["summaryRow"] = e.Summary is { } row
                ? new JsonObject { ["section"] = row.Section, ["issue"] = row.Issue, ["revision"] = row.Revision, ["priority"] = row.Priority }
                : null,
        };
        return new AgreementEditContent(e.Para, item.ToJsonString(PlanJson));
    }

    /// <summary>A malformed edit as the model wrote it, for a rewrite. Its para when readable, else empty.</summary>
    private static AgreementEditContent? RawContent(JsonElement item)
    {
        if (item.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        string para;
        try
        {
            para = item.TryGetProperty("para", out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? string.Empty : string.Empty;
        }
        catch (InvalidOperationException)
        {
            para = string.Empty; // an escaped lone surrogate
        }

        return new AgreementEditContent(para, item.GetRawText());
    }

    /// <summary>One edit as the model wrote it, after its shape was checked. Null members were null in the output.</summary>
    private sealed record ModelEdit(
        string Topic, string Para, string? Find, string? Old, string? Replace, string? After, string? Insert, string? Comment, SummaryRow? Summary);

    /// <summary>The four words of an edit's summary-table row: one nullable object in the model's schema, so all four or none.</summary>
    private sealed record SummaryRow(string Section, string Issue, string Revision, string Priority);

    private static readonly string[] Priorities = ["High", "Medium", "Low"];

    /// <summary>
    /// Reads and checks one edit. Returns null when the edit is malformed (a missing member, a wrong JSON kind, a topic outside the pinned
    /// standard, or a shape the engine's <c>validate_plan</c> or <c>edit-plan.schema.json</c> rejects): such an edit is refused on its
    /// own, because the engine would reject the whole plan for it. <paramref name="pinnedTopic"/> is the edit's topic when it is one of
    /// the pinned standard's, else null (model text is never carried into a refusal).
    /// </summary>
    private static ModelEdit? ReadEdit(JsonElement item, string path, IReadOnlySet<string> topics, out string? pinnedTopic)
    {
        pinnedTopic = null;
        try
        {
            var source = RequireObject(item, path);
            var topic = RequireString(source, "topic", path);
            if (!topics.Contains(topic))
            {
                return null; // never forwarded, never guessed at
            }

            pinnedTopic = topic;
            var edit = new ModelEdit(
                topic,
                RequireString(source, "para", path),
                OptionalString(source, "find", path),
                OptionalString(source, "old", path),
                OptionalString(source, "replace", path),
                OptionalString(source, "after", path),
                OptionalString(source, "insert", path),
                OptionalString(source, "comment", path),
                ReadSummaryRow(source, path));
            return IsWellFormed(edit) ? edit : null;
        }
        catch (AgreementOutputRefusal)
        {
            return null;
        }
    }

    /// <summary><c>summaryRow</c>: null, or an object whose four members are non-blank strings and a known priority.</summary>
    private static SummaryRow? ReadSummaryRow(JsonElement source, string path)
    {
        if (!source.TryGetProperty("summaryRow", out var row))
        {
            throw new AgreementOutputRefusal(AgreementAiException.OutputInvalid, $"{path}.summaryRow");
        }

        if (row.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        var rowPath = $"{path}.summaryRow";
        var priority = RequireString(RequireObject(row, rowPath), "priority", rowPath);
        if (!Priorities.Contains(priority, StringComparer.Ordinal))
        {
            throw new AgreementOutputRefusal(AgreementAiException.OutputInvalid, $"{rowPath}.priority");
        }

        return new SummaryRow(
            RequireString(row, "section", rowPath), RequireString(row, "issue", rowPath), RequireString(row, "revision", rowPath), priority);
    }

    /// <summary>
    /// The per-edit rules of the engine's <c>validate_plan</c> and of <c>edit-plan.schema.json</c> that the strict output schema cannot
    /// state: exactly one of <c>find</c> and <c>after</c>; no blank quote; an insertion has text and no <c>replace</c>/<c>old</c>; a
    /// replacement has no <c>insert</c>; a comment-only edit and a summary row each need a comment; a comment is never empty. Every
    /// string the engine writes into the document is XML 1.0 text: the engine stops the WHOLE plan (not a skippable refusal) on a
    /// control character, a lone surrogate or U+FFFE/U+FFFF (live run 2026-11-26: the model wrote U+0000 into four replacements).
    /// </summary>
    private static bool IsWellFormed(ModelEdit e)
    {
        static bool Blank(string? s) => s is not null && string.IsNullOrWhiteSpace(s);

        if ((e.Find is null) == (e.After is null) || Blank(e.Find) || Blank(e.Old) || Blank(e.After) || e.Comment is { Length: 0 })
        {
            return false;
        }

        // Refused, never cleaned: removing the character would change what the model wrote (the live U+0000 stood in for an escape).
        if (!new[] { e.Para, e.Find, e.Old, e.Replace, e.After, e.Insert, e.Comment, e.Summary?.Section, e.Summary?.Issue, e.Summary?.Revision }
                .All(IsXmlText))
        {
            return false;
        }

        var hasComment = !string.IsNullOrEmpty(e.Comment);
        if (e.After is not null
            ? string.IsNullOrEmpty(e.Insert) || e.Replace is not null || e.Old is not null
            : e.Insert is not null || (e.Replace is null && !hasComment))
        {
            return false;
        }

        return e.Summary is null || hasComment;
    }

    /// <summary>True when every character is an XML 1.0 <c>Char</c> (a surrogate only as part of a pair), as lxml requires; null is true.</summary>
    private static bool IsXmlText(string? s)
    {
        if (s is null)
        {
            return true;
        }

        for (var i = 0; i < s.Length; i++)
        {
            if (XmlConvert.IsXmlChar(s[i]))
            {
                continue;
            }

            if (i + 1 < s.Length && XmlConvert.IsXmlSurrogatePair(s[i + 1], s[i]))
            {
                i++;
                continue;
            }

            return false;
        }

        return true;
    }

    /// <summary>
    /// The model's findings on sections that cannot be edited. A finding names a pinned topic and a section of the supplied
    /// segmentation; it is reported, never anchored.
    /// </summary>
    private static List<AgreementUnplaceableFinding> ReadUnplaceable(JsonElement root, AgreementSegmentation segmentation, IReadOnlySet<string> topics)
    {
        var findings = new List<AgreementUnplaceableFinding>();
        var index = -1;
        foreach (var item in RequireArray(root, "unplaceable", "$"))
        {
            index++;
            var path = $"$.unplaceable[{index}]";
            var source = RequireObject(item, path);

            var topic = RequireString(source, "topic", path);
            if (!topics.Contains(topic))
            {
                throw new AgreementOutputRefusal(AgreementAiException.PlanInvalid, $"{path}.topic");
            }

            if (!source.TryGetProperty("section_index", out var sectionIndex)
                || sectionIndex.ValueKind != JsonValueKind.Number
                || !sectionIndex.TryGetInt32(out var sectionNumber)
                || !segmentation.HasSection(sectionNumber))
            {
                throw new AgreementOutputRefusal(AgreementAiException.OutputInvalid, $"{path}.section_index");
            }

            findings.Add(new AgreementUnplaceableFinding(topic, sectionNumber, RequireString(source, "comment", path)));
        }

        return findings;
    }

    private static void ValidateAgainstSchema(JsonObject plan)
    {
        EvaluationResults results;
        try
        {
            lock (EvaluationGate)
            {
                results = EditPlanSchema.Value.Evaluate(
                    plan, new EvaluationOptions { OutputFormat = OutputFormat.List, RequireFormatValidation = true });
            }
        }
        catch (Exception ex) when (ex is FormatException or OverflowException or ArgumentException or IndexOutOfRangeException)
        {
            throw new AgreementOutputRefusal(AgreementAiException.PlanInvalid, "$");
        }

        if (results.IsValid)
        {
            return;
        }

        // Instance locations only (JSON pointers such as /edits/2/find): the library's error text can quote values.
        var location = results.Details
            .Where(d => d.HasErrors)
            .Select(d => d.InstanceLocation.ToString())
            .FirstOrDefault(l => !string.IsNullOrEmpty(l)) ?? "$";
        throw new AgreementOutputRefusal(AgreementAiException.PlanInvalid, location);
    }

    // ── Strict readers for the Action's output (a missing member or a wrong JSON kind is OutputInvalid, never a default) ──

    private static JsonElement RequireObject(JsonElement element, string path) =>
        element.ValueKind == JsonValueKind.Object
            ? element
            : throw new AgreementOutputRefusal(AgreementAiException.OutputInvalid, path);

    private static IEnumerable<JsonElement> RequireArray(JsonElement parent, string name, string path)
    {
        if (!parent.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.Array)
        {
            throw new AgreementOutputRefusal(AgreementAiException.OutputInvalid, $"{path}.{name}");
        }

        return value.EnumerateArray();
    }

    private static string RequireString(JsonElement parent, string name, string path)
    {
        if (!parent.TryGetProperty(name, out var value)
            || value.ValueKind != JsonValueKind.String
            || ReadString(value, $"{path}.{name}") is not { } text
            || string.IsNullOrWhiteSpace(text))
        {
            throw new AgreementOutputRefusal(AgreementAiException.OutputInvalid, $"{path}.{name}");
        }

        return text;
    }

    /// <summary>
    /// A JSON string's value. An escaped lone surrogate (<c>\uD800</c>) is valid JSON that <see cref="JsonElement.GetString"/> cannot
    /// decode (it throws <see cref="InvalidOperationException"/>): that is a refusal at this path, never an unhandled error.
    /// </summary>
    private static string ReadString(JsonElement value, string path)
    {
        try
        {
            return value.GetString()!;
        }
        catch (InvalidOperationException)
        {
            throw new AgreementOutputRefusal(AgreementAiException.OutputInvalid, path);
        }
    }

    /// <summary>A member that must be present (strict mode lists every member) and is a string or null.</summary>
    private static string? OptionalString(JsonElement parent, string name, string path)
    {
        if (!parent.TryGetProperty(name, out var value))
        {
            throw new AgreementOutputRefusal(AgreementAiException.OutputInvalid, $"{path}.{name}");
        }

        return value.ValueKind switch
        {
            JsonValueKind.Null => null,
            JsonValueKind.String => ReadString(value, $"{path}.{name}"),
            _ => throw new AgreementOutputRefusal(AgreementAiException.OutputInvalid, $"{path}.{name}"),
        };
    }

    private static void AddIfPresent(JsonObject target, string name, string? value)
    {
        if (value is not null)
        {
            target[name] = value;
        }
    }
}
