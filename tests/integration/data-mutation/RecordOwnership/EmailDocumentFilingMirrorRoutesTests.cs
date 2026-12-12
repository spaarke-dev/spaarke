// KEEP path classification (ADR-038 §2 + tests/CLAUDE.md):
//   - Category: `data-mutation`
//   - Path:     `tests/integration/data-mutation/RecordOwnership/**`
//   - Justification: spaarkeai-word-add-in-r1 task 154 (acceptance criterion 1) — re-filing an email communication through the
//     two routes that write its filing (PATCH /api/communications/{id}/filing and the field-mapping push) leaves every email
//     document of it filed to the communication's records (its primary in the direct lookup of its table, every other record in
//     sprk_related{type}), and writes nothing to a document hand-linked to the old record.
//
// The REAL route handlers, the REAL resolver and the REAL mirror run over EmailFilingMirrorWorld (Dataverse, the index queue and
// the caller's rights are the only doubles, ADR-038 §4). EmailDocumentFilingMirrorTests holds the mirror's own cases.

using System.Security.Claims;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api;
using Sprk.Bff.Api.Api.FieldMappings;
using Sprk.Bff.Api.Models.FieldMapping;
using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Tests.DataMutation.Communication;
using Sprk.Bff.Api.Tests.Domain.Dataverse.FieldMapping;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;
using static Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership.EmailFilingMirrorWorld;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership;

public sealed class EmailDocumentFilingMirrorRoutesTests
{
    private const AccessRights ReadAndAppendTo = AccessRights.Read | AccessRights.AppendTo;

    private readonly EmailFilingMirrorWorld _world = new();
    private readonly SecureChildOwnershipAiToolTests.ScriptedUserClient _user = new(OwnershipDirectory.CallerUserId);

    public EmailDocumentFilingMirrorRoutesTests()
    {
        // A PATCH Dataverse accepted is on the row when the resolver reads it after the change.
        _user.OnPatch = _world.Directory.ApplyPatch;
    }

    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════
    // PATCH /api/communications/{id}/filing
    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════

    private Task<IResult> FilingPatchAsync(Dictionary<string, object?> payload) =>
        CommunicationEndpoints.RefileCommunicationAsync(
            CommunicationId, JsonSerializer.SerializeToElement(payload), _user, _world.Resolver, _world.Restamper, _world.Children,
            new Mock<IGenericEntityService>().AnsweringTheGuardFrom(q => _world.Directory.Answer(q)).Object,
            signalTrigger: null, CallerContext(), NullLogger<Program>.Instance, CancellationToken.None);

    private static HttpContext CallerContext() => new DefaultHttpContext
    {
        RequestServices = new ServiceCollection().BuildServiceProvider(),
        User = new ClaimsPrincipal(new ClaimsIdentity(new[]
        {
            new Claim("oid", OwnershipDirectory.CallerOid.ToString()),
            new Claim("http://schemas.microsoft.com/identity/claims/objectidentifier", OwnershipDirectory.CallerOid.ToString()),
        }, "test")),
    };

    private static int? Status(IResult result) => ((IStatusCodeHttpResult)result).StatusCode;

    private static string Body(IResult result) =>
        result is ProblemHttpResult problem ? JsonSerializer.Serialize(problem.ProblemDetails) : string.Empty;

    private static Dictionary<string, object?> FileUnderMatter(Guid matter) =>
        new() { ["sprk_RegardingMatter@odata.bind"] = $"/sprk_matters({matter:D})" };

    private void ShouldBeFiledOnlyTo(Guid document, Guid matter)
    {
        Held(_world.Row(document), "sprk_matter").Should().Be(matter, "the communication's primary goes to the direct lookup of its table");
        _world.Row(document).Attributes.ContainsKey("sprk_relatedmatter").Should().BeFalse("a stale related value the mirror owns is cleared");
    }

    private void HandLinkedIsUntouched(long version)
    {
        Held(_world.Row(HandLinked), "sprk_matter").Should().Be(OldMatter, "a document hand-linked to the old record is not the email's");
        _world.Directory.Version("sprk_document", HandLinked).Should().Be(version);
        _world.DocumentWrites.Should().NotContain(w => w.Id == HandLinked);
    }

