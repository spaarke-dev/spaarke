using System.Text.Json;
using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Sprk.Bff.Api.Models;
using Sprk.Bff.Api.Services.Ai.DurableWorkflows.Runner;
using Sprk.Bff.Api.Services.Dataverse;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.DurableRuns;

/// <summary>
/// The create of a workflow run over documents (spaarke-ai-platform-consolidation-r1 task 063h): what it writes, who owns it, which run a key
/// names, and every refusal, which writes nothing.
/// </summary>
public sealed class DurableDocumentRunCreateTests : IDisposable
{
    private readonly DurableRunWorld _world = new();

    public void Dispose() => _world.Dispose();

    [Fact(DisplayName = "063h: a run over documents is one row of exactly these columns, owned by the Secure Record owner team whatever team the resolver answers; documents and starter are in its state only")]
    public async Task Create_WritesExactlyThisRow()
    {
        var runId = await _world.StartAsync();

        var row = _world.Rows.Created.Should().ContainSingle().Which;
        row.LogicalName.Should().Be("sprk_processingjob");
        row.Id.Should().Be(runId);
        row.Attributes.Keys.Should().BeEquivalentTo(
            "sprk_jobtype", "ownerid", "sprk_name", "sprk_status", "sprk_correlationid", "sprk_idempotencykey", "sprk_harnesskey", "sprk_stagestatus");
        row.GetAttributeValue<EntityReference>("ownerid").Should().Be(new EntityReference("team", DurableRunWorld.SecureTeam));
        row.GetAttributeValue<OptionSetValue>("sprk_jobtype").Value.Should().Be(7);
        row.GetAttributeValue<OptionSetValue>("sprk_status").Value.Should().Be((int)ProcessingJobStatus.Pending);
        row.GetAttributeValue<string>("sprk_name").Should().Be($"wf:compare {runId:D}");
        row.GetAttributeValue<string>("sprk_harnesskey").Should().Be("wf:compare");
        row.GetAttributeValue<string>("sprk_idempotencykey").Should().Be(runId.ToString("N"));
        row.GetAttributeValue<string>("sprk_correlationid").Should().Be(DurableRunWorld.Correlation);

        var state = JsonDocument.Parse(row.GetAttributeValue<string>("sprk_stagestatus")).RootElement;
        state.EnumerateObject().Select(p => p.Name).Should().Equal("version", "startedBy", "documentIds");
        foreach (var (column, value) in row.Attributes.Where(a => a.Key != "sprk_stagestatus"))
        {
            var text = value is EntityReference reference ? reference.Id.ToString("D") : value.ToString()!;
            foreach (var hidden in new[] { DurableRunWorld.DocumentA, DurableRunWorld.DocumentB, DurableRunWorld.Starter })
            {
                text.Should().NotContain(hidden.ToString("D"), column).And.NotContain(hidden.ToString("N"), column);
            }

            text.Should().NotContain("caller-key", column);
        }
    }

    [Fact(DisplayName = "063h: the ownership question names every document, once, before anything is written")]
    public async Task Create_AsksOverEveryDocument()
    {
        _world.OwnerAnswer = () =>
        {
            _world.Rows.Created.Should().BeEmpty();
            return Task.FromResult(RecordOwnerResolution.Owned(Guid.NewGuid()));
        };

        await _world.StartAsync();

        _world.Questions.Should().ContainSingle().Which.Parents.Should().Equal(
            new RecordOwnershipParent("sprk_document", DurableRunWorld.DocumentA), new RecordOwnershipParent("sprk_document", DurableRunWorld.DocumentB));
    }

    [Theory(DisplayName = "063h: a start without a starter, without documents, with eleven, with one twice, with an empty id, without a key, with another workflow key or with a correlation id that is not a GUID writes nothing and asks nothing")]
    [InlineData("no-starter")]
    [InlineData("no-documents")]
    [InlineData("eleven")]
    [InlineData("twice")]
    [InlineData("empty-id")]
    [InlineData("no-key")]
    [InlineData("workflow-key")]
    [InlineData("correlation-text")]
    [InlineData("correlation-blank")]
    [InlineData("correlation-none")]
    [InlineData("correlation-empty-id")]
    [InlineData("correlation-with-more")]
    public async Task Create_InvalidStart_IsRefused(string kind)
    {
        var start = DurableRunWorld.Start();
        start = kind switch
        {
            "no-starter" => start with { StartedBy = Guid.Empty },
            "no-documents" => start with { DocumentIds = [] },
            "eleven" => start with { DocumentIds = Enumerable.Range(0, 11).Select(_ => Guid.NewGuid()).ToArray() },
            "twice" => start with { DocumentIds = [DurableRunWorld.DocumentA, DurableRunWorld.DocumentB, DurableRunWorld.DocumentA] },
            "empty-id" => start with { DocumentIds = [DurableRunWorld.DocumentA, Guid.Empty] },
            "no-key" => start with { IdempotencyKey = " " },
            "correlation-text" => start with { CorrelationId = "Share Purchase Agreement" },
            "correlation-blank" => start with { CorrelationId = " " },
            "correlation-none" => start with { CorrelationId = null! },
            "correlation-empty-id" => start with { CorrelationId = Guid.Empty.ToString("D") },
            "correlation-with-more" => start with { CorrelationId = DurableRunWorld.Correlation + " x" },
            _ => start with { WorkflowKey = "a|b" },
        };

        (await _world.Create(start)).Should().Be(new DurableRunCreation(DurableRunCreateOutcome.OwnerRefused, "durable.start_invalid"));

        _world.Questions.Should().BeEmpty();
        _world.Rows.Created.Should().BeEmpty();
    }

