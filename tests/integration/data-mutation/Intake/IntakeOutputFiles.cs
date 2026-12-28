// KEEP path classification (ADR-038 §2): test support of `tests/integration/data-mutation/Intake/**` (no tests of its own).

using Microsoft.Xrm.Sdk;
using Moq;
using Sprk.Bff.Api.Infrastructure.Graph;
using Sprk.Bff.Api.Models;
using Sprk.Bff.Api.Services.Intake;
using Sprk.Bff.Api.Tests.DataMutation.ExternalAccess;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Intake;

/// <summary>
/// The SPE files of a run's outputs, for the doors' REAL file reads (task 043): each output is one item, named after its document, and the
/// test says each item's current version and size. A version or size asked by document is the answer for that document's own item.
/// </summary>
internal sealed class IntakeOutputFiles
{
    public const string Drive = "drive-bu-north";

    private readonly Mock<ISpeFileOperations> _files = new(MockBehavior.Strict);

    public IntakeOutputFiles(string approvedVersion, params Guid[] outputs)
    {
        Versions = outputs.ToDictionary(id => id, string? (_) => approvedVersion);
        _files.Setup(f => f.GetCurrentVersionIdAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns((string _, string item, CancellationToken _) =>
            {
                var version = Versions.GetValueOrDefault(DocumentOf(item));
                OnVersionRead?.Invoke(DocumentOf(item));
                return Task.FromResult(version);
            });
        _files.Setup(f => f.GetFileMetadataAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns((string drive, string item, CancellationToken _) =>
            {
                SizesReadAt.Add((drive, item));
                var size = Sizes.TryGetValue(DocumentOf(item), out var set) ? set : 1024;
                return Task.FromResult<FileHandleDto?>(new FileHandleDto(item, "output.docx", null, size, default, default, null, false, null));
            });
    }

    public Dictionary<Guid, string?> Versions { get; }

    /// <summary>A file's reported size where the test sets one (null: unknown); otherwise a small file.</summary>
    public Dictionary<Guid, long?> Sizes { get; } = new();

    public List<(string Drive, string Item)> SizesReadAt { get; } = new();

    /// <summary>Runs after an item's version was read (a row changed while the door checks it).</summary>
    public Action<Guid>? OnVersionRead { get; set; }

    public ISpeFileOperations Object => _files.Object;

    public static string Item(Guid document) => $"item-{document:N}";

    /// <summary>What an approval of these documents stores, each at its own item.</summary>
    public static string Approved(params Guid[] documents) =>
        IntakeApprovalFingerprint.OfFiles(documents.Select(id => (id, Drive, Item(id))));

    /// <summary>Points the document's row at its own item, or at <paramref name="item"/> on <paramref name="drive"/>.</summary>
    public static void Point(SecureChildShareWorld world, Guid document, string? item = null, string drive = Drive)
    {
        world.Set(IntakeRunStore.DocumentEntity, document, IntakeRunStore.DocumentDriveId, drive);
        world.Set(IntakeRunStore.DocumentEntity, document, IntakeRunStore.DocumentItemId, item ?? Item(document));
    }

    private static Guid DocumentOf(string item) => Guid.Parse(item["item-".Length..]);
}
