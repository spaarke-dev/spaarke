using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging.Abstractions;
using Sprk.Bff.Api.Services.Rules.Timeline;
using Sprk.Bff.Api.Tests.Services.Rules.Evaluation;
using Sprk.Bff.Api.Tests.Services.Rules.Timeline;

namespace Sprk.Bff.Api.Tests.Services.Rules.Interactive;

/// <summary>The recorded events of a right as the signed-in person reads them (task 408b-2): Dataverse answers their own query, and the application says which rows are the engine's.</summary>
internal sealed class CallerDocket
{
    public CallerDocket() => User.OnGet = Events.Answer;

    public UserClientFake User { get; } = new();

    public FetchXmlEventStore Events { get; } = new();

    public EngineRowsFake Rows { get; } = new();

    public ActualEventReader Reader() => new(User, Rows.Mock.Object, NullLogger<ActualEventReader>.Instance);

    /// <summary>A person's Action about <paramref name="right"/>.</summary>
    public Guid Action(Guid right, Guid id, string typeCode, string baseDate)
    {
        Events.Add(TimelineHarness.Action(right, id, typeCode, baseDate));
        return id;
    }

    /// <summary>An engine Task of the block that <paramref name="action"/> created with <paramref name="ruleKey"/>, sealed for <paramref name="right"/>; its row id.</summary>
    /// <param name="linked">The right a person's own link of the Task names; <paramref name="right"/> when not given.</param>
    /// <param name="sealedAs">Whether the application knows it as the engine's.</param>
    public Guid Task(Guid right, Guid action, string ruleKey, string member, string due, int status = 659490001, string? block = null, Guid? source = null, Guid? linked = null, bool sealedAs = true)
    {
        var id = Guid.NewGuid();
        JsonObject row = TimelineHarness.EngineTask(linked ?? right, id, "PAT.RESPONSE", ruleKey, 1, member, block ?? EngineOpenBlockReaderTests.BlockOf(action, ruleKey), due, status, source ?? action);
        Events.Add(sealedAs ? Rows.Seal(row, right) : row);
        return id;
    }
}
