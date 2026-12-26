using System.Text;
using Azure;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Sprk.Bff.Api.Services.Finance.Files;
using Sprk.Bff.Api.Tests.Finance.Files;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Finance.Files;

/// <summary>
/// <see cref="StoredFileBlobs.ListAllAsync"/> with a container that is in <see cref="StoredFileSchema.Containers"/> but not on the
/// storage account yet (spaarke-data-onboarding-r1 task 011 added <c>onboarding-reports</c> ahead of its Bicep; ebilling-r1 F1).
/// </summary>
public sealed class StoredFileBlobListingTests
{
    private const string MissingContainer = "onboarding-reports";

    private static readonly StoredFileParent Invoice = new(StoredFileParentKind.Invoice, Guid.Parse("1a000000-0000-4000-8000-000000000001"));

    private static async Task<List<StoredBlobListing>> ListAsync(StoredFileBlobs blobs)
    {
        var listed = new List<StoredBlobListing>();
        await foreach (var item in blobs.ListAllAsync(CancellationToken.None))
        {
            listed.Add(item);
        }

        return listed;
    }

    private static (StoredFileBlobs Blobs, InMemoryBlobGateway Gateway, WarningLog Log) Build()
    {
        var gateway = new InMemoryBlobGateway();
        var log = new WarningLog();
        var blobs = new StoredFileBlobs(gateway, StoredFileRig.Tenant, malwareScanningEnabled: true, log, timeProvider: new GatewayClock(gateway));
        gateway.Seed("invoice-files", StoredFileBlobName.Build(StoredFileRig.Tenant, Invoice, Guid.NewGuid()), Encoding.UTF8.GetBytes("%PDF"),
            new Dictionary<string, string>(), new Dictionary<string, string>());
        return (blobs, gateway, log);
    }

    private static void MissingOnList(InMemoryBlobGateway gateway, int status, string errorCode) =>
        gateway.BeforeOp = (op, target) =>
        {
            if (op == "list" && target.StartsWith(MissingContainer + "/", StringComparison.Ordinal))
            {
                throw new RequestFailedException(status, "The specified container does not exist.", errorCode, null);
            }
        };

    [Fact(DisplayName = "ListAllAsync must-fire: a container the account does not have lists as empty with a warning; the other containers still list")]
    public async Task ListAll_ContainerNotFound_TreatedAsEmpty()
    {
        var (blobs, gateway, log) = Build();
        MissingOnList(gateway, 404, "ContainerNotFound");

        var listed = await ListAsync(blobs);

        listed.Should().ContainSingle().Which.Container.Should().Be("invoice-files");
        log.Warnings.Should().ContainSingle().Which.Should().Contain(MissingContainer);
    }

    [Fact(DisplayName = "ListAllAsync must-not-fire: any other storage fault still propagates (the reconcile job treats it as a listing fault)")]
    public async Task ListAll_OtherFault_Propagates()
    {
        var (blobs, gateway, log) = Build();
        MissingOnList(gateway, 403, "AuthorizationPermissionMismatch");

        var list = () => ListAsync(blobs);

        (await list.Should().ThrowAsync<RequestFailedException>()).Which.ErrorCode.Should().Be("AuthorizationPermissionMismatch");
        log.Warnings.Should().BeEmpty();
    }

    [Fact(DisplayName = "ListAllAsync must-not-fire: a 404 that is not ContainerNotFound is still a fault")]
    public async Task ListAll_Other404_Propagates()
    {
        var (blobs, gateway, _) = Build();
        MissingOnList(gateway, 404, "BlobNotFound");

        var list = () => ListAsync(blobs);

        await list.Should().ThrowAsync<RequestFailedException>();
    }

    private sealed class WarningLog : ILogger
    {
        public List<string> Warnings { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (logLevel == LogLevel.Warning)
            {
                Warnings.Add(formatter(state, exception));
            }
        }
    }
}
