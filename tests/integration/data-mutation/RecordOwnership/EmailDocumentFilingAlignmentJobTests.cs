// KEEP path classification (ADR-038 §2 + tests/CLAUDE.md):
//   - Category: `data-mutation`
//   - Path:     `tests/integration/data-mutation/RecordOwnership/**`
//   - Justification: spaarkeai-word-add-in-r1 task 158 (uac-r2 binding conditions j and l; owner rulings 2026-12-06) — the
//     scheduled tick that retries EVERY communication carrying the email-document mirror's retry marker, whenever it was last
//     modified, in id order after a per-instance cursor, capped per run, with the stale-marker Warning, the emergency stop and
//     the result report (retried, aligned, stillPending, invalid, stale).
//
// The PRODUCTION job runs the REAL mirror over EmailFilingMirrorWorld (Dataverse, the index queue and the caller's rights are
// the only doubles, ADR-038 §4); the job's listing is answered from the world's communications by the query's own conditions.

using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Spaarke.Scheduling;
using Sprk.Bff.Api.Infrastructure.DI;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Communication.Engine;
using Sprk.Bff.Api.Tests.Services.Communication;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;
using static Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership.EmailFilingMirrorWorld;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership;

public sealed class EmailDocumentFilingAlignmentJobTests
{
    /// <summary>Communications that sort BEFORE <see cref="CommunicationId"/> (id order).</summary>
    private static readonly Guid StuckA = Guid.Parse("15415415-0000-4000-8000-000000000101");

    private static readonly Guid StuckB = Guid.Parse("15415415-0000-4000-8000-000000000102");

    private static readonly DateTimeOffset Now = new(2026, 12, 6, 12, 0, 0, TimeSpan.Zero);

    private static EntityReference CommunicationRef => new("sprk_communication", CommunicationId);

    private readonly EmailFilingMirrorWorld _world = new();
    private readonly FakeTimeProvider _time = new(Now);
    private readonly CapturingLogger<EmailDocumentFilingAlignmentJob> _log = new();
    // #3876: the write switch fails closed, so a world that writes says so (a test that reports sets another value).
    private readonly Dictionary<string, string?> _config = new() { [EmailDocumentFilingAlignmentJob.WritesEnabledKey] = "true" };
    private readonly List<Guid> _communications = new();
    private readonly List<QueryExpression> _listings = new();
    private Exception? _listingFault;

    public EmailDocumentFilingAlignmentJobTests()
    {
        // The job's listing: the world's communications, by the query's own conditions (marker not null, id after the cursor),
        // in the query's id order, at its bound — never by recency.
        _world.AppOnly
            .Setup(e => e.RetrieveMultipleAsync(
                It.Is<QueryExpression>(q => q.EntityName == "sprk_communication"
                    && q.Criteria.Conditions.Any(c => c.AttributeName == Marker && c.Operator == ConditionOperator.NotNull)),
                It.IsAny<CancellationToken>()))
            .Returns((QueryExpression query, CancellationToken _) =>
            {
                _listings.Add(query);
                if (_listingFault is not null)
                    return Task.FromException<EntityCollection>(_listingFault);

                var after = query.Criteria.Conditions
                    .Where(c => c.AttributeName == "sprk_communicationid" && c.Operator == ConditionOperator.GreaterThan)
                    .Select(c => (Guid?)c.Values.Single()).SingleOrDefault();
                var rows = _communications
                    .Select(id => _world.Directory.Row("sprk_communication", id))
                    .Where(r => !string.IsNullOrWhiteSpace(r.GetAttributeValue<string>(Marker)))
                    .Where(r => after is null || r.Id.CompareTo(after.Value) > 0)
                    .OrderBy(r => r.Id)
                    .Take(query.TopCount ?? int.MaxValue)
                    .Select(r =>
                    {
                        // The columns the query asks for, as Dataverse answers them (fix round 3: the type and the status too).
                        var copy = new Entity(r.LogicalName, r.Id);
                        foreach (var column in query.ColumnSet.Columns)
                        {
                            if (r.Attributes.TryGetValue(column, out var value))
                                copy[column] = value;
                        }

                        return copy;
                    })
                    .ToList();
                return Task.FromResult(new EntityCollection(rows));
            });
    }

