// -----------------------------------------------------------------------------
// ArmAppServiceSettingsWriter.cs
//
// Task 253 (G38) — production <see cref="IAppServiceSettingsWriter"/>. The
// ARM-SDK equivalent of the two `az webapp config appsettings set --settings
// @settings` calls (production, then `--slot staging`) the generated
// Configure-AppServiceSettings script made, over the same
// Azure.ResourceManager.AppService client path H9's ArmSlotStickyAppSettingWriter
// and H13's CustomerIdentityT7Probe use: an ArmClient built from the shared
// UAMI-pinned TokenCredential (ADR-028 MI-outbound — the L2 identity holds
// Owner on the customer subscription, T228). No process, no az CLI.
//
// SDK SHAPES (Azure.ResourceManager.AppService 1.5.0):
//   - WebSiteResource.GetApplicationSettingsAsync(ct)          POST .../sites/{app}/config/appsettings/list
//   - WebSiteResource.UpdateApplicationSettingsAsync(dict, ct) PUT  .../sites/{app}/config/appsettings
//   - WebSiteResource.GetWebSiteSlotAsync(slot, ct)            GET  .../sites/{app}/slots/{slot}
//   - WebSiteSlotResource.GetApplicationSettingsSlotAsync(ct)  POST .../slots/{slot}/config/appsettings/list
//   - WebSiteSlotResource.UpdateApplicationSettingsSlotAsync(dict, ct)
//                                                              PUT  .../slots/{slot}/config/appsettings
//   The PUT replaces the WHOLE dictionary — hence read, merge, write back
//   whole (az CLI's `appsettings set` does the same internally).
//
// NAME COMPARISON: ordinal, as az CLI's merge (a Python dict) compared them.
//
// NEVER WRITTEN (fail closed, before any ARM call): a merge that names a setting a person sets with the owner's go per
// environment (NeverWrittenSettings — case-insensitive, ':' read as '__', as the BFF binds it), or whose exclusive list
// key would remove one, is a Failure and nothing is read or written. This file names those settings only to refuse them
// (FlaggedOfficeEditNeverWrittenGuardTests allows it for that).
// -----------------------------------------------------------------------------

using Azure;
using Azure.ResourceManager;
using Azure.ResourceManager.AppService;
using Azure.ResourceManager.AppService.Models;

namespace Sprk.Provisioning.ControlPlane.Handlers.BulkAppSettings;

/// <summary>
/// Merges app settings into an App Service's production site and <c>staging</c> slot through
/// Azure.ResourceManager.AppService — read, merge, write back whole; no write when nothing changes.
/// </summary>
/// <remarks>
/// <b>Component justification (CLAUDE.md §11).</b>
/// <i>Existing:</i> <c>BffDeploy.ArmSlotStickyAppSettingWriter</c> (H9) read-merge-writes ONE setting on one slot and
/// marks it slot-sticky; H13's probes only read. <i>Extension:</i> its contract is one sticky setting on a non-production
/// slot with a sticky-name write first — a different result shape and reason to change; the reuse is the merge rule
/// itself (<see cref="MergeAppSettings"/>, which that writer now calls) and the same ArmClient registration.
/// <i>Cost of doing nothing:</i> H4b ran <c>pwsh -File scripts/…/Configure-AppServiceSettings.generated.ps1</c> on a host
/// with no pwsh and no <c>scripts/</c> folder, so every live run failed at H4b (G38).
/// <para>
/// <b>P2-C (H11b) read side.</b> <see cref="ReadAsync"/> reads named settings from the same two slots, so H11b can read
/// back the external-access switches it merged through <see cref="MergeAsync"/>. <i>Existing:</i> this class already
/// reads both slots before it merges; H13's T7 probe reads its own fixed settings. <i>Extension:</i> the read is this
/// class's own first step exposed for named settings — no second ARM path and no second writer. <i>Cost of doing
/// nothing:</i> a switch write that ARM accepted but that does not hold the value would be reported as done.
/// </para>
/// </remarks>
public sealed class ArmAppServiceSettingsWriter : IAppServiceSettingsWriter, IAppServiceSettingsReader
{
    /// <summary>The deployment slot H4b writes besides production — the slot customer.bicep creates and H9 deploys to.</summary>
    internal const string StagingSlotName = "staging";

