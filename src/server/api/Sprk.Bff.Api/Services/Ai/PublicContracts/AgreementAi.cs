using System.Text.Json;
using System.Text.Json.Nodes;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Services.Ai.Classification;
using Sprk.Bff.Api.Services.Ai.Context;
using Sprk.Bff.Api.Services.Ai.LinearConsumers;

namespace Sprk.Bff.Api.Services.Ai.PublicContracts;

/// <summary>
/// Default implementation of <see cref="IAgreementAi"/> (spaarke-intake-pipeline-r1 task 004, FR-02).
/// </summary>
/// <remarks>
/// <para>
/// Each method resolves its Action through <see cref="IActionResolver"/> with its <see cref="ConsumerTypes"/> key, runs it through
/// <see cref="IActionRunner"/> with the request serialized as the <see cref="OperandChannel.Input"/> operand (the sequence
/// <see cref="InvoiceAi"/> uses), and parses the structured output. Prompt, output schema and model tier come from the Action and
/// Binding rows; none of them is here. Failures are typed (<see cref="AgreementAiException"/>); cancellation and the kill switch
/// (<see cref="FeatureDisabledException"/>) pass through unchanged. Logs carry consumer type, reason code, exception type, ids,
/// JSON paths and counts only, never document, clause or plan text (ADR-015).
/// </para>
/// <para>
/// <b>Classify</b> injects the live <c>sprk_agreementtype</c> registry into the Action's prompt
/// (<see cref="AgreementTypeRegistryPromptAssembler"/>) before the run, because the classifier's valid keys are prompt data, and
/// refuses a candidate whose key is not in that registry. <b>Edit plan</b> sends the draft's deterministic segmentation (the closed list of <c>para_key</c> values the model may anchor on, not
/// free text) and the pinned NDA standard (<see cref="PinnedNdaStandard"/>), and hands the model's edits to
/// <see cref="AgreementEditPlanAssembler"/>, which refuses any edit whose anchors do not match the segmentation exactly (no fuzzy matching
/// anywhere), then completes and validates the plan. Neither the engines nor the Console's review flow are involved.
/// </para>
/// <para>
/// The resolve-and-run helper repeats <see cref="InvoiceAi"/>'s private one on purpose: the eBilling facade is frozen until UAT, and
/// a shared helper is worth extracting when a third Action-backed facade needs it (known limit, task 004 notes).
/// </para>
/// </remarks>
public sealed partial class AgreementAi : IAgreementAi
{
    private readonly IActionResolver _actionResolver;
    private readonly IActionRunner _actionRunner;
    private readonly IAgreementTypeRegistryReader _registryReader;
    private readonly AgreementTypeRegistryPromptAssembler _registryAssembler;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<AgreementAi> _logger;

