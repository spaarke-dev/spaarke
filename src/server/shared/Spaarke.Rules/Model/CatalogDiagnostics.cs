namespace Spaarke.Rules.Model;

/// <summary>How serious a <see cref="ContentDiagnostic"/> is. Any <see cref="Error"/> means the file did not load.</summary>
public enum ContentSeverity
{
    /// <summary>The content is wrong; the loader returns no document.</summary>
    Error = 0,

    /// <summary>The content loads, but a reviewer should look.</summary>
    Warning = 1,
}

/// <summary>
/// One finding from loading a content file (catalog, signal map, parameter set): what is wrong, where, and the content code
/// involved. Content files are data that people author, so a loader reports every problem it can find in one pass instead of
/// throwing on the first (spec FR-06, design 6.7).
/// </summary>
/// <remarks>
/// <para>This is the shared seam of the three loaders of task 102 (<c>Content*</c> types in <c>Model/Catalog*.cs</c>). Task 101
/// (rule body) and task 105 (validator) may adopt it as their diagnostic type or map to their own; nothing here is specific to
/// one content kind.</para>
/// </remarks>
/// <param name="Severity">Error or warning.</param>
/// <param name="Id">Stable diagnostic id (for example <c>CATALOG-DUPLICATE-CODE</c>). Tests and tools match on it, never on the message.</param>
/// <param name="Message">Human-readable text. Not a contract.</param>
/// <param name="Source">Caller-supplied name of the file or stream the content came from (may be empty).</param>
/// <param name="Pointer">RFC 6901 JSON Pointer to the offending value in that file (<c>/actionTypes/3/code</c>; empty is the whole document).</param>
/// <param name="Code">The content code the finding is about (an Action type code, a Task type code, an entry id), or null.</param>
public sealed record ContentDiagnostic(
    ContentSeverity Severity,
    string Id,
    string Message,
    string Source,
    string Pointer,
    string? Code = null)
{
    /// <summary><c>source#pointer</c>: where the finding is. The source part is omitted when the caller gave no name.</summary>
    public string Location => Source.Length == 0 ? "#" + Pointer : Source + "#" + Pointer;

    /// <inheritdoc />
    public override string ToString() => Location + " [" + Id + "] " + Message;
}

/// <summary>The outcome of loading one content file: the document, or no document and the reasons.</summary>
/// <typeparam name="T">The loaded document type.</typeparam>
public sealed class ContentLoadResult<T>
    where T : class
{
    internal ContentLoadResult(T? value, IReadOnlyList<ContentDiagnostic> diagnostics)
    {
        Value = value;
        Diagnostics = diagnostics;
    }

    /// <summary>The document. Null whenever any diagnostic is an <see cref="ContentSeverity.Error"/>: a file with errors does not load.</summary>
    public T? Value { get; }

    /// <summary>Every finding, in the order found (document order, then cross-checks).</summary>
    public IReadOnlyList<ContentDiagnostic> Diagnostics { get; }

    /// <summary>True when the document loaded (there may still be warnings).</summary>
    public bool Succeeded => Value is not null;

    /// <summary>The error findings only.</summary>
    public IEnumerable<ContentDiagnostic> Errors => Diagnostics.Where(d => d.Severity == ContentSeverity.Error);
}