    [Theory(DisplayName = "063h: a correlation id is a GUID with or without dashes, and is stored as it was given")]
    [InlineData("D")]
    [InlineData("N")]
    public async Task Create_CorrelationId_IsStored(string format)
    {
        var correlation = Guid.NewGuid().ToString(format);

        (await _world.Create(DurableRunWorld.Start() with { CorrelationId = correlation })).Outcome.Should().Be(DurableRunCreateOutcome.Created);

        _world.Rows.Created.Should().ContainSingle().Which.GetAttributeValue<string>("sprk_correlationid").Should().Be(correlation);
    }

    [Theory(DisplayName = "063h: documents the ownership resolver refuses, whatever its reason, or cannot answer for give one code and write nothing")]
    [InlineData("refused")]
    [InlineData("missing")]
    [InlineData("fault")]
    public async Task Create_DocumentsNotAccepted_OneCode(string kind)
    {
        _world.OwnerAnswer = () => kind switch
        {
            "refused" => Task.FromResult(new RecordOwnerResolution(RecordOwnerOutcome.Refused, null, "parents_differ", "DETAIL")),
            "missing" => Task.FromResult(new RecordOwnerResolution(RecordOwnerOutcome.Refused, null, "parent_unresolved", "DETAIL")),
            _ => Task.FromException<RecordOwnerResolution>(new TimeoutException("DETAIL")),
        };

        (await _world.Create(DurableRunWorld.Start())).Should()
            .Be(new DurableRunCreation(DurableRunCreateOutcome.OwnerRefused, "durable.documents_not_accepted"));

        _world.Rows.Created.Should().BeEmpty();
        _world.Logs.AllText().Should().NotContain("DETAIL");
    }

    [Theory(DisplayName = "063h: with no Secure Record owner team, or two, nothing is written")]
    [InlineData(0)]
    [InlineData(2)]
    public async Task Create_NotExactlyOneTeam_IsRefused(int teams)
    {
        if (teams == 0)
        {
            _world.Rows.ChangeBehindTheBack("team", DurableRunWorld.SecureTeam, new() { ["name"] = "Another team" });
        }
        else
        {
            _world.SeedTeam(Guid.NewGuid());
        }

        (await _world.Create(DurableRunWorld.Start())).Should().Be(new DurableRunCreation(DurableRunCreateOutcome.OwnerRefused, "durable.owner_unavailable"));

        _world.Rows.Created.Should().BeEmpty();
    }

    [Fact(DisplayName = "063h: the same start again is the same run; another person's same key is another run; the same key over other documents, or in another order, is refused as another run")]
    public async Task Create_Again()
    {
        var runId = await _world.StartAsync();

        (await _world.Create(DurableRunWorld.Start())).Outcome.Should().Be(DurableRunCreateOutcome.AlreadyExists);
        (await _world.Create(DurableRunWorld.Start(documents: [DurableRunWorld.DocumentA]))).Outcome.Should().Be(DurableRunCreateOutcome.AnotherRun);
        (await _world.Create(DurableRunWorld.Start(documents: [DurableRunWorld.DocumentB, DurableRunWorld.DocumentA]))).Outcome
            .Should().Be(DurableRunCreateOutcome.AnotherRun);
        _world.Rows.Created.Should().ContainSingle();

        var other = DurableRunWorld.Start(startedBy: Guid.NewGuid());
        DurableRunStore.RunIdFor(other).Should().NotBe(runId);
        DurableRunStore.RunIdFor(DurableRunWorld.Start(key: "another-key")).Should().NotBe(runId);
        (await _world.Create(other)).Outcome.Should().Be(DurableRunCreateOutcome.Created);
        _world.Rows.Created.Should().HaveCount(2);
    }

    [Theory(DisplayName = "063h: a row under the run's id that is another starter's, workflow's or job type's, or names a service request, is another run")]
    [InlineData("starter")]
    [InlineData("harness-key")]
    [InlineData("job-type")]
    [InlineData("request")]
    public async Task Create_RowOfAnotherRun_IsAnotherRun(string kind)
    {
        var runId = await _world.StartAsync();
        _world.Rows.ChangeBehindTheBack(DurableRunWorld.RunTable, runId, kind switch
        {
            "starter" => new()
            {
                ["sprk_stagestatus"] = new DurableRunState(runId, Guid.NewGuid(), [DurableRunWorld.DocumentA, DurableRunWorld.DocumentB]).Serialize(runId),
            },
            "harness-key" => new() { ["sprk_harnesskey"] = "wf:other" },
            "job-type" => new() { ["sprk_jobtype"] = new OptionSetValue(9) },
            _ => new() { ["sprk_servicerequest"] = new EntityReference("sprk_servicerequest", Guid.NewGuid()) },
        });

        (await _world.Create(DurableRunWorld.Start())).Outcome.Should().Be(DurableRunCreateOutcome.AnotherRun);
    }

    [Fact(DisplayName = "063h: a create that fails with no row there is a fault, not a run")]
    public async Task Create_Fault_IsThrown()
    {
        _world.Rows.FailCreateWhen = _ => true;

        await FluentActions.Awaiting(() => _world.Create(DurableRunWorld.Start())).Should().ThrowAsync<InvalidOperationException>();
    }
}
