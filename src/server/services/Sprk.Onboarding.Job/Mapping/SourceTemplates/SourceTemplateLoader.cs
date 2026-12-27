using Spaarke.Dataverse.Bulk;
using Sprk.Onboarding.Job.Mapping.Versioning;

namespace Sprk.Onboarding.Job.Mapping.SourceTemplates;

/// <summary>What a customer of a known source system starts from (spec FR-12): a definition and the files beside it.</summary>
/// <param name="SourceSystem">The code of the source system, which is the template's folder.</param>
/// <param name="Files">The files as they stand, ready to be saved as a customer's first version.</param>
/// <param name="Mapping">The definition, or why it does not load.</param>
public sealed record SourceTemplate(string SourceSystem, MappingFiles Files, MappingLoadResult Mapping);

/// <summary>
/// Reads the source templates that ship with the job: <c>SourceTemplates/{sourceSystem}/mapping.yaml</c>, through the same loader as a
/// customer's definition, and every other YAML file of the folder by its path in it (<c>docket-crosswalk.yaml</c>). It only reads: a
/// template changes by a pull request.
/// </summary>
/// <param name="loader">Reads the definition.</param>
/// <param name="folder">The folder that holds the templates.</param>
public sealed class SourceTemplateLoader(MappingDefinitionLoader loader, string folder)
{
    /// <summary>The templates' folder beside the job.</summary>
    public const string FolderName = "SourceTemplates";

    private const string DefinitionFile = "mapping.yaml";

    /// <summary>The template of <paramref name="sourceSystem"/>, or null when there is none.</summary>
    public async Task<SourceTemplate?> LoadAsync(string sourceSystem, CancellationToken ct = default)
    {
        // A code holds no separator and no dot, so it names a folder in this one and nowhere else.
        if (SourceKey.ValidateSourceSystem(sourceSystem) is not null || Path.Combine(folder, sourceSystem) is var root && !File.Exists(Path.Combine(root, DefinitionFile)))
        {
            return null;
        }

        var companions = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var file in Directory.EnumerateFiles(root, "*.yaml", SearchOption.AllDirectories))
        {
            companions.Add(Path.GetRelativePath(root, file).Replace('\\', '/'), await File.ReadAllTextAsync(file, ct).ConfigureAwait(false));
        }

        companions.Remove(DefinitionFile, out var definition);
        return new SourceTemplate(sourceSystem, new MappingFiles(definition!, companions), loader.Load(definition!));
    }
}
