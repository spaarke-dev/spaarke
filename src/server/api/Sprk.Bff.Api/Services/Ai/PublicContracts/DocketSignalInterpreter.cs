using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Options;
using Sprk.Bff.Api.Services.Ai.LinearConsumers;
using Sprk.Bff.Api.Services.Rules.Intake.Interpreter;

namespace Sprk.Bff.Api.Services.Ai.PublicContracts;

/// <summary>
/// Default <see cref="IDocketSignalInterpreter"/> (task 508, FR-33): runs the catalog-authored <c>DOCKET-INTERPRET</c> Action
/// (<c>infra/dataverse/actions/docket-interpret.action.json</c>) through the ADR-043 spine (<see cref="DocketActionCall"/>) with the closed
/// candidate list as Input data, then keeps only what the pure <see cref="PostChecks"/> confirm.
/// </summary>
/// <remarks>
/// <para><b>The closed list is enforced here, not by the model.</b> The Action cannot declare a per-call enum (task 507), so a code that is not
/// one of the request's candidates is refused after the call and is neither returned nor logged.</para>
/// <para><b>The score</b> is the token probability of the chosen code (task 013). An Action type is yellow only at or above its calibrated
/// threshold, and only when the model that answered and the Action that ran are the ones the thresholds were measured with; none is calibrated yet
/// (task 509), so every result is still red. The model's own <c>confidence</c> field was 1.0 on every probe
/// answer, wrong ones included: it is never read.</para>
/// <para><b>Data sent.</b> The item's parts, the candidates, the right's office and type, the codes expected next, and an office number only when the
/// item itself prints it: no identifier the notice does not already carry (ADR-015).</para>
/// <para><b>Logs.</b> The source id, the chosen catalog code, check codes, counts and sizes. An exception is logged by type name only, because an
/// upstream message can echo model output.</para>
/// </remarks>
internal sealed class DocketSignalInterpreter : IDocketSignalInterpreter
{
    /// <summary>
    /// The Binding key. Not in <see cref="ConsumerTypes"/> yet: the constant joins <c>ConsumerTypes.All</c> in the step that seeds its Binding row
    /// (task 710, <c>notes/jps/docket-interpret-binding-row-pending-seed.json</c>), because one without the other fails the routing health check.
    /// </summary>
    internal const string ConsumerType = "docket-interpret";

    /// <summary>The Action's answer when no candidate fits.</summary>
    internal const string NoneCode = "NONE";

    /// <summary>The output field that names the Action type; its token probability is the score.</summary>
    internal const string CodeField = "actionTypeCode";

    /// <summary>Failure codes (stable, at most 50 characters).</summary>
    internal static class FailureCodes
    {
        internal const string NoSourceText = "rules.interpreter.no_source_text";
        internal const string NoCandidates = "rules.interpreter.no_candidates";
        internal const string SourceTooLarge = "rules.interpreter.source_too_large";
        internal const string AiDisabled = "rules.interpreter.ai_disabled";
        internal const string ActionUnavailable = "rules.interpreter.action_unavailable";
        internal const string ModelTierMismatch = "rules.interpreter.model_tier_mismatch";
        internal const string CompletionFailed = "rules.interpreter.completion_failed";
        internal const string MalformedOutput = "rules.interpreter.malformed_output";
        internal const string CodeNotCandidate = "rules.interpreter.code_not_candidate";
    }

    private readonly IActionResolver _actionResolver;
    private readonly IActionRunner _actionRunner;
    private readonly DocketInterpreterOptions _options;
    private readonly ILogger<DocketSignalInterpreter> _logger;

