// KEEP path classification (ADR-038 §2 + tests/CLAUDE.md):
//   - Category: `data-mutation`
//   - Path:     `tests/integration/data-mutation/RecordOwnership/**`
//   - Justification: spaarkeai-word-add-in-r1 task 157 fix round 1 (finding 5) — the Outlook dialog's Clear removes EVERY filing of the
//     email's communication (C), not only the one record the identity answer names: one body through PATCH /api/communications/{id}/filing
//     that nulls the four typed regarding lookups (sprk_RegardingMatter / Project / Invoice / WorkAssignment, the navigation names of
//     sprk_communication) and the five ADR-024 pair fields the review panel's clear sends (ConnectionsWriteHandler.clearPrimaryRegarding).
//     Pins that the route accepts that body for a C filed to a matter AND a project, including nulls on lookups that are already empty,
//     and that C's documents are unfiled with it. Fix round 3 (D-R4, superseding round 1's D-R2): the dialog's Clear never confirms;
//     the body alone clears a C that is not Resolved, its status unchanged and its documents' own filing untouched.
//
// The REAL filing route, the REAL resolver and the REAL mirror run over EmailFilingMirrorWorld (Dataverse, the index queue and the
// caller's rights are the only doubles, ADR-038 §4), set up as CommunicationStatusOnlyFilingPatchTests.

using System.Security.Claims;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Communication.Engine;
using Sprk.Bff.Api.Tests.DataMutation.Communication;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;
using static Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership.EmailFilingMirrorWorld;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.RecordOwnership;

[Trait("status", "task-157-word-add-in-r1")]
public sealed class CommunicationFullClearFilingPatchTests
{
    private static EntityReference CommunicationRef => new("sprk_communication", CommunicationId);

    /// <summary>The Outlook dialog's Clear body (office-addins <c>communicationFilingService.buildClearBody</c>), byte for byte in keys.</summary>
    internal static readonly IReadOnlyDictionary<string, object?> FullClearBody = new Dictionary<string, object?>
    {
        ["sprk_RegardingMatter@odata.bind"] = null,
        ["sprk_RegardingProject@odata.bind"] = null,
        ["sprk_RegardingInvoice@odata.bind"] = null,
        ["sprk_RegardingWorkAssignment@odata.bind"] = null,
        ["sprk_regardingrecordid"] = null,
        ["sprk_regardingrecordname"] = null,
        ["sprk_regardingrecordnumber"] = null,
        ["sprk_regardingrecordurl"] = null,
        ["sprk_RegardingRecordType@odata.bind"] = null,
    };

    private static readonly string[] TypedLookups =
        ["sprk_regardingmatter", "sprk_regardingproject", "sprk_regardinginvoice", "sprk_regardingworkassignment"];

    private readonly EmailFilingMirrorWorld _world = new();

    public CommunicationFullClearFilingPatchTests()
    {
        // The private-message write guard's read (fm task 056) answered from the world: C is an ordinary message.
        _world.AppOnly.AnsweringTheGuardFrom(q => _world.Directory.Answer(q));
    }

    /// <summary>C (Resolved by default) filed to the new matter AND a project, with its pair, and its email documents filed with it.</summary>
    private void FiledToAMatterAndAProject(int? status = null)
    {
        var columns = new List<(string, object)>
        {
            ("sprk_regardingmatter", MatterRef(NewMatter)),
            ("sprk_regardingproject", ProjectRef(Project)),
            ("sprk_regardingrecordid", NewMatter.ToString("D")),
            ("sprk_regardingrecordname", "New matter"),
        };
        if (status is { } value)
            columns.Add(("sprk_associationstatus", new OptionSetValue(value)));
        _world.EmailCommunication(columns.ToArray());
        _world.EmlArchive(("sprk_matter", MatterRef(NewMatter)));
        _world.Document(Attachment, EmailAttachmentSource, ("sprk_relatedcommunication", CommunicationRef),
            ("sprk_matter", MatterRef(NewMatter)));
        _world.Document(SavedAttachment, ("sprk_parentdocument", new EntityReference("sprk_document", Eml)),
            ("sprk_matter", MatterRef(NewMatter)));
    }

    private SecureChildOwnershipAiToolTests.ScriptedUserClient User()
    {
        var user = new SecureChildOwnershipAiToolTests.ScriptedUserClient(OwnershipDirectory.CallerUserId);
        user.OnPatch = _world.Directory.ApplyPatch;
        return user;
    }

    private Task<IResult> PatchAsync(SecureChildOwnershipAiToolTests.ScriptedUserClient user, IReadOnlyDictionary<string, object?> body) =>
        CommunicationEndpoints.RefileCommunicationAsync(
            CommunicationId,
            JsonSerializer.SerializeToElement(body),
            user, _world.Resolver, _world.Restamper, _world.Children,
            new Mock<IGenericEntityService>().AnsweringTheGuardFrom(q => _world.Directory.Answer(q)).Object,
            signalTrigger: null, CallerContext(), NullLogger<Program>.Instance, CancellationToken.None);

