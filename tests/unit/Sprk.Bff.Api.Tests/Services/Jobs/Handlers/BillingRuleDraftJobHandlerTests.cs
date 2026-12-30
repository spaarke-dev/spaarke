using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Infrastructure.Graph;
using Sprk.Bff.Api.Models.Ai;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Finance;
using Sprk.Bff.Api.Services.Finance.Files;
using Sprk.Bff.Api.Tests.Finance.Files;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Services.Jobs.Handlers;
using Sprk.Bff.Api.Services.Signals;
using Sprk.Bff.Api.Services.Signals.Billing;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Xunit;
using FeatureDisabledException = Sprk.Bff.Api.Configuration.FeatureDisabledException;

namespace Sprk.Bff.Api.Tests.Services.Jobs.Handlers;

/// <summary>
/// <see cref="BillingRuleDraftJobHandler"/> (ebilling-r1 task 075, FR-27, ADR-004): the drafting job's orchestration — source, download, text,
/// the facade, the store — its idempotent redelivery, which failures retry and which go to the dead-letter queue, and that no document text
/// is logged (ADR-015).
/// </summary>
/// <remarks>
/// Maintain-class (ADR-038): the guarantees a redelivered at-least-once job and an operator rely on. The collaborators are substituted at their
/// own seams (the store's behaviour is <see cref="RuleSetServiceDraftTests"/>, the facade's is the seam test); the handler's decisions are real.
/// </remarks>
public sealed class BillingRuleDraftJobHandlerTests
{
    private static readonly Guid VersionId = Guid.NewGuid();
    private static readonly Guid ProcedureId = Guid.NewGuid();
    private static readonly Guid SetId = Guid.NewGuid();
    private static readonly Guid FileId = Guid.NewGuid();
    private static readonly Guid Caller = Guid.NewGuid();
    private const string SecretText = "CONFIDENTIAL-GUIDELINE-TEXT-7731";
    private const string SecretQuote = "CONFIDENTIAL-CLAUSE-QUOTE-4412";

