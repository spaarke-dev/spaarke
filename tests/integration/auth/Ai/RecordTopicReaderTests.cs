// AUTH — the caller-scoped read of a record's persisted Insights topic value (spaarkeai-mcp-bff-api-r2 task 032a; spec FR-10; ADR-028 A10, ADR-013).
// KEEP path: auth (the read is the caller's: their own Dataverse context, their own rights, fail-closed).
//
// WHAT RUNS: the REAL RecordTopicReader and the REAL TopicRegistryTtlLookup over MatterSummaryWorld's boundary doubles (the scripted caller
// Dataverse client, the rights probe, the registry source, FakeTimeProvider). Each test names the rule it proves. The tool's own answers are
// in GetMatterSummaryToolTests; the envelope parse is in RecordTopicParseTests.

using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Models.Ai.PublicContracts;
using Sprk.Bff.Api.Tests.Api.Mcp.MatterSummary;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.Auth.Ai;

public sealed class RecordTopicReaderTests
{
    private const string Topic = MatterSummaryWorld.TopicName;

    private static async Task<RecordTopicReadResult> ReadAsync(MatterSummaryWorld world, Guid matterId, HttpContext? http = null) =>
        await world.Reader.ReadAsync(http ?? MatterSummaryWorld.CallerContext(), Topic, MatterSummaryWorld.MatterEntity, matterId, CancellationToken.None);

    // ---- freshness against the registry TTL ----------------------------------------------------------------------------------------

    [Theory(DisplayName = "032a freshness: generatedAt against the registry TTL (60 min): inside is Fresh, past it is Stale")]
    [InlineData(1, RecordTopicReadState.Fresh)]
    [InlineData(59, RecordTopicReadState.Fresh)]
    [InlineData(60, RecordTopicReadState.Fresh)]
    [InlineData(61, RecordTopicReadState.Stale)]
    [InlineData(600, RecordTopicReadState.Stale)]
    public async Task State_FollowsTheRegistryTtl(int ageMinutes, RecordTopicReadState expected)
    {
        var world = new MatterSummaryWorld(registryTtlMinutes: 60);
        var matterId = Guid.NewGuid();
        world.Dataverse.Matter(matterId, MatterSummaryWorld.Envelope(MatterSummaryWorld.Now.AddMinutes(-ageMinutes), "S", "T"));

        var read = await ReadAsync(world, matterId);

        read.State.Should().Be(expected);
        read.Summary.Should().Be("S");
        read.Tldr.Should().Equal("T");
        read.GeneratedAt.Should().Be(MatterSummaryWorld.Now.AddMinutes(-ageMinutes));
    }

    [Fact(DisplayName = "032a freshness: the TTL is the registry's, not a constant (a 5 minute row makes a 10 minute value Stale)")]
    public async Task State_UsesTheRegistryRowsTtl()
    {
        var world = new MatterSummaryWorld(registryTtlMinutes: 5);
        var matterId = Guid.NewGuid();
        world.Dataverse.Matter(matterId, MatterSummaryWorld.Envelope(MatterSummaryWorld.Now.AddMinutes(-10), "S"));

        (await ReadAsync(world, matterId)).State.Should().Be(RecordTopicReadState.Stale);
    }

    [Fact(DisplayName = "032a freshness: an envelope with no valid date, plain text and malformed JSON are Stale with their text; an empty column is Missing")]
    public async Task UndatedValues_AreStale_AndAnEmptyColumnIsMissing()
    {
        var world = new MatterSummaryWorld();
        var plain = Guid.NewGuid();
        var malformed = Guid.NewGuid();
        var undated = Guid.NewGuid();
        var empty = Guid.NewGuid();
        var blank = Guid.NewGuid();
        world.Dataverse.Matter(plain, "legacy text");
        world.Dataverse.Matter(malformed, "{\"schemaVersion\": \"1.0\", \"payload\": {");
        world.Dataverse.Matter(undated, """{"schemaVersion":"1.0","generatedAt":"not a date","payload":{"summary":"S","tldr":["T"]}}""");
        world.Dataverse.Matter(empty, null);
        world.Dataverse.Matter(blank, "  \n ");

        var plainRead = await ReadAsync(world, plain);
        var malformedRead = await ReadAsync(world, malformed);
        var undatedRead = await ReadAsync(world, undated);

        plainRead.Should().BeEquivalentTo(new RecordTopicReadResult(RecordTopicReadState.Stale, [], "legacy text", null, false));
        malformedRead.State.Should().Be(RecordTopicReadState.Stale);
        malformedRead.Summary.Should().Be("{\"schemaVersion\": \"1.0\", \"payload\": {");
        malformedRead.GeneratedAt.Should().BeNull();
        undatedRead.State.Should().Be(RecordTopicReadState.Stale);
        undatedRead.Summary.Should().Be("S");
        undatedRead.GeneratedAt.Should().BeNull();
        (await ReadAsync(world, empty)).State.Should().Be(RecordTopicReadState.Missing);
        (await ReadAsync(world, blank)).State.Should().Be(RecordTopicReadState.Missing);
    }

