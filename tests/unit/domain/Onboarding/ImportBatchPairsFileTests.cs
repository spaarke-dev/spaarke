using System;
using System.Collections.Generic;
using System.Data;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Onboarding;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Onboarding;

/// <summary>
/// spaarke-data-onboarding-r1 task 034, slice 10: the validation notes the hash of its pairs file on its own run
/// (<see cref="ImportBatchStageRuns.NotePairsFileAsync"/>), and only the batch's last validation answers for it
/// (<see cref="ImportBatchStageRuns.ReadPairsFileAsync"/>).
/// </summary>
public class ImportBatchPairsFileTests
{
    private static readonly Guid Batch = Guid.Parse("00340000-0000-4000-8000-0000000000b1");
    private static readonly string Hash = new('a', 64);

    private readonly Mock<IGenericEntityService> _entities = new(MockBehavior.Strict);
    private readonly List<Entity> _runs = [];
    private bool _changedMeanwhile;

    public ImportBatchPairsFileTests()
    {
        _entities.Setup(e => e.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((QueryExpression query, CancellationToken _) => new EntityCollection(_runs
                .Where(run => query.Criteria.Conditions.All(c => c.AttributeName != "sprk_currentstage" || Equals(run["sprk_currentstage"], c.Values[0]))).ToList()));
        _entities.Setup(e => e.RetrieveAsync("sprk_processingjob", It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((string _, Guid id, string[] _, CancellationToken _) => _runs.Single(run => run.Id == id));
        _entities.Setup(e => e.UpdateIfRowVersionMatchesAsync(
                "sprk_processingjob", It.IsAny<Guid>(), "7", It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>()))
            .Returns((string _, Guid id, string _, Dictionary<string, object> fields, CancellationToken _) =>
            {
                if (_changedMeanwhile) return Task.FromException(new DBConcurrencyException());
                fields.Keys.Should().Equal("sprk_result");
                foreach (var (column, value) in fields) _runs.Single(run => run.Id == id)[column] = value;
                return Task.CompletedTask;
            });
    }

    private ImportBatchStageRuns Runs() => new(_entities.Object, new FakeTimeProvider(), NullLogger<ImportBatchStageRuns>.Instance);

    private Entity Add(string stage, int attempt = 1, int status = ImportBatchStageRuns.StatusCompleted, string? result = null)
    {
        var run = new Entity("sprk_processingjob", ImportBatchStageRuns.RunIdFor(Batch, stage, attempt))
        {
            RowVersion = "7",
            ["sprk_importbatch"] = new EntityReference("sprk_importbatch", Batch),
            ["sprk_jobtype"] = new OptionSetValue(ImportBatchStageRuns.JobType),
            ["sprk_currentstage"] = stage,
            ["sprk_status"] = new OptionSetValue(status),
        };
        if (result is not null) run["sprk_result"] = result;
        _runs.Add(run);
        return run;
    }

    private static string Noted(string hash) => $$"""{"pairs":"{{hash}}"}""";

    private Task<ImportBatchPairsFile?> ReadAsync() => Runs().ReadPairsFileAsync(Batch, CancellationToken.None);

    [Theory]
    [InlineData(ImportBatchStageRuns.StatusCompleted)]
    [InlineData(ImportBatchStageRuns.StatusFailed)]
    public async Task WhatARunningValidationNotes_IsReadOnceItEnded(int ended)
    {
        var map = Add("map");
        var run = Add("validate", status: ImportBatchStageRuns.StatusRunning);

        (await Runs().NotePairsFileAsync(run.Id, Batch, Hash, CancellationToken.None)).Succeeded.Should().BeTrue();

        (await ReadAsync()).Should().BeNull("the validation is still running");
        run["sprk_status"] = new OptionSetValue(ended);
        (await ReadAsync()).Should().Be(new ImportBatchPairsFile(map.Id, Hash));
    }

    [Theory]
    [InlineData("another stage")]
    [InlineData("ended")]
    [InlineData("another batch")]
    [InlineData("changed meanwhile")]
    public async Task OnlyTheRunningValidationOfTheBatch_TakesANote(string wrong)
    {
        var run = Add(wrong == "another stage" ? "map" : "validate",
            status: wrong == "ended" ? ImportBatchStageRuns.StatusCompleted : ImportBatchStageRuns.StatusRunning);
        _changedMeanwhile = wrong == "changed meanwhile";

        var noted = await Runs().NotePairsFileAsync(run.Id, wrong == "another batch" ? Guid.NewGuid() : Batch, Hash, CancellationToken.None);

        noted.Succeeded.Should().BeFalse();
        run.Contains("sprk_result").Should().BeFalse();
    }

    [Theory] // task 042 slice 4
    [InlineData(true)]
    [InlineData(false)]
    public async Task TheTwoNotesOfAValidation_KeepEachOther(bool pairsFirst)
    {
        var (map, report) = (Add("map"), new string('b', 64));
        var run = Add("validate", status: ImportBatchStageRuns.StatusRunning);
        Func<Task<ImportBatchStageRunResult>>[] notes =
        [
            () => Runs().NotePairsFileAsync(run.Id, Batch, Hash, CancellationToken.None),
            () => Runs().NoteBlockedReportAsync(run.Id, Batch, report, CancellationToken.None),
        ];
        foreach (var note in pairsFirst ? notes : notes.Reverse()) (await note()).Succeeded.Should().BeTrue();
        run["sprk_status"] = new OptionSetValue(ImportBatchStageRuns.StatusFailed);
        run["sprk_errorcode"] = ImportBatchStageRuns.ValidationBlockedCode;

        (await ReadAsync()).Should().Be(new ImportBatchPairsFile(map.Id, Hash));
        (await Runs().ReadBlockedReportHashAsync(run.Id, Batch, CancellationToken.None)).Should().Be(report);
    }

    [Theory]
    [InlineData("completed")]
    [InlineData("another code")]
    [InlineData("another stage")]
    [InlineData("another batch")]
    [InlineData("no hash")]
    [InlineData("only pairs")]
    public async Task OnlyABlockedValidationOfTheBatch_NamesABlockedReport(string wrong)
    {
        var run = Add(wrong == "another stage" ? "map" : "validate",
            status: wrong == "completed" ? ImportBatchStageRuns.StatusCompleted : ImportBatchStageRuns.StatusFailed,
            result: wrong switch { "no hash" => """{"blockedReport":"abc"}""", "only pairs" => Noted(Hash), _ => $$"""{"blockedReport":"{{Hash}}"}""" });
        run["sprk_errorcode"] = wrong == "another code" ? "ONBOARDING_REPORT_TOO_LARGE" : ImportBatchStageRuns.ValidationBlockedCode;

        (await Runs().ReadBlockedReportHashAsync(run.Id, wrong == "another batch" ? Guid.NewGuid() : Batch, CancellationToken.None)).Should().BeNull();
    }

    [Fact]
    public async Task WhatIsNoHash_IsNotNoted() =>
        await FluentActions.Invoking(() => Runs().NotePairsFileAsync(Guid.NewGuid(), Batch, new string('A', 64), CancellationToken.None))
            .Should().ThrowAsync<ArgumentException>();

    [Fact]
    public async Task ALaterRunWithoutANote_TakesTheFileAway()
    {
        Add("map");
        Add("validate", result: Noted(Hash));
        (await ReadAsync()).Should().NotBeNull();

        Add("validate", attempt: 2);
        (await ReadAsync()).Should().BeNull();
    }

    [Theory]
    [InlineData(ImportBatchStageRuns.StatusRunning)]
    [InlineData(ImportBatchStageRuns.StatusFailed)]
    public async Task ALaterMapRunThatIsNotCompleted_LeavesNoPairs(int status)
    {
        Add("map");
        Add("map", attempt: 2, status: status);
        Add("validate", result: Noted(Hash));

        (await ReadAsync()).Should().BeNull();
    }

    [Theory]
    [InlineData("")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("{")]
    [InlineData("{}")]
    [InlineData("{\"pairs\":1}")]
    [InlineData("{\"pairs\":\"abc\"}")]
    public async Task ANoteThatIsNotWhole_IsNoFile(string result)
    {
        Add("map");
        Add("validate", result: result);

        (await ReadAsync()).Should().BeNull();
    }
}
