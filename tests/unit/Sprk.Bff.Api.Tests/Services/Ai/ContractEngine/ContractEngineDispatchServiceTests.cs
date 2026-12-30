using System.Text;
using System.Text.Json;
using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Sprk.Bff.Api.Services.Ai.ContractEngine;
using Sprk.Bff.Api.Services.Ai.PlaybookRuns;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Services.Intake.Engine;
using Sprk.Bff.Api.Tests.Seam.Intake;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Ai.ContractEngine;

/// <summary>
/// <see cref="ContractEngineDispatchService"/> (specialist-legal-agents-contracts-r2 task 014 parts B and C): the kill switch, the validation before
/// anything is written, the dispatch row written before the request, failure paths that end the run, and the staged layout the engine job reads.
/// </summary>
public sealed class ContractEngineDispatchServiceTests
{
    private const string LibraryGrid = "library-grid";
    private const string ExportPlaybook = "export-playbook";

    // ---------------------------------------------------------------------------------------------------------------------------
    // The kill switch (ADR-032)
    // ---------------------------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("review-segment")]
    [InlineData("markup")]
    [InlineData("library-grid")]
    [InlineData("export-playbook")]
    public async Task SwitchOff_IsDisabled_NothingWrittenStagedOrSent_AndNoRunIsRead(string operation)
    {
        var rig = new ContractEngineRig(enabled: false);
        var runId = rig.NewRun();

        var result = await rig.Dispatch.DispatchAsync(rig.Request(runId, operation), CancellationToken.None);

        result.Status.Should().Be(ContractEngineDispatchStatus.Disabled);
        rig.Dataverse.Created.Should().BeEmpty();
        rig.Dataverse.Queries.Should().BeEmpty("the switch is checked before anything is read");
        rig.Dataverse.ConditionalUpdates.Should().BeEmpty();
        rig.Bed.Blobs.Names.Should().BeEmpty();
        rig.Bed.Requests.Should().BeEmpty();
        rig.Bed.Timeouts.Should().BeEmpty();
        rig.Bed.SourceOpens.Should().Be(0);
        rig.Dataverse.StatusOf(ContractRunDataverse.RunTable, runId).Should().Be(1, "the run is not touched");
    }

    [Fact]
    public async Task SwitchOff_WinsOverAnInvalidRequest_AndOverAnUnknownRun()
    {
        var rig = new ContractEngineRig(enabled: false);

        var result = await rig.Dispatch.DispatchAsync(new ContractEngineDispatchRequest { RunId = Guid.Empty, Operation = "nonsense" }, CancellationToken.None);

        result.Status.Should().Be(ContractEngineDispatchStatus.Disabled);
    }

    [Fact]
    public async Task OurSwitchDecides_NotIntakes_ItWorksWithEveryIntakeSwitchOff_AndStaysOffWithIntakeOn()
    {
        var rig = new ContractEngineRig(enabled: true);
        rig.Bed.Run.Options.CurrentValue.Harnesses["nda"] = false;
        rig.Bed.Run.Options.CurrentValue.Doors["FrontDoor"] = false;
        rig.Bed.Run.Options.CurrentValue.Doors["Console"] = false;
        var first = rig.NewRun();

        (await rig.Dispatch.DispatchAsync(rig.Request(first, "markup"), CancellationToken.None)).Status.Should().Be(ContractEngineDispatchStatus.Dispatched);

        rig.Options.Enabled = false;
        rig.Bed.Run.Options.CurrentValue.Harnesses["nda"] = true;
        rig.Bed.Run.Options.CurrentValue.Doors["FrontDoor"] = true;
        var second = rig.NewRun();
        (await rig.Dispatch.DispatchAsync(rig.Request(second, "markup"), CancellationToken.None)).Status.Should().Be(ContractEngineDispatchStatus.Disabled);
    }

    // ---------------------------------------------------------------------------------------------------------------------------
    // Order: the Running row first, then staging, then the request
    // ---------------------------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("review-segment")]
    [InlineData("markup")]
    [InlineData("library-grid")]
    [InlineData("export-playbook")]
    public async Task Dispatch_WritesTheRunningRowBeforeStagingAndBeforeTheTimeoutAndTheRequest(string operation)
    {
        var rig = new ContractEngineRig();
        var runId = rig.NewRun();
        var rowsAtFirstStage = -1;
        var rowsAtTimeout = -1;
        var rowsAtRequest = -1;
        rig.Bed.Blobs.BeforeOp = (op, _) =>
        {
            if (op == "create" && rowsAtFirstStage < 0)
            {
                rowsAtFirstStage = RunningRows(rig, runId);
            }
        };
        rig.Bed.OnSchedule = () => rowsAtTimeout = RunningRows(rig, runId);
        rig.Bed.OnRequest = () => rowsAtRequest = RunningRows(rig, runId);

        var result = await rig.Dispatch.DispatchAsync(rig.Request(runId, operation), CancellationToken.None);

        result.Should().Be(new ContractEngineDispatchResult(ContractEngineDispatchStatus.Dispatched, $"IntakeEngine:{runId:D}:{operation}:1"));
        rowsAtFirstStage.Should().Be(1, "the Running row exists before anything is staged");
        rowsAtTimeout.Should().Be(1);
        rowsAtRequest.Should().Be(1, "the Running row exists before the request is sent");
        var row = rig.Dataverse.NodeRows(runId).Should().ContainSingle().Which;
        row.GetAttributeValue<string>("sprk_name").Should().Be($"engine:{operation}@1");
        row.GetAttributeValue<OptionSetValue>("sprk_status").Value.Should().Be(1);
        rig.Bed.Requests.Should().ContainSingle();
    }