    public AgreementAi(
        IActionResolver actionResolver,
        IActionRunner actionRunner,
        IAgreementTypeRegistryReader registryReader,
        AgreementTypeRegistryPromptAssembler registryAssembler,
        TimeProvider timeProvider,
        ILogger<AgreementAi> logger)
    {
        _actionResolver = actionResolver ?? throw new ArgumentNullException(nameof(actionResolver));
        _actionRunner = actionRunner ?? throw new ArgumentNullException(nameof(actionRunner));
        _registryReader = registryReader ?? throw new ArgumentNullException(nameof(registryReader));
        _registryAssembler = registryAssembler ?? throw new ArgumentNullException(nameof(registryAssembler));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc />
    public async Task<AgreementClassifyResult> ClassifyAsync(
        AgreementClassifyRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.DocumentText);

        const string consumerType = ConsumerTypes.AgreementClassify;
        var action = await ResolveAsync(consumerType, request.SubjectId, cancellationToken).ConfigureAwait(false);

        IReadOnlyList<AgreementTypeRow> registry;
        try
        {
            registry = await _registryReader.GetRowsAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (IsPassThrough(ex, cancellationToken))
        {
            throw;
        }
        catch (Exception ex)
        {
            throw Fail(AgreementAiException.CompletionFailed, consumerType, request.SubjectId, ex,
                "Reading the agreement type registry failed.");
        }

        if (registry.Count == 0)
        {
            // Classifying against an empty closed set can only return a non-agreement or an invented key.
            throw Fail(AgreementAiException.CompletionFailed, consumerType, request.SubjectId, innerException: null,
                "The agreement type registry has no active rows.");
        }

        var materialized = _registryAssembler.Materialize(action, registry);
        if (ReferenceEquals(materialized, action))
        {
            // The assembler leaves an Action without the placeholder untouched: the model would classify with no key set.
            throw Fail(AgreementAiException.CompletionFailed, consumerType, request.SubjectId, innerException: null,
                "The deployed agreement-classify prompt has no registry placeholder.");
        }

        var input = ToElement(new { documentText = request.DocumentText });
        var output = await RunAsync(materialized, consumerType, input, request.TenantId, request.SubjectId, cancellationToken)
            .ConfigureAwait(false);

        AgreementClassifyResult result;
        try
        {
            result = ParseClassify(output, registry);
        }
        catch (AgreementOutputRefusal ex)
        {
            throw Fail(ex.ReasonCode, consumerType, request.SubjectId, innerException: null,
                $"The output for consumer type '{consumerType}' is invalid at '{ex.Path}'.", ex.Path);
        }

        _logger.LogInformation(
            "Agreement classified: subjectId={SubjectId} isAgreement={IsAgreement} candidates={CandidateCount} composite={Composite}",
            request.SubjectId, result.IsAgreement, result.Candidates.Count, result.Composite);
        return result;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<AgreementTypeInfo>> GetAgreementTypesAsync(CancellationToken cancellationToken = default)
    {
        IReadOnlyList<AgreementTypeRow> registry;
        try
        {
            registry = await _registryReader.GetRowsAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (IsPassThrough(ex, cancellationToken))
        {
            throw;
        }
        catch (Exception ex)
        {
            throw Fail(AgreementAiException.CompletionFailed, ConsumerTypes.AgreementClassify, subjectId: null, ex,
                "Reading the agreement type registry failed.");
        }

        return registry
            .Select(r => new AgreementTypeInfo(
                r.Key, r.Name, r.ConfidenceThreshold is { } threshold ? (double)threshold : null, r.ClassificationCue, r.IsFallback))
            .ToList();
    }

    /// <inheritdoc />
    public async Task<AgreementEditPlan> BuildEditPlanAsync(
        AgreementEditPlanRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.SegmentationJson);

        // A malformed segmentation is a caller bug (ArgumentException, no document text in the message), checked before any Action runs.
        var segmentation = AgreementSegmentation.Parse(request.SegmentationJson);

        const string consumerType = ConsumerTypes.AgreementEditPlan;
        var action = await ResolveAsync(consumerType, request.SubjectId, cancellationToken).ConfigureAwait(false);

        var input = ToElement(new
        {
            has_tracked_changes = segmentation.HasTrackedChanges,
            has_comments = segmentation.HasComments,
            has_hidden_text = segmentation.HasHiddenText,
            sections = segmentation.Sections.Select(s => new { index = s.Index, number = s.Number, heading = s.Heading, para_key = s.ParaKey, text = s.Text }),
            standard = new
            {
                name = PinnedNdaStandard.Name,
                version = PinnedNdaStandard.Version,
                scope = PinnedNdaStandard.Scope,
            },
            topics = PinnedNdaStandard.Topics.Select(t => new { id = t.Id, position = t.Position }),
        });

        var output = await RunAsync(action, consumerType, input, request.TenantId, request.SubjectId, cancellationToken)
            .ConfigureAwait(false);

        AgreementEditPlan plan;
        try
        {
            plan = AgreementEditPlanAssembler.Assemble(output, segmentation, request, request.ReviewedAt ?? _timeProvider.GetUtcNow());
        }
        catch (AgreementOutputRefusal ex)
        {
            throw Fail(ex.ReasonCode, consumerType, request.SubjectId, innerException: null,
                $"The edit plan for consumer type '{consumerType}' was refused at '{ex.Path}'.", ex.Path);
        }

        _logger.LogInformation(
            "Agreement edit plan built: subjectId={SubjectId} standardVersion={StandardVersion} edits={EditCount} topics={TopicCount} refused={RefusedCount} unplaceable={UnplaceableCount}",
            request.SubjectId, plan.StandardVersion, plan.EditCount, plan.TopicIds.Count, plan.RefusedEdits.Count, plan.UnplaceableFindings.Count);
        return plan;
    }

    /// <inheritdoc />
    public async Task<AgreementReplanResult> ReplanRefusedEditsAsync(
        AgreementReplanRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.SegmentationJson);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.KeptPlanJson);
        ArgumentNullException.ThrowIfNull(request.RefusedEdits);

        // Caller bugs, checked before any Action runs and never quoting the document: a malformed segmentation or kept plan, a kept plan whose
        // edits do not fit the segmentation (the replay in FromKeptPlan), a repeated refused index.
        var segmentation = AgreementSegmentation.Parse(request.SegmentationJson);
        var keptPlan = AgreementEditPlanAssembler.ParseKeptPlan(request.KeptPlanJson, segmentation);
        if (request.RefusedEdits.Select(r => r.Index).Distinct().Count() != request.RefusedEdits.Count)
        {
            throw new ArgumentException("Two refused edits have the same index.", nameof(request));
        }

        var toRewrite = request.RefusedEdits.Where(AgreementEditPlanAssembler.CanRewrite).ToList();
        if (toRewrite.Count == 0)
        {
            // Nothing the model could rewrite: no Action runs, nothing changes.
            var unchanged = AgreementEditPlanAssembler.AssembleReplan(
                JsonSerializer.SerializeToElement(new { edits = Array.Empty<object>() }), segmentation, keptPlan, request.RefusedEdits);
            _logger.LogInformation(
                "Agreement refused edits not rewritten: subjectId={SubjectId} refused={RefusedCount} sent=0", request.SubjectId, request.RefusedEdits.Count);
            return unchanged;
        }

        const string consumerType = ConsumerTypes.AgreementEditReplan;
        var action = await ResolveAsync(consumerType, request.SubjectId, cancellationToken).ConfigureAwait(false);

        var topicIds = toRewrite.Select(r => r.TopicId).ToHashSet(StringComparer.Ordinal);
        var input = ToElement(new
        {
            has_tracked_changes = segmentation.HasTrackedChanges,
            has_comments = segmentation.HasComments,
            has_hidden_text = segmentation.HasHiddenText,
            sections = segmentation.Sections.Select(s => new { index = s.Index, number = s.Number, heading = s.Heading, para_key = s.ParaKey, text = s.Text }),
            standard = new
            {
                name = PinnedNdaStandard.Name,
                version = PinnedNdaStandard.Version,
                scope = PinnedNdaStandard.Scope,
            },
            topics = PinnedNdaStandard.Topics.Where(t => topicIds.Contains(t.Id)).Select(t => new { id = t.Id, position = t.Position }),
            kept_edits = AgreementEditPlanAssembler.KeptEditsForPrompt(keptPlan),
            refused_edits = toRewrite.Select(r => new
            {
                refused_index = r.Index,
                topic = r.TopicId,
                reason = r.Code,
                original = ReadContent(r.Content!),
            }),
        });

        // ONE model call. Nothing below asks again: a failure is classified and thrown, a refused rewrite is reported.
        var output = await RunAsync(action, consumerType, input, request.TenantId, request.SubjectId, cancellationToken)
            .ConfigureAwait(false);

        AgreementReplanResult result;
        try
        {
            result = AgreementEditPlanAssembler.AssembleReplan(output, segmentation, keptPlan, request.RefusedEdits);
        }
        catch (AgreementOutputRefusal ex)
        {
            throw Fail(ex.ReasonCode, consumerType, request.SubjectId, innerException: null,
                $"The rewrite of the refused edits for consumer type '{consumerType}' was refused at '{ex.Path}'.", ex.Path);
        }

        _logger.LogInformation(
            "Agreement refused edits rewritten: subjectId={SubjectId} refused={RefusedCount} sent={SentCount} replaced={ReplacedCount} stillRefused={StillRefusedCount}",
            request.SubjectId, request.RefusedEdits.Count, toRewrite.Count, result.Replacements.Count, result.StillRefused.Count);
        return result;
    }

