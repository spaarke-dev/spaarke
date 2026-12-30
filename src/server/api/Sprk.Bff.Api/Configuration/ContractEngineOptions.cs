namespace Sprk.Bff.Api.Configuration;

/// <summary>
/// The kill switch of the contract agents' engine-job operations (specialist-legal-agents-contracts-r2 task 014 part B; ADR-032):
/// section <c>ContractAgents:EngineOperations</c>. App setting form: <c>ContractAgents__EngineOperations__Enabled</c>.
/// </summary>
/// <remarks>
/// <para><b>Off until a stamp turns it on.</b> An absent or false <see cref="Enabled"/> means no contract engine dispatch is written, staged
/// or sent, and a completion that arrives is not acted on (its dispatch row is closed Failed and its run ended failed, with no retry loop).
/// A scheduled timeout still closes a dispatch that is still running: switching the feature off never leaves a run waiting.</para>
/// <para><b>Independent of intake.</b> Intake's own switches (<c>IntakePipeline:*</c>) never affect this one and this one never affects
/// intake. It is read per call (<c>IOptionsMonitor</c>), so a change takes effect without a restart.</para>
/// <para>§11: <i>Existing</i> - <c>IntakePipelineOptions</c> switches (doors and harnesses of intake runs only) and <c>EbillingOptions.Enabled</c>.
/// <i>Extension</i> - neither can gate contract review runs without also gating, or being gated by, an unrelated pipeline.
/// <i>Cost of doing nothing</i> - the contract agents' engine operations could not be switched off without switching off intake.</para>
/// </remarks>
public sealed class ContractEngineOptions
{
    /// <summary>The configuration section: <c>ContractAgents:EngineOperations</c>.</summary>
    public const string SectionName = "ContractAgents:EngineOperations";

    /// <summary>True to dispatch and to act on the completions of the contract agents' engine operations. Absent: false.</summary>
    public bool Enabled { get; set; }
}