    // ---- as the caller: 403 and 404 are one answer, and the rights question follows the read -----------------------------------------

    [Theory(DisplayName = "032a ADR-028 A10: a record the caller may not read (403) or that does not exist (404) is NotFound, and rights are never asked")]
    [InlineData(403)]
    [InlineData(404)]
    public async Task AnUnreadableOrMissingRecord_IsNotFound_AndNeverReachesTheRightsQuestion(int status)
    {
        var world = new MatterSummaryWorld();
        var matterId = Guid.NewGuid();
        world.Dataverse.MatterAnswers(matterId, status);
        world.Probe.Grant(matterId, AccessRights.Read | AccessRights.Write); // even a probe that would say yes is never asked

        var read = await ReadAsync(world, matterId);

        read.Should().Be(RecordTopicReadResult.NotFound);
        read.CanGenerate.Should().BeFalse();
        world.Probe.Questions.Should().BeEmpty("the existence of an unreadable record is not probed (no timing or answer oracle)");
    }

    [Fact(DisplayName = "032a ADR-028 A10: only Write makes CanGenerate true, and it is asked for Stale and Missing only, with the caller's bearer")]
    public async Task CanGenerate_IsTheCallersWriteRight_AskedOnlyWhereItMatters()
    {
        var world = new MatterSummaryWorld();
        var fresh = Guid.NewGuid();
        var staleRead = Guid.NewGuid();
        var staleWrite = Guid.NewGuid();
        var missingNone = Guid.NewGuid();
        world.Dataverse.Matter(fresh, MatterSummaryWorld.Envelope(MatterSummaryWorld.Now.AddMinutes(-1), "S"));
        world.Dataverse.Matter(staleRead, "text");
        world.Dataverse.Matter(staleWrite, "text");
        world.Dataverse.Matter(missingNone, null);
        world.Probe.Grant(fresh, AccessRights.Read | AccessRights.Write);
        world.Probe.Grant(staleRead, AccessRights.Read);
        world.Probe.Grant(staleWrite, AccessRights.Read | AccessRights.Write);
        var http = MatterSummaryWorld.CallerContext("the-callers-token");

        (await ReadAsync(world, fresh, http)).CanGenerate.Should().BeFalse("a fresh value starts nothing, so the question is skipped");
        (await ReadAsync(world, staleRead, http)).CanGenerate.Should().BeFalse("Read is not Write");
        (await ReadAsync(world, staleWrite, http)).CanGenerate.Should().BeTrue();
        (await ReadAsync(world, missingNone, http)).CanGenerate.Should().BeFalse("no answer is no right (fail closed)");

        world.Probe.Questions.Select(q => q.RecordId).Should().BeEquivalentTo([staleRead, staleWrite, missingNone]);
        world.Probe.Questions.Should().OnlyContain(q => q.Token == "the-callers-token" && q.EntitySet == "sprk_matters");
    }

    [Fact(DisplayName = "032a ADR-028 A10: the host table and column come from the registry row, read as the caller; nothing is app-only")]
    public async Task TheTargetComesFromTheRegistryRow_ReadThroughTheCallersClient()
    {
        var world = new MatterSummaryWorld();
        var matterId = Guid.NewGuid();
        world.Dataverse.Matter(matterId, "x");

        await ReadAsync(world, matterId);

        world.Dataverse.Paths.Should().ContainInOrder(
            "EntityDefinitions(LogicalName='sprk_aitopicregistry')?$select=EntitySetName",
            "sprk_aitopicregistries?$select=sprk_topicname,sprk_mode,sprk_hostentity,sprk_targetfield&$filter=sprk_topicname eq 'matter-summary' and sprk_enabled eq true and statecode eq 0&$orderby=sprk_aitopicregistryid asc",
            "EntityDefinitions(LogicalName='sprk_matter')?$select=EntitySetName",
            $"sprk_matters({matterId:D})?$select=sprk_recordsummary");
    }

