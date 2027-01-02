using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Rules.Evaluation;

namespace Sprk.Bff.Api.Tests.Services.Rules.Intake.ReviewQueue;

/// <summary>The run recorder over <paramref name="entities"/>, with the closes that were not finished (task 408b-2) as a test gives them.</summary>
internal sealed class FakeCloseRecords(IGenericEntityService? entities = null) : RunRecorder(
    entities ?? Mock.Of<IGenericEntityService>(), Mock.Of<IRecordOwnershipResolver>(), TimeProvider.System, NullLogger<RunRecorder>.Instance)
{
    public Func<CloseChoicePage> Page { get; set; } = () => new CloseChoicePage([], LeftOut: false);

    public Func<CloseFinishPage> Ordinary { get; set; } = () => new CloseFinishPage([], new HashSet<Guid>(), LeftOut: false);

    internal override Task<CloseChoicePage> CloseChoiceCasesAsync(CancellationToken ct) => Task.FromResult(Page());

    internal override Task<CloseFinishPage> CloseFinishCasesAsync(CancellationToken ct) => Task.FromResult(Ordinary());
}