    [Fact]
    public async Task Dispatch_TheTimeoutIsTheContractJobType_AndTheRequestIsTheEnginesOwn()
    {
        var rig = new ContractEngineRig();
        var runId = rig.NewRun();

        await rig.Dispatch.DispatchAsync(rig.Request(runId, "markup", attempt: 2), CancellationToken.None);

        var timeout = rig.Bed.Timeouts.Should().ContainSingle().Which.Job;
        timeout.JobType.Should().Be(ContractEngineJobTypes.Timeout).And.Be("ContractEngineTimeout");
        timeout.IdempotencyKey.Should().Be($"ContractEngineTimeout:{runId:D}:markup:2");
        var (request, queue) = rig.Bed.Requests.Should().ContainSingle().Which;
        queue.Should().Be("intake-engine-requests");
        request.JobType.Should().Be("IntakeEngineRun");
        request.IdempotencyKey.Should().Be($"IntakeEngine:{runId:D}:markup:2");
        using var body = JsonDocument.Parse(EngineBed.Wire(request));
        var payload = body.RootElement.GetProperty("payload");
        payload.EnumerateObject().Select(p => p.Name).Should().BeEquivalentTo("operation", "runId", "dispatchAttempt");
        payload.GetProperty("operation").GetString().Should().Be("markup");
    }

