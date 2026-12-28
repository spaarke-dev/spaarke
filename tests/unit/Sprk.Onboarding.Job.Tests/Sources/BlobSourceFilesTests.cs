using FluentAssertions;
using Sprk.Onboarding.Job.Sources;
using Sprk.Onboarding.Job.Staging;
using Sprk.Onboarding.Job.Tests.Staging;
using Xunit;

namespace Sprk.Onboarding.Job.Tests.Sources;

/// <summary>The source files in Blob storage, against Azurite (skips without it, as the staging store's contract tests do).</summary>
public class BlobSourceFilesTests
{
    [SkippableFact]
    public async Task ListAndOpen_GiveTheFilesOfOneBatchOnly_InOrdinalOrder()
    {
        var container = Azurite.Service().GetBlobContainerClient($"onb-test-{Guid.NewGuid():N}");
        await container.CreateAsync();
        try
        {
            var (mine, other) = (StagingPaths.SourcePrefix(Guid.NewGuid()), StagingPaths.SourcePrefix(Guid.NewGuid()));
            await container.UploadBlobAsync(mine + "b.csv", BinaryData.FromString("x\n1\n"));
            await container.UploadBlobAsync(mine + "A.csv", BinaryData.FromString("y\n"));
            await container.UploadBlobAsync(other + "c.csv", BinaryData.FromString("z\n"));
            var files = new BlobSourceFiles(() => container);

            var listed = await files.ListAsync(mine, CancellationToken.None);

            listed.Should().Equal(new SourceFile(mine + "A.csv", 2), new SourceFile(mine + "b.csv", 4));
            await using var stream = await files.OpenReadAsync(listed[1], CancellationToken.None);
            using var reader = new StreamReader(stream);
            (await reader.ReadToEndAsync()).Should().Be("x\n1\n");
        }
        finally
        {
            await container.DeleteIfExistsAsync();
        }
    }
}
