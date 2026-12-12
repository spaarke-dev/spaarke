using System.Security.Cryptography;
using System.Text;

namespace Sprk.Bff.Api.Services.Ai.DurableWorkflows.Runner;

/// <summary>
/// The runner core's deterministic ids (spaarke-ai-platform-consolidation-r1 task 063b; design <c>notes/task-063-design.md</c> §2.1 and §2.3;
/// FR-25). A durable run's id is derived from what names the run, so a retried start names the same row and never creates a second one
/// (ADR-004 idempotency). The core never derives an id from a request: intake keeps <c>IntakeRunStore.RunIdFor(request, passKey)</c>,
/// and a generic run is keyed by its workflow key and the caller's idempotency key (<see cref="For"/>).
/// </summary>
/// <remarks>
/// <see cref="NameGuid"/> is the same algorithm as <c>IntakeRunStore.NameGuid</c> (SHA-256 of the UTF-8 name, version 5 layout); a unit
/// test pins the two to the same output on fixed vectors. Task 063c makes intake's copy delegate here, with intake-r1's golden vectors for
/// <c>RunIdFor</c> and <c>MarkerKey</c> before and after the move (design §9 item 1).
/// </remarks>
public static class DurableRunIds
{
    /// <summary>The prefix of a generic run's <c>sprk_harnesskey</c> (design §2.3). An intake harness key (<c>nda</c>) never has it.</summary>
    public const string WorkflowHarnessKeyPrefix = "wf:";

    /// <summary>
    /// A name-based Guid: the SHA-256 of the UTF-8 <paramref name="name"/>, its first 16 bytes in the <see cref="Guid"/> byte layout with
    /// the version 5 and RFC 4122 variant bits set. The same name always gives the same id.
    /// </summary>
    /// <exception cref="ArgumentException"><paramref name="name"/> is null, empty or white space.</exception>
    public static Guid NameGuid(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(name));
        var bytes = hash.AsSpan(0, 16).ToArray();
        bytes[7] = (byte)((bytes[7] & 0x0F) | 0x50); // version 5 (name-based) in the Guid byte layout
        bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80); // RFC 4122 variant
        return new Guid(bytes);
    }

    /// <summary>
    /// The run id of a generic durable run (design §2.3): <c>NameGuid("durable-run|{workflowKey}|{idempotencyKey}")</c>. The same workflow
    /// and idempotency key always name the same run, so a replayed start finds the run it created.
    /// </summary>
    /// <exception cref="ArgumentException">Either key is null, empty or white space, or the workflow key contains <c>|</c>.</exception>
    public static Guid For(string workflowKey, string idempotencyKey)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(workflowKey);
        ArgumentException.ThrowIfNullOrWhiteSpace(idempotencyKey);
        if (workflowKey.Contains('|', StringComparison.Ordinal))
        {
            // The separator: "a|b" + "c" and "a" + "b|c" must not name the same run.
            throw new ArgumentException("A workflow key never contains '|'.", nameof(workflowKey));
        }

        return NameGuid($"durable-run|{workflowKey}|{idempotencyKey}");
    }

    /// <summary>The <c>sprk_harnesskey</c> of a generic run of <paramref name="workflowKey"/>: <c>wf:{workflowKey}</c>.</summary>
    public static string HarnessKeyFor(string workflowKey)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(workflowKey);
        return WorkflowHarnessKeyPrefix + workflowKey;
    }

    /// <summary>True when <paramref name="harnessKey"/> names a generic run (<see cref="WorkflowHarnessKeyPrefix"/>), not an intake run.</summary>
    public static bool IsWorkflowHarnessKey(string? harnessKey) =>
        harnessKey is not null && harnessKey.StartsWith(WorkflowHarnessKeyPrefix, StringComparison.Ordinal);
}