    // ---------------------------------------------------------------------------------------------------------------------------
    // The staged layout the engine job reads (envelope.py, engines.py library_grid_inputs, main.py)
    // ---------------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task LibraryGrid_StagesTheClosedLayoutUnderTheAttemptsInputPrefix_AndNoSource()
    {
        var rig = new ContractEngineRig();
        var runId = rig.NewRun();
        var request = rig.Request(runId, LibraryGrid, attempt: 3);

        (await rig.Dispatch.DispatchAsync(request, CancellationToken.None)).Status.Should().Be(ContractEngineDispatchStatus.Dispatched);

        var prefix = $"{runId:D}/in/library-grid/3/";
        rig.Bed.Blobs.Names.Select(n => n.Name).Should().BeEquivalentTo(
            prefix + "topics.json",
            prefix + "reviews/msa-a.review.json",
            prefix + "reviews/msa-b.review.json",
            prefix + "clauses/msa-a.clauses.json",
            $"{runId:D}/in/dispatch/library-grid/3.json");
        Staged(rig, prefix + "topics.json").Should().Equal(request.TopicsJson);
        Staged(rig, prefix + "reviews/msa-a.review.json").Should().Equal(request.Reviews[0].Content);
        Staged(rig, prefix + "clauses/msa-a.clauses.json").Should().Equal(request.Clauses[0].Content);
        rig.Bed.Blobs.Get(EngineBed.Container, prefix + "topics.json")!.ContentType.Should().Be("application/json");
        rig.Bed.SourceOpens.Should().Be(0, "library-grid has no source document");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ExportPlaybook_StagesTheClosedLayoutUnderTheAttemptsInputPrefix_AndNoSource(bool withPreface)
    {
        var rig = new ContractEngineRig();
        var runId = rig.NewRun();
        var request = rig.Request(runId, ExportPlaybook, attempt: 3) with { PrefaceJson = withPreface ? ContractEngineRig.Json("preface") : null };

        (await rig.Dispatch.DispatchAsync(request, CancellationToken.None)).Status.Should().Be(ContractEngineDispatchStatus.Dispatched);

        // The layout engines.py export_playbook_inputs accepts: playbook.json, catalogue.json and an optional preface.json, nothing else.
        var prefix = $"{runId:D}/in/export-playbook/3/";
        var expected = new List<string> { prefix + "playbook.json", prefix + "catalogue.json", $"{runId:D}/in/dispatch/export-playbook/3.json" };
        if (withPreface)
        {
            expected.Add(prefix + "preface.json");
        }

        rig.Bed.Blobs.Names.Select(n => n.Name).Should().BeEquivalentTo(expected);
        Staged(rig, prefix + "playbook.json").Should().Equal(request.PlaybookJson);
        Staged(rig, prefix + "catalogue.json").Should().Equal(request.CatalogueJson);
        if (withPreface)
        {
            Staged(rig, prefix + "preface.json").Should().Equal(request.PrefaceJson);
        }

        rig.Bed.Blobs.Get(EngineBed.Container, prefix + "playbook.json")!.ContentType.Should().Be("application/json");
        rig.Bed.SourceOpens.Should().Be(0, "export-playbook has no source document");
        var (sent, _) = rig.Bed.Requests.Should().ContainSingle().Which;
        sent.IdempotencyKey.Should().Be($"IntakeEngine:{runId:D}:export-playbook:3");
    }

    [Fact]
    public async Task ExportPlaybook_AtTheLimits_IsAccepted_TwoMegabytesAFileAndFourInTotal_AndOneByteOverTheTotalIsRefused()
    {
        var rig = new ContractEngineRig();
        var two = (int)ContractEngineLimits.MaxExportPlaybookFileBytes;
        byte[] Filled(int length) => Enumerable.Repeat((byte)'x', length).ToArray();
        ContractEngineDispatchRequest Export(Guid run) => rig.Request(run, ExportPlaybook) with { PlaybookJson = Filled(two), CatalogueJson = Filled(two), PrefaceJson = null };

        (await rig.Dispatch.DispatchAsync(Export(rig.NewRun()), CancellationToken.None)).Status.Should().Be(ContractEngineDispatchStatus.Dispatched);

        var over = rig.NewRun();
        var refused = await rig.Dispatch.DispatchAsync(Export(over) with { PrefaceJson = Filled(1) }, CancellationToken.None);
        refused.Should().Be(new ContractEngineDispatchResult(ContractEngineDispatchStatus.InputInvalid, Code: ContractEngineCodes.InputTotalSize));
        rig.Dataverse.NodeRows(over).Should().BeEmpty();
        rig.Bed.Requests.Should().ContainSingle("only the first, accepted dispatch was sent");
    }

    [Fact]
    public void ExportPlaybook_NeedsNoSource_AndALibraryGridOrExportPlaybookRequestWithOneIsRefused()
    {
        var rig = new ContractEngineRig();
        var runId = rig.NewRun();

        ContractEngineDispatchService.Validate(rig.Request(runId, ExportPlaybook)).Should().BeNull();
        ContractEngineDispatchService.Validate(rig.Request(runId, ExportPlaybook) with { PrefaceJson = ContractEngineRig.Json("p") }).Should().BeNull();
        ContractEngineDispatchService.Validate(rig.Request(runId, ExportPlaybook) with { OpenSource = _ => Task.FromResult<Stream>(new MemoryStream()) })
            .Should().Be(ContractEngineCodes.InputsNotAllowed);
        ContractEngineDispatchService.Validate(rig.Request(runId, "markup") with { OpenSource = null }).Should().Be(ContractEngineCodes.SourceRequired);
    }

    [Fact]
    public async Task LibraryGrid_EveryStagedNameIsOneThePythonWrapperAccepts()
    {
        // The wrapper's plan (engines.py library_grid_inputs): topics.json, reviews/NAME.review.json, clauses/NAME.clauses.json,
        // NAME one plain file name of at most 200 characters with no leading dot, separator or control character.
        var rig = new ContractEngineRig();
        var runId = rig.NewRun();
        var request = rig.Request(runId, LibraryGrid) with
        {
            Reviews = [new ContractEngineInputFile(new string('a', 150), ContractEngineRig.Json("r")), new ContractEngineInputFile("A.b-c_d", ContractEngineRig.Json("r"))],
        };

        (await rig.Dispatch.DispatchAsync(request, CancellationToken.None)).Status.Should().Be(ContractEngineDispatchStatus.Dispatched);

        var prefix = $"{runId:D}/in/library-grid/1/";
        foreach (var name in rig.Bed.Blobs.Names.Select(n => n.Name).Where(n => n.StartsWith(prefix, StringComparison.Ordinal)))
        {
            var rel = name[prefix.Length..];
            if (rel == "topics.json")
            {
                continue;
            }

            var (folder, _, leaf) = rel.Partition('/');
            (folder, leaf).Should().Match<(string, string)>(t =>
                (t.Item1 == "reviews" && t.Item2.EndsWith(".review.json", StringComparison.Ordinal))
                || (t.Item1 == "clauses" && t.Item2.EndsWith(".clauses.json", StringComparison.Ordinal)));
            leaf.Length.Should().BeLessThanOrEqualTo(200);
            leaf[0].Should().NotBe('.');
            leaf.Should().NotContainAny("/", "\\", ":", "*", "?", "\"", "<", ">", "|");
        }
    }

    [Fact]
    public async Task LibraryGrid_AtTheLimits_IsAccepted_25ReviewsAnd25ClausesAndTwoMegabytesAFile()
    {
        var rig = new ContractEngineRig();
        var runId = rig.NewRun();
        var two = new byte[(int)ContractEngineLimits.MaxLibraryGridFileBytes];
        Array.Fill(two, (byte)'x');
        var request = rig.Request(runId, LibraryGrid) with
        {
            TopicsJson = two,
            Reviews = Enumerable.Range(0, 25).Select(i => new ContractEngineInputFile($"r{i}", ContractEngineRig.Json("r"))).ToList(),
            Clauses = Enumerable.Range(0, 25).Select(i => new ContractEngineInputFile($"r{i}", ContractEngineRig.Json("c"))).ToList(),
        };

        (await rig.Dispatch.DispatchAsync(request, CancellationToken.None)).Status.Should().Be(ContractEngineDispatchStatus.Dispatched);

        rig.Bed.Blobs.Names.Count(n => n.Name.Contains("/reviews/")).Should().Be(25);
        rig.Bed.Blobs.Names.Count(n => n.Name.Contains("/clauses/")).Should().Be(25);
    }

    [Fact]
    public async Task LibraryGrid_TotalAtTheTenMegabyteLimit_IsAccepted_AndOneByteOverIsRefused()
    {
        var rig = new ContractEngineRig();
        var two = (int)ContractEngineLimits.MaxLibraryGridFileBytes;
        byte[] Filled(int length) => Enumerable.Repeat((byte)'x', length).ToArray();
        // topics (2 MB) + 4 reviews (2 MB each) = 10 MB exactly
        ContractEngineDispatchRequest Grid(Guid run, int lastReviewLength) => rig.Request(run, LibraryGrid) with
        {
            TopicsJson = Filled(two),
            Reviews =
            [
                new ContractEngineInputFile("a", Filled(two)),
                new ContractEngineInputFile("b", Filled(two)),
                new ContractEngineInputFile("c", Filled(two)),
                new ContractEngineInputFile("d", Filled(lastReviewLength)),
            ],
            Clauses = [],
        };

        (await rig.Dispatch.DispatchAsync(Grid(rig.NewRun(), two), CancellationToken.None)).Status.Should().Be(ContractEngineDispatchStatus.Dispatched);

        var over = rig.NewRun();
        var overRequest = Grid(over, two) with { Clauses = [new ContractEngineInputFile("e", Filled(1))] };
        var refused = await rig.Dispatch.DispatchAsync(overRequest, CancellationToken.None);
        refused.Should().Be(new ContractEngineDispatchResult(ContractEngineDispatchStatus.InputInvalid, Code: ContractEngineCodes.InputTotalSize));
        rig.Dataverse.NodeRows(over).Should().BeEmpty();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Markup_StagesTheSourceAndTheOptionalClauseTopics_WhereTheEngineJobLooksForThem(bool withClauseTopics)
    {
        var rig = new ContractEngineRig();
        var runId = rig.NewRun();
        var topics = ContractEngineRig.Json("clause topics");
        var request = rig.Request(runId, "markup", attempt: 2) with { ClauseTopicsJson = withClauseTopics ? topics : null };

        (await rig.Dispatch.DispatchAsync(request, CancellationToken.None)).Status.Should().Be(ContractEngineDispatchStatus.Dispatched);

        var names = rig.Bed.Blobs.Names.Select(n => n.Name).ToList();
        names.Should().Contain($"{runId:D}/in/source.docx");
        if (withClauseTopics)
        {
            names.Should().Contain($"{runId:D}/in/markup/2/clause-topics.json");
            Staged(rig, $"{runId:D}/in/markup/2/clause-topics.json").Should().Equal(topics);
        }
        else
        {
            names.Should().NotContain(n => n.EndsWith("clause-topics.json", StringComparison.Ordinal));
        }

        rig.Bed.SourceOpens.Should().Be(1);
    }

    [Fact]
    public async Task ReviewSegment_StagesOnlyTheSource_AtTheSharedSourcePath()
    {
        var rig = new ContractEngineRig();
        var runId = rig.NewRun();

        (await rig.Dispatch.DispatchAsync(rig.Request(runId, "review-segment"), CancellationToken.None)).Status.Should().Be(ContractEngineDispatchStatus.Dispatched);

        rig.Bed.Blobs.Names.Select(n => n.Name).Should().BeEquivalentTo($"{runId:D}/in/source.docx", $"{runId:D}/in/dispatch/review-segment/1.json");
    }

    // ---------------------------------------------------------------------------------------------------------------------------
    // Validation: refused before anything is written, staged or sent
    // ---------------------------------------------------------------------------------------------------------------------------

    public static IEnumerable<object[]> Refusals()
    {
        var big = (int)ContractEngineLimits.MaxLibraryGridFileBytes + 1;
        string[] reviewNames(int n) => Enumerable.Range(0, n).Select(i => $"r{i}").ToArray();

        yield return Case("no topics", LibraryGrid, r => r with { TopicsJson = null }, ContractEngineCodes.InputsMissing);
        yield return Case("no reviews", LibraryGrid, r => r with { Reviews = [] }, ContractEngineCodes.InputsMissing);
        yield return Case("26 reviews", LibraryGrid, r => r with { Reviews = reviewNames(26).Select(n => new ContractEngineInputFile(n, ContractEngineRig.Json("r"))).ToList() }, ContractEngineCodes.InputTooMany);
        yield return Case("26 clauses", LibraryGrid, r => r with { Clauses = reviewNames(26).Select(n => new ContractEngineInputFile(n, ContractEngineRig.Json("c"))).ToList() }, ContractEngineCodes.InputTooMany);
        yield return Case("topics over 2 MB", LibraryGrid, r => r with { TopicsJson = new byte[big] }, ContractEngineCodes.InputFileSize);
        yield return Case("review over 2 MB", LibraryGrid, r => r with { Reviews = [new ContractEngineInputFile("a", new byte[big])] }, ContractEngineCodes.InputFileSize);
        yield return Case("clauses over 2 MB", LibraryGrid, r => r with { Clauses = [new ContractEngineInputFile("a", new byte[big])] }, ContractEngineCodes.InputFileSize);
        yield return Case("empty review", LibraryGrid, r => r with { Reviews = [new ContractEngineInputFile("a", [])] }, ContractEngineCodes.InputFileSize);
        yield return Case("empty topics", LibraryGrid, r => r with { TopicsJson = [] }, ContractEngineCodes.InputFileSize);
        yield return Case("duplicate review names", LibraryGrid, r => r with { Reviews = [new ContractEngineInputFile("A", ContractEngineRig.Json("r")), new ContractEngineInputFile("a", ContractEngineRig.Json("r"))] }, ContractEngineCodes.InputNameDuplicate);
        yield return Case("duplicate clauses names", LibraryGrid, r => r with { Clauses = [new ContractEngineInputFile("a", ContractEngineRig.Json("c")), new ContractEngineInputFile("a", ContractEngineRig.Json("c"))] }, ContractEngineCodes.InputNameDuplicate);
        foreach (var bad in new[] { "../x", "a/b", "a\\b", ".hidden", "a b", "a:b", "a*", "", "a\u0001b", "café", "a..b", new string('a', 151) })
        {
            yield return Case($"review name '{bad.Replace("\u0001", "\\u0001")}'", LibraryGrid, r => r with { Reviews = [new ContractEngineInputFile(bad, ContractEngineRig.Json("r"))] }, ContractEngineCodes.InputNameInvalid);
        }

        yield return Case("a clauses name with a path", LibraryGrid, r => r with { Clauses = [new ContractEngineInputFile("x/y", ContractEngineRig.Json("c"))] }, ContractEngineCodes.InputNameInvalid);
        yield return Case("library-grid given a source", LibraryGrid, r => r with { OpenSource = _ => Task.FromResult<Stream>(new MemoryStream()) }, ContractEngineCodes.InputsNotAllowed);
        yield return Case("library-grid given clause topics", LibraryGrid, r => r with { ClauseTopicsJson = ContractEngineRig.Json("t") }, ContractEngineCodes.InputsNotAllowed);

        yield return Case("export-playbook with no playbook", ExportPlaybook, r => r with { PlaybookJson = null }, ContractEngineCodes.InputsMissing);
        yield return Case("export-playbook with no catalogue", ExportPlaybook, r => r with { CatalogueJson = null }, ContractEngineCodes.InputsMissing);
        yield return Case("export-playbook with only a preface", ExportPlaybook, r => r with { PlaybookJson = null, CatalogueJson = null, PrefaceJson = ContractEngineRig.Json("p") }, ContractEngineCodes.InputsMissing);
        yield return Case("export-playbook playbook over 2 MB", ExportPlaybook, r => r with { PlaybookJson = new byte[big] }, ContractEngineCodes.InputFileSize);
        yield return Case("export-playbook catalogue over 2 MB", ExportPlaybook, r => r with { CatalogueJson = new byte[big] }, ContractEngineCodes.InputFileSize);
        yield return Case("export-playbook preface over 2 MB", ExportPlaybook, r => r with { PrefaceJson = new byte[big] }, ContractEngineCodes.InputFileSize);
        yield return Case("export-playbook empty playbook", ExportPlaybook, r => r with { PlaybookJson = [] }, ContractEngineCodes.InputFileSize);
        yield return Case("export-playbook empty catalogue", ExportPlaybook, r => r with { CatalogueJson = [] }, ContractEngineCodes.InputFileSize);
        yield return Case("export-playbook empty preface", ExportPlaybook, r => r with { PrefaceJson = [] }, ContractEngineCodes.InputFileSize);
        yield return Case("export-playbook over 4 MB in total", ExportPlaybook, r => r with { PlaybookJson = new byte[big - 1], CatalogueJson = new byte[big - 1], PrefaceJson = new byte[1] }, ContractEngineCodes.InputTotalSize);
        yield return Case("export-playbook given a source", ExportPlaybook, r => r with { OpenSource = _ => Task.FromResult<Stream>(new MemoryStream()) }, ContractEngineCodes.InputsNotAllowed);
        yield return Case("export-playbook given clause topics", ExportPlaybook, r => r with { ClauseTopicsJson = ContractEngineRig.Json("t") }, ContractEngineCodes.InputsNotAllowed);
        yield return Case("export-playbook given grid topics", ExportPlaybook, r => r with { TopicsJson = ContractEngineRig.Json("t") }, ContractEngineCodes.InputsNotAllowed);
        yield return Case("export-playbook given reviews", ExportPlaybook, r => r with { Reviews = [new ContractEngineInputFile("a", ContractEngineRig.Json("r"))] }, ContractEngineCodes.InputsNotAllowed);
        yield return Case("library-grid given a playbook", LibraryGrid, r => r with { PlaybookJson = ContractEngineRig.Json("p") }, ContractEngineCodes.InputsNotAllowed);
        yield return Case("library-grid given a preface", LibraryGrid, r => r with { PrefaceJson = ContractEngineRig.Json("p") }, ContractEngineCodes.InputsNotAllowed);
        yield return Case("markup given a playbook", "markup", r => r with { PlaybookJson = ContractEngineRig.Json("p") }, ContractEngineCodes.InputsNotAllowed);
        yield return Case("markup given a catalogue", "markup", r => r with { CatalogueJson = ContractEngineRig.Json("c") }, ContractEngineCodes.InputsNotAllowed);
        yield return Case("review-segment given a preface", "review-segment", r => r with { PrefaceJson = ContractEngineRig.Json("p") }, ContractEngineCodes.InputsNotAllowed);

        yield return Case("markup with no source", "markup", r => r with { OpenSource = null }, ContractEngineCodes.SourceRequired);
        yield return Case("review-segment with no source", "review-segment", r => r with { OpenSource = null }, ContractEngineCodes.SourceRequired);
        yield return Case("markup clause topics over 2 MB", "markup", r => r with { ClauseTopicsJson = new byte[big] }, ContractEngineCodes.InputFileSize);
        yield return Case("markup empty clause topics", "markup", r => r with { ClauseTopicsJson = [] }, ContractEngineCodes.InputFileSize);
        yield return Case("markup given grid inputs", "markup", r => r with { TopicsJson = ContractEngineRig.Json("t") }, ContractEngineCodes.InputsNotAllowed);
        yield return Case("markup given reviews", "markup", r => r with { Reviews = [new ContractEngineInputFile("a", ContractEngineRig.Json("r"))] }, ContractEngineCodes.InputsNotAllowed);
        yield return Case("review-segment given clause topics", "review-segment", r => r with { ClauseTopicsJson = ContractEngineRig.Json("t") }, ContractEngineCodes.InputsNotAllowed);
        yield return Case("review-segment given clauses", "review-segment", r => r with { Clauses = [new ContractEngineInputFile("a", ContractEngineRig.Json("c"))] }, ContractEngineCodes.InputsNotAllowed);

        foreach (var operation in new[] { "segment", "redline", "export_playbook", "Export-Playbook", "summarise", "", "Markup", "markup " })
        {
            yield return Case($"operation '{operation}'", operation, r => r, ContractEngineCodes.OperationUnknown);
        }

        yield return Case("attempt 0", "markup", r => r with { DispatchAttempt = 0 }, ContractEngineCodes.DispatchInvalid);
        yield return Case("attempt 1001", "markup", r => r with { DispatchAttempt = 1001 }, ContractEngineCodes.DispatchInvalid);
        yield return Case("empty run id", "markup", r => r with { RunId = Guid.Empty }, ContractEngineCodes.DispatchInvalid);

        static object[] Case(string name, string operation, Func<ContractEngineDispatchRequest, ContractEngineDispatchRequest> mutate, string code) =>
            [new RefusalCase(name, operation, mutate, code)];
    }

    [Theory]
    [MemberData(nameof(Refusals))]
    public async Task Invalid_IsRefusedWithAClosedCode_BeforeAnythingIsReadWrittenStagedOrSent(RefusalCase refusal)
    {
        var rig = new ContractEngineRig();
        var runId = rig.NewRun();
        var request = refusal.Mutate(rig.Request(runId, ContractEngineOperations.IsKnown(refusal.Operation) ? refusal.Operation : "markup") with { Operation = refusal.Operation });
        if (request.RunId != Guid.Empty)
        {
            request = request with { RunId = runId };
        }

        var result = await rig.Dispatch.DispatchAsync(request, CancellationToken.None);

        result.Should().Be(new ContractEngineDispatchResult(ContractEngineDispatchStatus.InputInvalid, Code: refusal.Code), refusal.Name);
        rig.Dataverse.Queries.Should().BeEmpty("validation precedes every read");
        rig.Dataverse.Created.Should().BeEmpty();
        rig.Bed.Blobs.Names.Should().BeEmpty();
        rig.Bed.Requests.Should().BeEmpty();
        rig.Bed.Timeouts.Should().BeEmpty();
        rig.Bed.SourceOpens.Should().Be(0);
        rig.Dataverse.StatusOf(ContractRunDataverse.RunTable, runId).Should().Be(1, "a refused request does not end the run");
    }

    [Theory]
    [InlineData(false, 1, ContractEngineCodes.RunNotFound)] // a run row that is not a contract review run
    [InlineData(true, 2, ContractEngineCodes.RunNotRunning)]
    [InlineData(true, 3, ContractEngineCodes.RunNotRunning)]
    [InlineData(true, 4, ContractEngineCodes.RunNotRunning)]
    public async Task TheRunMustBeAContractReviewRunThatIsStillRunning(bool review, int state, string code)
    {
        var rig = new ContractEngineRig();
        var runId = review ? rig.Dataverse.SeedReviewRun(state: state) : rig.Dataverse.SeedPlainRun(state: state);

        var result = await rig.Dispatch.DispatchAsync(rig.Request(runId, "markup"), CancellationToken.None);

        result.Should().Be(new ContractEngineDispatchResult(ContractEngineDispatchStatus.InputInvalid, Code: code));
        rig.Dataverse.Created.Should().BeEmpty();
        rig.Bed.Blobs.Names.Should().BeEmpty();
        rig.Bed.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task AnUnknownRunId_IsNotARun_AndWritesNothing()
    {
        var rig = new ContractEngineRig();

        var result = await rig.Dispatch.DispatchAsync(rig.Request(Guid.NewGuid(), "markup"), CancellationToken.None);

        result.Should().Be(new ContractEngineDispatchResult(ContractEngineDispatchStatus.InputInvalid, Code: ContractEngineCodes.RunNotFound));
        rig.Dataverse.Created.Should().BeEmpty();
    }

    // ---------------------------------------------------------------------------------------------------------------------------
    // Failures end the run with an EXISTING failure code and never leave a half dispatch
    // ---------------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task WhenTheDispatchRowCannotBeWritten_NothingIsDispatched_AndTheRunIsEndedFailedWithAnExistingTransientCode()
    {
        var rig = new ContractEngineRig();
        var runId = rig.NewRun();
        rig.Dataverse.FailCreateWhen = e => e.LogicalName == ContractRunDataverse.NodeRunTable;

        var result = await rig.Dispatch.DispatchAsync(rig.Request(runId, LibraryGrid), CancellationToken.None);

        result.Should().Be(new ContractEngineDispatchResult(ContractEngineDispatchStatus.RunFailed, Code: ContractEngineCodes.RowWriteFailed));
        rig.Bed.Blobs.Names.Should().BeEmpty("nothing was staged");
        rig.Bed.Requests.Should().BeEmpty("nothing was sent");
        rig.Bed.Timeouts.Should().BeEmpty();
        var run = rig.Dataverse.Row(ContractRunDataverse.RunTable, runId)!;
        run.GetAttributeValue<OptionSetValue>("sprk_status").Value.Should().Be(3, "the run is ended Failed");
        var code = run.GetAttributeValue<string>("sprk_errorcode");
        code.Should().Be(Sprk.Bff.Api.Services.Ai.ToolErrorCodes.DependencyUnavailable);
        PlaybookFailureCategories.FromCode(code).Should().Be(PlaybookFailureCategories.Transient, "an existing code with an existing category; none was invented");
        PlaybookFailureCategories.All.Should().Contain(PlaybookFailureCategories.FromCode(code));
        rig.Bed.Run.Logs.AllText().Should().NotContain("CONFIDENTIAL");
    }

    [Fact]
    public async Task WhenStagingFails_TheRowIsClosedFailed_TheRunIsEndedFailed_AndNothingIsSent()
    {
        var rig = new ContractEngineRig();
        var runId = rig.NewRun();
        rig.Bed.Blobs.FailOp["create"] = new InvalidOperationException("storage down CONFIDENTIAL-detail");

        var result = await rig.Dispatch.DispatchAsync(rig.Request(runId, LibraryGrid), CancellationToken.None);

        result.Should().Be(new ContractEngineDispatchResult(ContractEngineDispatchStatus.RunFailed, Code: ContractEngineCodes.DispatchFailed));
        EndedFailed(rig, runId, expectedRunCode: Sprk.Bff.Api.Services.Ai.ToolErrorCodes.DependencyUnavailable, rowCode: ContractEngineCodes.DispatchFailed);
        rig.Bed.Requests.Should().BeEmpty();
        rig.Bed.Run.Logs.AllText().Should().NotContain("CONFIDENTIAL", "an exception message is never logged");
    }

    [Fact]
    public async Task WhenTheRequestCannotBeSent_TheRowIsClosedFailed_AndTheRunIsEndedFailed()
    {
        var rig = new ContractEngineRig();
        var runId = rig.NewRun();
        rig.Bed.OnRequest = () => throw new InvalidOperationException("the queue is down");

        var result = await rig.Dispatch.DispatchAsync(rig.Request(runId, "markup"), CancellationToken.None);

        result.Should().Be(new ContractEngineDispatchResult(ContractEngineDispatchStatus.RunFailed, Code: ContractEngineCodes.DispatchFailed));
        EndedFailed(rig, runId, expectedRunCode: Sprk.Bff.Api.Services.Ai.ToolErrorCodes.DependencyUnavailable, rowCode: ContractEngineCodes.DispatchFailed);
    }

    [Fact]
    public async Task WhenNoEngineIsConfiguredOnTheStamp_TheRunIsEndedFailedAsConfiguration_AndNothingIsWrittenStagedOrSent()
    {
        var rig = new ContractEngineRig(engineConfigured: false);
        var runId = rig.NewRun();

        var result = await rig.Dispatch.DispatchAsync(rig.Request(runId, "markup"), CancellationToken.None);

        result.Should().Be(new ContractEngineDispatchResult(ContractEngineDispatchStatus.RunFailed, Code: ContractEngineCodes.NotConfigured));
        rig.Dataverse.NodeRows(runId).Should().BeEmpty();
        rig.Bed.Requests.Should().BeEmpty();
        rig.Bed.Timeouts.Should().BeEmpty();
        var code = rig.Dataverse.Row(ContractRunDataverse.RunTable, runId)!.GetAttributeValue<string>("sprk_errorcode");
        code.Should().Be(PlaybookRunReasonCodes.Unavailable);
        PlaybookFailureCategories.FromCode(code).Should().Be(PlaybookFailureCategories.Configuration);
    }

    [Fact]
    public async Task WhenTheHostHasNoRunRecords_TheResultIsClosed_NotAnException()
    {
        var rig = new ContractEngineRig(withRunStore: false);

        var result = await rig.Dispatch.DispatchAsync(rig.Request(Guid.NewGuid(), "markup"), CancellationToken.None);

        result.Should().Be(new ContractEngineDispatchResult(ContractEngineDispatchStatus.RunFailed, Code: ContractEngineCodes.RunStoreUnavailable));
        rig.Bed.Requests.Should().BeEmpty();
    }

    [Fact]
    public async Task WhenTheRunCannotBeRead_TheResultIsClosed_NotAnException_AndNothingIsWrittenStagedOrSent()
    {
        var rig = new ContractEngineRig();
        var runId = rig.NewRun();
        rig.Dataverse.FailReads = true;

        var result = await rig.Dispatch.DispatchAsync(rig.Request(runId, "markup"), CancellationToken.None);

        result.Should().Be(new ContractEngineDispatchResult(ContractEngineDispatchStatus.RunFailed, Code: ContractEngineCodes.RunStoreUnavailable));
        rig.Dataverse.FailReads = false;
        rig.Dataverse.NodeRows(runId).Should().BeEmpty();
        rig.Bed.Requests.Should().BeEmpty();
        rig.Bed.Timeouts.Should().BeEmpty();
    }

    [Fact]
    public async Task ARepeatOfTheSameDispatch_AfterItWasSent_SendsNothingAgain()
    {
        var rig = new ContractEngineRig();
        var runId = rig.NewRun();
        var request = rig.Request(runId, "markup");

        (await rig.Dispatch.DispatchAsync(request, CancellationToken.None)).Status.Should().Be(ContractEngineDispatchStatus.Dispatched);
        // a second attempt of the same operation uses the next attempt; a repeat of attempt 1 is the dispatcher's own duplicate
        (await rig.Dispatch.DispatchAsync(request, CancellationToken.None)).Status.Should().Be(ContractEngineDispatchStatus.Dispatched);

        rig.Bed.Requests.Should().ContainSingle("the dispatcher's dispatch marker turns the repeat into no request");
        rig.Dataverse.NodeRows(runId).Should().ContainSingle("F1: a repeat dispatch finds the Running row; it never makes a second one");
        rig.Dataverse.Created.Count(e => e.LogicalName == ContractRunDataverse.NodeRunTable).Should().Be(1);
    }

    [Fact]
    public async Task F1_DispatchingTwice_ThenACompletionThenATimeout_LeavesOneRow_AndTheRunAsTheCompletionLeftIt()
    {
        var rig = new ContractEngineRig();
        var runId = rig.NewRun();
        var request = rig.Request(runId, "markup");
        await rig.Dispatch.DispatchAsync(request, CancellationToken.None);
        await rig.Dispatch.DispatchAsync(request, CancellationToken.None);
        var dispatch = new IntakeEngineDispatchId(runId, "markup", 1);
        await rig.Completion.HandleAsync(rig.Bed.CompletionJob(runId, "markup", 1), new IntakeEngineCompletion(dispatch, "completed", null, 0), CancellationToken.None);
        var writes = rig.Dataverse.ConditionalUpdates.Count;

        var timeout = await rig.Timeout.ProcessAsync(rig.Bed.Timeouts.First().Job, CancellationToken.None);

        timeout.Status.Should().Be(Sprk.Bff.Api.Services.Jobs.JobStatus.Completed);
        rig.Dataverse.NodeRows(runId).Should().ContainSingle().Which.GetAttributeValue<OptionSetValue>("sprk_status").Value.Should().Be(2);
        rig.Dataverse.StatusOf(ContractRunDataverse.RunTable, runId).Should().Be(1, "the completion left the run Running");
        rig.Dataverse.ConditionalUpdates.Count.Should().Be(writes, "the late timeout writes nothing");
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    public async Task F1_ARepeatOfAnAttemptThatAlreadyEnded_IsRefused_NoNewRow_NothingStagedOrSent_AndTheRunIsEndedFailed(int rowStatus)
    {
        var rig = new ContractEngineRig();
        var runId = rig.NewRun();
        rig.Dataverse.SeedEngineRow(runId, "engine:markup@1", rowStatus);

        var result = await rig.Dispatch.DispatchAsync(rig.Request(runId, "markup"), CancellationToken.None);

        result.Should().Be(new ContractEngineDispatchResult(ContractEngineDispatchStatus.RunFailed, Code: ContractEngineCodes.DispatchAlreadyEnded));
        rig.Dataverse.NodeRows(runId).Should().ContainSingle();
        rig.Dataverse.Created.Should().BeEmpty();
        rig.Bed.Blobs.Names.Should().BeEmpty();
        rig.Bed.Requests.Should().BeEmpty();
        rig.Dataverse.StatusOf(ContractRunDataverse.RunTable, runId).Should().Be(3);
        rig.Dataverse.Row(ContractRunDataverse.RunTable, runId)!.GetAttributeValue<string>("sprk_errorcode").Should().Be(Sprk.Bff.Api.Services.Ai.NodeErrorCodes.InternalError);
    }

    [Fact]
    public async Task F2_AStaleRunningRun_IsRefusedAsNotRunning_NothingWrittenStagedOrSent()
    {
        var rig = new ContractEngineRig();
        var now = rig.Bed.Run.Time.GetUtcNow().UtcDateTime;
        var fresh = rig.Dataverse.SeedReviewRun(modifiedOn: now.AddMinutes(-30));
        var stale = rig.Dataverse.SeedReviewRun(modifiedOn: now.AddMinutes(-90));

        (await rig.Dispatch.DispatchAsync(rig.Request(fresh, "markup"), CancellationToken.None)).Status.Should().Be(ContractEngineDispatchStatus.Dispatched);
        var result = await rig.Dispatch.DispatchAsync(rig.Request(stale, "markup"), CancellationToken.None);

        result.Should().Be(new ContractEngineDispatchResult(ContractEngineDispatchStatus.InputInvalid, Code: ContractEngineCodes.RunNotRunning));
        rig.Dataverse.NodeRows(stale).Should().BeEmpty();
        rig.Bed.Requests.Should().ContainSingle("only the fresh run's request");
    }

    [Fact]
    public async Task K6_NullReviewsOrClauses_AreTreatedAsEmpty_NeverANullReferenceException()
    {
        var rig = new ContractEngineRig();
        var runId = rig.NewRun();
        var grid = rig.Request(runId, LibraryGrid);

        ContractEngineDispatchService.Validate(grid with { Reviews = null! }).Should().Be(ContractEngineCodes.InputsMissing);
        ContractEngineDispatchService.Validate(grid with { Clauses = null! }).Should().BeNull("clauses are optional");
        ContractEngineDispatchService.Validate(rig.Request(runId, "markup") with { Reviews = null!, Clauses = null! }).Should().BeNull();

        (await rig.Dispatch.DispatchAsync(grid with { Clauses = null! }, CancellationToken.None)).Status.Should().Be(ContractEngineDispatchStatus.Dispatched);
        (await rig.Dispatch.DispatchAsync(grid with { Reviews = null! }, CancellationToken.None)).Should()
            .Be(new ContractEngineDispatchResult(ContractEngineDispatchStatus.InputInvalid, Code: ContractEngineCodes.InputsMissing));
    }

    [Fact]
    public async Task K1_TheKillSwitchLog_NeverCarriesAnUnvalidatedOperation()
    {
        var rig = new ContractEngineRig(enabled: false);

        await rig.Dispatch.DispatchAsync(new ContractEngineDispatchRequest { RunId = Guid.NewGuid(), Operation = "evil\nCONFIDENTIAL-op" }, CancellationToken.None);

        rig.Bed.Run.Logs.AllText().Should().NotContain("CONFIDENTIAL-op").And.Contain("unknown");
    }

    [Fact]
    public async Task F3_WhenTheFirstRunUpdateFails_TheRunIsStillEnded_BySecondAttemptAtTheEnd()
    {
        var rig = new ContractEngineRig();
        var runId = rig.NewRun();
        rig.Bed.OnRequest = () => throw new InvalidOperationException("the queue is down");
        var failures = 0;
        rig.Dataverse.BeforeConditionalUpdate = (entity, id) =>
        {
            if (entity == ContractRunDataverse.RunTable && failures++ == 0)
            {
                rig.Dataverse.ChangeBehindTheBack(entity, id, new Dictionary<string, object> { ["sprk_errormessage"] = "x" });
            }
        };

        await rig.Dispatch.DispatchAsync(rig.Request(runId, "markup"), CancellationToken.None);

        rig.Dataverse.StatusOf(ContractRunDataverse.RunTable, runId).Should().Be(3, "a lost race on the run row is read again and retried");
    }

    [Fact]
    public async Task Logs_CarryTheRunOperationAttemptAndOutcomeOnly_NeverAnInputOrAName()
    {
        var rig = new ContractEngineRig();
        var runId = rig.NewRun();
        var request = rig.Request(runId, LibraryGrid) with
        {
            Reviews = [new ContractEngineInputFile("client-secret-name", Encoding.UTF8.GetBytes("{\"CONFIDENTIAL\":\"text\"}"))],
            Clauses = [],
        };

        await rig.Dispatch.DispatchAsync(request, CancellationToken.None);
        await rig.Dispatch.DispatchAsync(request with { Reviews = [new ContractEngineInputFile("../secret-name", ContractEngineRig.Json("r"))] }, CancellationToken.None);

        var logs = rig.Bed.Run.Logs.AllText();
        logs.Should().Contain(runId.ToString("D")).And.Contain("library-grid");
        logs.Should().NotContain("CONFIDENTIAL").And.NotContain("client-secret-name").And.NotContain("secret-name");
    }

    // ---------------------------------------------------------------------------------------------------------------------------
    // Helpers
    // ---------------------------------------------------------------------------------------------------------------------------

    private static int RunningRows(ContractEngineRig rig, Guid runId) =>
        rig.Dataverse.NodeRows(runId).Count(r => r.GetAttributeValue<OptionSetValue>("sprk_status").Value == 1);

    private static byte[] Staged(ContractEngineRig rig, string name) => rig.Bed.Blobs.Get(EngineBed.Container, name)!.Content;

    private static void EndedFailed(ContractEngineRig rig, Guid runId, string expectedRunCode, string rowCode)
    {
        var row = rig.Dataverse.NodeRows(runId).Should().ContainSingle().Which;
        row.GetAttributeValue<OptionSetValue>("sprk_status").Value.Should().Be(3, "the dispatch row is closed Failed, never left Running");
        row.GetAttributeValue<string>("sprk_errormessage").Should().Be(rowCode);
        var run = rig.Dataverse.Row(ContractRunDataverse.RunTable, runId)!;
        run.GetAttributeValue<OptionSetValue>("sprk_status").Value.Should().Be(3);
        run.GetAttributeValue<string>("sprk_errorcode").Should().Be(expectedRunCode);
    }

    public sealed record RefusalCase(string Name, string Operation, Func<ContractEngineDispatchRequest, ContractEngineDispatchRequest> Mutate, string Code)
    {
        public override string ToString() => Name;
    }
}

internal static class StringPartitionExtensions
{
    /// <summary>Splits at the first <paramref name="separator"/>: (before, separator, after).</summary>
    public static (string Before, string Separator, string After) Partition(this string value, char separator)
    {
        var index = value.IndexOf(separator);
        return index < 0 ? (value, string.Empty, string.Empty) : (value[..index], separator.ToString(), value[(index + 1)..]);
    }
}
