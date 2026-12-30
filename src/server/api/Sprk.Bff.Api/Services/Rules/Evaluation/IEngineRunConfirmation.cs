using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;

namespace Sprk.Bff.Api.Services.Rules.Evaluation;

/// <summary>
/// spaarke-ip-module-r1 task 037b (slice b2a; uac-r2 2026-12-11, run-binding and run token item 6): whether an engine run id names a run the
/// server recorded whose Confirm-gated intent <c>intentId</c> is still open and regards a right or family of <c>familyId</c>. The IP family
/// wizard's commit and completion bind a rules-engine run to its wizard run row only when this answers
/// <see cref="EngineRunConfirmationResult.Known"/>; every other answer is the commit's one generic refusal.
/// </summary>
/// <remarks>
/// <para><b>Owner.</b> The rules engine implements it (task 406, spaarke-rules-engine-r1) from its own run record. Until then the BFF
/// registers <see cref="UnavailableEngineRunConfirmation"/> (TryAdd), which knows no run, so the engine path fails closed.</para>
/// <para><b>Callers are pinned.</b> Only the IP family wizard's run binding (<c>IpWizardRunBinding.BindAsync</c>, the one run-id rule of the
/// commit and completion paths) may call <see cref="VerifyAsync"/>, after the caller passed the commit's gate fresh
/// (<c>Spaarke.ArchTests.IpWizardRunBindingGuardTests</c>).</para>
/// <para><b>One answer for every "no".</b> An unknown run, a decided intent, another intent of the run, another family's run and a fault are
/// all <see cref="EngineRunConfirmationResult.NotKnown"/>, with no reason, so the answer is not an existence oracle.</para>
/// <para><b>The family is the right's own, now</b> (task 405ag). The family the commit names is compared with the family the intent's right has when it is
/// asked, read then, and the confirmer is judged from that same family. The family a run or its job stored is a record: it is never compared, never
/// answered as <see cref="EngineRunConfirmationResult.Known.FamilyId"/> and never decides who confirms. A family that cannot be read is never a match.</para>
/// </remarks>
public interface IEngineRunConfirmation
{
    /// <summary>
    /// <see cref="EngineRunConfirmationResult.Known"/> when <paramref name="runId"/> is a recorded engine run whose open Confirm-gated
    /// intent <paramref name="intentId"/> regards a right or family of <paramref name="familyId"/>, a right by the family it has now, AND
    /// <paramref name="callerSystemUserId"/> is that intent's confirmer (the user who confirms it on the intent row); otherwise <see cref="EngineRunConfirmationResult.NotKnown"/>.
    /// </summary>
    /// <param name="runId">The engine run.</param>
    /// <param name="familyId">The family the commit is about.</param>
    /// <param name="intentId">The open Confirm-gated intent.</param>
    /// <param name="callerSystemUserId">The committing caller's systemuser id, as the commit's caller gate resolved it under the caller's own
    /// token (never a client value). uac-r2 b2b pass 2: without it the first family writer who passes the gate would become the run's
    /// starter; the engine (task 406) answers Known only for the intent's confirmer.</param>
    /// <param name="ct">Cancellation.</param>
    Task<EngineRunConfirmationResult> VerifyAsync(Guid runId, Guid familyId, Guid intentId, Guid callerSystemUserId, CancellationToken ct);
}

/// <summary>Task 037b (b2a): <see cref="IEngineRunConfirmation.VerifyAsync"/>'s answer: <see cref="Known"/> or the one <see cref="NotKnown"/>.</summary>
public abstract record EngineRunConfirmationResult
{
    private EngineRunConfirmationResult()
    {
    }

    /// <summary>The single "no" answer: no reason, no detail.</summary>
    public static EngineRunConfirmationResult NotKnown { get; } = new NotKnownResult();

    /// <summary>The run is recorded and its intent is open, Confirm-gated and regards this family.</summary>
    /// <param name="RunId">The engine run.</param>
    /// <param name="ActionEventId">The Action event the run evaluated.</param>
    /// <param name="RightId">The right the intent regards.</param>
    /// <param name="FamilyId">The right's family now, never the one a run stored.</param>
    /// <param name="IntentId">The open intent.</param>
    /// <param name="WizardAction">The family wizard action code the intent proposes (e.g. <c>pct-national-phase</c>), derived by the engine
    /// from the intent itself, never from the request; the commit composes the run under it (uac-r2 b2a pass 2, F4).</param>
    /// <param name="WizardRunId">The wizard run id the engine derived for (engine run, intent): <see cref="EngineWizardRunId.Derive"/>, a
    /// version-5 GUID under <see cref="EngineWizardRunId.Namespace"/>. THE only run id the IP commit binds and writes its run row under
    /// (uac-r2 engine path, stricter form, item 1): never the engine run id, never a client value. Two intents of one run give two ids.</param>
    /// <param name="Proposal">What the intent proposes, read by the engine as the application from the STORED, engine-written intent row
    /// (stricter form, item 2), never from the request: the basis right and the members. The commit composes the members from it exactly as
    /// the preview does.</param>
    public sealed record Known(
        Guid RunId, Guid ActionEventId, Guid RightId, Guid FamilyId, Guid IntentId, string WizardAction, Guid WizardRunId,
        EngineWizardProposal Proposal)
        : EngineRunConfirmationResult;

