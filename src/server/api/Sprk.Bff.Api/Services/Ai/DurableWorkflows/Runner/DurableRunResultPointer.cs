using Sprk.Bff.Api.Services.Ai.PublicContracts;

namespace Sprk.Bff.Api.Services.Ai.DurableWorkflows.Runner;

/// <summary>
/// What a workflow run keeps of a step's result: where it is, never what it is (ADR-015). Two kinds, a closed list, each with its one form:
/// <list type="bullet">
/// <item><see cref="RecordKind"/>: the id of a record. An id is a pointer, not a right: a later step that follows it checks first that the
/// record belongs to this run.</item>
/// <item><see cref="FileKind"/>: a file of this run, <c>durable-runs/{runId:N}/{name}</c>, where the name is the step's own name or an id the
/// server made, with or without <c>.json</c>.</item>
/// </list>
/// The whole reference is compared with the forms the server writes, so nothing else (another run's path, a relative part, an escape, a query,
/// a file name) is accepted in any spelling.
/// </summary>
public static class DurableRunResultPointer
{
    /// <summary>A record, by its id (<c>D</c> format).</summary>
    public const string RecordKind = "record";

    /// <summary>A file of this run, by its path.</summary>
    public const string FileKind = "file";

    /// <summary>The longest reference stored.</summary>
    public const int MaxLength = 160;

    private const string FileExtension = ".json";

    /// <summary>The folder of run <paramref name="runId"/>'s files.</summary>
    public static string FolderOf(Guid runId) => $"durable-runs/{runId:N}/";

    /// <summary>
    /// Whether <paramref name="result"/> may be stored as the result of <paramref name="step"/> of run <paramref name="runId"/>. An id of one of
    /// the run's documents is no file name.
    /// </summary>
    public static bool Accepts(Guid runId, string step, StepResultReference result, IReadOnlyList<Guid> documentIds)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(documentIds);
        if (result.Reference is not { Length: > 0 and <= MaxLength } reference)
        {
            return false;
        }

        switch (result.Kind)
        {
            case RecordKind:
                return Guid.TryParse(reference, out var record) && record != Guid.Empty && reference == record.ToString("D");

            case FileKind:
                var folder = FolderOf(runId);
                if (!reference.StartsWith(folder, StringComparison.Ordinal))
                {
                    return false;
                }

                var name = reference[folder.Length..];
                if (name.EndsWith(FileExtension, StringComparison.Ordinal))
                {
                    name = name[..^FileExtension.Length];
                }

                return (RunArgumentNames.IsWellFormed(step) && !step.Contains("..", StringComparison.Ordinal) && name == step)
                    || (Guid.TryParse(name, out var id) && id != Guid.Empty && !documentIds.Contains(id)
                        && (name == id.ToString("N") || name == id.ToString("D")));

            default:
                return false;
        }
    }
}

/// <summary>A step's result is not a reference a run may store. It names nothing of the value.</summary>
public sealed class DurableRunResultRefusedException() : Exception("The step's result is not a reference a run may store.");
