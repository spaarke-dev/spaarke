using System.Globalization;
using Microsoft.Extensions.Options;

namespace Sprk.Bff.Api.Services.Rules.Sweeps.RenewalCheck;

/// <summary>What the daily renewal check does; the values of <c>sprk_mode</c>.</summary>
internal enum RenewalCheckMode
{
    /// <summary>Nothing: a tick returns at once and reads nothing.</summary>
    Off = 100000000,

    /// <summary>Compares and records; writes only <c>sprk_renewalcheck</c>.</summary>
    ReportOnly = 100000001,

    /// <summary>With <c>Rules:IpRenewals:Enabled</c> it also keeps one Task for each right that lists what to check (task 405m), and starts the evaluations
    /// of periods that are missing (task 405o). Without it, <see cref="ReportOnly"/>.</summary>
    Raise = 100000002,
}

/// <summary>spaarke-rules-engine-r1 task 405l: the settings of the daily renewal check. Ships off (ADR-018).</summary>
internal sealed class RenewalCheckOptions
{
    public const string SectionName = "Rules:RenewalCheck";

    internal const string TimeFormat = "HH:mm";

    /// <summary><c>Off</c> (the default), <c>ReportOnly</c> or <c>Raise</c>.</summary>
    public string Mode { get; set; } = nameof(RenewalCheckMode.Off);

    /// <summary>The time of day, UTC and as <c>HH:mm</c>, from which the first tick starts the day's pass.</summary>
    public string DailyStartUtc { get; set; } = "02:00";

    /// <summary>Above this many engine Tasks with no seal, one alert stands for them.</summary>
    public int MissingSealAlertThreshold { get; set; } = 20;

    /// <summary>The most evaluations one tick starts, 1 to <see cref="MaxStarts"/>; the others wait for the next tick.</summary>
    public int MaxStartsPerTick { get; set; } = MaxStarts;

    internal const int MaxStarts = 200;

    /// <summary>The mode as validated. One of the three names in any case, never a number.</summary>
    internal static RenewalCheckMode? ModeOf(string? mode) =>
        Enum.GetNames<RenewalCheckMode>().FirstOrDefault(n => string.Equals(n, mode, StringComparison.OrdinalIgnoreCase)) is { } name
            ? Enum.Parse<RenewalCheckMode>(name)
            : null;

    internal static TimeOnly? DailyStartOf(string? time) =>
        TimeOnly.TryParseExact(time, TimeFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var start) ? start : null;
}

/// <summary>The startup check of the settings (ADR-018). The mode is always checked; the others only when the check runs.</summary>
internal sealed class RenewalCheckOptionsValidator : IValidateOptions<RenewalCheckOptions>
{
    public ValidateOptionsResult Validate(string? name, RenewalCheckOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var mode = RenewalCheckOptions.ModeOf(options.Mode);
        if (mode is null)
        {
            return ValidateOptionsResult.Fail(
                $"{RenewalCheckOptions.SectionName}:{nameof(options.Mode)} must be {string.Join(", ", Enum.GetNames<RenewalCheckMode>())}.");
        }

        if (mode == RenewalCheckMode.Off)
            return ValidateOptionsResult.Success;

        var failures = new List<string>();
        if (RenewalCheckOptions.DailyStartOf(options.DailyStartUtc) is null)
            failures.Add($"{RenewalCheckOptions.SectionName}:{nameof(options.DailyStartUtc)} must be a time of day as {RenewalCheckOptions.TimeFormat} (UTC).");
        if (options.MissingSealAlertThreshold < 0)
            failures.Add($"{RenewalCheckOptions.SectionName}:{nameof(options.MissingSealAlertThreshold)} must be 0 or more.");
        if (options.MaxStartsPerTick is < 1 or > RenewalCheckOptions.MaxStarts)
            failures.Add($"{RenewalCheckOptions.SectionName}:{nameof(options.MaxStartsPerTick)} must be 1 to {RenewalCheckOptions.MaxStarts}.");
        return failures.Count > 0 ? ValidateOptionsResult.Fail(failures) : ValidateOptionsResult.Success;
    }
}