    private sealed record NotKnownResult : EngineRunConfirmationResult;
}

/// <summary>
/// Task 037b (engine path; uac-r2 2026-12-11, stricter form, item 2): what an engine intent proposes to the IP family wizard, read by the
/// engine from its stored intent row. Immutable: the members are an <see cref="ImmutableArray{T}"/>.
/// </summary>
/// <param name="BasisRightId">The right the members are created from; the binding requires it to equal <see cref="EngineRunConfirmationResult.Known.RightId"/>.</param>
/// <param name="Members">The proposed members, in order. Empty (or default) is refused by the commit.</param>
public sealed record EngineWizardProposal(Guid BasisRightId, ImmutableArray<EngineWizardProposalMember> Members);

/// <summary>One proposed member of an <see cref="EngineWizardProposal"/>.</summary>
/// <param name="OfficeCode">The office's ST.3 code (e.g. <c>US</c>).</param>
/// <param name="FilingTypeCode">The filing type code the engine expects at that office (e.g. <c>US-PAT-NP</c>); the commit refuses the run
/// when the server's own composition derives another filing type for the office.</param>
/// <param name="MemberKey">The member key the engine expects (parent | purpose | office [| ordinal], as the wizard composes it); the commit
/// refuses the run when the server's composition derives another key.</param>
public sealed record EngineWizardProposalMember(string OfficeCode, string FilingTypeCode, string MemberKey);

/// <summary>
/// Task 037b (engine path; uac-r2 2026-12-11, stricter form, item 1): THE derivation of the IP family wizard's run id from an engine run and
/// one of its intents: an RFC 4122 version-5 (SHA-1, name-based) GUID of the two ids under <see cref="Namespace"/>. The rules engine
/// (task 406) answers it as <see cref="EngineRunConfirmationResult.Known.WizardRunId"/>; the IP binding refuses a Known whose id is not
/// this derivation, so the two cannot drift.
/// </summary>
public static class EngineWizardRunId
{
    /// <summary>The fixed namespace of the derivation. Never change it: every engine-path run row is keyed under it.</summary>
    public static readonly Guid Namespace = Guid.Parse("6f1c3a52-0d4e-5b7a-9c21-4037b0e0a1f5");

    /// <summary>The wizard run id of intent <paramref name="intentId"/> of engine run <paramref name="engineRunId"/>.</summary>
    /// <remarks>The name is the two ids in "D" form, lower case, joined by <c>|</c>; the namespace and the name are hashed in network byte
    /// order (RFC 4122 section 4.3).</remarks>
    public static Guid Derive(Guid engineRunId, Guid intentId)
    {
        var name = Encoding.UTF8.GetBytes(engineRunId.ToString("D") + "|" + intentId.ToString("D"));
        var space = Namespace.ToByteArray(bigEndian: true);
        var input = new byte[space.Length + name.Length];
        space.CopyTo(input, 0);
        name.CopyTo(input, space.Length);
        var hash = SHA1.HashData(input);
        var bytes = hash.AsSpan(0, 16).ToArray();
        bytes[6] = (byte)((bytes[6] & 0x0F) | 0x50);
        bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80);
        return new Guid(bytes, bigEndian: true);
    }
}

/// <summary>
/// Task 037b (b2a): the fail-closed default of <see cref="IEngineRunConfirmation"/> until the rules engine registers its own (task 406): it
/// knows no engine run, so an engine-path commit or completion is always the generic refusal. Registered with <c>TryAdd</c> in
/// <c>RulesModule.Evaluation.cs</c>.
/// </summary>
/// <remarks>Component justification (CLAUDE.md §11): (1) Existing: <see cref="RunRecorder"/> writes engine runs but answers no "is this intent
/// open and Confirm-gated" question, and <c>sprk_processingjob</c> is not the engine's run record. (2) Extension: the answer belongs to the
/// engine's own store (task 406); a BFF-side reading of it now would be a second copy of the engine's rules. (3) Cost of doing nothing: with no
/// registration the IP run binding cannot be built, and an engine run id would have nothing to be verified against.</remarks>
internal sealed class UnavailableEngineRunConfirmation : IEngineRunConfirmation
{
    /// <inheritdoc />
    public Task<EngineRunConfirmationResult> VerifyAsync(Guid runId, Guid familyId, Guid intentId, Guid callerSystemUserId, CancellationToken ct) =>
        Task.FromResult(EngineRunConfirmationResult.NotKnown);
}
