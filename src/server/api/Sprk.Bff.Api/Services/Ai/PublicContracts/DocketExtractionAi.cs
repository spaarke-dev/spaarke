using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Options;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Services.Ai.Context;
using Sprk.Bff.Api.Services.Ai.LinearConsumers;
using Sprk.Bff.Api.Services.Rules.Intake.Extraction;

namespace Sprk.Bff.Api.Services.Ai.PublicContracts;

/// <summary>
/// Default implementation of <see cref="IDocketExtractionAi"/> (task 506, FR-32): resolves and runs the catalog-authored
/// <c>DOCKET-EXTRACT</c> Action (<c>infra/dataverse/actions/docket-extract.action.json</c>) through the Linear AI Consumer primitives
/// (<see cref="IActionResolver"/> / <see cref="IActionRunner"/>, the ADR-043 completion contract) with strict structured output, the same
/// way <see cref="CommunicationTriageAi"/> runs TRIAGE-EMAIL, then keeps only the values <see cref="DocketSpanVerifier"/> grounds in the
/// source.
/// </summary>
/// <remarks>
/// <para><b>Engine (D-DK-17, decided 2026-12-08).</b> JPS strict structured outputs over Azure OpenAI; no Content Understanding in R1.
/// One call per item with the known Action type's own fact list (task 013 given-type mode).</para>
/// <para><b>Pinned model.</b> The Action's tier must equal <see cref="DocketExtractionOptions.PinnedModelTier"/>; otherwise nothing runs
/// (<c>rules.extraction.model_tier_mismatch</c>).</para>
/// <para><b>Log hygiene (ADR-015, NFR-08).</b> Logs carry the source id, the Action type code, sizes, counts, outcome and failure codes
/// only: never part text, quotes, values or a prompt, and an exception is logged by its type name only, because an upstream message can
/// echo model output.</para>
/// </remarks>
public sealed class DocketExtractionAi : IDocketExtractionAi
{
    /// <summary>
    /// The Binding key (<c>sprk_playbookconsumer.sprk_consumertype</c>). Not yet in <see cref="ConsumerTypes"/>: a constant joins
    /// <see cref="ConsumerTypes.All"/> in the same step that seeds its Binding row (task 710,
    /// <c>notes/jps/docket-extract-binding-row-pending-seed.json</c>), which then points this at <c>ConsumerTypes.DocketExtract</c>.
    /// </summary>
    public const string ConsumerType = "docket-extract";

    /// <summary>Failure codes (stable, &lt;= 50 characters).</summary>
    public static class FailureCodes
    {
        public const string SourceTooLarge = "rules.extraction.source_too_large";
        public const string AiDisabled = "rules.extraction.ai_disabled";
        public const string ActionUnavailable = "rules.extraction.action_unavailable";
        public const string ModelTierMismatch = "rules.extraction.model_tier_mismatch";
        public const string CompletionFailed = "rules.extraction.completion_failed";
        public const string MalformedOutput = "rules.extraction.malformed_output";
    }

    private readonly IActionResolver _actionResolver;
    private readonly IActionRunner _actionRunner;
    private readonly DocketExtractionOptions _options;
    private readonly ILogger<DocketExtractionAi> _logger;

