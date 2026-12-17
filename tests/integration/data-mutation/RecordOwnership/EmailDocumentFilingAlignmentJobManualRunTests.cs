// KEEP path classification (ADR-038 §2 + tests/CLAUDE.md):
//   - Category: `data-mutation`
//   - Path:     `tests/integration/data-mutation/RecordOwnership/**`
//   - Justification: spaarkeai-word-add-in-r1 task 158 part 2C2 (uac-r2 M8, M9, conditions f-i, m; owner rulings 2026-12-06) — the
//     manual run of the email-document filing job: it walks EMAIL and (#3880) MESSAGE communications in id order after afterId, capped per run, and for
//     each runs the parent-only child stamp and then the fill-empty backfill. Report mode writes nothing; the result carries the
//     per-document decisions, the C-level skips, resumeAfter / passComplete and the enrichment (external path, Restricted,
//     container), ids only.
//
// The PRODUCTION job runs the REAL mirror over EmailFilingMirrorWorld (Dataverse, the index queue and the caller's rights are the
// only doubles, ADR-038 §4); the job's listing is answered from the world's communications by the query's own conditions.

using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Spaarke.Scheduling;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Communication.Engine;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Tests.Services.Communication;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;
using static Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership.EmailFilingMirrorWorld;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership;

public sealed partial class EmailDocumentFilingAlignmentJobManualRunTests
{
    private static readonly Guid Before1 = Guid.Parse("15415415-0000-4000-8000-000000000101");
    private static readonly Guid Before2 = Guid.Parse("15415415-0000-4000-8000-000000000102");
    private static readonly Guid After1 = Guid.Parse("15415415-0000-4000-8000-000000000301");
    private static readonly Guid Chat = Guid.Parse("15415415-0000-4000-8000-000000000302");
    private static readonly Guid Message = Guid.Parse("15415415-0000-4000-8000-000000000103");
    private static readonly Guid Sms = Guid.Parse("15415415-0000-4000-8000-000000000303");
    private static readonly Guid Notification = Guid.Parse("15415415-0000-4000-8000-000000000304");
    private static readonly Guid SubmissionDocument = Guid.Parse("15415415-0000-4000-8000-000000000a02");

    private static readonly DateTimeOffset Now = new(2026, 12, 6, 12, 0, 0, TimeSpan.Zero);

    private static EntityReference CommunicationRef => new("sprk_communication", CommunicationId);

    private static (string, object) LinkedToC => ("sprk_relatedcommunication", CommunicationRef);

    private static EntityReference EmlRef => new("sprk_document", Eml);

    private readonly EmailFilingMirrorWorld _world = new();
    private readonly FakeTimeProvider _time = new(Now);
    private readonly CapturingLogger<EmailDocumentFilingAlignmentJob> _log = new();
    // #3876: the write switch fails closed, so a world that applies says so (a test of the switch sets another value).
    private readonly Dictionary<string, string?> _config = new() { [EmailDocumentFilingAlignmentJob.WritesEnabledKey] = "true" };
    private readonly List<Guid> _communications = new();
    private readonly List<QueryExpression> _listings = new();
    private readonly Dictionary<Guid, ContainerDecision> _containers = new();
    private readonly HashSet<Guid> _grantedMatters = new();
    private Exception? _listingFault;

    public EmailDocumentFilingAlignmentJobManualRunTests()
    {
        // The job's listing: the world's communications by the query's own conditions (type, id after the cursor), in the query's
        // id order, at its bound.
        _world.AppOnly
            .Setup(e => e.RetrieveMultipleAsync(
                It.Is<QueryExpression>(q => q.EntityName == "sprk_communication"
                    && q.Criteria.Conditions.Any(c => c.AttributeName == "sprk_communicationtype" && c.Operator == ConditionOperator.In)),
                It.IsAny<CancellationToken>()))
            .Returns((QueryExpression query, CancellationToken _) =>
            {
                _listings.Add(query);
                if (_listingFault is not null)
                    return Task.FromException<EntityCollection>(_listingFault);

                var types = query.Criteria.Conditions.Single(c => c.AttributeName == "sprk_communicationtype").Values.Cast<int>().ToHashSet();
                var after = query.Criteria.Conditions
                    .Where(c => c.AttributeName == "sprk_communicationid" && c.Operator == ConditionOperator.GreaterThan)
                    .Select(c => (Guid?)c.Values.Single()).SingleOrDefault();
                var rows = _communications
                    .Select(id => _world.Directory.Row("sprk_communication", id))
                    .Where(r => r.GetAttributeValue<OptionSetValue>("sprk_communicationtype")?.Value is { } type && types.Contains(type))
                    .Where(r => after is null || r.Id.CompareTo(after.Value) > 0)
                    .OrderBy(r => r.Id)
                    .Take(query.TopCount ?? int.MaxValue)
                    .Select(r => new Entity(r.LogicalName, r.Id))
                    .ToList();
                return Task.FromResult(new EntityCollection(rows));
            });
    }

    /// <summary>C (<see cref="CommunicationId"/>) filed to <see cref="NewMatter"/>: its .eml, an attachment and a saved child filed to
    /// NOTHING (the child carries no communication link unless <paramref name="childLinked"/>), and a document hand-linked to it.</summary>
    private void CWithEmptyDocuments(string? drive = null, bool childLinked = false)
    {
        var onDrive = drive is null ? Array.Empty<(string, object)>() : new (string, object)[] { ("sprk_graphdriveid", drive) };
        _world.EmailCommunication(("sprk_regardingmatter", MatterRef(NewMatter)));
        _world.EmlArchive(onDrive);
        _world.Document(Attachment, onDrive.Append(EmailAttachmentSource).Append(LinkedToC).ToArray());
        _world.Document(SavedAttachment, onDrive.Append(("sprk_parentdocument", EmlRef))
            .Concat(childLinked ? new[] { LinkedToC } : []).ToArray());
        _world.Document(HandLinked, LinkedToC);
        _communications.Add(CommunicationId);
    }