    private sealed class CapturingLogger<T> : ILogger<T>
    {
        public readonly List<string> Messages = new();

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            Messages.Add(formatter(state, exception));
            if (exception is not null)
            {
                Messages.Add(exception.ToString());
            }
        }
    }

    private sealed class Rig
    {
        public readonly Mock<RuleSetService> RuleSets;
        public readonly Mock<IInvoiceAi> Ai = new(MockBehavior.Strict);
        public readonly StoredFileRig Files = new();
        public readonly Mock<ITextExtractor> Text = new(MockBehavior.Strict);
        public readonly Mock<IIdempotencyService> Lock = new(MockBehavior.Strict);
        public readonly CapturingLogger<BillingRuleDraftJobHandler> Log = new();
        public bool LockAvailable = true;
        public readonly List<BillingRuleDraftRequest> AiRequests = new();
        public IReadOnlyList<DraftedRule>? Stored;
        public IReadOnlyList<NotConvertedClause>? StoredNotConverted;
        public Guid? StoredCaller;
        public readonly List<string> Calls = new();

        public Rig()
        {
            var entities = Mock.Of<IGenericEntityService>();
            var schema = new RuleBodySchemaValidator();
            var validator = new PolicyVersionValidator(schema, new PredicateCompiler(schema, TimeProvider.System), NullLogger<PolicyVersionValidator>.Instance);
            RuleSets = new Mock<RuleSetService>(
                MockBehavior.Strict,
                entities, Mock.Of<IRecordOwnershipResolver>(), validator,
                new RuleBodyDescriber(validator, entities, NullLogger<RuleBodyDescriber>.Instance),
                Mock.Of<Spaarke.Scheduling.IScheduledJobLease>(), Mock.Of<ILogger<RuleSetService>>());

            // Task 116: the version's source file, in the real file store over its fakes (a Clean scan unless a test says otherwise).
            Files.SeedFile(FileId, new StoredFileParent(StoredFileParentKind.ProcedureVersion, VersionId), new byte[] { 1, 2, 3 },
                purpose: StoredFilePurpose.ProcedureSource);

            Lock.Setup(l => l.TryAcquireProcessingLockAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<TimeSpan?>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(() => LockAvailable);
            Lock.Setup(l => l.ReleaseProcessingLockAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);

            RuleSets.Setup(r => r.GetDraftSourceAsync(VersionId, It.IsAny<CancellationToken>()))
                .ReturnsAsync(RuleSetOutcome<DraftSource>.Done(new DraftSource(VersionId, ProcedureId, SetId, FileId, "ocg.pdf", false)));
            RuleSets.Setup(r => r.RemoveUntouchedDraftsAsync(VersionId, It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(() =>
                {
                    Calls.Add("compensate");
                    return RuleSetOutcome<DraftsCompensated>.Done(new DraftsCompensated(0, 0));
                });
            Text.Setup(t => t.ExtractAsync(It.IsAny<Stream>(), "ocg.pdf", It.IsAny<CancellationToken>()))
                .ReturnsAsync(TextExtractionResult.Succeeded($"4.2 Bill in tenth hours. {SecretText} {SecretQuote}", TextExtractionMethod.Native));
            Ai.Setup(a => a.DraftRulesAsync(It.IsAny<BillingRuleDraftRequest>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((BillingRuleDraftRequest r, CancellationToken _) =>
                {
                    AiRequests.Add(r);
                    Calls.Add("ask");
                    return new BillingRuleDraftResult
                    {
                        Proposals = new[]
                        {
                            new BillingRuleProposal
                            {
                                RuleType = "TimeIncrement",
                                ParametersJson = """{"incrementHours":0.1,"maxHoursPerDay":null}""",
                                Consequence = "Reject",
                                ClauseQuote = SecretQuote,
                                ClauseLocation = "Section 4.2",
                            },
                        },
                        NotConverted = new[] { new BillingRuleNotConverted { Text = "Staff sensibly.", Location = "9.3", Reason = "Nothing to check." } },
                    };
                });
            RuleSets.Setup(r => r.AddDraftsAsync(VersionId, It.IsAny<Guid>(), It.IsAny<IReadOnlyList<DraftedRule>>(), It.IsAny<IReadOnlyList<NotConvertedClause>>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((Guid _, Guid _, IReadOnlyList<DraftedRule> rules, IReadOnlyList<NotConvertedClause> nc, Guid? caller, CancellationToken _) =>
                {
                    Calls.Add("store");
                    Stored = rules;
                    StoredNotConverted = nc;
                    StoredCaller = caller;
                    return RuleSetOutcome<DraftsAdded>.Done(new DraftsAdded(rules.Count, 0, nc));
                });
        }

        public BillingRuleDraftJobHandler Handler() => new(RuleSets.Object, Ai.Object, Files.Service, Text.Object, Lock.Object, Log);

        public void Extracts(string text) =>
            Text.Setup(t => t.ExtractAsync(It.IsAny<Stream>(), "ocg.pdf", It.IsAny<CancellationToken>()))
                .ReturnsAsync(TextExtractionResult.Succeeded(text, TextExtractionMethod.Native));
    }

    private static JobContract Job(int attempt = 1, int max = 3, int delivery = 1)
    {
        var job = BillingRuleDraftJobHandler.BuildJob(Guid.NewGuid(), VersionId, Caller, "corr-1");
        job.Attempt = attempt;
        job.MaxAttempts = max;
        job.DeliveryCount = delivery;
        return job;
    }

    // ── the job contract ────────────────────────────────────────────────────────────────────────

    [Fact]
    public void BuildJob_CarriesTheProcedureVersionAndTheCaller_AndUsesTheVersionIdAsSubjectAndIdempotencyKey()
    {
        var jobId = Guid.NewGuid();

        var job = BillingRuleDraftJobHandler.BuildJob(jobId, VersionId, Caller, "corr-1");

        job.JobId.Should().Be(jobId);
        job.JobType.Should().Be("BillingRuleDraft").And.Be(new Rig().Handler().JobType, "task 116 keeps the job type");
        job.SubjectId.Should().Be(VersionId.ToString());
        job.IdempotencyKey.Should().Be(VersionId.ToString());
        job.CorrelationId.Should().Be("corr-1");
        job.Payload!.RootElement.GetProperty("procedureVersionId").GetGuid().Should().Be(VersionId);
        job.Payload.RootElement.GetProperty("callerObjectId").GetGuid().Should().Be(Caller);
        job.Payload.RootElement.TryGetProperty("ruleSetId", out _).Should().BeFalse("the payload no longer names a rule set");
    }

    // ── happy path ──────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Process_DraftsFromTheDocument_ThroughTheFacade_AndStoresThroughTheRuleSetService()
    {
        var rig = new Rig();

        var outcome = await rig.Handler().ProcessAsync(Job(), CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Completed);
        rig.AiRequests.Should().ContainSingle();
        var request = rig.AiRequests[0];
        request.DocumentText.Should().Contain(SecretText);
        request.DocumentId.Should().Be(FileId, "the Stored File id, logged only");
        request.RuleTypes.Select(t => t.RuleType).Should().Equal(BillingRuleCatalogue.Types.Select(t => t.ToString()),
            "the whole closed catalogue and nothing else is offered");
        request.RuleTypes.Should().HaveCount(13);

        rig.Stored.Should().ContainSingle();
        var rule = rig.Stored![0];
        rule.RuleType.Should().Be("TimeIncrement");
        rule.RuleBody.Should().Be("""{"type":"TimeIncrement","incrementHours":0.1}""");
        rule.Consequence.Should().Be("Reject");
        rule.ClauseQuote.Should().Be(SecretQuote);
        rig.StoredNotConverted.Should().ContainSingle().Which.Should().Be(new NotConvertedClause("Staff sensibly.", "9.3", "Nothing to check."));
        rig.StoredCaller.Should().Be(Caller);
    }

    [Fact]
    public async Task Process_AProposalOfATypeThatIsNotOffered_GoesToTheNotConvertedList_NotDropped()
    {
        var rig = new Rig();
        rig.Ai.Setup(a => a.DraftRulesAsync(It.IsAny<BillingRuleDraftRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new BillingRuleDraftResult
            {
                Proposals = new[] { new BillingRuleProposal { RuleType = "Existence", ParametersJson = "{}", Consequence = "Flag", ClauseQuote = "Some clause.", ClauseLocation = null } },
                NotConverted = Array.Empty<BillingRuleNotConverted>(),
            });

        var outcome = await rig.Handler().ProcessAsync(Job(), CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Completed);
        rig.Stored.Should().BeEmpty();
        rig.StoredNotConverted.Should().ContainSingle().Which.Text.Should().Be("Some clause.");
    }

    [Fact]
    public async Task Process_ALongDocument_IsReadInPieces_AndTheProposalsOfAllPiecesAreStoredTogether()
    {
        var rig = new Rig();
        var paragraph = new string('p', 10_000) + "\n\n";
        rig.Extracts(SecretQuote + string.Concat(Enumerable.Repeat(paragraph, 7))); // about 70,000 chars: pieces of two paragraphs (a third would pass 24,000)

        var outcome = await rig.Handler().ProcessAsync(Job(), CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Completed);
        rig.AiRequests.Should().HaveCount(4);
        rig.AiRequests.Select(r => r.DocumentText.Length).Should().OnlyContain(l => l <= BillingRuleDraftTranslator.ChunkChars);
        rig.Stored.Should().ContainSingle("the same rule found in every piece is stored once");
        rig.StoredNotConverted!.Should().HaveCount(4, "each piece's own not-converted clause is kept");
    }

    [Fact]
    public async Task Process_ADocumentBeyondTheLimit_ListsTheUnreadTextAsNotConverted()
    {
        var rig = new Rig();
        rig.Extracts(new string('a', (BillingRuleDraftTranslator.ChunkChars * BillingRuleDraftTranslator.MaxChunks) + 500));

        var outcome = await rig.Handler().ProcessAsync(Job(), CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Completed);
        rig.AiRequests.Should().HaveCount(BillingRuleDraftTranslator.MaxChunks);
        rig.StoredNotConverted!.Should().Contain(c => c.Reason.Contains("was not read") && c.Reason.Contains((BillingRuleDraftTranslator.ChunkChars * BillingRuleDraftTranslator.MaxChunks).ToString()));
    }

    // ── idempotent redelivery ───────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Process_ARuleSetThatIsAlreadyDrafted_CompletesWithoutDownloadingAskingTheModelOrWriting()
    {
        var rig = new Rig();
        rig.RuleSets.Setup(r => r.GetDraftSourceAsync(VersionId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(RuleSetOutcome<DraftSource>.Done(new DraftSource(VersionId, ProcedureId, SetId, FileId, "ocg.pdf", AlreadyDrafted: true)));

        var outcome = await rig.Handler().ProcessAsync(Job(), CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Completed);
        rig.Files.Gateway.Calls.Should().BeEmpty("the source file is never read");
        rig.Ai.VerifyNoOtherCalls();
        rig.RuleSets.Verify(r => r.AddDraftsAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<IReadOnlyList<DraftedRule>>(), It.IsAny<IReadOnlyList<NotConvertedClause>>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Process_WhenAnotherDeliveryFinishedFirst_TheStoreAnswersAlreadyDrafted_AndTheJobCompletes()
    {
        var rig = new Rig();
        rig.RuleSets.Setup(r => r.AddDraftsAsync(VersionId, It.IsAny<Guid>(), It.IsAny<IReadOnlyList<DraftedRule>>(), It.IsAny<IReadOnlyList<NotConvertedClause>>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(RuleSetOutcome<DraftsAdded>.Refused(409, RuleSetService.CodeAlreadyDrafted, "done"));

        var outcome = await rig.Handler().ProcessAsync(Job(), CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Completed);
    }

    // ── retry compensation (the earlier run's untouched drafts go before the model is asked again) ──

    [Fact]
    public async Task Process_ClearsTheEarlierRunsUntouchedDrafts_BeforeTheModelIsAsked_AndBeforeAnythingIsStored()
    {
        var rig = new Rig();
        rig.RuleSets.Setup(r => r.RemoveUntouchedDraftsAsync(VersionId, It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() =>
            {
                rig.Calls.Add("compensate");
                return RuleSetOutcome<DraftsCompensated>.Done(new DraftsCompensated(3, 1));
            });

        var outcome = await rig.Handler().ProcessAsync(Job(), CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Completed);
        rig.Calls.Should().Equal("compensate", "ask", "store");
    }

    [Theory]
    [InlineData(1, JobStatus.Failed)]
    [InlineData(5, JobStatus.Poisoned)]
    public async Task Process_ACompensationFault_FailsTheRun_WithoutAskingTheModelOrDrafting_SoTheNextDeliveryCompensatesAgain(int delivery, JobStatus expected)
    {
        var rig = new Rig();
        rig.RuleSets.Setup(r => r.RemoveUntouchedDraftsAsync(VersionId, It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(RuleSetOutcome<DraftsCompensated>.Refused(500, RuleSetService.CodeWriteFailed, "could not clear"));

        var outcome = await rig.Handler().ProcessAsync(Job(delivery: delivery), CancellationToken.None);

        outcome.Status.Should().Be(expected);
        outcome.ErrorMessage.Should().Be(RuleSetService.CodeWriteFailed);
        rig.Files.Gateway.Calls.Should().BeEmpty("the source file is never read");
        rig.Ai.VerifyNoOtherCalls();
        rig.RuleSets.Verify(r => r.AddDraftsAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<IReadOnlyList<DraftedRule>>(), It.IsAny<IReadOnlyList<NotConvertedClause>>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Process_WhenTheCompensationFindsTheMarker_AnotherDeliveryFinishedFirst_TheJobCompletes_AndAsksNothing()
    {
        var rig = new Rig();
        rig.RuleSets.Setup(r => r.RemoveUntouchedDraftsAsync(VersionId, It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(RuleSetOutcome<DraftsCompensated>.Refused(409, RuleSetService.CodeAlreadyDrafted, "done"));

        var outcome = await rig.Handler().ProcessAsync(Job(), CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Completed);
        rig.Ai.VerifyNoOtherCalls();
        rig.Files.Gateway.Calls.Should().BeEmpty("the source file is never read");
    }

    [Fact]
    public async Task Process_ARuleSetThatIsAlreadyDrafted_NeverRunsTheCompensation()
    {
        var rig = new Rig();
        rig.RuleSets.Setup(r => r.GetDraftSourceAsync(VersionId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(RuleSetOutcome<DraftSource>.Done(new DraftSource(VersionId, ProcedureId, SetId, FileId, "ocg.pdf", AlreadyDrafted: true)));

        await rig.Handler().ProcessAsync(Job(), CancellationToken.None);

        rig.Calls.Should().BeEmpty("a finished run is never compensated");
        rig.RuleSets.Verify(r => r.RemoveUntouchedDraftsAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    // ── which failures retry and which are poison ───────────────────────────────────────────────

    [Theory]
    [InlineData(404, "ruleset.not_found")]
    [InlineData(422, "ruleset.source_missing")]
    [InlineData(409, "ruleset.retired")]
    public async Task Process_ASourceThatCannotBeFound_IsPoisoned_NotRetried(int status, string code)
    {
        var rig = new Rig();
        rig.RuleSets.Setup(r => r.GetDraftSourceAsync(VersionId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(RuleSetOutcome<DraftSource>.Refused(status, code, "no"));

        var outcome = await rig.Handler().ProcessAsync(Job(attempt: 1), CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Poisoned);
        outcome.ErrorMessage.Should().Be(code);
        rig.Files.Gateway.Calls.Should().BeEmpty("the source file is never read");
    }

    [Theory]
    [InlineData(1, JobStatus.Failed)]
    [InlineData(2, JobStatus.Failed)]
    [InlineData(3, JobStatus.Poisoned)]
    public async Task Process_ASourceFileWithNoScanVerdictYet_IsRetried_UntilTheLastAttempt(int attempt, JobStatus expected)
    {
        var rig = new Rig();
        rig.Files.SeedFile(FileId, new StoredFileParent(StoredFileParentKind.ProcedureVersion, VersionId), new byte[] { 1, 2, 3 },
            purpose: StoredFilePurpose.ProcedureSource, tags: new Dictionary<string, string>()); // no scan tags yet: Pending

        var outcome = await rig.Handler().ProcessAsync(Job(attempt, 3), CancellationToken.None);

        outcome.Status.Should().Be(expected);
        rig.Ai.VerifyNoOtherCalls();
        rig.Text.VerifyNoOtherCalls();
    }

    [Fact(DisplayName = "Task 116: a Malicious source file is Poisoned at once and never read")]
    public async Task Process_AMaliciousSourceFile_IsPoisoned_AndNeverExtracted()
    {
        var rig = new Rig();
        rig.Files.SeedFile(FileId, new StoredFileParent(StoredFileParentKind.ProcedureVersion, VersionId), new byte[] { 1, 2, 3 },
            purpose: StoredFilePurpose.ProcedureSource,
            tags: new Dictionary<string, string> { [StoredFileBlobs.ScanResultTagKey] = StoredFileBlobs.ScanMaliciousValue });

        var outcome = await rig.Handler().ProcessAsync(Job(attempt: 1), CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Poisoned);
        rig.Text.VerifyNoOtherCalls();
        rig.Ai.VerifyNoOtherCalls();
        rig.Stored.Should().BeNull();
    }

    [Theory(DisplayName = "Task 116: a source file that is no longer servable is ruleset.source_missing, Poisoned at once")]
    [InlineData("removed since the source was found")]
    [InlineData("row gone")]
    [InlineData("blob gone")]
    public async Task Process_ASourceFileThatIsMissing_IsPoisonedSourceMissing(string how)
    {
        var rig = new Rig();
        switch (how)
        {
            case "removed since the source was found":
                rig.Files.SeedFile(FileId, new StoredFileParent(StoredFileParentKind.ProcedureVersion, VersionId), new byte[] { 1, 2, 3 },
                    StoredFileStatus.Removed, StoredFilePurpose.ProcedureSource);
                break;
            case "row gone":
                rig.RuleSets.Setup(r => r.GetDraftSourceAsync(VersionId, It.IsAny<CancellationToken>()))
                    .ReturnsAsync(RuleSetOutcome<DraftSource>.Done(new DraftSource(VersionId, ProcedureId, SetId, Guid.NewGuid(), "ocg.pdf", false)));
                break;
            default:
                rig.Files.Gateway.Remove(StoredFileSchema.ContainerOf(StoredFilePurpose.ProcedureSource),
                    StoredFileBlobName.Build(rig.Files.TenantId, new StoredFileParent(StoredFileParentKind.ProcedureVersion, VersionId), FileId));
                break;
        }

        var outcome = await rig.Handler().ProcessAsync(Job(attempt: 1), CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Poisoned);
        outcome.ErrorMessage.Should().Be(RuleSetService.CodeSourceMissing);
        rig.Text.VerifyNoOtherCalls();
        rig.Ai.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Process_ADocumentWithNoReadableText_IsPoisoned_AndTheModelIsNeverAsked()
    {
        var rig = new Rig();
        rig.Text.Setup(t => t.ExtractAsync(It.IsAny<Stream>(), "ocg.pdf", It.IsAny<CancellationToken>()))
            .ReturnsAsync(TextExtractionResult.Failed("scanned image", TextExtractionMethod.DocumentIntelligence));

        var outcome = await rig.Handler().ProcessAsync(Job(), CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Poisoned);
        rig.Ai.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Process_WhenTextExtractionIsSwitchedOff_IsPoisoned()
    {
        var rig = new Rig();
        rig.Text.Setup(t => t.ExtractAsync(It.IsAny<Stream>(), "ocg.pdf", It.IsAny<CancellationToken>()))
            .ThrowsAsync(new FeatureDisabledException("ai.disabled", "off"));

        var outcome = await rig.Handler().ProcessAsync(Job(), CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Poisoned);
        outcome.ErrorMessage.Should().Contain("ai.disabled");
    }

    [Fact]
    public async Task Process_WhenAiIsSwitchedOff_IsPoisoned_AndNothingIsWritten()
    {
        var rig = new Rig();
        rig.Ai.Setup(a => a.DraftRulesAsync(It.IsAny<BillingRuleDraftRequest>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new FeatureDisabledException("ai.disabled", "off"));

        var outcome = await rig.Handler().ProcessAsync(Job(), CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Poisoned);
        rig.Stored.Should().BeNull();
    }

    [Theory]
    [InlineData(InvoiceAiException.BindingMissing, JobStatus.Failed)]
    [InlineData(InvoiceAiException.CompletionFailed, JobStatus.Failed)]
    [InlineData(InvoiceAiException.OutputInvalid, JobStatus.Failed)]
    public async Task Process_AFacadeFailure_IsRetried_IncludingAMissingBindingWhichCanBeATransientRead(string reason, JobStatus expected)
    {
        var rig = new Rig();
        rig.Ai.Setup(a => a.DraftRulesAsync(It.IsAny<BillingRuleDraftRequest>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvoiceAiException(reason, ConsumerTypes.BillingRuleDraft, "failed"));

        var outcome = await rig.Handler().ProcessAsync(Job(attempt: 1), CancellationToken.None);

        outcome.Status.Should().Be(expected);
        rig.Stored.Should().BeNull("nothing is written when any piece failed");
    }

    [Theory]
    [InlineData(InvoiceAiException.CompletionFailed)]
    [InlineData(InvoiceAiException.BindingMissing)]
    public async Task Process_AFacadeFailureOnTheFinalDelivery_IsPoisoned_WithItsReason(string reason)
    {
        // Production: Attempt never advances on a redelivery; the broker's delivery count does (JobContract.IsFinalDelivery).
        var rig = new Rig();
        rig.Ai.Setup(a => a.DraftRulesAsync(It.IsAny<BillingRuleDraftRequest>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvoiceAiException(reason, ConsumerTypes.BillingRuleDraft, "failed"));

        var notFinal = await rig.Handler().ProcessAsync(Job(attempt: 1, max: 3, delivery: JobContract.MaxDeliveryCount - 1), CancellationToken.None);
        var final = await rig.Handler().ProcessAsync(Job(attempt: 1, max: 3, delivery: JobContract.MaxDeliveryCount), CancellationToken.None);

        notFinal.Status.Should().Be(JobStatus.Failed);
        final.Status.Should().Be(JobStatus.Poisoned);
        final.ErrorMessage.Should().Contain(reason);
    }

    [Fact]
    public async Task Process_WhenTheNewRulesCannotBeOwned_IsPoisoned_WithTheOwnerRefusalCode()
    {
        var rig = new Rig();
        rig.RuleSets.Setup(r => r.AddDraftsAsync(VersionId, It.IsAny<Guid>(), It.IsAny<IReadOnlyList<DraftedRule>>(), It.IsAny<IReadOnlyList<NotConvertedClause>>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(RuleSetOutcome<DraftsAdded>.OwnerRefused(RecordOwnerResolution.Refused(RecordOwnerRefusal.NoOwnerSource, "no team")));

        var outcome = await rig.Handler().ProcessAsync(Job(), CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Poisoned);
        outcome.ErrorMessage.Should().Contain(RecordOwnerRefusal.NoOwnerSource);
    }

    // ── one run at a time ───────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Process_WhileAnotherDeliveryHoldsTheLock_DoesNothing_AndIsRetried()
    {
        var rig = new Rig { LockAvailable = false };

        var first = await rig.Handler().ProcessAsync(Job(), CancellationToken.None);
        var last = await rig.Handler().ProcessAsync(Job(delivery: JobContract.MaxDeliveryCount), CancellationToken.None);

        first.Status.Should().Be(JobStatus.Failed);
        last.Status.Should().Be(JobStatus.Poisoned);
        rig.RuleSets.Verify(r => r.GetDraftSourceAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
        rig.Files.Gateway.Calls.Should().BeEmpty("the source file is never read");
        rig.Ai.VerifyNoOtherCalls();
        rig.Stored.Should().BeNull();
        rig.Lock.Verify(l => l.ReleaseProcessingLockAsync(BillingRuleDraftJobHandler.LockKeyFor(VersionId), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never, "a lock this delivery never held is not released");
        // ISS-074: the first (transient) delivery keeps the pending key; the last (Poisoned) one ends the job, so it releases it.
        rig.Lock.Verify(l => l.ReleaseProcessingLockAsync(BillingRuleDraftJobHandler.PendingKeyFor(VersionId), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Process_TakesTheLockOfTheRuleSet_AndReleasesItOnEveryPath()
    {
        var rig = new Rig();
        var failing = new Rig();
        failing.Files.Gateway.FailEverything = new HttpRequestException("blob store 503");

        await rig.Handler().ProcessAsync(Job(), CancellationToken.None);
        await failing.Handler().ProcessAsync(Job(), CancellationToken.None);

        var key = BillingRuleDraftJobHandler.LockKeyPrefix + VersionId.ToString("N");
        foreach (var r in new[] { rig, failing })
        {
            r.Lock.Verify(l => l.TryAcquireProcessingLockAsync(key, It.Is<string>(o => o.StartsWith("billing-rule-draft-run:")), BillingRuleDraftJobHandler.LockDuration, It.IsAny<CancellationToken>()), Times.Once);
            r.Lock.Verify(l => l.ReleaseProcessingLockAsync(key, It.Is<string>(o => o.StartsWith("billing-rule-draft-run:")), It.IsAny<CancellationToken>()), Times.Once);
        }
    }

    [Theory(DisplayName = "#4300: a run lock whose store gives no answer is retried, and dead-lettered on the final delivery; nothing is read or drafted")]
    [InlineData(1, JobStatus.Failed)]
    [InlineData(3, JobStatus.Poisoned)]
    public async Task Process_ALockThatCannotBeAskedFor_IsRetried_UntilTheLastAttempt(int attempt, JobStatus expected)
    {
        var rig = new Rig();
        rig.Lock.Setup(l => l.TryAcquireProcessingLockAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<TimeSpan?>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new ProcessingLockUnavailableException("Redis is not connected"));

        var outcome = await rig.Handler().ProcessAsync(Job(attempt: attempt), CancellationToken.None);

        outcome.Status.Should().Be(expected);
        rig.RuleSets.Verify(r => r.GetDraftSourceAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
        rig.Calls.Should().BeEmpty();
    }

    [Fact(DisplayName = "116 fix 6 (K-4) must-fire: a run that outlived its lock never releases the lock the redraft route took after it")]
    public async Task Process_ARunThatLostItsLock_LeavesTheRoutesLockInPlace()
    {
        var rig = new Rig();
        var clock = new Microsoft.Extensions.Time.Testing.FakeTimeProvider();
        var locks = new IdempotencyService(
            new Microsoft.Extensions.Caching.Distributed.MemoryDistributedCache(
                Microsoft.Extensions.Options.Options.Create(new Microsoft.Extensions.Caching.Memory.MemoryDistributedCacheOptions())),
            new InProcessProcessingLockStore(clock),
            NullLogger<IdempotencyService>.Instance,
            clock);
        var key = BillingRuleDraftJobHandler.LockKeyFor(VersionId);
        const string route = "redraft:route-owner";
        var routeTook = false;
        rig.RuleSets.Setup(r => r.GetDraftSourceAsync(VersionId, It.IsAny<CancellationToken>()))
            .Returns(async () =>
            {
                // Mid-run, the run's lock reaches its TTL and the route takes it.
                clock.Advance(BillingRuleDraftJobHandler.LockDuration);
                routeTook = await locks.TryAcquireProcessingLockAsync(key, route, TimeSpan.FromMinutes(5), CancellationToken.None);
                return RuleSetOutcome<DraftSource>.Done(new DraftSource(VersionId, ProcedureId, SetId, FileId, "ocg.pdf", false));
            });
        var handler = new BillingRuleDraftJobHandler(rig.RuleSets.Object, rig.Ai.Object, rig.Files.Service, rig.Text.Object, locks, rig.Log);

        await handler.ProcessAsync(Job(), CancellationToken.None);

        routeTook.Should().BeTrue();
        (await locks.TryAcquireProcessingLockAsync(key, "another-taker", TimeSpan.FromMinutes(5), CancellationToken.None))
            .Should().BeFalse("the route still holds the lock: the run's release left it in place");
        await locks.ReleaseProcessingLockAsync(key, route, CancellationToken.None);
        (await locks.TryAcquireProcessingLockAsync(key, "another-taker", TimeSpan.FromMinutes(5), CancellationToken.None))
            .Should().BeTrue("the route's own release frees it");
    }

    // ── the clause quote ────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Process_AQuoteThatIsNotInTheDocument_IsNotStored_AndIsListedWithThatReason()
    {
        var rig = new Rig();
        rig.Extracts("4.2 Bill in tenth hours. The firm shall staff sensibly.");

        var outcome = await rig.Handler().ProcessAsync(Job(), CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Completed);
        rig.Stored.Should().BeEmpty("the model's quote does not occur in the document, so the rule cites nothing real");
        rig.StoredNotConverted!.Should().Contain(c => c.Text == SecretQuote && c.Reason.Contains("not found in the document"));
    }

    [Fact]
    public async Task Process_AFailedWrite_IsRetried_ButARefusalIsNot()
    {
        var rig = new Rig();
        rig.RuleSets.Setup(r => r.AddDraftsAsync(VersionId, It.IsAny<Guid>(), It.IsAny<IReadOnlyList<DraftedRule>>(), It.IsAny<IReadOnlyList<NotConvertedClause>>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(RuleSetOutcome<DraftsAdded>.Refused(500, RuleSetService.CodeWriteFailed, "write"));
        var retried = await rig.Handler().ProcessAsync(Job(attempt: 1), CancellationToken.None);

        rig.RuleSets.Setup(r => r.AddDraftsAsync(VersionId, It.IsAny<Guid>(), It.IsAny<IReadOnlyList<DraftedRule>>(), It.IsAny<IReadOnlyList<NotConvertedClause>>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(RuleSetOutcome<DraftsAdded>.Refused(404, RuleSetService.CodeNotFound, "gone"));
        var refused = await rig.Handler().ProcessAsync(Job(attempt: 1), CancellationToken.None);

        retried.Status.Should().Be(JobStatus.Failed);
        refused.Status.Should().Be(JobStatus.Poisoned);
    }

    [Fact(DisplayName = "116 fix 2 (item 5) must-fire: the run hands the source file it read to the redraft clean-up and to the store, which records it with the list")]
    public async Task Process_HandsTheSourceFileId_ToTheCleanUpAndToTheStore()
    {
        var rig = new Rig();

        var outcome = await rig.Handler().ProcessAsync(Job(), CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Completed);
        rig.RuleSets.Verify(r => r.RemoveUntouchedDraftsAsync(VersionId, FileId, It.IsAny<CancellationToken>()), Times.Once);
        rig.RuleSets.Verify(r => r.AddDraftsAsync(
            VersionId, FileId, It.IsAny<IReadOnlyList<DraftedRule>>(), It.IsAny<IReadOnlyList<NotConvertedClause>>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact(DisplayName = "116 fix 2 (item 5) must-fire: a store answer of 503 ruleset.source_changed is retried (Failed), not Poisoned, before the final delivery")]
    public async Task Process_ASourceChangedRefusal_IsRetried_NotPoisoned()
    {
        var rig = new Rig();
        rig.RuleSets.Setup(r => r.AddDraftsAsync(VersionId, It.IsAny<Guid>(), It.IsAny<IReadOnlyList<DraftedRule>>(), It.IsAny<IReadOnlyList<NotConvertedClause>>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(RuleSetOutcome<DraftsAdded>.Refused(503, RuleSetService.CodeSourceChanged, "changed"));

        var outcome = await rig.Handler().ProcessAsync(Job(attempt: 1), CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Failed, "the retry reads the new file and drafts it");
    }

    [Fact]
    public async Task Process_AnUnexpectedException_IsRetried_NotSwallowed()
    {
        var rig = new Rig();
        rig.Files.Gateway.FailEverything = new HttpRequestException("blob store 503");

        var outcome = await rig.Handler().ProcessAsync(Job(attempt: 1), CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Failed);
        outcome.ErrorMessage.Should().Be(nameof(HttpRequestException), "the type, not the message, which may carry a path or text");
    }

    [Fact]
    public async Task Process_ACancellation_IsPropagated_NotTurnedIntoAFailure()
    {
        var rig = new Rig();
        using var cts = new CancellationTokenSource();
        rig.Files.Gateway.BeforeOp = (_, _) =>
        {
            cts.Cancel();
            throw new OperationCanceledException(cts.Token);
        };

        var act = () => rig.Handler().ProcessAsync(Job(), cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("{}")]
    [InlineData("""{"procedureVersionId":"00000000-0000-0000-0000-000000000000"}""")]
    [InlineData("""{"procedureVersionId":"not-a-guid"}""")]
    [InlineData("""{"ruleSetId":"11111111-1111-4111-8111-111111111111","callerObjectId":"22222222-2222-4222-8222-222222222222"}""")] // task 116: a message queued before the re-key
    public async Task Process_AnInvalidPayload_IsPoisoned(string? payload)
    {
        var rig = new Rig();
        var job = new JobContract
        {
            JobType = BillingRuleDraftJobHandler.JobTypeName,
            Payload = payload is null ? null : JsonDocument.Parse(payload),
        };

        var outcome = await rig.Handler().ProcessAsync(job, CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Poisoned);
        rig.RuleSets.VerifyNoOtherCalls();
    }

    // ── ADR-015 ─────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Process_NeverLogsTheDocumentTextOrAClause_OnAnyPath()
    {
        // Success, a facade failure, a write failure and an unexpected exception: each writes log lines; none the handler writes may carry document content.
        var paths = new List<Action<Rig>>
        {
            _ => { },
            r => r.Ai.Setup(a => a.DraftRulesAsync(It.IsAny<BillingRuleDraftRequest>(), It.IsAny<CancellationToken>()))
                .ThrowsAsync(new InvoiceAiException(InvoiceAiException.OutputInvalid, ConsumerTypes.BillingRuleDraft, "bad output")),
            r => r.RuleSets.Setup(x => x.AddDraftsAsync(VersionId, It.IsAny<Guid>(), It.IsAny<IReadOnlyList<DraftedRule>>(), It.IsAny<IReadOnlyList<NotConvertedClause>>(), It.IsAny<Guid?>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(RuleSetOutcome<DraftsAdded>.Refused(500, RuleSetService.CodeWriteFailed, "write")),
            r => r.Text.Setup(t => t.ExtractAsync(It.IsAny<Stream>(), "ocg.pdf", It.IsAny<CancellationToken>()))
                .ThrowsAsync(new InvalidOperationException("extractor failed")),
        };

        foreach (var arrange in paths)
        {
            var rig = new Rig();
            arrange(rig);

            await rig.Handler().ProcessAsync(Job(), CancellationToken.None);

            rig.Log.Messages.Should().NotBeEmpty();
            rig.Log.Messages.Should().NotContain(m => m.Contains(SecretText) || m.Contains(SecretQuote) || m.Contains("Staff sensibly"));
        }
    }

    // ── ISS-074 (#4284): the pending key ────────────────────────────────────────────────────────

    private static void VerifyPendingReleased(Rig rig, JobContract job, Times times) =>
        rig.Lock.Verify(l => l.ReleaseProcessingLockAsync(
            BillingRuleDraftJobHandler.PendingKeyFor(VersionId), BillingRuleDraftJobHandler.PendingOwnerFor(job.JobId), CancellationToken.None), times);

    [Fact(DisplayName = "ISS-074 must-fire: a drafted run releases the version's pending key under its own job's owner, never on the job's token")]
    public async Task Process_Success_ReleasesThePendingKey()
    {
        var rig = new Rig();
        var job = Job();
        using var cts = new CancellationTokenSource();

        var outcome = await rig.Handler().ProcessAsync(job, cts.Token);

        outcome.Status.Should().Be(JobStatus.Completed);
        VerifyPendingReleased(rig, job, Times.Once());
    }

    [Fact(DisplayName = "ISS-074 must-fire: the already-drafted no-op (an idempotent redelivery) releases the pending key")]
    public async Task Process_AlreadyDrafted_ReleasesThePendingKey()
    {
        var rig = new Rig();
        rig.RuleSets.Setup(r => r.GetDraftSourceAsync(VersionId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(RuleSetOutcome<DraftSource>.Done(new DraftSource(VersionId, ProcedureId, SetId, FileId, "ocg.pdf", true)));
        var job = Job();

        var outcome = await rig.Handler().ProcessAsync(job, CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Completed);
        rig.Ai.VerifyNoOtherCalls();
        VerifyPendingReleased(rig, job, Times.Once());
    }

    [Theory(DisplayName = "ISS-074 must-fire: a refused or poisoned run releases the pending key")]
    [InlineData("refused")]
    [InlineData("ai-off")]
    [InlineData("final-transient")]
    public async Task Process_Poisoned_ReleasesThePendingKey(string path)
    {
        var rig = new Rig();
        var job = Job();
        switch (path)
        {
            case "refused":
                rig.RuleSets.Setup(r => r.GetDraftSourceAsync(VersionId, It.IsAny<CancellationToken>()))
                    .ReturnsAsync(RuleSetOutcome<DraftSource>.Refused(404, "procedure.version_not_found", "gone"));
                break;
            case "ai-off":
                rig.Ai.Setup(a => a.DraftRulesAsync(It.IsAny<BillingRuleDraftRequest>(), It.IsAny<CancellationToken>()))
                    .ThrowsAsync(new FeatureDisabledException("ai.disabled", "off"));
                break;
            default:
                job = Job(delivery: JobContract.MaxDeliveryCount);
                rig.Ai.Setup(a => a.DraftRulesAsync(It.IsAny<BillingRuleDraftRequest>(), It.IsAny<CancellationToken>()))
                    .ThrowsAsync(new InvoiceAiException(InvoiceAiException.OutputInvalid, ConsumerTypes.BillingRuleDraft, "bad output"));
                break;
        }

        var outcome = await rig.Handler().ProcessAsync(job, CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Poisoned);
        VerifyPendingReleased(rig, job, Times.Once());
    }

    [Theory(DisplayName = "ISS-074 must-not-fire: a transient outcome (a retry) keeps the pending key, so publish stays refused")]
    [InlineData("ai")]
    [InlineData("lock")]
    [InlineData("throws")]
    public async Task Process_Transient_KeepsThePendingKey(string path)
    {
        var rig = new Rig { LockAvailable = path != "lock" };
        if (path == "ai")
        {
            rig.Ai.Setup(a => a.DraftRulesAsync(It.IsAny<BillingRuleDraftRequest>(), It.IsAny<CancellationToken>()))
                .ThrowsAsync(new InvoiceAiException(InvoiceAiException.OutputInvalid, ConsumerTypes.BillingRuleDraft, "bad output"));
        }
        else if (path == "throws")
        {
            rig.Text.Setup(t => t.ExtractAsync(It.IsAny<Stream>(), "ocg.pdf", It.IsAny<CancellationToken>()))
                .ThrowsAsync(new InvalidOperationException("extractor failed"));
        }

        var outcome = await rig.Handler().ProcessAsync(Job(), CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Failed);
        rig.Lock.Verify(l => l.ReleaseProcessingLockAsync(BillingRuleDraftJobHandler.PendingKeyFor(VersionId), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact(DisplayName = "ISS-074 must-not-fire: a cancelled run keeps the pending key (the message is redelivered)")]
    public async Task Process_Cancelled_KeepsThePendingKey()
    {
        var rig = new Rig();
        using var cts = new CancellationTokenSource();
        rig.RuleSets.Setup(r => r.GetDraftSourceAsync(VersionId, It.IsAny<CancellationToken>()))
            .Returns(() =>
            {
                cts.Cancel();
                return Task.FromCanceled<RuleSetOutcome<DraftSource>>(cts.Token);
            });

        var act = () => rig.Handler().ProcessAsync(Job(), cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        rig.Lock.Verify(l => l.ReleaseProcessingLockAsync(BillingRuleDraftJobHandler.PendingKeyFor(VersionId), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact(DisplayName = "ISS-074 (ontology-r1 D) must-fire: a run refused because its version is no longer a Draft logs a Warning with the run-lost code, the version and the job")]
    public async Task Process_AVersionNoLongerADraft_LogsTheLostRun()
    {
        var rig = new Rig();
        rig.RuleSets.Setup(r => r.GetDraftSourceAsync(VersionId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(RuleSetOutcome<DraftSource>.Refused(409, RuleSetService.CodeVersionNotDraft, "not a draft"));
        var job = Job();

        var outcome = await rig.Handler().ProcessAsync(job, CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Poisoned);
        rig.Log.Messages.Should().ContainSingle(m => m.Contains(BillingRuleDraftJobHandler.RunLostReasonCode)
            && m.Contains(VersionId.ToString()) && m.Contains(job.JobId.ToString()));
        BillingRuleDraftJobHandler.RunLostReasonCode.Should().Be("billing_rule_draft.run_lost");
    }

    [Fact(DisplayName = "ISS-074 must-not-fire: another refusal is not reported as a lost run")]
    public async Task Process_AnotherRefusal_IsNotALostRun()
    {
        var rig = new Rig();
        rig.RuleSets.Setup(r => r.GetDraftSourceAsync(VersionId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(RuleSetOutcome<DraftSource>.Refused(404, "procedure.version_not_found", "gone"));

        await rig.Handler().ProcessAsync(Job(), CancellationToken.None);

        rig.Log.Messages.Should().NotContain(m => m.Contains(BillingRuleDraftJobHandler.RunLostReasonCode));
    }

    [Fact(DisplayName = "ISS-074 (uac-r2 condition 2): the pending key outlives every delivery of the job plus the back-off between them")]
    public void ThePendingKey_OutlivesTheJobsLongestLife()
    {
        var longest = BillingRuleDraftJobHandler.LockDuration * JobContract.MaxDeliveryCount + JobContract.RetryWindow;

        BillingRuleDraftJobHandler.PendingKeyDuration.Should().BeGreaterThan(longest);
        BillingRuleDraftJobHandler.PendingKeyDuration.Should().Be(TimeSpan.FromHours(4));
        BillingRuleDraftJobHandler.PendingKeyFor(VersionId).Should().Be($"billing-rule-draft-pending:{VersionId:N}");
        BillingRuleDraftJobHandler.PendingOwnerFor(FileId).Should().Be($"draft-pending:{FileId:N}");
    }

    [Fact(DisplayName = "ISS-074 (ontology-r1 B) must-fire: a run cannot take over the run lock a publish holds, however old: takeover is same-owner only and a run's owner is unique per delivery")]
    public async Task Process_CannotTakeOverAPublishsRunLock()
    {
        var rig = new Rig();
        var clock = new Microsoft.Extensions.Time.Testing.FakeTimeProvider(DateTimeOffset.UtcNow);
        var locks = new IdempotencyService(
            new Microsoft.Extensions.Caching.Distributed.MemoryDistributedCache(
                Microsoft.Extensions.Options.Options.Create(new Microsoft.Extensions.Caching.Memory.MemoryDistributedCacheOptions())),
            new InProcessProcessingLockStore(clock),
            NullLogger<IdempotencyService>.Instance, clock);
        var key = BillingRuleDraftJobHandler.LockKeyFor(VersionId);
        (await locks.TryAcquireProcessingLockAsync(key, "publish:abc", TimeSpan.FromMinutes(5), CancellationToken.None)).Should().BeTrue();
        clock.Advance(IdempotencyService.OwnerTakeoverAge * 4);
        var handler = new BillingRuleDraftJobHandler(rig.RuleSets.Object, rig.Ai.Object, rig.Files.Service, rig.Text.Object, locks, rig.Log);

        var outcome = await handler.ProcessAsync(Job(), CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Failed, "the run is retried; it never runs under the publish");
        rig.RuleSets.Verify(r => r.GetDraftSourceAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
        (await locks.RenewProcessingLockAsync(key, "publish:abc", TimeSpan.FromMinutes(5), CancellationToken.None))
            .Should().BeTrue("the publish still holds its lock");
    }
}
