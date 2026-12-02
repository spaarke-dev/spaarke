using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Dataverse;

/// <summary>
/// spaarke-intake-pipeline-r1 task 015 (review F2): the canonical <c>sprk_analysis</c> / <c>sprk_analysisoutput</c> create,
/// extended with a caller-fixed id and a service-request regarding target, through the rows
/// <see cref="DataverseServiceClientImpl.CreateAnalysisAsync(AnalysisCreateRequest, CancellationToken)"/> and
/// <see cref="DataverseServiceClientImpl.CreateAnalysisOutputAsync"/> create (their builders run without a live ServiceClient).
/// The positional overload's callers keep their behaviour: a request with only its fields builds the row it always built.
/// </summary>
/// <remarks>KEEP path: tests/unit/domain/** (ADR-038 §2 #7, pure domain mapping logic), beside <c>AnalysisRegardingWriteTests</c>.</remarks>
public class AnalysisCreateBuilderTests
{
    private static readonly Guid Team = Guid.Parse("01500000-0000-4000-8000-0000000000f1");
    private static readonly Guid Document = Guid.Parse("01500000-0000-4000-8000-0000000000d1");
    private static readonly Guid ServiceRequest = Guid.Parse("01500000-0000-4000-8000-0000000000a1");
    private static readonly Guid FixedId = Guid.Parse("01500000-0000-4000-8000-0000000000a9");
    private static readonly Guid RecordTypeRef = Guid.Parse("01500000-0000-4000-8000-0000000000c1");

    private int _reads;

    private Task<Entity> BuildAsync(AnalysisCreateRequest request) =>
        DataverseServiceClientImpl.BuildAnalysisForCreateAsync(
            request,
            (_, _) =>
            {
                _reads++;
                return Task.FromResult<Entity?>(new Entity("sprk_recordtype_ref", RecordTypeRef) { ["sprk_recorddisplayname"] = "Service Request" });
            },
            (table, id, _, _) =>
            {
                _reads++;
                return Task.FromResult(new Entity(table, id) { ["sprk_name"] = "SR-0001" });
            },
            NullLogger.Instance,
            CancellationToken.None);

    [Fact(DisplayName = "Positional fields only: the row is the one the positional overload always built (no id, no new columns)")]
    public async Task APositionalRequest_BuildsTheSameRowAsBefore()
    {
        var row = await BuildAsync(new AnalysisCreateRequest { DocumentId = Document, Name = "Reviewed", OwningTeamId = Team });

        row.LogicalName.Should().Be("sprk_analysis");
        row.Id.Should().Be(Guid.Empty, "Dataverse mints the key for every positional caller");
        row.Attributes.Keys.Should().BeEquivalentTo(new[] { "sprk_name", "statuscode", "ownerid", "sprk_documentid" });
        row.GetAttributeValue<EntityReference>("ownerid").Id.Should().Be(Team);
        _reads.Should().Be(0, "no regarding target, no reads");
    }

    [Fact(DisplayName = "Task 015: a fixed id, the service-request regarding set (ADR-024) and the standard stamp")]
    public async Task AServiceRequestRegarding_WritesTheAdr024SetOnItsLookup_WithTheFixedIdAndStamp()
    {
        var row = await BuildAsync(new AnalysisCreateRequest
        {
            Id = FixedId,
            DocumentId = Document,
            RegardingServiceRequestId = ServiceRequest,
            Name = "NDA review",
            OwningTeamId = Team,
            SourceStandard = "Spaarke NDA - Mutual v1.2",
        });

        row.Id.Should().Be(FixedId);
        var lookup = row.GetAttributeValue<EntityReference>("sprk_regardingservicerequest");
        lookup.LogicalName.Should().Be("sprk_servicerequest");
        lookup.Id.Should().Be(ServiceRequest);
        row["sprk_regardingrecordid"].Should().Be(ServiceRequest.ToString("D"));
        row["sprk_regardingrecordname"].Should().Be("SR-0001", "the true name is read from the request");
        row.GetAttributeValue<EntityReference>("sprk_regardingrecordtype").Id.Should().Be(RecordTypeRef);
        row["sprk_sourcestandard"].Should().Be("Spaarke NDA - Mutual v1.2");
        row.Contains("sprk_regardingmatter").Should().BeFalse();
        row.Contains("sprk_regardingproject").Should().BeFalse();
        row.Contains("sprk_regardingrecordurl").Should().BeFalse("sprk_analysis carries the reduced ADR-024 set");
    }

    [Fact(DisplayName = "Task 015: a service request is still refused as a matter/project Regarding target (other callers unchanged)")]
    public async Task AServiceRequestAsTheMatterProjectTarget_IsStillRefused()
    {
        var act = () => BuildAsync(new AnalysisCreateRequest
        {
            DocumentId = Document,
            Regarding = new AnalysisRegardingTarget("sprk_servicerequest", ServiceRequest, null),
            OwningTeamId = Team,
        });

        (await act.Should().ThrowAsync<ArgumentException>()).Which.Message.Should().Contain("Unsupported regarding entity type");
        _reads.Should().Be(0, "refused before any I/O");
    }

    [Fact(DisplayName = "Task 015: one regarding set per row; both targets refuse before any read")]
    public async Task BothRegardingTargets_AreRefusedBeforeAnyRead()
    {
        var act = () => BuildAsync(new AnalysisCreateRequest
        {
            DocumentId = Document,
            Regarding = new AnalysisRegardingTarget("sprk_matter", Guid.NewGuid(), null),
            RegardingServiceRequestId = ServiceRequest,
            OwningTeamId = Team,
        });

        await act.Should().ThrowAsync<ArgumentException>();
        _reads.Should().Be(0);
    }

    [Fact(DisplayName = "Task 146 unchanged: no owning team refuses; no anchor refuses")]
    public async Task TheOwnerAndAnchorRefusalsAreUnchanged()
    {
        await ((Func<Task>)(() => BuildAsync(new AnalysisCreateRequest { DocumentId = Document })))
            .Should().ThrowAsync<InvalidOperationException>();
        await ((Func<Task>)(() => BuildAsync(new AnalysisCreateRequest { OwningTeamId = Team })))
            .Should().ThrowAsync<ArgumentException>();
        (await BuildAsync(new AnalysisCreateRequest { RegardingServiceRequestId = ServiceRequest, OwningTeamId = Team }))
            .Contains("sprk_documentid").Should().BeFalse("a regarding service request is an anchor on its own");
    }

    [Fact(DisplayName = "Task 015: an output's FixedId is its key; without it Dataverse mints one, as before")]
    public void AnOutputsFixedId_IsItsKey_AndItsAbsenceChangesNothing()
    {
        var output = new AnalysisOutputEntity { Name = "NDA clause table", Value = "{}", AnalysisId = FixedId, OwningTeamId = Team };

        DataverseServiceClientImpl.BuildAnalysisOutputForCreate(output).Id.Should().Be(Guid.Empty);
        output.Id = Guid.NewGuid(); // the read model's key never decides a create
        DataverseServiceClientImpl.BuildAnalysisOutputForCreate(output).Id.Should().Be(Guid.Empty);

        output.FixedId = Document;
        var row = DataverseServiceClientImpl.BuildAnalysisOutputForCreate(output);
        row.Id.Should().Be(Document);
        row.GetAttributeValue<EntityReference>("sprk_analysisid").Id.Should().Be(FixedId);
        row.GetAttributeValue<EntityReference>("ownerid").Id.Should().Be(Team);
    }
}
