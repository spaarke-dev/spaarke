using System.Text.RegularExpressions;
using Sprk.Onboarding.Job.Stages;

namespace Sprk.Onboarding.Job;

/// <summary>What one process run was asked to do. Only these three values are ever logged from the arguments.</summary>
/// <param name="Stage">The stage name (lower-case letters, digits, hyphens).</param>
/// <param name="BatchId">The batch id; <see cref="Guid.Empty"/> for <c>noop</c> without <c>--batch</c>.</param>
/// <param name="CorrelationId">Caller-supplied or generated; safe characters only, so it cannot forge log lines.</param>
public sealed record JobInvocation(string Stage, Guid BatchId, string CorrelationId);

/// <summary>
/// Parses <c>--stage {name} [--batch {guid}] [--correlation-id {id}]</c> (also <c>--option=value</c>).
/// A failure returns a message that names the problem and never echoes the offending value, so a mistyped
/// argument cannot put customer text into the logs (ADR-015, NFR-07). The caller exits with code 2.
/// </summary>
internal static partial class JobArguments
{
    public const string Usage =
        "Usage: Sprk.Onboarding.Job --stage <name> [--batch <guid>] [--correlation-id <id>]. " +
        "--batch is required for every stage except 'noop'.";

    [GeneratedRegex(@"^[a-z][a-z0-9-]{0,39}\z")]
    private static partial Regex StageNamePattern();

    [GeneratedRegex(@"^[A-Za-z0-9._-]{1,64}\z")]
    private static partial Regex CorrelationIdPattern();

    public static bool TryParse(string[] args, out JobInvocation? invocation, out string? error)
    {
        invocation = null;
        error = null;

        string? stage = null, batch = null, correlationId = null;

        for (var i = 0; i < args.Length; i++)
        {
            var token = args[i];
            string option;
            string? value;

            var eq = token.IndexOf('=');
            if (token.StartsWith("--", StringComparison.Ordinal) && eq > 0)
            {
                option = token[..eq];
                value = token[(eq + 1)..];
            }
            else
            {
                option = token;
                value = null;
            }

            if (option is not ("--stage" or "--batch" or "--correlation-id"))
            {
                error = "Unrecognised argument.";
                return false;
            }

            if (value is null)
            {
                if (i + 1 >= args.Length || args[i + 1].StartsWith("--", StringComparison.Ordinal))
                {
                    error = $"{option} requires a value.";
                    return false;
                }

                value = args[++i];
            }

            ref var slot = ref option == "--stage" ? ref stage : ref option == "--batch" ? ref batch : ref correlationId;
            if (slot is not null)
            {
                error = $"{option} was given more than once.";
                return false;
            }

            slot = value;
        }

        if (stage is null)
        {
            error = "--stage is required.";
            return false;
        }

        if (!StageNamePattern().IsMatch(stage))
        {
            error = "--stage must be lower-case letters, digits and hyphens (at most 40 characters).";
            return false;
        }

        var batchId = Guid.Empty;
        if (batch is not null)
        {
            if (!Guid.TryParse(batch, out batchId))
            {
                error = "--batch must be a GUID.";
                return false;
            }
        }
        else if (!string.Equals(stage, StageNames.Noop, StringComparison.Ordinal))
        {
            error = "--batch is required for this stage.";
            return false;
        }

        if (correlationId is not null && !CorrelationIdPattern().IsMatch(correlationId))
        {
            error = "--correlation-id must be 1 to 64 letters, digits, '.', '_' or '-'.";
            return false;
        }

        invocation = new JobInvocation(stage, batchId, correlationId ?? Guid.NewGuid().ToString("N"));
        return true;
    }
}