    /// <summary>Name used for the production site in results and diagnostics.</summary>
    internal const string ProductionSlotName = "production";

    /// <summary>
    /// Settings a person sets with the owner's go per environment and L2 NEVER writes: H4b merges every catalog entry on
    /// every run and H11b writes only its three switches, so a write here would reset that go on the next L2 run.
    /// ExternalAccess__FlaggedOfficeEdit__Enabled is customer deployment guide §7.7 step 8 (held until #3861);
    /// EmailDocumentFilingAlignment__WritesEnabled is off (report-only) until a person turns it on (#3876).
    /// </summary>
    internal static readonly IReadOnlyList<string> NeverWrittenSettings =
        ["ExternalAccess__FlaggedOfficeEdit__Enabled", "EmailDocumentFilingAlignment__WritesEnabled"];

    private readonly ArmClient _armClient;
    private readonly ILogger<ArmAppServiceSettingsWriter> _logger;

    /// <summary>Constructs the writer over an ArmClient bound to the L2 identity.</summary>
    public ArmAppServiceSettingsWriter(ArmClient armClient, ILogger<ArmAppServiceSettingsWriter> logger)
    {
        ArgumentNullException.ThrowIfNull(armClient);
        ArgumentNullException.ThrowIfNull(logger);
        _armClient = armClient;
        _logger = logger;
    }