    public DocketExtractionAi(
        IActionResolver actionResolver,
        IActionRunner actionRunner,
        IOptions<DocketExtractionOptions> options,
        ILogger<DocketExtractionAi> logger)
    {
        _actionResolver = actionResolver ?? throw new ArgumentNullException(nameof(actionResolver));
        _actionRunner = actionRunner ?? throw new ArgumentNullException(nameof(actionRunner));
        _options = (options ?? throw new ArgumentNullException(nameof(options))).Value;
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc />
    public async Task<DocketExtractionResult> ExtractAsync(DocketExtractionRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.ActionType);

        var parts = request.Parts ?? [];
        var totalChars = parts.Sum(p => p?.Text?.Length ?? 0);
        var actionTypeCode = request.ActionType.Code;

        if (parts.All(p => string.IsNullOrWhiteSpace(p?.Text)))
        {
            return Finish(request, DocketExtractionResult.NoExtraction(DocketExtractionOutcome.NoSourceText), parts.Count, totalChars, null);
        }

        if (totalChars > _options.MaxSourceCharacters)
        {
            return Finish(request, Unavailable(FailureCodes.SourceTooLarge), parts.Count, totalChars, null);
        }

        var stopwatch = Stopwatch.StartNew();
        AnalysisAction action;
        try
        {
            action = await _actionResolver.ResolveAsync(ConsumerType, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (FeatureDisabledException ex)
        {
            return Finish(request, Unavailable(FailureCodes.AiDisabled), parts.Count, totalChars, ex);
        }
        catch (Exception ex)
        {
            return Finish(request, Unavailable(FailureCodes.ActionUnavailable), parts.Count, totalChars, ex);
        }

        if ((action.ModelTier ?? AiModelTier.Standard) != _options.PinnedModelTier)
        {
            return Finish(request, Unavailable(FailureCodes.ModelTierMismatch), parts.Count, totalChars, null);
        }

        var inputs = new BoundInputs
        {
            Context = ContextEnvelopeReferenceProducer.Assemble(),
            Operand = new ResolvedOperand
            {
                Channel = OperandChannel.Input,
                Kind = OperandKind.PreResolved,
                Input = BuildInput(request),
            },
        };
        var runContext = new LinearRunContext
        {
            ConsumerType = ConsumerType,
            TenantId = request.TenantId,
            CorrelationId = request.CorrelationId,
        };

        JsonElement output;
        try
        {
            output = await _actionRunner.RunAsync(action, inputs, runContext, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (FeatureDisabledException ex)
        {
            return Finish(request, Unavailable(FailureCodes.AiDisabled), parts.Count, totalChars, ex);
        }
        catch (Exception ex)
        {
            return Finish(request, Unavailable(FailureCodes.CompletionFailed), parts.Count, totalChars, ex);
        }

        var proposal = ParseProposal(output);
        if (proposal is null)
        {
            return Finish(request, Unavailable(FailureCodes.MalformedOutput), parts.Count, totalChars, null);
        }

        var result = DocketSpanVerifier.Verify(parts, request.ActionType, proposal, request.NumberKinds);
        _logger.LogDebug("Docket extraction completion for source {SourceId} took {ElapsedMs} ms.", request.SourceId, stopwatch.ElapsedMilliseconds);
        return Finish(request, result, parts.Count, totalChars, null);

        DocketExtractionResult Finish(DocketExtractionRequest r, DocketExtractionResult res, int partCount, int chars, Exception? ex)
        {
            Log(r.SourceId, actionTypeCode, res, partCount, chars, ex);
            return res;
        }
    }

    /// <summary>
    /// The Action's runtime input (its <c>$comment-input-contract</c>): channel, the known Action type with its declared facts, optional
    /// number kinds and sent date, and the quotable parts. Rendered by <c>PromptSchemaRenderer</c> as the <c>## Input</c> section.
    /// </summary>
    internal static JsonElement BuildInput(DocketExtractionRequest request)
    {
        var facts = new JsonArray();
        foreach (var fact in request.ActionType.Facts)
        {
            var node = new JsonObject
            {
                ["name"] = fact.Name,
                ["type"] = FactTypeName(fact.Type),
                ["required"] = fact.Required,
            };
            if (fact.Vocabulary is { Count: > 0 } vocabulary)
            {
                node["vocabulary"] = new JsonArray(vocabulary.Select(v => (JsonNode?)JsonValue.Create(v)).ToArray());
            }

            facts.Add(node);
        }

        var input = new JsonObject
        {
            ["channel"] = request.SourceKind switch
            {
                DocketSourceKind.Email => "email",
                DocketSourceKind.Attachment => "attachment",
                _ => "document",
            },
            ["actionType"] = new JsonObject
            {
                ["code"] = request.ActionType.Code,
                ["label"] = request.ActionType.Label,
                ["kind"] = request.ActionType.Kind,
                ["facts"] = facts,
            },
        };

        if (request.NumberKinds is { Count: > 0 } numberKinds)
        {
            input["numberKinds"] = new JsonArray(numberKinds.Select(k => (JsonNode?)JsonValue.Create(k)).ToArray());
        }

        if (request.SentAt is { } sentAt)
        {
            input["meta"] = new JsonObject { ["sentAt"] = sentAt.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture) };
        }

        var parts = new JsonArray();
        foreach (var part in request.Parts ?? [])
        {
            if (part is null)
            {
                continue;
            }

            parts.Add(new JsonObject { ["part"] = part.Name, ["text"] = part.Text ?? string.Empty });
        }

        input["parts"] = parts;

        using var doc = JsonDocument.Parse(input.ToJsonString());
        return doc.RootElement.Clone();
    }

    /// <summary>
    /// Parses the DOCKET-EXTRACT output (<c>infra/dataverse/outputschemas/docket-extract.schema.json</c>). Returns null when the root is
    /// not an object or <c>facts</c> is present but not an array; a single missing or mistyped field reads as "not returned".
    /// </summary>
    internal static DocketExtractionProposal? ParseProposal(JsonElement output)
    {
        if (output.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var baseDate = Proposed(DocketExtractionFields.BaseDate, GetString(output, "baseDateValue"), GetString(output, "baseDateKind"), GetString(output, "baseDateQuote"));
        var assetNumber = Proposed(DocketExtractionFields.AssetNumber, GetString(output, "assetNumberNormalised"), GetString(output, "assetNumberKind"), GetString(output, "assetNumberQuote"));

        var facts = new List<DocketProposedValue>();
        if (output.TryGetProperty("facts", out var factsElement))
        {
            if (factsElement.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            foreach (var item in factsElement.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                var name = GetString(item, "name")?.Trim();
                if (string.IsNullOrEmpty(name))
                {
                    continue;
                }

                facts.Add(new DocketProposedValue(name, GetValues(item), null, GetString(item, "quote")));
            }
        }

        return new DocketExtractionProposal(baseDate, assetNumber, facts);

        static DocketProposedValue? Proposed(string name, string? value, string? qualifier, string? quote) =>
            string.IsNullOrWhiteSpace(value) ? null : new DocketProposedValue(name, [value.Trim()], qualifier?.Trim(), quote);
    }

    private static IReadOnlyList<string> GetValues(JsonElement item)
    {
        if (!item.TryGetProperty("values", out var values) || values.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        return values.EnumerateArray()
            .Where(v => v.ValueKind == JsonValueKind.String)
            .Select(v => v.GetString()!.Trim())
            .Where(v => v.Length > 0)
            .ToList();
    }

    private static string? GetString(JsonElement element, string propertyName) =>
        element.TryGetProperty(propertyName, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static string FactTypeName(DocketFactType type) => type switch
    {
        DocketFactType.Date => "date",
        DocketFactType.Period => "period",
        DocketFactType.Code => "code",
        DocketFactType.CodeList => "codeList",
        DocketFactType.Integer => "integer",
        DocketFactType.Boolean => "boolean",
        _ => throw new ArgumentOutOfRangeException(nameof(type), type, "Unknown fact type."),
    };

    private static DocketExtractionResult Unavailable(string failureCode) =>
        DocketExtractionResult.NoExtraction(DocketExtractionOutcome.Unavailable, failureCode);

    private void Log(Guid sourceId, string actionTypeCode, DocketExtractionResult result, int partCount, int totalChars, Exception? ex)
    {
        if (result.Outcome == DocketExtractionOutcome.Unavailable)
        {
            _logger.LogWarning(
                "Docket extraction unavailable for source {SourceId} (actionType={ActionTypeCode}, failure={FailureCode}, parts={PartCount}, chars={TotalChars}, exception={ExceptionType}).",
                sourceId, actionTypeCode, result.FailureCode, partCount, totalChars, ex?.GetType().Name ?? "none");
            return;
        }

        var reasons = string.Join(",", result.Rejected
            .GroupBy(r => r.Reason)
            .OrderBy(g => g.Key)
            .Select(g => $"{g.Key}:{g.Count()}"));
        _logger.LogInformation(
            "Docket extraction for source {SourceId} (actionType={ActionTypeCode}): outcome={Outcome}, fields={FieldCount}, rejected={RejectedCount} [{RejectionReasons}], missing={MissingCount}, parts={PartCount}, chars={TotalChars}.",
            sourceId, actionTypeCode, result.Outcome, result.Fields.Count, result.Rejected.Count, reasons, result.Missing.Count, partCount, totalChars);
    }
}