    [Fact]
    public async Task TheFilingPatch_ReFilingAnEmail_LeavesEveryEmailDocumentOnTheNewRecord_AndAHandLinkedDocumentOnTheOld()
    {
        _world.StandardDocuments();
        var handLinkedVersion = _world.Directory.Version("sprk_document", HandLinked);

        var result = await FilingPatchAsync(FileUnderMatter(NewMatter));

        Status(result).Should().Be(StatusCodes.Status204NoContent, Body(result));
        _user.Patches.Should().ContainSingle("the communication's own change was written");
        Held(_world.CommunicationRow, "sprk_regardingmatter").Should().Be(NewMatter);
        foreach (var document in EmailDocuments)
            ShouldBeFiledOnlyTo(document, NewMatter);
        Held(_world.Row(Eml), "sprk_relatedcommunication").Should().Be(CommunicationId, "the link that makes it an email document stays");
        Held(_world.Row(SavedAttachment), "sprk_parentdocument").Should().Be(Eml);
        HandLinkedIsUntouched(handLinkedVersion);
        _world.MarkerWrites.Should().BeEmpty();
    }

    [Fact]
    public async Task TheFilingPatch_RefusedByDataverse_AlignsNoDocument_AndMarksNothing()
    {
        // Task 154 part 2 (uac-r2 gate K1): the caller's own PATCH is refused, so nothing of the communication moved and nothing
        // follows it — not even the attachments whose old matter sits in its related column (a shape an alignment would fix).
        _world.EmlArchive(("sprk_relatedmatter", MatterRef(OldMatter)));
        _world.Document(Attachment,
            EmailAttachmentSource, ("sprk_relatedcommunication", new Microsoft.Xrm.Sdk.EntityReference("sprk_communication", CommunicationId)),
            ("sprk_relatedmatter", MatterRef(OldMatter)));
        _user.PatchStatus = StatusCodes.Status403Forbidden;

        var result = await FilingPatchAsync(FileUnderMatter(NewMatter));

        Status(result).Should().Be(StatusCodes.Status403Forbidden, Body(result));
        Held(_world.CommunicationRow, "sprk_regardingmatter").Should().Be(OldMatter);
        _world.DocumentWrites.Should().BeEmpty();
        _world.MarkerWrites.Should().BeEmpty();
        _world.DocumentRightsAsked.Should().BeEmpty();
    }

    [Fact]
    public async Task TheFilingPatch_ACallerWithoutAppendToOnARecordTheCommunicationIsAlreadyFiledTo_IsAnswered404_AndNothingIsWritten()
    {
        // M5 end to end: the mirror files ALL of the communication's records, so the caller needs Read and AppendTo on the project
        // it already holds too, not only on the matter this PATCH names.
        _world.EmailCommunication(
            ("sprk_regardingmatter", MatterRef(OldMatter)), ("sprk_regardingproject", ProjectRef(Project)));
        _world.StandardDocuments();
        _user.NoAppendTo.Add(Project);
        var communicationVersion = _world.Directory.Version("sprk_communication", CommunicationId);

        var result = await FilingPatchAsync(FileUnderMatter(NewMatter));

        Status(result).Should().Be(StatusCodes.Status404NotFound, Body(result));
        Body(result).Should().NotContain(Project.ToString()).And.NotContain(NewMatter.ToString());
        _user.Patches.Should().BeEmpty("nothing is written, the communication included");
        _world.Directory.Version("sprk_communication", CommunicationId).Should().Be(communicationVersion);
        Held(_world.CommunicationRow, "sprk_regardingmatter").Should().Be(OldMatter);
        _world.DocumentWrites.Should().BeEmpty();
        foreach (var document in EmailDocuments)
            Held(_world.Row(document), "sprk_matter").Should().Be(OldMatter);
    }

    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════
    // The field-mapping push
    // ═════════════════════════════════════════════════════════════════════════════════════════════════════════════

