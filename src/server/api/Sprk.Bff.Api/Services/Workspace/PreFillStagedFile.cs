using System.Runtime.InteropServices;
using Sprk.Bff.Api.Services.Ai;

namespace Sprk.Bff.Api.Services.Workspace;

/// <summary>
/// A file already held in memory, given to the pre-fill services without a request: the input of
/// <see cref="MatterPreFillService.AnalyzeStagedFilesAsync"/> and
/// <see cref="ProjectPreFillService.AnalyzeStagedFilesAsync"/>. The Console routes adapt their
/// <see cref="IFormFile"/> uploads to this shape; the Copilot pre-fill job (mcp-r3 task 023) builds it
/// from the caller's staged draft. <see cref="IFormFile"/> cannot be built outside a request without a fake.
/// </summary>
/// <param name="FileName">The file name as uploaded; its extension selects the text extractor.</param>
/// <param name="ContentType">The declared MIME type; empty when the client sent none.</param>
/// <param name="Content">The file bytes.</param>
public sealed record PreFillStagedFile(string FileName, string ContentType, ReadOnlyMemory<byte> Content)
{
    /// <summary>Largest file the pre-fill accepts (10 MB).</summary>
    public const long MaxFileSizeBytes = 10 * 1024 * 1024;

    // Supported types for pre-fill. .eml (message/rfc822): email-communication-intelligence-r2 task 064
    // (E1c) — an archived email hands off as a raw .eml; the text extractor parses it natively.
    private static readonly HashSet<string> AllowedExtensions =
        new(StringComparer.OrdinalIgnoreCase) { ".pdf", ".docx", ".xlsx", ".eml" };

    private static readonly HashSet<string> AllowedContentTypes =
        new(StringComparer.OrdinalIgnoreCase)
        {
            "application/pdf",
            "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
            "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
            "message/rfc822"
        };

    /// <summary>
    /// Checks each staged file against the per-file pre-fill rules the Console routes apply
    /// (<see cref="MatterPreFillService.ValidateFiles"/>): not empty, at most 10 MB, extension
    /// <c>.pdf .docx .xlsx .eml</c>, and a declared content type (when one is given) on the allow-list.
    /// </summary>
    /// <remarks>
    /// Per file only. Rules about the whole set — at least one file (the Console routes), at most five
    /// files and 30 MB in total (Copilot, FR-02) — belong to the caller, so an empty list has no problems.
    /// The messages name the file and are for the caller to map or show, never to log (ADR-015).
    /// </remarks>
    /// <returns>One entry per refusal, in file order; empty when every file is accepted.</returns>
    public static IReadOnlyList<PreFillFileProblem> ValidateStagedFiles(IReadOnlyList<PreFillStagedFile> files)
    {
        ArgumentNullException.ThrowIfNull(files);

        var problems = new List<PreFillFileProblem>();
        for (var i = 0; i < files.Count; i++)
        {
            var file = files[i];
            CheckFile(i, file.FileName ?? string.Empty, file.Content.Length, file.ContentType, problems);
        }

        return problems;
    }

    /// <summary>
    /// True when there are files and the extractor reads none of their types. Every accepted type is one the extractor reads when it is
    /// on, so for checked files this means text extraction is off (<c>DocumentIntelligence:Enabled=false</c> registers
    /// <see cref="NullTextExtractor"/>, which supports nothing) or those types are disabled: a configuration gap, not an unreadable file.
    /// </summary>
    internal static bool NoneSupportedBy(ITextExtractor extractor, IReadOnlyList<PreFillStagedFile> files) =>
        files.Count > 0
        && files.All(f => !extractor.IsSupported(Path.GetExtension(Path.GetFileName(f.FileName ?? string.Empty)).ToLowerInvariant()));

    /// <summary>
    /// The Console routes' check (<c>ValidateFiles</c> on both pre-fill services): at least one file, then the
    /// per-file rule shared with <see cref="ValidateStagedFiles"/>. Messages are the routes' existing 400 text.
    /// </summary>
    internal static List<string> ValidateFormFiles(IFormFileCollection files)
    {
        var errors = new List<string>();

        if (files == null || files.Count == 0)
        {
            errors.Add("At least one file must be uploaded.");
            return errors;
        }

        errors.AddRange(CollectFormProblems(files).Select(p => p.Message));
        return errors;
    }

    /// <summary>
    /// What the Console routes log when <see cref="ValidateFormFiles"/> refuses an upload: the kinds of refusal
    /// (<c>no_files</c>, <c>empty</c>, <c>too_large</c>, <c>unsupported_type</c>, <c>unsupported_content_type</c>),
    /// distinct and comma-joined, never the messages. The messages embed the uploaded file name, which ADR-015
    /// keeps out of logs; the 400 body still carries them.
    /// </summary>
    internal static string DescribeFormRefusalKinds(IFormFileCollection? files)
    {
        if (files == null || files.Count == 0)
        {
            return "no_files";
        }

        return string.Join(",", CollectFormProblems(files).Select(p => RefusalKind(p.Refusal)).Distinct());
    }

