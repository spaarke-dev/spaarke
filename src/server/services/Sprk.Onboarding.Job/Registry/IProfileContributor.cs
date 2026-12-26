using System.Text.Json.Nodes;

namespace Sprk.Onboarding.Job.Registry;

/// <summary>
/// One contributor to the profile stage, which describes a batch's raw rows before anything is mapped. It reads the rows as a stream from
/// the staging store and gives one section of the profile report.
/// </summary>
public interface IProfileContributor
{
    /// <summary>The name of the contributor's section in the report.</summary>
    string SectionName { get; }

    /// <summary>Profiles the raw rows of the batch <paramref name="batchId"/> and returns the section's content.</summary>
    Task<JsonObject> ProfileAsync(Guid batchId, CancellationToken ct);
}

/// <summary>The contributors to the profile stage, by section name.</summary>
public sealed class ProfileContributorRegistry(IEnumerable<IProfileContributor> contributors)
    : NamedRegistry<IProfileContributor>("profile contributor", contributors, contributor => contributor.SectionName);
