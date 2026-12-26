namespace Spaarke.Dataverse.Onboarding;

/// <summary>
/// Whether a row is live after release, and why (<see cref="ImportTriggerPolicy.IsLive"/>). Every outcome names its deciding rule,
/// so a consumer can explain it ("baselined by rule 'active-from-cutoff': sprk_opendate before 2026-01-01").
/// </summary>
/// <param name="IsLive">True when the row is evaluated normally after release; false when it is baselined.</param>
/// <param name="Rule">The deciding rule: the first rule that held (live); the first declared rule (baselined by its rules);
/// <see cref="DontMonitorRule"/> (a flagged row); or <see cref="DefaultRule"/> (the table has no rule).</param>
/// <param name="Predicate">For a row baselined by its rules, the first failing predicate of <paramref name="Rule"/>, in the policy's own
/// words (e.g. <c>date sprk_opendate onOrAfter 2026-01-01</c>); otherwise null.</param>
/// <param name="Reason">Why the row is not live (e.g. <c>missing sprk_opendate</c>, <c>sprk_opendate before 2026-01-01</c>); null when live.
/// Names and policy values only, never a row value (ADR-015).</param>
public sealed record LiveDecision(bool IsLive, string Rule, string? Predicate, string? Reason)
{
    /// <summary>The rule named for a row that carries the Don't Monitor flag (D-ON-22): never live.</summary>
    public const string DontMonitorRule = "Don't Monitor";

    /// <summary>The rule named for a row of a table the policy gives no live rule: the policy's default, baseline.</summary>
    public const string DefaultRule = "default";
}

/// <summary>
/// Whether the migration writer stamps a row Don't Monitor when it creates it (<see cref="ImportTriggerPolicy.DecideDontMonitorStamp"/>,
/// D-ON-22, D-ON-23 §2). The policy only decides; the writer (task 044) stamps Create targets of its own batch only.
/// </summary>
/// <param name="Stamp">True when the row is stamped.</param>
/// <param name="Rule">The first <c>dontMonitorWhen</c> rule that held; null for no stamp.</param>
public sealed record StampDecision(bool Stamp, string? Rule)
{
    /// <summary>No rule held: the row is not stamped.</summary>
    public static StampDecision NoStamp { get; } = new(false, null);
}
