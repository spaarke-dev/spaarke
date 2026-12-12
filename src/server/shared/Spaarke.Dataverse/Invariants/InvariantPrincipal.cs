namespace Spaarke.Dataverse.Invariants;

/// <summary>
/// Who is writing a row (contract <c>notes/invariant-registry-contract.md</c> §2.1 <c>WriteContext.Principal</c>; D-ON-08, and
/// rules-engine-r1 D-DK-22 for <see cref="EngineRun"/>). These four kinds are the only ones the product builds. The parameterless
/// constructor is private, but C# requires a non-sealed record's copy constructor to be protected, so the language cannot close
/// the union. <b>A check that switches on the principal therefore ends with a rejecting default arm</b>
/// (<c>_ =&gt; CheckResult.Reject("….undecided", …)</c>), never an accepting one (§2.2: never accept what it cannot decide).
/// </summary>
/// <remarks>
/// Every identifier a check may rely on is validated here, once: an empty id (approver, batch, run, release, onboarding batch) is
/// refused at construction, so no check has to treat <see cref="Guid.Empty"/> as "unknown" (fail closed, ADR-002 WP-6). The
/// validated members are get-only, so a <c>with</c> expression cannot set them either.
/// </remarks>
public abstract record InvariantPrincipal
{
    private InvariantPrincipal()
    {
    }

    /// <summary>A person writing through the BFF single-record path.</summary>
    /// <param name="SystemUserId">The caller's <c>systemuser</c> id.</param>
    /// <param name="ObjectId">The caller's Entra object id.</param>
    public sealed record Person(Guid SystemUserId, Guid ObjectId) : InvariantPrincipal
    {
        /// <summary>The caller's <c>systemuser</c> id; never empty.</summary>
        public Guid SystemUserId { get; } = NotEmpty(SystemUserId, nameof(SystemUserId));

        /// <summary>The caller's Entra object id; never empty.</summary>
        public Guid ObjectId { get; } = NotEmpty(ObjectId, nameof(ObjectId));
    }

    /// <summary>A product system principal with no person behind the write, such as the Repair pass (contract §3).</summary>
    /// <param name="Name">Which system principal, e.g. <c>Repair</c>.</param>
    public sealed record SystemPrincipal(string Name) : InvariantPrincipal
    {
        /// <summary>Which system principal; never blank.</summary>
        public string Name { get; } = NotBlank(Name, nameof(Name));
    }

    /// <summary>An approved onboarding batch, written by the migration identity (D-ON-08, contract §3).</summary>
    /// <param name="IdentityProfile">The writer's identity profile (design §9.4); it names the migration identity.</param>
    /// <param name="BatchId">The <c>sprk_importbatch</c> the rows belong to.</param>
    /// <param name="BatchApproverSystemUserId">The person who approved the batch (FR-03).</param>
    /// <param name="MappingVersion">The approved mapping version, when the batch has one.</param>
    public sealed record Migration(
        string IdentityProfile,
        Guid BatchId,
        Guid BatchApproverSystemUserId,
        string? MappingVersion) : InvariantPrincipal
    {
        /// <summary>The writer's identity profile; never blank.</summary>
        public string IdentityProfile { get; } = NotBlank(IdentityProfile, nameof(IdentityProfile));

        /// <summary>The import batch; never empty.</summary>
        public Guid BatchId { get; } = NotEmpty(BatchId, nameof(BatchId));

        /// <summary>The batch approver; never empty.</summary>
        public Guid BatchApproverSystemUserId { get; } = NotEmpty(BatchApproverSystemUserId, nameof(BatchApproverSystemUserId));
    }

    /// <summary>
    /// An approved rules-engine run: a docket build, a recalculation or a release-apply change set (rules-engine-r1 D-DK-22,
    /// FR-24, FR-25). A user's bulk quick close is a <see cref="Person"/>, not an engine run.
    /// </summary>
    /// <param name="IdentityProfile">The writer's identity profile; it names the engine's identity.</param>
    /// <param name="RunKind">Which kind of run.</param>
    /// <param name="RunId">The run.</param>
    /// <param name="ApproverSystemUserId">The person who applied the change set.</param>
    /// <param name="ReleaseId">The rules release the run applies, when there is one.</param>
    /// <param name="ContentHash">The content hash of the applied change set, when there is one.</param>
    /// <param name="OnboardingBatchId">For a docket build only: the onboarding batch it builds from.</param>
    /// <param name="CutoverDate">For a docket build only: the cutover date.</param>
    public sealed record EngineRun(
        string IdentityProfile,
        EngineRunKind RunKind,
        Guid RunId,
        Guid ApproverSystemUserId,
        Guid? ReleaseId,
        string? ContentHash,
        Guid? OnboardingBatchId,
        DateOnly? CutoverDate) : InvariantPrincipal
    {
        /// <summary>The writer's identity profile; never blank.</summary>
        public string IdentityProfile { get; } = NotBlank(IdentityProfile, nameof(IdentityProfile));

        /// <summary>Which kind of run; a defined <see cref="EngineRunKind"/> value.</summary>
        public EngineRunKind RunKind { get; } = Enum.IsDefined(RunKind)
            ? RunKind
            : throw new ArgumentOutOfRangeException(nameof(RunKind), RunKind, "Unknown engine run kind.");

        /// <summary>The run; never empty.</summary>
        public Guid RunId { get; } = NotEmpty(RunId, nameof(RunId));

        /// <summary>The approver; never empty.</summary>
        public Guid ApproverSystemUserId { get; } = NotEmpty(ApproverSystemUserId, nameof(ApproverSystemUserId));

        /// <summary>The rules release; never empty when set.</summary>
        public Guid? ReleaseId { get; } = NotEmptyWhenSet(ReleaseId, nameof(ReleaseId));

        /// <summary>The onboarding batch; set only for <see cref="EngineRunKind.DocketBuild"/> (contract §2.1), never empty when set.</summary>
        public Guid? OnboardingBatchId { get; } =
            DocketBuildOnly(RunKind, NotEmptyWhenSet(OnboardingBatchId, nameof(OnboardingBatchId)), nameof(OnboardingBatchId));

        /// <summary>The cutover date; set only for <see cref="EngineRunKind.DocketBuild"/> (contract §2.1).</summary>
        public DateOnly? CutoverDate { get; } = DocketBuildOnly(RunKind, CutoverDate, nameof(CutoverDate));
    }

    private static Guid NotEmpty(Guid value, string name) =>
        value == Guid.Empty ? throw new ArgumentException($"{name} must not be empty.", name) : value;

    private static Guid? NotEmptyWhenSet(Guid? value, string name) =>
        value is { } id ? NotEmpty(id, name) : null;

    private static string NotBlank(string value, string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value, name);
        return value;
    }

    private static T? DocketBuildOnly<T>(EngineRunKind kind, T? value, string name)
        where T : struct =>
        value is not null && kind != EngineRunKind.DocketBuild
            ? throw new ArgumentException($"{name} is set only for a docket build.", name)
            : value;
}

/// <summary>The kind of a rules-engine run (contract §2.1 <c>EngineRun.runKind</c>).</summary>
public enum EngineRunKind
{
    /// <summary>A docket build from an onboarding batch.</summary>
    DocketBuild,

    /// <summary>A recalculation of existing deadlines.</summary>
    Recalculation,

    /// <summary>A release-apply change set.</summary>
    ReleaseApply,
}