    private static string MarkerOf(DateTime since, Guid[] prior, Guid[]? pending) =>
        EmailDocumentFilingPendingMarker.Serialize(since, prior.Select(MatterRef), pending).Value!;

    /// <summary>C (<see cref="CommunicationId"/>) on <see cref="NewMatter"/> with its .eml still on <see cref="OldMatter"/> and
    /// pending, marked since <paramref name="since"/>.</summary>
    private void MarkedC(DateTime since)
    {
        _world.EmailCommunication(
            ("sprk_regardingmatter", MatterRef(NewMatter)), (Marker, (object)MarkerOf(since, [OldMatter], [Eml])));
        _world.EmlArchive(("sprk_matter", MatterRef(OldMatter)));
        _communications.Add(CommunicationId);
    }

    /// <summary>Another confirmed (Resolved) email communication on the old matter holding <paramref name="marker"/>.</summary>
    private void Marked(Guid id, string marker)
    {
        var filing = ("sprk_regardingmatter", (object)MatterRef(OldMatter));
        _world.Directory.WithRecord("sprk_communication", id, OwnershipDirectory.ChildBu, owningTeam: OwnershipDirectory.ChildTeam,
            extra: new Dictionary<string, object>
            {
                ["sprk_communicationtype"] = new OptionSetValue(100000000),
                ["sprk_associationstatus"] = new OptionSetValue(AssociationStatusCodes.Resolved),
                [filing.Item1] = filing.Item2,
                [Marker] = marker,
            });
        _world.Stamps.Add("sprk_communication", id, filing, ("sprk_accesspermission", new OptionSetValue(Standard)));
        _communications.Add(id);
    }

    private EmailDocumentFilingAlignmentJob NewJob()
    {
        var services = new ServiceCollection();
        services.AddScoped<IGenericEntityService>(_ => _world.AppOnly.Object);
        services.AddScoped(_ => _world.NewMirror());
        var provider = services.BuildServiceProvider();
        return new EmailDocumentFilingAlignmentJob(
            provider.GetRequiredService<IServiceScopeFactory>(),
            new ConfigurationBuilder().AddInMemoryCollection(_config).Build(),
            _time, _log);
    }

    private static async Task<(JobRunResult Result, JsonElement Json)> RunAsync(
        EmailDocumentFilingAlignmentJob job, CancellationToken ct = default)
    {
        var result = await job.ExecuteAsync(
            new JobRunContext(Guid.NewGuid(), "corr-158", JobRunTrigger.Scheduled, new Dictionary<string, object>()), ct);
        return (result, JsonDocument.Parse(result.ResultJson!).RootElement.Clone());
    }

    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════
    // j: every marked communication, whenever it was modified; the cursor and the cap never starve one
    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task ARun_ListsEveryMarkedCommunication_WithNoRecencyCondition_AndRetriesEach()
    {
        MarkedC(Now.UtcDateTime.AddMinutes(-5));
        Marked(StuckA, "{not a marker");

        var (result, json) = await RunAsync(NewJob());

        var query = _listings.Should().ContainSingle().Subject;
        query.Criteria.Conditions.Should().Contain(c =>
            c.AttributeName == EmailDocumentFilingMirror.PendingMarkerColumn && c.Operator == ConditionOperator.NotNull);
        query.Criteria.Conditions.Should().NotContain(c => c.AttributeName.Contains("modifiedon", StringComparison.Ordinal),
            "a marked communication that nobody touched again is the one the retry exists for");
        query.Orders.Should().ContainSingle(o => o.AttributeName == "sprk_communicationid" && o.OrderType == OrderType.Ascending);
        query.TopCount.Should().Be(EmailDocumentFilingAlignmentJob.DefaultMaxPerRun);

        result.Success.Should().BeTrue();
        json.GetProperty("examined").GetInt32().Should().Be(2);
        json.GetProperty("retried").GetInt32().Should().Be(2);
        json.GetProperty("aligned").GetInt32().Should().Be(1);
        json.GetProperty("invalid").GetInt32().Should().Be(1);
        json.GetProperty("stillPending").GetInt32().Should().Be(0);
        json.GetProperty("stale").GetInt32().Should().Be(0);
        json.GetProperty("failed").GetInt32().Should().Be(0);
        json.GetProperty("mode").GetString().Should().Be("apply");
        json.GetProperty("passComplete").GetBoolean().Should().BeTrue();
        Held(_world.Row(Eml), "sprk_matter").Should().Be(NewMatter, "the marked communication's pending document moved");
        _world.CommunicationRow.GetAttributeValue<string>(Marker).Should().BeNull();
    }

