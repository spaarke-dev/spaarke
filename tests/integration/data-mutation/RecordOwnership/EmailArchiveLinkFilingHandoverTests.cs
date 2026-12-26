// KEEP path classification (ADR-038 §2 + tests/CLAUDE.md):
//   - Category: `data-mutation`
//   - Path:     `tests/integration/data-mutation/RecordOwnership/**`
//   - Justification: spaarkeai-word-add-in-r1 task 155d (#3879; coordinator decision A1) — the two archive linkers
//     (CrossPathLink.FindAndLinkArchiveDocumentsAsync and EmailArchiveCommunicationLinkSweepJob's Apply) hand an archive they link
//     to a Resolved communication C over to task 158's machinery: the mirror's child stamp (sprk_relatedcommunication only) and the
//     create helper's "unfiled at create" entry, which the */2 retry files with C's filing under the write switch. The linkers
//     write no filing lookup themselves. Decision (b): the inbound processor hands the archives its link step linked over again
//     after step 4.5 (CrossPathLink.HandOverLinkedArchivesAsync), for a capture whose status arrives after the link.
//
// The REAL linkers, the REAL mirror, its create helper, the REAL alignment job and the REAL association engine run over
// EmailFilingMirrorWorld (Dataverse, the index queue and the caller's rights are the only doubles, ADR-038 §4). The linkers' and
// the job's own queries are answered from the world's rows by the query's own conditions.

using System.Text.Json;
using System.Text.RegularExpressions;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Spaarke.Scheduling;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Communication.Engine;
using Sprk.Bff.Api.Tests.DataMutation.Communication;
using Sprk.Bff.Api.Tests.Services.Communication;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;
using static Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership.EmailFilingMirrorWorld;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership;

public sealed partial class EmailArchiveLinkFilingHandoverTests
{
    private const string Rfc = "<archive-155d@example.test>";

    /// <summary>The archive a linker links (unlinked, filed to nothing, keyed on <see cref="Rfc"/>).</summary>
    private static readonly Guid Archive = Guid.Parse("15515515-0000-4000-8000-000000000d01");

    /// <summary>An attachment saved under <see cref="Archive"/> before C existed: parent only, Email Attachment, no C link.</summary>
    private static readonly Guid Child = Guid.Parse("15515515-0000-4000-8000-000000000d02");

    /// <summary>A legacy child of <see cref="Archive"/>: parent only, NO source type.</summary>
    private static readonly Guid LegacyChild = Guid.Parse("15515515-0000-4000-8000-000000000d03");

    /// <summary>A second archive of C, linked to it already.</summary>
    private static readonly Guid OtherArchive = Guid.Parse("15515515-0000-4000-8000-000000000d04");

    /// <summary>A parent-only child of <see cref="OtherArchive"/> with no C link.</summary>
    private static readonly Guid OtherChild = Guid.Parse("15515515-0000-4000-8000-000000000d05");

    private static EntityReference CommunicationRef => new("sprk_communication", CommunicationId);

    private readonly EmailFilingMirrorWorld _world = new();
    private readonly List<Guid> _documents = [];
    private readonly CapturingLogger<EmailArchiveLinkFilingHandoverTests> _linkLog = new();
    private readonly Dictionary<string, string?> _config = new() { [EmailDocumentFilingAlignmentJob.WritesEnabledKey] = "true" };

    public EmailArchiveLinkFilingHandoverTests()
    {
        // The engine's private-message guard read (fm task 056), answered from the world (as 158's plain-writer tests do).
        _world.AppOnly.AnsweringTheGuardFrom(q => _world.Directory.Answer(q));

        // The linkers' and the alignment job's own queries (by message id, the unlinked archives, the marked communications): the
        // world's rows, by the query's own conditions. Set up after the world's own answer, so it wins for these reads only.
        _world.AppOnly
            .Setup(e => e.RetrieveMultipleAsync(It.Is<QueryExpression>(q => IsLinkerQuery(q)), It.IsAny<CancellationToken>()))
            .Returns((QueryExpression query, CancellationToken _) => Task.FromResult(Evaluate(query)));
    }

    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════
    // The world
    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════