    /// <inheritdoc/>
    public async Task<AppServiceSettingsWriteResult> MergeAsync(
        AppServiceSettingsWriteRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.SubscriptionId);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.ResourceGroupName);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.AppServiceName);
        ArgumentNullException.ThrowIfNull(request.Settings);

        var neverWritten = NeverWrittenNamedBy(request);
        if (neverWritten.Count > 0)
        {
            _logger.LogError(
                "App-settings merge refused: it names a setting L2 never writes: appService={AppService} names={Names}",
                request.AppServiceName, string.Join(",", neverWritten));
            return new AppServiceSettingsWriteResult.Failure(
                $"Refused before any ARM call: the merge into App Service '{request.AppServiceName}' names " +
                $"{string.Join(", ", neverWritten)}, which a person sets with the owner's go per environment and L2 never " +
                "writes (or removes). Remove it from the request. Nothing was read or written.");
        }

        var site = _armClient.GetWebSiteResource(WebSiteResource.CreateResourceIdentifier(
            request.SubscriptionId, request.ResourceGroupName, request.AppServiceName));
        var written = new List<string>(2);
        var slot = ProductionSlotName;
        try
        {
            // (1) Production first — the order the generated script used.
            var productionSettings = await site.GetApplicationSettingsAsync(cancellationToken).ConfigureAwait(false);
            var production = MergeAppSettings(productionSettings.Value.Properties, request.Settings, request.ExclusiveListKeys);
            if (production.ChangedNames.Count > 0)
            {
                await site.UpdateApplicationSettingsAsync(ToDictionary(production.Settings), cancellationToken)
                    .ConfigureAwait(false);
                written.Add(ProductionSlotName);
            }
            LogSlot(request, ProductionSlotName, production.ChangedNames);

            // (2) The staging slot — so a staging → production swap cannot drop a setting (T238 / T7).
            slot = StagingSlotName;
            var stagingSlot = (await site.GetWebSiteSlotAsync(StagingSlotName, cancellationToken).ConfigureAwait(false)).Value;
            var stagingSettings = await stagingSlot.GetApplicationSettingsSlotAsync(cancellationToken).ConfigureAwait(false);
            var staging = MergeAppSettings(stagingSettings.Value.Properties, request.Settings, request.ExclusiveListKeys);
            if (staging.ChangedNames.Count > 0)
            {
                await stagingSlot.UpdateApplicationSettingsSlotAsync(ToDictionary(staging.Settings), cancellationToken)
                    .ConfigureAwait(false);
                written.Add(StagingSlotName);
            }
            LogSlot(request, StagingSlotName, staging.ChangedNames);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            var fault = SettingsCallFault.Of(ex);
            _logger.LogWarning(
                "App-settings merge failed: appService={AppService} slot={Slot} fault={Fault}", request.AppServiceName, slot, fault);
            return new AppServiceSettingsWriteResult.Failure(
                $"The app-settings merge on the {slot} slot of App Service '{request.AppServiceName}' (resource group " +
                $"'{request.ResourceGroupName}') failed: {fault}." +
                (written.Count > 0 ? $" Already written: {string.Join(", ", written)} — a re-run converges." : string.Empty));
        }

        return new AppServiceSettingsWriteResult.Success(written);
    }

    /// <summary>
    /// The <see cref="NeverWrittenSettings"/> a request would write or remove: a requested name equal to one
    /// (case-insensitive, ':' read as '__'), or an exclusive list key that one falls under (<see cref="IsUnderListKey"/>).
    /// </summary>
    internal static IReadOnlyList<string> NeverWrittenNamedBy(AppServiceSettingsWriteRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return NeverWrittenSettings.Where(never =>
                request.Settings.Keys.Any(key => string.Equals(
                    key.Replace(":", "__", StringComparison.Ordinal), never, StringComparison.OrdinalIgnoreCase))
                || (request.ExclusiveListKeys ?? []).Any(listKey => IsUnderListKey(never, listKey)))
            .ToList();
    }

    /// <inheritdoc/>
    public async Task<AppServiceSettingsReadResult> ReadAsync(
        AppServiceSettingsReadRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.SubscriptionId);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.ResourceGroupName);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.AppServiceName);

        var site = _armClient.GetWebSiteResource(WebSiteResource.CreateResourceIdentifier(
            request.SubscriptionId, request.ResourceGroupName, request.AppServiceName));
        var slot = ProductionSlotName;
        try
        {
            var production = await ReadSlotAsync(async () =>
                (await site.GetApplicationSettingsAsync(cancellationToken).ConfigureAwait(false)).Value.Properties).ConfigureAwait(false);
            slot = StagingSlotName;
            var staging = await ReadSlotAsync(async () =>
            {
                var stagingSlot = (await site.GetWebSiteSlotAsync(StagingSlotName, cancellationToken).ConfigureAwait(false)).Value;
                return (await stagingSlot.GetApplicationSettingsSlotAsync(cancellationToken).ConfigureAwait(false)).Value.Properties;
            }).ConfigureAwait(false);
            var slots = new Dictionary<string, IReadOnlyDictionary<string, string>>(StringComparer.Ordinal);
            foreach (var (name, settings) in new[] { (ProductionSlotName, production), (StagingSlotName, staging) })
            {
                if (settings is not null)
                {
                    slots[name] = SelectNamed(settings, request.Names);
                }
            }
            return new AppServiceSettingsReadResult.Read(slots);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            var fault = SettingsCallFault.Of(ex);
            _logger.LogWarning(
                "App-settings read failed: appService={AppService} slot={Slot} fault={Fault}", request.AppServiceName, slot, fault);
            return new AppServiceSettingsReadResult.Failure(
                $"The app-settings read on the {slot} slot of App Service '{request.AppServiceName}' (resource group " +
                $"'{request.ResourceGroupName}') failed: {fault}");
        }

        async Task<IDictionary<string, string>?> ReadSlotAsync(Func<Task<IDictionary<string, string>>> read)
        {
            try
            {
                return await read().ConfigureAwait(false);
            }
            catch (RequestFailedException ex) when (request.MissingAppIsAnswer && ex.Status == 404
                && !string.Equals(ex.ErrorCode, "SubscriptionNotFound", StringComparison.OrdinalIgnoreCase))
            {
                return null; // The site, the slot or its resource group is not there yet.
            }
        }
    }

    /// <summary>
    /// The named settings present in <paramref name="settings"/>; every other setting is dropped. Names are compared
    /// case-insensitively, as App Service and the BFF's configuration do, here and in the result.
    /// </summary>
    internal static IReadOnlyDictionary<string, string> SelectNamed(
        IEnumerable<KeyValuePair<string, string>>? settings,
        IReadOnlyList<string>? names)
    {
        var wanted = names is null ? null : new HashSet<string>(names, StringComparer.OrdinalIgnoreCase);
        var selected = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, value) in settings ?? [])
        {
            if (wanted is null || wanted.Contains(key))
            {
                selected[key] = value ?? string.Empty;
            }
        }
        return selected;
    }

    /// <summary>
    /// Pure merge of a slot's app settings with the requested ones: every existing setting is kept; each requested
    /// setting takes its requested value. <c>ChangedNames</c> lists the requested settings that were absent or held
    /// another value — empty means the slot already matches and nothing needs writing.
    /// Task 255: an existing setting under one of <paramref name="exclusiveListKeys"/> (see
    /// <see cref="IsUnderListKey"/>) that <paramref name="requested"/> does not name is removed, and listed in
    /// <c>ChangedNames</c>. Names are compared case-insensitively: a setting the site holds in another casing is updated under
    /// its own name, never written twice.
    /// </summary>
    internal static (IReadOnlyDictionary<string, string> Settings, IReadOnlyList<string> ChangedNames) MergeAppSettings(
        IEnumerable<KeyValuePair<string, string>>? currentSettings,
        IReadOnlyDictionary<string, string> requested,
        IReadOnlyList<string>? exclusiveListKeys = null)
    {
        ArgumentNullException.ThrowIfNull(requested);

        var settings = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (currentSettings is not null)
        {
            foreach (var (key, value) in currentSettings)
            {
                settings[key] = value;
            }
        }

        var requestedNames = requested.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var changed = new List<string>();
        foreach (var listKey in exclusiveListKeys ?? [])
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(listKey);
            foreach (var stale in settings.Keys
                         .Where(k => IsUnderListKey(k, listKey) && !requestedNames.Contains(k))
                         .OrderBy(k => k, StringComparer.Ordinal)
                         .ToList())
            {
                settings.Remove(stale);
                changed.Add(stale);
            }
        }

        foreach (var (key, value) in requested.OrderBy(kv => kv.Key, StringComparer.Ordinal))
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(key);
            ArgumentNullException.ThrowIfNull(value);
            if (settings.TryGetValue(key, out var existing) && string.Equals(existing, value, StringComparison.Ordinal))
            {
                continue;
            }
            settings[key] = value;
            changed.Add(key);
        }

        return (settings, changed);
    }

    /// <summary>
    /// Task 255: true when <paramref name="settingName"/> binds into the .NET configuration list
    /// <paramref name="listKey"/> — the bare key or any child of it (<c>{listKey}__*</c>). Case-insensitive and with
    /// <c>:</c> read as <c>__</c>, because that is how .NET configuration (the BFF) binds an app setting; the list
    /// binder adds EVERY child, numeric or not.
    /// </summary>
    internal static bool IsUnderListKey(string settingName, string listKey)
    {
        var name = settingName.Replace(":", "__", StringComparison.Ordinal);
        var key = listKey.Replace(":", "__", StringComparison.Ordinal);
        return string.Equals(name, key, StringComparison.OrdinalIgnoreCase)
            || name.StartsWith(key + "__", StringComparison.OrdinalIgnoreCase);
    }

    private static AppServiceConfigurationDictionary ToDictionary(IReadOnlyDictionary<string, string> settings)
    {
        var update = new AppServiceConfigurationDictionary();
        foreach (var (key, value) in settings)
        {
            update.Properties[key] = value;
        }
        return update;
    }

    // Setting NAMES and counts only — values include Key Vault references and endpoints and are never logged.
    private void LogSlot(AppServiceSettingsWriteRequest request, string slot, IReadOnlyList<string> changedNames)
        => _logger.LogInformation(
            "H4b app settings merged: appService={AppService} slot={Slot} requested={RequestedCount} changed={ChangedCount} changedNames={ChangedNames}",
            request.AppServiceName, slot, request.Settings.Count, changedNames.Count, string.Join(",", changedNames));
}