    // Fix round 3: a marked C that is not a confirmed email is PARKED — its marker is the repair a later confirm needs.
    [Theory]
    [InlineData(AssociationStatusCodes.Suggested, true, "true")]
    [InlineData(AssociationStatusCodes.PendingReview, true, "true")]
    [InlineData(null, true, "true")]
    [InlineData(AssociationStatusCodes.Resolved, false, "true")]
    [InlineData(AssociationStatusCodes.Suggested, true, null)]
    public async Task AMarkedC_ThatIsNotAConfirmedEmail_IsParked_NotRetried_AndNothingIsWritten(int? status, bool email, string? writes)
    {
        var marker = MarkerOf(Now.UtcDateTime.AddMinutes(-5), [OldMatter], [Eml]);
        _world.EmailCommunication(
            ("sprk_regardingmatter", MatterRef(NewMatter)),
            ("sprk_communicationtype", new OptionSetValue(email ? 100000000 : 100000001)),
            (Marker, (object)marker));
        _world.Directory.Write("sprk_communication", CommunicationId, new Dictionary<string, object?>
        {
            ["sprk_associationstatus"] = status is { } value ? new OptionSetValue(value) : null,
        });
        _world.EmlArchive(("sprk_matter", MatterRef(OldMatter)));
        _communications.Add(CommunicationId);
        _config[EmailDocumentFilingAlignmentJob.WritesEnabledKey] = writes;
        var version = _world.Directory.Version("sprk_communication", CommunicationId);

        var (result, json) = await RunAsync(NewJob());

        result.Success.Should().BeTrue();
        _listings.Should().ContainSingle().Which.ColumnSet.Columns.Should().Contain(["sprk_communicationtype", "sprk_associationstatus"],
            "the run decides parked from the listing, with no read of its own");
        json.GetProperty("examined").GetInt32().Should().Be(1);
        json.GetProperty("parked").GetInt32().Should().Be(1);
        json.GetProperty("retried").GetInt32().Should().Be(0, "a parked row is not retried");
        json.GetProperty("stillPending").GetInt32().Should().Be(0, "parked is not pending");
        json.GetProperty("communications").GetProperty("parked").GetProperty("communicationIds")[0].GetGuid().Should().Be(CommunicationId);
        _world.CommunicationRow.GetAttributeValue<string>(Marker).Should().Be(marker, "the marker is kept for the confirm");
        _world.MarkerWrites.Should().BeEmpty();
        _world.DocumentWrites.Should().BeEmpty();
        _world.Directory.Version("sprk_communication", CommunicationId).Should().Be(version, "no write of C at all");
        Held(_world.Row(Eml), "sprk_matter").Should().Be(OldMatter);
    }

