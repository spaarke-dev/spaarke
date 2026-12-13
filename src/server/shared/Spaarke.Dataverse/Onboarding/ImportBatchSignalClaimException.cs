namespace Spaarke.Dataverse.Onboarding;

/// <summary>
/// A batch signal claim whose create was refused as a duplicate, but whose existing row is not provably this process's own (the creator
/// is another identity, the row has no creator, or it could not be read): <see cref="ImportBatchSignalClaim.TryClaimAsync"/> fails
/// closed. Never "already claimed". Carries the stable code (ADR-019) and the claim row's id; never the creator's id or a message from
/// Dataverse in its own message.
/// </summary>
/// <remarks>
/// §11: <i>Existing</i> - <c>TriggerPolicyException</c> (a list of validation errors) and <c>DataverseTransactionException</c> (a
/// transaction's failed request) carry other facts; no stable-code exception of this library fits. <i>Extension</i> - a caller must tell
/// "not provably ours" from a transient fault (retry) and from "already claimed" (do nothing), so a typed exception with the code is
/// needed; it is an <see cref="InvalidOperationException"/>, so a caller that handles any claim fault already handles it.
/// <i>Cost of doing nothing</i> - a foreign row planted at a claim's id would silence the consumer's signal.
/// </remarks>
public sealed class ImportBatchSignalClaimException : InvalidOperationException
{
    /// <param name="code">The stable code (ADR-019).</param>
    /// <param name="claimId">The claim row's id (a hash of the consumer, batch and signal; safe to log).</param>
    /// <param name="inner">The fault that stopped the read, when there was one.</param>
    public ImportBatchSignalClaimException(string code, Guid claimId, Exception? inner)
        : base($"{code}: claim {claimId:N} exists but is not provably this identity's own.", inner)
    {
        Code = code;
        ClaimId = claimId;
    }

    /// <summary>The stable code, <see cref="ImportBatchSignalClaim.ForeignRowCode"/>.</summary>
    public string Code { get; }

    /// <summary>The claim row's id.</summary>
    public Guid ClaimId { get; }
}
