using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Services.Ai.Context;
using Sprk.Bff.Api.Services.Ai.LinearConsumers;

namespace Sprk.Bff.Api.Services.Ai.PublicContracts;

/// <summary>Why a docketing Action gave no output. Each facade maps it to its own stable failure code.</summary>
internal enum DocketActionFailure
{
    None = 0,

    /// <summary>The compound AI switch is off.</summary>
    AiDisabled,

    /// <summary>The Action could not be resolved (no Binding or Action row, or the read faulted).</summary>
    ActionUnavailable,

    /// <summary>The Action's model tier is not the pinned one: nothing ran.</summary>
    ModelTierMismatch,

    /// <summary>The completion failed.</summary>
    CompletionFailed,
}

/// <summary>What one docketing Action call gave: an output, or a failure and the exception behind it (log its type name only, ADR-015).</summary>
internal readonly record struct DocketActionOutput(DocketActionFailure Failure, JsonElement Output, Exception? Exception, double? Probability = null, string? Model = null, string? ActionVersion = null);

/// <summary>
/// The one call path of the docketing facades (<see cref="DocketExtractionAi"/> task 506, <see cref="DocketSignalInterpreter"/> task 508) through
/// the ADR-043 spine: resolve the Action by its Binding, refuse a model tier other than the pinned one, run it with one structured
/// <c>## Input</c> operand and an empty context envelope. Also the input nodes both Actions share. Logs nothing.
/// </summary>
internal static class DocketActionCall
{
    /// <summary>
    /// Runs the Action. Every runtime failure is a result; only the caller's own cancellation throws. <paramref name="input"/> is built only once
    /// the Action is resolved and its tier accepted. With <paramref name="scoredField"/> the output also carries that field's probability, the model that answered and the version of the Action that ran.
    /// </summary>
    internal static async Task<DocketActionOutput> RunAsync(
        IActionResolver resolver,
        IActionRunner runner,
        string consumerType,
        AiModelTier pinnedTier,
        Func<JsonElement> input,
        string? tenantId,
        string? correlationId,
        CancellationToken ct,
        string? scoredField = null)
    {
        AnalysisAction action;
        try
        {
            action = await resolver.ResolveAsync(consumerType, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (FeatureDisabledException ex)
        {
            return new(DocketActionFailure.AiDisabled, default, ex);
        }
        catch (Exception ex)
        {
            return new(DocketActionFailure.ActionUnavailable, default, ex);
        }

        if ((action.ModelTier ?? AiModelTier.Standard) != pinnedTier)
        {
            return new(DocketActionFailure.ModelTierMismatch, default, null);
        }

        var inputs = new BoundInputs
        {
            Context = ContextEnvelopeReferenceProducer.Assemble(),
            Operand = new ResolvedOperand
            {
                Channel = OperandChannel.Input,
                Kind = OperandKind.PreResolved,
                Input = input(),
            },
        };
        var runContext = new LinearRunContext
        {
            ConsumerType = consumerType,
            TenantId = tenantId,
            CorrelationId = correlationId,
        };

        try
        {
            if (scoredField is not null)
            {
                var scored = await runner.RunScoredAsync(action, inputs, scoredField, runContext, ct).ConfigureAwait(false);
                return new(DocketActionFailure.None, scored.Output, null, scored.Probability, scored.Model, DocketActionVersion.Of(action));
            }

            var output = await runner.RunAsync(action, inputs, runContext, ct).ConfigureAwait(false);
            return new(DocketActionFailure.None, output, null);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (FeatureDisabledException ex)
        {
            return new(DocketActionFailure.AiDisabled, default, ex);
        }
        catch (Exception ex)
        {
            return new(DocketActionFailure.CompletionFailed, default, ex);
        }
    }

    /// <summary>The Actions' <c>facts</c> input: the declared facts, in catalog order.</summary>
    internal static JsonArray FactsNode(IReadOnlyList<DocketFactDeclaration> declared)
    {
        var facts = new JsonArray();
        foreach (var fact in declared)
        {
            var node = new JsonObject
            {
                ["name"] = fact.Name,
                ["type"] = FactTypeName(fact.Type),
                ["required"] = fact.Required,
            };
            if (fact.Vocabulary is { Count: > 0 } vocabulary)
            {
                node["vocabulary"] = StringsNode(vocabulary);
            }

            facts.Add(node);
        }

        return facts;
    }

    /// <summary>The Actions' <c>parts</c> input: the only quotable text.</summary>
    internal static JsonArray PartsNode(IReadOnlyList<DocketSourcePart>? source)
    {
        var parts = new JsonArray();
        foreach (var part in source ?? [])
        {
            if (part is not null)
            {
                parts.Add(new JsonObject { ["part"] = part.Name, ["text"] = part.Text ?? string.Empty });
            }
        }

        return parts;
    }

    /// <summary>The Actions' <c>meta</c> input.</summary>
    internal static JsonObject MetaNode(DateTimeOffset sentAt) =>
        new() { ["sentAt"] = sentAt.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture) };

    /// <summary>A JSON array of strings.</summary>
    internal static JsonArray StringsNode(IEnumerable<string> values) => new(values.Select(v => (JsonNode?)JsonValue.Create(v)).ToArray());

    /// <summary>The built input as a detached element.</summary>
    internal static JsonElement ToElement(JsonObject input)
    {
        using var doc = JsonDocument.Parse(input.ToJsonString());
        return doc.RootElement.Clone();
    }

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
}