    [Theory]
    [InlineData(true)] // the marker also carries a re-file's prior and pending
    [InlineData(false)] // entries only
    public async Task Round6_Item4_AParkedC_HoldingUnfiledAtCreateEntries_HasThemConsumedByTheRun_AndNothingElseChanges(bool reFilePending)
    {
        // Uac-r2 Q1 limit 3: the run skips a parked C before any retry, so its entries were never consumed. They are now — only
        // they leave the marker (one conditional write); its time, prior and pending stay; no document and nothing else is written.
        var since = Now.UtcDateTime.AddMinutes(-5);
        var first = Guid.Parse("15415415-0000-4000-8000-0000000006a1");
        var second = Guid.Parse("15415415-0000-4000-8000-0000000006a2");
        var entries = new Dictionary<Guid, string> { [first] = "0123456789abcdef", [second] = "fedcba9876543210" };
        var marker = EmailDocumentFilingPendingMarker.Serialize(
            since, reFilePending ? [MatterRef(OldMatter)] : [], reFilePending ? [Eml] : [], entries).Value!;
        _world.EmailCommunication(("sprk_regardingmatter", MatterRef(NewMatter)), (Marker, (object)marker));
        _world.Directory.Write("sprk_communication", CommunicationId, new Dictionary<string, object?>
        {
            ["sprk_associationstatus"] = new OptionSetValue(AssociationStatusCodes.Suggested),
        });
        _world.EmlArchive(("sprk_matter", MatterRef(OldMatter)));
        _communications.Add(CommunicationId);

        var (result, json) = await RunAsync(NewJob());

        result.Success.Should().BeTrue();
        json.GetProperty("parked").GetInt32().Should().Be(1, "still parked");
        json.GetProperty("retried").GetInt32().Should().Be(0);
        _world.MarkerWrites.Should().ContainSingle("one conditional write that removes the entries");
        _world.DocumentWrites.Should().BeEmpty();
        Held(_world.Row(Eml), "sprk_matter").Should().Be(OldMatter);
        var stored = _world.CommunicationRow.GetAttributeValue<string>(Marker);
        if (reFilePending)
        {
            var left = EmailDocumentFilingPendingMarker.Parse(stored);
            left.State.Should().Be(EmailDocumentFilingPendingMarker.MarkerState.Valid, "the parked marker stays for the confirm");
            left.Created.Should().BeEmpty("consumed");
            left.Since.Should().Be(since);
            left.Prior.Select(r => r.Id).Should().Equal(OldMatter);
            left.Pending.Should().Equal(Eml);
        }
        else
        {
            stored.Should().BeNull("nothing but the entries was in it");
        }

        foreach (var document in new[] { first, second })
        {
            _world.MirrorLog.Entries.Should().ContainSingle(e => e.Level == LogLevel.Error && e.Message.Contains("left for the backfill")
                    && e.Message.Contains(document.ToString()) && e.Message.Contains("communication_not_confirmed"),
                "one Error per document consumed unfiled, ids and a reason only");
        }
    }

    [Fact]
    public async Task Round6_Item4_AParkedC_InReportMode_KeepsItsEntries_NothingIsWritten()
    {
        var entries = new Dictionary<Guid, string> { [Guid.Parse("15415415-0000-4000-8000-0000000006a1")] = "0123456789abcdef" };
        var marker = EmailDocumentFilingPendingMarker.Serialize(Now.UtcDateTime.AddMinutes(-5), [], [], entries).Value!;
        _world.EmailCommunication(("sprk_regardingmatter", MatterRef(NewMatter)), (Marker, (object)marker));
        _world.Directory.Write("sprk_communication", CommunicationId, new Dictionary<string, object?>
        {
            ["sprk_associationstatus"] = new OptionSetValue(AssociationStatusCodes.Suggested),
        });
        _communications.Add(CommunicationId);
        _config[EmailDocumentFilingAlignmentJob.WritesEnabledKey] = null;

        await RunAsync(NewJob());

        _world.MarkerWrites.Should().BeEmpty("report mode writes nothing");
        _world.CommunicationRow.GetAttributeValue<string>(Marker).Should().Be(marker);
    }