    /// <inheritdoc />
    public async Task<AgreementPositionPlan> BuildPositionPlanAsync(
        AgreementPositionPlanRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.SegmentationJson);
        const string consumerType = ConsumerTypes.AgreementPositionPlan;
        var side = ValidatePositionReview(
            request.ContractType, request.PartySide, request.ProfileVersion, request.Positions, request.ModelTier, consumerType, request.SubjectId);

        var segmentation = AgreementSegmentation.Parse(request.SegmentationJson);

        // FR-03: the profile's tier, on this run, every time. The Action row's tier is never used for a positions review.
        var action = await ResolveAsync(consumerType, request.SubjectId, cancellationToken).ConfigureAwait(false);
        action = action with
        {
            ModelTier = request.ModelTier,
            OutputSchemaJson = LimitTopics(action.OutputSchemaJson, request.Positions.Select(p => p.TopicId)),
        };

        var input = ToElement(new
        {
            has_tracked_changes = segmentation.HasTrackedChanges,
            has_comments = segmentation.HasComments,
            has_hidden_text = segmentation.HasHiddenText,
            sections = segmentation.Sections.Select(s => new { index = s.Index, number = s.Number, heading = s.Heading, para_key = s.ParaKey, text = s.Text }),
            contract_type = request.ContractType.Trim(),
            side,
            positions = request.Positions.Select(p => new { topic = p.TopicId, position = p.Text }),
        });