    private HttpContext CallerContext() => new DefaultHttpContext
    {
        RequestServices = new ServiceCollection().AddSingleton(_world.NewMirror()).BuildServiceProvider(),
        User = new ClaimsPrincipal(new ClaimsIdentity(new[]
        {
            new Claim("oid", OwnershipDirectory.CallerOid.ToString()),
            new Claim("http://schemas.microsoft.com/identity/claims/objectidentifier", OwnershipDirectory.CallerOid.ToString()),
        }, "test")),
    };

    private static int Status(IResult result) => ((IStatusCodeHttpResult)result).StatusCode ?? 0;

    private static string Body(IResult result) =>
        result is ProblemHttpResult problem ? JsonSerializer.Serialize(problem.ProblemDetails) : string.Empty;

    private static int LeftBehind(IResult result) =>
        result is Ok<ChildRecordEndpoints.CommunicationStatusChanged> ok ? ok.Value!.DocumentsLeftBehind : 0;

    private void CommunicationHoldsNoFiling()
    {
        foreach (var lookup in TypedLookups)
            Held(_world.CommunicationRow, lookup).Should().BeNull($"Clear removes every filing of C, {lookup} included");
        _world.CommunicationRow.GetAttributeValue<string>("sprk_regardingrecordid").Should().BeNullOrEmpty();
    }

    [Fact]
    public async Task TheDialogsClearBody_OnACFiledToAMatterAndAProject_IsAccepted_CHoldsNoFiling_AndItsDocumentsAreUnfiled()
    {
        FiledToAMatterAndAProject();

        var result = await PatchAsync(User(), FullClearBody);

        Status(result).Should().BeOneOf(new[] { StatusCodes.Status204NoContent, StatusCodes.Status200OK }, Body(result));
        LeftBehind(result).Should().Be(0);
        CommunicationHoldsNoFiling();
        foreach (var document in EmailDocuments)
            Held(_world.Row(document), "sprk_matter").Should().BeNull($"{document} follows C, so it is unfiled with it");
    }

    [Fact]
    public async Task TheDialogsClearBody_AloneOnASuggestedC_IsAccepted_CHoldsNoFiling_ItsStatusIsUnchanged_AndItsEmlKeepsItsOwnFiling()
    {
        // Fix round 3 (D-R4): the dialog's Clear never confirms — the clear body alone, whatever C's status. A C that is not
        // Resolved never had its documents follow it (task 158), so the route must clear it without a confirm and the mirror
        // must not move its .eml, filed on its own to another record.
        _world.EmailCommunication(
            ("sprk_regardingmatter", MatterRef(NewMatter)),
            ("sprk_regardingrecordid", NewMatter.ToString("D")),
            ("sprk_regardingrecordname", "New matter"),
            ("sprk_associationstatus", new OptionSetValue(AssociationStatusCodes.Suggested)));
        _world.EmlArchive(("sprk_matter", MatterRef(OldMatter)));

        var result = await PatchAsync(User(), FullClearBody);

        Status(result).Should().BeOneOf(new[] { StatusCodes.Status204NoContent, StatusCodes.Status200OK }, Body(result));
        CommunicationHoldsNoFiling();
        _world.CommunicationRow.GetAttributeValue<OptionSetValue>("sprk_associationstatus")?.Value
            .Should().Be(AssociationStatusCodes.Suggested, "the clear alone confirms nothing");
        Held(_world.Row(Eml), "sprk_matter").Should().Be(OldMatter, "the .eml never followed a Suggested C, so it keeps its own filing");
        _world.DocumentWrites.Should().NotContain(w => w.Id == Eml, "the mirror moves nothing for a C that is not Resolved");
    }

    [Fact]
    public async Task ConfirmThenClear_TheReviewPanelUndosOrder_OnASuggestedC_UnfilesItsDocumentsToo()
    {
        // The review panel Undo's order: the status-only confirm first, then the clear, so the filing is cleared while C is
        // confirmed and its documents are unfiled with it. (Fix round 1's D-R2 had the dialog send this order too; fix round 3,
        // D-R4, superseded it: the dialog's Clear never confirms.)
        FiledToAMatterAndAProject(AssociationStatusCodes.Suggested);
        var user = User();

        var confirm = await PatchAsync(user, new Dictionary<string, object?> { ["sprk_associationstatus"] = AssociationStatusCodes.Resolved });
        var clear = await PatchAsync(user, FullClearBody);

        Status(confirm).Should().BeOneOf(new[] { StatusCodes.Status204NoContent, StatusCodes.Status200OK }, Body(confirm));
        Status(clear).Should().BeOneOf(new[] { StatusCodes.Status204NoContent, StatusCodes.Status200OK }, Body(clear));
        CommunicationHoldsNoFiling();
        foreach (var document in EmailDocuments)
            Held(_world.Row(document), "sprk_matter").Should().BeNull($"{document} is unfiled with the confirmed C");
    }
}