    [Fact]
    public async Task TheRetry_OfAMarkedCThatIsNoLongerConfirmed_IsParked_WithNoSession_AndNoWrite()
    {
        // The row was Resolved when the run listed it; an Undo landed before its retry. The mirror's retry parks it itself:
        // no session (not even C's Access Permission refresh), no write of C, its marker or a document.
        MarkedC(Now.UtcDateTime.AddMinutes(-5));
        _world.Directory.Write("sprk_communication", CommunicationId, new Dictionary<string, object?>
        {
            ["sprk_associationstatus"] = new OptionSetValue(AssociationStatusCodes.Suggested),
        });
        var marker = _world.CommunicationRow.GetAttributeValue<string>(Marker);
        var version = _world.Directory.Version("sprk_communication", CommunicationId);

        var outcome = await _world.NewMirror().RetryMarkedAsync(CommunicationId, CancellationToken.None);

        outcome.Should().Be(EmailDocumentFilingMirror.MarkerRetryOutcome.Parked);
        _world.MarkerWrites.Should().BeEmpty();
        _world.DocumentWrites.Should().BeEmpty();
        _world.Directory.Version("sprk_communication", CommunicationId).Should().Be(version);
        _world.CommunicationRow.GetAttributeValue<string>(Marker).Should().Be(marker);
    }

    [Fact]
    public async Task TheCursorMovesPastAStuckCommunication_SoItNeverStarvesTheOthers_AndThePassStartsAgainAtTheEnd()
    {
        MarkedC(Now.UtcDateTime.AddMinutes(-5));
        Marked(StuckA, "{not a marker");
        _config[EmailDocumentFilingAlignmentJob.MaxPerRunKey] = "1";
        var job = NewJob();

        var first = (await RunAsync(job)).Json;
        var second = (await RunAsync(job)).Json;
        var third = (await RunAsync(job)).Json;
        var fourth = (await RunAsync(job)).Json;

        first.GetProperty("endAt").GetGuid().Should().Be(StuckA, "id order: the stuck one is first");
        first.GetProperty("invalid").GetInt32().Should().Be(1);
        first.GetProperty("passComplete").GetBoolean().Should().BeFalse();
        second.GetProperty("startAfter").GetGuid().Should().Be(StuckA);
        second.GetProperty("endAt").GetGuid().Should().Be(CommunicationId, "the stuck row did not hold the run on itself");
        second.GetProperty("aligned").GetInt32().Should().Be(1);
        third.GetProperty("examined").GetInt32().Should().Be(0);
        third.GetProperty("passComplete").GetBoolean().Should().BeTrue("a listing past the end completes the pass");
        fourth.TryGetProperty("startAfter", out var start).Should().BeTrue();
        start.ValueKind.Should().Be(JsonValueKind.Null, "the next pass starts at the top");
        fourth.GetProperty("endAt").GetGuid().Should().Be(StuckA, "the stuck marker is still there to be reported");
        _listings.Select(q => q.TopCount).Should().OnlyContain(n => n == 1);
    }

    [Fact]
    public async Task ABatchAboveTheCeiling_IsClamped_AndASetBatchIsHonoured()
    {
        _config[EmailDocumentFilingAlignmentJob.MaxPerRunKey] = "100000";

        var (_, json) = await RunAsync(NewJob());

        json.GetProperty("batch").GetProperty("effective").GetInt32().Should().Be(EmailDocumentFilingAlignmentJob.MaxPerRunCeiling);
        json.GetProperty("batch").GetProperty("clamped").GetBoolean().Should().BeTrue();
    }