    /// <summary>C filed to <see cref="OldMatter"/> (primary) and <see cref="Project"/> (Restricted) with <paramref name="status"/>
    /// (<see langword="null"/>: none, as a creator-owned capture holds before step 4.5), its internet message id <see cref="Rfc"/>.</summary>
    private void Communication(int? status = AssociationStatusCodes.Resolved, bool filed = true)
    {
        var columns = new List<(string Column, object Value)>();
        if (filed)
        {
            columns.Add(("sprk_regardingmatter", MatterRef(OldMatter)));
            columns.Add(("sprk_regardingproject", ProjectRef(Project)));
            columns.Add(("sprk_regardingrecordid", OldMatter.ToString()));
        }

        columns.Add(("sprk_associationstatus", status is { } s ? new OptionSetValue(s) : null!));
        columns.Add(("sprk_internetmessageid", Rfc));
        _world.EmailCommunication(columns.ToArray());
        _world.Stamps
            .Add("sprk_matter", OldMatter, ("sprk_accesspermission", new OptionSetValue(Standard)))
            .Add("sprk_matter", NewMatter, ("sprk_accesspermission", new OptionSetValue(Standard)))
            .Add("sprk_project", Project, ("sprk_accesspermission", new OptionSetValue(Restricted)))
            .Add("sprk_project", OtherProject, ("sprk_accesspermission", new OptionSetValue(Standard)));
        _world.Directory.Update("sprk_project", Project,
            new Dictionary<string, object> { ["sprk_accesspermission"] = new OptionSetValue(Restricted) });
    }

    private void Document(Guid id, params (string Column, object Value)[] columns)
    {
        _world.Document(id, columns);
        _documents.Add(id);
    }

    /// <summary>The unlinked archive, filed to <paramref name="filing"/> (none: unfiled).</summary>
    private void UnlinkedArchive(params (string Column, object Value)[] filing) =>
        Document(Archive, filing
            .Append(("sprk_isemailarchive", (object)true))
            .Append(("sprk_emailmessageid", (object)Rfc))
            .Append(("sprk_sourcetype", (object)new OptionSetValue(EmailDocumentClassifier.SourceTypeEmailArchive)))
            .ToArray());

    private void ChildOf(Guid id, Guid parent, bool sourceType = true)
    {
        var columns = new List<(string, object)> { ("sprk_parentdocument", new EntityReference("sprk_document", parent)) };
        if (sourceType)
            columns.Add(EmailAttachmentSource);
        Document(id, columns.ToArray());
    }

    private static bool IsLinkerQuery(QueryExpression query) =>
        query.Criteria.Conditions.Any(c =>
            c.AttributeName is "sprk_emailmessageid" or "sprk_internetmessageid" or "sprk_isemailarchive"
            || c.Operator is ConditionOperator.Null or ConditionOperator.NotNull or ConditionOperator.GreaterThan);

    private EntityCollection Evaluate(QueryExpression query)
    {
        var rows = query.EntityName == "sprk_communication"
            ? new[] { _world.CommunicationRow }
            : _documents.Select(_world.Row).ToArray();
        return new EntityCollection(rows
            .Where(r => query.Criteria.Conditions.All(c => Matches(r, c)))
            .OrderBy(r => r.Id)
            .Take(query.TopCount ?? int.MaxValue)
            .Select(Copy)
            .ToList());
    }

    private static bool Matches(Entity row, ConditionExpression condition)
    {
        var value = condition.AttributeName is "sprk_documentid" or "sprk_communicationid"
            ? row.Id
            : row.Contains(condition.AttributeName) ? row[condition.AttributeName] : null;
        if (value is EntityReference reference)
            value = reference.Id;
        if (value is string text && string.IsNullOrWhiteSpace(text))
            value = null;

        return condition.Operator switch
        {
            ConditionOperator.Equal when value is string s =>
                string.Equals(s, condition.Values[0] as string, StringComparison.OrdinalIgnoreCase),
            ConditionOperator.Equal => Equals(value, condition.Values[0]),
            ConditionOperator.Null => value is null,
            ConditionOperator.NotNull => value is not null,
            ConditionOperator.GreaterThan => value is Guid id && id.CompareTo((Guid)condition.Values[0]) > 0,
            ConditionOperator.In => value is Guid id && condition.Values.Cast<object>().OfType<Guid>().Contains(id),
            _ => throw new NotSupportedException($"Test: the linker query uses {condition.Operator}."),
        };
    }