    [Fact(DisplayName = "032 review: with two enabled registry rows for the topic on different tables, the read takes the row for the record's table, the row the persister writes by")]
    public async Task TwoRegistryRows_TheHostEntitySelectsTheRow_AsThePersisterDoes()
    {
        var world = new MatterSummaryWorld();
        var rows = MatterSummaryWorld.Rows(
            $$"""{"value":[{"sprk_topicname":"{{Topic}}","sprk_mode":2,"sprk_hostentity":"sprk_project","sprk_targetfield":"sprk_projectsummary"},{"sprk_topicname":"{{Topic}}","sprk_mode":1,"sprk_hostentity":"sprk_matter","sprk_targetfield":"{{MatterSummaryWorld.Column}}"}]}""");
        world.Dataverse.RegistryOverride = rows;
        var matterId = Guid.NewGuid();
        world.Dataverse.Matter(matterId, MatterSummaryWorld.Envelope(MatterSummaryWorld.Now.AddMinutes(-5), "From the matter row"));

        var read = await ReadAsync(world, matterId);

        read.State.Should().Be(RecordTopicReadState.Fresh);
        read.Summary.Should().Be("From the matter row");
        world.Dataverse.Paths.Should().Contain($"sprk_matters({matterId:D})?$select={MatterSummaryWorld.Column}");
        world.Dataverse.Paths.Should().NotContain(p => p.Contains("sprk_project", StringComparison.Ordinal));

        // The persister's own selection over the same rows, for a session hosted on the matter, is the same row.
        var persisterChoice = Sprk.Bff.Api.Services.Ai.TopicRegistryWorkProductPersister.SelectRegistryTarget(
            Sprk.Bff.Api.Services.Ai.TopicRegistryWorkProductPersister.RegistryRows(rows.Body),
            new Sprk.Bff.Api.Models.Ai.Chat.ChatHostContext(MatterSummaryWorld.MatterEntity, matterId.ToString("D")).EntityType);
        (persisterChoice.HostEntity, persisterChoice.TargetField).Should().Be(("sprk_matter", MatterSummaryWorld.Column));
    }

    // ---- faults are not "not found" ----------------------------------------------------------------------------------------------------

    [Fact(DisplayName = "032a faults: a Dataverse failure other than 403 or 404 throws, so it is never read as 'no such matter'")]
    public async Task AServerFault_Throws_NotNotFound()
    {
        var world = new MatterSummaryWorld();
        var matterId = Guid.NewGuid();
        world.Dataverse.MatterAnswers(matterId, 500);

        var act = () => ReadAsync(world, matterId);

        (await act.Should().ThrowAsync<InvalidOperationException>()).Which.Message.Should().NotContain("SECRET", "ADR-015: the status only");
    }

    [Fact(DisplayName = "032a faults: a missing or malformed registry row throws (a catalog error), it is not 'no value'")]
    public async Task ARegistryProblem_Throws()
    {
        var empty = new MatterSummaryWorld();
        empty.Dataverse.RegistryOverride = MatterSummaryWorld.Rows("""{"value":[]}""");
        var malformed = new MatterSummaryWorld();
        malformed.Dataverse.RegistryOverride = MatterSummaryWorld.Rows(
            """{"value":[{"sprk_hostentity":"sprk_matter","sprk_targetfield":"x') or 1 eq 1 or ('"}]}""");
        var matterId = Guid.NewGuid();

        await ((Func<Task>)(() => ReadAsync(empty, matterId))).Should().ThrowAsync<InvalidOperationException>();
        await ((Func<Task>)(() => ReadAsync(malformed, matterId))).Should().ThrowAsync<InvalidOperationException>();
    }

    [Fact(DisplayName = "032a ADR-028 A10: no signed-in caller (the user client's UserContextRequired) throws UnauthorizedAccess, never an app-only retry")]
    public async Task NoCaller_Throws()
    {
        var world = new MatterSummaryWorld();
        world.Dataverse.RegistryOverride = DataverseUserResponse.Fail(401, DataverseUserClientErrorCodes.UserContextRequired, "no user");

        var act = () => ReadAsync(world, Guid.NewGuid(), new DefaultHttpContext());

        await act.Should().ThrowAsync<UnauthorizedAccessException>();
    }

    [Fact(DisplayName = "032a an empty record id is NotFound without reading anything")]
    public async Task AnEmptyId_IsNotFound_WithNoRead()
    {
        var world = new MatterSummaryWorld();

        (await ReadAsync(world, Guid.Empty)).Should().Be(RecordTopicReadResult.NotFound);
        world.Dataverse.Paths.Should().BeEmpty();
    }
}