    [Fact]
    public async Task ARunWithNothingToDo_IsASuccess_AndLogsOneHeartbeat()
    {
        var (result, json) = await RunAsync(NewJob());

        result.Success.Should().BeTrue();
        json.GetProperty("examined").GetInt32().Should().Be(0);
        json.GetProperty("passComplete").GetBoolean().Should().BeTrue();
        _log.Entries.Should().ContainSingle(e => e.Level == LogLevel.Information && e.Message.Contains("heartbeat"));
    }

    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════
    // l: a marker older than the retry window is reported, with ids and counts
    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task AMarkerTheRetryCouldNotClear_ThatIsOlderThanTheWindow_IsReportedAsStale_AtWarning_WithItsId()
    {
        MarkedC(Now.UtcDateTime.AddHours(-3));
        _world.BeforeDocumentWrite = id =>
        {
            if (id == Eml)
                _world.Directory.Write("sprk_document", id, new Dictionary<string, object?> { ["sprk_documentdescription"] = "other writer" });
        };

        var (result, json) = await RunAsync(NewJob());

        json.GetProperty("stillPending").GetInt32().Should().Be(1);
        json.GetProperty("stale").GetInt32().Should().Be(1);
        json.GetProperty("communications").GetProperty("stale").GetProperty("communicationIds").EnumerateArray()
            .Select(e => e.GetGuid()).Should().Equal(CommunicationId);
        _log.Entries.Should().Contain(e =>
            e.Level == LogLevel.Warning && e.Message.Contains(CommunicationId.ToString()) && e.Message.Contains("older than 30 minutes"));
        result.Success.Should().BeTrue("a marker that stays is reported, not a failed run");
        _world.CommunicationRow.GetAttributeValue<string>(Marker).Should().NotBeNull();
        EmailDocumentFilingPendingMarker.Parse(_world.CommunicationRow.GetAttributeValue<string>(Marker)).Since
            .Should().Be(Now.UtcDateTime.AddHours(-3), "the retry did not reset when the marker was first set");
    }

    [Fact]
    public async Task AMarkerTheRetryClears_IsNeverReportedAsStale_WhateverItsAge()
    {
        MarkedC(Now.UtcDateTime.AddHours(-3));

        var (_, json) = await RunAsync(NewJob());

        json.GetProperty("aligned").GetInt32().Should().Be(1);
        json.GetProperty("stale").GetInt32().Should().Be(0);
        _log.Entries.Should().NotContain(e => e.Level == LogLevel.Warning);
    }

