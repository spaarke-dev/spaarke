using System.Text.RegularExpressions;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarkeai-word-add-in-r1 task 168 (owner 2026-12-24): no log template of the Office save path has a file-name placeholder.
/// Legal file names carry client and matter names, and these logs go to shared telemetry (the #4249 rule for the upload body).
/// Log the document, drive or item id and <c>UploadSessionManager.ExtensionOf</c> instead.
/// </summary>
/// <remarks>
/// <para><b>Scope.</b> <c>Services/Office</c>, <c>Workers/Office</c>, <c>Api/Office</c> and the shared helpers a save calls
/// directly (<c>ContentDedupDetector</c>, <c>AttachmentFilterService</c>, <c>EmailToEmlConverter</c>,
/// <c>PostUploadIndexingEnqueuer</c>), all at zero. The text-extraction and indexing code every upload shares still logs file
/// names; it is outside this scope, not baselined.</para>
/// <para>A bare <c>{Name}</c> (To Do, quick-created Matter) and an email's <c>{Subject}</c> carry the same names, so they are
/// refused too.</para>
/// <para><b>Crude by design</b> (<see cref="SourceScan"/>): a structured placeholder starts with a capital (<c>{FileName}</c>);
/// an interpolation hole (<c>{fileName}</c>, <c>{attachment.FileName}</c>) builds user-facing text and is not matched. Values
/// logged under another name are covered by <c>OfficeSaveLogsCarryNoFileNameTests</c>.</para>
/// <para><b>Enforced by:</b> this class. MAINTAIN-class structural fitness function (<c>tests/CLAUDE.md</c>).</para>
/// </remarks>
public sealed class OfficeLogFileNameGuardTests
{
    private static readonly string BffRoot = Path.Combine(SourceScan.RepoRoot, "src", "server", "api", "Sprk.Bff.Api");

    private static readonly string[] Folders = ["Services/Office", "Workers/Office", "Api/Office"];

    private static readonly string[] Files =
        [
            "Services/Documents/ContentDedupDetector.cs", "Services/Email/AttachmentFilterService.cs",
            "Services/Email/EmailToEmlConverter.cs", "Services/Ai/PostUploadIndexingEnqueuer.cs",
        ];

    private static readonly Regex FileNamePlaceholder = new(
        @"\{[@$]?(?!(?:Has|Is)[A-Z])(?:(?:[A-Z]\w*)?(?:FileName|AttachmentName|DocumentName|SelectedName|FilePath)s?|Names?|Subject)(?:[,:][^}]*)?\}",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static string FullPath(string relative) => Path.Combine(BffRoot, relative.Replace('/', Path.DirectorySeparatorChar));

    private static List<string> ScannedFiles() =>
        Folders.SelectMany(f => Directory.EnumerateFiles(FullPath(f), "*.cs", SearchOption.AllDirectories))
            .Concat(Files.Select(FullPath))
            .ToList();

    [Fact(DisplayName = "No Office save log template has a file-name placeholder")]
    public void RealTree_NoFileNamePlaceholder()
    {
        var violations = ScannedFiles()
            .SelectMany(file => UacPiiLogTemplateGuardTests.Violations(File.ReadAllLines(file), FileNamePlaceholder)
                .Select(line => $"{Path.GetRelativePath(SourceScan.RepoRoot, file)}:{line}"))
            .ToList();

        Assert.True(violations.Count == 0,
            "File names carry client and matter names: log the document, drive or item id and UploadSessionManager.ExtensionOf(name) "
            + "instead: " + string.Join(", ", violations));
    }

    [Fact(DisplayName = "The scan sees the Office save code")]
    public void RealTree_ScanSeesTheSave()
    {
        var text = string.Join("\n", ScannedFiles().Select(File.ReadAllText));

        foreach (var type in new[] { "class OfficeStorageUploader", "class OfficeService", "class UploadFinalizationWorker", "class OfficeEndpoints", "class ContentDedupDetector" })
            Assert.Contains(type, text, StringComparison.Ordinal);
    }

    [Theory(DisplayName = "Control (must fire): a file-name placeholder")]
    [InlineData("\"SPE upload failed for {FileName}\"")]
    [InlineData("\"Failed to process attachment '{AttachmentName}' for document {DocumentId}\"")]
    [InlineData("\"stored {OriginalFileName,20}\"")]
    [InlineData("\"at {FilePath:l}\"")]
    [InlineData("\"named {DocumentName}\"")]
    [InlineData("\"ItemId={ItemId}, Name={Name}\"")]
    [InlineData("\"selected for {DocumentId}: {SelectedNames}\"")]
    [InlineData("\"kept {@FileNames}\"")]
    [InlineData("\"Body type: {BodyType}, Subject: {Subject}\"")]
    public void Control_Fires(string sample) =>
        Assert.Equal([1], UacPiiLogTemplateGuardTests.Violations([sample], FileNamePlaceholder));

    [Theory(DisplayName = "Control (must not fire): ids, extensions, user-facing text and comments")]
    [InlineData("\"uploaded item {ItemId}, extension {Extension}\"")]
    [InlineData("$\"A file named \\\"{fileName}\\\" already exists here.\"")]
    [InlineData("$\"Attachment: {request.Attachment?.FileName}\"")]
    [InlineData("\"named: {HasFileName}\"")]
    [InlineData("\"queue {QueueName}, table {LogicalName}, index {IndexName}\"")]
    [InlineData("    // used to log {FileName}")]
    public void Control_DoesNotFire(string sample) =>
        Assert.Empty(UacPiiLogTemplateGuardTests.Violations([sample], FileNamePlaceholder));
}
