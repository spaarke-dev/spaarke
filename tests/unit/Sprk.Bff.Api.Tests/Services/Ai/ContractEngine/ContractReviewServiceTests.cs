using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Xrm.Sdk;
using Moq;
using Sprk.Bff.Api.Infrastructure.DI;
using Sprk.Bff.Api.Services.Ai.AgentProfiles;
using Sprk.Bff.Api.Services.Ai.ContractEngine;
using Sprk.Bff.Api.Services.Ai.PlaybookRuns;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Services.Intake;
using Sprk.Bff.Api.Tests.Domain.Ai.AgentProfiles;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Ai.ContractEngine;

/// <summary>
/// <see cref="ContractReviewService"/> start and read (specialist-legal-agents-contracts-r2 task 020; FR-02, FR-03, FR-06, FR-09, FR-13, NFR-01): the
/// order of the checks (every refusal before any run row, dispatch or model call), the identity the run is issued with, the one dispatch, and the
/// owner-only read. The real service, profile chain, run store, identity and dispatcher run over in-memory boundaries (<see cref="ContractReviewRig"/>).
/// </summary>
public sealed class ContractReviewServiceTests
{
    private const string RunTable = ContractRunDataverse.RunTable;

    // ---------------------------------------------------------------------------------------------------------------------------
    // A start issues the run and dispatches once
    // ---------------------------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("nda", "mutual", "nda")]
    [InlineData("msa", "customer", "msa")]
    [InlineData("svc", "provider", "services")]
    [InlineData("lic", "licensor", "licensing")]
    [InlineData("dpa", "controller", "dpa")]
    public async Task Start_PerPractice_IssuesTheRun_WithIdentityTypeSideAndProfile_AndDispatchesExactlyOnce(string practice, string side, string type)
    {
        var rig = new ContractReviewRig();

        var (start, runId) = await rig.StartAsync(practice, side);

        start.Outcome.Should().Be(ContractReviewStartOutcome.Started, start.Code);
        start.Code.Should().BeNull();
        start.ContractType.Should().Be(type);
        start.Side.Should().Be(side);
        start.ReviewId.Should().Be("spk-rv-" + runId.ToString("N"));
        start.RouteCode.Should().MatchRegex(@"^SPK-C-[A-Z0-9]{4}$");
        start.RouteCodeDisplay.Should().StartWith("⟨SPK·C·").And.EndWith("⟩");
        start.ConsoleLink.Should().StartWith("https://");

        var run = rig.Dataverse.Row(RunTable, runId)!;
        run.GetAttributeValue<OptionSetValue>("sprk_status").Value.Should().Be(1, "Running until the completion ends it");
        run.GetAttributeValue<EntityReference>("sprk_triggeredby").Id.Should().Be(AgentProfileTestData.CallerAUser);
        run.GetAttributeValue<string>("sprk_reviewref").Should().Be(start.ReviewId);
        run.GetAttributeValue<string>("sprk_routecode").Should().Be(start.RouteCode);
        var resolution = await rig.Profiles.Resolver.ResolveAsync(AgentProfileTestData.TenantPrincipal(AgentProfileTestData.CallerAOid), null, CancellationToken.None);
        run.GetAttributeValue<string>("sprk_profilehash").Should().Be(resolution.Profile!.VersionHash, "the profile version the run started with is recorded (FR-15)");
        run.GetAttributeValue<string>("sprk_inputcontextjson").Should().Contain($"\"reviewType\":\"{type}\"").And.Contain($"\"reviewSide\":\"{side}\"");

        rig.Dispatches.Should().Be(1, "one dispatch per run");
        rig.DispatchRows.Should().Be(1);
        rig.Dataverse.NodeRows(runId).Should().ContainSingle().Which.GetAttributeValue<string>("sprk_name").Should().Be("engine:review-segment@1");
        rig.Ai.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Start_HashesTheAiHeaders_AndStoresNoRawValue()
    {
        var rig = new ContractReviewRig();
        var http = ContractReviewRig.CallerContext(headers: new Dictionary<string, string>
        {
            [HeaderHasher.ConversationIdHeader] = "raw-conversation-id-020",
            [HeaderHasher.AgentIdHeader] = "raw-agent-id-020",
        });

        var start = await rig.Service.StartAsCallerAsync(http, "msa", "customer", ContractReviewRig.DocumentId, CancellationToken.None);

        start.Outcome.Should().Be(ContractReviewStartOutcome.Started);
        var run = rig.Dataverse.Row(RunTable, start.RunId!.Value)!;
        run.Attributes.Values.OfType<string>().Should().NotContain(v => v.Contains("raw-conversation-id-020") || v.Contains("raw-agent-id-020"));
        run.Attributes.Values.OfType<string>().Should().Contain(v => v.StartsWith(HeaderHasher.HashPrefix, StringComparison.Ordinal));
        rig.Engine.Bed.Run.Logs.AllText().Should().NotContain("raw-conversation-id-020").And.NotContain("raw-agent-id-020");
    }

    [Fact]
    public async Task Start_WithNoConsoleLinkBuilder_StillStarts_AndSaysNoLink()
    {
        var rig = new ContractReviewRig();

        var start = await rig.Service.StartAsCallerAsync(
            ContractReviewRig.CallerContext(withConsoleLink: false), "msa", "customer", ContractReviewRig.DocumentId, CancellationToken.None);

        start.Outcome.Should().Be(ContractReviewStartOutcome.Started);
        start.ConsoleLink.Should().BeNull();
    }

    // ---------------------------------------------------------------------------------------------------------------------------
    // SIDE_MISMATCH and the profile refusals: nothing is written, dispatched or asked of a model
    // ---------------------------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("msa", "supplier", false)] // the firm writes msa positions for supplier: fine, control
    [InlineData("msa", "licensor", true)] // a licence side on an msa
    [InlineData("nda", "customer", true)]
    [InlineData("dpa", "mutual", true)]
    [InlineData("lic", "controller", true)]
    [InlineData("svc", "supplier", true)] // supplier is msa's side; svc's are customer and provider
    public async Task Start_ASideTheAttorneysPositionsAreNotWrittenFor_IsSideMismatch_WithNoRunNoDispatchAndNoModelCall(string practice, string side, bool mismatch)
    {
        var rig = new ContractReviewRig();

        var start = await rig.Service.StartAsCallerAsync(ContractReviewRig.CallerContext(), practice, side, ContractReviewRig.DocumentId, CancellationToken.None);

        if (!mismatch)
        {
            start.Outcome.Should().Be(ContractReviewStartOutcome.Started);
            return;
        }

        start.Outcome.Should().Be(ContractReviewStartOutcome.Refused);
        start.Code.Should().Be(ContractReviewCodes.SideMismatch).And.Be("SIDE_MISMATCH");
        start.RunId.Should().BeNull();
        start.ReviewId.Should().BeNull();
        rig.Dataverse.Rows(RunTable).Should().BeEmpty("no run row is written for a refused side");
        rig.Dataverse.Created.Should().BeEmpty();
        rig.Dispatches.Should().Be(0);
        rig.Engine.Bed.Timeouts.Should().BeEmpty();
        rig.Ai.VerifyNoOtherCalls();
        rig.Trim.Verify(
            t => t.TrimAsync(It.IsAny<IReadOnlyList<Guid>>(), It.IsAny<Func<Guid, string?>>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()),
            Times.Never,
            "the document is not even looked up before the side is checked");
        rig.Content.Verify(c => c.LocateSourceAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Start_ASideTheProfileHasNoPositionsFor_EvenWithPositionsOnOtherSides_IsSideMismatch()
    {
        // A person layer cannot add a side: the firm wrote nothing for msa/supplier here, so even a real side of msa is a mismatch.
        var rig = new ContractReviewRig(addProfile: false);
        rig.Profiles.AddFirm(body: new ProfileLayer
        {
            Kind = ProfileLayerKind.Firm,
            GateFloor = GateRiskTier.Tier2a,
            AllowedTools = ["spaarke_review_agreement"],
            AllowedModelTiers = [AiModelTier.Standard],
            DefaultModelTier = AiModelTier.Standard,
            Positions = [new AgentPosition { TopicId = "msa.term", Side = "customer", Text = "Three years.", Source = "firm" }],
        });

        var start = await rig.Service.StartAsCallerAsync(ContractReviewRig.CallerContext(), "msa", "supplier", ContractReviewRig.DocumentId, CancellationToken.None);

        start.Code.Should().Be(ContractReviewCodes.SideMismatch);
        rig.Dispatches.Should().Be(0);
        rig.Dataverse.Rows(RunTable).Should().BeEmpty();
    }

    [Theory]
    [InlineData("nda", "mutual")]
    [InlineData("dpa", "controller")]
    [InlineData("svc", "provider")]
    public async Task Start_APracticeTheProfileHasNoPositionsForOnAnySide_IsNoPositionsForType_NotSideMismatch(string practice, string side)
    {
        // The firm wrote msa positions only. Asking for a practice it wrote nothing for is a gap in the profile, not a wrong side.
        var rig = new ContractReviewRig(addProfile: false);
        rig.Profiles.AddFirm(body: new ProfileLayer
        {
            Kind = ProfileLayerKind.Firm,
            GateFloor = GateRiskTier.Tier2a,
            AllowedTools = ["spaarke_review_agreement"],
            AllowedModelTiers = [AiModelTier.Standard],
            DefaultModelTier = AiModelTier.Standard,
            Positions =
            [
                new AgentPosition { TopicId = "msa.term", Side = "customer", Text = "Three years.", Source = "firm" },
                new AgentPosition { TopicId = "msa.term", Side = "supplier", Text = "Five years.", Source = "firm" },
            ],
        });

        var start = await rig.Service.StartAsCallerAsync(ContractReviewRig.CallerContext(), practice, side, ContractReviewRig.DocumentId, CancellationToken.None);

        start.Outcome.Should().Be(ContractReviewStartOutcome.Refused);
        start.Code.Should().Be(ContractReviewCodes.NoPositionsForType).And.Be("NO_POSITIONS_FOR_TYPE").And.NotBe(ContractReviewCodes.SideMismatch);
        rig.Dispatches.Should().Be(0);
        rig.Dataverse.Rows(RunTable).Should().BeEmpty();
        AssertNothingHappened(rig, profileRead: true);
    }

    [Fact]
    public async Task Start_APracticeWithPositionsOnlyForAnotherSide_StaysSideMismatch_NotNoPositionsForType()
    {
        var rig = new ContractReviewRig(addProfile: false);
        rig.Profiles.AddFirm(body: new ProfileLayer
        {
            Kind = ProfileLayerKind.Firm,
            GateFloor = GateRiskTier.Tier2a,
            AllowedTools = ["spaarke_review_agreement"],
            AllowedModelTiers = [AiModelTier.Standard],
            DefaultModelTier = AiModelTier.Standard,
            Positions = [new AgentPosition { TopicId = "nda.term", Side = "mutual", Text = "Two years.", Source = "firm" }],
        });

        var start = await rig.Service.StartAsCallerAsync(ContractReviewRig.CallerContext(), "nda", "disclosing", ContractReviewRig.DocumentId, CancellationToken.None);

        start.Code.Should().Be(ContractReviewCodes.SideMismatch);
    }

    [Fact]
    public async Task Start_NoProfile_RefusesNoProfile_AndNothingElseHappens()
    {
        var rig = new ContractReviewRig(addProfile: false);

        var start = await rig.Service.StartAsCallerAsync(ContractReviewRig.CallerContext(), "msa", "customer", ContractReviewRig.DocumentId, CancellationToken.None);

        start.Outcome.Should().Be(ContractReviewStartOutcome.Refused);
        start.Code.Should().Be(AgentProfileResolutionCodes.NoProfile).And.Be("NO_PROFILE");
        AssertNothingHappened(rig);
    }

    [Fact]
    public async Task Start_ACallerWithNoDataverseUser_RefusesCallerUnresolved_AndNothingElseHappens()
    {
        var rig = new ContractReviewRig();

        var start = await rig.Service.StartAsCallerAsync(
            ContractReviewRig.CallerContext(AgentProfileTestData.UnknownOid), "msa", "customer", ContractReviewRig.DocumentId, CancellationToken.None);

        start.Outcome.Should().Be(ContractReviewStartOutcome.Refused);
        start.Code.Should().Be(AgentProfileResolutionCodes.CallerUnresolved).And.Be("CALLER_UNRESOLVED");
        AssertNothingHappened(rig);
    }

    [Fact]
    public async Task Start_ACallerFlaggedExternal_RefusesCallerExternal_AndNothingElseHappens()
    {
        // uac-r2 F1: a flagged sprk_isexternal caller has no profile, so no governed contract function starts for them.
        var rig = new ContractReviewRig();
        rig.Profiles.Identity.External.Add(AgentProfileTestData.CallerAUser);

        var start = await rig.Service.StartAsCallerAsync(ContractReviewRig.CallerContext(), "msa", "customer", ContractReviewRig.DocumentId, CancellationToken.None);

        start.Outcome.Should().Be(ContractReviewStartOutcome.Refused);
        start.Code.Should().Be(AgentProfileResolutionCodes.CallerExternal).And.Be("CALLER_EXTERNAL");
        AssertNothingHappened(rig);
    }

    [Fact]
    public async Task Start_ACallerWithNoOidClaim_RefusesCallerUnresolved()
    {
        var rig = new ContractReviewRig();
        var http = ContractReviewRig.CallerContext();
        http.User = new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity([new System.Security.Claims.Claim("name", "nobody")], "test"));

        var start = await rig.Service.StartAsCallerAsync(http, "msa", "customer", ContractReviewRig.DocumentId, CancellationToken.None);

        start.Code.Should().Be(AgentProfileResolutionCodes.CallerUnresolved);
        AssertNothingHappened(rig);
    }

    [Fact]
    public async Task Start_AProfileStoreFault_IsUnavailable_NeverANoProfileOrADefault()
    {
        var rig = new ContractReviewRig();
        rig.Profiles.Data.Fault = new InvalidOperationException("Dataverse unavailable (test).");

        var start = await rig.Service.StartAsCallerAsync(ContractReviewRig.CallerContext(), "msa", "customer", ContractReviewRig.DocumentId, CancellationToken.None);

        start.Outcome.Should().Be(ContractReviewStartOutcome.Unavailable);
        start.Code.Should().Be(AgentProfileResolutionCodes.ProfileUnavailable);
        AssertNothingHappened(rig);
    }

    [Fact]
    public async Task Start_APracticeTheMapDoesNotKnow_IsRefused_BeforeAnyProfileRead()
    {
        var rig = new ContractReviewRig();

        var start = await rig.Service.StartAsCallerAsync(ContractReviewRig.CallerContext(), "employment", "customer", ContractReviewRig.DocumentId, CancellationToken.None);

        start.Outcome.Should().Be(ContractReviewStartOutcome.Refused);
        start.Code.Should().Be(ContractReviewCodes.PracticeUnknown);
        rig.Profiles.Data.Queries.Should().Be(0, "no profile is read for a practice that is not one");
        AssertNothingHappened(rig);
    }

    [Theory]
    [InlineData("not-a-side")]
    [InlineData("MSA")]
    public async Task Start_ASideThatIsNotOneOfTheTen_OrAWrongCasePractice_IsRefused(string value)
    {
        var rig = new ContractReviewRig();

        var badSide = await rig.Service.StartAsCallerAsync(ContractReviewRig.CallerContext(), "msa", value, ContractReviewRig.DocumentId, CancellationToken.None);
        var badPractice = await rig.Service.StartAsCallerAsync(ContractReviewRig.CallerContext(), value, "customer", ContractReviewRig.DocumentId, CancellationToken.None);

        badSide.Outcome.Should().Be(ContractReviewStartOutcome.Refused);
        badPractice.Outcome.Should().Be(ContractReviewStartOutcome.Refused);
        AssertNothingHappened(rig);
    }

    [Fact]
    public async Task Start_AnEmptyDocumentId_IsRefused()
    {
        var rig = new ContractReviewRig();

        var start = await rig.Service.StartAsCallerAsync(ContractReviewRig.CallerContext(), "msa", "customer", Guid.Empty, CancellationToken.None);

        start.Code.Should().Be(ContractReviewCodes.InvalidInput);
        AssertNothingHappened(rig);
    }

    // ---------------------------------------------------------------------------------------------------------------------------
    // The document is read under the CALLER's Read, before any dispatch
    // ---------------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Start_ADocumentTheCallerCannotRead_IsRefused_BeforeTheFileIsTouchedAndBeforeAnyDispatch()
    {
        var rig = new ContractReviewRig();
        rig.MakeReadable(false);

        var start = await rig.Service.StartAsCallerAsync(ContractReviewRig.CallerContext(), "msa", "customer", ContractReviewRig.DocumentId, CancellationToken.None);

        start.Outcome.Should().Be(ContractReviewStartOutcome.Refused);
        start.Code.Should().Be(ContractReviewCodes.DocumentNotReadable);
        rig.Content.Verify(c => c.LocateSourceAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never, "an unreadable document's file is never located");
        rig.Content.Verify(c => c.OpenSourceAsync(It.IsAny<IntakeSourceFile>(), It.IsAny<CancellationToken>()), Times.Never);
        AssertNothingHappened(rig, profileRead: true);
    }

    [Fact]
    public async Task Start_TheAccessCheckIsAskedFor_TheCallersOid_AndTheDocument()
    {
        var rig = new ContractReviewRig();
        string? oid = null;
        IReadOnlyList<Guid>? asked = null;
        rig.Trim.Setup(t => t.TrimAsync(It.IsAny<IReadOnlyList<Guid>>(), It.IsAny<Func<Guid, string?>>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .Callback((IReadOnlyList<Guid> rows, Func<Guid, string?> id, string? caller, CancellationToken _) =>
            {
                asked = rows;
                oid = caller;
                id(rows[0]).Should().Be(ContractReviewRig.DocumentId.ToString("D"));
            })
            .ReturnsAsync((IReadOnlyList<Guid> rows, Func<Guid, string?> _, string? _, CancellationToken _) =>
                new RetrievalTrimResult<Guid>(rows, RetrievalTrimOutcome.Evaluated, 0));

        var start = await rig.Service.StartAsCallerAsync(ContractReviewRig.CallerContext(), "msa", "customer", ContractReviewRig.DocumentId, CancellationToken.None);

        start.Outcome.Should().Be(ContractReviewStartOutcome.Started);
        oid.Should().Be(AgentProfileTestData.CallerAOid.ToString("D"));
        asked.Should().Equal(ContractReviewRig.DocumentId);
    }

    [Theory]
    [InlineData(RetrievalTrimOutcome.NoVerifiedCaller)]
    [InlineData(RetrievalTrimOutcome.CheckFailed)]
    public async Task Start_WhenTheAccessCheckCannotRun_FailsClosed_WithNoDispatch(RetrievalTrimOutcome outcome)
    {
        var rig = new ContractReviewRig();
        rig.MakeTrimWithhold(outcome);

        var start = await rig.Service.StartAsCallerAsync(ContractReviewRig.CallerContext(), "msa", "customer", ContractReviewRig.DocumentId, CancellationToken.None);

        start.Outcome.Should().Be(ContractReviewStartOutcome.Unavailable);
        start.Code.Should().Be(ContractReviewCodes.AccessCheckFailed);
        AssertNothingHappened(rig, profileRead: true);
    }

    [Fact]
    public async Task Start_WhenTheTrimThrows_FailsClosed()
    {
        var rig = new ContractReviewRig();
        rig.Trim.Setup(t => t.TrimAsync(It.IsAny<IReadOnlyList<Guid>>(), It.IsAny<Func<Guid, string?>>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("secret-detail-do-not-log"));

        var start = await rig.Service.StartAsCallerAsync(ContractReviewRig.CallerContext(), "msa", "customer", ContractReviewRig.DocumentId, CancellationToken.None);

        start.Code.Should().Be(ContractReviewCodes.AccessCheckFailed);
        rig.Engine.Bed.Run.Logs.AllText().Should().NotContain("secret-detail-do-not-log", "an exception message is never logged");
        AssertNothingHappened(rig, profileRead: true);
    }

    [Theory]
    [InlineData("Synthetic MSA.pdf")]
    [InlineData("Synthetic MSA.doc")]
    public async Task Start_ADocumentWhoseFileIsNotDocx_IsRefused(string fileName)
    {
        var rig = new ContractReviewRig();
        rig.Content.Setup(c => c.LocateSourceAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Guid id, CancellationToken _) => new IntakeSourceFile(id, "drive-1", "item-1", fileName));

        var start = await rig.Service.StartAsCallerAsync(ContractReviewRig.CallerContext(), "msa", "customer", ContractReviewRig.DocumentId, CancellationToken.None);

        start.Code.Should().Be(ContractReviewCodes.DocumentUnsupported);
        AssertNothingHappened(rig, profileRead: true);
    }

    [Fact]
    public async Task Start_ADocumentWithNoFile_IsRefused()
    {
        var rig = new ContractReviewRig();
        rig.Content.Setup(c => c.LocateSourceAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>())).ReturnsAsync((IntakeSourceFile?)null);

        var start = await rig.Service.StartAsCallerAsync(ContractReviewRig.CallerContext(), "msa", "customer", ContractReviewRig.DocumentId, CancellationToken.None);

        start.Code.Should().Be(ContractReviewCodes.DocumentUnsupported);
        AssertNothingHappened(rig, profileRead: true);
    }

    [Fact]
    public async Task Start_AFaultLocatingTheFile_IsUnavailableDocumentLookupFailed_NotUnsupported_AndNothingIsWritten()
    {
        // F2: a store or storage fault is the system's side (retryable), never a statement about the document ("unsupported").
        var rig = new ContractReviewRig();
        rig.Content.Setup(c => c.LocateSourceAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>())).ThrowsAsync(new InvalidOperationException("secret-detail-do-not-log"));

        var start = await rig.Service.StartAsCallerAsync(ContractReviewRig.CallerContext(), "msa", "customer", ContractReviewRig.DocumentId, CancellationToken.None);

        start.Outcome.Should().Be(ContractReviewStartOutcome.Unavailable);
        start.Code.Should().Be(ContractReviewCodes.DocumentLookupFailed).And.Be("DOCUMENT_LOOKUP_FAILED").And.NotBe(ContractReviewCodes.DocumentUnsupported);
        rig.Engine.Bed.Run.Logs.AllText().Should().NotContain("secret-detail-do-not-log", "an exception message is never logged");
        AssertNothingHappened(rig, profileRead: true);
    }

    [Fact]
    public async Task Start_ACancelledCallerWhileLocatingTheFile_StillCancels_NotALookupFailure()
    {
        var rig = new ContractReviewRig();
        using var cts = new CancellationTokenSource();
        rig.Content.Setup(c => c.LocateSourceAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .Returns((Guid _, CancellationToken token) =>
            {
                cts.Cancel();
                token.ThrowIfCancellationRequested();
                return Task.FromResult<IntakeSourceFile?>(null);
            });

        var act = () => rig.Service.StartAsCallerAsync(ContractReviewRig.CallerContext(), "msa", "customer", ContractReviewRig.DocumentId, cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        rig.Dispatches.Should().Be(0);
    }

    // ---------------------------------------------------------------------------------------------------------------------------
    // The kill switch, and a dispatch that cannot go on
    // ---------------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Start_WithTheEngineSwitchOff_FailsClosedWithTheExistingCode_BeforeAnyReadOrWrite()
    {
        var rig = new ContractReviewRig(enabled: false);

        var start = await rig.Service.StartAsCallerAsync(ContractReviewRig.CallerContext(), "msa", "customer", ContractReviewRig.DocumentId, CancellationToken.None);

        start.Outcome.Should().Be(ContractReviewStartOutcome.Unavailable);
        start.Code.Should().Be(ContractReviewCodes.Disabled).And.Be(ContractEngineCodes.Disabled);
        rig.Profiles.Data.Queries.Should().Be(0, "nothing is read before the switch");
        AssertNothingHappened(rig);
    }

    [Fact]
    public async Task TheDefaultOfTheEngineSwitch_IsOff()
    {
        new Sprk.Bff.Api.Configuration.ContractEngineOptions().Enabled.Should().BeFalse();
        await Task.CompletedTask;
    }

    [Fact]
    public async Task Start_WhenTheRunRowCannotBeWritten_IsUnavailable_AndNothingIsDispatched()
    {
        var rig = new ContractReviewRig();
        rig.Dataverse.FailUpsertWhen = e => e.LogicalName == RunTable;

        var start = await rig.Service.StartAsCallerAsync(ContractReviewRig.CallerContext(), "msa", "customer", ContractReviewRig.DocumentId, CancellationToken.None);

        start.Outcome.Should().Be(ContractReviewStartOutcome.Unavailable);
        start.Code.Should().Be(ContractReviewCodes.RunRecordUnavailable);
        rig.Dispatches.Should().Be(0);
    }

    [Fact]
    public async Task Start_WhenTheDispatchRowCannotBeWritten_EndsTheIssuedRunFailed_NotLeftRunning()
    {
        var rig = new ContractReviewRig();
        rig.Dataverse.FailCreateWhen = e => e.LogicalName == ContractRunDataverse.NodeRunTable;

        var start = await rig.Service.StartAsCallerAsync(ContractReviewRig.CallerContext(), "msa", "customer", ContractReviewRig.DocumentId, CancellationToken.None);

        start.Outcome.Should().Be(ContractReviewStartOutcome.Unavailable);
        start.Code.Should().Be(ContractReviewCodes.DispatchFailed);
        var run = rig.Dataverse.Rows(RunTable).Single();
        run.GetAttributeValue<OptionSetValue>("sprk_status").Value.Should().Be(3, "an issued run is never left Running with nothing in flight");
        rig.Dispatches.Should().Be(0);
    }

    [Fact]
    public async Task Start_WhenTheDocumentCannotBeStaged_EndsTheRunFailed()
    {
        var rig = new ContractReviewRig();
        rig.Content.Setup(c => c.OpenSourceAsync(It.IsAny<IntakeSourceFile>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("storage unavailable (test)"));

        var start = await rig.Service.StartAsCallerAsync(ContractReviewRig.CallerContext(), "msa", "customer", ContractReviewRig.DocumentId, CancellationToken.None);

        start.Outcome.Should().Be(ContractReviewStartOutcome.Unavailable);
        rig.Dataverse.Rows(RunTable).Single().GetAttributeValue<OptionSetValue>("sprk_status").Value.Should().Be(3);
        rig.Dispatches.Should().Be(0);
    }

    [Fact]
    public async Task Start_WhoseRunWasCancelledBetweenTheIssueAndTheDispatch_SendsNothing_K2()
    {
        var rig = new ContractReviewRig();
        // A cancel lands after the identity wrote the run (Running) and before the dispatch's own conditional touch.
        rig.Dataverse.BeforeConditionalUpdate = (entity, id) =>
        {
            if (entity == RunTable)
            {
                rig.Dataverse.BeforeConditionalUpdate = null;
                rig.Dataverse.ChangeBehindTheBack(RunTable, id, new Dictionary<string, object> { ["sprk_status"] = new OptionSetValue(4) });
            }
        };

        var start = await rig.Service.StartAsCallerAsync(ContractReviewRig.CallerContext(), "msa", "customer", ContractReviewRig.DocumentId, CancellationToken.None);

        start.Outcome.Should().Be(ContractReviewStartOutcome.Unavailable);
        rig.Dispatches.Should().Be(0, "a cancelled run is not dispatched");
        rig.Dataverse.Rows(RunTable).Single().GetAttributeValue<OptionSetValue>("sprk_status").Value.Should().Be(4, "and stays cancelled");
    }

    // ---------------------------------------------------------------------------------------------------------------------------
    // The read: only the starter
    // ---------------------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Read_ARunningReview_ReportsRunning_WithTheIdentity_AndNoOutcomes()
    {
        var rig = new ContractReviewRig();
        var (start, runId) = await rig.StartAsync("svc", "customer");

        var view = await rig.ReadAsync(runId);

        view.Should().NotBeNull();
        view!.State.Should().Be(ContractReviewState.Running);
        view.ReviewId.Should().Be(start.ReviewId);
        view.RouteCode.Should().Be(start.RouteCode);
        view.RouteCodeDisplay.Should().Be(start.RouteCodeDisplay);
        view.ContractType.Should().Be("services");
        view.Side.Should().Be("customer");
        view.Outcomes.Should().BeEmpty();
        view.FailureCode.Should().BeNull();
    }

    [Fact]
    public async Task Read_AnotherCallersReview_IsTheSameAnswerAsAnUnknownId_NoOracle()
    {
        var rig = new ContractReviewRig();
        var (_, runId) = await rig.StartAsync();

        var other = await rig.ReadAsync(runId, AgentProfileTestData.CallerBOid);
        var unknown = await rig.ReadAsync(Guid.NewGuid(), AgentProfileTestData.CallerAOid);
        var nobody = await rig.Service.ReadAsCallerAsync(
            ContractReviewRig.CallerContext(AgentProfileTestData.UnknownOid), runId, CancellationToken.None);

        other.Should().BeNull("only the starter reads a review");
        unknown.Should().BeNull();
        nobody.Should().BeNull();
    }

    [Fact]
    public async Task Read_AReviewWhoseStarterWasDisabled_IsNotReadable()
    {
        var rig = new ContractReviewRig();
        var (_, runId) = await rig.StartAsync();
        rig.Dataverse.DisableUser(AgentProfileTestData.CallerAUser);

        (await rig.ReadAsync(runId)).Should().BeNull("a disabled user's runs are not the caller's to read back (#1576)");
    }

    [Fact]
    public async Task Read_ARunThatIsNotAGeneralContractReview_IsNull()
    {
        var rig = new ContractReviewRig();
        // A review run of another function (markup, library grid): it has a review ref and a starter, but names no type or side.
        var runId = Guid.NewGuid();
        rig.Dataverse.Seed(new Entity(RunTable, runId)
        {
            ["sprk_status"] = new OptionSetValue(1),
            ["sprk_reviewref"] = "spk-rv-" + runId.ToString("N"),
            ["sprk_routecode"] = "SPK-C-ABCD",
            ["sprk_triggeredby"] = new EntityReference("systemuser", AgentProfileTestData.CallerAUser),
        });

        (await rig.ReadAsync(runId)).Should().BeNull();
    }

    [Fact]
    public async Task Read_ARunningReviewPastTheStaleLimit_ReadsFailedTimedOut()
    {
        var rig = new ContractReviewRig();
        var (_, runId) = await rig.StartAsync();
        rig.Engine.Bed.Run.Time.Advance(PlaybookRunLimits.StaleRunningAfter + TimeSpan.FromMinutes(1));
        // The fake does not stamp modifiedon: model the platform's own timestamp as of the start.
        rig.Dataverse.ChangeBehindTheBack(RunTable, runId, new Dictionary<string, object>
        {
            ["modifiedon"] = new DateTime(2026, 11, 27, 9, 0, 0, DateTimeKind.Utc),
            ["sprk_startedon"] = new DateTime(2026, 11, 27, 9, 0, 0, DateTimeKind.Utc),
        });

        var view = await rig.ReadAsync(runId);

        view!.State.Should().Be(ContractReviewState.Failed);
        view.FailureCode.Should().Be(PlaybookRunReasonCodes.TimedOut);
    }

    [Fact]
    public async Task Read_AStoreFault_PropagatesForTheToolToAnswerCouldNotRead_NeverNotFound()
    {
        var rig = new ContractReviewRig();
        var (_, runId) = await rig.StartAsync();
        rig.Dataverse.FailReads = true;

        var act = () => rig.ReadAsync(runId);

        await act.Should().ThrowAsync<InvalidOperationException>();
    }

    // ---------------------------------------------------------------------------------------------------------------------------
    // Registration and constants
    // ---------------------------------------------------------------------------------------------------------------------------

    [Fact]
    public void TheCodesTheToolsTranslate_AreTheOnesTheServiceRaises()
    {
        ContractReviewCodes.Disabled.Should().Be(ContractEngineCodes.Disabled);
        ContractReviewCodes.SideMismatch.Should().Be("SIDE_MISMATCH");
        ContractReviewCodes.NoPositionsForType.Should().Be("NO_POSITIONS_FOR_TYPE");
        ContractReviewCodes.DocumentLookupFailed.Should().Be("DOCUMENT_LOOKUP_FAILED");
        ContractReviewCodes.RunRecordUnavailable.Should().Be(ReviewIdentityCodes.RunRecordUnavailable);
    }

    [Fact]
    public void TheService_IsRegisteredScopedBehindItsSeam_ByTheRealAiModule()
    {
        // F3: the production registration path itself (AiModule.AddAiModule), not a line the test wrote. Removing the registration from the
        // module leaves no descriptor here and this fails. Only the registrations are inspected (nothing is built or resolved).
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>()).Build();
        var services = new ServiceCollection();

        services.AddAiModule(configuration);

        var descriptor = services.Where(d => d.ServiceType == typeof(IContractReviewAi)).Should().ContainSingle(
            "the AI module registers the seam exactly once").Subject;
        descriptor.Lifetime.Should().Be(ServiceLifetime.Scoped, "it joins the scoped profile resolver, review identity, run store and dispatcher");
        descriptor.ImplementationType.Should().Be(typeof(ContractReviewService));
        services.Where(d => d.ServiceType == typeof(ContractReviewService)).Should().BeEmpty("the concrete type is reachable only through its seam (ADR-010)");
    }

    // ---------------------------------------------------------------------------------------------------------------------------
    // Helpers
    // ---------------------------------------------------------------------------------------------------------------------------

    /// <summary>A refused start leaves no trace: no run row, no node row, no staged blob, no dispatch, no timeout, no model call.</summary>
    private static void AssertNothingHappened(ContractReviewRig rig, bool profileRead = false)
    {
        rig.Dataverse.Rows(RunTable).Should().BeEmpty("no run row for a start that was refused");
        rig.Dataverse.Created.Should().BeEmpty();
        rig.Dataverse.Queries.Should().BeEmpty("the run store was never read either");
        rig.Dispatches.Should().Be(0);
        rig.Engine.Bed.Timeouts.Should().BeEmpty();
        rig.Engine.Bed.Blobs.Names.Should().BeEmpty("nothing was staged");
        rig.Ai.VerifyNoOtherCalls();
        if (!profileRead)
        {
            rig.Trim.Verify(
                t => t.TrimAsync(It.IsAny<IReadOnlyList<Guid>>(), It.IsAny<Func<Guid, string?>>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()),
                Times.Never,
                "the document access check comes after the profile and the side");
        }
    }
}