    [Fact]
    public async Task TheRetryWindowIsConfigurable_AMarkerInsideItIsNotStale()
    {
        _config[EmailDocumentFilingAlignmentJob.WritesEnabledKey] = "false";
        _config[EmailDocumentFilingAlignmentJob.RetryWindowMinutesKey] = "10";
        Marked(StuckA, MarkerOf(Now.UtcDateTime.AddMinutes(-5), [OldMatter], [Eml]));
        Marked(StuckB, MarkerOf(Now.UtcDateTime.AddMinutes(-11), [OldMatter], [Eml]));

        var (_, json) = await RunAsync(NewJob());

        json.GetProperty("stale").GetInt32().Should().Be(1);
        json.GetProperty("communications").GetProperty("stale").GetProperty("communicationIds").EnumerateArray()
            .Select(e => e.GetGuid()).Should().Equal(StuckB);
        json.GetProperty("retryWindowMinutes").GetInt32().Should().Be(10);
    }

    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════
    // The emergency stop: report only
    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task WhenWritesAreOff_TheRunOnlyReports_AndWritesNothing()
    {
        MarkedC(Now.UtcDateTime.AddHours(-3));
        Marked(StuckA, "{not a marker");
        var marker = _world.CommunicationRow.GetAttributeValue<string>(Marker);
        _config[EmailDocumentFilingAlignmentJob.WritesEnabledKey] = "false";

        var (result, json) = await RunAsync(NewJob());

        result.Success.Should().BeTrue();
        json.GetProperty("mode").GetString().Should().Be("report");
        json.GetProperty("writesEnabled").GetBoolean().Should().BeFalse();
        json.GetProperty("retried").GetInt32().Should().Be(0);
        json.GetProperty("aligned").GetInt32().Should().Be(0);
        json.GetProperty("stillPending").GetInt32().Should().Be(1, "the valid marker a run would retry");
        json.GetProperty("invalid").GetInt32().Should().Be(1);
        json.GetProperty("stale").GetInt32().Should().Be(1);
        _world.DocumentWrites.Should().BeEmpty();
        _world.MarkerWrites.Should().BeEmpty();
        Held(_world.Row(Eml), "sprk_matter").Should().Be(OldMatter);
        _world.CommunicationRow.GetAttributeValue<string>(Marker).Should().Be(marker);
        _world.Indexing.Verify(
            i => i.RefreshRefiledDocumentIndexAsync(It.IsAny<RefiledDocumentIndexRequest>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Theory]
    [InlineData("true")]
    [InlineData("True")]
    [InlineData(" true ")]
    public async Task WritesAreOn_OnlyForTrue(string configured)
    {
        MarkedC(Now.UtcDateTime.AddMinutes(-5));
        _config[EmailDocumentFilingAlignmentJob.WritesEnabledKey] = configured;

        var (_, json) = await RunAsync(NewJob());

        json.GetProperty("mode").GetString().Should().Be("apply");
        json.GetProperty("aligned").GetInt32().Should().Be(1);
        _log.Entries.Should().NotContain(e => e.Level == LogLevel.Warning);
    }

    [Theory]
    [InlineData(null, false)]       // absent
    [InlineData("", false)]
    [InlineData("false", false)]
    [InlineData("0", true)]         // #3876: an unrecognised value was read as writes ON
    [InlineData("no", true)]
    [InlineData("off", true)]
    [InlineData("nonsense", true)]
    public async Task WritesAreOff_ForAnyValueButTrue_FailClosed(string? configured, bool unrecognised)
    {
        // #3876 (K10): the switch fails closed. Absent, empty, false or any value that is not true leaves the run reporting only,
        // writing nothing; an unrecognised value is logged at Warning (naming the key, never the value).
        MarkedC(Now.UtcDateTime.AddMinutes(-5));
        _config[EmailDocumentFilingAlignmentJob.WritesEnabledKey] = configured;

        var (_, json) = await RunAsync(NewJob());

        json.GetProperty("mode").GetString().Should().Be("report");
        json.GetProperty("writesEnabled").GetBoolean().Should().BeFalse();
        json.GetProperty("aligned").GetInt32().Should().Be(0);
        _world.DocumentWrites.Should().BeEmpty();
        _world.MarkerWrites.Should().BeEmpty();
        var warnings = _log.Entries.Where(e => e.Level == LogLevel.Warning && e.Message.Contains(EmailDocumentFilingAlignmentJob.WritesEnabledKey));
        if (unrecognised)
            warnings.Should().ContainSingle().Which.Message.Should().NotContain("nonsense", "the value itself is never logged");
        else
            warnings.Should().BeEmpty();
    }

    [Fact]
    public void AnAbsentSwitch_IsLoggedOncePerProcess_AtInformation_NamingTheKey()
    {
        // Fix round 3, item 5: an environment that never set the key sees why the retry only reports. Once per process (this
        // test passes its own once, so other tests' calls cannot use it up), never as a Warning.
        var absent = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>()).Build();
        var once = new EmailDocumentFilingAlignmentJob.Once();

        EmailDocumentFilingAlignmentJob.WritesEnabled(absent, _log, once).Should().BeFalse();
        EmailDocumentFilingAlignmentJob.WritesEnabled(absent, _log, once).Should().BeFalse();

        _log.Entries.Should().ContainSingle(e => e.Level == LogLevel.Information)
            .Which.Message.Should().Be($"Email-document filing: writes are off because {EmailDocumentFilingAlignmentJob.WritesEnabledKey} is not set.");
        _log.Entries.Should().NotContain(e => e.Level >= LogLevel.Warning);
    }

    [Theory]
    [InlineData("")]
    [InlineData("false")]
    [InlineData("true")]
    public void ASetSwitch_LogsNoNotSetLine(string configured)
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { [EmailDocumentFilingAlignmentJob.WritesEnabledKey] = configured }).Build();

