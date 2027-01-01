namespace Sprk.Bff.Api.Services.Rules.Execution.Outcomes.Ip;

/// <summary>
/// spaarke-rules-engine-r1 task 405b (uac-r2 ruling 2026-12-22), section <c>Rules:IpRenewals</c>: the deployment flag (ADR-018) for every write
/// the engine makes to IP's renewal records. It defaults to OFF: with it off the engine behaves as it did before tasks 405a and 405b, so a
/// build of master may be deployed before the writes are cleared to run. Turning it on is uac-r2's settings change on the owner's go; its
/// preconditions are in <c>notes/task-405b-renewal-completion.md</c>.
/// </summary>
/// <remarks>
/// <para><b>Read by</b> each path to IP's renewal records itself, so that one reached without its caller's check still refuses (uac-r2, 2026-12-22):
/// <see cref="RaiseRenewalHandler"/> (W3), <c>ClosureService.RecordRenewalPaidAsync</c> (the W5 outcome entry) and
/// <see cref="EngineRenewalTaskConfirmation"/>. <see cref="IpRenewalCompletionIntake"/> reads it too, and <see cref="RaiseRenewalHandler"/>'s check also covers
/// the completion Action it records for a period paid by another channel.</para>
/// <para><b>Also read by</b> <c>RenewalInputsReader.Decides</c> (task 405n): while the flag is off the comparison of a renewal plan's inputs holds back no Task and
/// asks for no retry; it is shown for review.</para>
/// <para><b>It also turns on</b>, with a setting of its own beside it: in the daily renewal check (<c>Rules:RenewalCheck:Mode</c> Raise) the Tasks that show what it found and the start of
/// missing evaluations (task 405o), and IP's job for changed facts (<c>IpFactsChangedJob</c>), which runs while this flag or <c>Ip:PctFilingDateCorrection:Enabled</c> is on.</para>
/// <para><b>Not behind it:</b> the Closed-right skip and the claim-holder checks of task 405a, and task 405n's lease per right and look-up of the Tasks a
/// period already has.</para>
/// <para><b>Component justification (CLAUDE.md section 11).</b> (1) Existing: <c>MissSweepOptions</c> (another feature's flag) and the tenant
/// <c>killSwitches</c> (settings data, not a deployment gate). (2) Extension: neither can stop W3 for one environment without stopping
/// something else. (3) Cost of doing nothing: any DEV build of master calls W3 before the review and field security it waits for.</para>
/// </remarks>
public sealed class IpRenewalsOptions
{
    public const string SectionName = "Rules:IpRenewals";

    /// <summary>The one configuration key of the flag.</summary>
    internal const string EnabledKey = SectionName + ":" + nameof(Enabled);

    /// <summary>The deployment flag. False (the default): the engine makes no renewal write to IP.</summary>
    public bool Enabled { get; set; }

    /// <summary>
    /// The flag a configured value means: on only for <c>true</c> (any case). Absent, empty or unparseable is OFF. The configuration binder is
    /// not used because it throws on a value it cannot parse, which would fail every run instead of leaving the writes off.
    /// </summary>
    internal static bool IsOn(string? configured) => bool.TryParse(configured, out var on) && on;
}
