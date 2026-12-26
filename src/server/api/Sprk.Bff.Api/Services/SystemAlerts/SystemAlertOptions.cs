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
}