        EmailDocumentFilingAlignmentJob.WritesEnabled(config, _log, new EmailDocumentFilingAlignmentJob.Once());

        _log.Entries.Should().NotContain(e => e.Message.Contains("is not set", StringComparison.Ordinal));
    }

    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════
    // Faults: counted, the run goes on; an unreadable listing is a failed run, never "nothing to do"
    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task ARetryThatFaults_IsCounted_NamedInTheLog_AndTheOtherCommunicationsAreStillRetried()
    {
        MarkedC(Now.UtcDateTime.AddMinutes(-5));
        Marked(StuckA, MarkerOf(Now.UtcDateTime.AddMinutes(-5), [OldMatter], [Eml]));
        _world.AppOnly
            .Setup(e => e.RetrieveAsync("sprk_communication", StuckA, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("Dataverse is down for this row"));

        var (result, json) = await RunAsync(NewJob());

        json.GetProperty("failed").GetInt32().Should().Be(1);
        json.GetProperty("aligned").GetInt32().Should().Be(1, "the faulting communication did not stop the run");
        json.GetProperty("status").GetString().Should().Be("partial");
        result.Success.Should().BeFalse();
        _log.Entries.Should().Contain(e => e.Level == LogLevel.Warning && e.Message.Contains(StuckA.ToString()));
    }

    [Fact]
    public async Task AListingThatCannotBeRead_IsAFailedRun_NotNothingToDo()
    {
        _listingFault = new InvalidOperationException("listing failed");

        var (result, json) = await RunAsync(NewJob());

        result.Success.Should().BeFalse();
        json.GetProperty("status").GetString().Should().Be("error");
        json.GetProperty("enumerationFailed").GetBoolean().Should().BeTrue();
        _log.Entries.Should().Contain(e => e.Level == LogLevel.Error);
    }

    [Fact]
    public async Task ACancelledRun_StopsBeforeRetryingAnything_AndSaysSo()
    {
        MarkedC(Now.UtcDateTime.AddMinutes(-5));
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var (result, json) = await RunAsync(NewJob(), cts.Token);

        result.Success.Should().BeFalse();
        json.GetProperty("status").GetString().Should().Be("cancelled");
        _world.DocumentWrites.Should().BeEmpty();
        _world.MarkerWrites.Should().BeEmpty();
    }

    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════
    // Registration: through AddScheduledJob, enabled, every 2 minutes
    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════

    [Fact]
    public void TheJob_IsRegisteredThroughAddScheduledJob_Enabled_EveryTwoMinutes()
    {
        var configuration = new ConfigurationBuilder().Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>(configuration);
        // Enumerating the registrations resolves EVERY scheduled job in the module (the host-wide services other modules register).
        services.AddSingleton(Mock.Of<ICommunicationDataverseService>());
        services.AddSingleton(Mock.Of<IGenericEntityService>());
        services.AddSingleton(Mock.Of<Microsoft.Extensions.Caching.Distributed.IDistributedCache>());
        services.AddSingleton(Mock.Of<Sprk.Bff.Api.Infrastructure.Graph.IGraphClientFactory>());
        services.AddSingleton(new Mock<Azure.Messaging.ServiceBus.ServiceBusClient>().Object);
        services.AddSingleton<Sprk.Bff.Api.Services.Jobs.JobSubmissionService>();
        services.AddCommunicationModule(configuration);
        using var provider = services.BuildServiceProvider();

        var registration = provider.GetServices<ScheduledJobRegistration>()
            .Single(r => r.Job.JobId == EmailDocumentFilingAlignmentJob.JobIdConstant);

        EmailDocumentFilingAlignmentJob.JobIdConstant.Should().Be("email-document-filing-alignment");
        registration.Enabled.Should().BeTrue("it is the standing retry");
        registration.CronSchedule.Should().Be("*/2 * * * *");
        registration.Job.Should().BeOfType<EmailDocumentFilingAlignmentJob>();
    }
}
