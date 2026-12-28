namespace Sprk.Onboarding.Job.Sources;

/// <summary>
/// The customer's files as the file adapters see them. A location is a prefix that ends with a slash; the stage gives the batch's
/// (<c>StagingPaths.SourcePrefix</c>), so an adapter knows no batch id.
/// </summary>
public interface ISourceFiles
{
    /// <summary>Every file under <paramref name="location"/>, at any depth, in ordinal name order.</summary>
    Task<IReadOnlyList<SourceFile>> ListAsync(string location, CancellationToken ct);

    /// <summary>Opens one listed file for reading. The caller disposes the stream.</summary>
    Task<Stream> OpenReadAsync(SourceFile file, CancellationToken ct);
}

/// <summary>One file: its full name, which starts with the location it was listed under, and its length in bytes.</summary>
public sealed record SourceFile(string Name, long Length);