    /// <summary>The push, re-filing the communication to <paramref name="matter"/> by a lookup rule, as the person the world's
    /// caller is. The share service answers <paramref name="rights"/> (none on <paramref name="denied"/>).</summary>
    private Task<(int Updated, int Failed, int Skipped, Sprk.Bff.Api.Api.FieldMappings.Dtos.PushFieldMappingsError[] Errors,
        Sprk.Bff.Api.Api.FieldMappings.Dtos.FieldMappingResultDto[] FieldResults)> PushAsync(
        Guid matter, AccessRights rights, params Guid[] denied)
    {
        var rule = new FieldMappingRuleDto
        {
            SourceField = "sprk_mattersource",
            TargetField = "sprk_regardingmatter",
            SourceFieldType = "Lookup",
            TargetFieldType = "Lookup",
            Priority = 1,
        };
        var plans = new Dictionary<FieldMappingRuleDto, LookupBindPlan>(ReferenceEqualityComparer.Instance)
        {
            [rule] = new("sprk_RegardingMatter@odata.bind", $"/sprk_matters({matter:D})", null),
        };
        var scopes = new ServiceCollection()
            .AddSingleton<IRecordOwnershipResolver>(_world.Resolver)
            .AddSingleton(_world.Children)
            .AddSingleton(_world.RightsOf(rights, denied))
            .BuildServiceProvider()
            .GetRequiredService<IServiceScopeFactory>();

        var fields = new Mock<IFieldMappingDataverseService>(MockBehavior.Strict);
        fields
            .Setup(f => f.UpdateExistingRecordFieldsAsync(
                It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<Dictionary<string, object?>>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .Callback<string, Guid, Dictionary<string, object?>, Guid?, CancellationToken>((table, id, payload, _, _) =>
                _world.Directory.ApplyPatch(table, id, payload))
            .Returns(Task.CompletedTask);

        return FieldMappingEndpoints.ApplyMappingsToChildRecordsAsync(
            PermissivePushSourceGate.AllowingEveryChild(), fields.Object, _world.Restamper,
            [rule], new Dictionary<string, object?> { ["sprk_mattersource"] = Guid.NewGuid() },
            "sprk_communication", [CommunicationId], OwnershipDirectory.CallerUserId, NullLogger.Instance, CancellationToken.None,
            scopes, rootFiling: null, lookupBinds: plans, appOnlyEntities: PrivateMessageGuardFixtures.NoPrivateMessage());
    }

    [Fact]
    public async Task TheFieldMappingPush_ReFilingAnEmail_LeavesEveryEmailDocumentOnTheNewRecord_AndAHandLinkedDocumentOnTheOld()
    {
        _world.StandardDocuments();
        var handLinkedVersion = _world.Directory.Version("sprk_document", HandLinked);

        var push = await PushAsync(NewMatter, ReadAndAppendTo);

        push.Failed.Should().Be(0, string.Join("; ", push.Errors.Select(e => e.Error)));
        push.Updated.Should().Be(1);
        Held(_world.CommunicationRow, "sprk_regardingmatter").Should().Be(NewMatter);
        foreach (var document in EmailDocuments)
            ShouldBeFiledOnlyTo(document, NewMatter);
        HandLinkedIsUntouched(handLinkedVersion);
        _world.MarkerWrites.Should().BeEmpty();
    }

    [Fact]
    public async Task TheFieldMappingPush_APersonWithoutAppendToOnARecordTheCommunicationIsAlreadyFiledTo_FailsThatChildAsNotFound_AndWritesNothing()
    {
        _world.EmailCommunication(
            ("sprk_regardingmatter", MatterRef(OldMatter)), ("sprk_regardingproject", ProjectRef(Project)));
        _world.StandardDocuments();

        var push = await PushAsync(NewMatter, ReadAndAppendTo, denied: Project);

        push.Updated.Should().Be(0);
        push.Failed.Should().Be(1);
        var error = push.Errors.Should().ContainSingle().Subject.Error;
        error.Should().Contain(RecordOwnerRefusal.RecordMissing.ToString()).And.NotContain(Project.ToString())
            .And.NotContain(NewMatter.ToString());
        Held(_world.CommunicationRow, "sprk_regardingmatter").Should().Be(OldMatter, "nothing was written, the communication included");
        _world.DocumentWrites.Should().BeEmpty();
        foreach (var document in EmailDocuments)
            Held(_world.Row(document), "sprk_matter").Should().Be(OldMatter);
    }
}
