using Microsoft.Extensions.Logging.Abstractions;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Rules.Evaluation;
using Sprk.Bff.Api.Tests.TestInfrastructure;

namespace Sprk.Bff.Api.Tests.Services.Rules.Closures;

/// <summary>A run recorder for a path that never asks for what a person left out at a close (task 408b-2): the question throws.</summary>
internal sealed class NoCloseRecords(IGenericEntityService entities) : RunRecorder(
    entities, new RecordOwnershipResolverDouble(), TimeProvider.System, NullLogger<RunRecorder>.Instance)
{
    internal override Task<CloseChoiceAnswer> ReadCloseChoiceAsync(Guid closeId, CancellationToken ct) => throw new InvalidOperationException("a close record was asked for");

    internal override Task<TaskChoiceWriteOutcome> RecordTaskChoiceOfCloseAsync(StoredCloseChoice close, Guid actionId, CancellationToken ct) =>
        throw new InvalidOperationException("a choice row of a close was written");
}
