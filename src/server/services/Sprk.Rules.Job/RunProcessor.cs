using System.Security.Cryptography;
using Spaarke.Rules.Runs;

namespace Sprk.Rules.Job;

/// <summary>
/// Takes one message from receipt to settlement (ADR-004 A2).
/// <list type="bullet">
///   <item>A message that is not a valid request, or has no matching manifest from the BFF, is dead-lettered and nothing is written.</item>
///   <item>The lease on the manifest is the atomic claim: one execution at a time works on a run.</item>
///   <item>The completion is sent before <c>completed.json</c> is written, so a crash between the two repeats the completion and never loses it.</item>
///   <item>A failed run is not settled. Its lock lapses after at most five minutes and the broker delivers it again, which is also what happens
///   when the process is killed. So the job needs no send right on its own request queue. The fifth failure is dead-lettered.</item>
/// </list>
/// </summary>
internal sealed class RunProcessor(IRunStore store, ICompletionSender completions, Func<RunRequest, CancellationToken, Task> evaluate, KeepAlive leaseKeepAlive, KeepAlive lockKeepAlive, TimeProvider time)
{
    /// <summary>The queue's maxDeliveryCount (<c>rules-job.bicep</c>) and the BFF's <c>JobContract.MaxDeliveryCount</c>.</summary>
    public const int MaxDeliveryCount = 5;

    /// <summary>True when the message was settled; false when the broker must deliver it again.</summary>
    public async Task<bool> ProcessAsync(IRunMessage message, CancellationToken ct)
    {
        var request = RunRequest.TryParse(message.Body.Span, out var refusal);
        if (request is null)
        {
            return await DeadLetterAsync(message, "InvalidFormat", refusal, ct).ConfigureAwait(false);
        }

        JsonLog.Follow(request);
        IRunLease? lease = null;
        string code;
        try
        {
            if (await RefusalOfManifestAsync(request, ct).ConfigureAwait(false) is { } mismatch)
            {
                return await DeadLetterAsync(message, "InvalidFormat", mismatch, ct).ConfigureAwait(false);
            }

            lease = await store.TryLeaseAsync(request.Paths.Manifest, ct).ConfigureAwait(false);
            if (lease is not null)
            {
                var outcome = "completed";
                async Task WorkAsync(CancellationToken token)
                {
                    if (await store.ExistsAsync(request.Paths.Completed, token).ConfigureAwait(false))
                    {
                        outcome = "duplicate";
                        return;
                    }

                    await evaluate(request, token).ConfigureAwait(false);
                    await completions.SendAsync(request, "completed", token).ConfigureAwait(false);
                    await store.CreateIfAbsentAsync(request.Paths.Completed, "{}"u8.ToArray(), token).ConfigureAwait(false);
                }

                await leaseKeepAlive.RunAsync(
                    lease.RenewAsync,
                    held => lockKeepAlive.RunAsync(message.RenewLockAsync, WorkAsync, time, held),
                    time,
                    ct).ConfigureAwait(false);
                await message.CompleteAsync(ct).ConfigureAwait(false);
                JsonLog.Outcome("Completed", outcome, message.DeliveryCount);
                return true;
            }

            code = "run_busy";
        }
        catch (Exception ex)
        {
            code = "processing_error";
            JsonLog.Write("error", "ProcessingError", JsonLog.Describe(ex));
        }
        finally
        {
            await ReleaseAsync(lease).ConfigureAwait(false);
        }

        if (message.DeliveryCount >= MaxDeliveryCount)
        {
            return await DeadLetterAsync(message, "MaxRetriesExceeded", code, ct).ConfigureAwait(false);
        }

        JsonLog.Outcome("Failed", code, message.DeliveryCount);
        return false;
    }

    /// <summary>Null when the BFF staged this very run; otherwise a code.</summary>
    private async Task<string?> RefusalOfManifestAsync(RunRequest request, CancellationToken ct)
    {
        var bytes = await store.ReadAsync(request.Paths.Manifest, ct).ConfigureAwait(false);
        if (bytes is null)
        {
            return "manifest_missing";
        }

        if (Convert.ToHexStringLower(SHA256.HashData(bytes)) != request.ManifestSha256)
        {
            return "manifest_hash_mismatch";
        }

        return RulesRunManifest.TryParse(bytes) is { } manifest && manifest.RunId == request.RunId && manifest.Kind == request.Kind
            ? null
            : "manifest_mismatch";
    }

    private static async Task<bool> DeadLetterAsync(IRunMessage message, string reason, string code, CancellationToken ct)
    {
        await message.DeadLetterAsync(reason, code, ct).ConfigureAwait(false);
        JsonLog.Outcome("Poisoned", code, message.DeliveryCount);
        return true;
    }

    private static async Task ReleaseAsync(IRunLease? lease)
    {
        if (lease is null)
        {
            return;
        }

        try
        {
            await lease.ReleaseAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            // It lapses by itself within a minute.
            JsonLog.Write("warning", "LeaseReleaseFailed", JsonLog.Describe(ex));
        }
    }
}