    private static List<PreFillFileProblem> CollectFormProblems(IFormFileCollection files)
    {
        var problems = new List<PreFillFileProblem>();
        for (var i = 0; i < files.Count; i++)
        {
            var file = files[i];
            CheckFile(i, file.FileName, file.Length, file.ContentType, problems);
        }

        return problems;
    }

    private static string RefusalKind(PreFillFileRefusal refusal) => refusal switch
    {
        PreFillFileRefusal.Empty => "empty",
        PreFillFileRefusal.TooLarge => "too_large",
        PreFillFileRefusal.TypeNotAllowed => "unsupported_type",
        PreFillFileRefusal.ContentTypeNotAllowed => "unsupported_content_type",
        _ => "unknown"
    };

    /// <summary>
    /// Reads the request's uploads into memory, in order, so the Console routes can delegate to the
    /// staged-files entry point.
    /// </summary>
    internal static async Task<IReadOnlyList<PreFillStagedFile>> FromFormFilesAsync(
        IFormFileCollection files,
        CancellationToken cancellationToken)
    {
        var staged = new List<PreFillStagedFile>(files.Count);
        foreach (var file in files)
        {
            using var buffer = new MemoryStream(file.Length > 0 && file.Length <= int.MaxValue ? (int)file.Length : 0);
            using (var source = file.OpenReadStream())
            {
                await source.CopyToAsync(buffer, cancellationToken).ConfigureAwait(false);
            }

            // IFormFile.ContentType reads Headers, which a FormFile built without headers does not have.
            // Analysis never reads the content type (the extension selects the extractor).
            staged.Add(new PreFillStagedFile(
                file.FileName,
                file.Headers is null ? string.Empty : file.ContentType ?? string.Empty,
                new ReadOnlyMemory<byte>(buffer.GetBuffer(), 0, (int)buffer.Length)));
        }

        return staged;
    }

    /// <summary>Opens a read-only stream over <see cref="Content"/> without copying it.</summary>
    internal Stream OpenReadStream() =>
        MemoryMarshal.TryGetArray(Content, out var segment) && segment.Array is not null
            ? new MemoryStream(segment.Array, segment.Offset, segment.Count, writable: false)
            : new MemoryStream(Content.ToArray(), writable: false);

    private static void CheckFile(int index, string fileName, long length, string? contentType, List<PreFillFileProblem> problems)
    {
        if (length == 0)
        {
            problems.Add(new PreFillFileProblem(index, PreFillFileRefusal.Empty, $"File '{fileName}' is empty."));
            return;
        }

        if (length > MaxFileSizeBytes)
        {
            problems.Add(new PreFillFileProblem(index, PreFillFileRefusal.TooLarge,
                $"File '{fileName}' exceeds the maximum allowed size of 10 MB " +
                $"({length / 1024 / 1024:F1} MB uploaded)."));
        }

        var extension = Path.GetExtension(fileName)?.ToLowerInvariant() ?? string.Empty;
        if (!AllowedExtensions.Contains(extension))
        {
            problems.Add(new PreFillFileProblem(index, PreFillFileRefusal.TypeNotAllowed,
                $"File '{fileName}' has unsupported type '{extension}'. " +
                "Only PDF, DOCX, XLSX, and EML files are accepted."));
            return;
        }

        // Also validate by Content-Type header (defence-in-depth)
        if (!string.IsNullOrEmpty(contentType) && !AllowedContentTypes.Contains(contentType))
        {
            problems.Add(new PreFillFileProblem(index, PreFillFileRefusal.ContentTypeNotAllowed,
                $"File '{fileName}' has unsupported Content-Type '{contentType}'."));
        }
    }
}

/// <summary>Why <see cref="PreFillStagedFile.ValidateStagedFiles"/> refused a file.</summary>
public enum PreFillFileRefusal
{
    /// <summary>The file has no bytes.</summary>
    Empty,

    /// <summary>The file is larger than <see cref="PreFillStagedFile.MaxFileSizeBytes"/>.</summary>
    TooLarge,

    /// <summary>The extension is not <c>.pdf .docx .xlsx .eml</c>.</summary>
    TypeNotAllowed,

    /// <summary>The declared content type is not on the allow-list.</summary>
    ContentTypeNotAllowed,
}

/// <summary>One refusal from <see cref="PreFillStagedFile.ValidateStagedFiles"/>.</summary>
/// <param name="Index">Position of the file in the list checked.</param>
/// <param name="Refusal">The rule the file broke; callers map it to their own reason codes.</param>
/// <param name="Message">The Console routes' message for the same refusal; it names the file.</param>
public sealed record PreFillFileProblem(int Index, PreFillFileRefusal Refusal, string Message);
