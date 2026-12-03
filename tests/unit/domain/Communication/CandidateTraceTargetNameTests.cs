using System.Text.Json;
using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Communication.Engine;
using Sprk.Bff.Api.Services.Communication.Models;
using Sprk.Bff.Api.Tests.Services.Communication;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Communication;

/// <summary>
/// spaarkeai-word-add-in-r1 task 149 (ISS-045, #3554): the association engine's candidate trace carries the target record's
/// own name when a rung's target had one, so the review card is titled with the record. Before, the trace carried only the
/// target id, and the review panel took the first <c>name="…"</c> token of any contributor — for the attachment-document rung
/// that is the matching document's FILE name, which titled a matter's card "&lt;file&gt;.pdf · Matter · 90% match".
/// </summary>
/// <remarks>Pure mapping + serialization: the ladder mapper and the provenance serializer the column write uses
/// (<see cref="IncomingAssociationResolver.SerializeProvenance"/>). Names and ids are synthetic.</remarks>
[Trait("status", "task-149-word-add-in-r1")]
public sealed class CandidateTraceTargetNameTests
{
    private const string MatterField = "sprk_regardingmatter";
    private const string MatterName = "Northwind v Contoso";
    private static readonly Guid MatterId = Guid.Parse("14900000-0000-4000-8000-000000000001");
    private static readonly Guid DocumentId = Guid.Parse("14900000-0000-4000-8000-0000000000d1");

    private static RungMatch AttachmentDocument(string? targetName) => new()
    {
        RegardingFieldName = MatterField,
        Target = new EntityReference("sprk_matter", MatterId) { Name = targetName },
        Confidence = 0.90,
        Provenance = $"attachment-document:document={DocumentId:D}:name=\"Synthetic Exhibit A.pdf\":link=sprk_matter:target=sprk_matter",
        Rung = RungKind.DocumentAssociation,
    };

    private static RungMatch ThreadContinuity() => new()
    {
        RegardingFieldName = MatterField,
        Target = new EntityReference("sprk_matter", MatterId),
        Confidence = 0.90,
        Provenance = "thread-continuity:synthetic",
        Rung = RungKind.ThreadContinuity,
    };

    private static AssociationDecision Decide(params RungMatch[] matches) =>
        AssociationTestSupport.Mapper(enabled: true, threshold: 0.85)
            .Decide(matches, CommunicationDirection.Incoming, tenantKey: null);

    [Fact]
    public void Decide_RungTargetCarriesName_CandidateTraceCarriesTargetName()
    {
        var decision = Decide(AttachmentDocument(MatterName));

        decision.Provenance.Candidates.Should().ContainSingle()
            .Which.TargetName.Should().Be(MatterName);
    }

    [Fact]
    public void Decide_FirstContributorTargetUnnamed_TakesNameFromAnotherContributor()
    {
        // The thread-continuity match comes first and its target carries no name; the attachment rung's target does.
        var decision = Decide(ThreadContinuity(), AttachmentDocument(MatterName));

        decision.Provenance.Candidates.Should().ContainSingle()
            .Which.TargetName.Should().Be(MatterName);
    }

    [Fact]
    public void Decide_NoRungTargetNamed_TargetNameIsNull()
    {
        var decision = Decide(ThreadContinuity(), AttachmentDocument(targetName: null));

        decision.Provenance.Candidates.Should().ContainSingle()
            .Which.TargetName.Should().BeNull();
    }

    [Fact]
    public void Decide_NamedTarget_DecisionIsUnchangedByTheName()
    {
        var named = Decide(ThreadContinuity(), AttachmentDocument(MatterName));
        var unnamed = Decide(ThreadContinuity(), AttachmentDocument(targetName: null));

        named.Status.Should().Be(unnamed.Status);
        named.AutoFiled.Should().Be(unnamed.AutoFiled);
        named.RegardingWrites.Keys.Should().BeEquivalentTo(unnamed.RegardingWrites.Keys);
        named.Provenance.Candidates.Single().ReinforcedConfidence
            .Should().Be(unnamed.Provenance.Candidates.Single().ReinforcedConfidence);
        named.Provenance.Candidates.Single().Written.Should().Be(unnamed.Provenance.Candidates.Single().Written);
    }

    [Fact]
    public void SerializeProvenance_NamedTarget_WritesCamelCaseTargetName()
    {
        var json = IncomingAssociationResolver.SerializeProvenance(Decide(AttachmentDocument(MatterName)).Provenance);

        using var parsed = JsonDocument.Parse(json);
        var candidate = parsed.RootElement.GetProperty("candidates")[0];
        candidate.GetProperty("targetName").GetString().Should().Be(MatterName);
        candidate.TryGetProperty("TargetName", out _).Should().BeFalse();
    }

    [Fact]
    public void SerializeProvenance_UnnamedTarget_OmitsTargetName()
    {
        var json = IncomingAssociationResolver.SerializeProvenance(Decide(AttachmentDocument(targetName: null)).Provenance);

        using var parsed = JsonDocument.Parse(json);
        var candidate = parsed.RootElement.GetProperty("candidates")[0];
        candidate.TryGetProperty("targetName", out _).Should().BeFalse();
        candidate.GetProperty("targetId").GetString().Should().Be(MatterId.ToString("D"));
    }
}
