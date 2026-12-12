using System.Data;
using System.Diagnostics.Metrics;
using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Infrastructure.DI;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Infrastructure.Graph;
using Sprk.Bff.Api.Models;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Services.Finance;
using Sprk.Bff.Api.Services.Intake;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Services.Jobs.Handlers;
using Sprk.Bff.Api.Telemetry;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Jobs;

/// <summary>
/// <see cref="InvoiceAttachmentClassificationJobHandler"/> (ebilling-r1 task 208, EB-D-281): a filed email attachment is classified through
/// <see cref="IInvoiceAi.ClassifyAsync"/> and the columns the "Invoice Review Queue" view reads are written, with one version-conditional
/// write that never lands over a human review decision.
/// </summary>
/// <remarks>
/// Maintain-class (ADR-038): the rules decide which attachments reach human review (threshold, Unknown on no text, ToReview only when empty)
/// and whether a person's Confirmed or Rejected decision survives. The Dataverse boundary is a stateful fake of
/// <see cref="IFieldMappingDataverseService"/> (a write is accepted only at the row's current version, then bumps it, like Dataverse's If-Match);
/// the text reader and the AI facade are Moq doubles (ADR-010).
/// </remarks>
public sealed class InvoiceAttachmentClassificationJobHandlerTests
{
    private static readonly Guid DocumentId = Guid.Parse("20800000-0000-4000-8000-000000000001");
    private static readonly Guid BaseCurrencyId = Guid.Parse("20800000-0000-4000-8000-0000000000b1");
    private static readonly DateTime Now = new(2026, 12, 10, 9, 30, 0, DateTimeKind.Utc);

    private const string SecretVendor = "Zebra Secret Law LLP";
    private const string SecretText = "CONFIDENTIAL-INVOICE-BODY-TEXT";
    private const string SecretReasoning = "because-of-secret-reasoning";