    private void AddCommunication(Guid id, int type, params (string Column, object Value)[] columns)
    {
        var extra = new Dictionary<string, object> { ["sprk_communicationtype"] = new OptionSetValue(type) };
        foreach (var (column, value) in columns)
            extra[column] = value;
        _world.Directory.WithRecord("sprk_communication", id, OwnershipDirectory.ChildBu, owningTeam: OwnershipDirectory.ChildTeam, extra: extra);
        var stamped = columns.Where(c => c.Value is EntityReference).Append(("sprk_accesspermission", (object)new OptionSetValue(Standard))).ToArray();
        _world.Stamps.Add("sprk_communication", id, stamped);
        _communications.Add(id);
    }

    private EmailDocumentFilingAlignmentJob NewJob(bool pendingOwnerReads = true)
    {
        var sources = new EmailDocumentEnrichmentSources(
            (_, id, _) => Task.FromResult(_grantedMatters.Contains(id)),
            (_, _) => Task.FromResult<Guid?>(null),
            (_, _) => Task.FromResult(false),
            (_, id, _) => Task.FromResult(_containers.GetValueOrDefault(id)
                                          ?? new ContainerDecision(ContainerDecisionOutcome.ResolvedFallback, "drive-a")),
            (_, _, _) => Task.FromResult<int?>(Standard));

        // Round 5e item 2: the pending-owner reads as production composes them (app-only, the shared Secure Record unit rule);
        // round 5f item 2(b): a composition without them.
        if (pendingOwnerReads)
        {
            sources = sources.WithPendingOwnerReads(_world.AppOnly.Object, new ConfigurationBuilder().AddInMemoryCollection(
                new Dictionary<string, string?> { ["SecureRecord:BusinessUnitName"] = OwnershipDirectory.SecureBuName }).Build())
                // Round 6 item 3: the pending-on-Restricted reads as production composes them (app-only, THE mirror's answer).
                .WithPendingRestrictedReads(_world.AppOnly.Object, NullLogger.Instance);
        }

        var services = new ServiceCollection();
        services.AddScoped<IGenericEntityService>(_ => _world.AppOnly.Object);
        services.AddScoped(_ => _world.NewMirror());
        services.AddSingleton(new EmailDocumentBackfillEnrichment(sources, NullLogger<EmailDocumentBackfillEnrichment>.Instance));
        var provider = services.BuildServiceProvider();
        return new EmailDocumentFilingAlignmentJob(
            provider.GetRequiredService<IServiceScopeFactory>(),
            new ConfigurationBuilder().AddInMemoryCollection(_config).Build(),
            _time, _log);
    }

    private static async Task<(JobRunResult Result, JsonElement Json)> ManualAsync(
        EmailDocumentFilingAlignmentJob job, string? mode = "report", Guid? afterId = null, CancellationToken ct = default)
    {
        var run = EmailDocumentFilingManualRun.TryCreate(mode, afterId?.ToString("D"), out _)!;
        var result = await job.ExecuteAsync(
            new JobRunContext(
                Guid.NewGuid(), "corr-158", JobRunTrigger.ManualAdmin,
                new Dictionary<string, object> { [EmailDocumentFilingManualRun.ParameterKey] = run }),
            ct);
        return (result, JsonDocument.Parse(result.ResultJson!).RootElement.Clone());
    }

