namespace Spaarke.Rules.Data;

/// <summary>What is read of a run of the family wizard (task 414c): by which column it is found, its family and its status. A test holds the names to the BFF's writer.</summary>
/// <remarks>
/// <b>Component justification (CLAUDE.md section 11).</b> Existing: the constants of the BFF's <c>IpWizardRunWriter</c>. Extension: this library may not reference the
/// BFF. Cost of doing nothing: the run could not name the columns it has to prove.
/// </remarks>
internal static class IpWizardRunColumns
{
    internal const string Table = "sprk_ipwizardrun";

    /// <summary>The run's id as text, the column a run is found by. It is not the row's own id.</summary>
    internal const string RunIdColumn = "sprk_runid";

    /// <summary>The family the run is about.</summary>
    internal const string FamilyColumn = "sprk_regardingipfamily";

    /// <summary>How far the run came.</summary>
    internal const string StatusColumn = "sprk_status";
}