    private sealed class FixedClock(DateTime utc) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(utc, TimeSpan.Zero);
    }

    private sealed class Harness
    {
        /// <summary>The document row; null means the document does not exist. Mutated by accepted writes.</summary>
        public Dictionary<string, object?>? Row { get; set; } = NewRow();

        /// <summary>Runs on each Update call before the version check (a concurrent writer). Argument: the call number (1-based).</summary>
        public Action<Dictionary<string, object?>, int>? ConcurrentWriter { get; set; }

        /// <summary>The row is gone when the write arrives (the read still saw it).</summary>
        public bool DeleteBeforeWrite { get; set; }

        /// <summary>The organization base currency; null = the organization has none.</summary>
        public Guid? BaseCurrencyId { get; set; } = InvoiceAttachmentClassificationJobHandlerTests.BaseCurrencyId;
        public Exception? BaseCurrencyFault { get; set; }
        public int OrganizationReads { get; private set; }

        public string? Text { get; set; } = SecretText;
        public Exception? TextFault { get; set; }
        public InvoiceClassifyResult? Ai { get; set; } = Result(InvoiceClassification.InvoiceCandidate, 0.9m);
        public Exception? AiFault { get; set; }

        /// <summary>Runs when the model is called (before it answers or fails): a reviewer, or a duplicate delivery, writing meanwhile.</summary>
        public Action<Dictionary<string, object?>>? OnAiCall { get; set; }

        /// <summary>Every write throws this (a Dataverse fault).</summary>
        public Exception? UpdateFault { get; set; }
        public bool EbillingEnabled { get; set; } = true;
        public decimal Threshold { get; set; } = 0.5m;

        public List<(Dictionary<string, object?> Fields, long Version)> Writes { get; } = [];
        public int UpdateAttempts { get; private set; }
        public int TextReads { get; private set; }
        public int AiCalls { get; private set; }
        public List<string> RetrievedColumns { get; } = [];
        public Mock<ILogger<InvoiceAttachmentClassificationJobHandler>> Log { get; } = new();

        public IEnumerable<string> LogLines() =>
            Log.Invocations.Where(i => i.Method.Name == nameof(ILogger.Log))
                .Select(i => (i.Arguments[2]?.ToString() ?? "") + " " + (i.Arguments[3]?.ToString() ?? ""));

        public InvoiceAttachmentClassificationJobHandler Build()
        {
            Log.Setup(l => l.IsEnabled(It.IsAny<LogLevel>())).Returns(true);

            var records = new Mock<IFieldMappingDataverseService>(MockBehavior.Strict);
            records.Setup(r => r.RetrieveRecordFieldsAsync("sprk_document", DocumentId, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
                .Returns((string _, Guid _, string[] columns, CancellationToken _) =>
                {
                    RetrievedColumns.AddRange(columns);
                    return Task.FromResult(Row is null ? new Dictionary<string, object?>() : new Dictionary<string, object?>(Row));
                });
            records.Setup(r => r.UpdateRecordFieldsIfUnchangedAsync(
                    "sprk_document", DocumentId, It.IsAny<Dictionary<string, object?>>(), It.IsAny<long>(), It.IsAny<CancellationToken>()))
                .Returns((string _, Guid _, Dictionary<string, object?> fields, long version, CancellationToken _) =>
                {
                    UpdateAttempts++;
                    if (UpdateFault is { } updateFault)
                    {
                        throw updateFault;
                    }

                    if (Row is null || DeleteBeforeWrite)
                    {
                        throw new KeyNotFoundException();
                    }

                    ConcurrentWriter?.Invoke(Row, UpdateAttempts);
                    if ((long)Row["versionnumber"]! != version)
                    {
                        throw new DBConcurrencyException("412");
                    }

                    Writes.Add((new Dictionary<string, object?>(fields), version));
                    foreach (var (key, value) in fields)
                    {
                        Row[key] = value;
                    }

                    Row["versionnumber"] = version + 1;
                    return Task.CompletedTask;
                });

            var organizations = new Mock<IGenericEntityService>(MockBehavior.Strict);
            organizations.Setup(e => e.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
                .Returns(() =>
                {
                    OrganizationReads++;
                    if (BaseCurrencyFault is { } fault)
                    {
                        throw fault;
                    }

                    var org = new Entity("organization");
                    if (BaseCurrencyId is { } id)
                    {
                        org["basecurrencyid"] = new EntityReference("transactioncurrency", id);
                    }

                    return Task.FromResult(new EntityCollection([org]));
                });

            var reader = new Mock<IntakeContentTextReader>(
                Mock.Of<IGenericEntityService>(),
                new RecordContainerResolver(Mock.Of<ISecurableEntityRegistry>(), Mock.Of<IGenericEntityService>(), NullLogger<RecordContainerResolver>.Instance),
                Mock.Of<ISpeFileOperations>(),
                Mock.Of<ITextExtractor>(),
                NullLogger<IntakeContentTextReader>.Instance);
            reader.Setup(t => t.ReadTextAsync(DocumentId, It.IsAny<CancellationToken>()))
                .Returns(() =>
                {
                    TextReads++;
                    return TextFault is { } fault ? throw fault : Task.FromResult(Text);
                });

            var ai = new Mock<IInvoiceAi>(MockBehavior.Strict);
            ai.Setup(a => a.ClassifyAsync(It.IsAny<InvoiceClassifyRequest>(), It.IsAny<CancellationToken>()))
                .Returns(() =>
                {
                    AiCalls++;
                    if (Row is not null)
                    {
                        OnAiCall?.Invoke(Row);
                    }

                    return AiFault is { } fault ? throw fault : Task.FromResult(Ai!);
                });

            return new InvoiceAttachmentClassificationJobHandler(
                records.Object,
                new OrganizationBaseCurrency(organizations.Object),
                reader.Object,
                ai.Object,
                Mock.Of<IOptionsMonitor<EbillingOptions>>(m => m.CurrentValue == new EbillingOptions { Enabled = EbillingEnabled }),
                Mock.Of<IOptionsMonitor<FinanceOptions>>(m => m.CurrentValue == new FinanceOptions { ClassificationConfidenceThreshold = Threshold }),
                new FinanceTelemetry(),
                new FixedClock(Now),
                Log.Object);
        }
    }

    private static Dictionary<string, object?> NewRow(int? reviewStatus = null, bool classified = false, bool currency = true) => new()
    {
        ["versionnumber"] = 100L,
        ["sprk_invoicereviewstatus"] = reviewStatus,
        ["sprk_classificationdate"] = classified ? new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc) : null,
        ["_transactioncurrencyid_value"] = currency ? Guid.Parse("20800000-0000-4000-8000-0000000000c1").ToString() : null,
    };

    private static InvoiceClassifyResult Result(InvoiceClassification classification, decimal confidence, InvoiceClassifyHints? hints = null) =>
        new() { Classification = classification, Confidence = confidence, Hints = hints, Reasoning = SecretReasoning };

    private static InvoiceClassifyHints FullHints() => new()
    {
        VendorName = SecretVendor,
        InvoiceNumber = "INV-2026-0042",
        InvoiceDate = "2026-11-30",
        TotalAmount = 1234.5m,
        Currency = "CAD",
        MatterReference = "MATTER-9",
    };

    private static JobContract Job() => InvoiceAttachmentClassificationJobHandler.BuildJob(DocumentId, "comm-208");

    /// <summary>The delivery ServiceBusJobProcessor dead-letters on (<see cref="JobContract.IsFinalDelivery"/>) if the job does not complete.</summary>
    private static JobContract FinalDeliveryJob()
    {
        var job = Job();
        job.DeliveryCount = JobContract.MaxDeliveryCount;
        return job;
    }

    private static JobContract JobWithPayload(string? json) => new()
    {
        JobId = Guid.NewGuid(),
        JobType = InvoiceAttachmentClassificationJobHandler.JobTypeName,
        SubjectId = DocumentId.ToString(),
        CorrelationId = "corr",
        IdempotencyKey = "k",
        Attempt = 1,
        MaxAttempts = 3,
        CreatedAt = DateTimeOffset.UtcNow,
        Payload = json is null ? null : JsonDocument.Parse(json),
    };

    // ── The classification and what it writes ──

    [Fact(DisplayName = "208: an InvoiceCandidate at 0.9 writes the classification, confidence, source, date, hints and ToReview in one write")]
    public async Task InvoiceCandidateAboveThreshold_WritesClassificationHintsAndToReview()
    {
        var h = new Harness { Ai = Result(InvoiceClassification.InvoiceCandidate, 0.9m, FullHints()) };

        var outcome = await h.Build().ProcessAsync(Job(), CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Completed);
        var write = h.Writes.Should().ContainSingle().Subject;
        write.Version.Should().Be(100L);
        write.Fields.Should().Contain("sprk_classification", 100000000)
            .And.Contain("sprk_classificationconfidence", 0.9m)
            .And.Contain("sprk_classificationsource", "invoice-classify")
            .And.Contain("sprk_classificationdate", Now)
            .And.Contain("sprk_invoicereviewstatus", 100000000)
            .And.Contain("sprk_invoicevendornamehint", SecretVendor)
            .And.Contain("sprk_invoicenumberhint", "INV-2026-0042")
            .And.Contain("sprk_invoicecurrencyhint", "CAD")
            .And.Contain("sprk_invoicedatehint", new DateTime(2026, 11, 30, 12, 0, 0, DateTimeKind.Utc))
            .And.Contain("sprk_invoicetotalhint", 1234.5m);
        write.Fields.Keys.Should().NotContain(["sprk_invoicehintsjson", "sprk_mattersuggestedref", "sprk_mattersuggestionjson"],
            "the hints JSON is not written and matching is out of R1 (D-62/D-65)");
        h.AiCalls.Should().Be(1);
    }

    [Fact(DisplayName = "208 (task 188 r4e): the fullest payload the job writes, with the base-currency bind, is not refused by RefuseAppOnlyWrite")]
    public async Task FullestPayload_PassesTheAppOnlyRefusal()
    {
        var h = new Harness { Row = NewRow(currency: false), Ai = Result(InvoiceClassification.InvoiceCandidate, 0.9m, FullHints()) };

        await h.Build().ProcessAsync(Job(), CancellationToken.None);

        var keys = h.Writes.Should().ContainSingle().Subject.Fields.Keys;
        keys.Should().Contain(k => k.StartsWith("transactioncurrencyid", StringComparison.OrdinalIgnoreCase));
        Sprk.Bff.Api.Services.Dataverse.InheritedAccessPermission.RefuseAppOnlyWrite("sprk_document", keys).Should().BeNull();
    }

    [Fact(DisplayName = "208: a row with no currency is bound to the organization base currency in the same write, and the total hint is written")]
    public async Task RowWithoutCurrency_IsBoundToTheBaseCurrency()
    {
        var h = new Harness { Row = NewRow(currency: false), Ai = Result(InvoiceClassification.InvoiceCandidate, 0.9m, FullHints()) };

        var outcome = await h.Build().ProcessAsync(Job(), CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Completed);
        var fields = h.Writes.Should().ContainSingle().Subject.Fields;
        fields.Should().Contain("transactioncurrencyid@odata.bind", $"/transactioncurrencies({BaseCurrencyId:D})")
            .And.Contain("sprk_invoicetotalhint", 1234.5m)
            .And.Contain("sprk_invoicenumberhint", "INV-2026-0042");
        h.OrganizationReads.Should().Be(1);
    }

    [Fact(DisplayName = "208: a failed base-currency read leaves the total blank, writes every other column and does not fail the job")]
    public async Task BaseCurrencyReadFails_LeavesTheTotalBlank()
    {
        var h = new Harness
        {
            Row = NewRow(currency: false),
            Ai = Result(InvoiceClassification.InvoiceCandidate, 0.9m, FullHints()),
            BaseCurrencyFault = new HttpRequestException("dataverse down"),
        };

        var outcome = await h.Build().ProcessAsync(Job(), CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Completed);
        var fields = h.Writes.Should().ContainSingle().Subject.Fields;
        fields.Keys.Should().NotContain(["sprk_invoicetotalhint", "transactioncurrencyid@odata.bind"]);
        fields.Should().Contain("sprk_invoicenumberhint", "INV-2026-0042")
            .And.Contain("sprk_classification", 100000000)
            .And.Contain("sprk_invoicereviewstatus", 100000000);
    }

    [Fact(DisplayName = "208: an organization with no base currency leaves the total blank the same way")]
    public async Task NoBaseCurrency_LeavesTheTotalBlank()
    {
        var h = new Harness { Row = NewRow(currency: false), Ai = Result(InvoiceClassification.InvoiceCandidate, 0.9m, FullHints()), BaseCurrencyId = null };

        var outcome = await h.Build().ProcessAsync(Job(), CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Completed);
        h.Writes.Should().ContainSingle().Subject.Fields.Keys.Should().NotContain(["sprk_invoicetotalhint", "transactioncurrencyid@odata.bind"]);
    }

    [Fact(DisplayName = "208: a row that has its own currency keeps it: no bind, no base-currency read, the total is written")]
    public async Task RowWithCurrency_IsUnchanged()
    {
        var h = new Harness { Ai = Result(InvoiceClassification.InvoiceCandidate, 0.9m, FullHints()) };

        await h.Build().ProcessAsync(Job(), CancellationToken.None);

        var fields = h.Writes.Should().ContainSingle().Subject.Fields;
        fields.Keys.Should().NotContain("transactioncurrencyid@odata.bind");
        fields.Should().Contain("sprk_invoicetotalhint", 1234.5m);
        h.OrganizationReads.Should().Be(0);
    }

    [Fact(DisplayName = "208: no currency and no total hint: the base currency is not read and not bound")]
    public async Task NoCurrencyAndNoTotal_DoesNotReadTheBaseCurrency()
    {
        var hints = FullHints() with { TotalAmount = null };
        var h = new Harness { Row = NewRow(currency: false), Ai = Result(InvoiceClassification.InvoiceCandidate, 0.9m, hints) };

        await h.Build().ProcessAsync(Job(), CancellationToken.None);

        h.Writes.Should().ContainSingle().Subject.Fields.Keys.Should().NotContain(["sprk_invoicetotalhint", "transactioncurrencyid@odata.bind"]);
        h.OrganizationReads.Should().Be(0);
    }

    [Fact(DisplayName = "208: the base currency is read once per process and a failed read is not cached")]
    public async Task OrganizationBaseCurrency_IsCachedOnlyWhenFound()
    {
        var entities = new Mock<IGenericEntityService>(MockBehavior.Strict);
        var calls = 0;
        entities.Setup(e => e.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .Returns(() => ++calls == 1
                ? throw new HttpRequestException("down")
                : Task.FromResult(new EntityCollection([new Entity("organization") { ["basecurrencyid"] = new EntityReference("transactioncurrency", BaseCurrencyId) }])));
        var baseCurrency = new OrganizationBaseCurrency(entities.Object);

        await FluentActions.Awaiting(() => baseCurrency.GetAsync(CancellationToken.None)).Should().ThrowAsync<HttpRequestException>();
        (await baseCurrency.GetAsync(CancellationToken.None)).Should().Be(BaseCurrencyId);
        (await baseCurrency.GetAsync(CancellationToken.None)).Should().Be(BaseCurrencyId);

        calls.Should().Be(2, "the failure was not cached, the success was");
    }

    [Fact(DisplayName = "208: a NotInvoice at 0.9 is written as NotInvoice and the review status is left out")]
    public async Task NotInvoiceAboveThreshold_WritesNoReviewStatus()
    {
        var h = new Harness { Ai = Result(InvoiceClassification.NotInvoice, 0.9m) };

        var outcome = await h.Build().ProcessAsync(Job(), CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Completed);
        var fields = h.Writes.Should().ContainSingle().Subject.Fields;
        fields.Should().Contain("sprk_classification", 100000001).And.Contain("sprk_classificationconfidence", 0.9m);
        fields.Keys.Should().NotContain("sprk_invoicereviewstatus");
    }

    [Theory(DisplayName = "208: an answer below the threshold is Unknown with ToReview and keeps the model's own confidence, whatever the model said")]
    [InlineData(InvoiceClassification.NotInvoice)]
    [InlineData(InvoiceClassification.InvoiceCandidate)]
    public async Task BelowThreshold_IsUnknownAndToReview(InvoiceClassification modelAnswer)
    {
        var h = new Harness { Ai = Result(modelAnswer, 0.3m) };

        var outcome = await h.Build().ProcessAsync(Job(), CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Completed);
        h.Writes.Should().ContainSingle().Subject.Fields.Should()
            .Contain("sprk_classification", 100000002)
            .And.Contain("sprk_classificationconfidence", 0.3m)
            .And.Contain("sprk_invoicereviewstatus", 100000000);
    }

    [Fact(DisplayName = "208: the threshold comes from Finance:ClassificationConfidenceThreshold (0.7 is below a 0.8 threshold, at or above a 0.5 one)")]
    public async Task Threshold_IsTheConfiguredValue()
    {
        var strict = new Harness { Threshold = 0.8m, Ai = Result(InvoiceClassification.NotInvoice, 0.7m) };
        await strict.Build().ProcessAsync(Job(), CancellationToken.None);
        strict.Writes.Single().Fields.Should().Contain("sprk_classification", 100000002);

        var atThreshold = new Harness { Threshold = 0.7m, Ai = Result(InvoiceClassification.NotInvoice, 0.7m) };
        await atThreshold.Build().ProcessAsync(Job(), CancellationToken.None);
        atThreshold.Writes.Single().Fields.Should().Contain("sprk_classification", 100000001, "a confidence equal to the threshold is not below it");
    }

    [Fact(DisplayName = "208: the threshold applies before rounding: NotInvoice at 0.49999 (stored as 0.5) is still below a 0.5 threshold and goes to review")]
    public async Task Threshold_AppliesBeforeRounding()
    {
        var h = new Harness { Threshold = 0.5m, Ai = Result(InvoiceClassification.NotInvoice, 0.49999m) };

        await h.Build().ProcessAsync(Job(), CancellationToken.None);

        h.Writes.Single().Fields.Should()
            .Contain("sprk_classification", 100000002)
            .And.Contain("sprk_classificationconfidence", 0.5m)
            .And.Contain("sprk_invoicereviewstatus", 100000000);
    }

    [Theory(DisplayName = "208: no readable text (null, blank) is Unknown with confidence 0 and ToReview, and the model is not called")]
    [InlineData(null)]
    [InlineData("   ")]
    public async Task NoText_IsUnknownWithConfidenceZero(string? text)
    {
        var h = new Harness { Text = text };

        var outcome = await h.Build().ProcessAsync(Job(), CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Completed);
        h.AiCalls.Should().Be(0);
        h.Writes.Should().ContainSingle().Subject.Fields.Should()
            .Contain("sprk_classification", 100000002)
            .And.Contain("sprk_classificationconfidence", 0m)
            .And.Contain("sprk_invoicereviewstatus", 100000000);
    }

    [Fact(DisplayName = "208: hints are cut to the column limits, a bad date is left out, a negative or over-limit total is left out")]
    public async Task Hints_AreKeptWithinTheColumnLimits()
    {
        var h = new Harness
        {
            Ai = Result(InvoiceClassification.InvoiceCandidate, 0.9m, new InvoiceClassifyHints
            {
                VendorName = new string('v', 250),
                InvoiceNumber = "  ",
                InvoiceDate = "30/11/2026",
                TotalAmount = -5m,
                Currency = "CANADIAN-DOLLARS",
            }),
        };

        await h.Build().ProcessAsync(Job(), CancellationToken.None);

        var fields = h.Writes.Should().ContainSingle().Subject.Fields;
        ((string)fields["sprk_invoicevendornamehint"]!).Should().HaveLength(200);
        ((string)fields["sprk_invoicecurrencyhint"]!).Should().HaveLength(10);
        fields.Keys.Should().NotContain(["sprk_invoicenumberhint", "sprk_invoicedatehint", "sprk_invoicetotalhint"]);
    }

    [Fact(DisplayName = "208: ToReview is set only while the status is empty: a row already ToReview gets the classification and no status write")]
    public async Task ReviewStatusAlreadyToReview_IsNotWrittenAgain()
    {
        var h = new Harness { Row = NewRow(reviewStatus: 100000000) };

        var outcome = await h.Build().ProcessAsync(Job(), CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Completed);
        var fields = h.Writes.Should().ContainSingle().Subject.Fields;
        fields.Should().Contain("sprk_classification", 100000000);
        fields.Keys.Should().NotContain("sprk_invoicereviewstatus");
    }

    // ── Never over a human decision ──

    [Theory(DisplayName = "208: a document with a review decision (Confirmed, Rejected, or any other value) is not changed in any column and nothing is read or asked")]
    [InlineData(100000001)]
    [InlineData(100000002)]
    [InlineData(100000009)]
    public async Task HumanDecision_MeansNoWrite(int reviewStatus)
    {
        var h = new Harness { Row = NewRow(reviewStatus: reviewStatus) };

        var outcome = await h.Build().ProcessAsync(Job(), CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Completed);
        h.UpdateAttempts.Should().Be(0);
        h.Writes.Should().BeEmpty();
        h.TextReads.Should().Be(0);
        h.AiCalls.Should().Be(0);
    }

    [Fact(DisplayName = "208: a decision made while the model ran wins: the conditional write fails, the row is read again, nothing is overwritten")]
    public async Task ConcurrentDecision_IsNotOverwritten()
    {
        var h = new Harness
        {
            ConcurrentWriter = (row, call) =>
            {
                // A reviewer rejects the document after the job read it and before the job wrote.
                row["sprk_invoicereviewstatus"] = 100000002;
                row["versionnumber"] = 101L;
            },
        };

        var outcome = await h.Build().ProcessAsync(Job(), CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Completed);
        h.Writes.Should().BeEmpty();
        h.UpdateAttempts.Should().Be(1, "the decision is seen on the re-read; no second write is attempted");
        h.Row!["sprk_invoicereviewstatus"].Should().Be(100000002);
        h.Row.Should().NotContainKey("sprk_classification");
        h.AiCalls.Should().Be(1, "the model is not asked again");
    }

    [Fact(DisplayName = "208: an unrelated change while the model ran is retried on the new version, without asking the model again")]
    public async Task ConcurrentUnrelatedChange_IsRetriedOnTheNewVersion()
    {
        var h = new Harness
        {
            ConcurrentWriter = (row, call) =>
            {
                if (call == 1)
                {
                    row["versionnumber"] = 105L;
                }
            },
        };

        var outcome = await h.Build().ProcessAsync(Job(), CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Completed);
        h.UpdateAttempts.Should().Be(2);
        h.Writes.Should().ContainSingle().Which.Version.Should().Be(105L);
        h.AiCalls.Should().Be(1);
    }

    [Fact(DisplayName = "208: a document that keeps changing under the write is a retryable failure after the attempts, never success")]
    public async Task ConcurrentChangeEveryAttempt_IsRetryable()
    {
        var h = new Harness { ConcurrentWriter = (row, call) => row["versionnumber"] = 200L + call };

        var outcome = await h.Build().ProcessAsync(Job(), CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Failed);
        h.UpdateAttempts.Should().Be(InvoiceReviewService.MaxConditionalWriteAttempts);
        h.Writes.Should().BeEmpty();
    }

    [Fact(DisplayName = "208: a document deleted before the write completes with nothing written")]
    public async Task DocumentDeletedBeforeTheWrite_Completes()
    {
        var h = new Harness { DeleteBeforeWrite = true };

        var outcome = await h.Build().ProcessAsync(Job(), CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Completed);
        h.Writes.Should().BeEmpty();
        h.UpdateAttempts.Should().Be(1);
    }

    // ── Idempotency ──

    [Fact(DisplayName = "208: a document already classified (date set) gets no write, no text read and no model call")]
    public async Task AlreadyClassified_MeansNoWrite()
    {
        var h = new Harness { Row = NewRow(classified: true) };

        var outcome = await h.Build().ProcessAsync(Job(), CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Completed);
        h.UpdateAttempts.Should().Be(0);
        h.TextReads.Should().Be(0);
        h.AiCalls.Should().Be(0);
    }

    [Fact(DisplayName = "208: the same message twice gives one write")]
    public async Task SameMessageTwice_WritesOnce()
    {
        var h = new Harness();
        var handler = h.Build();
        var job = Job();

        var first = await handler.ProcessAsync(job, CancellationToken.None);
        var second = await handler.ProcessAsync(job, CancellationToken.None);

        first.Status.Should().Be(JobStatus.Completed);
        second.Status.Should().Be(JobStatus.Completed);
        h.Writes.Should().ContainSingle();
        h.AiCalls.Should().Be(1);
    }

    [Fact(DisplayName = "208: a missing document completes with nothing written")]
    public async Task MissingDocument_Completes()
    {
        var h = new Harness { Row = null };

        var outcome = await h.Build().ProcessAsync(Job(), CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Completed);
        h.UpdateAttempts.Should().Be(0);
        h.AiCalls.Should().Be(0);
    }

    // ── Flags and the AI facade ──

    [Fact(DisplayName = "208: the Null IInvoiceAi (FeatureDisabledException) completes as a skip with no write")]
    public async Task NullInvoiceAi_IsASkip()
    {
        var h = new Harness { AiFault = new FeatureDisabledException("ai.invoice.disabled", "AI is off") };

        var outcome = await h.Build().ProcessAsync(Job(), CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Completed);
        h.Writes.Should().BeEmpty();
        h.UpdateAttempts.Should().Be(0);
    }

    [Fact(DisplayName = "208: Ebilling:Enabled off completes with nothing read or written (ADR-018)")]
    public async Task EbillingOff_DoesNothing()
    {
        var h = new Harness { EbillingEnabled = false };

        var outcome = await h.Build().ProcessAsync(Job(), CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Completed);
        h.RetrievedColumns.Should().BeEmpty();
        h.UpdateAttempts.Should().Be(0);
    }

    // ── Payload and failures ──

    [Theory(DisplayName = "208: a missing, empty or malformed payload is a permanent failure and nothing is read")]
    [InlineData(null)]
    [InlineData("{}")]
    [InlineData("{\"DocumentId\":\"00000000-0000-0000-0000-000000000000\"}")]
    [InlineData("{\"DocumentId\":\"not-a-guid\"}")]
    public async Task BadPayload_IsPoisoned(string? json)
    {
        var h = new Harness();

        var outcome = await h.Build().ProcessAsync(JobWithPayload(json), CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Poisoned);
        h.RetrievedColumns.Should().BeEmpty();
        h.UpdateAttempts.Should().Be(0);
    }

    [Theory(DisplayName = "208: a retryable AI failure (binding_missing, completion_failed) on an earlier delivery is a retryable Failure and writes nothing")]
    [InlineData(InvoiceAiException.BindingMissing)]
    [InlineData(InvoiceAiException.CompletionFailed)]
    public async Task AiFailure_OnAnEarlierDelivery_IsRetryableWithNoWrite(string reason)
    {
        var job = Job();
        job.DeliveryCount = JobContract.MaxDeliveryCount - 1;
        var h = new Harness { AiFault = new InvoiceAiException(reason, ConsumerTypes.InvoiceClassify, "failed") };

        var outcome = await h.Build().ProcessAsync(job, CancellationToken.None);

        job.IsFinalDelivery.Should().BeFalse();
        outcome.Status.Should().Be(JobStatus.Failed);
        outcome.ErrorMessage.Should().Be(reason);
        h.Writes.Should().BeEmpty();
        h.UpdateAttempts.Should().Be(0);
    }

    [Fact(DisplayName = "208: output_invalid is not Poisoned: the document is written Unknown, confidence 0, ToReview, and the job completes")]
    public async Task OutputInvalid_WritesUnknownForReview()
    {
        var h = new Harness { AiFault = new InvoiceAiException(InvoiceAiException.OutputInvalid, ConsumerTypes.InvoiceClassify, "bad output") };

        var outcome = await h.Build().ProcessAsync(Job(), CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Completed);
        var fields = h.Writes.Should().ContainSingle().Subject.Fields;
        fields.Should().Contain("sprk_classification", 100000002)
            .And.Contain("sprk_classificationconfidence", 0m)
            .And.Contain("sprk_classificationsource", "invoice-classify")
            .And.Contain("sprk_invoicereviewstatus", 100000000);
        fields.Keys.Should().NotContain(["sprk_invoicevendornamehint", "sprk_invoicenumberhint", "sprk_invoicetotalhint"]);
    }

    [Fact(DisplayName = "208: output_invalid never lands over a review decision made while the model ran")]
    public async Task OutputInvalid_DoesNotOverwriteAHumanDecision()
    {
        var h = new Harness
        {
            AiFault = new InvoiceAiException(InvoiceAiException.OutputInvalid, ConsumerTypes.InvoiceClassify, "bad output"),
            OnAiCall = row => { row["sprk_invoicereviewstatus"] = 100000001; row["versionnumber"] = 101L; },
        };

        var outcome = await h.Build().ProcessAsync(Job(), CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Completed);
        h.Writes.Should().BeEmpty();
        h.Row!["sprk_invoicereviewstatus"].Should().Be(100000001);
    }

    [Theory(DisplayName = "208: a retryable failure on the final delivery writes Unknown, confidence 0, ToReview and completes instead of dead-lettering")]
    [InlineData("binding_missing")]
    [InlineData("completion_failed")]
    [InlineData("text_fault")]
    public async Task RetryableFailure_OnTheFinalDelivery_WritesUnknownForReview(string failure)
    {
        var h = new Harness();
        switch (failure)
        {
            case "text_fault":
                h.TextFault = new HttpRequestException(SecretText);
                break;
            default:
                h.AiFault = new InvoiceAiException(
                    failure == "binding_missing" ? InvoiceAiException.BindingMissing : InvoiceAiException.CompletionFailed,
                    ConsumerTypes.InvoiceClassify, "failed");
                break;
        }

        var job = FinalDeliveryJob();
        var outcome = await h.Build().ProcessAsync(job, CancellationToken.None);

        job.IsFinalDelivery.Should().BeTrue();
        outcome.Status.Should().Be(JobStatus.Completed);
        h.Writes.Should().ContainSingle().Subject.Fields.Should()
            .Contain("sprk_classification", 100000002)
            .And.Contain("sprk_classificationconfidence", 0m)
            .And.Contain("sprk_invoicereviewstatus", 100000000);
    }

    [Fact(DisplayName = "208: the last attempt (Attempt = MaxAttempts) is a final delivery too: the fallback writes")]
    public async Task RetryableFailure_OnTheLastAttempt_WritesUnknownForReview()
    {
        var h = new Harness { AiFault = new InvoiceAiException(InvoiceAiException.CompletionFailed, ConsumerTypes.InvoiceClassify, "failed") };
        var job = Job();
        job.Attempt = job.MaxAttempts;

        var outcome = await h.Build().ProcessAsync(job, CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Completed);
        h.Writes.Should().ContainSingle();
    }

    [Theory(DisplayName = "208: on the final delivery a human decision or an existing classification present at the fallback means no write")]
    [InlineData(100000001, false)]
    [InlineData(100000002, false)]
    [InlineData(null, true)]
    public async Task FinalDeliveryFallback_RespectsTheGuards(int? decision, bool classifiedMeanwhile)
    {
        var h = new Harness
        {
            AiFault = new InvoiceAiException(InvoiceAiException.CompletionFailed, ConsumerTypes.InvoiceClassify, "failed"),
            OnAiCall = row =>
            {
                if (decision is { } status)
                {
                    row["sprk_invoicereviewstatus"] = status;
                }

                if (classifiedMeanwhile)
                {
                    row["sprk_classificationdate"] = Now;
                }

                row["versionnumber"] = 101L;
            },
        };

        var outcome = await h.Build().ProcessAsync(FinalDeliveryJob(), CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Completed, "there is nothing left to review-route; the job must not dead-letter");
        h.Writes.Should().BeEmpty();
        h.UpdateAttempts.Should().Be(0);
    }

    [Fact(DisplayName = "208: if the final-delivery fallback write itself fails, the original retryable failure is returned")]
    public async Task FinalDeliveryFallback_WriteFails_ReturnsTheOriginalFailure()
    {
        var h = new Harness
        {
            AiFault = new InvoiceAiException(InvoiceAiException.CompletionFailed, ConsumerTypes.InvoiceClassify, "failed"),
            UpdateFault = new HttpRequestException("dataverse down"),
        };

        var outcome = await h.Build().ProcessAsync(FinalDeliveryJob(), CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Failed);
        outcome.ErrorMessage.Should().Be(InvoiceAiException.CompletionFailed);
        h.UpdateAttempts.Should().Be(1);
        h.Writes.Should().BeEmpty();
    }

    [Fact(DisplayName = "208: a bad payload stays Poisoned even on the final delivery: there is no document to write")]
    public async Task BadPayload_OnTheFinalDelivery_StaysPoisoned()
    {
        var h = new Harness();
        var job = JobWithPayload("{}");
        job.DeliveryCount = JobContract.MaxDeliveryCount;

        var outcome = await h.Build().ProcessAsync(job, CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Poisoned);
        h.UpdateAttempts.Should().Be(0);
    }

    [Fact(DisplayName = "208: a fault reading the text or the row is retryable and nothing is written")]
    public async Task TransportFault_IsRetryable()
    {
        var textFault = new Harness { TextFault = new HttpRequestException(SecretText) };
        (await textFault.Build().ProcessAsync(Job(), CancellationToken.None)).Status.Should().Be(JobStatus.Failed);
        textFault.Writes.Should().BeEmpty();

        var noVersion = new Harness();
        noVersion.Row!.Remove("versionnumber");
        (await noVersion.Build().ProcessAsync(Job(), CancellationToken.None)).Status.Should().Be(JobStatus.Failed);
        noVersion.UpdateAttempts.Should().Be(0, "a write that cannot be conditional is never made");
    }

    // ── ADR-015 ──

    [Fact(DisplayName = "208: no log line and no failure message carries the text, a hint or the model's reasoning")]
    public async Task Logs_CarryNoDocumentContent()
    {
        var ok = new Harness { Ai = Result(InvoiceClassification.InvoiceCandidate, 0.9m, FullHints()) };
        await ok.Build().ProcessAsync(Job(), CancellationToken.None);

        var failing = new Harness { TextFault = new HttpRequestException(SecretText + SecretVendor) };
        var failure = await failing.Build().ProcessAsync(Job(), CancellationToken.None);

        var aiFailing = new Harness { AiFault = new InvoiceAiException(InvoiceAiException.CompletionFailed, ConsumerTypes.InvoiceClassify, SecretReasoning) };
        var aiFailure = await aiFailing.Build().ProcessAsync(Job(), CancellationToken.None);

        var invalid = new Harness { AiFault = new InvoiceAiException(InvoiceAiException.OutputInvalid, ConsumerTypes.InvoiceClassify, SecretReasoning) };
        await invalid.Build().ProcessAsync(Job(), CancellationToken.None);

        var finalFallback = new Harness { AiFault = new InvoiceAiException(InvoiceAiException.CompletionFailed, ConsumerTypes.InvoiceClassify, SecretReasoning) };
        await finalFallback.Build().ProcessAsync(FinalDeliveryJob(), CancellationToken.None);

        foreach (var line in ok.LogLines().Concat(failing.LogLines()).Concat(aiFailing.LogLines()).Concat(invalid.LogLines()).Concat(finalFallback.LogLines()))
        {
            line.Should().NotContain(SecretText).And.NotContain(SecretVendor).And.NotContain(SecretReasoning).And.NotContain("INV-2026-0042");
        }

        failure.ErrorMessage.Should().Be(nameof(HttpRequestException));
        aiFailure.ErrorMessage.Should().Be(InvoiceAiException.CompletionFailed);
    }

    // ── Telemetry ──

    /// <summary>Collects the finance.classification.* measurements (name, tags) while it lives. Only this class records them.</summary>
    private sealed class MetricProbe : IDisposable
    {
        private readonly MeterListener _listener = new();
        private readonly object _gate = new();
        private readonly List<(string Name, Dictionary<string, object?> Tags)> _measurements = [];

        public MetricProbe()
        {
            _listener.InstrumentPublished = (instrument, listener) =>
            {
                if (instrument.Meter.Name == "Sprk.Bff.Api.Finance" && instrument.Name.StartsWith("finance.classification", StringComparison.Ordinal))
                {
                    listener.EnableMeasurementEvents(instrument);
                }
            };
            _listener.SetMeasurementEventCallback<long>((instrument, _, tags, _) => Add(instrument.Name, tags));
            _listener.SetMeasurementEventCallback<double>((instrument, _, tags, _) => Add(instrument.Name, tags));
            _listener.Start();
        }

        private void Add(string name, ReadOnlySpan<KeyValuePair<string, object?>> tags)
        {
            var copy = new Dictionary<string, object?>();
            foreach (var tag in tags)
            {
                copy[tag.Key] = tag.Value;
            }

            lock (_gate)
            {
                _measurements.Add((name, copy));
            }
        }

        public List<(string Name, Dictionary<string, object?> Tags)> Measurements
        {
            get
            {
                _listener.RecordObservableInstruments();
                lock (_gate)
                {
                    return [.. _measurements];
                }
            }
        }

        public void Dispose() => _listener.Dispose();
    }

    [Fact(DisplayName = "208 K5: the classification metrics carry the classification and the error code, never the document id")]
    public async Task Metrics_CarryNoDocumentId()
    {
        using var probe = new MetricProbe();
        var ok = new Harness { Ai = Result(InvoiceClassification.InvoiceCandidate, 0.9m) };
        await ok.Build().ProcessAsync(Job(), CancellationToken.None);
        var failing = new Harness { AiFault = new InvoiceAiException(InvoiceAiException.CompletionFailed, ConsumerTypes.InvoiceClassify, "failed") };
        await failing.Build().ProcessAsync(Job(), CancellationToken.None);

        var measurements = probe.Measurements;
        measurements.Should().NotBeEmpty();
        measurements.SelectMany(m => m.Tags.Keys).Should().NotContain("document.id");
        measurements.Should().Contain(m => m.Name == "finance.classification.successes" && (string?)m.Tags["finance.classification"] == "InvoiceCandidate");
        measurements.Should().Contain(m => m.Name == "finance.classification.failures" && (string?)m.Tags["finance.error_code"] == InvoiceAiException.CompletionFailed);
    }

    [Fact(DisplayName = "208 K6: output_invalid followed by a failing write records the classification failure once")]
    public async Task InvalidOutputThenWriteFault_RecordsOneFailure()
    {
        using var probe = new MetricProbe();
        var h = new Harness
        {
            AiFault = new InvoiceAiException(InvoiceAiException.OutputInvalid, ConsumerTypes.InvoiceClassify, "bad output"),
            UpdateFault = new HttpRequestException("dataverse down"),
        };

        var outcome = await h.Build().ProcessAsync(Job(), CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Failed);
        probe.Measurements.Count(m => m.Name == "finance.classification.failures").Should().Be(1);
        probe.Measurements.Single(m => m.Name == "finance.classification.failures").Tags["finance.error_code"].Should().Be(InvoiceAiException.OutputInvalid);
    }

    // ── The producer contract ──

    [Fact(DisplayName = "208: BuildJob is the producer contract: type, payload { DocumentId } only, subject, correlation and idempotency key")]
    public void BuildJob_IsTheAgreedContract()
    {
        var job = InvoiceAttachmentClassificationJobHandler.BuildJob(DocumentId, "comm-208");

        job.JobType.Should().Be("InvoiceAttachmentClassification");
        job.SubjectId.Should().Be(DocumentId.ToString());
        job.CorrelationId.Should().Be("comm-208");
        job.IdempotencyKey.Should().Be($"InvoiceClassification:{DocumentId}");
        job.Payload!.RootElement.EnumerateObject().Select(p => p.Name).Should().Equal("DocumentId");
        job.Payload.RootElement.GetProperty("DocumentId").GetGuid().Should().Be(DocumentId);
        FluentActions.Invoking(() => InvoiceAttachmentClassificationJobHandler.BuildJob(Guid.Empty, null)).Should().Throw<ArgumentException>();
    }

    // ── Registration ──

    [Theory(DisplayName = "208: the handler is registered exactly when the real IInvoiceAi is bound (Analysis on by default and DocumentIntelligence on)")]
    [InlineData("true", "true", true)]
    [InlineData(null, "true", true)]
    [InlineData("false", "true", false)]
    [InlineData("true", "false", false)]
    [InlineData("false", "false", false)]
    public void Registration_FollowsTheRealInvoiceAiBinding(string? analysis, string documentIntelligence, bool real)
    {
        var settings = new Dictionary<string, string?> { ["DocumentIntelligence:Enabled"] = documentIntelligence };
        if (analysis is not null)
        {
            settings["Analysis:Enabled"] = analysis;
        }

        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddAnalysisServicesModule(configuration);
        services.AddFinanceModule(configuration);

        // The oracle is the AI module's own binding, not a restatement of its condition.
        var bound = services.Last(d => d.ServiceType == typeof(IInvoiceAi));
        (bound.ImplementationType == typeof(InvoiceAi)).Should().Be(real, "the test's own premise: which IInvoiceAi is bound");

        var handler = services.Where(d => d.ServiceType == typeof(IJobHandler) && d.ImplementationType == typeof(InvoiceAttachmentClassificationJobHandler)).ToList();
        if (real)
        {
            handler.Should().ContainSingle().Which.Lifetime.Should().Be(ServiceLifetime.Scoped);
        }
        else
        {
            handler.Should().BeEmpty("with the AI off the job type must be absent from the handler set intake checks");
        }
    }

    // ── Options ──

    [Theory(DisplayName = "208: Finance:ClassificationConfidenceThreshold must be between 0 and 1; the default is 0.5")]
    [InlineData(-0.1, false)]
    [InlineData(0, true)]
    [InlineData(0.5, true)]
    [InlineData(1, true)]
    [InlineData(1.1, false)]
    public void ThresholdOption_IsValidatedAsAFraction(double value, bool valid)
    {
        new FinanceOptions().ClassificationConfidenceThreshold.Should().Be(0.5m);

        var result = new FinanceOptionsValidator().Validate(null, new FinanceOptions { ClassificationConfidenceThreshold = (decimal)value });

        result.Succeeded.Should().Be(valid);
    }
}
