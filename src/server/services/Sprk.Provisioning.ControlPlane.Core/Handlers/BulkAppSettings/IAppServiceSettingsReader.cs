// -----------------------------------------------------------------------------
// IAppServiceSettingsReader.cs
//
// P2-C (H11b) — the read side of IAppServiceSettingsWriter: the current values of NAMED app settings on the production
// site and the `staging` slot, so a writer can read back what it wrote (and a step can see whether a setting a person
// owns is on) without a second ARM client path. Implemented by ArmAppServiceSettingsWriter itself (same ArmClient, same
// two slots); there is no second app-settings writer.
//
// Values are returned to the caller only, for comparison: never logged, never persisted (callers record setting names
// and counts only).
// -----------------------------------------------------------------------------

namespace Sprk.Provisioning.ControlPlane.Handlers.BulkAppSettings;

/// <summary>
/// Reads named app settings from an App Service's production site and its <c>staging</c> slot. Production impl:
/// <see cref="ArmAppServiceSettingsWriter"/> (the same class that merges them).
/// </summary>
public interface IAppServiceSettingsReader
{
    /// <summary>
    /// The current value of each of <see cref="AppServiceSettingsReadRequest.Names"/> on both slots (a setting absent
    /// from a slot is absent from that slot's dictionary). ARM refusals do NOT throw — they are a
    /// <see cref="AppServiceSettingsReadResult.Failure"/>. Cancellation throws.
    /// </summary>
    Task<AppServiceSettingsReadResult> ReadAsync(AppServiceSettingsReadRequest request, CancellationToken cancellationToken);
}

/// <summary>Inputs to one named-settings read.</summary>
/// <param name="SubscriptionId">The customer's subscription (intake <c>subscriptionId</c>).</param>
/// <param name="ResourceGroupName">The stamp's resource group (H2a output).</param>
/// <param name="AppServiceName">The stamp's BFF App Service (H2a output).</param>
/// <param name="Names">The settings to read (names compared case-insensitively, as App Service does). Null = every setting (H2a, H13).</param>
/// <param name="MissingAppIsAnswer">
/// True = a site or slot that does not exist (HTTP 404) is left out of the result's slots (H2a, before the deploy that
/// creates it). Default false: it is a <see cref="AppServiceSettingsReadResult.Failure"/>, as every other refusal always is.
/// </param>
public sealed record AppServiceSettingsReadRequest(
    string SubscriptionId,
    string ResourceGroupName,
    string AppServiceName,
    IReadOnlyList<string>? Names,
    bool MissingAppIsAnswer = false);

/// <summary>Discriminated result of <see cref="IAppServiceSettingsReader.ReadAsync"/>.</summary>
public abstract record AppServiceSettingsReadResult
{
    private AppServiceSettingsReadResult() { }

    /// <summary>
    /// Slot name (<c>production</c> / <c>staging</c>) → the requested settings present on that slot, name → value.
    /// Both slots are always present, except one that does not exist when <see cref="AppServiceSettingsReadRequest.MissingAppIsAnswer"/>.
    /// </summary>
    public sealed record Read(IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> Slots) : AppServiceSettingsReadResult;

    /// <summary>ARM refused a read (a missing slot included, unless <see cref="AppServiceSettingsReadRequest.MissingAppIsAnswer"/>). The diagnostic names the slot, never a value.</summary>
    public sealed record Failure(string Diagnostic) : AppServiceSettingsReadResult;
}