    private List<string> ThrowOnAnyWrite()
    {
        var attempts = new List<string>();
        _world.AppOnly
            .Setup(e => e.UpdateAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>()))
            .Returns((string table, Guid id, Dictionary<string, object> _, CancellationToken _) =>
            {
                attempts.Add($"UpdateAsync {table} {id}");
                throw new InvalidOperationException("Test: a write was attempted.");
            });
        _world.AppOnly
            .Setup(e => e.UpdateIfRowVersionMatchesAsync(
                It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>()))
            .Returns((string table, Guid id, string _, Dictionary<string, object> _, CancellationToken _) =>
            {
                attempts.Add($"UpdateIfRowVersionMatchesAsync {table} {id}");
                throw new InvalidOperationException("Test: a write was attempted.");
            });
        return attempts;
    }

    private static JsonElement DocumentOf(JsonElement json, Guid communication, Guid document) =>
        json.GetProperty("communications").EnumerateArray().Single(c => c.GetProperty("id").GetGuid() == communication)
            .GetProperty("documents").EnumerateArray().Single(d => d.GetProperty("id").GetGuid() == document);

    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════
    // Report mode writes NOTHING; the same run applied writes
    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task Report_WritesNothing_AndSaysWhatWouldChange()
    {
        CWithEmptyDocuments();
        var attempts = ThrowOnAnyWrite();

        var (result, json) = await ManualAsync(NewJob(), mode: "report");

        attempts.Should().BeEmpty("report mode writes nothing: no document, marker or index job");
        _world.DocumentWrites.Should().BeEmpty();
        _world.MarkerWrites.Should().BeEmpty();
        _world.Directory.ConditionalWrites.Should().BeEmpty();
        _world.Directory.Assignments.Should().BeEmpty();
        _world.Stamps.AccessPermissionWrites.Should().BeEmpty("no restamp");
        _world.Indexing.Verify(
            i => i.RefreshRefiledDocumentIndexAsync(It.IsAny<RefiledDocumentIndexRequest>(), It.IsAny<CancellationToken>()), Times.Never);
        result.Success.Should().BeTrue();
        json.GetProperty("mode").GetString().Should().Be("report");
        json.GetProperty("manual").GetBoolean().Should().BeTrue();
        json.GetProperty("examined").GetInt32().Should().Be(1);
        json.GetProperty("failed").GetInt32().Should().Be(0);
        json.GetProperty("stamp").GetProperty("wouldStamp").GetInt32().Should().Be(1, "the parent-only child");
        json.GetProperty("stamp").GetProperty("stamped").GetInt32().Should().Be(0);
        var backfill = json.GetProperty("backfill");
        backfill.GetProperty("wouldFill").GetInt32().Should().Be(3);
        backfill.GetProperty("filled").GetInt32().Should().Be(0);
        backfill.GetProperty("linkedOnly").GetInt32().Should().Be(1);
        json.GetProperty("passComplete").GetBoolean().Should().BeTrue();
        json.GetProperty("resumeAfter").GetGuid().Should().Be(CommunicationId);
        json.GetProperty("enrichment").GetProperty("definitions").GetProperty("externalPath").GetString().Should().Contain("no is-external flag");
        json.GetProperty("enrichment").GetProperty("definitions").GetProperty("restricted").GetString().Should().Contain("NO Restricted veto");
        var eml = DocumentOf(json, CommunicationId, Eml);
        eml.GetProperty("outcome").GetString().Should().Be("wouldFill");
        eml.GetProperty("eml").GetBoolean().Should().BeTrue();
        eml.GetProperty("table").GetString().Should().Be("sprk_matter");
        eml.GetProperty("column").GetString().Should().Be("sprk_matter");
        eml.GetProperty("owner").GetString().Should().Be("unknown", "report mode cannot ask the owner decision without its write");
        DocumentOf(json, CommunicationId, HandLinked).GetProperty("outcome").GetString().Should().Be("linkedOnly");
        result.ResultJson.Should().NotContain("@", "ids only: no address");
    }

    [Fact]
    public async Task Apply_StampsTheChild_ThenFillsEmptyDocuments_AndNeverWritesCOrItsMarker()
    {
        CWithEmptyDocuments(); // the saved child carries no link of its own: the stamp links it, then the backfill (same run) files it
        var communicationVersion = _world.Directory.Version("sprk_communication", CommunicationId);

        var (result, json) = await ManualAsync(NewJob(), mode: "apply");

        result.Success.Should().BeTrue();
        json.GetProperty("mode").GetString().Should().Be("apply");
        json.GetProperty("stamp").GetProperty("stamped").GetInt32().Should().Be(1);
        json.GetProperty("backfill").GetProperty("filled").GetInt32().Should().Be(3);
        json.GetProperty("backfill").GetProperty("linkedOnly").GetInt32().Should().Be(1);
        Held(_world.Row(SavedAttachment), "sprk_relatedcommunication").Should().Be(CommunicationId);
        foreach (var document in EmailDocuments)
            Held(_world.Row(document), "sprk_matter").Should().Be(NewMatter);
        Held(_world.Row(HandLinked), "sprk_matter").Should().BeNull("a hand-linked document is never filled");
        _world.MarkerWrites.Should().BeEmpty();
        _world.Directory.Version("sprk_communication", CommunicationId).Should().Be(communicationVersion);
        DocumentOf(json, CommunicationId, Eml).GetProperty("outcome").GetString().Should().Be("filled");
    }

    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════
    // The listing: email only, id order after afterId, capped; resumeAfter and passComplete
    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task ARun_ListsEmailAndMessageCommunications_InIdOrder_AndATeamsMessageOrAnotherChatTypeIsNeverCovered()
    {
        // #3880 (owner 2026-12-14): a Message's attachments follow it as an email's do, so the backfill lists Message
        // communications too (EmailDocumentClassifier.HasFollowers). This pin listed Email only before (task 158).
        AddCommunication(Before1, (int)Sprk.Bff.Api.Services.Communication.Models.CommunicationType.Email, ("sprk_regardingmatter", MatterRef(NewMatter)));
        AddCommunication(Message, (int)Sprk.Bff.Api.Services.Communication.Models.CommunicationType.Message, ("sprk_regardingmatter", MatterRef(NewMatter)));
        CWithEmptyDocuments();
        AddCommunication(Chat, (int)Sprk.Bff.Api.Services.Communication.Models.CommunicationType.TeamsMessage);
        AddCommunication(Sms, (int)Sprk.Bff.Api.Services.Communication.Models.CommunicationType.SMS);
        AddCommunication(Notification, (int)Sprk.Bff.Api.Services.Communication.Models.CommunicationType.Notification);

        var (_, json) = await ManualAsync(NewJob());

        var query = _listings.Should().ContainSingle().Subject;
        var type = query.Criteria.Conditions.Should().ContainSingle(c => c.AttributeName == "sprk_communicationtype").Subject;
        type.Operator.Should().Be(ConditionOperator.In);
        type.Values.Cast<int>().Should().BeEquivalentTo(new[]
        {
            (int)Sprk.Bff.Api.Services.Communication.Models.CommunicationType.Email,
            (int)Sprk.Bff.Api.Services.Communication.Models.CommunicationType.Message,
        });
        query.Orders.Should().ContainSingle(o => o.AttributeName == "sprk_communicationid" && o.OrderType == OrderType.Ascending);
        query.TopCount.Should().Be(EmailDocumentFilingAlignmentJob.DefaultManualMaxPerRun);
        json.GetProperty("examined").GetInt32().Should().Be(3, "two emails and a message; a Teams message, an SMS and a notification are not covered");
        json.GetProperty("resumeAfter").GetGuid().Should().Be(CommunicationId);
        var covered = json.GetProperty("communications").EnumerateArray().Select(c => c.GetProperty("id").GetGuid()).ToList();
        covered.Should().NotContain(new[] { Chat, Sms, Notification });
    }

    [Fact]
    public async Task ARun_CoversAMessage_AndFillsItsEmptyAttachment()
    {
        // #3880: a Resolved Message filed to a matter, with a Message Attachment document filed to nothing: the run lists it and
        // the backfill fills the attachment as it would an email's.
        _world.EmailCommunication(
            ("sprk_communicationtype", new OptionSetValue((int)Sprk.Bff.Api.Services.Communication.Models.CommunicationType.Message)),
            ("sprk_regardingmatter", MatterRef(NewMatter)));
        _world.Document(Attachment,
            ("sprk_sourcetype", new OptionSetValue(EmailDocumentClassifier.SourceTypeMessageAttachment)), LinkedToC);
        _communications.Add(CommunicationId);

        var (_, json) = await ManualAsync(NewJob(), mode: "apply");

        json.GetProperty("examined").GetInt32().Should().Be(1, "the message is listed");
        Held(_world.Row(Attachment), "sprk_matter").Should().Be(NewMatter, "its attachment is filled like the message");
    }

    [Fact]
    public async Task TheCap_StopsARunAtItsLastCommunication_AndAfterIdContinuesUntilPassComplete()
    {
        AddCommunication(Before1, 100000000, ("sprk_regardingmatter", MatterRef(NewMatter)));
        AddCommunication(Before2, 100000000, ("sprk_regardingmatter", MatterRef(NewMatter)));
        CWithEmptyDocuments();
        AddCommunication(After1, 100000000, ("sprk_regardingmatter", MatterRef(NewMatter)));
        _config[EmailDocumentFilingAlignmentJob.ManualMaxPerRunKey] = "2";
        var job = NewJob();

        var first = (await ManualAsync(job)).Json;
        var second = (await ManualAsync(job, afterId: first.GetProperty("resumeAfter").GetGuid())).Json;
        var third = (await ManualAsync(job, afterId: second.GetProperty("resumeAfter").GetGuid())).Json;

        first.GetProperty("examined").GetInt32().Should().Be(2);
        first.GetProperty("resumeAfter").GetGuid().Should().Be(Before2);
        first.GetProperty("passComplete").GetBoolean().Should().BeFalse("the cap stopped the run");
        second.GetProperty("afterId").GetGuid().Should().Be(Before2);
        second.GetProperty("resumeAfter").GetGuid().Should().Be(After1);
        second.GetProperty("passComplete").GetBoolean().Should().BeFalse("a full page does not say the listing ended");
        third.GetProperty("examined").GetInt32().Should().Be(0);
        third.GetProperty("passComplete").GetBoolean().Should().BeTrue("a listing that ended before the cap completes the pass");
        _listings.Select(q => q.TopCount).Should().OnlyContain(n => n == 2);
    }

    [Fact]
    public async Task ACapAboveTheCeiling_IsClamped_AndTheReportSaysSo()
    {
        CWithEmptyDocuments();
        _config[EmailDocumentFilingAlignmentJob.ManualMaxPerRunKey] = "100000";

        var (_, json) = await ManualAsync(NewJob());

        _listings.Single().TopCount.Should().Be(EmailDocumentFilingAlignmentJob.ManualMaxPerRunCeiling);
        json.GetProperty("cap").GetProperty("clamped").GetBoolean().Should().BeTrue();
        json.GetProperty("cap").GetProperty("effective").GetInt32().Should().Be(EmailDocumentFilingAlignmentJob.ManualMaxPerRunCeiling);
    }

    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════
    // C-level skips are counted
    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task ASuggestedC_AMarkedC_AndASubmissionC_AreSkippedAndCounted_NothingIsWritten()
    {
        var marker = EmailDocumentFilingPendingMarker.Serialize(
            new DateTime(2026, 12, 5, 10, 0, 0, DateTimeKind.Utc), [MatterRef(OldMatter)], [Eml]).Value!;
        AddCommunication(Before1, 100000000, ("sprk_regardingmatter", MatterRef(NewMatter)),
            ("sprk_associationstatus", new OptionSetValue(AssociationStatusCodes.Suggested)));
        AddCommunication(Before2, 100000000, ("sprk_regardingmatter", MatterRef(NewMatter)), (Marker, marker),
            ("sprk_associationstatus", new OptionSetValue(AssociationStatusCodes.Resolved))); // ruling 1: confirmed, so the marker is the skip
        CWithEmptyDocuments();
        _world.Document(SubmissionDocument, EmailAttachmentSource, LinkedToC, (InheritedAccessPermission.SubmissionMarkerColumn, true));
        var attempts = ThrowOnAnyWrite();

        var (_, json) = await ManualAsync(NewJob(), mode: "apply");

        attempts.Should().BeEmpty("a skipped communication is never written, the submission one included (the child stamp skips it too)");
        var skips = json.GetProperty("skips");
        skips.GetProperty("suggested").GetInt32().Should().Be(1);
        skips.GetProperty("marker").GetInt32().Should().Be(1);
        skips.GetProperty("submission").GetInt32().Should().Be(1);
        skips.GetProperty("notEmail").GetInt32().Should().Be(0);
        json.GetProperty("stamp").GetProperty("skippedSubmission").GetInt32().Should().Be(1);
        json.GetProperty("backfill").GetProperty("filled").GetInt32().Should().Be(0);
        json.GetProperty("failed").GetInt32().Should().Be(0);
    }

    private static readonly Guid PendingOnASecureRow = Guid.Parse("15415415-0000-4000-8000-000000000a11");
    private static readonly Guid PendingOnAnOrdinaryRow = Guid.Parse("15415415-0000-4000-8000-000000000a12");

    [Fact]
    public async Task Round5e_Item2_AMarkedC_CountsItsPendingDocuments_AndThoseOwnedInTheSecureRecordUnit_ReadingOnly()
    {
        // Round 5e item 2 (uac-r2 option b): a Resolved C skipped for its marker, which lists one pending document owned by the
        // Secure Record unit's team and one owned in an ordinary unit. The dry run counts both, and 1 under the proxy label.
        var marker = EmailDocumentFilingPendingMarker.Serialize(
            new DateTime(2026, 12, 5, 10, 0, 0, DateTimeKind.Utc), [MatterRef(SecureMatter)], [PendingOnASecureRow, PendingOnAnOrdinaryRow]).Value!;
        AddCommunication(Before2, 100000000, ("sprk_regardingmatter", MatterRef(NewMatter)), (Marker, marker),
            ("sprk_associationstatus", new OptionSetValue(AssociationStatusCodes.Resolved)));
        _world.Directory.WithRecord("sprk_document", PendingOnASecureRow, OwnershipDirectory.SecureBu,
            owningTeam: OwnershipDirectory.SecureNamedTeam);
        _world.Directory.WithRecord("sprk_document", PendingOnAnOrdinaryRow, OwnershipDirectory.ChildBu,
            owningTeam: OwnershipDirectory.ChildTeam);
        var attempts = ThrowOnAnyWrite();

        var (_, json) = await ManualAsync(NewJob(), mode: "report");

        attempts.Should().BeEmpty("reads only: no document, no marker");
        _world.MarkerWrites.Should().BeEmpty();
        _world.Directory.Row("sprk_communication", Before2).GetAttributeValue<string>(Marker).Should().Be(marker, "the marker is unchanged");
        json.GetProperty("skips").GetProperty("marker").GetInt32().Should().Be(1);
        var pending = json.GetProperty("pending");
        pending.GetProperty("documents").GetInt32().Should().Be(2, "both pending documents, parsed from the marker");
        pending.GetProperty("pendingOnSecure").GetInt32().Should().Be(1, "the one owned in the Secure Record unit");
        pending.GetProperty("pendingOnSecureUnknown").GetInt32().Should().Be(0);
        pending.GetProperty("pendingOnSecureLabel").GetString().Should().Be("pendingOnSecure (proxy: may over-count; a person may be needed)");
        var c = json.GetProperty("communications").EnumerateArray().Single(e => e.GetProperty("id").GetGuid() == Before2);
        c.GetProperty("skipped").GetString().Should().Be("marker");
        c.GetProperty("markerPending").GetString().Should().Be("listed");
        c.GetProperty("pending").GetInt32().Should().Be(2);
        c.GetProperty("pendingOnSecure").GetInt32().Should().Be(1);
        json.GetProperty("enrichment").GetProperty("definitions").GetProperty("pendingOnSecure").GetString()
            .Should().StartWith("pendingOnSecure (proxy: may over-count; a person may be needed)");
    }

    private static readonly Guid PendingOnARestrictedRecord = Guid.Parse("15415415-0000-4000-8000-000000000a21");
    private static readonly Guid PendingOnAnOrdinaryRecord = Guid.Parse("15415415-0000-4000-8000-000000000a22");
    private static readonly Guid PendingUnreadable = Guid.Parse("15415415-0000-4000-8000-000000000a23");

    [Fact]
    public async Task Round6_Item3_AMarkedC_CountsItsPendingDocumentsOnARestrictedRecord_AndAFailedReadAsNotKnown_ReadingOnly()
    {
        // Round 6 item 3 (uac-r2): a Resolved C skipped for its marker, which lists one pending document filed to a Restricted
        // matter, one filed to an ordinary matter, and one whose filing cannot be read. The dry run counts 1 under the proxy label
        // and 1 not known (a failed read is never dropped, and never counted as Restricted); nothing is written.
        var marker = EmailDocumentFilingPendingMarker.Serialize(
            new DateTime(2026, 12, 5, 10, 0, 0, DateTimeKind.Utc), [MatterRef(OldMatter)],
            [PendingOnARestrictedRecord, PendingOnAnOrdinaryRecord, PendingUnreadable]).Value!;
        AddCommunication(Before2, 100000000, ("sprk_regardingmatter", MatterRef(NewMatter)), (Marker, marker),
            ("sprk_associationstatus", new OptionSetValue(AssociationStatusCodes.Resolved)));
        _world.Directory.Update("sprk_matter", OldMatter,
            new Dictionary<string, object> { ["sprk_accesspermission"] = new OptionSetValue(Restricted) });
        _world.Directory.WithRecord("sprk_document", PendingOnARestrictedRecord, OwnershipDirectory.ChildBu,
            owningTeam: OwnershipDirectory.ChildTeam, extra: new Dictionary<string, object> { ["sprk_matter"] = MatterRef(OldMatter) });
        _world.Directory.WithRecord("sprk_document", PendingOnAnOrdinaryRecord, OwnershipDirectory.ChildBu,
            owningTeam: OwnershipDirectory.ChildTeam, extra: new Dictionary<string, object> { ["sprk_matter"] = MatterRef(NewMatter) });
        _world.AppOnly
            .Setup(e => e.RetrieveAsync("sprk_document", PendingUnreadable, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("test: the document cannot be read"));
        var attempts = ThrowOnAnyWrite();

        var (_, json) = await ManualAsync(NewJob(), mode: "report");

        attempts.Should().BeEmpty("reads only: no document, no marker");
        _world.MarkerWrites.Should().BeEmpty();
        var pending = json.GetProperty("pending");
        pending.GetProperty("documents").GetInt32().Should().Be(3);
        pending.GetProperty("pendingOnRestricted").GetInt32().Should().Be(1, "the one filed to the Restricted matter");
        pending.GetProperty("pendingOnRestrictedUnknown").GetInt32().Should().Be(1, "the one whose filing could not be read");
        pending.GetProperty("pendingOnRestrictedLabel").GetString()
            .Should().Be("pendingOnRestricted (proxy: may over-count; a person may be needed)");
        var c = json.GetProperty("communications").EnumerateArray().Single(e => e.GetProperty("id").GetGuid() == Before2);
        c.GetProperty("pendingOnRestricted").GetInt32().Should().Be(1);
        c.GetProperty("pendingOnRestrictedUnknown").GetInt32().Should().Be(1);
        json.GetProperty("enrichment").GetProperty("definitions").GetProperty("pendingOnRestricted").GetString()
            .Should().StartWith("pendingOnRestricted (proxy: may over-count; a person may be needed)");
    }

    [Fact]
    public async Task Round5f_Item1_AMarkerHoldingOnlyCreateEntries_IsReportedWithItsCreateEntries_ApartFromPendingAndPendingOnSecure()
    {
        // Round 5f item 1: a valid marker with two "unfiled at create" entries and no pending re-file reads createEntries 2,
        // pending 0 — never "Pending documents: 0" alone — and the entries are never counted in pendingOnSecure.
        var entries = new Dictionary<Guid, string> { [PendingOnASecureRow] = "0123456789abcdef", [PendingOnAnOrdinaryRow] = "0123456789abcdef" };
        var marker = EmailDocumentFilingPendingMarker.Serialize(
            new DateTime(2026, 12, 5, 10, 0, 0, DateTimeKind.Utc), [], [], entries).Value!;
        AddCommunication(Before2, 100000000, ("sprk_regardingmatter", MatterRef(NewMatter)), (Marker, marker),
            ("sprk_associationstatus", new OptionSetValue(AssociationStatusCodes.Resolved)));
        _world.Directory.WithRecord("sprk_document", PendingOnASecureRow, OwnershipDirectory.SecureBu,
            owningTeam: OwnershipDirectory.SecureNamedTeam);
        var attempts = ThrowOnAnyWrite();

        var (_, json) = await ManualAsync(NewJob(), mode: "report");

        attempts.Should().BeEmpty();
        var pending = json.GetProperty("pending");
        pending.GetProperty("createEntries").GetInt32().Should().Be(2);
        pending.GetProperty("documents").GetInt32().Should().Be(0);
        pending.GetProperty("pendingOnSecure").GetInt32().Should().Be(0, "create entries are unfiled: never in pendingOnSecure");
        var c = json.GetProperty("communications").EnumerateArray().Single(e => e.GetProperty("id").GetGuid() == Before2);
        c.GetProperty("createEntries").GetInt32().Should().Be(2);
        c.GetProperty("pending").GetInt32().Should().Be(0);
    }

    /// <summary>Round 5f item 2: a Resolved C (<see cref="Before2"/>) whose valid marker lists the two pending documents, one owned
    /// in the Secure Record unit and one in an ordinary unit.</summary>
    private string MarkedCWithTwoPendingDocuments()
    {
        var marker = EmailDocumentFilingPendingMarker.Serialize(
            new DateTime(2026, 12, 5, 10, 0, 0, DateTimeKind.Utc), [MatterRef(SecureMatter)], [PendingOnASecureRow, PendingOnAnOrdinaryRow]).Value!;
        AddCommunication(Before2, 100000000, ("sprk_regardingmatter", MatterRef(NewMatter)), (Marker, marker),
            ("sprk_associationstatus", new OptionSetValue(AssociationStatusCodes.Resolved)));
        _world.Directory.WithRecord("sprk_document", PendingOnASecureRow, OwnershipDirectory.SecureBu,
            owningTeam: OwnershipDirectory.SecureNamedTeam);
        _world.Directory.WithRecord("sprk_document", PendingOnAnOrdinaryRow, OwnershipDirectory.ChildBu,
            owningTeam: OwnershipDirectory.ChildTeam);
        return marker;
    }

    private static void EveryPendingDocumentIsUnknown(JsonElement json, string because)
    {
        var pending = json.GetProperty("pending");
        pending.GetProperty("documents").GetInt32().Should().Be(2);
        pending.GetProperty("pendingOnSecure").GetInt32().Should().Be(0, because);
        pending.GetProperty("pendingOnSecureUnknown").GetInt32().Should().Be(2, because);
    }

    [Fact]
    public async Task Round5f_Item2a_AnAmbiguousSecureRecordUnit_CountsEveryPendingDocumentUnknown()
    {
        // Pins behaviour (round 5e ruling): two business units carry the Secure Record name, so whether a document is owned in it
        // cannot be decided — every pending document is not known, never "not secure".
        MarkedCWithTwoPendingDocuments();
        _world.Directory.WithBusinessUnit(Guid.Parse("15415415-0000-4000-8000-0000000000b2"), OwnershipDirectory.SecureBuName,
            parent: OwnershipDirectory.GeneralBu);

        var (result, json) = await ManualAsync(NewJob(), mode: "report");

        result.Success.Should().BeTrue();
        EveryPendingDocumentIsUnknown(json, "an ambiguous Secure Record unit decides nothing");
    }

    [Fact]
    public async Task Round5f_Item2b_AFaultedSecureRecordUnitRead_CountsEveryPendingDocumentUnknown()
    {
        // Pins behaviour: the Secure Record unit read faults.
        MarkedCWithTwoPendingDocuments();
        _world.AppOnly
            .Setup(e => e.RetrieveMultipleAsync(It.Is<QueryExpression>(q => q.EntityName == "businessunit"), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("Test: the business unit read faults."));

        var (result, json) = await ManualAsync(NewJob(), mode: "report");

        result.Success.Should().BeTrue("a count that is not known is reported, not a failure");
        EveryPendingDocumentIsUnknown(json, "an unreadable Secure Record unit decides nothing");
    }

    [Fact]
    public async Task Round5f_Item2b_ACompositionWithoutTheSecureRecordUnitRead_CountsEveryPendingDocumentUnknown()
    {
        // Pins behaviour: no Secure Record unit read is composed (null source).
        MarkedCWithTwoPendingDocuments();

        var (_, json) = await ManualAsync(NewJob(pendingOwnerReads: false), mode: "report");

        EveryPendingDocumentIsUnknown(json, "with no owner read, nothing is known");
    }

    [Fact]
    public async Task Round5f_Item2c_AnApplyRunOverAMarkedC_WritesNothing_AndLeavesTheMarkerAsItIs()
    {
        // Pins behaviour: C carries a marker and has email documents filed to nothing. An APPLY run skips C for its marker: no
        // document, no marker, no index job. (The saved child carries its communication link, so the parent-only child stamp,
        // uac-r2 condition k, which runs whatever the marker, has nothing in scope: it writes only that link.)
        CWithEmptyDocuments(childLinked: true);
        var marker = EmailDocumentFilingPendingMarker.Serialize(
            new DateTime(2026, 12, 5, 10, 0, 0, DateTimeKind.Utc), [MatterRef(OldMatter)], [Attachment]).Value!;
        _world.Directory.Write("sprk_communication", CommunicationId, new Dictionary<string, object?> { [Marker] = marker });
        var attempts = ThrowOnAnyWrite();

        var (result, json) = await ManualAsync(NewJob(), mode: "apply");

        result.Success.Should().BeTrue();
        attempts.Should().BeEmpty("a marked communication is the retry's work: the apply run writes nothing for it");
        _world.MarkerWrites.Should().BeEmpty();
        _world.DocumentWrites.Should().BeEmpty();
        _world.Directory.Row("sprk_communication", CommunicationId).GetAttributeValue<string>(Marker).Should().Be(marker, "unchanged");
        json.GetProperty("skips").GetProperty("marker").GetInt32().Should().Be(1);
        json.GetProperty("backfill").GetProperty("filled").GetInt32().Should().Be(0);
        json.GetProperty("stamp").GetProperty("stamped").GetInt32().Should().Be(0);
    }

    [Fact]
    public async Task Round5e_Item2_APendingDocumentWhoseOwnerCannotBeRead_IsCountedUnknown_NeverDropped()
    {
        var marker = EmailDocumentFilingPendingMarker.Serialize(
            new DateTime(2026, 12, 5, 10, 0, 0, DateTimeKind.Utc), [MatterRef(SecureMatter)], [PendingOnASecureRow, PendingOnAnOrdinaryRow]).Value!;
        AddCommunication(Before2, 100000000, ("sprk_regardingmatter", MatterRef(NewMatter)), (Marker, marker),
            ("sprk_associationstatus", new OptionSetValue(AssociationStatusCodes.Resolved)));
        _world.Directory.WithRecord("sprk_document", PendingOnASecureRow, OwnershipDirectory.SecureBu,
            owningTeam: OwnershipDirectory.SecureNamedTeam);
        _world.AppOnly
            .Setup(e => e.RetrieveAsync(
                It.Is<string>(t => t == "sprk_document"), It.Is<Guid>(id => id == PendingOnAnOrdinaryRow), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("Test: the owner read faults."));

        var (result, json) = await ManualAsync(NewJob(), mode: "report");

        result.Success.Should().BeTrue("a count that is not known is reported, not a failure");
        var pending = json.GetProperty("pending");
        pending.GetProperty("documents").GetInt32().Should().Be(2);
        pending.GetProperty("pendingOnSecure").GetInt32().Should().Be(1);
        pending.GetProperty("pendingOnSecureUnknown").GetInt32().Should().Be(1, "the unreadable owner is counted, never dropped");
    }

    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════
    // Failures are counted and named; the run goes on
    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task ACommunicationThatFaults_IsCountedAndNamed_AndTheRunCoversTheRest()
    {
        AddCommunication(Before1, 100000000, ("sprk_regardingmatter", MatterRef(NewMatter)));
        CWithEmptyDocuments();
        _world.AppOnly
            .Setup(e => e.RetrieveAsync(
                It.Is<string>(t => t == "sprk_communication"), It.Is<Guid>(id => id == Before1), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .Returns(Task.FromException<Entity>(new InvalidOperationException("Test: unreadable")));

        var (result, json) = await ManualAsync(NewJob());

        result.Success.Should().BeFalse();
        json.GetProperty("status").GetString().Should().Be("partial");
        json.GetProperty("failed").GetInt32().Should().Be(1);
        json.GetProperty("failedCommunications").EnumerateArray().Select(e => e.GetGuid()).Should().Equal(Before1);
        json.GetProperty("examined").GetInt32().Should().Be(2);
        json.GetProperty("backfill").GetProperty("wouldFill").GetInt32().Should().Be(3, "the other communication was still covered");
        json.GetProperty("passComplete").GetBoolean().Should().BeTrue();
    }

    [Fact]
    public async Task AListingThatCannotBeRead_IsAFailedRun_NeverNothingToDo()
    {
        CWithEmptyDocuments();
        _listingFault = new InvalidOperationException("Test: dataverse down");

        var (result, json) = await ManualAsync(NewJob());

        result.Success.Should().BeFalse();
        json.GetProperty("status").GetString().Should().Be("error");
        json.GetProperty("enumerationFailed").GetBoolean().Should().BeTrue();
        json.GetProperty("passComplete").GetBoolean().Should().BeFalse("a failed listing never reads as a complete pass");
    }

    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════
    // The emergency stop; the parameter reaches only a manual run
    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════

    [Theory]
    [InlineData("false")]
    [InlineData(null)]   // #3876: absent is off
    [InlineData("0")]    // #3876: an unrecognised value is off
    public async Task AnApplyRun_WhileWritesAreOff_ReadsAndWritesNothing_AReportRunStillWorks(string? configured)
    {
        CWithEmptyDocuments();
        _config[EmailDocumentFilingAlignmentJob.WritesEnabledKey] = configured;
        var attempts = ThrowOnAnyWrite();
        var job = NewJob();

        var (apply, applyJson) = await ManualAsync(job, mode: "apply");
        var (report, reportJson) = await ManualAsync(job, mode: "report");

        apply.Success.Should().BeFalse();
        apply.ErrorMessage.Should().Contain("writes are off");
        applyJson.GetProperty("examined").GetInt32().Should().Be(0);
        _listings.Should().ContainSingle("the refused apply listed nothing; only the report run did");
        report.Success.Should().BeTrue();
        reportJson.GetProperty("backfill").GetProperty("wouldFill").GetInt32().Should().Be(3);
        attempts.Should().BeEmpty();
    }

    [Fact]
    public async Task AScheduledRun_CarryingTheManualParameter_IsTheMarkerRetry_NeverAManualPass()
    {
        CWithEmptyDocuments();
        var run = EmailDocumentFilingManualRun.TryCreate("apply", null, out _)!;
        var attempts = ThrowOnAnyWrite();

        var result = await NewJob().ExecuteAsync(
            new JobRunContext(
                Guid.NewGuid(), "corr-158", JobRunTrigger.Scheduled,
                new Dictionary<string, object> { [EmailDocumentFilingManualRun.ParameterKey] = run }),
            CancellationToken.None);

        using var json = JsonDocument.Parse(result.ResultJson!);
        json.RootElement.TryGetProperty("manual", out _).Should().BeFalse("only a ManualAdmin run carrying the typed value is manual");
        _listings.Should().BeEmpty("the marker listing, not the email listing, ran");
        attempts.Should().BeEmpty();
        _log.Entries.Should().Contain(e => e.Level == LogLevel.Warning && e.Message.Contains("was not used", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("report", false)]
    [InlineData("REPORT", false)]
    [InlineData("dry-run", false)]
    [InlineData("applied", false)]
    [InlineData("apply", true)]
    [InlineData(" Apply ", true)]
    public void AMissingOrUnknownMode_IsReport_OnlyTheWordApplyWrites(string? mode, bool expectedApply)
    {
        EmailDocumentFilingManualRun.TryCreate(mode, null, out var refusal)!.Mode.Should().Be(expectedApply ? EmailDocumentFilingRunMode.Apply : EmailDocumentFilingRunMode.Report);
        refusal.Should().BeNull();
    }

    [Theory]
    [InlineData("not-a-guid")]
    [InlineData("00000000-0000-0000-0000-000000000000")]
    public void AnAfterIdThatIsNoGuid_IsRefused(string afterId)
    {
        EmailDocumentFilingManualRun.TryCreate("report", afterId, out var refusal).Should().BeNull();
        refusal!.Code.Should().Be(EmailDocumentFilingRunReason.AfterIdInvalid);
    }

    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════
    // The report enrichment, through the run
    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task TheRun_CountsExternalPaths_AndASecureContainerThatTheFileWillCrossInto()
    {
        CWithEmptyDocuments("drive-shared");
        _grantedMatters.Add(NewMatter);
        _containers[NewMatter] = new ContainerDecision(ContainerDecisionOutcome.ResolvedSecure, "drive-secure");

        var (_, json) = await ManualAsync(NewJob());

        var enrichment = json.GetProperty("enrichment");
        enrichment.GetProperty("external").GetInt32().Should().Be(3);
        enrichment.GetProperty("crossSecureContainer").GetInt32().Should().Be(3);
        enrichment.GetProperty("willRelocate").GetInt32().Should().Be(3, "a secure move is also a relocation");
        enrichment.GetProperty("containerUndecided").GetInt32().Should().Be(0);
        enrichment.GetProperty("restrictedTarget").GetInt32().Should().Be(0);
        DocumentOf(json, CommunicationId, Eml).GetProperty("container").GetString().Should().Be("relocatesToSecure");
        DocumentOf(json, CommunicationId, Eml).GetProperty("externalColumns").EnumerateArray().Select(e => e.GetString()).Should().Equal("sprk_matter");
    }
}
