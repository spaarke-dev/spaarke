using System.Reflection;
using System.Text.RegularExpressions;
using Spaarke.Dataverse.Bulk;

namespace Sprk.Onboarding.Job.Stages.Load;

/// <summary>
/// The release of the checks a load runs under (<see cref="BulkWriteRequest.ChecksVersion"/>): the commit this job was built from, which
/// holds every rule of the invariant registry and the writer. The build puts it in the assembly's informational version; the image build is
/// given it by its workflow (enforced by <c>OnboardingJobImageContextGuardTests</c>).
/// </summary>
/// <remarks>Component justification (CLAUDE.md section 11): Existing: nothing in the job names its own release. Extension: the writer is shared
/// and cannot know whose build it runs in. Cost of doing nothing: a row that was refused under an old rule stays refused under a new
/// one.</remarks>
internal static partial class ChecksVersion
{
    /// <summary>The commit of this job.</summary>
    /// <exception cref="StageRefusedException"><see cref="StageCodes.ChecksVersionUnknown"/>: the build names no commit.</exception>
    public static string OfThisJob() =>
        Of(typeof(ChecksVersion).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion);

    /// <summary>The commit in <paramref name="informationalVersion"/>: the whole SHA-1 at the end of its build metadata.</summary>
    /// <exception cref="StageRefusedException"><see cref="StageCodes.ChecksVersionUnknown"/>: there is none.</exception>
    internal static string Of(string? informationalVersion) =>
        Commit().Match(informationalVersion ?? string.Empty) is { Success: true } match
            ? match.Groups["commit"].Value
            : throw new StageRefusedException(StageCodes.ChecksVersionUnknown);

    [GeneratedRegex(@"\+(?:[^+]*\.)?(?<commit>[0-9a-f]{40})\z", RegexOptions.CultureInvariant)]
    private static partial Regex Commit();
}
