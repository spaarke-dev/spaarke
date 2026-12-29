using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;

namespace Sprk.Onboarding.Job.Sources;

/// <summary>
/// <see cref="ISourceFiles"/> over the staging container, with the job's managed identity (ADR-028). It reads only. The container
/// client is the staging store's and is built on first use.
/// </summary>
internal sealed class BlobSourceFiles(Func<BlobContainerClient> container) : ISourceFiles
{
    public async Task<IReadOnlyList<SourceFile>> ListAsync(string location, CancellationToken ct)
    {
        // A blank location would list every batch's files.
        ArgumentException.ThrowIfNullOrWhiteSpace(location);

        var files = new List<SourceFile>();
        await foreach (var item in container().GetBlobsAsync(BlobTraits.None, BlobStates.None, location, ct).ConfigureAwait(false))
        {
            files.Add(new SourceFile(item.Name, item.Properties.ContentLength ?? 0));
        }

        files.Sort((a, b) => string.CompareOrdinal(a.Name, b.Name));
        return files;
    }

    public async Task<Stream> OpenReadAsync(SourceFile file, CancellationToken ct) =>
        await container().GetBlobClient(file.Name).OpenReadAsync(new BlobOpenReadOptions(allowModifications: false), ct).ConfigureAwait(false);
}
