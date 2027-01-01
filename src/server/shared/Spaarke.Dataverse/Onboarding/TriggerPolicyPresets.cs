namespace Spaarke.Dataverse.Onboarding;

/// <summary>
/// The two starting points for a batch's trigger policy (trigger-policy note §3, D-ON-23): "initial-import" and "delta". Each returns
/// a full, expanded policy over every table of the catalog, never a preset reference, so the stored JSON and its hash state every rule.
/// The customer edits from a preset; the edited document is validated like any other (<see cref="TriggerPolicyValidator"/>).
/// </summary>
public static class TriggerPolicyPresets
{
    /// <summary>The name of the "initial-import" preset.</summary>
    public const string InitialImportName = "initial-import";

    /// <summary>The name of the "delta" preset.</summary>
    public const string DeltaName = "delta";

    /// <summary>The live rule of the "initial-import" preset.</summary>
    public const string ActiveFromCutoffRule = "active-from-cutoff";

    /// <summary>The Don't Monitor rule of the "initial-import" preset.</summary>
    public const string InactiveStatusRule = "inactive-status";

    /// <summary>The live rule of the "delta" preset.</summary>
    public const string EveryRowRule = "every-row";

    /// <summary>
    /// "Initial import": per table, from the catalog's <see cref="TriggerPolicyPresetDefaults"/>, rows with an inactive status are
    /// stamped Don't Monitor (rule <see cref="InactiveStatusRule"/>) on the tables whose rows take the stamp
    /// (<see cref="Bulk.LandingColumns.MonitoringStampTables"/>); rows with an active status dated on or after
    /// <paramref name="recordCutoff"/> on the record date column are live (rule <see cref="ActiveFromCutoffRule"/>); every other
    /// row is baselined; open future Do-lane items stay live. The live rule needs both active codes and a record date column: a table
    /// with no defaults, or with only one of the two, gets no live rule, so its rows are baselined (history never floods worklists,
    /// D-ON-17; inactive records never go live).
    /// </summary>
    /// <param name="recordCutoff">The record cutoff: an absolute date on the record (not the docket build's cutover instant).</param>
    /// <param name="catalog">The job's table descriptors.</param>
    /// <exception cref="TriggerPolicyException">The catalog's defaults do not fit its own columns (e.g. a record date column that is not a date column).</exception>
    public static ImportTriggerPolicy InitialImport(DateOnly recordCutoff, ITriggerPolicyColumnCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(catalog);

        return Build(catalog, table =>
        {
            if (catalog.PresetDefaults(table) is not { } defaults)
            {
                return new TriggerPolicyTable([], [], OpenFutureDoLaneLive: true);
            }

            // The live rule needs BOTH: without the date every active historical row would be live, without the status every
            // recent inactive row would be. Neither is "active from the cutoff", so the table then gets no live rule.
            TriggerPolicyRule[] liveWhen = defaults.ActiveStatusCodes.Count > 0 && defaults.RecordDateColumn is { } dateColumn
                ? [new TriggerPolicyRule(ActiveFromCutoffRule,
                    [
                        new TriggerPolicyPredicate(TriggerPolicyPredicateKind.StatusIn, null, [.. defaults.ActiveStatusCodes], null),
                        new TriggerPolicyPredicate(TriggerPolicyPredicateKind.DateOnOrAfter, dateColumn, [], recordCutoff),
                    ])]
                : [];
            TriggerPolicyRule[] dontMonitorWhen = defaults.InactiveStatusCodes.Count == 0 || !Bulk.LandingColumns.MonitoringStampTables.Contains(table)
                ? []
                : [new TriggerPolicyRule(InactiveStatusRule,
                    [new TriggerPolicyPredicate(TriggerPolicyPredicateKind.StatusIn, null, [.. defaults.InactiveStatusCodes], null)])];

            return new TriggerPolicyTable(liveWhen, dontMonitorWhen, OpenFutureDoLaneLive: true);
        });
    }

    /// <summary>
    /// "Delta": every row of every table is live (rule <see cref="EveryRowRule"/>, an empty conjunction) and nothing is stamped
    /// Don't Monitor (today's D-240 "On").
    /// </summary>
    /// <param name="catalog">The job's table descriptors.</param>
    public static ImportTriggerPolicy Delta(ITriggerPolicyColumnCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        return Build(catalog, _ => new TriggerPolicyTable([new TriggerPolicyRule(EveryRowRule, [])], [], OpenFutureDoLaneLive: true));
    }

    /// <summary>
    /// Expands <paramref name="entryOf"/> over every table of the catalog, then validates the canonical result against the same
    /// catalog, so a preset is held to exactly the rules a stored policy is.
    /// </summary>
    private static ImportTriggerPolicy Build(ITriggerPolicyColumnCatalog catalog, Func<string, TriggerPolicyTable> entryOf)
    {
        var tables = catalog.Tables.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        var columns = new TriggerPolicyColumns(tables.Select(table =>
            new KeyValuePair<string, IReadOnlyDictionary<string, TriggerPolicyColumnKind>>(
                table, catalog.ColumnsOf(table) ?? new Dictionary<string, TriggerPolicyColumnKind>())));
        var draft = new ImportTriggerPolicy(columns, tables.Select(table => new KeyValuePair<string, TriggerPolicyTable>(table, entryOf(table))));

        var result = TriggerPolicyValidator.Validate(draft.ToCanonicalJson(), catalog);
        return result.Policy ?? throw new TriggerPolicyException(result.Errors);
    }
}
