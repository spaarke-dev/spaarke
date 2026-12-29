namespace Sprk.Bff.Api.Services.SystemAlerts;

/// <summary>Configuration of <see cref="SystemAlertService"/> (section <c>SystemAlerts</c>).</summary>
public sealed class SystemAlertOptions
{
    /// <summary>Configuration section name.</summary>
    public const string SectionName = "SystemAlerts";

    /// <summary>
    /// Whether alerts are written on this environment (FR-20). Default false: when off, a call reads and writes nothing. Turned on per
    /// environment, after its <c>sprk_systemalert</c> table exists.
    /// </summary>
    public bool Enabled { get; set; }

    /// <summary>
    /// The id of the Dataverse team whose members get the bell, and the e-mail of a Critical alert (FR-13, FR-25). The
    /// team only names people and grants nothing; its rules are those of a notice group (<c>scripts/Test-NoticeGroups.ps1</c>). Without it the rows are written and nobody is told.
    /// </summary>
    public Guid? AdministratorTeamId { get; set; }
}