    public DocketSignalInterpreter(
        IActionResolver actionResolver,
        IActionRunner actionRunner,
        IOptions<DocketInterpreterOptions> options,
        ILogger<DocketSignalInterpreter> logger)
    {
        _actionResolver = actionResolver ?? throw new ArgumentNullException(nameof(actionResolver));
        _actionRunner = actionRunner ?? throw new ArgumentNullException(nameof(actionRunner));
        _options = (options ?? throw new ArgumentNullException(nameof(options))).Value;
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc />
    public async Task<DocketInterpretationResult> InterpretAsync(DocketInterpretationRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var chars = request.Parts.Sum(p => p.Text?.Length ?? 0);
        if (request.Parts.All(p => string.IsNullOrWhiteSpace(p.Text)))
        {
            return Finish(DocketInterpretationResult.Unresolved(FailureCodes.NoSourceText));
        }

        if (request.Candidates.Count == 0)
        {
            return Finish(DocketInterpretationResult.Unresolved(FailureCodes.NoCandidates));
        }

        if (chars > _options.MaxSourceCharacters)
        {
            return Finish(DocketInterpretationResult.Unresolved(FailureCodes.SourceTooLarge));
        }

        var call = await DocketActionCall.RunAsync(
            _actionResolver, _actionRunner, ConsumerType, _options.PinnedModelTier, () => BuildInput(request), request.TenantId, request.CorrelationId, cancellationToken,
            scoredField: CodeField)
            .ConfigureAwait(false);
        if (call.Failure != DocketActionFailure.None)
        {
            return Finish(DocketInterpretationResult.Unresolved(FailureCodeOf(call.Failure)), call.Exception);
        }

        var answered = ParseProposal(call.Output) is { } proposal
            ? Decide(request, proposal, call.Probability, call.Model, call.ActionVersion, _options)
            : DocketInterpretationResult.Unresolved(FailureCodes.MalformedOutput);
        return Finish(answered with { AnsweringModel = call.Model, ActionVersion = call.ActionVersion });

        DocketInterpretationResult Finish(DocketInterpretationResult result, Exception? ex = null)
        {
            Log(request, result, chars, ex);
            return result;
        }
    }

    /// <summary>The result of a parsed answer: pure, so the band can be shown for any score (the eval harness of task 509 uses that).</summary>
    internal static DocketInterpretationResult Decide(
        DocketInterpretationRequest request, DocketInterpretationProposal proposal, double? score, string? model, string? actionVersion, DocketInterpreterOptions options)
    {
        if (string.Equals(proposal.ActionTypeCode, NoneCode, StringComparison.Ordinal))
        {
            return new DocketInterpretationResult { Outcome = DocketInterpretationOutcome.Abstained };
        }

        var chosen = request.Candidates.FirstOrDefault(c => string.Equals(c.Code, proposal.ActionTypeCode, StringComparison.Ordinal));
        if (chosen is null)
        {
            return DocketInterpretationResult.Unresolved(FailureCodes.CodeNotCandidate, [PostCheckCodes.CodeNotInCatalog]);
        }

        var report = PostChecks.Run(request, chosen, proposal, options.MaxBaseDateAgeDays);
        return new DocketInterpretationResult
        {
            Outcome = DocketInterpretationOutcome.Interpreted,
            ActionTypeCode = chosen.Code,
            ActionTypeSpan = report.ActionTypeSpan,
            Fields = report.Fields,
            FailedChecks = report.Failed,
            Score = score,
            HighThreshold = options.AreMeasuredWith(model) && options.AreMeasuredWithAction(actionVersion) && options.HighThresholds.TryGetValue(chosen.Code, out var threshold) ? threshold : null,
        };
    }

    /// <summary>The Action's runtime input (its <c>$comment-input-contract</c>).</summary>
    internal static JsonElement BuildInput(DocketInterpretationRequest request)
    {
        var candidates = new JsonArray();
        foreach (var candidate in request.Candidates)
        {
            var node = new JsonObject { ["code"] = candidate.Code, ["label"] = candidate.Label, ["kind"] = candidate.Kind };
            if (candidate.Facts.Count > 0)
            {
                node["facts"] = DocketActionCall.FactsNode(candidate.Facts);
            }

            candidates.Add(node);
        }

        var right = new JsonObject { ["office"] = request.Right.Office, ["ipType"] = request.Right.IpType };
        if (request.Right.Numbers.FirstOrDefault(n => PostChecks.IsPrinted(request.Parts, n.Number)) is { } printed)
        {
            right["numberKind"] = printed.Kind;
            right["number"] = printed.Number;
        }

        // Only codes the model may choose: an expected code outside the candidates would be a code it must not return.
        right["expectedNextCodes"] = DocketActionCall.StringsNode(
            request.Right.ExpectedNextCodes.Where(code => request.Candidates.Any(c => string.Equals(c.Code, code, StringComparison.Ordinal))));

        var input = new JsonObject
        {
            // The two values the Action's own examples use.
            ["channel"] = request.SourceKind == DocketSourceKind.Email ? "email" : "pdfText",
            ["right"] = right,
            ["candidates"] = candidates,
        };

        if (PostChecks.NumberKinds(request.Right) is { Count: > 0 } kinds)
        {
            input["numberKinds"] = DocketActionCall.StringsNode(kinds);
        }

        if (request.SentAt is { } sentAt)
        {
            input["meta"] = DocketActionCall.MetaNode(sentAt);
        }

        input["parts"] = DocketActionCall.PartsNode(request.Parts);
        return DocketActionCall.ToElement(input);
    }

    /// <summary>
    /// Parses the output (<c>infra/dataverse/outputschemas/docket-interpret.schema.json</c>): the code and its quote, and the fields it shares with
    /// DOCKET-EXTRACT. Null when it is not usable. The <c>confidence</c> field is deliberately not read.
    /// </summary>
    internal static DocketInterpretationProposal? ParseProposal(JsonElement output)
    {
        if (DocketExtractionAi.ParseProposal(output) is not { } fields
            || !output.TryGetProperty(CodeField, out var code)
            || code.ValueKind != JsonValueKind.String
            || code.GetString() is not { Length: > 0 } actionTypeCode)
        {
            return null;
        }

        var quote = output.TryGetProperty("actionTypeQuote", out var q) && q.ValueKind == JsonValueKind.String ? q.GetString() : null;
        return new DocketInterpretationProposal(actionTypeCode, quote, fields);
    }

    private static string FailureCodeOf(DocketActionFailure failure) => failure switch
    {
        DocketActionFailure.AiDisabled => FailureCodes.AiDisabled,
        DocketActionFailure.ActionUnavailable => FailureCodes.ActionUnavailable,
        DocketActionFailure.ModelTierMismatch => FailureCodes.ModelTierMismatch,
        _ => FailureCodes.CompletionFailed,
    };

    private void Log(DocketInterpretationRequest request, DocketInterpretationResult result, int chars, Exception? ex)
    {
        // Thresholds that were measured with another model (or an unnamed one) or another Action do nothing, so say it: everything stays red until
        // they are measured again.
        var thresholdsExpected = result.Outcome != DocketInterpretationOutcome.Unresolved && _options.HighThresholds.Count > 0;
        var otherModel = thresholdsExpected && !_options.AreMeasuredWith(result.AnsweringModel);
        var otherAction = thresholdsExpected && !_options.AreMeasuredWithAction(result.ActionVersion);
        _logger.Log(
            result.Outcome == DocketInterpretationOutcome.Unresolved || otherModel || otherAction ? LogLevel.Warning : LogLevel.Information,
            "Docket interpretation for source {SourceId}: outcome={Outcome}, band={Band}, score={Score}, actionType={ActionTypeCode}, failure={FailureCode}, failedChecks=[{FailedChecks}], fields={FieldCount}, candidates={CandidateCount}, parts={PartCount}, chars={TotalChars}, model={AnsweringModel}, otherModelThanCalibrated={OtherModel}, actionVersion={ActionVersion}, otherActionThanCalibrated={OtherAction}, exception={ExceptionType}.",
            request.SourceId, result.Outcome, result.Band, result.Score, result.ActionTypeCode ?? "none", result.FailureCode ?? "none", string.Join(",", result.FailedChecks),
            result.Fields.Count, request.Candidates.Count, request.Parts.Count, chars, result.AnsweringModel ?? "none", otherModel, result.ActionVersion ?? "none", otherAction, ex?.GetType().Name ?? "none");
    }
}