        var output = await RunAsync(action, consumerType, input, request.TenantId, request.SubjectId, cancellationToken, PositionPlanMaxOutputTokens)
            .ConfigureAwait(false);

        AgreementPositionPlan result;
        try
        {
            result = AgreementEditPlanAssembler.AssemblePositionPlan(output, segmentation, request, request.ReviewedAt ?? _timeProvider.GetUtcNow());
        }
        catch (AgreementOutputRefusal ex)
        {
            throw Fail(ex.ReasonCode, consumerType, request.SubjectId, innerException: null,
                $"The position plan for consumer type '{consumerType}' was refused at '{ex.Path}'.", ex.Path);
        }

        var counts = result.PositionOutcomes.GroupBy(o => o.Outcome).ToDictionary(g => g.Key, g => g.Count());
        _logger.LogInformation(
            "Agreement position plan built: subjectId={SubjectId} contractType={ContractType} side={Side} modelTier={ModelTier} positions={PositionCount} " +
            "edits={EditCount} refused={RefusedCount} unplaceable={UnplaceableCount} meets={Meets} absent={Absent} edited={Edited} refusedOnly={RefusedOnly} unplaceableOnly={UnplaceableOnly}",
            request.SubjectId, request.ContractType.Trim(), side, request.ModelTier, request.Positions.Count,
            result.Plan.EditCount, result.Plan.RefusedEdits.Count, result.Plan.UnplaceableFindings.Count,
            counts.GetValueOrDefault(AgreementPositionOutcomeCodes.Meets), counts.GetValueOrDefault(AgreementPositionOutcomeCodes.MeetsClauseAbsent),
            counts.GetValueOrDefault(AgreementPositionOutcomeCodes.DeviatesEdited), counts.GetValueOrDefault(AgreementPositionOutcomeCodes.DeviatesRefused),
            counts.GetValueOrDefault(AgreementPositionOutcomeCodes.DeviatesUnplaceable));
        return result;
    }

    /// <inheritdoc />
    public async Task<AgreementReplanResult> ReplanRefusedPositionEditsAsync(
        AgreementPositionReplanRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.SegmentationJson);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.KeptPlanJson);
        ArgumentNullException.ThrowIfNull(request.RefusedEdits);

        // The same caller-bug and incompleteness rules as the plan the edits came from: the rewrite is against those positions or none.
        const string consumerType = ConsumerTypes.AgreementEditReplan;
        var side = ValidatePositionReview(
            request.ContractType, request.PartySide, request.ProfileVersion, request.Positions, request.ModelTier, consumerType, request.SubjectId);

        var segmentation = AgreementSegmentation.Parse(request.SegmentationJson);
        var keptPlan = AgreementEditPlanAssembler.ParseKeptPlan(request.KeptPlanJson, segmentation);
        if (request.RefusedEdits.Any(r => r is null) || request.RefusedEdits.Select(r => r.Index).Distinct().Count() != request.RefusedEdits.Count)
        {
            throw new ArgumentException("Two refused edits have the same index.", nameof(request));
        }

        var topicIds = request.Positions.Select(p => p.TopicId).ToHashSet(StringComparer.Ordinal);
        var refused = request.RefusedEdits
            .Select(r => new AgreementRefusedEdit(r.Index, r.Code, r.TopicId) { Content = r.Content })
            .ToList();
        var toRewrite = refused.Where(r => r.Content is not null && topicIds.Contains(r.TopicId)).ToList();

        // StillRefused never carries content: a positions refusal must not be fed to the NDA rewrite (see AgreementPositionRefusedEdit).
        static AgreementReplanResult WithoutContent(AgreementReplanResult r) =>
            r with { StillRefused = r.StillRefused.Select(s => s with { Content = null }).ToList() };

        if (toRewrite.Count == 0)
        {
            var unchanged = AgreementEditPlanAssembler.AssembleReplan(
                JsonSerializer.SerializeToElement(new { edits = Array.Empty<object>() }), segmentation, keptPlan, refused, topicIds);
            _logger.LogInformation(
                "Agreement position refused edits not rewritten: subjectId={SubjectId} refused={RefusedCount} sent=0", request.SubjectId, refused.Count);
            return WithoutContent(unchanged);
        }

        var action = await ResolveAsync(consumerType, request.SubjectId, cancellationToken).ConfigureAwait(false);

        // FR-03: the profile's tier on this run too. The Action row's tier is never used for a positions review.
        action = action with { ModelTier = request.ModelTier };

        var rewriteTopics = toRewrite.Select(r => r.TopicId).ToHashSet(StringComparer.Ordinal);
        var input = ToElement(new
        {
            has_tracked_changes = segmentation.HasTrackedChanges,
            has_comments = segmentation.HasComments,
            has_hidden_text = segmentation.HasHiddenText,
            sections = segmentation.Sections.Select(s => new { index = s.Index, number = s.Number, heading = s.Heading, para_key = s.ParaKey, text = s.Text }),
            standard = new
            {
                name = AgreementPositionPlanRequest.StandardName,
                version = request.ProfileVersion.Trim(),
                scope = $"{request.ContractType.Trim()} ({side})",
            },
            topics = request.Positions.Where(p => rewriteTopics.Contains(p.TopicId)).Select(p => new { id = p.TopicId, position = p.Text }),
            kept_edits = AgreementEditPlanAssembler.KeptEditsForPrompt(keptPlan),
            refused_edits = toRewrite.Select(r => new
            {
                refused_index = r.Index,
                topic = r.TopicId,
                reason = r.Code,
                original = ReadContent(r.Content!),
            }),
        });

        // ONE model call, as in ReplanRefusedEditsAsync: a failure is classified and thrown, a refused rewrite is reported.
        var output = await RunAsync(action, consumerType, input, request.TenantId, request.SubjectId, cancellationToken)
            .ConfigureAwait(false);

        AgreementReplanResult result;
        try
        {
            result = AgreementEditPlanAssembler.AssembleReplan(output, segmentation, keptPlan, refused, topicIds);
        }
        catch (AgreementOutputRefusal ex)
        {
            throw Fail(ex.ReasonCode, consumerType, request.SubjectId, innerException: null,
                $"The rewrite of the refused position edits for consumer type '{consumerType}' was refused at '{ex.Path}'.", ex.Path);
        }

        _logger.LogInformation(
            "Agreement position refused edits rewritten: subjectId={SubjectId} refused={RefusedCount} sent={SentCount} modelTier={ModelTier} replaced={ReplacedCount} stillRefused={StillRefusedCount}",
            request.SubjectId, refused.Count, toRewrite.Count, request.ModelTier, result.Replacements.Count, result.StillRefused.Count);
        return WithoutContent(result);
    }

    /// <summary>
    /// The caller-bug and incompleteness rules of a positions review (the plan and its rewrite): ArgumentException for what no well-formed caller sends
    /// (no content in the message), <see cref="AgreementAiException.InputIncomplete"/> for what a type cannot say (no positions, a position for another
    /// side). All before any Action is resolved. Returns the trimmed side.
    /// </summary>
    private string ValidatePositionReview(
        string contractType, string partySide, string profileVersion, IReadOnlyList<AgentProfiles.AgentPosition> positions, AiModelTier modelTier, string consumerType, Guid? subjectId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(contractType);
        ArgumentException.ThrowIfNullOrWhiteSpace(partySide);
        ArgumentException.ThrowIfNullOrWhiteSpace(profileVersion);
        ArgumentNullException.ThrowIfNull(positions);
        if (!Enum.IsDefined(modelTier))
        {
            throw new ArgumentException("The model tier is not a defined tier.", "request");
        }

        var side = partySide.Trim();
        if (!AgentProfiles.AgentProfileCompiler.Sides.Contains(side))
        {
            throw new ArgumentException("The party side is not one of the position sides.", "request");
        }

        // Both reach the plan's provenance line and review_basis, which the engine writes into the document: no free text.
        if (!ContractTypePattern().IsMatch(contractType.Trim()))
        {
            throw new ArgumentException("The contract type is not a contract type key.", "request");
        }

        if (!ProfileVersionPattern().IsMatch(profileVersion.Trim()))
        {
            throw new ArgumentException("The profile version is not a compiled profile's version hash.", "request");
        }

        // The compiler's own patterns, so a position this facade accepts is one the compiler could have produced.
        var topics = new HashSet<string>(StringComparer.Ordinal);
        foreach (var position in positions)
        {
            if (position is null || string.IsNullOrWhiteSpace(position.TopicId) || !AgentProfiles.AgentProfileCompiler.TopicIdPattern().IsMatch(position.TopicId))
            {
                throw new ArgumentException("A position has no well-formed topic id.", "request");
            }

            // A position with no text would be judged against nothing and most likely reported as met.
            if (string.IsNullOrWhiteSpace(position.Text) || !AgentProfiles.AgentProfileCompiler.TextPattern().IsMatch(position.Text))
            {
                throw new ArgumentException("A position has no well-formed text.", "request");
            }

            if (!topics.Add(position.TopicId))
            {
                throw new ArgumentException("Two positions share a topic id.", "request");
            }
        }

        if (positions.Count == 0)
        {
            throw Fail(AgreementAiException.InputIncomplete, consumerType, subjectId, innerException: null,
                "The positions review carries no positions.");
        }

        if (positions.Any(p => !string.Equals(p.Side, side, StringComparison.Ordinal)))
        {
            throw Fail(AgreementAiException.InputIncomplete, consumerType, subjectId, innerException: null,
                "A position is held for a side other than the review's side.");
        }

        return side;
    }

    /// <summary>A contract type key, as <c>sprk_agreementtype</c> keys are (<c>nda</c>, <c>msa</c>, <c>dpa</c>); <c>\z</c> so a trailing newline fails.</summary>
    [System.Text.RegularExpressions.GeneratedRegex(@"^[a-z][a-z0-9-]{0,49}\z", System.Text.RegularExpressions.RegexOptions.CultureInvariant)]
    private static partial System.Text.RegularExpressions.Regex ContractTypePattern();

    /// <summary>A compiled profile's <c>VersionHash</c> (FR-15): <c>sha256:</c> plus 64 lowercase hex digits.</summary>
    [System.Text.RegularExpressions.GeneratedRegex(@"^sha256:[0-9a-f]{64}\z", System.Text.RegularExpressions.RegexOptions.CultureInvariant)]
    private static partial System.Text.RegularExpressions.Regex ProfileVersionPattern();

    // ── Output parsing ──────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// Strict parse of the classifier's closed contract <c>{isAgreement, candidates[{subDomainKey, confidence}], composite, reasoning}</c>.
    /// A missing member, a wrong JSON kind, a confidence outside 0 to 1, a key outside the registry, or a verdict that contradicts
    /// itself (a non-agreement with candidates, an agreement with none) is refused.
    /// </summary>
    private static AgreementClassifyResult ParseClassify(JsonElement output, IReadOnlyList<AgreementTypeRow> registry)
    {
        if (output.ValueKind != JsonValueKind.Object)
        {
            throw new AgreementOutputRefusal(AgreementAiException.OutputInvalid, "$");
        }

        var isAgreement = RequireBool(output, "isAgreement");
        var composite = RequireBool(output, "composite");
        if (!output.TryGetProperty("candidates", out var candidatesElement) || candidatesElement.ValueKind != JsonValueKind.Array)
        {
            throw new AgreementOutputRefusal(AgreementAiException.OutputInvalid, "$.candidates");
        }

        var reasoning = output.TryGetProperty("reasoning", out var reasoningElement) && reasoningElement.ValueKind == JsonValueKind.String
            ? ReadString(reasoningElement, "$.reasoning")
            : throw new AgreementOutputRefusal(AgreementAiException.OutputInvalid, "$.reasoning");

        var keys = registry.ToDictionary(r => r.Key, r => r.Key, StringComparer.OrdinalIgnoreCase);
        var candidates = new List<AgreementCandidate>();
        var i = 0;
        foreach (var item in candidatesElement.EnumerateArray())
        {
            var path = $"$.candidates[{i++}]";
            if (item.ValueKind != JsonValueKind.Object
                || !item.TryGetProperty("subDomainKey", out var keyElement)
                || keyElement.ValueKind != JsonValueKind.String
                || !keys.TryGetValue(ReadString(keyElement, $"{path}.subDomainKey"), out var registryKey))
            {
                // Includes a key the model invented: the registry is the closed set.
                throw new AgreementOutputRefusal(AgreementAiException.OutputInvalid, $"{path}.subDomainKey");
            }

            if (!item.TryGetProperty("confidence", out var confidenceElement)
                || confidenceElement.ValueKind != JsonValueKind.Number
                || !confidenceElement.TryGetDouble(out var confidence)
                || confidence is < 0.0 or > 1.0)
            {
                throw new AgreementOutputRefusal(AgreementAiException.OutputInvalid, $"{path}.confidence");
            }

            candidates.Add(new AgreementCandidate(registryKey, confidence));
        }

        if (isAgreement ? candidates.Count == 0 : (candidates.Count > 0 || composite))
        {
            throw new AgreementOutputRefusal(AgreementAiException.OutputInvalid, "$.candidates");
        }

        return new AgreementClassifyResult
        {
            IsAgreement = isAgreement,
            Candidates = candidates.OrderByDescending(c => c.Confidence).ToList(),
            Composite = composite,
            Reasoning = reasoning,
        };
    }

    /// <summary>
    /// A JSON string's value. An escaped lone surrogate (<c>\uD800</c>) is valid JSON that <see cref="JsonElement.GetString"/> cannot
    /// decode (it throws <see cref="InvalidOperationException"/>): that is <c>output_invalid</c> at this path, never an untyped error.
    /// </summary>
    private static string ReadString(JsonElement value, string path)
    {
        try
        {
            return value.GetString() ?? string.Empty;
        }
        catch (InvalidOperationException)
        {
            throw new AgreementOutputRefusal(AgreementAiException.OutputInvalid, path);
        }
    }

    private static bool RequireBool(JsonElement parent, string name) =>
        parent.TryGetProperty(name, out var value) && value.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? value.GetBoolean()
            : throw new AgreementOutputRefusal(AgreementAiException.OutputInvalid, $"$.{name}");

    // ── Resolve and run ─────────────────────────────────────────────────────────────────────────

    private async Task<AnalysisAction> ResolveAsync(string consumerType, Guid? subjectId, CancellationToken cancellationToken)
    {
        try
        {
            return await _actionResolver.ResolveAsync(consumerType, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (IsPassThrough(ex, cancellationToken))
        {
            throw;
        }
        catch (InvalidOperationException ex)
        {
            // IActionResolver's documented contract: InvalidOperationException = no Action routed for the consumer type, or the
            // routed Action row does not exist. Fail closed; there is no hard-coded fallback. The routing read also reports a
            // transient read failure this way (platform issue #1936), so callers retry a bounded number of times.
            throw Fail(AgreementAiException.BindingMissing, consumerType, subjectId, ex,
                $"No Binding / Action is configured for consumer type '{consumerType}'.");
        }
        catch (Exception ex)
        {
            throw Fail(AgreementAiException.CompletionFailed, consumerType, subjectId, ex,
                $"Resolving the Action for consumer type '{consumerType}' failed.");
        }
    }

    /// <summary>
    /// The output limit of a position plan. One plan holds every edit and every outcome of an agreement, so it cannot be split; a 24-position NDA was cut at the
    /// shared 4,000 on a standard deployment (dev, 2026-12-29) and the review failed. 16,000 is under the 16,384 the standard deployments allow.
    /// </summary>
    internal const int PositionPlanMaxOutputTokens = 16000;

    /// <summary>
    /// The Action's output schema with every <c>topic</c> limited to this run's positions, so the model cannot name one that is not there (one stray topic refuses the
    /// whole review). The assembler still checks the answer. A schema that is missing or shaped differently is returned as it is.
    /// </summary>
    private static string? LimitTopics(string? schemaJson, IEnumerable<string> topicIds)
    {
        if (string.IsNullOrWhiteSpace(schemaJson) || JsonNode.Parse(schemaJson) is not JsonObject schema)
        {
            return schemaJson;
        }

        var topics = topicIds.ToList();
        foreach (var list in new[] { "edits", "unplaceable", "outcomes" })
        {
            if (schema["properties"]?[list]?["items"]?["properties"]?["topic"] is JsonObject topic)
            {
                topic["enum"] = new JsonArray(topics.Select(t => (JsonNode?)JsonValue.Create(t)).ToArray());
            }
        }

        return schema.ToJsonString();
    }

    private async Task<JsonElement> RunAsync(
        AnalysisAction action,
        string consumerType,
        JsonElement input,
        string? tenantId,
        Guid? subjectId,
        CancellationToken cancellationToken,
        int? maxOutputTokens = null)
    {
        var boundInputs = new BoundInputs
        {
            Context = ContextEnvelopeReferenceProducer.Assemble(),
            Operand = new ResolvedOperand
            {
                Channel = OperandChannel.Input,
                Kind = OperandKind.PreResolved,
                Input = input,
            },
        };

        var runContext = new LinearRunContext
        {
            ConsumerType = consumerType,
            TenantId = tenantId,
            MaxOutputTokens = maxOutputTokens,
        };

        try
        {
            return await _actionRunner.RunAsync(action, boundInputs, runContext, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (IsPassThrough(ex, cancellationToken))
        {
            throw;
        }
        catch (Exception ex)
        {
            throw Fail(AgreementAiException.CompletionFailed, consumerType, subjectId, ex,
                $"The Action for consumer type '{consumerType}' failed to complete.");
        }
    }

    /// <summary>Caller cancellation and the AI kill switch are not capability failures: rethrow as-is.</summary>
    private static bool IsPassThrough(Exception ex, CancellationToken cancellationToken) =>
        ex is FeatureDisabledException
        || (ex is OperationCanceledException && cancellationToken.IsCancellationRequested);

    private AgreementAiException Fail(
        string reasonCode,
        string consumerType,
        Guid? subjectId,
        Exception? innerException,
        string message,
        string? outputPath = null)
    {
        // ADR-015: identifiers, codes and JSON paths only. The inner exception is NOT logged (its message could carry model
        // output); it travels on the thrown exception for the caller to handle.
        _logger.LogWarning(
            "Agreement AI capability failed: consumerType={ConsumerType} reasonCode={ReasonCode} subjectId={SubjectId} " +
            "cause={CauseType} outputPath={OutputPath}",
            consumerType, reasonCode, subjectId, innerException?.GetType().Name, outputPath);
        return new AgreementAiException(reasonCode, consumerType, message, innerException);
    }

    private static JsonElement ToElement<T>(T payload) => JsonSerializer.SerializeToElement(payload);

    /// <summary>A refused edit's JSON for the prompt. Content that is not a JSON object is a caller bug (ArgumentException, never the text).</summary>
    private static JsonElement ReadContent(AgreementEditContent content)
    {
        try
        {
            using var doc = JsonDocument.Parse(content.EditJson);
            return doc.RootElement.ValueKind == JsonValueKind.Object
                ? doc.RootElement.Clone()
                : throw new ArgumentException("A refused edit's content is not a JSON object.", nameof(content));
        }
        catch (JsonException)
        {
            throw new ArgumentException("A refused edit's content is not valid JSON.", nameof(content));
        }
    }
}
