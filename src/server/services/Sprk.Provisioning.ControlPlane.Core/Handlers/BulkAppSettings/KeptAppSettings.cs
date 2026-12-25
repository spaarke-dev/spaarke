namespace Sprk.Provisioning.ControlPlane.Handlers.BulkAppSettings;

/// <summary>
/// An upgrade keeps the existing app settings (#4645): which names of the run's first read
/// (H2a records them) production no longer holds. One rule for H2a, which stops before and
/// after its redeploy, and for H13, which checks the end of the run. Names only.
/// </summary>
/// <remarks>
/// Component justification (CLAUDE.md section 11): <i>Existing:</i> none compares names with the run's first read. <i>Extension:</i>
/// it reuses <see cref="ArmAppServiceSettingsWriter.IsUnderListKey"/>, the rule H4b's own removal uses. <i>Cost of doing nothing:</i>
/// H2a and H13 would each carry the rule, and could disagree about what H4b removes on purpose.
/// </remarks>
internal static class KeptAppSettings
{
    /// <summary>
    /// The <paramref name="recorded"/> names <paramref name="present"/> lacks, except those in a list H4b wrote whole in this run
    /// (<paramref name="rewrittenLists"/>; none before H4b has run). Empty when nothing was recorded.
    /// </summary>
    internal static IReadOnlyList<string> Missing(
        IEnumerable<string>? recorded, IEnumerable<string> present, IReadOnlyList<string>? rewrittenLists = null)
    {
        var held = present.ToHashSet(StringComparer.OrdinalIgnoreCase);
        return [.. (recorded ?? []).Where(name => !held.Contains(name)
            && !(rewrittenLists ?? []).Any(list => ArmAppServiceSettingsWriter.IsUnderListKey(name, list)))];
    }

    /// <summary>What to do about them, for the run's error.</summary>
    internal static string MissingDiagnostic(string appServiceName, IReadOnlyList<string> missing)
        => $"App Service '{appServiceName}' (production) no longer holds {missing.Count} app setting(s) it held when this run first " +
           $"read them: {string.Join(", ", missing)}. Their values cannot be read any more. An administrator sets each one again, or " +
           "with an empty value when it is no longer used; then clear the quarantine and resume this run.";
}