    private static Entity Copy(Entity row)
    {
        var copy = new Entity(row.LogicalName, row.Id) { RowVersion = row.RowVersion };
        foreach (var (column, value) in row.Attributes)
            copy[column] = value;
        return copy;
    }

    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════
    // The two linkers and the retry
    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════

    /// <summary>The capture-side link, as the inbound processor calls it (the mirror from a scope of its own).</summary>
    private Task<int> CrossPathLinkAsync(ICollection<Guid>? linkedArchiveIds = null) =>
        CrossPathLink.FindAndLinkArchiveDocumentsAsync(
            _world.AppOnly.Object, Rfc, CommunicationId, _linkLog, CancellationToken.None, _world.NewMirror(), linkedArchiveIds);

    /// <summary>The inbound processor's second look after step 4.5, over the archives its link step linked (a fresh scope's mirror).</summary>
    private Task<CrossPathLink.FilingHandover> HandOverAgainAsync(IReadOnlyCollection<Guid> linkedArchiveIds) =>
        CrossPathLink.HandOverLinkedArchivesAsync(
            _world.AppOnly.Object, _world.NewMirror(), CommunicationId, linkedArchiveIds, _linkLog, CancellationToken.None);

    /// <summary>The sweep job's Apply run, composed as the host composes it (app-only entity service and the Scoped mirror).</summary>
    private async Task<JsonElement> SweepAsync()
    {
        var services = new ServiceCollection();
        services.AddScoped<IGenericEntityService>(_ => _world.AppOnly.Object);
        services.AddScoped(_ => _world.NewMirror());
        services.AddSingleton(TestMigrationGuard.Native());
        var provider = services.BuildServiceProvider();
        var job = new EmailArchiveCommunicationLinkSweepJob(
            provider.GetRequiredService<IServiceScopeFactory>(),
            new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                [EmailArchiveCommunicationLinkSweepJob.ApplyKey] = "true",
            }).Build(),
            new FakeTimeProvider(), NullLogger<EmailArchiveCommunicationLinkSweepJob>.Instance);
        var result = await job.ExecuteAsync(
            new JobRunContext(Guid.NewGuid(), "corr-155d", JobRunTrigger.ManualAdmin, new Dictionary<string, object>()),
            CancellationToken.None);
        return JsonDocument.Parse(result.ResultJson!).RootElement.Clone().GetProperty("archives");
    }

    /// <summary>One scheduled tick of task 158's alignment job (the retry), with the write switch as <see cref="_config"/> holds it.</summary>
    private async Task<JsonElement> RetryPassAsync()
    {
        var services = new ServiceCollection();
        services.AddScoped<IGenericEntityService>(_ => _world.AppOnly.Object);
        services.AddScoped(_ => _world.NewMirror());
        var provider = services.BuildServiceProvider();
        var job = new EmailDocumentFilingAlignmentJob(
            provider.GetRequiredService<IServiceScopeFactory>(),
            new ConfigurationBuilder().AddInMemoryCollection(_config).Build(),
            new FakeTimeProvider(new DateTimeOffset(2026, 12, 9, 12, 0, 0, TimeSpan.Zero)),
            NullLogger<EmailDocumentFilingAlignmentJob>.Instance);
        var result = await job.ExecuteAsync(
            new JobRunContext(Guid.NewGuid(), "corr-155d", JobRunTrigger.Scheduled, new Dictionary<string, object>()),
            CancellationToken.None);
        return JsonDocument.Parse(result.ResultJson!).RootElement.Clone();
    }

    private EmailDocumentFilingPendingMarker.ParsedMarker StoredMarker() =>
        EmailDocumentFilingPendingMarker.Parse(_world.CommunicationRow.GetAttributeValue<string>(Marker));

    /// <summary>The Access Permission THE create helper plans for <paramref name="document"/> under C as it is now.</summary>
    private async Task<int?> PlannedAccessAsync(Guid document)
    {
        var plan = await _world.NewMirror().AtCreate.PlanAsync(
            Copy(_world.Row(document)), CommunicationId, Copy(_world.CommunicationRow), null, CancellationToken.None);
        plan.Outcome.Should().Be(EmailDocumentFilingMirror.CreateFilingOutcome.Filed, "C is a Resolved email and the document follows it");
        return (plan.Columns.TryGetValue("sprk_accesspermission", out var value) ? value as OptionSetValue : null)?.Value;
    }

    private void ShouldHoldTheCommunicationsFiling(Guid document)
    {
        var targets = EmailDocumentFilingMirror.TargetsOf(_world.CommunicationRow);
        targets.Should().NotBeNull("C's filing is confirmed");
        foreach (var (column, target) in targets!)
            Held(_world.Row(document), column).Should().Be(target?.Id, $"{column} of {document} holds C's filing");
        Held(_world.Row(document), "sprk_matter").Should().Be(OldMatter, "C's primary, in the direct lookup");
        Held(_world.Row(document), "sprk_relatedproject").Should().Be(Project, "C's other record, in its related column");
        Held(_world.Row(document), "sprk_relatedcommunication").Should().Be(CommunicationId);
    }

    private void ShouldBeFiledToNothing(Guid document) =>
        EmailDocumentFilingMirror.FiledRecordsOf(_world.Row(document)).Should().BeEmpty($"{document} is filed to no record");

    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════
    // 1-2: an unfiled archive (and its child) linked to a Resolved C is filed with C's filing by one retry pass
    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task T1_CrossPathLink_AnUnfiledArchiveAndItsChild_LinkedToAResolvedC_AreEntered_AndOneRetryPassFilesThemLikeC()
    {
        Communication();
        UnlinkedArchive();
        ChildOf(Child, Archive);

        var linked = await CrossPathLinkAsync();

        linked.Should().Be(1);
        Held(_world.Row(Archive), "sprk_relatedcommunication").Should().Be(CommunicationId, "the link itself is unchanged");
        Held(_world.Row(Child), "sprk_relatedcommunication").Should().Be(CommunicationId, "the child is stamped with C's link (R9)");
        StoredMarker().Created.Keys.Should().BeEquivalentTo([Archive, Child], "each is an \"unfiled at create\" entry of C");
        ShouldBeFiledToNothing(Archive);
        ShouldBeFiledToNothing(Child);
        var planned = await PlannedAccessAsync(Archive);
        planned.Should().Be(Restricted, "the most restrictive of C's records");

        var pass = await RetryPassAsync();

        pass.GetProperty("aligned").GetInt32().Should().Be(1);
        foreach (var document in new[] { Archive, Child })
        {
            ShouldHoldTheCommunicationsFiling(document);
            _world.StampedAccess("sprk_document", document).Should().Be(planned, $"{document} takes the planned Access Permission");
        }

        _world.CommunicationRow.GetAttributeValue<string>(Marker).Should().BeNull("the retry cleared its entries");
    }

    [Fact]
    public async Task T2_SweepApply_AnUnfiledArchiveAndItsChild_LinkedToAResolvedC_AreEntered_AndOneRetryPassFilesThemLikeC()
    {
        Communication();
        UnlinkedArchive();
        ChildOf(Child, Archive);

        var report = await SweepAsync();

        report.GetProperty("linked").GetInt32().Should().Be(1);
        Held(_world.Row(Archive), "sprk_relatedcommunication").Should().Be(CommunicationId);
        Held(_world.Row(Child), "sprk_relatedcommunication").Should().Be(CommunicationId);
        StoredMarker().Created.Keys.Should().BeEquivalentTo([Archive, Child]);
        report.GetProperty("filing").GetProperty("entries").GetProperty("marked").GetInt32().Should().Be(2);
        report.GetProperty("filing").GetProperty("childrenStamped").GetInt32().Should().Be(1);
        ShouldBeFiledToNothing(Archive);
        var planned = await PlannedAccessAsync(Archive);

        var pass = await RetryPassAsync();

        pass.GetProperty("aligned").GetInt32().Should().Be(1);
        foreach (var document in new[] { Archive, Child })
        {
            ShouldHoldTheCommunicationsFiling(document);
            _world.StampedAccess("sprk_document", document).Should().Be(planned);
        }
    }

    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════
    // 3-6: filed on its own, unconfirmed, writes off, a faulting entry
    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task T3_AnArchiveAlreadyFiledToARecord_IsLinked_GetsNoEntry_AndStaysOnItsRecordAfterARetryPass()
    {
        Communication();
        UnlinkedArchive(("sprk_project", ProjectRef(OtherProject)));

        await CrossPathLinkAsync();

        Held(_world.Row(Archive), "sprk_relatedcommunication").Should().Be(CommunicationId, "the link is written");
        _world.CommunicationRow.GetAttributeValue<string>(Marker).Should().BeNull("no entry: it is filed on its own (158 rule 2)");

        await RetryPassAsync();

        Held(_world.Row(Archive), "sprk_project").Should().Be(OtherProject, "left where it is");
        Held(_world.Row(Archive), "sprk_matter").Should().BeNull();
        Held(_world.Row(Archive), "sprk_relatedproject").Should().BeNull();
    }

    [Fact]
    public async Task T4_ASuggestedC_TheLinkIsWritten_NoEntryIsAdded_AndNoFilingLookupIsWritten()
    {
        Communication(AssociationStatusCodes.Suggested);
        UnlinkedArchive();

        await CrossPathLinkAsync();
        await RetryPassAsync();

        Held(_world.Row(Archive), "sprk_relatedcommunication").Should().Be(CommunicationId);
        _world.CommunicationRow.GetAttributeValue<string>(Marker).Should().BeNull("C is not confirmed: no entry");
        ShouldBeFiledToNothing(Archive);
        _world.DocumentWrites.Should().NotContain(w => w.Fields.Keys.Any(k => k != "sprk_relatedcommunication"),
            "no filing lookup is written on any document");
    }

    [Fact]
    public async Task T5_WritesOff_TheEntryIsRecorded_ButTheRetryPassOnlyReports_AndFilesNothing()
    {
        _config[EmailDocumentFilingAlignmentJob.WritesEnabledKey] = "false";
        Communication();
        UnlinkedArchive();
        ChildOf(Child, Archive);

        await CrossPathLinkAsync();
        StoredMarker().Created.Keys.Should().BeEquivalentTo([Archive, Child], "the entry is the marker's, written whatever the switch");

        var pass = await RetryPassAsync();

        pass.GetProperty("mode").GetString().Should().Be("report");
        pass.GetProperty("stillPending").GetInt32().Should().Be(1, "158's report-only run counts the marked C");
        ShouldBeFiledToNothing(Archive);
        ShouldBeFiledToNothing(Child);
        StoredMarker().Created.Keys.Should().BeEquivalentTo([Archive, Child], "the entries stay for a run with writes on");
    }

    [Fact]
    public async Task T6_TheEntryWriteFaults_TheLinkIsStillWritten_AndAWarningWithTheIdsIsLogged()
    {
        Communication();
        UnlinkedArchive();
        _world.BeforeMarkerWrite = () => throw new InvalidOperationException("simulated marker write fault");

        var linked = await CrossPathLinkAsync();

        linked.Should().Be(1);
        Held(_world.Row(Archive), "sprk_relatedcommunication").Should().Be(CommunicationId, "the link is kept");
        _world.CommunicationRow.GetAttributeValue<string>(Marker).Should().BeNull();
        _linkLog.Entries.Should().Contain(e => e.Level == LogLevel.Warning
                                               && e.Message.Contains(Archive.ToString())
                                               && e.Message.Contains(CommunicationId.ToString()));
    }

    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════
    // 7: a legacy child with no source type; 8: the status arrives after the link; 9: another archive's child
    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task T7_ALegacyChildWithNoSourceType_IsStampedButStaysUnfiledAfterTheRetry_AndTheRunCountsIt()
    {
        Communication();
        UnlinkedArchive();
        ChildOf(LegacyChild, Archive, sourceType: false);

        var report = await SweepAsync();

        Held(_world.Row(LegacyChild), "sprk_relatedcommunication").Should().Be(CommunicationId, "stamped all the same");
        StoredMarker().Created.Keys.Should().BeEquivalentTo([Archive], "the helper does not call it a follower: no entry");
        var entries = report.GetProperty("filing").GetProperty("entries");
        entries.GetProperty("marked").GetInt32().Should().Be(1);
        entries.GetProperty("documentNotAFollower").GetInt32().Should().Be(1, "the legacy child is counted");

        await RetryPassAsync();

        ShouldHoldTheCommunicationsFiling(Archive);
        ShouldBeFiledToNothing(LegacyChild);
    }

    private IncomingAssociationResolver Engine() => new(
        [], Mock.Of<ICommunicationDataverseService>(), _world.AppOnly.Object,
        new AssociationStatusMapper(
            new AutoFileGate(Mock.Of<IOptionsMonitor<AutoFileOptions>>(m =>
                m.CurrentValue == new AutoFileOptions { Enabled = true, Threshold = 0.85 })),
            NullLogger<AssociationStatusMapper>.Instance),
        CoreAncestorResolverFixtures.Inert(), _world.Resolver, NullLogger<IncomingAssociationResolver>.Instance,
        threadResolver: null, scopes: _world.Scopes);

    private static AssociationDecision ResolvedTo(params (string Field, EntityReference Target)[] writes) => new()
    {
        Status = AssociationStatusCodes.Resolved,
        RegardingWrites = writes.ToDictionary(w => w.Field, w => w.Target, StringComparer.OrdinalIgnoreCase),
        AutoFiled = true,
        Provenance = new AssociationProvenance
        {
            Direction = "Incoming",
            Decision = new AssociationDecisionTrace
            {
                Status = AssociationStatusCodes.Name(AssociationStatusCodes.Resolved),
                AutoFiled = true,
                KillSwitchEnabled = false,
                AutoFileThreshold = 0.85,
                TopDeterministicConfidence = 1,
                TopConfidence = 1,
                AiInvolved = false,
                Reason = "test",
            },
            RungsFired = ["ExplicitReference"],
            Candidates = writes.Select(w => new CandidateTrace
            {
                Field = w.Field,
                TargetEntity = w.Target.LogicalName,
                TargetId = w.Target.Id.ToString("D"),
                ReinforcedConfidence = 1,
                DeterministicConfidence = 1,
                Written = true,
                Conflict = false,
                Contributors = [],
            }).ToList(),
            Signals = [],
        },
    };

    [Fact]
    public async Task T8_CKeepsItsCreator_TheLinkAddsNoEntry_Step45Confirms_TheSecondHandOverEnters_AndTheNextRetryFilesBoth()
    {
        // The inbound processor links before step 4.5. A capture that keeps its creator is created with no status, so the entry
        // is answered CommunicationNotResolved. Step 4.5's plain write runs 158's no-person pass, which does not vouch for a
        // document of a C filed to nothing before (uac-r2 gate F1 F-2/F-3), so the processor hands the linked archives over again.
        Communication(status: null, filed: false);
        UnlinkedArchive();
        ChildOf(Child, Archive);
        var linkedArchiveIds = new List<Guid>();

        await CrossPathLinkAsync(linkedArchiveIds);

        linkedArchiveIds.Should().Equal([Archive], "the link step carries what it linked");
        Held(_world.Row(Archive), "sprk_relatedcommunication").Should().Be(CommunicationId);
        Held(_world.Row(Child), "sprk_relatedcommunication").Should().Be(CommunicationId, "stamped whatever C's status");
        _world.CommunicationRow.GetAttributeValue<string>(Marker).Should().BeNull("CommunicationNotResolved: no entry");

        await Engine().ApplyToNewRecordAsync(
            CommunicationId,
            ResolvedTo(("sprk_regardingmatter", MatterRef(OldMatter)), ("sprk_regardingproject", ProjectRef(Project))),
            CancellationToken.None);

        _world.CommunicationRow.GetAttributeValue<OptionSetValue>("sprk_associationstatus").Value
            .Should().Be(AssociationStatusCodes.Resolved);
        ShouldBeFiledToNothing(Archive);
        ShouldBeFiledToNothing(Child);

        var again = await HandOverAgainAsync(linkedArchiveIds);

        again.Entries.Should().Equal(new Dictionary<EmailDocumentFilingMirror.CreateFiling.CreateEntryOutcome, int>
        {
            [EmailDocumentFilingMirror.CreateFiling.CreateEntryOutcome.Marked] = 2,
        });
        again.Faults.Should().Be(0);
        StoredMarker().Created.Keys.Should().BeEquivalentTo([Archive, Child], "C is Resolved now: each is entered");
        var planned = await PlannedAccessAsync(Archive);

        var pass = await RetryPassAsync();

        pass.GetProperty("aligned").GetInt32().Should().Be(1);
        foreach (var document in new[] { Archive, Child })
        {
            ShouldHoldTheCommunicationsFiling(document);
            _world.StampedAccess("sprk_document", document).Should().Be(planned);
        }
    }

    [Fact]
    public async Task T9_CAlreadyHasASecondArchiveWithAnUnlinkedChild_TheLinkStampsIt_ButAddsNoEntryForIt_AndItsFilingIsUnchanged()
    {
        Communication();
        Document(OtherArchive,
            ("sprk_isemailarchive", true), ("sprk_relatedcommunication", CommunicationRef), ("sprk_matter", MatterRef(NewMatter)));
        ChildOf(OtherChild, OtherArchive);
        UnlinkedArchive();
        ChildOf(Child, Archive);
        var filingBefore = EmailDocumentFilingMirror.FiledRecordsOf(_world.Row(OtherChild)).ToArray();

        await CrossPathLinkAsync();

        Held(_world.Row(OtherChild), "sprk_relatedcommunication").Should().Be(CommunicationId,
            "a stated behaviour: the mirror's stamp reaches every parent-only child of C's archives");
        StoredMarker().Created.Keys.Should().BeEquivalentTo([Archive, Child], "entries only for the linked archive and its own children");
        EmailDocumentFilingMirror.FiledRecordsOf(_world.Row(OtherChild)).Should().BeEquivalentTo(filingBefore);
        Held(_world.Row(OtherArchive), "sprk_matter").Should().Be(NewMatter, "the other archive is not touched");
    }

    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════
    // 10: the hand-over runs twice for a C already Resolved at link time
    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task T10_TheHandOverRunsTwice_ForACResolvedAtLinkTime_OneEntryPerDocument_AndOneRetryFilesThem()
    {
        Communication();
        UnlinkedArchive();
        ChildOf(Child, Archive);
        var linkedArchiveIds = new List<Guid>();
        await CrossPathLinkAsync(linkedArchiveIds);
        var markerAfterLink = _world.CommunicationRow.GetAttributeValue<string>(Marker);
        markerAfterLink.Should().NotBeNull();

        var again = await HandOverAgainAsync(linkedArchiveIds);

        again.ChildrenStamped.Should().Be(0, "the stamp is conditional: the child holds C's link already");
        again.Faults.Should().Be(0);
        var marker = _world.CommunicationRow.GetAttributeValue<string>(Marker);
        foreach (var document in new[] { Archive, Child })
        {
            Regex.Matches(marker!, document.ToString("D")).Count.Should().Be(1, $"one entry for {document}, not two");
        }

        marker.Should().Be(markerAfterLink, "the second hand-over re-writes the same entries, bound to the same filing");
        StoredMarker().State.Should().Be(EmailDocumentFilingPendingMarker.MarkerState.Valid);

        var pass = await RetryPassAsync();

        pass.GetProperty("aligned").GetInt32().Should().Be(1);
        ShouldHoldTheCommunicationsFiling(Archive);
        ShouldHoldTheCommunicationsFiling(Child);
        _world.CommunicationRow.GetAttributeValue<string>(Marker).Should().BeNull();
    }
}
