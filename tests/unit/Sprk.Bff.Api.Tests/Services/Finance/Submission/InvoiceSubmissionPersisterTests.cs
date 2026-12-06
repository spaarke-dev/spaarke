using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Finance;
using Sprk.Bff.Api.Services.Finance.Coding;
using Sprk.Bff.Api.Services.Finance.Files;
using Sprk.Bff.Api.Services.Finance.Submission;
using Sprk.Bff.Api.Services.Signals;
using Sprk.Bff.Api.Services.Signals.Billing;
using Sprk.Bff.Api.Tests.Finance.Files;
using Xunit;
using static Sprk.Bff.Api.Tests.Domain.Signals.Billing.BillingEvaluationKit;
using ProcessorHarness = Sprk.Bff.Api.Tests.Services.Finance.Submission.InvoiceSubmissionProcessorTests.Harness;

namespace Sprk.Bff.Api.Tests.Services.Finance.Submission;

/// <summary>
/// ebilling-r1 task 049 part C: step 6, all-or-nothing persistence (<see cref="InvoiceSubmissionPersister"/>). The outcomes are produced by the
/// real processor (part B harness: real 072 evaluation and 073 decision); Dataverse is a strict double, so any write outside the one
/// transaction fails the test. Task 092: an upload's PDF is staged in the real Finance file store over an in-memory blob gateway
/// (<see cref="StoredFileRig"/>); the committed transaction's Stored File create lands in that store's Dataverse, so the flip after the
/// commit runs for real.
/// </summary>
public partial class InvoiceSubmissionPersisterTests
{
    private static readonly Guid Submission = Guid.Parse("04900000-0000-4000-8000-0000000000b1");
    private static readonly Guid Matter = Guid.Parse("04900000-0000-4000-8000-0000000000a1");
    private static readonly Guid Project = Guid.Parse("04900000-0000-4000-8000-0000000000a2");
    private static readonly Guid Document = Guid.Parse("04900000-0000-4000-8000-0000000000d1");
    private static readonly Guid Firm = Guid.Parse("04900000-0000-4000-8000-0000000000f1");
    private static readonly Guid TeamId = Guid.Parse("04900000-0000-4000-8000-0000000000e7");
    private static readonly Guid RecordTypeId = Guid.Parse("04900000-0000-4000-8000-0000000000e8");

    private static readonly Guid Submitter = Guid.Parse("04900000-0000-4000-8000-0000000000c9");
    private static readonly Guid SubmitterContact = Guid.Parse("04900000-0000-4000-8000-0000000000ca");

    private static readonly Guid InvoiceId = InvoiceSubmissionPersister.InvoiceIdFor(Submission);

    /// <summary>Task 092: the upload's Stored File id (the intake staged it, the transaction creates its row).</summary>
    private static readonly Guid FileId = StoredFileIds.ForUpload(Submission);

    // ── the four persisted kinds ──

    [Fact(DisplayName = "049 C / 092: Accepted is ONE transaction: invoice (In Review), the invoice PDF's Stored File, lines, approval, submission update")]
    public async Task Accepted_IsOneTransaction_WithEveryRow()
    {
        var outcome = await new ProcessorHarness().RunAsync();
        outcome.Kind.Should().Be(SubmissionEvaluationKind.Accepted);
        var store = new Store();

        var result = await store.Build().PersistAsync(outcome, "corr-1");

        result.Status.Should().Be(SubmissionPersistStatus.Committed);
        result.InvoiceId.Should().Be(InvoiceId);
        result.LineIds.Should().Equal(new Dictionary<int, Guid> { [0] = InvoiceSubmissionPersister.LineIdFor(Submission, 0) });
        result.ApprovalId.Should().Be(InvoiceSubmissionPersister.ApprovalIdFor(Submission));
        store.Transactions.Should().ContainSingle("FR-20: everything in one transaction");

        var requests = store.Transactions[0];
        requests.Select(Describe).Should().Equal(
            "Create sprk_invoice", "Create sprk_storedfile", "Create sprk_billingevent", "Create sprk_invoiceapproval", "Update sprk_invoicesubmission");

        var invoice = Target(requests[0]);
        invoice.Id.Should().Be(InvoiceId);
        invoice.GetAttributeValue<OptionSetValue>("statecode").Value.Should().Be(0);
        invoice.GetAttributeValue<OptionSetValue>("statuscode").Value.Should().Be(InvoiceStatusCodes.InReview, "status only through 014");
        invoice.GetAttributeValue<string>("sprk_trackingnumber").Should().Be("INV-100.2", "D-124: the tracking number is copied from the submission");
        invoice.GetAttributeValue<string>("sprk_invoicenumber").Should().Be("INV-100", "the firm number as typed (D-91)");
        invoice.GetAttributeValue<EntityReference>("sprk_vendororg").Id.Should().Be(Firm);
        invoice.GetAttributeValue<EntityReference>("sprk_matter").Id.Should().Be(Matter, "filed under the core record that was judged");
        invoice.GetAttributeValue<string>("sprk_regardingrecordid").Should().Be(Matter.ToString("D"));
        invoice.GetAttributeValue<EntityReference>("sprk_regardingrecordtype").Id.Should().Be(RecordTypeId);
        invoice.GetAttributeValue<string>("sprk_correlationid").Should().Be("corr-1");
        invoice.Attributes.Should().NotContainKey("sprk_document", "an upload has no document (task 092)");
        invoice.GetAttributeValue<Money>("sprk_totalamount").Value.Should().Be(750m);

        // Task 092 (model 4.1, 9.1 step 4): the invoice PDF's row, Not yet servable, under the invoice, Firm-visible for the SPA channel.
        var file = Target(requests[1]);
        file.Id.Should().Be(FileId);
        file.GetAttributeValue<OptionSetValue>(StoredFileSchema.Purpose).Value.Should().Be((int)StoredFilePurpose.InvoicePdf);
        file.GetAttributeValue<OptionSetValue>(StoredFileSchema.Status).Value.Should().Be((int)StoredFileStatus.NotYetServable);
        file.GetAttributeValue<EntityReference>("sprk_invoice").Id.Should().Be(InvoiceId);
        file.GetAttributeValue<bool>(StoredFileSchema.FirmVisible).Should().BeTrue("the firm uploaded it through the SPA");
        file.GetAttributeValue<string>(StoredFileSchema.Sha256).Should().Be(store.StagedBlob!.Sha256);
        file.GetAttributeValue<string>(StoredFileSchema.BlobPath).Should().Be(store.StagedBlob.BlobPath);
        file.GetAttributeValue<string>(StoredFileSchema.Name).Should().Be("INV-100.2.pdf");
        file.GetAttributeValue<EntityReference>("ownerid").Should().Be(new EntityReference("team", TeamId), "owned like the invoice");
        file.GetAttributeValue<EntityReference>("sprk_createdbyperson").Id.Should().Be(Submitter);
        file.Attributes.Keys.Should().NotContain(new[] { StoredFileSchema.SourceDocument, StoredFileSchema.SourceCommunication }, "an upload has no source");

        var line = Target(requests[2]);
        line.GetAttributeValue<EntityReference>("sprk_invoice").Id.Should().Be(InvoiceId);
        line.GetAttributeValue<EntityReference>("sprk_matter").Id.Should().Be(Matter, "D-75: the line's own core lookup");
        line.GetAttributeValue<int>("sprk_linesequence").Should().Be(1);
        line.GetAttributeValue<OptionSetValue>("sprk_costtype").Value.Should().Be(InvoiceSubmissionPersister.CostTypeFee);
        line.GetAttributeValue<OptionSetValue>("sprk_linestatus").Value.Should().Be(InvoiceSubmissionPersister.LineStatusClean,
            "103 Q2: an unflagged line of a coded invoice is Clean, or no invoice could be approved (I-2)");
        line.GetAttributeValue<Money>("sprk_amount").Value.Should().Be(750m);
        line.GetAttributeValue<decimal>("sprk_quantity").Should().Be(1.5m, "a fee line's hours");
        line.GetAttributeValue<string>("sprk_timekeeper").Should().Be("Jane Smith");
        line.GetAttributeValue<EntityReference>("sprk_resolvedtimekeeper").Should().NotBeNull();
        line.GetAttributeValue<Money>("sprk_approvedrate").Value.Should().Be(500m);
        line.GetAttributeValue<decimal>("sprk_codingconfidence").Should().Be(0.95m);
        line.GetAttributeValue<string>("sprk_taskcodeasbilled").Should().Be("L110");
        using (var confidence = JsonDocument.Parse(line.GetAttributeValue<string>("sprk_extractionconfidence")))
        {
            var coding = confidence.RootElement.GetProperty("coding");
            coding.GetProperty("codeSetSource").GetString().Should().Be(nameof(CodeSetSource.FirmCodes), "047/048 review: stored with the line");
            coding.GetProperty("needsReview").GetBoolean().Should().BeFalse();
            confidence.RootElement.GetProperty("fields").GetProperty("Hours").GetProperty("page").GetInt32().Should().Be(1);
        }

        var approval = Target(requests[3]);
        approval.GetAttributeValue<OptionSetValue>("sprk_approvalstatus").Value.Should().Be(InvoiceSubmissionPersister.ApprovalStatusPending);
        approval.GetAttributeValue<EntityReference>("sprk_invoice").Id.Should().Be(InvoiceId);
        approval.GetAttributeValue<EntityReference>("sprk_regardingmatter").Id.Should().Be(Matter);
        approval.Attributes.Keys.Should().NotContain(k => k.Contains("approver"), "approvers are 103's");

        var submission = Target(requests[4]);
        submission.Id.Should().Be(Submission);
        submission.GetAttributeValue<EntityReference>("sprk_invoice").Id.Should().Be(InvoiceId, "the link is the commit marker");
        submission.Attributes.Should().NotContainKey("sprk_processingstatus", "D-130 a: the submission stays Processing inside the transaction");
        submission["sprk_outcomereasoncode"].Should().BeNull();
        result.TerminalStatus.Should().Be(InvoiceSubmissionStatus.Accepted);
        result.TerminalReasonCode.Should().BeNull();
        using (var findings = JsonDocument.Parse(submission.GetAttributeValue<string>("sprk_findingsjson")))
        {
            findings.RootElement.GetProperty("invoiceId").GetString().Should().Be(InvoiceId.ToString("D"));
            findings.RootElement.GetProperty("decision").GetProperty("outcome").GetString().Should().Be("Accepted");
        }

        store.TotalsCalls.Should().Equal(InvoiceId);
        store.FileStatusAtTotals.Should().Equal([StoredFileStatus.Servable], "the flip runs right after the commit, before the totals");
        store.FileStatus.Should().Be(StoredFileStatus.Servable);
    }

    [Fact(DisplayName = "049 C (D-101): AutoRejected creates the invoice Rejected through 014, no approval; the submission is Rejected with the deciding code and the findings")]
    public async Task AutoRejected_InvoiceRejected_FindingsOnTheSubmission_NoApproval()
    {
        var harness = new ProcessorHarness { Rules = [InvoiceSubmissionProcessorTests.InvoiceAgeReject()] };
        harness.Lines = [InvoiceSubmissionProcessorTests.FeeLine(date: new DateOnly(2026, 1, 20))];
        var outcome = await harness.RunAsync();
        outcome.Kind.Should().Be(SubmissionEvaluationKind.AutoRejected);
        var store = new Store();

        var result = await store.Build().PersistAsync(outcome, null);

        result.Status.Should().Be(SubmissionPersistStatus.Committed);
        result.ApprovalId.Should().BeNull();
        var requests = store.Transactions.Should().ContainSingle().Subject;
        requests.Select(Describe).Should().NotContain("Create sprk_invoiceapproval");
        var invoice = Target(requests[0]);
        invoice.GetAttributeValue<OptionSetValue>("statecode").Value.Should().Be(1);
        invoice.GetAttributeValue<OptionSetValue>("statuscode").Value.Should().Be(InvoiceStatusCodes.Rejected);

        var submission = Target(requests[^1]);
        submission.Attributes.Should().NotContainKey("sprk_processingstatus", "D-130 a: Processing until part D's last step");
        submission.GetAttributeValue<string>("sprk_outcomereasoncode").Should().Be(outcome.ReasonCode).And.NotBeNullOrEmpty();
        result.TerminalStatus.Should().Be(InvoiceSubmissionStatus.Rejected);
        result.TerminalReasonCode.Should().Be(outcome.ReasonCode);
        submission.GetAttributeValue<EntityReference>("sprk_invoice").Id.Should().Be(InvoiceId, "the findings and the invoice are linked to each other");
        using var findings = JsonDocument.Parse(submission.GetAttributeValue<string>("sprk_findingsjson"));
        var deciding = findings.RootElement.GetProperty("findings").EnumerateArray().Should().ContainSingle(f => f.GetProperty("rejects").GetBoolean()).Subject;
        deciding.GetProperty("reasonCode").GetString().Should().Be(outcome.ReasonCode);
        deciding.GetProperty("policyVersionId").GetString().Should().NotBeNullOrEmpty();
        deciding.GetProperty("valuesRead").GetArrayLength().Should().BeGreaterThan(0);
        findings.RootElement.GetProperty("invoiceId").GetString().Should().Be(InvoiceId.ToString("D"));
    }

    [Fact(DisplayName = "049 C (D-101): Blocked creates the invoice In Review (held) with its approval; the submission is Rejected + ebilling.submission.blocked")]
    public async Task Blocked_InvoiceInReview_SubmissionRejectedBlocked()
    {
        var harness = new ProcessorHarness { Rules = [InvoiceSubmissionProcessorTests.InvoiceAgeReject()], Channel = InvoiceSubmissionChannel.Internal };
        harness.Lines = [InvoiceSubmissionProcessorTests.FeeLine(date: new DateOnly(2026, 1, 20))];
        var outcome = await harness.RunAsync();
        outcome.Kind.Should().Be(SubmissionEvaluationKind.Blocked);
        var store = new Store();

        var result = await store.Build().PersistAsync(outcome, null);

        result.Status.Should().Be(SubmissionPersistStatus.Committed);
        var requests = store.Transactions.Should().ContainSingle().Subject;
        Target(requests[0]).GetAttributeValue<OptionSetValue>("statuscode").Value.Should().Be(InvoiceStatusCodes.InReview);
        requests.Select(Describe).Should().Contain("Create sprk_invoiceapproval");
        var submission = Target(requests[^1]);
        submission.Attributes.Should().NotContainKey("sprk_processingstatus", "D-130 a");
        submission.GetAttributeValue<string>("sprk_outcomereasoncode").Should().Be(SubmissionReasonCodes.Blocked);
        result.TerminalStatus.Should().Be(InvoiceSubmissionStatus.Rejected, "the held representation: Rejected + blocked at terminal time");
        result.TerminalStatus.Should().Be((InvoiceSubmissionStatus)100000003);
        result.TerminalReasonCode.Should().Be(SubmissionReasonCodes.Blocked);
    }

    [Fact(DisplayName = "049 C (D-126): read but not coded -> invoice In Review, lines uncoded, approval, submission Accepted, hold finding stored")]
    public async Task AcceptedUncoded_InvoiceHeld_LinesUncoded()
    {
        var harness = new ProcessorHarness();
        harness.Coding.Failure = new LineCodingException(LineCodingException.NoCodeSet, "none");
        var outcome = await harness.RunAsync();
        outcome.Kind.Should().Be(SubmissionEvaluationKind.AcceptedUncoded);
        var store = new Store();

        var result = await store.Build().PersistAsync(outcome, null);

        result.Status.Should().Be(SubmissionPersistStatus.Committed);
        var requests = store.Transactions.Should().ContainSingle().Subject;
        Target(requests[0]).GetAttributeValue<OptionSetValue>("statuscode").Value.Should().Be(InvoiceStatusCodes.InReview);
        var line = Target(requests[2]);
        line.Attributes.Should().NotContainKey("sprk_codingconfidence", "the lines are uncoded");
        line.GetAttributeValue<OptionSetValue>("sprk_linestatus").Value.Should().Be(InvoiceSubmissionPersister.LineStatusPending,
            "an uncoded line is still owed its codes: it stays Pending (Processing), not Clean (D-126, D-58)");
        using (var confidence = JsonDocument.Parse(line.GetAttributeValue<string>("sprk_extractionconfidence")))
        {
            confidence.RootElement.GetProperty("coding").GetProperty("status").GetString().Should().Be("NotCoded");
            confidence.RootElement.GetProperty("coding").GetProperty("hold").GetString().Should().Be(SubmissionReasonCodes.CodingNoCodeSetHold);
        }

        requests.Select(Describe).Should().Contain("Create sprk_invoiceapproval");
        var submission = Target(requests[^1]);
        submission.Attributes.Should().NotContainKey("sprk_processingstatus", "D-130 a");
        submission.GetAttributeValue<string>("sprk_outcomereasoncode").Should().Be(SubmissionReasonCodes.CodingNoCodeSetHold, "D-130 b");
        result.TerminalStatus.Should().Be(InvoiceSubmissionStatus.Accepted);
        result.TerminalReasonCode.Should().Be(SubmissionReasonCodes.CodingNoCodeSetHold);
        using var findings = JsonDocument.Parse(submission.GetAttributeValue<string>("sprk_findingsjson"));
        findings.RootElement.GetProperty("pipelineFindings").EnumerateArray()
            .Select(f => f.GetProperty("reasonCode").GetString()).Should().Contain(SubmissionReasonCodes.CodingNoCodeSetHold);
    }

    [Fact(DisplayName = "049 C2 (D-130 1): uncoded + a firm-data reject is persisted Rejected (no approval), keeping the rule finding AND the coding hold finding")]
    public async Task UncodedAutoRejected_InvoiceRejected_BothFindingsStored()
    {
        var harness = new ProcessorHarness { Rules = [InvoiceSubmissionProcessorTests.InvoiceAgeReject()] };
        harness.Lines = [InvoiceSubmissionProcessorTests.FeeLine(date: new DateOnly(2026, 1, 20))];
        harness.Coding.Failure = new LineCodingException(LineCodingException.NoCodeSet, "none");
        var outcome = await harness.RunAsync();
        outcome.Kind.Should().Be(SubmissionEvaluationKind.AutoRejected);
        var store = new Store();

        var result = await store.Build().PersistAsync(outcome, null);

        result.Status.Should().Be(SubmissionPersistStatus.Committed);
        result.ApprovalId.Should().BeNull();
        var requests = store.Transactions.Should().ContainSingle().Subject;
        Target(requests[0]).GetAttributeValue<OptionSetValue>("statuscode").Value.Should().Be(InvoiceStatusCodes.Rejected);
        var line = Target(requests[2]);
        line.Attributes.Should().NotContainKey("sprk_codingconfidence");
        var submission = Target(requests[^1]);
        submission.GetAttributeValue<string>("sprk_outcomereasoncode").Should().Be(outcome.ReasonCode);
        result.TerminalStatus.Should().Be(InvoiceSubmissionStatus.Rejected);
        result.TerminalReasonCode.Should().Be(outcome.ReasonCode);
        using var findings = JsonDocument.Parse(submission.GetAttributeValue<string>("sprk_findingsjson"));
        findings.RootElement.GetProperty("findings").EnumerateArray().Should().ContainSingle(f => f.GetProperty("rejects").GetBoolean());
        findings.RootElement.GetProperty("pipelineFindings").EnumerateArray()
            .Select(f => f.GetProperty("reasonCode").GetString()).Should().Contain(SubmissionReasonCodes.CodingNoCodeSetHold);
        findings.RootElement.GetProperty("codeSet").ValueKind.Should().Be(JsonValueKind.Null);
    }

    // ── D-130 (3): the submitter ──

    [Fact(DisplayName = "049 C2 (D-130 3): the submission's creator person is stamped as sprk_createdbyperson on the invoice, every line and the approval")]
    public async Task Submitter_IsStamped_OnInvoice_Lines_AndApproval()
    {
        var harness = new ProcessorHarness();
        harness.Lines = [InvoiceSubmissionProcessorTests.FeeLine(), InvoiceSubmissionProcessorTests.FeeLine(hours: 2m, amount: 1000m)];
        var outcome = await harness.RunAsync();
        var store = new Store();

        var result = await store.Build().PersistAsync(outcome, null);

        result.Status.Should().Be(SubmissionPersistStatus.Committed);
        var creates = store.Transactions.Single().OfType<CreateRequest>().Select(c => c.Target).ToList();
        creates.Select(c => c.LogicalName).Should().Equal("sprk_invoice", "sprk_storedfile", "sprk_billingevent", "sprk_billingevent", "sprk_invoiceapproval");
        creates.Should().OnlyContain(c => c.GetAttributeValue<EntityReference>("sprk_createdbyperson")!.Id == Submitter
                && c.GetAttributeValue<EntityReference>("sprk_createdbyperson")!.LogicalName == "systemuser",
            "the submitter is the person on every kind of row, the invoice PDF's Stored File included");
        Target(store.Transactions.Single()[^1]).Attributes.Should().NotContainKey("sprk_createdbyperson", "the submission carries its own stamp from intake");
    }

    [Fact(DisplayName = "049 C3 (D-131): a SPA submission with a person and a contact stamps both on the invoice; lines and approval carry the person only")]
    public async Task PersonAndContact_InvoiceCarriesBoth_LinesAndApprovalCarryThePersonOnly()
    {
        var harness = new ProcessorHarness();
        harness.Lines = [InvoiceSubmissionProcessorTests.FeeLine(), InvoiceSubmissionProcessorTests.FeeLine(hours: 2m, amount: 1000m)];
        var outcome = await harness.RunAsync();
        var store = new Store();
        store.Submission["sprk_submitter"] = new EntityReference("contact", SubmitterContact);

        var result = await store.Build().PersistAsync(outcome, null);

        result.Status.Should().Be(SubmissionPersistStatus.Committed);
        var creates = store.Transactions.Single().OfType<CreateRequest>().Select(c => c.Target).ToList();
        creates.Select(c => c.LogicalName).Should().Equal("sprk_invoice", "sprk_storedfile", "sprk_billingevent", "sprk_billingevent", "sprk_invoiceapproval");
        var invoice = creates[0];
        invoice.GetAttributeValue<EntityReference>("sprk_createdbyperson")!.Id.Should().Be(Submitter);
        var submittedBy = invoice.GetAttributeValue<EntityReference>("sprk_submittedby")!;
        submittedBy.LogicalName.Should().Be("contact");
        submittedBy.Id.Should().Be(SubmitterContact);
        creates.Should().OnlyContain(c => c.GetAttributeValue<EntityReference>("sprk_createdbyperson")!.Id == Submitter);
        creates.Skip(1).Should().OnlyContain(c => !c.Attributes.ContainsKey("sprk_submittedby"), "lines and the approval have no such column");
        store.SubmissionReadColumns.Should().OnlyContain(columns => columns.Contains("sprk_submitter"), "the re-read must ask for the contact");
    }

    [Fact(DisplayName = "049 C3 (D-131): a SPA submission with a contact and no linked user commits without sprk_createdbyperson and warns once")]
    public async Task ContactOnly_CommitsWithoutCreatorPerson_AndWarnsOnce()
    {
        var harness = new ProcessorHarness();
        harness.Lines = [InvoiceSubmissionProcessorTests.FeeLine(), InvoiceSubmissionProcessorTests.FeeLine(hours: 2m, amount: 1000m)];
        var outcome = await harness.RunAsync();
        var logger = new CapturingLogger();
        var store = new Store { Logger = logger };
        store.Submission.Attributes.Remove("sprk_createdbyperson");
        store.Submission["sprk_submitter"] = new EntityReference("contact", SubmitterContact);

        var result = await store.Build().PersistAsync(outcome, null);

        result.Status.Should().Be(SubmissionPersistStatus.Committed);
        var creates = store.Transactions.Single().OfType<CreateRequest>().Select(c => c.Target).ToList();
        creates.Select(c => c.LogicalName).Should().Equal("sprk_invoice", "sprk_storedfile", "sprk_billingevent", "sprk_billingevent", "sprk_invoiceapproval");
        creates.Should().OnlyContain(c => !c.Attributes.ContainsKey("sprk_createdbyperson"), "an unknown person refuses nothing; the row records nobody (K6 for the Stored File)");
        creates[0].GetAttributeValue<EntityReference>("sprk_submittedby")!.Id.Should().Be(SubmitterContact);
        var warnings = logger.Entries.Where(e => e.Level == LogLevel.Warning).ToList();
        warnings.Should().ContainSingle();
        warnings[0].Message.Should().Contain("sprk_createdbyperson").And.Contain(Submission.ToString())
            .And.NotContain(SubmitterContact.ToString(), "no personal data in a log (ADR-015)");
    }

    [Fact(DisplayName = "049 C3 (D-131): an internal submission (person, no contact) stamps the person and no sprk_submittedby")]
    public async Task PersonOnly_NoSubmittedBy()
    {
        var outcome = await new ProcessorHarness { Channel = InvoiceSubmissionChannel.Internal }.RunAsync();
        var logger = new CapturingLogger();
        var store = new Store { Logger = logger };
        store.Submission["sprk_channel"] = new OptionSetValue((int)InvoiceSubmissionChannel.Internal);

        var result = await store.Build().PersistAsync(outcome, null);

        result.Status.Should().Be(SubmissionPersistStatus.Committed);
        var creates = store.Transactions.Single().OfType<CreateRequest>().Select(c => c.Target).ToList();
        creates.Should().OnlyContain(c => c.GetAttributeValue<EntityReference>("sprk_createdbyperson")!.Id == Submitter);
        creates.Should().OnlyContain(c => !c.Attributes.ContainsKey("sprk_submittedby"));
        logger.Entries.Should().NotContain(e => e.Level == LogLevel.Warning);
    }

    [Fact(DisplayName = "049 C2 (D-130 3): a submission that records no submitter is refused before any write (fails closed)")]
    public async Task NoSubmitter_Refuses_BeforeAnyWrite()
    {
        var outcome = await new ProcessorHarness().RunAsync();
        var store = new Store();
        store.Submission.Attributes.Remove("sprk_createdbyperson");

        var result = await store.Build().PersistAsync(outcome, null);

        result.Status.Should().Be(SubmissionPersistStatus.Refused);
        result.ReasonCode.Should().Be(InvoiceSubmissionPersister.SubmitterMissingCode).And.Be("ebilling.submission.submitter_missing");
        result.InvoiceId.Should().BeNull();
        result.TerminalStatus.Should().BeNull();
        store.Transactions.Should().BeEmpty();
        store.OwnerContexts.Should().BeEmpty();
        store.TotalsCalls.Should().BeEmpty();
    }

    // ── D-130 (a): Processing until part D ──

    [Fact(DisplayName = "049 C2 (D-130 a): a resumed submission exposes the same terminal status and reason code, and writes nothing")]
    public async Task Resumed_ExposesTheTerminalStatus()
    {
        var harness = new ProcessorHarness { Rules = [InvoiceSubmissionProcessorTests.InvoiceAgeReject()], Channel = InvoiceSubmissionChannel.Internal };
        harness.Lines = [InvoiceSubmissionProcessorTests.FeeLine(date: new DateOnly(2026, 1, 20))];
        var outcome = await harness.RunAsync();
        var store = new Store();
        store.Submission["sprk_invoice"] = new EntityReference("sprk_invoice", Guid.NewGuid());

        var result = await store.Build().PersistAsync(outcome, null);

        result.Status.Should().Be(SubmissionPersistStatus.Resumed);
        result.TerminalStatus.Should().Be(InvoiceSubmissionStatus.Rejected);
        result.TerminalReasonCode.Should().Be(SubmissionReasonCodes.Blocked);
        store.Transactions.Should().BeEmpty();
    }

    [Fact(DisplayName = "049 C2 (D-130 a): the committed transaction leaves the submission Processing")]
    public async Task Transaction_LeavesTheSubmissionProcessing()
    {
        var outcome = await new ProcessorHarness().RunAsync();
        var store = new Store();

        await store.Build().PersistAsync(outcome, null);

        store.Submission.GetAttributeValue<OptionSetValue>("sprk_processingstatus").Value.Should().Be((int)InvoiceSubmissionStatus.Processing);
        store.Submission.GetAttributeValue<EntityReference>("sprk_invoice").Id.Should().Be(InvoiceId);
    }

    // ── approval record number ──

    [Fact(DisplayName = "049 C2: the approval's regarding record number is cut to its Text(100) column; a short one is untouched")]
    public async Task ApprovalRecordNumber_IsTrimmedTo100()
    {
        var outcome = await new ProcessorHarness().RunAsync();
        var longNumber = new string('N', 150);
        var store = new Store { MatterNumber = longNumber };

        await store.Build().PersistAsync(outcome, null);

        var approval = Target(store.Transactions.Single().Single(r => Describe(r) == "Create sprk_invoiceapproval"));
        approval.GetAttributeValue<string>("sprk_regardingrecordnumber").Should().Be(new string('N', 100));

        var shortStore = new Store();
        await shortStore.Build().PersistAsync(outcome, null);
        Target(shortStore.Transactions.Single().Single(r => Describe(r) == "Create sprk_invoiceapproval"))
            .GetAttributeValue<string>("sprk_regardingrecordnumber").Should().Be("M-1");
    }

    // ── line rows ──

    [Fact(DisplayName = "049 C (D-121): a credit line keeps its negative amount and hours")]
    public async Task CreditLine_IsStoredNegative()
    {
        var harness = new ProcessorHarness();
        harness.Lines = [InvoiceSubmissionProcessorTests.FeeLine(), InvoiceSubmissionProcessorTests.FeeLine(hours: -1m, amount: -500m)];
        var outcome = await harness.RunAsync();
        var store = new Store();

        await store.Build().PersistAsync(outcome, null);

        var credit = Target(store.Transactions.Single()[3]);
        credit.GetAttributeValue<int>("sprk_linesequence").Should().Be(2);
        credit.GetAttributeValue<Money>("sprk_amount").Value.Should().Be(-500m);
        credit.GetAttributeValue<decimal>("sprk_quantity").Should().Be(-1m);
        Target(store.Transactions.Single()[0]).GetAttributeValue<Money>("sprk_totalamount").Value.Should().Be(250m, "the billed total is signed");
    }

    [Fact(DisplayName = "049 C: a line with a finding is Flagged")]
    public async Task LineWithAFinding_IsFlagged()
    {
        var harness = new ProcessorHarness { Rules = [Version("BILL-AI", RuleType.AiObservation)] };
        harness.Coding.Observations = [new InvoiceLineObservation { Type = InvoiceLineObservationType.BlockBilling, Confidence = 0.99m, QuotedText = "x" }];
        var outcome = await harness.RunAsync();
        outcome.Evaluation!.Findings.Should().Contain(f => f.Subject.Kind == BillingSubjectKind.Line && f.Subject.LineIndex == 0);
        var store = new Store();

        await store.Build().PersistAsync(outcome, null);

        Target(store.Transactions.Single()[2]).GetAttributeValue<OptionSetValue>("sprk_linestatus").Value
            .Should().Be(InvoiceSubmissionPersister.LineStatusFlagged);
    }

    [Theory(DisplayName = "103 Q2: the initial line status - Flagged beats everything; an unflagged line is Clean when the invoice was coded, Pending when it was not")]
    [InlineData(true, true, InvoiceSubmissionPersister.LineStatusFlagged)]
    [InlineData(true, false, InvoiceSubmissionPersister.LineStatusFlagged)]
    [InlineData(false, true, InvoiceSubmissionPersister.LineStatusClean)]
    [InlineData(false, false, InvoiceSubmissionPersister.LineStatusPending)]
    public void LineStatusFor_FlaggedThenCoded(bool flagged, bool coded, int expected) =>
        InvoiceSubmissionPersister.LineStatusFor(flagged, coded).Should().Be(expected);

    [Fact(DisplayName = "103 Q2 END TO END: a line the real persister wrote Clean is approvable through InvoiceApprovalService; the same line Pending is refused (I-2)")]
    public async Task PersistedCleanLine_CanBeApproved_EndToEnd()
    {
        var outcome = await new ProcessorHarness().RunAsync();
        var store = new Store();
        await store.Build().PersistAsync(outcome, null);
        var persisted = Target(store.Transactions.Single()[2]);
        persisted.GetAttributeValue<OptionSetValue>("sprk_linestatus").Value.Should().Be(InvoiceSubmissionPersister.LineStatusClean);

        // The persister's own line row, as written, in the approval's in-memory Dataverse (only its parent and core are re-pointed at the world).
        ApprovalWorld WorldWith(Entity line)
        {
            // Task 165b: the world's invoice is the persister's own (its submission's), so the line is that submission's intake line.
            InvoiceLineOrigin.IsIntakeLineOf(line, Submission).Should().BeTrue("the persister wrote the line for its own submission");
            var world = new ApprovalWorld("sprk_matter", ownSubmissionId: Submission);
            var row = new Entity(line.LogicalName, line.Id);
            foreach (var attribute in line.Attributes)
            {
                row[attribute.Key] = attribute.Value;
            }

            row["sprk_invoice"] = new EntityReference("sprk_invoice", world.InvoiceId);
            row["sprk_matter"] = new EntityReference("sprk_matter", world.CoreId);
            row["versionnumber"] = 101L;
            world.Put(row);
            world.StoreTotalsFromLines(); // Task 165b-2: as the totals service does after the persister writes the lines
            world.H.Rows[("sprk_billingevent", row.Id)] = new Entity("sprk_billingevent", row.Id)
            {
                ["sprk_matter"] = new EntityReference("sprk_matter", world.CoreId),
                ["sprk_invoice"] = new EntityReference("sprk_invoice", world.InvoiceId),
            };
            return world;
        }

        var approvable = WorldWith(persisted);
        var approved = await approvable.ApproveAs(ApprovalWorld.AliceUser);
        approved.Outcome.Should().Be(ApprovalOutcome.Approved, "the Clean line is accepted in bulk (D-72) and the invoice is approved");
        approvable.InvoiceStatus.Should().Be(InvoiceStatusCodes.Approved);

        // The control that makes the assertion able to fail: the same row as the persister used to write it.
        var oldBehaviour = new Entity(persisted.LogicalName, persisted.Id);
        foreach (var attribute in persisted.Attributes)
        {
            oldBehaviour[attribute.Key] = attribute.Value;
        }

        oldBehaviour["sprk_linestatus"] = new OptionSetValue(InvoiceSubmissionPersister.LineStatusPending);
        var refused = await WorldWith(oldBehaviour).ApproveAs(ApprovalWorld.AliceUser);
        refused.Outcome.Should().NotBe(ApprovalOutcome.Approved, "a Pending line keeps the invoice from being approved");
    }

    // ── EB-D-175 / EB-D-176: a line the AI did not check, and a line with no description, are Flagged ──

    /// <summary>Persists a one-line invoice with the given narrative and coding outcome; returns the stored line and the stored findings JSON.</summary>
    private static async Task<(Entity Line, JsonDocument Findings)> PersistOneLineAsync(
        string? narrative, bool notReturned, bool coded = true, (Guid Task, Guid Activity)? codeRows = null)
    {
        var harness = new ProcessorHarness
        {
            Lines = [InvoiceSubmissionProcessorTests.FeeLine() with { Narrative = InvoiceSubmissionProcessorTests.F<string?>(narrative) }],
        };
        harness.Coding.CodeRows = codeRows;
        if (notReturned)
        {
            harness.Coding.NotReturnedKeys = new HashSet<string> { "0" };
        }

        if (!coded)
        {
            harness.Coding.Failure = new LineCodingException(LineCodingException.NoCodeSet, "none");
        }

        var outcome = await harness.RunAsync();
        var store = new Store();
        await store.Build().PersistAsync(outcome, null);
        var requests = store.Transactions.Single();
        return (Target(requests[2]), JsonDocument.Parse(Target(requests[^1]).GetAttributeValue<string>("sprk_findingsjson")));
    }

    // ── ISS-051: the resolved codes reach the line's code lookups ──

    private static readonly (Guid Task, Guid Activity) CodeRows =
        (Guid.Parse("05100000-0000-4000-8000-00000000a110"), Guid.Parse("05100000-0000-4000-8000-00000000a103"));

    [Fact(DisplayName = "ISS-051: a coded line is persisted with its task and activity code lookups (the resolved codes' rows) and the rows in its coding JSON; no expense code, no expense lookup")]
    public async Task ACodedLine_PersistsItsCodeLookups()
    {
        var (line, findings) = await PersistOneLineAsync("Drafted the motion.", notReturned: false, codeRows: CodeRows);
        findings.Dispose();

        line.GetAttributeValue<EntityReference>(InvoiceSubmissionPersister.LineTaskCode).Should().BeEquivalentTo(
            new EntityReference("sprk_billingcode", CodeRows.Task), "the AP export and the invoice index read the lookup");
        line.GetAttributeValue<EntityReference>(InvoiceSubmissionPersister.LineActivityCode).Should().BeEquivalentTo(new EntityReference("sprk_billingcode", CodeRows.Activity));
        line.Contains(InvoiceSubmissionPersister.LineExpenseCode).Should().BeFalse("the line has no expense code");
        line.GetAttributeValue<string>("sprk_taskcodeasbilled").Should().Be("L110", "the firm's as-billed text is kept next to the lookup");

        var coding = JsonDocument.Parse(line.GetAttributeValue<string>(InvoiceSubmissionPersister.LineExtractionConfidence)).RootElement.GetProperty("coding");
        coding.GetProperty("task").GetProperty("code").GetString().Should().Be("L110");
        coding.GetProperty("task").GetProperty(InvoiceSubmissionPersister.CodeIdMember).GetString().Should().Be(CodeRows.Task.ToString("D"),
            "the re-run after Set firm rebuilds the lookup from the stored coding");
        coding.GetProperty("expense").TryGetProperty(InvoiceSubmissionPersister.CodeIdMember, out _).Should().BeFalse();
    }

    [Fact(DisplayName = "ISS-051 / FR-22: an uncoded invoice's line, a line the Action did not return and a line with no description store no code lookup")]
    public async Task AnUncodedOrUnreturnedLine_StoresNoCodeLookup()
    {
        foreach (var (narrative, notReturned, coded) in new[] { ("Drafted the motion.", false, false), ("Drafted the motion.", true, true), ("  ", false, true) })
        {
            var (line, findings) = await PersistOneLineAsync(narrative, notReturned, coded, codeRows: CodeRows);
            findings.Dispose();
            line.Contains(InvoiceSubmissionPersister.LineTaskCode).Should().BeFalse("no resolved code, so no lookup");
            line.Contains(InvoiceSubmissionPersister.LineActivityCode).Should().BeFalse();
            line.Contains(InvoiceSubmissionPersister.LineExpenseCode).Should().BeFalse();
        }
    }

    [Fact(DisplayName = "ISS-051: CodeLookupsFor - a code with its row sets it; no code (or no coding) clears it; a code stored before ISS-051 with no row leaves it out")]
    public void CodeLookupsFor_Cases()
    {
        static LineCodingResult Coding(LineCodeValue task) => new()
        {
            LineKey = "0",
            Status = LineCodingStatus.Coded,
            Task = task,
            Activity = new LineCodeValue(null, "A101", false),
            Expense = new LineCodeValue(null, null, false),
            Confidence = 0.9m,
            Observations = [],
            RefusedCodes = [],
            CodeSetId = Guid.Empty,
            CodeSetName = "x",
            CodeSetSource = CodeSetSource.FirmCodes,
        };

        InvoiceSubmissionPersister.CodeLookupsFor(Coding(new LineCodeValue("L110", null, false, CodeRows.Task))).Should().BeEquivalentTo(new (string, EntityReference?)[]
        {
            ("sprk_taskcode", new EntityReference("sprk_billingcode", CodeRows.Task)), ("sprk_activitycode", null), ("sprk_expensecode", null),
        });
        InvoiceSubmissionPersister.CodeLookupsFor(Coding(new LineCodeValue("L110", null, false))).Select(l => l.Column)
            .Should().Equal(["sprk_activitycode", "sprk_expensecode"], "a stored code with no recorded row is left as it is, never cleared or guessed");
        InvoiceSubmissionPersister.CodeLookupsFor(null).Should().OnlyContain(l => l.Value == null).And.HaveCount(3);
    }

    [Fact(DisplayName = "EB-D-175: a line the coding Action did not return is Flagged, with the coding.not_returned finding; the firm's codes are kept")]
    public async Task ANotReturnedLine_IsFlagged_WithItsFinding()
    {
        var (line, findings) = await PersistOneLineAsync("Drafted the motion.", notReturned: true);
        using (findings)
        {
            line.GetAttributeValue<OptionSetValue>("sprk_linestatus").Value.Should().Be(InvoiceSubmissionPersister.LineStatusFlagged);
            line.GetAttributeValue<string>("sprk_taskcodeasbilled").Should().Be("L110", "the firm's codes are kept");
            var stored = findings.RootElement.GetProperty(InvoiceSubmissionPersister.LineFindingsMember).EnumerateArray().Single();
            stored.GetProperty("line").GetInt32().Should().Be(0);
            stored.GetProperty("code").GetString().Should().Be("coding.not_returned");
            stored.GetProperty("message").GetString().Should().Be("The line was not checked by the AI.");
        }
    }

    [Fact(DisplayName = "EB-D-176: a line with a blank narrative on a coded invoice (NoNarrative) is Flagged, with the line.no_description finding")]
    public async Task ABlankNarrativeLine_OfACodedInvoice_IsFlagged_WithItsFinding()
    {
        var (line, findings) = await PersistOneLineAsync("   ", notReturned: false);
        using (findings)
        {
            line.GetAttributeValue<OptionSetValue>("sprk_linestatus").Value.Should().Be(InvoiceSubmissionPersister.LineStatusFlagged);
            line.GetAttributeValue<string>("sprk_taskcodeasbilled").Should().Be("L110", "the firm's codes are kept");
            var stored = findings.RootElement.GetProperty(InvoiceSubmissionPersister.LineFindingsMember).EnumerateArray().Single();
            stored.GetProperty("code").GetString().Should().Be("line.no_description");
            stored.GetProperty("message").GetString().Should().Be("The line has no description.");
            JsonDocument.Parse(line.GetAttributeValue<string>("sprk_extractionconfidence")).RootElement
                .GetProperty("coding").GetProperty("status").GetString().Should().Be("NoNarrative");
        }
    }

    [Fact(DisplayName = "EB-D-176: a line with a blank narrative on an UNCODED invoice is Flagged too, with the line.no_description finding")]
    public async Task ABlankNarrativeLine_OfAnUncodedInvoice_IsFlagged_WithItsFinding()
    {
        var (line, findings) = await PersistOneLineAsync(null, notReturned: false, coded: false);
        using (findings)
        {
            line.GetAttributeValue<OptionSetValue>("sprk_linestatus").Value.Should().Be(InvoiceSubmissionPersister.LineStatusFlagged);
            findings.RootElement.GetProperty(InvoiceSubmissionPersister.LineFindingsMember).EnumerateArray().Single()
                .GetProperty("code").GetString().Should().Be("line.no_description");
        }
    }

    [Fact(DisplayName = "EB-D-175/176 unchanged: a described, returned line is Clean with no line finding; an uncoded invoice's described line stays Pending")]
    public async Task ADescribedReturnedLine_IsStillClean_AndAnUncodedDescribedLine_StillPending()
    {
        var (clean, cleanFindings) = await PersistOneLineAsync("Drafted the motion.", notReturned: false);
        using (cleanFindings)
        {
            clean.GetAttributeValue<OptionSetValue>("sprk_linestatus").Value.Should().Be(InvoiceSubmissionPersister.LineStatusClean);
            cleanFindings.RootElement.GetProperty(InvoiceSubmissionPersister.LineFindingsMember).GetArrayLength().Should().Be(0);
        }

        var (pending, pendingFindings) = await PersistOneLineAsync("Drafted the motion.", notReturned: false, coded: false);
        using (pendingFindings)
        {
            pending.GetAttributeValue<OptionSetValue>("sprk_linestatus").Value.Should().Be(InvoiceSubmissionPersister.LineStatusPending, "D-126: unchanged");
            pendingFindings.RootElement.GetProperty(InvoiceSubmissionPersister.LineFindingsMember).GetArrayLength().Should().Be(0);
        }
    }

    [Theory(DisplayName = "EB-D-175/176: the finding code of a line - a blank narrative, or a NoNarrative result, is no_description; a NotReturned result is not_returned; else none")]
    [InlineData(null, LineCodingStatus.Coded, "line.no_description")]
    [InlineData("  ", LineCodingStatus.NotReturned, "line.no_description")]
    [InlineData("x", LineCodingStatus.NoNarrative, "line.no_description")]
    [InlineData("x", LineCodingStatus.NotReturned, "coding.not_returned")]
    [InlineData("x", LineCodingStatus.Coded, null)]
    public void LineFindingCodeFor_Cases(string? narrative, LineCodingStatus status, string? expected) =>
        InvoiceSubmissionPersister.LineFindingCodeFor(narrative, new LineCodingResult
        {
            LineKey = "0",
            Status = status,
            Task = new LineCodeValue(null, null, false),
            Activity = new LineCodeValue(null, null, false),
            Expense = new LineCodeValue(null, null, false),
            Confidence = 0m,
            Observations = [],
            RefusedCodes = [],
            CodeSetId = Guid.Empty,
            CodeSetName = "x",
            CodeSetSource = CodeSetSource.FirmCodes,
        }).Should().Be(expected);

    [Fact(DisplayName = "EB-D-175/176 END TO END: a persisted NotReturned line is Flagged and blocks approval; the reviewer accepts it through InvoiceLineDecisionService; the invoice is then approved")]
    public async Task AFlaggedNotReturnedLine_IsDecidableThenApprovable_EndToEnd()
    {
        var (persisted, findings) = await PersistOneLineAsync("Drafted the motion.", notReturned: true);
        findings.Dispose();
        persisted.GetAttributeValue<OptionSetValue>("sprk_linestatus").Value.Should().Be(InvoiceSubmissionPersister.LineStatusFlagged);

        // The persister's own line row, as written, in the approval's in-memory Dataverse (only its parent and core are re-pointed at the world).
        static ApprovalWorld WorldWith(Entity line)
        {
            // Task 165b: the world's invoice is the persister's own (its submission's), so the line is that submission's intake line.
            InvoiceLineOrigin.IsIntakeLineOf(line, Submission).Should().BeTrue("the persister wrote the line for its own submission");
            var world = new ApprovalWorld("sprk_matter", ownSubmissionId: Submission);
            var row = new Entity(line.LogicalName, line.Id);
            foreach (var attribute in line.Attributes)
            {
                row[attribute.Key] = attribute.Value;
            }

            row["sprk_invoice"] = new EntityReference("sprk_invoice", world.InvoiceId);
            row["sprk_matter"] = new EntityReference("sprk_matter", world.CoreId);
            row["versionnumber"] = 101L;
            world.Put(row);
            world.StoreTotalsFromLines(); // Task 165b-2: as the totals service does after the persister writes the lines
            world.H.Rows[("sprk_billingevent", row.Id)] = new Entity("sprk_billingevent", row.Id)
            {
                ["sprk_matter"] = new EntityReference("sprk_matter", world.CoreId),
                ["sprk_invoice"] = new EntityReference("sprk_invoice", world.InvoiceId),
            };
            return world;
        }

        var blocked = await WorldWith(persisted).ApproveAs(ApprovalWorld.AliceUser);
        blocked.Outcome.Should().NotBe(ApprovalOutcome.Approved, "a Flagged line must be decided before the invoice is approved (I-2)");

        var (decision, decided, records) = await InvoiceLineDecisionServiceTests.AcceptPersistedLineAsync(persisted, billedTotal: 750m);
        decision.Should().Be(LineDecisionStatus.Applied, "the existing decision path needs only a non-Pending status: no Signal, no finding entry");
        decided.GetAttributeValue<OptionSetValue>("sprk_linestatus").Value.Should().Be((int)InvoiceLineStatus.Accepted);

        var approvable = WorldWith(decided);
        approvable.H.Created.AddRange(records);
        var approved = await approvable.ApproveAs(ApprovalWorld.AliceUser);
        approved.Outcome.Should().Be(ApprovalOutcome.Approved, $"{approved.Code} {approved.Detail}");
        approvable.InvoiceStatus.Should().Be(InvoiceStatusCodes.Approved);
    }

    // ── EB-D-170: AI provenance ──

    [Fact(DisplayName = "EB-D-170: each line stores the analyzer id, API version, Action code and version; the submission stores the pair and the header as read")]
    public async Task Provenance_IsStored_OnTheLine_AndOnTheSubmission()
    {
        var outcome = await new ProcessorHarness().RunAsync();
        var store = new Store();

        await store.Build().PersistAsync(outcome, null);

        var requests = store.Transactions.Single();
        var line = ExtractionProvenance.ParseLine(Target(requests[2]).GetAttributeValue<string>("sprk_extractionconfidence"));
        line.Should().NotBeNull("a line written now carries its provenance");
        line!.AnalyzerId.Should().Be(outcome.Read!.AnalyzerId);
        line.ApiVersion.Should().Be(outcome.Read.ApiVersion);
        line.ActionCode.Should().Be(LineCodingService.ActionCode);
        line.ActionVersion.Should().Be(LineCodingService.ActionVersion);
        line.HasExtraction.Should().BeTrue();

        var submission = ExtractionProvenance.ParseSubmission(Target(requests[^1]).GetAttributeValue<string>("sprk_findingsjson"));
        submission.Should().NotBeNull("the header's provenance home is the submission's stored findings");
        submission!.AnalyzerId.Should().Be(outcome.Read.AnalyzerId);
        submission.ApiVersion.Should().Be(outcome.Read.ApiVersion);
        submission.ActionVersion.Should().Be(LineCodingService.ActionVersion);
        submission.Header.Keys.Should().BeEquivalentTo(ExtractionProvenance.HeaderFieldNames, "every correctable header field is recorded as read");
        var header = outcome.Read.Header;
        submission.Header["FirmInvoiceNumber"].Value.Should().Be(header.FirmInvoiceNumber.Value);
        submission.Header["FirmInvoiceNumber"].Confidence.Should().Be(header.FirmInvoiceNumber.Confidence);
        submission.Header["TotalDue"].Value.Should().Be(ExtractionProvenance.Text(header.TotalDue.Value));
        submission.Header["InvoiceDate"].Value.Should().Be(ExtractionProvenance.Text(header.InvoiceDate.Value));
        submission.Header["Currency"].Combined.Should().Be(outcome.Resolution!.HeaderFields["Currency"].Combined, "046's combined confidence is stored with it");
    }

    [Fact(DisplayName = "EB-D-170: a line that was not coded stores no Action pair (only the analyzer pair)")]
    public async Task Provenance_UncodedLine_HasNoActionPair()
    {
        var harness = new ProcessorHarness();
        harness.Coding.Failure = new LineCodingException(LineCodingException.NoCodeSet, "none");
        var outcome = await harness.RunAsync();
        var store = new Store();

        await store.Build().PersistAsync(outcome, null);

        var requests = store.Transactions.Single();
        var line = ExtractionProvenance.ParseLine(Target(requests[2]).GetAttributeValue<string>("sprk_extractionconfidence"));
        line!.HasExtraction.Should().BeTrue();
        line.ActionCode.Should().BeNull("no AI code exists to attribute");
        line.ActionVersion.Should().BeNull();
        ExtractionProvenance.ParseSubmission(Target(requests[^1]).GetAttributeValue<string>("sprk_findingsjson"))!.ActionCode.Should().BeNull();
    }

    [Theory(DisplayName = "EB-D-170: a line or submission stored before the change (no provenance member) parses to null, never to blanks")]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("{}")]
    [InlineData("{\"fields\":{},\"coding\":{}}")]
    [InlineData("not json")]
    [InlineData("{\"provenance\":\"x\"}")]
    public void Provenance_LegacyOrDamagedJson_IsNull(string? json)
    {
        ExtractionProvenance.ParseLine(json).Should().BeNull();
        ExtractionProvenance.ParseSubmission(json).Should().BeNull();
    }

    // ── owner ──

    [Fact(DisplayName = "049 C (uac-r2, 194b R3b-2): the invoice's owner is asked through ForRow over its core record and applied to every invoice-family row; the Stored File asks its own question")]
    public async Task Owner_IsResolvedFromTheCoreRecord_OnEveryRow()
    {
        var outcome = await new ProcessorHarness().RunAsync();
        var store = new Store();

        await store.Build().PersistAsync(outcome, null);

        store.OwnerContexts.Should().HaveCount(2, "one question for the invoice family, one for its Stored File (EB-D-168a)");
        var invoiceAsk = store.OwnerContexts[0];
        invoiceAsk.ChildEntityLogicalName.Should().Be("sprk_invoice", "the question is built for the invoice's table (ForRow)");
        invoiceAsk.Parents.Should().Equal(new RecordOwnershipParent("sprk_matter", Matter));
        var fileAsk = store.OwnerContexts[1];
        fileAsk.ChildEntityLogicalName.Should().Be(StoredFileSchema.Entity, "a hard-deny row's question names its table");
        fileAsk.Parents.Should().Equal(new RecordOwnershipParent("sprk_matter", Matter));
        foreach (var create in store.Transactions.Single().OfType<CreateRequest>())
        {
            create.Target.GetAttributeValue<EntityReference>("ownerid").Should().Be(new EntityReference("team", TeamId), create.Target.LogicalName);
        }
    }

    // ── EB-D-168 / EB-D-168a: the Stored File is a hard-deny row, owned apart from the invoice ──

    private static Sprk.Bff.Api.Tests.TestInfrastructure.OwnershipDirectory MatterIn(Guid businessUnit, Guid team, bool secure = false) =>
        Sprk.Bff.Api.Tests.TestInfrastructure.OwnershipDirectory.Standard()
            .WithRecord("sprk_matter", Matter, businessUnit, isSecure: secure, owningTeam: team);

    private static Entity CreatedOf(Store store, string table) =>
        store.Transactions.Single().OfType<CreateRequest>().Select(c => c.Target).Single(t => t.LogicalName == table);

    [Fact(DisplayName = "EB-D-168a: an ordinary invoice's Stored File is owned by the restricted-content owner team; the invoice keeps its business unit's team")]
    public async Task StoredFile_OfAnOrdinaryInvoice_IsOwnedByTheRestrictedContentTeam_TheInvoiceByItsBusinessUnitsTeam()
    {
        var D = Sprk.Bff.Api.Tests.TestInfrastructure.OwnershipDirectory.CustomerChildBu;
        var directory = MatterIn(D, Sprk.Bff.Api.Tests.TestInfrastructure.OwnershipDirectory.CustomerChildTeam);
        var outcome = await new ProcessorHarness().RunAsync();
        var store = new Store { Ownership = directory };

        await store.Build().PersistAsync(outcome, null);

        CreatedOf(store, StoredFileSchema.Entity).GetAttributeValue<EntityReference>("ownerid").Id
            .Should().Be(Sprk.Bff.Api.Tests.TestInfrastructure.OwnershipDirectory.RestrictedContentTeam);
        var invoiceOwner = CreatedOf(store, "sprk_invoice").GetAttributeValue<EntityReference>("ownerid").Id;
        invoiceOwner.Should().Be(Sprk.Bff.Api.Tests.TestInfrastructure.OwnershipDirectory.CustomerChildTeam, "the invoice keeps its own team (EB-D-168)");
        directory.IsTeamOfTheSecureRecordBusinessUnit(invoiceOwner).Should().BeFalse();
    }

    [Fact(DisplayName = "EB-D-168a: a Secure invoice's Stored File is owned by the Secure Record business unit's team, like its invoice")]
    public async Task StoredFile_OfASecureInvoice_IsOwnedInTheSecureRecordBusinessUnit()
    {
        var directory = MatterIn(
            Sprk.Bff.Api.Tests.TestInfrastructure.OwnershipDirectory.SecureBu,
            Sprk.Bff.Api.Tests.TestInfrastructure.OwnershipDirectory.SecureNamedTeam, secure: true);
        var outcome = await new ProcessorHarness().RunAsync();
        var store = new Store { Ownership = directory };

        await store.Build().PersistAsync(outcome, null);

        var fileOwner = CreatedOf(store, StoredFileSchema.Entity).GetAttributeValue<EntityReference>("ownerid").Id;
        directory.IsTeamOfTheSecureRecordBusinessUnit(fileOwner).Should().BeTrue("a Secure row goes to the Secure Record owner team");
        fileOwner.Should().NotBe(Sprk.Bff.Api.Tests.TestInfrastructure.OwnershipDirectory.RestrictedContentTeam);
        directory.IsTeamOfTheSecureRecordBusinessUnit(CreatedOf(store, "sprk_invoice").GetAttributeValue<EntityReference>("ownerid").Id)
            .Should().BeTrue();
    }

    [Theory(DisplayName = "uac-r2 Q1 parity: the persisted invoice and its Stored File agree - an ordinary core gives the invoice its unit's team and the file the restricted-content team (neither Secure), a Secure core gives both the Secure team")]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StoredFile_AndItsInvoice_AgreeOnSecureOrNot(bool secureCore)
    {
        var directory = secureCore
            ? MatterIn(Sprk.Bff.Api.Tests.TestInfrastructure.OwnershipDirectory.SecureBu,
                Sprk.Bff.Api.Tests.TestInfrastructure.OwnershipDirectory.SecureNamedTeam, secure: true)
            : MatterIn(Sprk.Bff.Api.Tests.TestInfrastructure.OwnershipDirectory.CustomerChildBu,
                Sprk.Bff.Api.Tests.TestInfrastructure.OwnershipDirectory.CustomerChildTeam);
        var outcome = await new ProcessorHarness().RunAsync();
        var store = new Store { Ownership = directory };

        await store.Build().PersistAsync(outcome, null);

        var file = CreatedOf(store, StoredFileSchema.Entity);
        var fileOwner = file.GetAttributeValue<EntityReference>("ownerid").Id;
        var invoiceOwner = CreatedOf(store, "sprk_invoice").GetAttributeValue<EntityReference>("ownerid").Id;
        directory.IsTeamOfTheSecureRecordBusinessUnit(fileOwner).Should().Be(secureCore);
        directory.IsTeamOfTheSecureRecordBusinessUnit(invoiceOwner).Should().Be(secureCore, "the file and its invoice are classified alike");
        if (secureCore)
        {
            fileOwner.Should().Be(Sprk.Bff.Api.Tests.TestInfrastructure.OwnershipDirectory.SecureNamedTeam);
            invoiceOwner.Should().Be(fileOwner);
        }
        else
        {
            fileOwner.Should().Be(Sprk.Bff.Api.Tests.TestInfrastructure.OwnershipDirectory.RestrictedContentTeam, "sprk_storedfile is a hard-deny table");
            invoiceOwner.Should().Be(Sprk.Bff.Api.Tests.TestInfrastructure.OwnershipDirectory.CustomerChildTeam, "sprk_invoice is not");
        }

        // The file's question keys the core under the core's table: the Stored File row holds no core lookup of its own (its one
        // ownership parent is the invoice this transaction creates), so no column of the written row is a core column.
        var coreColumns = Sprk.Bff.Api.Services.Dataverse.InvoiceFamilyCoreRecordGuard.CoreRecordLookups.Values
            .SelectMany(lookups => lookups.Select(l => l.Column)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        file.Attributes.Where(a => a.Value is EntityReference).Select(a => a.Key).Should().NotContain(c => coreColumns.Contains(c));
        file.GetAttributeValue<EntityReference>(StoredFileSchema.InvoiceTable).Id.Should().Be(CreatedOf(store, "sprk_invoice").Id);
    }

    [Fact(DisplayName = "EB-D-168a (fail closed): a Stored File answered in the root business unit is refused and nothing is persisted")]
    public async Task StoredFile_AnsweredInTheRootBusinessUnit_IsRefused_NothingPersisted()
    {
        var directory = MatterIn(
            Sprk.Bff.Api.Tests.TestInfrastructure.OwnershipDirectory.GeneralBu,
            Sprk.Bff.Api.Tests.TestInfrastructure.OwnershipDirectory.GeneralTeam);
        var outcome = await new ProcessorHarness().RunAsync();
        var store = new Store { Ownership = directory };

        var result = await store.Build().PersistAsync(outcome, null);

        result.Status.Should().Be(SubmissionPersistStatus.Refused);
        result.ReasonCode.Should().Be(RecordOwnerRefusal.RestrictedContentOwnerTeamUnresolved);
        store.Transactions.Should().BeEmpty("a refused Stored File owner writes no invoice, no line and no file row");
    }

    [Fact(DisplayName = "049 C: an owner that cannot be resolved refuses before any write")]
    public async Task OwnerRefused_RefusesBeforeAnyWrite()
    {
        var outcome = await new ProcessorHarness().RunAsync();
        var store = new Store { Owner = RecordOwnerResolution.Refused("record_owner_parent_undetermined", "no") };

        var result = await store.Build().PersistAsync(outcome, null);

        result.Status.Should().Be(SubmissionPersistStatus.Refused);
        result.ReasonCode.Should().Be("record_owner_parent_undetermined");
        store.Transactions.Should().BeEmpty();
    }

    // ── faults ──

    [Fact(DisplayName = "049 C (FR-20): a fault at the line request persists nothing and leaves the submission for retry, never Accepted")]
    public async Task FaultAtTheLineRequest_PersistsNothing_Retry()
    {
        var outcome = await new ProcessorHarness().RunAsync();
        var store = new Store { TransactionFault = new DataverseTransactionException("line refused", failedRequestIndex: 2, outcomeUnknown: false, null) };

        var result = await store.Build().PersistAsync(outcome, null);

        result.Status.Should().Be(SubmissionPersistStatus.Retry);
        result.ReasonCode.Should().Be(InvoiceSubmissionPersister.TransactionFailedCode);
        result.InvoiceId.Should().BeNull("nothing was committed");
        Describe(store.Transactions.Single()[2]).Should().Be("Create sprk_billingevent", "the fault named the line request");
        store.Files.Dataverse.Rows.Should().BeEmpty("a rolled-back transaction leaves no Stored File row");
        store.Files.Gateway.Names.Should().ContainSingle("the staged blob is kept for the retry");
        store.TotalsCalls.Should().BeEmpty();
        store.Submission.Attributes.Should().NotContainKey("sprk_invoice");
        store.Submission.GetAttributeValue<OptionSetValue>("sprk_processingstatus").Value.Should().Be((int)InvoiceSubmissionStatus.Processing,
            "the strict double proves no write outside the failed transaction");
    }

    [Theory(DisplayName = "160 A2 (FR-20): a fault AFTER the lines - at the approval request or at the closing submission update - persists nothing; the submission is left for retry, never Accepted")]
    [InlineData("Create sprk_invoiceapproval", InvoiceSubmissionPersister.TransactionFailedCode)]
    // A fault at the closing update is read as "the submission may have changed": the row is re-read (task 095c-4) and, unchanged, retried.
    [InlineData("Update sprk_invoicesubmission", InvoiceSubmissionPersister.SubmissionChangedCode)]
    public async Task AFaultAfterTheLines_PersistsNothing_Retry(string failingRequest, string expectedReason)
    {
        var outcome = await new ProcessorHarness().RunAsync();
        // Where the request sits in this outcome's transaction, read from a clean commit of the same outcome (the last one, for the update).
        var clean = new Store();
        (await clean.Build().PersistAsync(outcome, null)).Status.Should().Be(SubmissionPersistStatus.Committed, "control: the same outcome commits");
        var described = clean.Transactions.Single().Select(Describe).ToList();
        var index = described.LastIndexOf(failingRequest);
        index.Should().BeGreaterThan(described.FindLastIndex(d => d == "Create sprk_billingevent"), "the fault is injected after every line request");
        var store = new Store { TransactionFault = new DataverseTransactionException("refused", failedRequestIndex: index, outcomeUnknown: false, null) };

        var result = await store.Build().PersistAsync(outcome, null);

        result.Status.Should().Be(SubmissionPersistStatus.Retry);
        result.ReasonCode.Should().Be(expectedReason, "the failed index decides the branch the persister takes");
        result.InvoiceId.Should().BeNull("nothing was committed");
        store.InvoiceExists.Should().BeFalse("no sprk_invoice");
        store.StoredLines.Should().BeEmpty("no sprk_billingevent");
        store.ApprovalExists.Should().BeFalse("no sprk_invoiceapproval");
        clean.InvoiceExists.Should().BeTrue("control: the clean commit's double does hold the rows");
        clean.ApprovalExists.Should().BeTrue();
        clean.StoredLines.Should().NotBeEmpty();
        store.Files.Dataverse.Rows.Should().BeEmpty("a rolled-back transaction leaves no Stored File row");
        store.TotalsCalls.Should().BeEmpty();
        store.Submission.Attributes.Should().NotContainKey("sprk_invoice");
        store.Submission.GetAttributeValue<OptionSetValue>("sprk_processingstatus").Value.Should().Be((int)InvoiceSubmissionStatus.Processing);
    }

    [Fact(DisplayName = "049 C: an unknown outcome whose re-read shows the link is committed (resume), with the totals")]
    public async Task OutcomeUnknown_Linked_IsCommitted()
    {
        var outcome = await new ProcessorHarness().RunAsync();
        var store = new Store
        {
            TransactionFault = new DataverseTransactionException("timeout", null, outcomeUnknown: true, new TimeoutException()),
            CommitDespiteFault = true,
        };

        var result = await store.Build().PersistAsync(outcome, null);

        result.Status.Should().Be(SubmissionPersistStatus.Committed);
        result.InvoiceId.Should().Be(InvoiceId);
        result.LineIds.Should().ContainKey(0);
        store.TotalsCalls.Should().Equal(InvoiceId);
        store.Transactions.Should().ContainSingle();
    }

    [Fact(DisplayName = "049 C: an unknown outcome whose re-read shows no link is a retry, nothing assumed")]
    public async Task OutcomeUnknown_NotLinked_IsRetry()
    {
        var outcome = await new ProcessorHarness().RunAsync();
        var store = new Store { TransactionFault = new DataverseTransactionException("timeout", null, outcomeUnknown: true, new TimeoutException()) };

        var result = await store.Build().PersistAsync(outcome, null);

        result.Status.Should().Be(SubmissionPersistStatus.Retry);
        result.ReasonCode.Should().Be(InvoiceSubmissionPersister.TransactionOutcomeUnknownCode);
        result.InvoiceId.Should().BeNull();
        store.TotalsCalls.Should().BeEmpty();
    }

    [Fact(DisplayName = "049 C (016): a totals failure after the commit is a retry that resumes, never a second invoice")]
    public async Task TotalsFailure_AfterCommit_RetryResumes_NoSecondInvoice()
    {
        var outcome = await new ProcessorHarness().RunAsync();
        var store = new Store { TotalsFault = new InvalidOperationException("totals down") };

        var first = await store.Build().PersistAsync(outcome, null);
        store.TotalsFault = null;
        var second = await store.Build().PersistAsync(outcome, null);

        first.Status.Should().Be(SubmissionPersistStatus.Retry);
        first.ReasonCode.Should().Be(InvoiceSubmissionPersister.TotalsFailedCode);
        first.InvoiceId.Should().Be(InvoiceId, "the invoice was committed");
        second.Status.Should().Be(SubmissionPersistStatus.Resumed);
        second.InvoiceId.Should().Be(InvoiceId);
        store.Transactions.Should().ContainSingle("the retry resumes from the link and creates nothing");
        store.TotalsCalls.Should().Equal([InvoiceId], "R2: only the first call (the commit) ran the totals; the resume path does none, the after-steps' ResumeAsync recalculates them");
    }

    [Fact(DisplayName = "049 R2: a submission found already linked is Resumed even when the totals would fault; it never answers Retry-with-invoice (which the handler reads as 'committed by this delivery')")]
    public async Task AlreadyLinked_WithATotalsFault_IsStillResumed_AndNeverRecalculates()
    {
        var outcome = await new ProcessorHarness().RunAsync();
        var store = new Store { TotalsFault = new InvalidOperationException("totals down") };
        store.Submission["sprk_invoice"] = new EntityReference("sprk_invoice", InvoiceId);

        var result = await store.Build().PersistAsync(outcome, null);

        result.Status.Should().Be(SubmissionPersistStatus.Resumed);
        result.InvoiceId.Should().Be(InvoiceId);
        result.ReasonCode.Should().BeNull();
        store.TotalsCalls.Should().BeEmpty();
        store.Transactions.Should().BeEmpty();
    }

    // ── re-check and resume ──

    [Fact(DisplayName = "049 C (072 part L): a core record changed since the evaluation is re-evaluated, never persisted")]
    public async Task CoreRecordChanged_ReEvaluates_PersistsNothing()
    {
        var outcome = await new ProcessorHarness().RunAsync();
        var store = new Store();
        store.Submission.Attributes.Remove("sprk_regardingmatter");
        store.Submission["sprk_regardingproject"] = new EntityReference("sprk_project", Project);

        var result = await store.Build().PersistAsync(outcome, null);

        result.Status.Should().Be(SubmissionPersistStatus.ReEvaluate);
        result.CurrentSubmission!.GetAttributeValue<EntityReference>("sprk_regardingproject").Id.Should().Be(Project);
        store.Transactions.Should().BeEmpty();
        store.OwnerContexts.Should().BeEmpty();
        store.TotalsCalls.Should().BeEmpty();
    }

    [Fact(DisplayName = "049 C (NFR-08): a submission already linked creates no rows and returns the stored invoice and line ids")]
    public async Task AlreadyLinked_CreatesNothing_ReturnsStoredIds()
    {
        var outcome = await new ProcessorHarness().RunAsync();
        var storedInvoice = Guid.NewGuid();
        var storedLine = Guid.NewGuid();
        var store = new Store();
        store.Submission["sprk_invoice"] = new EntityReference("sprk_invoice", storedInvoice);
        store.StoredLines.Add(new Entity("sprk_billingevent", storedLine) { ["sprk_linesequence"] = 1 });

        var result = await store.Build().PersistAsync(outcome, null);

        result.Status.Should().Be(SubmissionPersistStatus.Resumed);
        result.InvoiceId.Should().Be(storedInvoice);
        result.LineIds.Should().Equal(new Dictionary<int, Guid> { [0] = storedLine });
        store.Transactions.Should().BeEmpty();
        store.TotalsCalls.Should().BeEmpty("R2: nothing is recalculated on the resume path; the after-steps' ResumeAsync does it");
    }

    [Fact(DisplayName = "049 C: a deleted submission is SubmissionMissing with nothing written")]
    public async Task MissingSubmission_WritesNothing()
    {
        var outcome = await new ProcessorHarness().RunAsync();
        var store = new Store { SubmissionDeleted = true };

        var result = await store.Build().PersistAsync(outcome, null);

        result.Status.Should().Be(SubmissionPersistStatus.SubmissionMissing);
        store.Transactions.Should().BeEmpty();
    }

    // ── contract ──

    [Fact(DisplayName = "049 C (D-101): a Failed or RejectedUnreadable outcome is never persisted")]
    public async Task NotReadOutcome_IsACallerError()
    {
        var store = new Store();
        var failed = new SubmissionEvaluationOutcome { Kind = SubmissionEvaluationKind.Failed, SubmissionId = Submission, ReasonCode = "x" };
        var unreadable = new SubmissionEvaluationOutcome { Kind = SubmissionEvaluationKind.RejectedUnreadable, SubmissionId = Submission, ReasonCode = "y" };

        await FluentActions.Invoking(() => store.Build().PersistAsync(failed, null)).Should().ThrowAsync<ArgumentException>();
        await FluentActions.Invoking(() => store.Build().PersistAsync(unreadable, null)).Should().ThrowAsync<ArgumentException>();
        store.Transactions.Should().BeEmpty();
    }

    [Fact(DisplayName = "049 C: ids are deterministic per submission, so a retry reuses them")]
    public void Ids_AreDeterministic()
    {
        InvoiceSubmissionPersister.InvoiceIdFor(Submission).Should().Be(InvoiceSubmissionPersister.InvoiceIdFor(Submission));
        InvoiceSubmissionPersister.InvoiceIdFor(Submission).Should().NotBe(InvoiceSubmissionPersister.InvoiceIdFor(Guid.NewGuid()));
        InvoiceSubmissionPersister.LineIdFor(Submission, 0).Should().NotBe(InvoiceSubmissionPersister.LineIdFor(Submission, 1));
        new[] { InvoiceSubmissionPersister.InvoiceIdFor(Submission), InvoiceSubmissionPersister.LineIdFor(Submission, 0), InvoiceSubmissionPersister.ApprovalIdFor(Submission) }
            .Should().OnlyHaveUniqueItems();
    }

    // 095c-5 pass-2 review: scripts/ebilling/Set-EbillingInvoiceFirmHoldColumn.ps1 (Get-InvoiceIdFor) ports InvoiceIdFor to PowerShell to find
    // a held submission's invoice whatever its link says. The three vectors below were produced by that PowerShell function; this test makes
    // the C# produce the same Guids, so a change to the derivation here fails until the script is changed with it.
    [Theory(DisplayName = "095c-5 pass-2: InvoiceIdFor matches the backfill script's port (test vectors)")]
    [InlineData("11111111-2222-3333-4444-555555555555", "672fd995-e798-c85d-b141-751abf54978a")]
    [InlineData("00000000-0000-0000-0000-000000000000", "9fe5ecd0-dcce-b5ae-2159-b3600dd97f3e")]
    [InlineData("f47ac10b-58cc-4372-a567-0e02b2c3d479", "b0e42f51-3d97-0fb9-9f3c-c9d799adcb1e")]
    public void InvoiceIdFor_MatchesTheBackfillScriptsPort(string submissionId, string expectedInvoiceId) =>
        InvoiceSubmissionPersister.InvoiceIdFor(Guid.Parse(submissionId)).Should().Be(Guid.Parse(expectedInvoiceId));

    [Fact(DisplayName = "049 C (D-112): a withheld finding's group stores no values read")]
    public async Task WithheldFinding_StoresNoValuesRead()
    {
        var harness = new ProcessorHarness { Rules = [Version("BILL-AI", RuleType.AiObservation)] };
        harness.Coding.Observations = [new InvoiceLineObservation { Type = InvoiceLineObservationType.BlockBilling, Confidence = 0.99m, QuotedText = "x" }];
        var outcome = await harness.RunAsync();
        var withheld = outcome with
        {
            Evaluation = outcome.Evaluation! with { Findings = [.. outcome.Evaluation.Findings.Select(f => f with { DetailWithheld = true })] },
        };

        using var visible = JsonDocument.Parse(InvoiceSubmissionPersister.BuildFindingsJson(outcome, InvoiceId));
        using var hidden = JsonDocument.Parse(InvoiceSubmissionPersister.BuildFindingsJson(withheld, InvoiceId));

        visible.RootElement.GetProperty("findings")[0].TryGetProperty("valuesRead", out _).Should().BeTrue("must-not-fire: a visible finding keeps its values");
        hidden.RootElement.GetProperty("findings")[0].TryGetProperty("valuesRead", out _).Should().BeFalse();
        hidden.RootElement.GetProperty("findings")[0].GetProperty("detailWithheld").GetBoolean().Should().BeTrue();
    }

    [Fact(DisplayName = "100: a finding's suggested adjustment is stored for the review read model; a withheld group stores none")]
    public async Task FindingsJson_StoresTheSuggestedAdjustment_ExceptForAWithheldGroup()
    {
        var harness = new ProcessorHarness { Rules = [Version("BILL-AI", RuleType.AiObservation)] };
        harness.Coding.Observations = [new InvoiceLineObservation { Type = InvoiceLineObservationType.BlockBilling, Confidence = 0.99m, QuotedText = "x" }];
        var outcome = await harness.RunAsync();
        var suggested = outcome with
        {
            Evaluation = outcome.Evaluation! with
            {
                Findings = [.. outcome.Evaluation.Findings.Select(f => f with { SuggestedAdjustment = new BillingSuggestedAdjustment(BillingAdjustmentKind.Reduce, 120.50m) })],
            },
        };
        var withheld = suggested with
        {
            Evaluation = suggested.Evaluation! with { Findings = [.. suggested.Evaluation.Findings.Select(f => f with { DetailWithheld = true })] },
        };

        using var visible = JsonDocument.Parse(InvoiceSubmissionPersister.BuildFindingsJson(suggested, InvoiceId));
        using var hidden = JsonDocument.Parse(InvoiceSubmissionPersister.BuildFindingsJson(withheld, InvoiceId));
        using var none = JsonDocument.Parse(InvoiceSubmissionPersister.BuildFindingsJson(outcome, InvoiceId));

        var entry = visible.RootElement.GetProperty("findings")[0].GetProperty("suggestedAdjustment");
        entry.GetProperty("kind").GetString().Should().Be("Reduce");
        entry.GetProperty("amount").GetDecimal().Should().Be(120.50m);
        hidden.RootElement.GetProperty("findings")[0].TryGetProperty("suggestedAdjustment", out _).Should().BeFalse("D-112: a withheld group stores no detail");
        none.RootElement.GetProperty("findings")[0].TryGetProperty("suggestedAdjustment", out _).Should().BeFalse("must-not-fire: a rule that suggests nothing stores nothing");
    }

    // ── 101 B2a F2: a refused rule version is a check that did not run - its lines are Flagged, never Clean ──

    private static ProcessorHarness TwoLineHarness(params BillingRuleCandidate[] rules) => new()
    {
        Rules = rules,
        Lines =
        [
            InvoiceSubmissionProcessorTests.FeeLine(),
            InvoiceSubmissionProcessorTests.FeeLine() with { Narrative = InvoiceSubmissionProcessorTests.F<string?>("Reviewed the exhibits.") },
        ],
    };

    /// <summary>Persists the outcome and returns its stored lines (in line order) and the stored findings JSON.</summary>
    private static async Task<(List<Entity> Lines, JsonDocument Findings)> PersistLinesAsync(SubmissionEvaluationOutcome outcome)
    {
        var store = new Store();
        await store.Build().PersistAsync(outcome, null);
        var requests = store.Transactions.Single();
        var lines = requests.Select(Target).Where(e => e.LogicalName == "sprk_billingevent").ToList();
        return (lines, JsonDocument.Parse(Target(requests[^1]).GetAttributeValue<string>("sprk_findingsjson")));
    }

    private static int StatusOf(Entity line) => line.GetAttributeValue<OptionSetValue>("sprk_linestatus").Value;

    private static IEnumerable<JsonElement> NotChecked(JsonDocument findings) =>
        findings.RootElement.GetProperty(InvoiceSubmissionPersister.LineFindingsMember).EnumerateArray()
            .Where(f => f.GetProperty("code").GetString() == InvoiceSubmissionPersister.LineFindingRulesNotChecked);

    [Fact(DisplayName = "101 B2a F2: a rule version the gate refuses leaves its lines Flagged with a rules.not_checked finding naming the type, not Clean")]
    public async Task ARefusedRuleVersion_FlagsItsLines_WithTheTypeNamedAndNoRuleId()
    {
        var outcome = await TwoLineHarness(Version("BILL-RATE", RuleType.ApprovedRate, body: "{\"type\":\"ApprovedRate\",\"unknownMember\":1}")).RunAsync();
        outcome.Evaluation!.Refusals.Should().NotBeEmpty("the setup: the gate refused the version, so it produced no finding");
        outcome.Evaluation.Findings.Should().BeEmpty();

        var (lines, findings) = await PersistLinesAsync(outcome);
        using (findings)
        {
            lines.Should().HaveCount(2);
            lines.Select(StatusOf).Should().OnlyContain(s => s == InvoiceSubmissionPersister.LineStatusFlagged);
            var entries = NotChecked(findings).ToList();
            entries.Select(e => e.GetProperty("line").GetInt32()).Should().Equal(0, 1);
            entries.Should().OnlyContain(e => e.GetProperty("message").GetString()!.Contains("ApprovedRate"));
            entries.Should().NotContain(e => e.GetProperty("message").GetString()!.Contains("BILL-RATE"));
            findings.RootElement.GetRawText().Should().NotContain(outcome.Evaluation.Refusals[0].PolicyVersionId.ToString("D"), "no rule id is stored for the finding");
        }
    }

    [Fact(DisplayName = "101 B2a F2: a refusal scoped to one line flags that line only; a refusal with no scope flags every line")]
    public async Task ARefusal_IsTiedToItsLines_OrFlagsEveryLineWhenItCannotBe()
    {
        var clean = await TwoLineHarness().RunAsync();
        var refusal = new BillingRuleRefusal(Guid.NewGuid(), "BILL-RATE", Guid.NewGuid(), BillingEvaluationReasons.GateRefused);
        var scoped = clean with
        {
            Evaluation = clean.Evaluation! with
            {
                Refusals = [refusal],
                RefusalScopes = [new BillingRuleRefusalScope(refusal.PolicyVersionId, RuleType.ApprovedRate, false, [1])],
            },
        };
        var unscoped = clean with { Evaluation = clean.Evaluation! with { Refusals = [refusal] } };

        var (scopedLines, scopedFindings) = await PersistLinesAsync(scoped);
        var (unscopedLines, unscopedFindings) = await PersistLinesAsync(unscoped);
        using (scopedFindings)
        using (unscopedFindings)
        {
            scopedLines.Select(StatusOf).Should().Equal(InvoiceSubmissionPersister.LineStatusClean, InvoiceSubmissionPersister.LineStatusFlagged);
            NotChecked(scopedFindings).Select(e => e.GetProperty("line").GetInt32()).Should().Equal(1);

            unscopedLines.Select(StatusOf).Should().OnlyContain(s => s == InvoiceSubmissionPersister.LineStatusFlagged);
            NotChecked(unscopedFindings).Select(e => e.GetProperty("message").GetString()).Should().OnlyContain(m => m!.Contains("could not be checked"));
        }
    }

    [Fact(DisplayName = "101 B2a F2 review (must-not-fire): a refusal whose higher-ranked version of the same key judged the lines flags nothing; an emptied scope is not an untied refusal (082c C8)")]
    public async Task ARefusal_WhoseHigherRankedVersionJudgedTheLines_FlagsNothing_AnEmptiedScopeIsNotUntied()
    {
        // 082c C8: coverage follows the rank. A refused client default is covered by the firm version of its key (which outranks it); the
        // reverse (a refused firm version beside a judged client default) is no longer covered: the evaluator tests pin that half.
        var outcome = await TwoLineHarness(
            Version("CD-RATE", RuleType.ApprovedRate, body: "{\"type\":\"ApprovedRate\",\"unknownMember\":1}"),
            Version("FIRM-RATE", RuleType.ApprovedRate, scope: RuleSetScope.Firm)).RunAsync();
        outcome.Evaluation!.Refusals.Should().ContainSingle("the setup: the client-default version is refused");
        var scope = outcome.Evaluation.RefusalScopes.Should().ContainSingle().Which;
        scope.AppliesToInvoice.Should().BeFalse("the setup: the firm version judged every subject, so the scope is emptied");
        scope.LineIndexes.Should().BeEmpty();
        outcome.Evaluation.Findings.Should().BeEmpty("the setup: the lines are otherwise clean");

        var (lines, findings) = await PersistLinesAsync(outcome);
        using (findings)
        {
            lines.Select(StatusOf).Should().OnlyContain(s => s == InvoiceSubmissionPersister.LineStatusClean);
            NotChecked(findings).Should().BeEmpty();
        }
    }

    [Fact(DisplayName = "101 B2a F2 review (must-fire): the same refusal with no client default of its key flags every line")]
    public async Task ARefusal_WithNoClientDefaultOfItsKey_StillFlagsTheLines()
    {
        var outcome = await TwoLineHarness(
            Version("FIRM-RATE", RuleType.ApprovedRate, body: "{\"type\":\"ApprovedRate\",\"unknownMember\":1}", scope: RuleSetScope.Firm)).RunAsync();

        var (lines, findings) = await PersistLinesAsync(outcome);
        using (findings)
        {
            lines.Select(StatusOf).Should().OnlyContain(s => s == InvoiceSubmissionPersister.LineStatusFlagged);
            NotChecked(findings).Select(e => e.GetProperty("line").GetInt32()).Should().Equal(0, 1);
        }
    }

    [Fact(DisplayName = "101 B2a F2 (must-not-fire): with no refusal the lines are Clean and no rules.not_checked finding is stored")]
    public async Task WithNoRefusal_TheLinesStayClean_AndNoRulesNotCheckedFinding()
    {
        var outcome = await TwoLineHarness().RunAsync();
        outcome.Evaluation!.Refusals.Should().BeEmpty();

        var (lines, findings) = await PersistLinesAsync(outcome);
        using (findings)
        {
            lines.Select(StatusOf).Should().OnlyContain(s => s == InvoiceSubmissionPersister.LineStatusClean);
            NotChecked(findings).Should().BeEmpty();
        }
    }

    // ── 101 B2a F3: the coding Action is attributed only to a line it was sent ──

    [Fact(DisplayName = "101 B2a F3: a NoNarrative line (never sent to the model) stores no Action pair; a NotReturned line (sent) keeps it")]
    public async Task Provenance_NoNarrativeLine_HasNoActionPair_ButANotReturnedLineKeepsIt()
    {
        var harness = new ProcessorHarness
        {
            Lines =
            [
                InvoiceSubmissionProcessorTests.FeeLine() with { Narrative = InvoiceSubmissionProcessorTests.F<string?>("Drafted the motion.") },
                InvoiceSubmissionProcessorTests.FeeLine() with { Narrative = InvoiceSubmissionProcessorTests.F<string?>("   ") },
            ],
        };
        harness.Coding.NotReturnedKeys = new HashSet<string> { "0" };
        var outcome = await harness.RunAsync();

        var (lines, findings) = await PersistLinesAsync(outcome);
        using (findings)
        {
            var notReturned = ExtractionProvenance.ParseLine(lines[0].GetAttributeValue<string>("sprk_extractionconfidence"))!;
            var noNarrative = ExtractionProvenance.ParseLine(lines[1].GetAttributeValue<string>("sprk_extractionconfidence"))!;
            notReturned.ActionCode.Should().Be(LineCodingService.ActionCode, "the line was sent to the Action, which returned nothing usable");
            notReturned.ActionVersion.Should().Be(LineCodingService.ActionVersion);
            noNarrative.HasExtraction.Should().BeTrue("the analyzer pair is still the line's source");
            noNarrative.ActionCode.Should().BeNull("a blank-narrative line was never sent to the model");
            noNarrative.ActionVersion.Should().BeNull();
            ExtractionProvenance.ParseSubmission(findings.RootElement.GetRawText())!.ActionCode.Should().Be(LineCodingService.ActionCode, "the invoice was coded, so the submission still names the Action");
        }
    }

    // ── 101 B2a: the per-entry builders leave the stored findings JSON byte-identical ──

    /// <summary>
    /// A mixed invoice: one rule firing on two lines (line 0 visible with a suggested adjustment, line 1 withheld), a line the Action did
    /// not return and a line with a blank narrative. Its stored JSON exercises findings[] (visible and scrubbed), lineFindings[] and signalPlan[].
    /// </summary>
    private static async Task<SubmissionEvaluationOutcome> MixedInvoiceAsync()
    {
        var harness = new ProcessorHarness
        {
            Rules = [InvoiceSubmissionProcessorTests.InvoiceAgeReject()],
            Lines =
            [
                InvoiceSubmissionProcessorTests.FeeLine(date: new DateOnly(2026, 1, 20)),
                InvoiceSubmissionProcessorTests.FeeLine(date: new DateOnly(2026, 1, 21)) with { Narrative = InvoiceSubmissionProcessorTests.F<string?>("  ") },
            ],
            Channel = InvoiceSubmissionChannel.Internal,
        };
        harness.Coding.NotReturnedKeys = new HashSet<string> { "0" };
        var outcome = await harness.RunAsync();
        return outcome with
        {
            Evaluation = outcome.Evaluation! with
            {
                Findings =
                [
                    .. outcome.Evaluation.Findings.Select(f => f.Subject.LineIndex == 1
                        ? f with { DetailWithheld = true }
                        : f with { SuggestedAdjustment = new BillingSuggestedAdjustment(BillingAdjustmentKind.Reduce, 120.50m) }),
                ],
            },
        };
    }

    [Fact(DisplayName = "101 B2a: the stored findings JSON of a mixed invoice is byte-identical to the pre-extraction output")]
    public async Task FindingsJson_OfAMixedInvoice_IsPinned()
    {
        var outcome = await MixedInvoiceAsync();

        var json = InvoiceSubmissionPersister.BuildFindingsJson(outcome, InvoiceId);

        json.Should().Be(MixedInvoiceGoldenJson);
    }

    [Fact(DisplayName = "101 B2a: each findings[], signalPlan[] and lineFindings[] entry of the stored copy equals its per-entry builder")]
    public async Task EachStoredEntry_EqualsItsPerEntryBuilder()
    {
        var outcome = await MixedInvoiceAsync();
        var json = InvoiceSubmissionPersister.BuildFindingsJson(outcome, InvoiceId);

        // The builders B2b patches an entry with produce exactly the entries in the stored copy.
        var root = System.Text.Json.Nodes.JsonNode.Parse(json)!.AsObject();
        var findings = outcome.Evaluation!.Findings;
        var decisions = outcome.Decision!.Findings.ToDictionary(d => d.Index);
        var withheld = findings.Where(f => f.DetailWithheld).Select(f => (f.PolicyId, f.Subject)).ToHashSet();
        root["findings"]!.AsArray().Should().HaveCount(findings.Count);
        for (var i = 0; i < findings.Count; i++)
        {
            decisions.TryGetValue(i, out var decided);
            var built = InvoiceSubmissionPersister.FindingEntryJson(i, findings[i], decided, withheld.Contains((findings[i].PolicyId, findings[i].Subject)));
            built.ToJsonString().Should().Be(root["findings"]![i]!.ToJsonString());
        }

        var plan = InvoiceSubmissionPersister.SignalPlanJson(outcome, InvoiceId);
        plan.Should().NotBeEmpty();
        for (var i = 0; i < plan.Count; i++)
        {
            root["signalPlan"]![i]!.ToJsonString().Should().Be(plan[i]!.ToJsonString());
        }

        var lineFindings = root[InvoiceSubmissionPersister.LineFindingsMember]!.AsArray();
        lineFindings.Should().HaveCount(2);
        InvoiceSubmissionPersister.LineFindingEntryJson(0, InvoiceSubmissionPersister.LineFindingNotReturned).ToJsonString().Should().Be(lineFindings[0]!.ToJsonString());
        InvoiceSubmissionPersister.LineFindingEntryJson(1, "line.no_description").ToJsonString().Should().Be(lineFindings[1]!.ToJsonString());
    }

    /// <summary>Captured from the persister BEFORE the per-entry builders were extracted (B2a); a change to it is a change to the stored contract.
    /// 082d added the trailing <c>procedureSnapshot</c> member (model 7.4; additive, every earlier byte unchanged).</summary>
    private const string MixedInvoiceGoldenJson = """{"schema":1,"kind":"Blocked","reasonCode":"ebilling.submission.blocked","invoiceId":"702a4e41-057f-9921-ef82-f784a2afb206","trackingNumber":"INV-100.2","receivedOn":"2026-06-05","decision":{"outcome":"Rejected","reliabilityThreshold":0.90,"deciding":[0,1]},"codeSet":{"id":"04900000-0000-4000-8000-0000000000e1","name":"UTBMS","source":"FirmCodes","needsReview":false},"findings":[{"index":0,"ruleType":"InvoiceAge","policyId":"c76b3d50-3e51-97b1-e0d6-6da9e29e9094","policyCode":"BILL-AGE","policyVersionId":"e894a2fe-0118-6a93-cbd3-b0b5f1cf26c1","clause":"Clause of BILL-AGE v1","clauseLocation":"OCG BILL-AGE","subject":"Line","line":0,"reasonCode":"invoice_age.too_old","detailWithheld":false,"consequence":"Reject","rejects":true,"heldBecause":null,"valuesRead":[{"name":"line.date","value":"2026-01-20","line":0,"field":"Date","confidence":0.99,"belowReliabilityThreshold":false},{"name":"invoice.date","value":"2026-06-01","line":null,"field":"InvoiceDate","confidence":0.99,"belowReliabilityThreshold":false},{"name":"line.hours","value":"1.5","line":0,"field":"Hours","confidence":0.99,"belowReliabilityThreshold":false},{"name":"line.amount","value":"750.00","line":0,"field":"Amount","confidence":0.99,"belowReliabilityThreshold":false}],"suggestedAdjustment":{"kind":"Reduce","amount":120.50}},{"index":1,"ruleType":"InvoiceAge","policyId":"c76b3d50-3e51-97b1-e0d6-6da9e29e9094","policyCode":"BILL-AGE","policyVersionId":"e894a2fe-0118-6a93-cbd3-b0b5f1cf26c1","clause":"Clause of BILL-AGE v1","clauseLocation":"OCG BILL-AGE","subject":"Line","line":1,"reasonCode":"invoice_age.too_old","detailWithheld":true,"consequence":"Reject","rejects":true,"heldBecause":null}],"pipelineFindings":[],"codingFindings":[],"lineFindings":[{"line":0,"code":"coding.not_returned","message":"The line was not checked by the AI."},{"line":1,"code":"line.no_description","message":"The line has no description."}],"invoiceName":"Firm LLP - INV-100","invoiceNumberReadConfidence":0.99,"signalPlan":[{"policyId":"c76b3d50-3e51-97b1-e0d6-6da9e29e9094","policyCode":"BILL-AGE","policyVersionId":"e894a2fe-0118-6a93-cbd3-b0b5f1cf26c1","subjectEntity":"sprk_billingevent","subjectId":"b9402a4d-5142-0eff-2cb9-fcaf0eaa30ee","subjectName":"INV-100.2 #1","headline":"Invoice held for review","lane":100000000,"severity":null,"template":"The rejection rule would reject this invoice: {{decidingReason}}","facts":{"invoice.date":"2026-06-01","line.date":"2026-01-20","rule.maxAgeDays":"90","decidingReason":"The line dated 2026-01-20 is more than 90 days before the invoice date 2026-06-01."},"sentence":"The rejection rule would reject this invoice: The line dated 2026-01-20 is more than 90 days before the invoice date 2026-06-01.","evidence":[{"kind":"billing.reasonset","ref":"invoice_age.too_old|Reject","tier":"Fact","confidence":null,"text":null,"source":null,"asOf":null,"clause":null},{"kind":"billing.reason","ref":"invoice_age.too_old","tier":"Fact","confidence":null,"text":"The line dated 2026-01-20 is more than 90 days before the invoice date 2026-06-01.","source":"sprk_policyversion:e894a2fe-0118-6a93-cbd3-b0b5f1cf26c1","asOf":null,"clause":null},{"kind":"billing.decision","ref":"Held","tier":"Fact","confidence":null,"text":"ebilling.submission.blocked","source":null,"asOf":null,"clause":null},{"kind":"billing.field","ref":"line[0].Date","tier":"Observation","confidence":0.99,"text":"2026-01-20","source":"line.date","asOf":null,"clause":null},{"kind":"billing.field","ref":"invoice.InvoiceDate","tier":"Observation","confidence":0.99,"text":"2026-06-01","source":"invoice.date","asOf":null,"clause":null},{"kind":"billing.field","ref":"line[0].Hours","tier":"Observation","confidence":0.99,"text":"1.5","source":"line.hours","asOf":null,"clause":null},{"kind":"billing.field","ref":"line[0].Amount","tier":"Observation","confidence":0.99,"text":"750.00","source":"line.amount","asOf":null,"clause":null}],"reasonCodes":["invoice_age.too_old"],"consequence":"Reject","fingerprint":"invoice_age.too_old|Reject","decision":"Blocked"},{"policyId":"c76b3d50-3e51-97b1-e0d6-6da9e29e9094","policyCode":"BILL-AGE","policyVersionId":"e894a2fe-0118-6a93-cbd3-b0b5f1cf26c1","subjectEntity":"sprk_billingevent","subjectId":"37c0f9a8-1bb6-a7c3-10f8-209c9d981223","subjectName":"INV-100.2 #2","headline":"Invoice held for review","lane":100000000,"severity":null,"template":"The rejection rule would reject this invoice: {{decidingReason}}","facts":{"decidingReason":"This matches an earlier submission."},"sentence":"The rejection rule would reject this invoice: This matches an earlier submission.","evidence":[{"kind":"billing.reasonset","ref":"invoice_age.too_old|Reject","tier":"Fact","confidence":null,"text":null,"source":null,"asOf":null,"clause":null},{"kind":"billing.reason","ref":"invoice_age.too_old","tier":"Fact","confidence":null,"text":"This matches an earlier submission.","source":"sprk_policyversion:e894a2fe-0118-6a93-cbd3-b0b5f1cf26c1","asOf":null,"clause":null},{"kind":"billing.decision","ref":"Held","tier":"Fact","confidence":null,"text":"ebilling.submission.blocked","source":null,"asOf":null,"clause":null},{"kind":"billing.field","ref":"line[1].Date","tier":"Observation","confidence":0.99,"text":null,"source":"line.date","asOf":null,"clause":null},{"kind":"billing.field","ref":"invoice.InvoiceDate","tier":"Observation","confidence":0.99,"text":null,"source":"invoice.date","asOf":null,"clause":null},{"kind":"billing.field","ref":"line[1].Hours","tier":"Observation","confidence":0.99,"text":null,"source":"line.hours","asOf":null,"clause":null},{"kind":"billing.field","ref":"line[1].Amount","tier":"Observation","confidence":0.99,"text":null,"source":"line.amount","asOf":null,"clause":null}],"reasonCodes":["invoice_age.too_old"],"consequence":"Reject","fingerprint":"invoice_age.too_old|Reject","decision":"Blocked"}],"provenance":{"analyzerId":"test","apiVersion":"test","actionCode":"invoice-line-code","actionVersion":1,"header":{"FirmInvoiceNumber":{"value":"INV-100","confidence":0.99,"combined":0.99},"InvoiceDate":{"value":"2026-06-01","confidence":0.99,"combined":0.99},"BillingPeriodStart":{"value":"2026-05-01","confidence":0.99,"combined":0.99},"BillingPeriodEnd":{"value":"2026-05-31","confidence":0.99,"combined":0.99},"Currency":{"value":"USD","confidence":0.99,"combined":0.99},"TotalDue":{"value":"1500.00","confidence":0.99,"combined":0.99}}},"procedureSnapshot":{"version":1,"chain":[],"overrides":[],"resolutions":[{"dates":["2026-01-20","2026-01-21","2026-06-01"],"procedures":[],"rules":[],"excludedRules":[],"excludedProcedures":[],"gaps":[]}],"applications":[{"policyVersionId":"e894a2fe-0118-6a93-cbd3-b0b5f1cf26c1","source":"Legacy","applied":{"invoice":true,"lines":[0,1]}}]}}""";

    // ── part D: the stored Signal plan ──

    [Fact(DisplayName = "049 D: the findings JSON stores the Signal plan (merged request, sentence, fingerprint, 073's decision) on the persisted row ids")]
    public async Task FindingsJson_StoresTheSignalPlan_WithTheDecidingReasonAndTheRowIds()
    {
        var harness = new ProcessorHarness { Rules = [InvoiceSubmissionProcessorTests.InvoiceAgeReject()] };
        harness.Lines = [InvoiceSubmissionProcessorTests.FeeLine(date: new DateOnly(2026, 1, 20))];
        var outcome = await harness.RunAsync();
        outcome.Kind.Should().Be(SubmissionEvaluationKind.AutoRejected);

        using var json = JsonDocument.Parse(InvoiceSubmissionPersister.BuildFindingsJson(outcome, InvoiceId));

        var plan = json.RootElement.GetProperty("signalPlan");
        plan.GetArrayLength().Should().Be(1);
        var entry = plan[0];
        entry.GetProperty("policyCode").GetString().Should().Be("BILL-AGE");
        entry.GetProperty("subjectEntity").GetString().Should().Be("sprk_billingevent");
        entry.GetProperty("subjectId").GetString().Should().Be(InvoiceSubmissionPersister.LineIdFor(Submission, 0).ToString("D"), "the row the persister creates");
        entry.GetProperty("subjectName").GetString().Should().Be("INV-100.2 #1");
        entry.GetProperty("decision").GetString().Should().Be(nameof(BillingGroupDecision.Rejects));
        entry.GetProperty("fingerprint").GetString().Should().EndWith("|Reject");
        entry.GetProperty("sentence").GetString().Should().NotBeNullOrWhiteSpace().And.NotContain("{{");
        entry.GetProperty("evidence").EnumerateArray().Should().Contain(e => e.GetProperty("kind").GetString() == BillingFindingSignalMapper.FingerprintEvidenceKind);
        json.RootElement.GetProperty("invoiceName").GetString().Should().NotBeNullOrWhiteSpace();
    }

    [Fact(DisplayName = "049 Held: a Blocked outcome's stored plan entry is the held presentation (headline, sentence with the deciding reason, Held line); the rejected outcome's is not")]
    public async Task SignalPlan_Blocked_StoresTheHeldPresentation()
    {
        var harness = new ProcessorHarness { Rules = [InvoiceSubmissionProcessorTests.InvoiceAgeReject()], Channel = InvoiceSubmissionChannel.Internal };
        harness.Lines = [InvoiceSubmissionProcessorTests.FeeLine(date: new DateOnly(2026, 1, 20))];
        var blocked = await harness.RunAsync();
        blocked.Kind.Should().Be(SubmissionEvaluationKind.Blocked);
        var rejected = blocked with { Kind = SubmissionEvaluationKind.AutoRejected };

        using var json = JsonDocument.Parse(InvoiceSubmissionPersister.BuildFindingsJson(blocked, InvoiceId));
        using var control = JsonDocument.Parse(InvoiceSubmissionPersister.BuildFindingsJson(rejected, InvoiceId));

        var entry = json.RootElement.GetProperty("signalPlan").EnumerateArray().Single();
        var plain = control.RootElement.GetProperty("signalPlan").EnumerateArray().Single();
        entry.GetProperty("headline").GetString().Should().Be("Invoice held for review");
        entry.GetProperty("sentence").GetString().Should().Be("The rejection rule would reject this invoice: " + plain.GetProperty("sentence").GetString());
        entry.GetProperty("decision").GetString().Should().Be(nameof(BillingGroupDecision.Blocked));
        entry.GetProperty("fingerprint").GetString().Should().Be(plain.GetProperty("fingerprint").GetString());
        entry.GetProperty("evidence").EnumerateArray().Should().ContainSingle(e => e.GetProperty("kind").GetString() == BillingFindingSignalMapper.DecisionEvidenceKind)
            .Which.GetProperty("text").GetString().Should().Be("ebilling.submission.blocked");
        json.RootElement.TryGetProperty(InvoiceSubmissionPersister.SignalPlanRefusalsMember, out _).Should().BeFalse();

        plain.GetProperty("headline").GetString().Should().NotBe("Invoice held for review");
        plain.GetProperty("decision").GetString().Should().Be(nameof(BillingGroupDecision.Rejects));
        plain.GetProperty("evidence").EnumerateArray().Should().NotContain(e => e.GetProperty("kind").GetString() == BillingFindingSignalMapper.DecisionEvidenceKind);
    }

    [Fact(DisplayName = "049 Held (F1-3 preflight): a Blocked outcome whose reason fits alone but not behind the held wording keeps its Signal with the no-value wording, not a persist refusal")]
    public async Task SignalPlan_Blocked_OverflowingReason_FallsBackToTheNoValueWording()
    {
        var room = 2000 - "The rejection rule would reject this invoice: ".Length;
        var rule = InvoiceSubmissionProcessorTests.InvoiceAgeReject() with { MessageTemplate = new string('a', room + 1) };
        var harness = new ProcessorHarness { Rules = [rule], Channel = InvoiceSubmissionChannel.Internal };
        harness.Lines = [InvoiceSubmissionProcessorTests.FeeLine(date: new DateOnly(2026, 1, 20))];
        var blocked = await harness.RunAsync();
        blocked.Kind.Should().Be(SubmissionEvaluationKind.Blocked);

        using var json = JsonDocument.Parse(InvoiceSubmissionPersister.BuildFindingsJson(blocked, InvoiceId));
        using var control = JsonDocument.Parse(InvoiceSubmissionPersister.BuildFindingsJson(blocked with { Kind = SubmissionEvaluationKind.AutoRejected }, InvoiceId));

        control.RootElement.GetProperty("signalPlan").GetArrayLength().Should().Be(1, "the reason alone is within the sentence limit");
        json.RootElement.TryGetProperty(InvoiceSubmissionPersister.SignalPlanRefusalsMember, out _).Should().BeFalse();
        var entry = json.RootElement.GetProperty("signalPlan").EnumerateArray().Single();
        entry.GetProperty("sentence").GetString().Should().Be("The rejection rule would reject this invoice.");
        entry.GetProperty("headline").GetString().Should().Be("Invoice held for review");
    }

    [Fact(DisplayName = "049 D (D-112): a withheld group's stored plan carries no value text")]
    public async Task SignalPlan_WithheldGroup_HasNoValueText()
    {
        var harness = new ProcessorHarness { Rules = [Version("BILL-AI", RuleType.AiObservation)] };
        harness.Coding.Observations = [new InvoiceLineObservation { Type = InvoiceLineObservationType.BlockBilling, Confidence = 0.99m, QuotedText = "x" }];
        var outcome = await harness.RunAsync();
        var withheld = outcome with
        {
            Evaluation = outcome.Evaluation! with { Findings = [.. outcome.Evaluation.Findings.Select(f => f with { DetailWithheld = true })] },
        };

        using var json = JsonDocument.Parse(InvoiceSubmissionPersister.BuildFindingsJson(withheld, InvoiceId));

        var entry = json.RootElement.GetProperty("signalPlan")[0];
        entry.GetProperty("template").GetString().Should().Be(BillingRuleCatalogue.WithheldDuplicateTemplate);
        entry.GetProperty("facts").EnumerateObject().Should().BeEmpty();
        entry.GetProperty("evidence").EnumerateArray()
            .Where(e => e.GetProperty("kind").GetString() is BillingFindingSignalMapper.FieldEvidenceKind or BillingFindingSignalMapper.ReferenceEvidenceKind)
            .Should().OnlyContain(e => e.GetProperty("text").ValueKind == JsonValueKind.Null);
    }

    // ── 049 F1-3: the writer's preflight at persist ──

    /// <summary>An AutoRejected outcome whose plan has two entries: BILL-AGE (writable) and BILL-LONG, whose authored template renders to
    /// 2,100 characters (over <c>sprk_sentence</c>), so the writer would refuse it on every attempt.</summary>
    internal static async Task<SubmissionEvaluationOutcome> OutcomeWithAnOverLongPlanEntryAsync()
    {
        var harness = new ProcessorHarness { Rules = [InvoiceSubmissionProcessorTests.InvoiceAgeReject()] };
        harness.Lines = [InvoiceSubmissionProcessorTests.FeeLine(date: new DateOnly(2026, 1, 20))];
        var outcome = await harness.RunAsync();
        var evaluation = outcome.Evaluation!;
        var age = evaluation.Findings.Single();
        var longRule = InvoiceSubmissionProcessorTests.InvoiceAgeReject() with
        {
            PolicyId = Id("policy:BILL-LONG"),
            PolicyCode = "BILL-LONG",
            PolicyVersionId = Id("version:BILL-LONG:1"),
            MessageTemplate = new string('x', 2100),
        };
        var rules = evaluation.RulesByVersion.ToDictionary(kv => kv.Key, kv => kv.Value);
        rules[longRule.PolicyVersionId] = longRule;
        var longFinding = age with { PolicyId = longRule.PolicyId, PolicyCode = longRule.PolicyCode, PolicyVersionId = longRule.PolicyVersionId };
        var decision = outcome.Decision!;
        var ageDecision = decision.Findings.Single();
        return outcome with
        {
            Evaluation = evaluation with { Findings = [age, longFinding], RulesByVersion = rules },
            Decision = decision with { Findings = [ageDecision, ageDecision with { Index = 1, Finding = longFinding, Rejects = false }] },
        };
    }

    [Fact(DisplayName = "049 F1-3: an entry the writer would refuse is left out of the plan and recorded by code; the rest is kept")]
    public async Task SignalPlan_DropsOnlyTheRefusedEntry_AndRecordsIt()
    {
        var outcome = await OutcomeWithAnOverLongPlanEntryAsync();

        using var json = JsonDocument.Parse(InvoiceSubmissionPersister.BuildFindingsJson(outcome, InvoiceId));

        var plan = json.RootElement.GetProperty("signalPlan");
        plan.EnumerateArray().Select(e => e.GetProperty("policyCode").GetString()).Should().Equal("BILL-AGE");
        var refusal = json.RootElement.GetProperty(InvoiceSubmissionPersister.SignalPlanRefusalsMember).EnumerateArray().Should().ContainSingle().Subject;
        refusal.GetProperty("policyCode").GetString().Should().Be("BILL-LONG");
        refusal.GetProperty("code").GetString().Should().Be(SignalWriteRefusal.SentenceTooLong);
        refusal.GetProperty("subject").GetProperty("entity").GetString().Should().Be("sprk_billingevent");
        refusal.GetProperty("subject").GetProperty("id").GetString().Should().Be(InvoiceSubmissionPersister.LineIdFor(Submission, 0).ToString("D"));
        refusal.EnumerateObject().Select(p => p.Name).Should().BeEquivalentTo(["policyCode", "subject", "code"], "codes only, no values");
        json.RootElement.GetProperty("findings").GetArrayLength().Should().Be(2, "the finding itself stays in the findings");
    }

    [Fact(DisplayName = "049 F1-3: a plan the writer accepts records no refusals member (must-not-fire)")]
    public async Task SignalPlan_NothingRefused_NoRefusalsMember()
    {
        var harness = new ProcessorHarness { Rules = [InvoiceSubmissionProcessorTests.InvoiceAgeReject()] };
        harness.Lines = [InvoiceSubmissionProcessorTests.FeeLine(date: new DateOnly(2026, 1, 20))];
        var outcome = await harness.RunAsync();

        using var json = JsonDocument.Parse(InvoiceSubmissionPersister.BuildFindingsJson(outcome, InvoiceId));

        json.RootElement.TryGetProperty(InvoiceSubmissionPersister.SignalPlanRefusalsMember, out _).Should().BeFalse();
    }

    [Fact(DisplayName = "049 F1-3: persisting a plan with a refused entry commits, and warns once with codes only")]
    public async Task Persist_WithARefusedPlanEntry_Commits_AndWarnsOnce()
    {
        var outcome = await OutcomeWithAnOverLongPlanEntryAsync();
        var logger = new CapturingLogger();
        var store = new Store { Logger = logger };

        var result = await store.Build().PersistAsync(outcome, null);

        result.Status.Should().Be(SubmissionPersistStatus.Committed);
        var warning = logger.Entries.Where(e => e.Level == LogLevel.Warning).Should().ContainSingle().Subject;
        warning.Message.Should().Contain("BILL-LONG:" + SignalWriteRefusal.SentenceTooLong).And.NotContain("xxxx");
        using var stored = JsonDocument.Parse(Target(store.Transactions.Single()[^1]).GetAttributeValue<string>("sprk_findingsjson"));
        stored.RootElement.GetProperty(InvoiceSubmissionPersister.SignalPlanRefusalsMember).GetArrayLength().Should().Be(1);
    }

    [Fact(DisplayName = "049 D-133: a refused plan entry sets sprk_adminattention in the SAME submission update as the findings, codes only")]
    public async Task Persist_WithARefusedPlanEntry_SetsAdminAttention_InTheSameUpdate()
    {
        var outcome = await OutcomeWithAnOverLongPlanEntryAsync();
        var store = new Store();

        var result = await store.Build().PersistAsync(outcome, null);

        result.Status.Should().Be(SubmissionPersistStatus.Committed);
        var update = Target(store.Transactions.Single()[^1]);
        update.LogicalName.Should().Be("sprk_invoicesubmission");
        update.GetAttributeValue<string>("sprk_findingsjson").Should().Contain(InvoiceSubmissionPersister.SignalPlanRefusalsMember);
        update.GetAttributeValue<string>(InvoiceSubmissionPersister.SubmissionAdminAttention).Should().Be(
            $"1 Signal could not be created: {SignalWriteRefusal.SentenceTooLong} (BILL-LONG on line {InvoiceSubmissionPersister.LineIdFor(Submission, 0).ToString("D")[..8]})");
        update.GetAttributeValue<string>(InvoiceSubmissionPersister.SubmissionAdminAttention).Should().NotContain("xxxx", "codes only, no extracted or authored text");
    }

    [Fact(DisplayName = "049 D-133: a plan nothing was refused from leaves sprk_adminattention out of the submission update (must-not-fire)")]
    public async Task Persist_NothingRefused_DoesNotWriteAdminAttention()
    {
        var harness = new ProcessorHarness { Rules = [InvoiceSubmissionProcessorTests.InvoiceAgeReject()] };
        harness.Lines = [InvoiceSubmissionProcessorTests.FeeLine(date: new DateOnly(2026, 1, 20))];
        var outcome = await harness.RunAsync();
        var store = new Store();

        var result = await store.Build().PersistAsync(outcome, null);

        result.Status.Should().Be(SubmissionPersistStatus.Committed);
        Target(store.Transactions.Single()[^1]).Contains(InvoiceSubmissionPersister.SubmissionAdminAttention).Should().BeFalse("never written null or empty");
    }

    // ── Task 104 (FR-36, D-43): the supersedes link ──

    private static readonly Guid Earlier1 = Guid.Parse("10400000-0000-4000-8000-000000000001");
    private static readonly Guid Earlier2 = Guid.Parse("10400000-0000-4000-8000-000000000002");
    private static readonly DateTime EarlierOld = new(2026, 9, 1, 0, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime EarlierNew = new(2026, 9, 20, 0, 0, 0, DateTimeKind.Utc);

    /// <summary>
    /// An invoice the firm sent earlier under the same invoice number (filed under the matter unless told otherwise). Every invoice has its
    /// approval row except an automatic rejection (049 creates it Rejected with none): pass <c>approval: false</c> for that.
    /// </summary>
    private static Entity EarlierInvoice(
        Guid id, int status, DateTime createdOn, Guid? firm = null, string number = "INV-100", string core = "sprk_matter", Guid? coreId = null,
        bool approval = true) =>
        new("sprk_invoice", id)
        {
            [Store.HasApprovalMarker] = approval,
            ["statuscode"] = new OptionSetValue(status),
            ["createdon"] = createdOn,
            ["sprk_vendororg"] = new EntityReference("sprk_organization", firm ?? Firm),
            ["sprk_invoicenumber"] = number,
            [core] = new EntityReference(core, coreId ?? Matter),
        };

    private static async Task<(Store Store, SubmissionPersistResult Result)> PersistWithEarlierAsync(params Entity[] earlier)
    {
        var store = new Store();
        store.EarlierInvoices.AddRange(earlier);
        var outcome = await new ProcessorHarness().RunAsync();
        outcome.Kind.Should().Be(SubmissionEvaluationKind.Accepted);
        return (store, await store.Build().PersistAsync(outcome, null));
    }

    [Fact(DisplayName = "104 D-43: an accepted resubmission of a Returned to Firm invoice (same firm and invoice number, same core record) is created with sprk_supersedesinvoice set to it")]
    public async Task Resubmission_OfAReturnedInvoice_IsLinked()
    {
        var (store, result) = await PersistWithEarlierAsync(EarlierInvoice(Earlier1, InvoiceStatusCodes.ReturnedToFirm, EarlierOld));

        result.Status.Should().Be(SubmissionPersistStatus.Committed);
        var invoice = Target(store.Transactions.Single()[0]);
        invoice.LogicalName.Should().Be("sprk_invoice");
        invoice.GetAttributeValue<EntityReference>("sprk_supersedesinvoice").Id.Should().Be(Earlier1);
        invoice.GetAttributeValue<EntityReference>("sprk_supersedesinvoice").LogicalName.Should().Be("sprk_invoice");
        store.EarlierInvoiceQueries.Should().ContainSingle("one read, app-only, before the transaction");
    }

    [Theory(DisplayName = "104 D-43 SEEDED: a Rejected (or any other non-Returned) most recent predecessor is NEVER linked")]
    [InlineData(InvoiceStatusCodes.Rejected)]
    [InlineData(InvoiceStatusCodes.Approved)]
    [InlineData(InvoiceStatusCodes.InReview)]
    [InlineData(InvoiceStatusCodes.Cancelled)]
    public async Task Resubmission_AfterANonReturnedInvoice_IsNotLinked(int status)
    {
        var (store, result) = await PersistWithEarlierAsync(EarlierInvoice(Earlier1, status, EarlierOld));

        result.Status.Should().Be(SubmissionPersistStatus.Committed);
        Target(store.Transactions.Single()[0]).Attributes.Should().NotContainKey("sprk_supersedesinvoice");
    }

    [Fact(DisplayName = "104 D-43: with no earlier invoice for the firm and number, nothing is linked (the ordinary first submission)")]
    public async Task FirstSubmission_IsNotLinked()
    {
        var (store, _) = await PersistWithEarlierAsync();

        Target(store.Transactions.Single()[0]).Attributes.Should().NotContainKey("sprk_supersedesinvoice");
    }

    [Fact(DisplayName = "104 D-43: the MOST RECENT earlier invoice decides - a Returned one after a Rejected one is linked; a Rejected one after a Returned one is not")]
    public async Task MostRecentEarlierInvoiceDecides()
    {
        var (afterRejected, _) = await PersistWithEarlierAsync(
            EarlierInvoice(Earlier1, InvoiceStatusCodes.Rejected, EarlierOld), EarlierInvoice(Earlier2, InvoiceStatusCodes.ReturnedToFirm, EarlierNew));
        Target(afterRejected.Transactions.Single()[0]).GetAttributeValue<EntityReference>("sprk_supersedesinvoice").Id.Should().Be(Earlier2);

        var (afterReturned, _) = await PersistWithEarlierAsync(
            EarlierInvoice(Earlier1, InvoiceStatusCodes.ReturnedToFirm, EarlierOld), EarlierInvoice(Earlier2, InvoiceStatusCodes.Rejected, EarlierNew));
        Target(afterReturned.Transactions.Single()[0]).Attributes.Should().NotContainKey("sprk_supersedesinvoice");
    }

    [Fact(DisplayName = "104 D-43 F1-b SEEDED: an AUTOMATIC rejection (Rejected, no approval row) newer than the Returned invoice does not hide it - the resubmission is linked to the Returned one")]
    public async Task AutomaticRejection_AfterAReturnedInvoice_DoesNotHideIt()
    {
        var (store, result) = await PersistWithEarlierAsync(
            EarlierInvoice(Earlier1, InvoiceStatusCodes.ReturnedToFirm, EarlierOld),
            EarlierInvoice(Earlier2, InvoiceStatusCodes.Rejected, EarlierNew, approval: false));

        result.Status.Should().Be(SubmissionPersistStatus.Committed);
        Target(store.Transactions.Single()[0]).GetAttributeValue<EntityReference>("sprk_supersedesinvoice").Id.Should().Be(Earlier1);
    }

    [Fact(DisplayName = "104 D-43 F1-b SEEDED: a HUMAN rejection (Rejected with its approval row) newer than the Returned invoice still blocks the link")]
    public async Task HumanRejection_AfterAReturnedInvoice_BlocksTheLink()
    {
        var (store, _) = await PersistWithEarlierAsync(
            EarlierInvoice(Earlier1, InvoiceStatusCodes.ReturnedToFirm, EarlierOld),
            EarlierInvoice(Earlier2, InvoiceStatusCodes.Rejected, EarlierNew, approval: true));

        Target(store.Transactions.Single()[0]).Attributes.Should().NotContainKey("sprk_supersedesinvoice");
    }

    [Fact(DisplayName = "104 D-43 F1-b: several automatic rejections are all walked past; with only automatic rejections before it, nothing is linked")]
    public async Task SeveralAutomaticRejections_AreWalkedPast()
    {
        var third = Guid.Parse("10400000-0000-4000-8000-000000000003");
        var (linked, _) = await PersistWithEarlierAsync(
            EarlierInvoice(Earlier1, InvoiceStatusCodes.ReturnedToFirm, EarlierOld),
            EarlierInvoice(Earlier2, InvoiceStatusCodes.Rejected, EarlierNew.AddDays(1), approval: false),
            EarlierInvoice(third, InvoiceStatusCodes.Rejected, EarlierNew.AddDays(2), approval: false));
        Target(linked.Transactions.Single()[0]).GetAttributeValue<EntityReference>("sprk_supersedesinvoice").Id.Should().Be(Earlier1);

        var (none, _) = await PersistWithEarlierAsync(
            EarlierInvoice(Earlier1, InvoiceStatusCodes.Rejected, EarlierOld, approval: false),
            EarlierInvoice(Earlier2, InvoiceStatusCodes.Rejected, EarlierNew, approval: false));
        Target(none.Transactions.Single()[0]).Attributes.Should().NotContainKey("sprk_supersedesinvoice");
    }

    [Fact(DisplayName = "104 D-43 (escalation 3): two Returned predecessors resolve to the most recent by created on - the chain case, deterministic")]
    public async Task TwoReturnedPredecessors_TheMostRecentIsLinked()
    {
        var (store, _) = await PersistWithEarlierAsync(
            EarlierInvoice(Earlier1, InvoiceStatusCodes.ReturnedToFirm, EarlierOld), EarlierInvoice(Earlier2, InvoiceStatusCodes.ReturnedToFirm, EarlierNew));

        Target(store.Transactions.Single()[0]).GetAttributeValue<EntityReference>("sprk_supersedesinvoice").Id.Should().Be(Earlier2);
    }

    [Fact(DisplayName = "104 D-43: another firm's invoice, or another invoice number, is never the predecessor")]
    public async Task OtherFirmOrNumber_IsNotLinked()
    {
        var (store, _) = await PersistWithEarlierAsync(
            EarlierInvoice(Earlier1, InvoiceStatusCodes.ReturnedToFirm, EarlierNew, firm: Guid.NewGuid()),
            EarlierInvoice(Earlier2, InvoiceStatusCodes.ReturnedToFirm, EarlierNew, number: "INV-101"));

        Target(store.Transactions.Single()[0]).Attributes.Should().NotContainKey("sprk_supersedesinvoice");
    }

    [Fact(DisplayName = "104 D-43 / 013: a Returned predecessor filed under ANOTHER core record is not linked (a supersedes link never crosses core records)")]
    public async Task PredecessorOnAnotherCore_IsNotLinked()
    {
        var (store, result) = await PersistWithEarlierAsync(
            EarlierInvoice(Earlier1, InvoiceStatusCodes.ReturnedToFirm, EarlierOld, core: "sprk_project", coreId: Project));

        result.Status.Should().Be(SubmissionPersistStatus.Committed, "the invoice is still accepted");
        Target(store.Transactions.Single()[0]).Attributes.Should().NotContainKey("sprk_supersedesinvoice");
    }

    [Fact(DisplayName = "104 D-43 / 013: a predecessor naming no single core record is not linked")]
    public async Task PredecessorWithNoSingleCore_IsNotLinked()
    {
        var both = EarlierInvoice(Earlier1, InvoiceStatusCodes.ReturnedToFirm, EarlierOld);
        both["sprk_project"] = new EntityReference("sprk_project", Project);
        var (store, _) = await PersistWithEarlierAsync(both);

        Target(store.Transactions.Single()[0]).Attributes.Should().NotContainKey("sprk_supersedesinvoice");
    }

    [Fact(DisplayName = "104 D-43: an automatic rejection is not an accepted resubmission - it is never linked, and reads no predecessor")]
    public async Task AutoRejected_IsNeverLinked()
    {
        var harness = new ProcessorHarness { Rules = [InvoiceSubmissionProcessorTests.InvoiceAgeReject()] };
        harness.Lines = [InvoiceSubmissionProcessorTests.FeeLine(date: new DateOnly(2026, 1, 20))];
        var outcome = await harness.RunAsync();
        outcome.Kind.Should().Be(SubmissionEvaluationKind.AutoRejected);
        var store = new Store();
        store.EarlierInvoices.Add(EarlierInvoice(Earlier1, InvoiceStatusCodes.ReturnedToFirm, EarlierOld));

        var result = await store.Build().PersistAsync(outcome, null);

        result.Status.Should().Be(SubmissionPersistStatus.Committed);
        Target(store.Transactions.Single()[0]).Attributes.Should().NotContainKey("sprk_supersedesinvoice");
        store.EarlierInvoiceQueries.Should().BeEmpty();
    }

    [Fact(DisplayName = "104 D-43: a fault reading the predecessor is a Retry with a stable code and NOTHING is persisted (a missed link would be permanent)")]
    public async Task PredecessorReadFault_IsARetry_AndPersistsNothing()
    {
        var store = new Store { EarlierInvoiceFault = new HttpRequestException("dataverse down") };
        var outcome = await new ProcessorHarness().RunAsync();

        var result = await store.Build().PersistAsync(outcome, null);

        result.Status.Should().Be(SubmissionPersistStatus.Retry);
        result.ReasonCode.Should().Be(InvoiceSubmissionPersister.SupersedesReadFailedCode);
        store.Transactions.Should().BeEmpty();
    }

    // ── harness ──

    private static Entity Target(OrganizationRequest request) => request switch
    {
        CreateRequest c => c.Target,
        UpdateRequest u => u.Target,
        _ => throw new InvalidOperationException(request.GetType().Name),
    };

    private static string Describe(OrganizationRequest request) =>
        $"{request.GetType().Name.Replace("Request", string.Empty)} {Target(request).LogicalName}";

    private sealed class CapturingLogger : ILogger<InvoiceSubmissionPersister>
    {
        public List<(LogLevel Level, string Message)> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Entries.Add((logLevel, formatter(state, exception)));
    }

    // ── Task 094 (model 9.1 steps 3-5): a Submit Invoice SOURCE document is checked on its live row, COPIED (never linked, re-owned or
    // re-shared), guarded at the version its copy was staged from, and checked again after the commit by the commit gate ──

    private static readonly Guid SourceSubmission = InvoiceSubmissionService.ExistingDocumentSubmissionIdFor(Document);
    private static readonly Guid SourceInvoice = InvoiceSubmissionPersister.InvoiceIdFor(SourceSubmission);
    private static readonly Guid OtherMatter = Guid.Parse("09400000-0000-4000-8000-0000000000a9");

    /// <summary>
    /// The outcome as the job produces it for a Submit Invoice of <see cref="Document"/>: the source-document kind (its id derived from the
    /// document) and the copy the job staged at the document's current version (<see cref="Store.StageSourceCopy"/>).
    /// </summary>
    private static SubmissionEvaluationOutcome AsSource(SubmissionEvaluationOutcome outcome, Store store) => outcome with
    {
        SubmissionId = SourceSubmission,
        Submission = outcome.Submission! with { SubmissionId = SourceSubmission, DocumentId = Document, FileSource = SubmissionFileSource.SourceDocument },
        StagedFiles = [store.StageSourceCopy()],
    };

    [Fact(DisplayName = "094 fix round F1-1 (must fire; restores 092's rule): an outcome naming a source document its submission was not created for is Refused document_unavailable - nothing read, owned or written")]
    public async Task Source_DocumentItsSubmissionWasNotCreatedFor_IsRefused_NothingWritten()
    {
        var store = new Store();
        var outcome = await new ProcessorHarness().RunAsync();
        outcome = outcome with
        {
            Submission = outcome.Submission! with { DocumentId = Document, FileSource = SubmissionFileSource.SourceDocument },
            StagedFiles = [store.StageSourceCopy()],
        };

        var result = await store.Build().PersistAsync(outcome, null);

        result.Status.Should().Be(SubmissionPersistStatus.Refused);
        result.ReasonCode.Should().Be(SubmissionReasonCodes.DocumentUnavailable);
        store.DocumentReads.Should().BeEmpty();
        store.Transactions.Should().BeEmpty();
        store.OwnerContexts.Should().BeEmpty();
    }

    [Fact(DisplayName = "094 happy path: a source submission commits invoice, the copy's Stored File row, lines, approval, the guard and the submission in ONE transaction; the copy ends Servable; nothing links the source")]
    public async Task Source_CommitsTheCopy_ServableAfterTheGate_NothingLinksTheSource()
    {
        var store = new Store();
        var outcome = AsSource(await new ProcessorHarness().RunAsync(), store);

        var result = await store.Build().PersistAsync(outcome, "corr-094");

        result.Status.Should().Be(SubmissionPersistStatus.Committed);
        store.Transactions.Single().Select(Describe).Should().Equal(
            "Create sprk_invoice", "Create sprk_storedfile", "Create sprk_billingevent", "Create sprk_invoiceapproval", "Update sprk_document",
            "Update sprk_invoicesubmission");
        // Step 3 reads the live row (version, link, review status) and runs the source check (its filing chain) before anything is built;
        // step 5 (the gate) runs the source check again after the commit.
        store.DocumentReads.Count(c => c.Contains("versionnumber")).Should().Be(1, "the version is read once, at step 3");
        store.DocumentReads.Count(c => c.Contains("sprk_relatedmatter")).Should().Be(2, "the source check runs at step 3 and again at step 5");

        var file = store.Transactions.Single().OfType<CreateRequest>().Single(c => c.Target.LogicalName == StoredFileSchema.Entity).Target;
        file.Id.Should().Be(StoredFileIds.ForSourceVersion(SourceSubmission, 7));
        file.GetAttributeValue<OptionSetValue>(StoredFileSchema.Purpose).Value.Should().Be((int)StoredFilePurpose.InvoicePdf);
        file.GetAttributeValue<bool>(StoredFileSchema.FirmVisible).Should().BeFalse("owner K: a copy is never firm-visible");
        file.GetAttributeValue<EntityReference>(StoredFileSchema.SourceDocument).Id.Should().Be(Document);
        file.GetAttributeValue<string>(StoredFileSchema.SourceVersion).Should().Be("7");
        file.GetAttributeValue<string>(StoredFileSchema.SourceSha256).Should().Be(store.SourceCopy!.Spec.SourceSha256);
        store.CopyStatus.Should().Be(StoredFileStatus.Servable, "the gate flipped it after the re-run passed");
        store.FileStatusAtTotals.Should().ContainSingle();

        // The guard is the source's ONE request: conditional on the staged version, and NO link, owner or share write.
        var guard = store.Transactions.Single().OfType<UpdateRequest>().Single(u => u.Target.LogicalName == "sprk_document");
        guard.ConcurrencyBehavior.Should().Be(ConcurrencyBehavior.IfRowVersionMatches);
        guard.Target.RowVersion.Should().Be("7", "the version the copy was staged from");
        guard.Target.Id.Should().Be(Document);
        guard.Target.Attributes.Keys.Should().Equal(new[] { "sprk_invoicereviewstatus" }, "the guard writes nothing to sprk_invoice, the owner or the shares");
        guard.Target["sprk_invoicereviewstatus"].Should().BeNull("written back as read (the document has no decision yet)");
        store.Transactions.Single().OfType<CreateRequest>().Single(c => c.Target.LogicalName == "sprk_invoice").Target.Attributes
            .Should().NotContainKey(InvoiceSubmissionPersister.InvoiceDocument, "the invoice no longer links a document");
        store.Isolation.OwnerWrites.Should().BeEmpty("the source is never re-owned");
    }

    // ── Task 118b-2: the from-document intake's supporting documents, staged by the REAL intake into this store's file store, committed here ──

    private static readonly Guid SupportingA = Guid.Parse("118b0000-0000-4000-8000-0000000002a1");
    private static readonly Guid SupportingB = Guid.Parse("118b0000-0000-4000-8000-0000000002b1");

    private static byte[] SupportingBytes(Guid id) => System.Text.Encoding.ASCII.GetBytes("supporting " + id.ToString("N"));

    /// <summary>Runs the REAL from-document intake for <see cref="Document"/> naming <paramref name="supporting"/>, staging into <paramref name="store"/>'s file store.</summary>
    private static async Task StageSupportingThroughTheIntakeAsync(Store store, params Guid[] supporting)
    {
        var intake = new InvoiceSubmissionServiceTests.Harness
        {
            Files = store.Files,
            ExistingDocument = new Entity("sprk_document", Document) { ["sprk_graphdriveid"] = "b!drive", ["sprk_graphitemid"] = "item-118b" },
        };
        var outcome = await intake.Build().SubmitExistingDocumentAsync(new InvoiceSubmissionRequest
        {
            FirmId = InvoiceSubmissionServiceTests.FirmId,
            CoreRecord = new InvoiceCoreRecord(InvoiceCoreRecordKind.Matter, InvoiceSubmissionServiceTests.MatterId),
            Channel = InvoiceSubmissionChannel.Internal,
            FirmInvoiceNumber = "INV-100",
            ExistingDocumentId = Document,
            SupportingDocumentIds = supporting,
            ReadSupportingDocument = (id, _, _) => Task.FromResult(new SourceDocumentFile(
                SourceDocumentFileOutcome.Read, SupportingBytes(id), Version: 4, MimeType: "application/vnd.ms-excel", FileName: "Timesheet.XLS")),
        }, CancellationToken.None);
        outcome.Receipt!.SubmissionId.Should().Be(SourceSubmission);
    }

    [Fact(DisplayName = "118b-2 (acceptance: two readable supporting documents): Accepted - the invoice has 1 Invoice PDF (the job's copy) and 2 Supporting Stored Files, each with sprk_sourcedocument its own document, in the ONE transaction; every file ends Servable after the gate re-ran each source")]
    public async Task Source_WithTwoSupportingDocuments_CommitsOneInvoicePdfAndTwoSupporting_EachWithItsSourceDocument()
    {
        var store = new Store();
        await StageSupportingThroughTheIntakeAsync(store, SupportingB, SupportingA);
        var outcome = AsSource(await new ProcessorHarness().RunAsync(), store);

        var result = await store.Build().PersistAsync(outcome, null);

        result.Status.Should().Be(SubmissionPersistStatus.Committed);
        store.Transactions.Single().Select(Describe).Should().Equal(
            "Create sprk_invoice", "Create sprk_storedfile", "Create sprk_storedfile", "Create sprk_storedfile", "Create sprk_billingevent",
            "Create sprk_invoiceapproval", "Update sprk_document", "Update sprk_invoicesubmission");
        var files = store.Transactions.Single().OfType<CreateRequest>().Where(c => c.Target.LogicalName == StoredFileSchema.Entity).Select(c => c.Target).ToList();
        files.Count(f => f.GetAttributeValue<OptionSetValue>(StoredFileSchema.Purpose).Value == (int)StoredFilePurpose.InvoicePdf).Should().Be(1);
        var supporting = files.Where(f => f.GetAttributeValue<OptionSetValue>(StoredFileSchema.Purpose).Value == (int)StoredFilePurpose.InvoiceSupportingFile).ToList();
        supporting.Select(f => f.Id).Should().Equal(
            InvoiceSubmissionPersister.DocumentPartFileId(SourceSubmission, 1), InvoiceSubmissionPersister.DocumentPartFileId(SourceSubmission, 2));
        supporting.Select(f => f.GetAttributeValue<EntityReference>(StoredFileSchema.SourceDocument).Id).Should().Equal(SupportingA, SupportingB);
        files.Single(f => f.GetAttributeValue<OptionSetValue>(StoredFileSchema.Purpose).Value == (int)StoredFilePurpose.InvoicePdf)
            .GetAttributeValue<EntityReference>(StoredFileSchema.SourceDocument).Id.Should().Be(Document);
        foreach (var (row, id) in supporting.Zip(new[] { SupportingA, SupportingB }))
        {
            row.GetAttributeValue<EntityReference>("sprk_invoice").Id.Should().Be(SourceInvoice);
            row.GetAttributeValue<bool>(StoredFileSchema.FirmVisible).Should().BeFalse();
            row.GetAttributeValue<string>(StoredFileSchema.SourceVersion).Should().Be("4");
            row.GetAttributeValue<string>(StoredFileSchema.SourceSha256).Should().Be(Sha(SupportingBytes(id)));
            row.GetAttributeValue<string>(StoredFileSchema.Name).Should().MatchRegex(@"^INV-100\.2-[12]\.xls$", "the tracking number and the part number, never the source's name");
            row.GetAttributeValue<EntityReference>(RecordCreatorPerson.Column).Id.Should().Be(Submitter);
        }

        store.Files.Dataverse.Rows.Values.Select(r => (StoredFileStatus)r.GetAttributeValue<OptionSetValue>(StoredFileSchema.Status).Value)
            .Should().HaveCount(3).And.OnlyContain(s => s == StoredFileStatus.Servable, "the gate re-ran each file's own source and flipped every file");
    }

    [Fact(DisplayName = "118b review (must not fire, the limit): 49 supporting documents (50 files with the invoice document: the commit gate's MaxFiles) are staged by the intake and committed - Accepted, 49 Supporting rows, every file Servable; the reader and the gate agree on the limit")]
    public async Task Source_With49SupportingDocuments_CommitsWithinTheGatesLimitOf50()
    {
        var store = new Store();
        var ids = Enumerable.Range(1, SubmissionCommitGate.MaxFiles - 1).Select(i => new Guid($"118b0000-0000-4000-8000-{i:D12}")).ToArray();
        await StageSupportingThroughTheIntakeAsync(store, ids);
        var outcome = AsSource(await new ProcessorHarness().RunAsync(), store);

        var result = await store.Build().PersistAsync(outcome, null);

        result.Status.Should().Be(SubmissionPersistStatus.Committed);
        var files = store.Transactions.Single().OfType<CreateRequest>().Where(c => c.Target.LogicalName == StoredFileSchema.Entity).Select(c => c.Target).ToList();
        files.Should().HaveCount(SubmissionCommitGate.MaxFiles, "the invoice document's copy and 49 supporting copies");
        files.Count(f => f.GetAttributeValue<OptionSetValue>(StoredFileSchema.Purpose).Value == (int)StoredFilePurpose.InvoiceSupportingFile).Should().Be(ids.Length);
        files.Where(f => f.GetAttributeValue<OptionSetValue>(StoredFileSchema.Purpose).Value == (int)StoredFilePurpose.InvoiceSupportingFile)
            .Select(f => f.GetAttributeValue<EntityReference>(StoredFileSchema.SourceDocument).Id).Should().BeEquivalentTo(ids);
        store.Files.Dataverse.Rows.Values.Select(r => (StoredFileStatus)r.GetAttributeValue<OptionSetValue>(StoredFileSchema.Status).Value)
            .Should().HaveCount(SubmissionCommitGate.MaxFiles).And.OnlyContain(s => s == StoredFileStatus.Servable);
    }

    [Theory(DisplayName = "118b-2 (must fire): supporting parts that do not read back as the first part lists them (a part missing, the list not 1..N) are Refused file_unservable before any write")]
    [InlineData("missing")]
    [InlineData("list")]
    public async Task Source_SupportingPartsDoNotReadBack_IsRefused_NoTransaction(string fault)
    {
        var store = new Store();
        await StageSupportingThroughTheIntakeAsync(store, SupportingA, SupportingB);
        var parent = new StoredFileParent(StoredFileParentKind.Invoice, SourceInvoice);
        var container = StoredFileSchema.ContainerOf(StoredFilePurpose.InvoiceSupportingFile);
        if (fault == "missing")
        {
            await store.Files.Gateway.DeleteIfExistsAsync(container,
                StoredFileBlobName.Build(store.Files.TenantId, parent, InvoiceSubmissionPersister.DocumentPartFileId(SourceSubmission, 2)), ifMatch: null, CancellationToken.None);
        }
        else
        {
            store.Files.Gateway.Get(container, StoredFileBlobName.Build(store.Files.TenantId, parent, InvoiceSubmissionPersister.DocumentPartFileId(SourceSubmission, 1)))!
                .Metadata[StoredFileBlobs.MetadataEmlParts] = "1,3";
        }

        var outcome = AsSource(await new ProcessorHarness().RunAsync(), store);
        var result = await store.Build().PersistAsync(outcome, null);

        result.Status.Should().Be(SubmissionPersistStatus.Refused);
        result.ReasonCode.Should().Be(SubmissionReasonCodes.FileUnservable);
        store.Transactions.Should().BeEmpty();
    }

    [Fact(DisplayName = "094: the guard writes the review status back exactly as the check read it (a value-preserving write) at the staged version")]
    public async Task Source_Guard_WritesTheReviewStatusBackAsRead()
    {
        var store = new Store
        {
            DocumentRow = new Entity("sprk_document", Document)
            {
                ["sprk_invoicereviewstatus"] = new OptionSetValue(InvoiceReviewService.ReviewStatusConfirmedInvoice),
            },
            DocumentVersion = 42,
        };
        var outcome = AsSource(await new ProcessorHarness().RunAsync(), store);

        (await store.Build().PersistAsync(outcome, null)).Status.Should().Be(SubmissionPersistStatus.Committed);

        var guard = store.Transactions.Single().OfType<UpdateRequest>().Single(u => u.Target.LogicalName == "sprk_document");
        guard.Target.RowVersion.Should().Be("42");
        guard.Target.GetAttributeValue<OptionSetValue>("sprk_invoicereviewstatus").Value.Should().Be(InvoiceReviewService.ReviewStatusConfirmedInvoice);
        guard.Target.Attributes.Should().NotContainKey("sprk_invoice");
    }

    /// <summary>What another writer does to the document between the persister's check and its transaction.</summary>
    public static TheoryData<string, string> ChangesBeforeTheCommit => new()
    {
        { "filed under another invoice", InvoiceSubmissionErrors.DocumentAlreadyInvoiced },
        { "rejected as not an invoice", InvoiceSubmissionPersister.DocumentRejectedCode },
        { "deleted", InvoiceSubmissionErrors.DocumentNotFound },
    };

    [Theory(DisplayName = "094 step 4: a filing, a reject or a delete between the check and the commit rolls the transaction back (the guard) and is refused in the same delivery: no invoice, the staged copy deleted")]
    [MemberData(nameof(ChangesBeforeTheCommit))]
    public async Task Source_ChangeBetweenTheCheckAndTheCommit_RollsBack_AndIsRefused(string change, string expectedCode)
    {
        var store = new Store
        {
            BeforeTransaction = s =>
            {
                switch (change)
                {
                    case "filed under another invoice":
                        s.DocumentRow = new Entity("sprk_document", Document) { ["sprk_invoice"] = new EntityReference("sprk_invoice", Guid.NewGuid()) };
                        break;
                    case "rejected as not an invoice":
                        s.DocumentRow = new Entity("sprk_document", Document)
                        {
                            ["sprk_invoicereviewstatus"] = new OptionSetValue(InvoiceReviewService.ReviewStatusRejectedNotInvoice),
                        };
                        break;
                    default:
                        s.DocumentDeleted = true;
                        break;
                }

                s.DocumentVersion++;
            },
        };
        var outcome = AsSource(await new ProcessorHarness().RunAsync(), store);

        var result = await store.Build().PersistAsync(outcome, null);

        result.Status.Should().Be(SubmissionPersistStatus.Refused, "the job marks the submission Failed: no invoice exists");
        result.ReasonCode.Should().Be(expectedCode);
        result.InvoiceId.Should().BeNull();
        store.Transactions.Should().ContainSingle("the one transaction was sent and rolled back by the guard");
        store.Submission.GetAttributeValue<EntityReference>("sprk_invoice").Should().BeNull("nothing committed: the submission links no invoice");
        store.TotalsCalls.Should().BeEmpty();
        store.CopyBlobExists.Should().BeFalse("a staged copy no commit wrote a row for is deleted");
    }

    [Fact(DisplayName = "094 step 4 (must fire): a source write between staging and the commit faults the guard: SourceChanged (the job re-stages under the new version), nothing committed, the staged copy deleted")]
    public async Task Source_UnrelatedWriteBetweenTheCheckAndTheCommit_IsSourceChanged()
    {
        var store = new Store { BeforeTransaction = s => s.DocumentVersion++ };
        var outcome = AsSource(await new ProcessorHarness().RunAsync(), store);

        var result = await store.Build().PersistAsync(outcome, null);

        result.Status.Should().Be(SubmissionPersistStatus.SourceChanged);
        result.ReasonCode.Should().Be(SubmissionReasonCodes.SourceChanged);
        result.InvoiceId.Should().BeNull();
        store.DocumentReads.Count(c => c.Contains("versionnumber")).Should().Be(2, "the check, then the re-check after the rolled-back transaction");
        store.DocumentReads.Count(c => c.Contains("sprk_relatedmatter")).Should().Be(2, "each runs the source check");
        store.Submission.GetAttributeValue<EntityReference>("sprk_invoice").Should().BeNull();
        store.CopyBlobExists.Should().BeFalse();
    }

    [Fact(DisplayName = "094 step 3 (must fire): a source whose live version is not the staged one is SourceChanged before anything is built; no transaction")]
    public async Task Source_LiveVersionIsNotTheStagedOne_IsSourceChanged_NoTransaction()
    {
        var store = new Store();
        var outcome = AsSource(await new ProcessorHarness().RunAsync(), store);
        store.DocumentVersion = 8; // a write after the job staged its copy at 7

        var result = await store.Build().PersistAsync(outcome, null);

        result.Status.Should().Be(SubmissionPersistStatus.SourceChanged);
        store.Transactions.Should().BeEmpty();
        store.OwnerContexts.Should().BeEmpty();
        store.CopyBlobExists.Should().BeFalse();
    }

    [Fact(DisplayName = "094 step 4 (must fire): a transaction fault that is not the guard is the transaction's Retry, and the staged copy is deleted")]
    public async Task Source_OtherTransactionFault_IsRetry_StagedCopyDeleted()
    {
        var store = new Store { TransactionFault = new DataverseTransactionException("boom", failedRequestIndex: 0, outcomeUnknown: false, null) };
        var outcome = AsSource(await new ProcessorHarness().RunAsync(), store);

        var result = await store.Build().PersistAsync(outcome, null);

        result.Status.Should().Be(SubmissionPersistStatus.Retry);
        result.ReasonCode.Should().Be(InvoiceSubmissionPersister.TransactionFailedCode);
        store.CopyBlobExists.Should().BeFalse("a transaction failure deletes the staged blob");
    }

    [Fact(DisplayName = "094 step 4 (must not fire): an outcome-unknown transaction that did not link keeps the staged copy (the commit may yet be proved)")]
    public async Task Source_OutcomeUnknown_NotLinked_KeepsTheStagedCopy()
    {
        var store = new Store { TransactionFault = new DataverseTransactionException("timeout", failedRequestIndex: -1, outcomeUnknown: true, null) };
        var outcome = AsSource(await new ProcessorHarness().RunAsync(), store);

        var result = await store.Build().PersistAsync(outcome, null);

        result.Status.Should().Be(SubmissionPersistStatus.Retry);
        result.ReasonCode.Should().Be(InvoiceSubmissionPersister.TransactionOutcomeUnknownCode);
        store.CopyBlobExists.Should().BeTrue();
    }

    [Fact(DisplayName = "094 step 5 (must fire): the source re-filed to another core record between the commit and the re-run is undone - Stored File blob and row, approval, lines, invoice deleted in that order; the four columns cleared; Failed with the note; no totals")]
    public async Task Source_RefiledAfterTheCommit_IsUndone()
    {
        var store = new Store
        {
            AfterCommit = s => s.DocumentRow = new Entity("sprk_document", Document) { ["sprk_matter"] = new EntityReference("sprk_matter", OtherMatter) },
        };
        store.Submission[InvoiceSubmissionPersister.SubmissionCorrelationId] = "corr-intake";
        store.Submission["sprk_ponumber"] = "PO-9";
        var outcome = AsSource(await new ProcessorHarness().RunAsync(), store);

        var result = await store.Build().PersistAsync(outcome, null);

        result.Status.Should().Be(SubmissionPersistStatus.Undone);
        result.ReasonCode.Should().Be(SubmissionReasonCodes.SourceCheckFailed);
        result.UndoHeld.Should().BeFalse();
        result.InvoiceId.Should().Be(SourceInvoice);
        store.TotalsCalls.Should().BeEmpty("nothing runs after a failed step 5");
        ShouldBeUndone(store, SubmissionReasonCodes.SourceCheckFailed, store.SourceCopy!.Spec.FileId);
        store.Submission.GetAttributeValue<string>(InvoiceSubmissionPersister.SubmissionCorrelationId).Should().Be("corr-intake", "the correlation is kept");
    }

    [Fact(DisplayName = "094 step 5 (must not fire): the source still filed under the core record only passes the re-run, so nothing is undone")]
    public async Task Source_StillFiledHere_IsNotUndone()
    {
        var store = new Store
        {
            AfterCommit = s => s.DocumentRow = new Entity("sprk_document", Document) { ["sprk_matter"] = new EntityReference("sprk_matter", Matter) },
        };
        var outcome = AsSource(await new ProcessorHarness().RunAsync(), store);

        (await store.Build().PersistAsync(outcome, null)).Status.Should().Be(SubmissionPersistStatus.Committed);

        store.Deletes.Should().BeEmpty();
        store.CopyStatus.Should().Be(StoredFileStatus.Servable);
    }

    /// <summary>
    /// Task 094: the undo's end state - every row of the commit gone in order, the four columns cleared, Failed with the code and note. Fix round
    /// (undo order): the approval first, then the lines, then the file blobs, then the Stored File rows AND the invoice in one transaction - so no
    /// state of the undo leaves the invoice without its file row (the external visibility rule reads an invoice with no source file as visible).
    /// </summary>
    private static void ShouldBeUndone(Store store, string reasonCode, Guid fileId)
    {
        store.Files.Dataverse.Rows.Should().NotContainKey(fileId, "the Stored File row is deleted");
        store.InvoiceExists.Should().BeFalse();
        store.CopyBlobExists.Should().BeFalse("the file's blob is deleted before its row");
        store.Deletes.Select(d => d.Table).Should().StartWith(["sprk_invoiceapproval"]).And.EndWith("sprk_invoice",
            "the approval first (its invoice lookup is required), then the lines, then the file rows and the invoice");
        store.Deletes.Where(d => d.Table == "sprk_billingevent").Should().NotBeEmpty();
        store.Deletes.Where(d => d.Table is "sprk_invoiceapproval" or "sprk_billingevent").Should().OnlyContain(d => d.FilesLeft > 0,
            "the file row stays until the transaction that deletes the invoice");
        var undo = store.UndoTransactions.Should().ContainSingle("the file rows and the invoice go in one transaction").Subject;
        undo.Select(d => d.Target.LogicalName).Should().Equal(StoredFileSchema.Entity, "sprk_invoice");
        undo[0].Target.Id.Should().Be(fileId);
        store.Submission.GetAttributeValue<OptionSetValue>(InvoiceSubmissionPersister.SubmissionStatus).Value.Should().Be((int)InvoiceSubmissionStatus.Failed);
        store.Submission.GetAttributeValue<string>(InvoiceSubmissionPersister.SubmissionReasonCode).Should().Be(reasonCode);
        store.Submission.Attributes.Should().NotContainKey(InvoiceSubmissionPersister.SubmissionInvoice);
        store.Submission.Attributes.Should().NotContainKey(InvoiceSubmissionPersister.SubmissionFindingsJson);
        store.Submission.Attributes.Should().NotContainKey("sprk_firminvoicenumber");
        store.Submission.Attributes.Should().NotContainKey("sprk_ponumber");
        store.Submission.GetAttributeValue<string>(InvoiceSubmissionPersister.SubmissionAdminAttention).Should().Contain(AdminAttentionText.UndoneNote(reasonCode));
        // Step A's filing is kept: the undo deletes only the commit's rows (the Dataverse here is a strict mock, so any write to the
        // communication or the source document would throw), and the note says the filing stays.
        store.Deletes.Select(d => d.Table).Should().NotContain(["sprk_communication", "sprk_document"]);
        AdminAttentionText.UndoneNote(reasonCode).Should().Contain("a filing of its source communication made at submission is kept");
    }

    [Fact(DisplayName = "094 copy rule end to end: the copy a Submit Invoice committed is served on 090's download route to a caller with Read on the invoice and the source; once that caller loses Read on the source document it is the uniform 404")]
    public async Task CopyRule_EndToEnd_LosingReadOnTheSource_RefusesTheCopy()
    {
        var store = new Store();
        var outcome = AsSource(await new ProcessorHarness().RunAsync(), store);
        (await store.Build().PersistAsync(outcome, "corr-094")).Status.Should().Be(SubmissionPersistStatus.Committed);
        var copy = store.SourceCopy!;
        store.CopyStatus.Should().Be(StoredFileStatus.Servable);
        // The malware scan's verdict on the staged blob (Defender tags it after the write).
        store.Files.Gateway.Get(copy.Blob.Container, copy.Blob.BlobPath)!.Tags = StoredFileRig.CleanTags(store.Files.Gateway.Now.AddMinutes(1));
        await using var host = await Sprk.Bff.Api.Tests.Api.Finance.StoredFileEndpointsTests.Host.StartAsync(rig: store.Files);
        store.Files.Probe.Grant("sprk_invoices", SourceInvoice, AccessRights.Read);
        store.Files.Probe.Grant("sprk_documents", Document, AccessRights.Read);
        var url = $"/api/finance/files/{copy.Spec.FileId}/content";

        var served = await host.SendAsync(url);

        served.StatusCode.Should().Be(System.Net.HttpStatusCode.OK, await served.Content.ReadAsStringAsync());
        (await served.Content.ReadAsStringAsync()).Should().Be("%PDF-1.7 source copy");

        // The caller loses Read on the source document (re-filed, unshared): the copy follows the source, never the invoice alone.
        store.Files.Probe.Grant("sprk_documents", Document, AccessRights.None);
        var storageCalls = store.Files.Gateway.StorageCalls;

        var refused = await host.SendAsync(url);

        refused.StatusCode.Should().Be(System.Net.HttpStatusCode.NotFound);
        store.Files.Gateway.StorageCalls.Should().Be(storageCalls, "refused before any storage read");
        store.Files.Probe.Calls.Should().Contain(c => c.Set == "sprk_documents" && c.Id == Document && c.Token == "caller-token");
    }

    // ── 094: the commit gate itself (model 9.1 steps 5-6; uac-r2 conditions 1 and 3), over the same Dataverse, file store and isolation ──

    [Fact(DisplayName = "094 step 5 (uac-r2 condition 1, must fire): a re-run that cannot be made (the copy's roots unreadable) is a failure - undone source_check_failed, never a pass or a retry")]
    public async Task Gate_ReRunCannotBeMade_IsUndone()
    {
        var store = new Store { AfterCommit = s => s.Isolation.FailingQueriesOf("sprk_invoice") };
        var outcome = AsSource(await new ProcessorHarness().RunAsync(), store);

        var result = await store.Build().PersistAsync(outcome, null);

        result.Status.Should().Be(SubmissionPersistStatus.Undone);
        result.ReasonCode.Should().Be(SubmissionReasonCodes.SourceCheckFailed);
        store.TotalsCalls.Should().BeEmpty();
        ShouldBeUndone(store, SubmissionReasonCodes.SourceCheckFailed, store.SourceCopy!.Spec.FileId);
    }

    [Fact(DisplayName = "094 step 5 (must fire): an invoice whose file row is gone after the commit is undone file_unservable (none is never a pass)")]
    public async Task Gate_NoFile_IsUndone_FileUnservable()
    {
        var store = new Store { AfterCommit = s => s.Files.Dataverse.Rows.TryRemove(s.SourceCopy!.Spec.FileId, out _) };
        var outcome = AsSource(await new ProcessorHarness().RunAsync(), store);

        var result = await store.Build().PersistAsync(outcome, null);

        result.Status.Should().Be(SubmissionPersistStatus.Undone);
        result.ReasonCode.Should().Be(SubmissionReasonCodes.FileUnservable);
        store.Submission.GetAttributeValue<OptionSetValue>(InvoiceSubmissionPersister.SubmissionStatus).Value.Should().Be((int)InvoiceSubmissionStatus.Failed);
        store.Submission.Attributes.Should().NotContainKey(InvoiceSubmissionPersister.SubmissionInvoice);
        // Known limit (recorded in the 094 notes): the undo finds files by their rows, so a blob whose row another writer deleted is left
        // for the orphan sweep (StoredFileReconcileJob, disabled). It is not servable: nothing can reach a blob without its row.
        store.CopyBlobExists.Should().BeTrue();
    }

    [Fact(DisplayName = "094 step 6 (must not fire): once a file is Servable the re-run is skipped - a resume after the source moved neither re-checks nor undoes")]
    public async Task Gate_AFileAlreadyServable_SkipsTheReRun()
    {
        var store = new Store();
        var outcome = AsSource(await new ProcessorHarness().RunAsync(), store);
        (await store.Build().PersistAsync(outcome, null)).Status.Should().Be(SubmissionPersistStatus.Committed);
        var checks = store.DocumentReads.Count(c => c.Contains("sprk_relatedmatter"));
        store.DocumentRow = new Entity("sprk_document", Document) { ["sprk_matter"] = new EntityReference("sprk_matter", OtherMatter) };

        var again = await store.Gate!.RunAsync(SourceSubmission, CancellationToken.None);

        again.Should().Be(SubmissionCommitGateResult.Passed);
        store.DocumentReads.Count(c => c.Contains("sprk_relatedmatter")).Should().Be(checks, "step 5 ran and flipped in the earlier run; never twice");
        store.Deletes.Should().BeEmpty();
        store.CopyStatus.Should().Be(StoredFileStatus.Servable);
    }

    [Fact(DisplayName = "094 (uac-r2 condition 3): the compensation is idempotent - a second run after a complete undo deletes nothing, writes nothing and answers complete")]
    public async Task Gate_Compensation_IsIdempotent()
    {
        var store = new Store
        {
            AfterCommit = s => s.DocumentRow = new Entity("sprk_document", Document) { ["sprk_matter"] = new EntityReference("sprk_matter", OtherMatter) },
        };
        var outcome = AsSource(await new ProcessorHarness().RunAsync(), store);
        (await store.Build().PersistAsync(outcome, null)).Status.Should().Be(SubmissionPersistStatus.Undone);
        var deletes = store.Deletes.Count;
        var attention = store.Submission.GetAttributeValue<string>(InvoiceSubmissionPersister.SubmissionAdminAttention);

        (await store.Gate!.CompensateAsync(SourceSubmission, CancellationToken.None)).Should().BeTrue();

        store.Deletes.Should().HaveCount(deletes);
        store.Submission.GetAttributeValue<string>(InvoiceSubmissionPersister.SubmissionAdminAttention).Should().Be(attention);
        ShouldBeUndone(store, SubmissionReasonCodes.SourceCheckFailed, store.SourceCopy!.Spec.FileId);
    }

    [Fact(DisplayName = "094 (must not fire): the compensation of a submission that never committed (no link, no findings, no row) clears nothing - its firm invoice number is kept")]
    public async Task Gate_Compensation_WithoutACommit_ClearsNothing()
    {
        var store = new Store();
        store.Build();
        store.Submission["sprk_firminvoicenumber"] = "INV-100";
        store.Submission["sprk_ponumber"] = "PO-1";

        (await store.Gate!.CompensateAsync(InvoiceSubmissionPersisterTests.Submission, CancellationToken.None)).Should().BeTrue();

        store.Deletes.Should().BeEmpty();
        store.Submission.GetAttributeValue<string>("sprk_firminvoicenumber").Should().Be("INV-100");
        store.Submission.GetAttributeValue<string>("sprk_ponumber").Should().Be("PO-1");
    }

    [Fact(DisplayName = "095d-1b (uac-r2): the firm invoice number is an access column refused to the generic writers, and the commit gate's undo still clears it")]
    public async Task Gate_Undo_StillClearsTheFirmInvoiceNumber_AfterItIsListedInAccessColumns()
    {
        // The listing refuses the app-only GENERIC writers (output mapping, Update Record node, field mapping, Repair). The undo is a typed
        // writer on IGenericEntityService and asks no refusal list, so it must still clear the column.
        InheritedAccessPermission.RefuseAppOnlyWrite(TrackingNumberAllocator.SubmissionEntity, [TrackingNumberAllocator.FirmInvoiceNumberColumn])
            .Should().NotBeNull("095d-1b lists sprk_firminvoicenumber in AccessColumns");

        var store = new Store
        {
            AfterCommit = s => s.DocumentRow = new Entity("sprk_document", Document) { ["sprk_matter"] = new EntityReference("sprk_matter", OtherMatter) },
        };
        store.Submission[TrackingNumberAllocator.FirmInvoiceNumberColumn] = "INV-100";
        var outcome = AsSource(await new ProcessorHarness().RunAsync(), store);

        (await store.Build().PersistAsync(outcome, null)).Status.Should().Be(SubmissionPersistStatus.Undone);

        store.Submission.Attributes.Should().NotContainKey(TrackingNumberAllocator.FirmInvoiceNumberColumn, "the undo clears it");
    }

    // ── 050a review round 3 (uac-r2 F1-b): the isolation rule is decided again at commit, and again after a rolled-back transaction ──

    private static readonly Guid SecureMatterS = Guid.Parse("050a0003-0000-4000-8000-0000000000a5");

    /// <summary>The world after the document joined Secure matter S's thread (through its communication, Secure-owned, no regarding column).</summary>
    private static void IsolateUnderS(Sprk.Bff.Api.Tests.DataMutation.ExternalAccess.SecureChildShareWorld world)
    {
        var thread = Guid.NewGuid();
        var communication = Guid.NewGuid();
        world
            .SecureRoot("sprk_matter", SecureMatterS)
            .SecureChild("sprk_communicationthread", thread, ("sprk_regardingmatter", "sprk_matter", SecureMatterS))
            .SecureChild("sprk_communication", communication, ("sprk_communicationthread", "sprk_communicationthread", thread))
            .SecureChild("sprk_document", Document, ("sprk_relatedcommunication", "sprk_communication", communication));
    }

    [Fact(DisplayName = "094 step 3 (uac-r2 F1-b, must fire): a source isolated under another Secure record is Refused document_core_record_mismatch at commit: no transaction, no invoice")]
    public async Task Source_DocumentIsolatedUnderAnotherSecureRecord_IsRefused_NoInvoice()
    {
        var store = new Store();
        IsolateUnderS(store.Isolation);
        var outcome = AsSource(await new ProcessorHarness().RunAsync(), store);

        var result = await store.Build().PersistAsync(outcome, null);

        result.Status.Should().Be(SubmissionPersistStatus.Refused, "the job marks the submission Failed: no invoice exists");
        result.ReasonCode.Should().Be(InvoiceSubmissionErrors.DocumentCoreRecordMismatch);
        result.InvoiceId.Should().BeNull();
        store.Transactions.Should().BeEmpty();
        store.OwnerContexts.Should().BeEmpty();
        store.Submission.GetAttributeValue<EntityReference>("sprk_invoice").Should().BeNull();
    }

    [Fact(DisplayName = "094 step 4 (uac-r2 F1-b, must fire, the re-check after a rollback): the source is filed under Secure matter S between the check and the commit; the guard rolls back and the re-check refuses it in the same delivery")]
    public async Task Source_FiledUnderASecureRecordBetweenTheCheckAndTheCommit_RollsBack_AndIsRefused()
    {
        var store = new Store
        {
            BeforeTransaction = s =>
            {
                IsolateUnderS(s.Isolation); // the filing write moves the document's row version, so the guard faults
                s.DocumentVersion++;
            },
        };
        var outcome = AsSource(await new ProcessorHarness().RunAsync(), store);

        var result = await store.Build().PersistAsync(outcome, null);

        result.Status.Should().Be(SubmissionPersistStatus.Refused);
        result.ReasonCode.Should().Be(InvoiceSubmissionErrors.DocumentCoreRecordMismatch);
        result.InvoiceId.Should().BeNull();
        store.Transactions.Should().ContainSingle("the one transaction was sent and rolled back by the guard");
        store.DocumentReads.Count(c => c.Contains("versionnumber")).Should().Be(2, "the check, then the re-check after the rolled-back transaction");
        store.DocumentReads.Count(c => c.Contains("sprk_relatedmatter")).Should().Be(2, "each runs the source check");
        store.Submission.GetAttributeValue<EntityReference>("sprk_invoice").Should().BeNull("nothing committed");
        store.TotalsCalls.Should().BeEmpty();
    }

    [Fact(DisplayName = "094 step 3 (uac-r2 F1-b): a source isolation that cannot be read at commit is a Retry (document_isolation_unreadable), nothing committed")]
    public async Task Source_IsolationUnreadable_IsRetry_NothingCommitted()
    {
        var store = new Store();
        IsolateUnderS(store.Isolation);
        store.Isolation.FailingQueriesOf("sprk_communication");
        var outcome = AsSource(await new ProcessorHarness().RunAsync(), store);

        var result = await store.Build().PersistAsync(outcome, null);

        result.Status.Should().Be(SubmissionPersistStatus.Retry);
        result.ReasonCode.Should().Be(InvoiceSubmissionPersister.IsolationUnreadableCode);
        store.Transactions.Should().BeEmpty();
    }

    [Fact(DisplayName = "094 step 3 (uac-r2 F3, must fire): an ambiguous Secure Record owner team (the walk's Failed) at commit is a Retry (document_isolation_unreadable): no transaction, no invoice")]
    public async Task Source_AmbiguousSecureOwnerTeam_IsRetry_NothingCommitted()
    {
        var store = new Store();
        IsolateUnderS(store.Isolation);
        InvoiceSubmissionExistingDocumentTests.AddAmbiguousSecureOwnerTeam(store.Isolation);
        var outcome = AsSource(await new ProcessorHarness().RunAsync(), store);

        var result = await store.Build().PersistAsync(outcome, null);

        result.Status.Should().Be(SubmissionPersistStatus.Retry);
        result.ReasonCode.Should().Be(InvoiceSubmissionPersister.IsolationUnreadableCode);
        result.InvoiceId.Should().BeNull();
        store.Transactions.Should().BeEmpty();
        store.Submission.GetAttributeValue<EntityReference>("sprk_invoice").Should().BeNull();
    }

    [Fact(DisplayName = "094 (must not fire): a source isolated EXACTLY under the submission's own Secure matter commits, and its copy (under the invoice there) passes the re-run")]
    public async Task Source_IsolatedUnderItsOwnSecureMatter_Commits()
    {
        var store = new Store();
        store.Isolation
            .SecureRoot("sprk_matter", Matter)
            .SecureChild("sprk_document", Document, ("sprk_matter", "sprk_matter", Matter));
        var outcome = AsSource(await new ProcessorHarness().RunAsync(), store);

        (await store.Build().PersistAsync(outcome, null)).Status.Should().Be(SubmissionPersistStatus.Committed);
        store.CopyStatus.Should().Be(StoredFileStatus.Servable);
    }

    [Fact(DisplayName = "094 step 5 (must fire): the source's secure roots not covered by the copy's (the invoice moved out from under Secure matter M after the commit) is undone source_check_failed")]
    public async Task Gate_SourceRootsNotCoveredByTheCopy_IsUndone()
    {
        var store = new Store
        {
            // The source stays filed under M (the filing check passes); the copy's roots (walked up from its file row through its
            // invoice, task 086) no longer include M.
            AfterCommit = s => s.Isolation
                .OrdinaryRoot("sprk_matter", OtherMatter)
                .OrdinaryChild("sprk_invoice", SourceInvoice, ("sprk_matter", "sprk_matter", OtherMatter)),
        };
        store.Isolation
            .SecureRoot("sprk_matter", Matter)
            .SecureChild("sprk_document", Document, ("sprk_matter", "sprk_matter", Matter));
        var outcome = AsSource(await new ProcessorHarness().RunAsync(), store);

        var result = await store.Build().PersistAsync(outcome, null);

        result.Status.Should().Be(SubmissionPersistStatus.Undone);
        result.ReasonCode.Should().Be(SubmissionReasonCodes.SourceCheckFailed);
        store.TotalsCalls.Should().BeEmpty();
        ShouldBeUndone(store, SubmissionReasonCodes.SourceCheckFailed, store.SourceCopy!.Spec.FileId);
    }

    [Fact(DisplayName = "094 (caller errors): a source outcome with no staged copy, or a copy of another document, or a file source that disagrees with the document, is thrown before anything is read")]
    public async Task Source_InconsistentOutcome_Throws()
    {
        var store = new Store();
        var accepted = await new ProcessorHarness().RunAsync();
        var noCopy = AsSource(accepted, store) with { StagedFiles = [] };
        var otherCopy = AsSource(accepted, store);
        otherCopy = otherCopy with { StagedFiles = [otherCopy.StagedFiles[0] with { Spec = otherCopy.StagedFiles[0].Spec with { SourceDocumentId = Guid.NewGuid() } }] };
        var uploadNamingADocument = accepted with { Submission = accepted.Submission! with { DocumentId = Document } };
        var sut = store.Build();

        foreach (var outcome in new[] { noCopy, otherCopy, uploadNamingADocument })
        {
            await FluentActions.Invoking(() => sut.PersistAsync(outcome, null)).Should().ThrowAsync<ArgumentException>();
        }

        store.DocumentReads.Should().BeEmpty();
        store.Transactions.Should().BeEmpty();
    }

    // ── ebilling-r1 tasks 092 / 094: the upload's Stored File row in the transaction, and the commit gate right after the commit ──

    [Fact(DisplayName = "092: an upload reads no document and links none; the transaction holds exactly one Stored File create")]
    public async Task Upload_ReadsNoDocument_LinksNone_OneStoredFileCreate()
    {
        var outcome = await new ProcessorHarness().RunAsync();
        outcome.Submission!.IsUpload.Should().BeTrue();
        var store = new Store();

        var result = await store.Build().PersistAsync(outcome, null);

        result.Status.Should().Be(SubmissionPersistStatus.Committed);
        store.DocumentReads.Should().BeEmpty("an upload has no source: the gate runs no re-run");
        var described = store.Transactions.Single().Select(Describe).ToList();
        described.Should().NotContain(d => d.EndsWith(" sprk_document", StringComparison.Ordinal));
        described.Count(d => d == "Create sprk_storedfile").Should().Be(1);
        store.Files.Dataverse.Rows.Keys.Should().Equal(FileId);
        store.Files.Dataverse.Writes.Should().Be(1, "the flip's one update; the row's create was the transaction's");
    }

    [Theory(DisplayName = "092: the Stored File is Firm-visible only for the SPA channel")]
    [InlineData(InvoiceSubmissionChannel.Spa, true)]
    [InlineData(InvoiceSubmissionChannel.Internal, false)]
    public async Task StoredFile_FirmVisible_ByChannel(InvoiceSubmissionChannel channel, bool firmVisible)
    {
        var outcome = await new ProcessorHarness { Channel = channel }.RunAsync();
        var store = new Store();
        store.Submission["sprk_channel"] = new OptionSetValue((int)channel);

        (await store.Build().PersistAsync(outcome, null)).Status.Should().Be(SubmissionPersistStatus.Committed);

        var file = store.Transactions.Single().OfType<CreateRequest>().Single(c => c.Target.LogicalName == StoredFileSchema.Entity).Target;
        file.GetAttributeValue<bool>(StoredFileSchema.FirmVisible).Should().Be(firmVisible);
    }

    // ── 094 x 092 x 098 end to end: an upload invoice the REAL persister commits stays visible to the firm (098's predicate) ──

    [Theory(DisplayName = "094 x 098 end to end (must not fire): an SPA upload and an internal upload, committed by 092's real persister path, stay visible to the firm through ExternalInvoiceVisibility")]
    [InlineData(InvoiceSubmissionChannel.Spa)]
    [InlineData(InvoiceSubmissionChannel.Internal)]
    public async Task UploadInvoice_CommittedByThePersister_IsVisibleToTheFirm(InvoiceSubmissionChannel channel)
    {
        var outcome = await new ProcessorHarness { Channel = channel }.RunAsync();
        var store = new Store();
        store.Submission["sprk_channel"] = new OptionSetValue((int)channel);
        (await store.Build().PersistAsync(outcome, null)).Status.Should().Be(SubmissionPersistStatus.Committed);
        var world = new Sprk.Bff.Api.Tests.Infrastructure.ExternalAccess.InvoiceWorld();
        ProjectForTheFirm(store, world, withStoredFiles: true);

        var decision = await world.NewService(identity: null)
            .HideInvoicesForAsync(FirmContact(), [InvoiceId], world.RootFlags, world.CallerFirms);

        decision.IsVisible(InvoiceId).Should().BeTrue(decision.HiddenSummary());
        decision.Faulted.Should().BeFalse();
    }

    [Fact(DisplayName = "094 x 098 end to end (control, must fire): the same internal upload WITHOUT its committed Stored File row is hidden - the persister's sourceless InvoicePdf row is what keeps it visible")]
    public async Task InternalUpload_WithoutItsStoredFileRow_IsHidden()
    {
        var outcome = await new ProcessorHarness { Channel = InvoiceSubmissionChannel.Internal }.RunAsync();
        var store = new Store();
        store.Submission["sprk_channel"] = new OptionSetValue((int)InvoiceSubmissionChannel.Internal);
        (await store.Build().PersistAsync(outcome, null)).Status.Should().Be(SubmissionPersistStatus.Committed);
        var world = new Sprk.Bff.Api.Tests.Infrastructure.ExternalAccess.InvoiceWorld();
        ProjectForTheFirm(store, world, withStoredFiles: false);

        var decision = await world.NewService(identity: null)
            .HideInvoicesForAsync(FirmContact(), [InvoiceId], world.RootFlags, world.CallerFirms);

        decision.IsVisible(InvoiceId).Should().BeFalse();
    }

    /// <summary>The rows the persister committed, as the predicate reads them over the Web API: the submission (its invoice, document
    /// link and channel) and, when asked, every Stored File (its invoice, source ids and purpose).</summary>
    private static void ProjectForTheFirm(Store store, Sprk.Bff.Api.Tests.Infrastructure.ExternalAccess.InvoiceWorld world, bool withStoredFiles)
    {
        var submission = store.Submission;
        submission.GetAttributeValue<EntityReference>(InvoiceSubmissionPersister.SubmissionInvoice)?.Id.Should().Be(InvoiceId);
        world.Submission(InvoiceId, submission.GetAttributeValue<EntityReference>("sprk_document")?.Id,
            submission.GetAttributeValue<OptionSetValue>("sprk_channel")?.Value, id: submission.Id); // its own submission (task 165c)
        if (!withStoredFiles)
        {
            return;
        }

        store.Files.Dataverse.Rows.Values.Should().NotBeEmpty();
        foreach (var row in store.Files.Dataverse.Rows.Values)
        {
            row.GetAttributeValue<EntityReference>(StoredFileSchema.InvoiceTable)?.Id.Should().Be(InvoiceId);
            world.StoredFileRaw(
                InvoiceId,
                row.GetAttributeValue<EntityReference>(StoredFileSchema.SourceDocument)?.Id.ToString(),
                row.GetAttributeValue<OptionSetValue>(StoredFileSchema.Purpose)?.Value,
                row.GetAttributeValue<EntityReference>(StoredFileSchema.SourceCommunication)?.Id,
                row.GetAttributeValue<string>(StoredFileSchema.SourceAttachmentIdentity));
        }
    }

    private static Sprk.Bff.Api.Infrastructure.ExternalAccess.CallerPrincipal FirmContact() => new()
    {
        Plane = Sprk.Bff.Api.Infrastructure.ExternalAccess.CallerPrincipalPlane.CiamContact,
        ContactId = Guid.NewGuid(),
        Email = "partner@firm.test",
        ProjectAccess = Array.Empty<Sprk.Bff.Api.Infrastructure.ExternalAccess.CallerProjectAccess>(),
    };

    [Fact(DisplayName = "092 must-fire: no staged blob is Refused file_unservable before anything is written (no invoice)")]
    public async Task NoStagedBlob_IsRefused_BeforeAnyWrite()
    {
        var outcome = await new ProcessorHarness().RunAsync();
        var store = new Store { Staged = false };

        var result = await store.Build().PersistAsync(outcome, null);

        result.Status.Should().Be(SubmissionPersistStatus.Refused);
        result.ReasonCode.Should().Be(SubmissionReasonCodes.FileUnservable).And.Be("ebilling.submission.file_unservable");
        result.InvoiceId.Should().BeNull("nothing was committed");
        store.Transactions.Should().BeEmpty();
        store.TotalsCalls.Should().BeEmpty();
    }

    [Fact(DisplayName = "094 (092 review item 2, must fire): a definitive flip failure after an upload's commit (bytes changed) is UNDONE - blob and row, approval, lines, invoice deleted; the four columns cleared; Failed; no totals")]
    public async Task Upload_DefinitiveFlipFailure_IsUndone_NoTotals()
    {
        var outcome = await new ProcessorHarness().RunAsync();
        var store = new Store
        {
            AfterCommit = s => s.Files.Gateway.Overwrite(
                s.StagedBlob!.Container, s.StagedBlob.BlobPath, "%PDF-tampered"u8.ToArray(), s.Files.Gateway.Now.AddMinutes(5)),
        };

        var result = await store.Build().PersistAsync(outcome, null);

        result.Status.Should().Be(SubmissionPersistStatus.Undone);
        result.ReasonCode.Should().Be(SubmissionReasonCodes.FileUnservable);
        result.InvoiceId.Should().Be(InvoiceId);
        store.TotalsCalls.Should().BeEmpty("nothing runs after a definitive flip failure");
        store.Files.Gateway.Get(store.StagedBlob!.Container, store.StagedBlob.BlobPath).Should().BeNull("the file's blob is deleted");
        ShouldBeUndone(store, SubmissionReasonCodes.FileUnservable, FileId);
    }

    [Fact(DisplayName = "094 undo held (must fire): a delete fault in the undo leaves the submission Failed and the Stored File Not yet servable; a later compensation completes it")]
    public async Task Upload_UndoHeld_ThenCompensationCompletes()
    {
        var outcome = await new ProcessorHarness().RunAsync();
        var store = new Store
        {
            AfterCommit = s =>
            {
                s.Files.Gateway.Overwrite(s.StagedBlob!.Container, s.StagedBlob.BlobPath, "%PDF-tampered"u8.ToArray(), s.Files.Gateway.Now.AddMinutes(5));
                s.Files.Gateway.FailOp["delete"] = new Azure.RequestFailedException(503, "storage unavailable");
            },
        };
        var sut = store.Build();

        var result = await sut.PersistAsync(outcome, null);

        result.Status.Should().Be(SubmissionPersistStatus.Undone);
        result.UndoHeld.Should().BeTrue();
        store.Submission.GetAttributeValue<OptionSetValue>(InvoiceSubmissionPersister.SubmissionStatus).Value.Should().Be((int)InvoiceSubmissionStatus.Failed);
        store.FileStatus.Should().Be(StoredFileStatus.Removed, "held after the withdraw (uac-r2 (b)): the file is never served");
        store.Submission.GetAttributeValue<EntityReference>(InvoiceSubmissionPersister.SubmissionInvoice).Should().NotBeNull("held: the columns stay until the rows are gone");

        store.Files.Gateway.FailOp.Clear();
        (await store.Gate!.CompensateAsync(InvoiceSubmissionPersisterTests.Submission, CancellationToken.None)).Should().BeTrue();

        ShouldBeUndone(store, SubmissionReasonCodes.FileUnservable, FileId);
    }

    // ── Fix round (undo order, F2-a): no partial undo leaves an invoice without its file row; "removed" is written only when the undo completed ──

    [Fact(DisplayName = "094 undo (must fire): a fault in the transaction that deletes the file rows and the invoice leaves both, the note says the removal is pending (never removed); a later compensation completes it")]
    public async Task Undo_FaultInTheRowsAndInvoiceTransaction_LeavesTheInvoiceWithItsFileRow_ThenCompletes()
    {
        var store = new Store
        {
            AfterCommit = s =>
            {
                s.DocumentRow = new Entity("sprk_document", Document) { ["sprk_matter"] = new EntityReference("sprk_matter", OtherMatter) };
                s.UndoTransactionFault = new DataverseTransactionException("ServiceUnavailable", failedRequestIndex: 1, outcomeUnknown: false, null);
            },
        };
        var outcome = AsSource(await new ProcessorHarness().RunAsync(), store);

        var result = await store.Build().PersistAsync(outcome, null);

        result.Status.Should().Be(SubmissionPersistStatus.Undone);
        result.UndoHeld.Should().BeTrue();
        store.UndoTransactions.Should().ContainSingle("the transaction was sent and rolled back");
        store.InvoiceExists.Should().BeTrue("the transaction rolled back: the invoice stays");
        store.CopyStatus.Should().Be(StoredFileStatus.Removed, "and so does its file row, withdrawn before its blob went (uac-r2 (b)): never served");
        store.Deletes.Select(d => d.Table).Should().NotContain(["sprk_invoice", StoredFileSchema.Entity]);
        var note = store.Submission.GetAttributeValue<string>(InvoiceSubmissionPersister.SubmissionAdminAttention);
        note.Should().Contain(AdminAttentionText.UndoPendingNote(SubmissionReasonCodes.SourceCheckFailed));
        note.Should().NotContain("were removed", "nothing is reported removed before the undo completed");
        store.Submission.GetAttributeValue<OptionSetValue>(InvoiceSubmissionPersister.SubmissionStatus).Value.Should().Be((int)InvoiceSubmissionStatus.Failed);

        (await store.Gate!.CompensateAsync(SourceSubmission, CancellationToken.None)).Should().BeTrue();

        store.UndoTransactions.Should().HaveCount(2);
        store.Files.Dataverse.Rows.Should().NotContainKey(store.SourceCopy!.Spec.FileId);
        store.InvoiceExists.Should().BeFalse();
        var completed = store.Submission.GetAttributeValue<string>(InvoiceSubmissionPersister.SubmissionAdminAttention);
        completed.Should().Contain(AdminAttentionText.UndoneNote(SubmissionReasonCodes.SourceCheckFailed));
        completed.Should().NotContain(AdminAttentionText.UndoPendingNote(SubmissionReasonCodes.SourceCheckFailed), "the one undone slot now says removed");
    }

    [Theory(DisplayName = "094 undo (must fire): a fault before the file step (approval or lines) leaves the invoice AND its file row, withdrawn (uac-r2 F4-1); the note says pending")]
    [InlineData("sprk_invoiceapproval")]
    [InlineData("sprk_billingevent")]
    public async Task Undo_FaultBeforeTheFileStep_LeavesTheInvoiceWithItsFileRow(string faultingTable)
    {
        var store = new Store
        {
            AfterCommit = s =>
            {
                s.DocumentRow = new Entity("sprk_document", Document) { ["sprk_matter"] = new EntityReference("sprk_matter", OtherMatter) };
                s.DeleteFault = faultingTable;
            },
        };
        var outcome = AsSource(await new ProcessorHarness().RunAsync(), store);

        var result = await store.Build().PersistAsync(outcome, null);

        result.Status.Should().Be(SubmissionPersistStatus.Undone);
        result.UndoHeld.Should().BeTrue();
        store.UndoTransactions.Should().BeEmpty("the undo stopped before the file step");
        store.InvoiceExists.Should().BeTrue();
        store.CopyStatus.Should().Be(StoredFileStatus.Removed, "withdrawn straight after the read, before any delete (uac-r2 F4-1)");
        store.CopyBlobExists.Should().BeTrue("the file step never ran");
        store.Submission.GetAttributeValue<string>(InvoiceSubmissionPersister.SubmissionAdminAttention)
            .Should().Contain(AdminAttentionText.UndoPendingNote(SubmissionReasonCodes.SourceCheckFailed));
    }

    // ── uac-r2 re-check of d7ec16cb97: (b) rows withdrawn before their blobs go; K2 more rows than one transaction holds with nothing deleted ──

    [Fact(DisplayName = "094 undo (uac-r2 (b), must fire): an undo of a COMMITTED, Servable copy held after its blob was deleted leaves the row Removed - the download route answers the uniform 404, never a broken download; a later compensation completes it")]
    public async Task Undo_HeldAfterTheBlobDelete_LeavesTheServableRowWithdrawn_NeverServed()
    {
        var store = new Store();
        var outcome = AsSource(await new ProcessorHarness().RunAsync(), store);
        (await store.Build().PersistAsync(outcome, "corr-094")).Status.Should().Be(SubmissionPersistStatus.Committed);
        var copy = store.SourceCopy!;
        store.CopyStatus.Should().Be(StoredFileStatus.Servable);
        store.UndoTransactionFault = new DataverseTransactionException("ServiceUnavailable", failedRequestIndex: 1, outcomeUnknown: false, null);

        var result = await store.Gate!.UndoAsync(SourceSubmission, SubmissionReasonCodes.SourceCheckFailed, CancellationToken.None);

        result.Status.Should().Be(SubmissionCommitGateStatus.UndoHeld);
        store.CopyBlobExists.Should().BeFalse("the blob went before the transaction faulted");
        store.InvoiceExists.Should().BeTrue("the transaction rolled back");
        store.CopyStatus.Should().Be(StoredFileStatus.Removed, "withdrawn before its blob was deleted");
        await using (var host = await Sprk.Bff.Api.Tests.Api.Finance.StoredFileEndpointsTests.Host.StartAsync(rig: store.Files))
        {
            store.Files.Probe.Grant("sprk_invoices", SourceInvoice, AccessRights.Read);
            store.Files.Probe.Grant("sprk_documents", Document, AccessRights.Read);
            var storageCalls = store.Files.Gateway.StorageCalls;

            var served = await host.SendAsync($"/api/finance/files/{copy.Spec.FileId}/content");

            served.StatusCode.Should().Be(System.Net.HttpStatusCode.NotFound, "a withdrawn row is never served");
            store.Files.Gateway.StorageCalls.Should().Be(storageCalls, "refused on the row, before any storage read");
        }

        (await store.Gate!.CompensateAsync(SourceSubmission, CancellationToken.None)).Should().BeTrue();

        store.Files.Dataverse.Rows.Should().NotContainKey(copy.Spec.FileId);
        store.InvoiceExists.Should().BeFalse();
    }

    [Fact(DisplayName = "094 undo (uac-r2 F4-1, must fire): an undo of a COMMITTED, Servable copy held at the approval delete leaves the row Removed (never served on a Failed submission); its blob stays until the file step")]
    public async Task Undo_HeldBeforeTheFileStep_LeavesTheServableRowWithdrawn()
    {
        var store = new Store();
        var outcome = AsSource(await new ProcessorHarness().RunAsync(), store);
        (await store.Build().PersistAsync(outcome, null)).Status.Should().Be(SubmissionPersistStatus.Committed);
        store.DeleteFault = "sprk_invoiceapproval";

        var result = await store.Gate!.UndoAsync(SourceSubmission, SubmissionReasonCodes.SourceCheckFailed, CancellationToken.None);

        result.Status.Should().Be(SubmissionCommitGateStatus.UndoHeld);
        store.Deletes.Should().BeEmpty("held at the approval");
        store.CopyStatus.Should().Be(StoredFileStatus.Removed, "withdrawn before any delete (uac-r2 F4-1)");
        store.CopyBlobExists.Should().BeTrue("the blobs go only at the file step");
        store.InvoiceExists.Should().BeTrue();
    }

    [Fact(DisplayName = "094 undo (uac-r2 F3, must fire): the withdraw write faults - the undo is held with NOTHING deleted: no approval, line, blob or row, and the invoice intact (never a Servable row left without its approval, lines or blob)")]
    public async Task Undo_TheWithdrawFaults_HoldsWithNothingDeleted()
    {
        var store = new Store();
        var outcome = AsSource(await new ProcessorHarness().RunAsync(), store);
        (await store.Build().PersistAsync(outcome, null)).Status.Should().Be(SubmissionPersistStatus.Committed);
        store.CopyStatus.Should().Be(StoredFileStatus.Servable);
        var copy = store.SourceCopy!;
        store.WithdrawFault = new HttpRequestException("Dataverse unavailable");

        var result = await store.Gate!.UndoAsync(SourceSubmission, SubmissionReasonCodes.SourceCheckFailed, CancellationToken.None);

        result.Status.Should().Be(SubmissionCommitGateStatus.UndoHeld);
        store.WithdrawFault.Should().BeNull("the withdraw was attempted");
        store.Deletes.Should().BeEmpty("held at the withdraw: no approval or line delete");
        store.UndoTransactions.Should().BeEmpty("no row or invoice delete");
        store.CopyBlobExists.Should().BeTrue("no blob delete");
        store.Files.Dataverse.Rows.Should().ContainKey(copy.Spec.FileId);
        store.InvoiceExists.Should().BeTrue();
    }

    [Fact(DisplayName = "094 undo (uac-r2 F4-1, order): the file rows are withdrawn BEFORE the approval delete and every line delete - a completed undo of a COMMITTED, Servable copy finds the copy Removed at each one")]
    public async Task Undo_WithdrawsTheFileRows_BeforeTheApprovalDelete()
    {
        var store = new Store();
        var outcome = AsSource(await new ProcessorHarness().RunAsync(), store);
        (await store.Build().PersistAsync(outcome, null)).Status.Should().Be(SubmissionPersistStatus.Committed);
        store.CopyStatus.Should().Be(StoredFileStatus.Servable);

        var result = await store.Gate!.UndoAsync(SourceSubmission, SubmissionReasonCodes.SourceCheckFailed, CancellationToken.None);

        result.Status.Should().Be(SubmissionCommitGateStatus.Undone);
        store.CopyStatusAtDeletes.Select(d => d.Table).Should().StartWith(["sprk_invoiceapproval"]).And.Contain("sprk_billingevent");
        store.CopyStatusAtDeletes.Should().OnlyContain(d => d.CopyStatus == StoredFileStatus.Removed,
            "the copy is withdrawn before the approval delete and every line delete");
        store.Files.Dataverse.Rows.Should().NotContainKey(store.SourceCopy!.Spec.FileId);
        store.InvoiceExists.Should().BeFalse();
    }

    [Fact(DisplayName = "094 undo (uac-r2 K2 and F4-1, must fire): more file rows under the invoice than one transaction takes holds the undo with NOTHING deleted - no approval, line, row or blob; every row read is withdrawn (never served)")]
    public async Task Undo_MoreRowsThanOneTransaction_HoldsWithNothingDeleted()
    {
        var store = new Store();
        var outcome = AsSource(await new ProcessorHarness().RunAsync(), store);
        (await store.Build().PersistAsync(outcome, null)).Status.Should().Be(SubmissionPersistStatus.Committed);
        var parent = new StoredFileParent(StoredFileParentKind.Invoice, SourceInvoice);
        while (store.Files.Dataverse.Rows.Count <= SubmissionCommitGate.MaxFiles)
        {
            // Rows with no source: the shape the old surplus loop could keep as the only survivor.
            store.Files.SeedFile(Guid.NewGuid(), parent, "%PDF-1.7 extra"u8.ToArray(), StoredFileStatus.NotYetServable,
                StoredFilePurpose.InvoiceSupportingFile);
        }

        var rows = store.Files.Dataverse.Rows.Count;

        var result = await store.Gate!.UndoAsync(SourceSubmission, SubmissionReasonCodes.SourceCheckFailed, CancellationToken.None);

        result.Status.Should().Be(SubmissionCommitGateStatus.UndoHeld);
        store.Deletes.Should().BeEmpty("held before the approval");
        store.UndoTransactions.Should().BeEmpty();
        store.Files.Dataverse.Rows.Should().HaveCount(rows);
        store.Files.Dataverse.Rows.Values.Select(r => r.GetAttributeValue<OptionSetValue>(StoredFileSchema.Status).Value)
            .Should().OnlyContain(s => s == (int)StoredFileStatus.Removed, "every row read before the hold is withdrawn (uac-r2 F4-1)");
        store.CopyStatus.Should().Be(StoredFileStatus.Removed, "the sourced row is kept (withdrawn), never traded for a sourceless one");
        store.CopyBlobExists.Should().BeTrue();
        store.InvoiceExists.Should().BeTrue();
    }

    [Fact(DisplayName = "094 undo (uac-r2 K2, must not fire): exactly MaxFiles rows under the invoice fit one transaction - the undo completes, every row and the invoice deleted together")]
    public async Task Undo_ExactlyMaxFilesRows_Completes()
    {
        var store = new Store();
        var outcome = AsSource(await new ProcessorHarness().RunAsync(), store);
        (await store.Build().PersistAsync(outcome, null)).Status.Should().Be(SubmissionPersistStatus.Committed);
        var parent = new StoredFileParent(StoredFileParentKind.Invoice, SourceInvoice);
        while (store.Files.Dataverse.Rows.Count < SubmissionCommitGate.MaxFiles)
        {
            store.Files.SeedFile(Guid.NewGuid(), parent, "%PDF-1.7 extra"u8.ToArray(), StoredFileStatus.NotYetServable,
                StoredFilePurpose.InvoiceSupportingFile);
        }

        var result = await store.Gate!.UndoAsync(SourceSubmission, SubmissionReasonCodes.SourceCheckFailed, CancellationToken.None);

        result.Status.Should().Be(SubmissionCommitGateStatus.Undone);
        store.Files.Dataverse.Rows.Should().BeEmpty();
        store.InvoiceExists.Should().BeFalse();
        store.UndoTransactions.Should().ContainSingle().Which.Should().HaveCount(SubmissionCommitGate.MaxFiles + 1);
    }

    [Fact(DisplayName = "092: a flip fault after the commit throws (the job retries) before the totals; the retry is a resume with nothing created again")]
    public async Task FlipFault_Throws_BeforeTheTotals_RetryResumes()
    {
        var outcome = await new ProcessorHarness().RunAsync();
        var store = new Store { AfterCommit = s => s.Files.Gateway.FailEverything = new Azure.RequestFailedException(503, "storage unavailable") };

        await FluentActions.Invoking(() => store.Build().PersistAsync(outcome, null)).Should().ThrowAsync<Azure.RequestFailedException>();

        store.TotalsCalls.Should().BeEmpty();
        store.FileStatus.Should().Be(StoredFileStatus.NotYetServable);
        store.Submission.GetAttributeValue<EntityReference>("sprk_invoice").Id.Should().Be(InvoiceId, "the commit stands");

        store.Files.Gateway.FailEverything = null;
        var retry = await store.Build().PersistAsync(outcome, null);

        retry.Status.Should().Be(SubmissionPersistStatus.Resumed, "the after-steps' resume runs the gate before anything else (InvoiceSubmissionAfterStepsTests)");
        store.Transactions.Should().ContainSingle("nothing is created twice");
    }

    [Fact(DisplayName = "092: a row changed under the flip is flipped once more and the commit completes")]
    public async Task FlipConcurrency_IsRetriedOnce()
    {
        var outcome = await new ProcessorHarness().RunAsync();
        var store = new Store { AfterCommit = s => s.Files.Dataverse.BumpVersionBeforeNextUpdate = true };

        var result = await store.Build().PersistAsync(outcome, null);

        result.Status.Should().Be(SubmissionPersistStatus.Committed);
        store.FileStatus.Should().Be(StoredFileStatus.Servable);
        store.FileStatusAtTotals.Should().Equal([StoredFileStatus.Servable]);
    }

    // ── Task 094 (from-email, ISubmitInvoiceFromEmail): the submission names no document; its Invoice part is staged under ForUpload with its
    // source (the marked .eml) recorded, and its Supporting parts beside it. The persister builds every part's row in the commit, runs step 3
    // on the .eml and guards it at the version that check read ──

    private static readonly Guid EmailCommunication = Guid.Parse("09400000-0000-4000-8000-0000000000c1");
    private static readonly byte[] EmailPdf = "%PDF-1.7 invoice from email"u8.ToArray();
    private static readonly byte[] EmailXlsx = "PK timesheet from email"u8.ToArray();
    private static readonly Guid EmailSupportingFile = StoredFileIds.ForAttachment(Submission, "eml-part-1");

    private static string Sha(byte[] bytes) => Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes));

    /// <summary>
    /// Stages the parts exactly as <see cref="SubmitInvoiceFromEmailOperation"/> does (its <see cref="SubmitInvoiceFromEmailOperation.SpecOf"/>),
    /// for <see cref="Submission"/> with <see cref="Document"/> as the <c>.eml</c>, read at <paramref name="version"/>.
    /// </summary>
    private static void StageFromEmail(Store store, long version, bool withSupporting = true, Guid? supportingSource = null)
    {
        var parts = new List<FromEmailMarkedPart> { new(0, "Invoice 1001.pdf", Sha(EmailPdf), FromEmailMarks.Invoice) };
        if (withSupporting)
        {
            parts.Add(new(1, "Timesheet.xlsx", Sha(EmailXlsx), FromEmailMarks.Supporting));
        }

        var input = new FromEmailSubmitInput
        {
            SourceEmlDocumentId = Document,
            CommunicationId = EmailCommunication,
            CoreRecord = new InvoiceCoreRecord(InvoiceCoreRecordKind.Matter, Matter),
            FirmId = Firm,
            FirmInvoiceNumber = "INV-100",
            MarkedParts = parts.Select(p => p with { StoredFileId = FromEmailSubmissionKey.StoredFileIdFor(Submission, p) }).ToList(),
            SubmissionId = Submission,
            JobId = Guid.NewGuid(),
            Generation = 1,
            Mode = FromEmailModes.New,
            CallerSystemUserId = Submitter,
        };
        var supporting = withSupporting ? new[] { 1 } : Array.Empty<int>();
        foreach (var part in input.MarkedParts)
        {
            var (spec, manifest) = SubmitInvoiceFromEmailOperation.SpecOf(input, part, version, supporting);
            if (part.Mark == FromEmailMarks.Supporting && supportingSource is { } other)
            {
                spec = spec with { SourceDocumentId = other };
            }

            var bytes = part.Mark == FromEmailMarks.Invoice ? EmailPdf : EmailXlsx;
            store.Files.Service.StageAsync(spec, new MemoryStream(bytes), manifest, CancellationToken.None).GetAwaiter().GetResult()
                .IsStaged.Should().BeTrue();
        }
    }

    /// <summary>
    /// A from-email store: the submission is Channel Internal and names no document; nothing but the email's parts is staged. The
    /// <c>.eml</c> row names <see cref="EmailCommunication"/>, the communication its parts are staged from.
    /// </summary>
    private static Store FromEmailStore(Action<Store>? beforeTransaction = null)
    {
        var store = new Store { Staged = false, BeforeTransaction = beforeTransaction };
        store.Submission["sprk_channel"] = new OptionSetValue((int)InvoiceSubmissionChannel.Internal);
        store.DocumentRow = new Entity("sprk_document", Document)
        {
            [InvoiceSubmissionPersister.DocumentRelatedCommunication] = new EntityReference("sprk_communication", EmailCommunication),
        };
        return store;
    }

    [Theory(DisplayName = "094 round 5 (pass-2 K5, must fire): step 3 refuses with source_changed when the live .eml names another communication than the one its parts were staged from, or none; nothing is built, and it is Refused (the job ends it Failed at once), not the retried SourceChanged")]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FromEmail_TheEmlNamesAnotherCommunication_IsRefusedSourceChanged_NoTransaction(bool another)
    {
        var outcome = await new ProcessorHarness { Channel = InvoiceSubmissionChannel.Internal }.RunAsync();
        var store = FromEmailStore();
        store.DocumentRow = new Entity("sprk_document", Document);
        if (another)
        {
            store.DocumentRow[InvoiceSubmissionPersister.DocumentRelatedCommunication] = new EntityReference("sprk_communication", Guid.NewGuid());
        }

        StageFromEmail(store, version: store.DocumentVersion);

        var result = await store.Build().PersistAsync(outcome, null);

        result.Status.Should().Be(SubmissionPersistStatus.Refused, "another delivery reads the same link: retrying cannot commit it (review round 5)");
        result.ReasonCode.Should().Be(SubmissionReasonCodes.SourceChanged);
        store.Transactions.Should().BeEmpty();
        store.Files.Dataverse.Rows.Should().BeEmpty();
    }

    private static Entity FileCreate(Store store, Guid fileId) =>
        store.Transactions.Single().OfType<CreateRequest>().Single(c => c.Target.LogicalName == StoredFileSchema.Entity && c.Target.Id == fileId).Target;

    [Fact(DisplayName = "094 from-email: every part's Stored File row commits in the ONE transaction with its source (the .eml, its communication, the part, the version, the SHA-256), Firm-visible No, created by the submitter; the .eml is guarded; every part ends Servable; nothing links the .eml")]
    public async Task FromEmail_CommitsEveryPartWithItsSource_GuardsTheEml_AndFlipsEveryPart()
    {
        var outcome = await new ProcessorHarness { Channel = InvoiceSubmissionChannel.Internal }.RunAsync();
        var store = FromEmailStore();
        StageFromEmail(store, version: store.DocumentVersion);

        var result = await store.Build().PersistAsync(outcome, null);

        result.Status.Should().Be(SubmissionPersistStatus.Committed);
        store.Transactions.Single().Select(Describe).Should().Equal(
            "Create sprk_invoice", "Create sprk_storedfile", "Create sprk_storedfile", "Create sprk_billingevent", "Create sprk_invoiceapproval",
            "Update sprk_document", "Update sprk_invoicesubmission");

        var invoicePdf = FileCreate(store, FileId);
        invoicePdf.GetAttributeValue<OptionSetValue>(StoredFileSchema.Purpose).Value.Should().Be((int)StoredFilePurpose.InvoicePdf);
        invoicePdf.GetAttributeValue<string>(StoredFileSchema.SourceAttachmentIdentity).Should().Be("eml-part-0");
        invoicePdf.GetAttributeValue<string>(StoredFileSchema.SourceSha256).Should().Be(Sha(EmailPdf));
        var supporting = FileCreate(store, EmailSupportingFile);
        supporting.GetAttributeValue<OptionSetValue>(StoredFileSchema.Purpose).Value.Should().Be((int)StoredFilePurpose.InvoiceSupportingFile);
        supporting.GetAttributeValue<string>(StoredFileSchema.SourceAttachmentIdentity).Should().Be("eml-part-1");
        supporting.GetAttributeValue<string>(StoredFileSchema.SourceSha256).Should().Be(Sha(EmailXlsx));
        supporting.GetAttributeValue<string>(StoredFileSchema.Name).Should().Be("INV-100.2-1.xlsx", "the tracking number and the ordinal, never the attachment's name");
        foreach (var row in new[] { invoicePdf, supporting })
        {
            row.GetAttributeValue<bool>(StoredFileSchema.FirmVisible).Should().BeFalse();
            row.GetAttributeValue<EntityReference>(StoredFileSchema.SourceDocument).Id.Should().Be(Document);
            row.GetAttributeValue<EntityReference>(StoredFileSchema.SourceCommunication).Id.Should().Be(EmailCommunication);
            row.GetAttributeValue<string>(StoredFileSchema.SourceVersion).Should().Be("7");
            row.GetAttributeValue<EntityReference>(RecordCreatorPerson.Column).Id.Should().Be(Submitter, "the submission's creator person (OP-5)");
        }

        var guard = store.Transactions.Single().OfType<UpdateRequest>().Single(u => u.Target.LogicalName == "sprk_document");
        guard.Target.Id.Should().Be(Document);
        guard.ConcurrencyBehavior.Should().Be(ConcurrencyBehavior.IfRowVersionMatches);
        guard.Target.RowVersion.Should().Be("7");
        guard.Target.Attributes.Keys.Should().Equal(new[] { "sprk_invoicereviewstatus" });
        store.DocumentReads.Count(c => c.Contains("sprk_relatedmatter")).Should().Be(2, "step 3 before the build, step 5 (the gate) after the commit");
        store.Files.Dataverse.Rows.Values.Select(r => (StoredFileStatus)r.GetAttributeValue<OptionSetValue>(StoredFileSchema.Status).Value)
            .Should().HaveCount(2).And.OnlyContain(s => s == StoredFileStatus.Servable);
        store.Submission.GetAttributeValue<EntityReference>("sprk_document").Should().BeNull("a from-email submission never names the .eml");
        store.Isolation.OwnerWrites.Should().BeEmpty("the .eml is never re-owned");
    }

    [Fact(DisplayName = "094 from-email: the guard pins the .eml at the version step 3 READ, not the version the parts were read at (the .eml's finalization writes its row after the intake; the parts' bytes are pinned by their SHA-256)")]
    public async Task FromEmail_TheEmlMovedOnSinceTheIntake_GuardsTheLiveVersion_AndCommits()
    {
        var outcome = await new ProcessorHarness { Channel = InvoiceSubmissionChannel.Internal }.RunAsync();
        var store = FromEmailStore();
        StageFromEmail(store, version: 5);
        store.DocumentVersion = 9;

        (await store.Build().PersistAsync(outcome, null)).Status.Should().Be(SubmissionPersistStatus.Committed);

        store.Transactions.Single().OfType<UpdateRequest>().Single(u => u.Target.LogicalName == "sprk_document").Target.RowVersion.Should().Be("9");
        FileCreate(store, FileId).GetAttributeValue<string>(StoredFileSchema.SourceVersion).Should().Be("5", "the version the parts were read out of");
    }

    [Fact(DisplayName = "094 from-email (must fire): a write to the .eml between step 3 and the commit faults the guard: SourceChanged, nothing committed, no staged part deleted")]
    public async Task FromEmail_AWriteBetweenTheCheckAndTheCommit_IsSourceChanged()
    {
        var outcome = await new ProcessorHarness { Channel = InvoiceSubmissionChannel.Internal }.RunAsync();
        var store = FromEmailStore(s => s.DocumentVersion++);
        StageFromEmail(store, version: store.DocumentVersion);

        var result = await store.Build().PersistAsync(outcome, null);

        result.Status.Should().Be(SubmissionPersistStatus.SourceChanged);
        store.Files.Dataverse.Rows.Should().BeEmpty();
        store.Submission.GetAttributeValue<EntityReference>("sprk_invoice").Should().BeNull();
        store.Files.Gateway.Calls.Should().NotContain(c => c.StartsWith("delete ", StringComparison.Ordinal), "the parts are the caller's bytes: nothing re-stages them");
    }

    [Fact(DisplayName = "094 round 5 (uac K1-a): stored file names carry the tracking number without path separators or control characters")]
    public async Task FromEmail_FileNames_StripPathAndControlCharactersFromTheTrackingNumber()
    {
        var outcome = await new ProcessorHarness { Channel = InvoiceSubmissionChannel.Internal }.RunAsync();
        outcome = outcome with { Submission = outcome.Submission! with { TrackingNumber = "INV/100\\\u0007.2" } };
        var store = FromEmailStore();
        StageFromEmail(store, version: store.DocumentVersion);

        (await store.Build().PersistAsync(outcome, null)).Status.Should().Be(SubmissionPersistStatus.Committed);

        FileCreate(store, FileId).GetAttributeValue<string>(StoredFileSchema.Name).Should().Be("INV100.2.pdf");
        FileCreate(store, EmailSupportingFile).GetAttributeValue<string>(StoredFileSchema.Name).Should().Be("INV100.2-1.xlsx");
    }

    [Fact(DisplayName = "094 from-email (must fire): the .eml linked to another invoice is refused at step 3, before anything is built")]
    public async Task FromEmail_TheEmlIsLinkedToAnotherInvoice_IsRefused_NoTransaction()
    {
        var outcome = await new ProcessorHarness { Channel = InvoiceSubmissionChannel.Internal }.RunAsync();
        var store = FromEmailStore();
        store.DocumentRow = new Entity("sprk_document", Document) { ["sprk_invoice"] = new EntityReference("sprk_invoice", Guid.NewGuid()) };
        StageFromEmail(store, version: store.DocumentVersion);

        var result = await store.Build().PersistAsync(outcome, null);

        result.Status.Should().Be(SubmissionPersistStatus.Refused);
        result.ReasonCode.Should().Be(InvoiceSubmissionErrors.DocumentAlreadyInvoiced);
        store.Transactions.Should().BeEmpty();
    }

    [Theory(DisplayName = "094 from-email (must fire): a listed Supporting part that is missing or records another source is Refused file_unservable before any write")]
    [InlineData("missing")]
    [InlineData("another source")]
    public async Task FromEmail_ASupportingPartIsMissingOrNotThisEmails_IsRefused_NoTransaction(string fault)
    {
        var outcome = await new ProcessorHarness { Channel = InvoiceSubmissionChannel.Internal }.RunAsync();
        var store = FromEmailStore();
        StageFromEmail(store, version: store.DocumentVersion, supportingSource: fault == "another source" ? Guid.NewGuid() : null);
        if (fault == "missing")
        {
            var parent = new StoredFileParent(StoredFileParentKind.Invoice, InvoiceId);
            await store.Files.Gateway.DeleteIfExistsAsync(
                StoredFileSchema.ContainerOf(StoredFilePurpose.InvoiceSupportingFile), StoredFileBlobName.Build(store.Files.TenantId, parent, EmailSupportingFile),
                ifMatch: null, CancellationToken.None);
        }

        var result = await store.Build().PersistAsync(outcome, null);

        result.Status.Should().Be(SubmissionPersistStatus.Refused);
        result.ReasonCode.Should().Be(SubmissionReasonCodes.FileUnservable);
        store.Transactions.Should().BeEmpty();
    }

    /// <summary>The metadata of a staged from-email part of <see cref="Submission"/> (the fake gateway's own dictionary: writes change the blob).</summary>
    private static Dictionary<string, string> StagedMetadata(Store store, StoredFilePurpose purpose, Guid fileId) =>
        store.Files.Gateway.Get(
            StoredFileSchema.ContainerOf(purpose),
            StoredFileBlobName.Build(store.Files.TenantId, new StoredFileParent(StoredFileParentKind.Invoice, InvoiceId), fileId))!.Metadata;

    [Theory(DisplayName = "094 round 5 (must fire): an Invoice part whose stage records a source key that cannot be read is Refused document_unavailable (fail closed), never persisted as an upload")]
    [InlineData(StoredFileBlobs.MetadataSourceDocument, "not-a-guid")]
    [InlineData(StoredFileBlobs.MetadataSourceDocument, "00000000-0000-0000-0000-000000000000")]
    [InlineData(StoredFileBlobs.MetadataSourceCommunication, "not-a-guid")]
    [InlineData(StoredFileBlobs.MetadataSourceVersion, "seven")]
    [InlineData(StoredFileBlobs.MetadataEmlParts, "1,x")]
    [InlineData(StoredFileBlobs.MetadataExtension, "../pdf")]
    // Review round 5 (uac-r2): a key that is present but blank is unreadable, never read as absent (the upload's shape).
    [InlineData(StoredFileBlobs.MetadataSourceDocument, "")]
    [InlineData(StoredFileBlobs.MetadataSourceDocument, "   ")]
    [InlineData(StoredFileBlobs.MetadataSourceCommunication, " ")]
    [InlineData(StoredFileBlobs.MetadataSourceVersion, " ")]
    [InlineData(StoredFileBlobs.MetadataEmlParts, " ")]
    [InlineData(StoredFileBlobs.MetadataSourceAttachment, " ")]
    public async Task FromEmail_AnUnreadableSourceKeyOnTheInvoicePart_IsRefused_NoTransaction(string key, string value)
    {
        var outcome = await new ProcessorHarness { Channel = InvoiceSubmissionChannel.Internal }.RunAsync();
        var store = FromEmailStore();
        StageFromEmail(store, version: store.DocumentVersion);
        StagedMetadata(store, StoredFilePurpose.InvoicePdf, FileId)[key] = value;

        var result = await store.Build().PersistAsync(outcome, null);

        result.Status.Should().Be(SubmissionPersistStatus.Refused);
        result.ReasonCode.Should().Be(SubmissionReasonCodes.DocumentUnavailable);
        store.DocumentReads.Should().BeEmpty();
        store.Transactions.Should().BeEmpty();
    }

    [Theory(DisplayName = "094 round 5 (must fire): a Supporting part whose stage records a source key that cannot be read is Refused file_unservable before any write")]
    [InlineData(StoredFileBlobs.MetadataSourceCommunication, "not-a-guid")]
    [InlineData(StoredFileBlobs.MetadataExtension, ".x/y")]
    public async Task FromEmail_AnUnreadableSourceKeyOnASupportingPart_IsRefused_NoTransaction(string key, string value)
    {
        var outcome = await new ProcessorHarness { Channel = InvoiceSubmissionChannel.Internal }.RunAsync();
        var store = FromEmailStore();
        StageFromEmail(store, version: store.DocumentVersion);
        StagedMetadata(store, StoredFilePurpose.InvoiceSupportingFile, EmailSupportingFile)[key] = value;

        var result = await store.Build().PersistAsync(outcome, null);

        result.Status.Should().Be(SubmissionPersistStatus.Refused);
        result.ReasonCode.Should().Be(SubmissionReasonCodes.FileUnservable);
        store.Transactions.Should().BeEmpty();
    }

    [Fact(DisplayName = "094 from-email (must fire): a sourced stage on a submission that is not Channel Internal is Refused document_unavailable before any read of the .eml")]
    public async Task FromEmail_ASourcedStageOnAnSpaSubmission_IsRefused()
    {
        var outcome = await new ProcessorHarness().RunAsync();
        var store = new Store { Staged = false };
        StageFromEmail(store, version: store.DocumentVersion);

        var result = await store.Build().PersistAsync(outcome, null);

        result.Status.Should().Be(SubmissionPersistStatus.Refused);
        result.ReasonCode.Should().Be(SubmissionReasonCodes.DocumentUnavailable);
        store.DocumentReads.Should().BeEmpty();
        store.Transactions.Should().BeEmpty();
    }

    [Fact(DisplayName = "094 from-email step 3 (uac-r2 K4-a, must fire): the .eml filed under another core record before step 3 is Refused document_core_record_mismatch: no transaction, no file row, no invoice")]
    public async Task FromEmail_TheEmlIsFiledElsewhereBeforeStepThree_IsRefusedCoreRecordMismatch_NothingCommitted()
    {
        var outcome = await new ProcessorHarness { Channel = InvoiceSubmissionChannel.Internal }.RunAsync();
        var store = FromEmailStore();
        store.DocumentRow = new Entity("sprk_document", Document) { ["sprk_matter"] = new EntityReference("sprk_matter", OtherMatter) };
        StageFromEmail(store, version: store.DocumentVersion);

        var result = await store.Build().PersistAsync(outcome, null);

        result.Status.Should().Be(SubmissionPersistStatus.Refused, "the job marks the submission Failed: no invoice exists");
        result.ReasonCode.Should().Be(InvoiceSubmissionErrors.DocumentCoreRecordMismatch);
        result.InvoiceId.Should().BeNull();
        store.Transactions.Should().BeEmpty();
        store.Files.Dataverse.Rows.Should().BeEmpty("no part's Stored File row is built");
        store.Submission.GetAttributeValue<EntityReference>("sprk_invoice").Should().BeNull();
    }

    [Fact(DisplayName = "094 from-email step 5 (uac-r2 K4-a, must fire): the .eml filed under another core record between the commit and the gate is undone source_check_failed, BOTH parts' blobs and rows with the invoice")]
    public async Task FromEmail_TheEmlIsFiledElsewhereBetweenTheCommitAndTheGate_IsUndone_BothPartsRemoved()
    {
        var outcome = await new ProcessorHarness { Channel = InvoiceSubmissionChannel.Internal }.RunAsync();
        // The .eml names the communication its parts were staged from (FromEmailStore's row), before and after the commit: only its filing moves.
        var store = new Store
        {
            Staged = false,
            AfterCommit = s => s.DocumentRow = new Entity("sprk_document", Document)
            {
                ["sprk_matter"] = new EntityReference("sprk_matter", OtherMatter),
                [InvoiceSubmissionPersister.DocumentRelatedCommunication] = new EntityReference("sprk_communication", EmailCommunication),
            },
        };
        store.Submission["sprk_channel"] = new OptionSetValue((int)InvoiceSubmissionChannel.Internal);
        store.DocumentRow = new Entity("sprk_document", Document)
        {
            [InvoiceSubmissionPersister.DocumentRelatedCommunication] = new EntityReference("sprk_communication", EmailCommunication),
        };
        StageFromEmail(store, version: store.DocumentVersion);

        var result = await store.Build().PersistAsync(outcome, null);

        result.Status.Should().Be(SubmissionPersistStatus.Undone);
        result.ReasonCode.Should().Be(SubmissionReasonCodes.SourceCheckFailed);
        result.UndoHeld.Should().BeFalse();
        store.TotalsCalls.Should().BeEmpty("nothing runs after a failed step 5");
        var parent = new StoredFileParent(StoredFileParentKind.Invoice, InvoiceId);
        foreach (var (purpose, fileId) in new[] { (StoredFilePurpose.InvoicePdf, FileId), (StoredFilePurpose.InvoiceSupportingFile, EmailSupportingFile) })
        {
            store.Files.Dataverse.Rows.Should().NotContainKey(fileId, "every part's Stored File row is deleted");
            store.Files.Gateway.Get(StoredFileSchema.ContainerOf(purpose), StoredFileBlobName.Build(store.Files.TenantId, parent, fileId))
                .Should().BeNull("every part's blob is deleted");
        }

        store.InvoiceExists.Should().BeFalse();
        store.UndoTransactions.Should().ContainSingle().Which.Select(d => d.Target.LogicalName)
            .Should().Equal(StoredFileSchema.Entity, StoredFileSchema.Entity, "sprk_invoice");
        store.Submission.GetAttributeValue<OptionSetValue>(InvoiceSubmissionPersister.SubmissionStatus).Value.Should().Be((int)InvoiceSubmissionStatus.Failed);
        store.Submission.GetAttributeValue<string>(InvoiceSubmissionPersister.SubmissionReasonCode).Should().Be(SubmissionReasonCodes.SourceCheckFailed);
        store.Submission.Attributes.Should().NotContainKey(InvoiceSubmissionPersister.SubmissionInvoice);
        store.Deletes.Select(d => d.Table).Should().NotContain(["sprk_communication", "sprk_document"], "the .eml and its communication are never touched");
    }

    [Fact(DisplayName = "094 x 098 end to end (must not fire): a from-email invoice the REAL persister commits (Channel Internal, no document link, every Stored File sourced from the .eml) is visible to its own firm when its .eml carries the submission marker")]
    public async Task FromEmailInvoice_CommittedByThePersister_IsVisibleToTheFirm()
    {
        var decision = await CommitFromEmailAndDecideAsync(emlMarked: true);

        decision.IsVisible(InvoiceId).Should().BeTrue(decision.HiddenSummary());
        decision.Faulted.Should().BeFalse();
    }

    [Fact(DisplayName = "094 x 098 end to end (control, must fire): the same from-email invoice whose .eml is Restricted WITHOUT the submission marker stays hidden from the firm (source_hidden)")]
    public async Task FromEmailInvoice_CommittedByThePersister_UnmarkedRestrictedEml_IsHidden()
    {
        var decision = await CommitFromEmailAndDecideAsync(emlMarked: false);

        decision.IsVisible(InvoiceId).Should().BeFalse();
        decision.HiddenSummary().Should().Contain(
            Sprk.Bff.Api.Infrastructure.ExternalAccess.InvoiceVisibilityResult.CodeOf(
                Sprk.Bff.Api.Infrastructure.ExternalAccess.InvoiceHiddenReason.SourceHidden));
    }

    /// <summary>
    /// Commits a from-email submission through the REAL persister, projects the committed rows for the firm, and seeds the
    /// <c>.eml</c> as 095 writes it (its own Restricted narrowing, an email archive, linked to an open-thread communication,
    /// filed on a clean matter) with or without the submission marker; then asks 098's predicate.
    /// </summary>
    private static async Task<Sprk.Bff.Api.Infrastructure.ExternalAccess.InvoiceVisibilityResult> CommitFromEmailAndDecideAsync(bool emlMarked)
    {
        var outcome = await new ProcessorHarness { Channel = InvoiceSubmissionChannel.Internal }.RunAsync();
        var store = FromEmailStore();
        StageFromEmail(store, version: store.DocumentVersion);
        (await store.Build().PersistAsync(outcome, null)).Status.Should().Be(SubmissionPersistStatus.Committed);
        var world = new Sprk.Bff.Api.Tests.Infrastructure.ExternalAccess.InvoiceWorld();
        ProjectForTheFirm(store, world, withStoredFiles: true);
        world.Flags[Matter] = Sprk.Bff.Api.Infrastructure.ExternalAccess.RootRecordFlags.None;
        const int openThread = 100000000;
        world.Document(
            Document, permission: Sprk.Bff.Api.Tests.Infrastructure.ExternalAccess.InvoiceWorld.RestrictedPermission, eml: true,
            marker: emlMarked, communication: world.Communication(internalOnly: false, world.Thread(openThread)), matter: Matter);

        return await world.NewService(identity: null)
            .HideInvoicesForAsync(FirmContact(), [InvoiceId], world.RootFlags, world.CallerFirms);
    }

    private sealed class Store
    {
        /// <summary>082c-2: whether the review detail column exists (fixed per test; never the process-wide probe).</summary>
        public ReviewDetailColumnProbe ReviewDetailProbe { get; set; } = ReviewDetailColumnProbe.Fixed(present: true);

        /// <summary>
        /// 082c-2 fix round 2 (F2): the probe the commit gate (and the lifecycle it builds the supersede undo with) uses. Separate from
        /// <see cref="ReviewDetailProbe"/> on purpose: the undo can run in another delivery or process than the commit, with a probe that has not
        /// yet been asked.
        /// </summary>
        public ReviewDetailColumnProbe GateReviewDetailProbe { get; set; } = ReviewDetailColumnProbe.Fixed(present: true);

        /// <summary>
        /// 082c-2 fix round 2 (F2): Dataverse has no <see cref="InvoiceReviewDetail.Column"/>: the probe's read of it faults, and so does any
        /// write of the old invoice (the supersede undo's reopen) that names it - as Dataverse refuses an unknown attribute.
        /// </summary>
        public bool ReviewDetailColumnAbsentInDataverse { get; set; }

        private static Exception ColumnAbsentFault() =>
            new InvalidOperationException($"'sprk_invoice' entity doesn't contain attribute with Name = '{InvoiceReviewDetail.Column}'");

        public Entity Submission { get; } = new("sprk_invoicesubmission", InvoiceSubmissionPersisterTests.Submission)
        {
            ["sprk_trackingnumber"] = "INV-100.2",
            ["sprk_submissionsequence"] = 2,
            ["sprk_firminvoicenumber"] = "INV-100",
            ["sprk_vendororg"] = new EntityReference("sprk_organization", Firm),
            ["sprk_regardingmatter"] = new EntityReference("sprk_matter", Matter),
            ["createdon"] = new DateTime(2026, 6, 5, 23, 30, 0, DateTimeKind.Utc),
            ["sprk_channel"] = new OptionSetValue((int)InvoiceSubmissionChannel.Spa),
            ["sprk_processingstatus"] = new OptionSetValue((int)InvoiceSubmissionStatus.Processing),
            ["sprk_createdbyperson"] = new EntityReference("systemuser", Submitter),
            // Task 095c-4 (review K4): Dataverse's row version; every write of the submission bumps it (Apply, BumpSubmission).
            ["versionnumber"] = 1L,
        };

        /// <summary>Task 095c-4: a write of the submission by another writer (a direct firm or core-record edit, any column): its version moves.</summary>
        public void BumpSubmission() => Submission["versionnumber"] = Submission.GetAttributeValue<long>("versionnumber") + 1;

        public string MatterNumber { get; init; } = "M-1";

        public List<Entity> StoredLines { get; } = [];

        /// <summary>Task 104: the firm's earlier invoices (sprk_invoice rows with statuscode, createdon, sprk_vendororg, sprk_invoicenumber and a core lookup).</summary>
        public List<Entity> EarlierInvoices { get; } = [];

        /// <summary>Task 104: every read of the firm's earlier invoices the persister made.</summary>
        public List<QueryExpression> EarlierInvoiceQueries { get; } = [];

        /// <summary>Task 104: a fault on that read.</summary>
        public Exception? EarlierInvoiceFault { get; init; }

        /// <summary>Marks an earlier invoice that has its approval row (the store answers the approval read from it).</summary>
        public const string HasApprovalMarker = "test_hasapproval";

        private static bool IsEarlierApprovalQuery(QueryExpression q) =>
            q.EntityName == InvoiceSubmissionPersister.ApprovalEntity
            && q.Criteria.Conditions.Any(c => c.AttributeName == InvoiceSubmissionPersister.ApprovalInvoice && c.Operator == ConditionOperator.In);

        private EntityCollection AnswerEarlierApprovals(QueryExpression q)
        {
            var ids = q.Criteria.Conditions.Single().Values.Cast<Guid>().ToHashSet();
            return new EntityCollection(EarlierInvoices
                .Where(i => ids.Contains(i.Id) && i.GetAttributeValue<bool>(HasApprovalMarker))
                .Select(i => new Entity(InvoiceSubmissionPersister.ApprovalEntity, Guid.NewGuid())
                {
                    [InvoiceSubmissionPersister.ApprovalInvoice] = new EntityReference("sprk_invoice", i.Id),
                }).ToList());
        }

        private static bool IsEarlierInvoiceQuery(QueryExpression q) =>
            q.EntityName == "sprk_invoice"
            && q.Criteria.Conditions.Any(c => c.AttributeName == "sprk_vendororg")
            && q.Criteria.Conditions.Any(c => c.AttributeName == "sprk_invoicenumber");

        /// <summary>Evaluates the query's equality conditions, its orders and its top count over <see cref="EarlierInvoices"/>, as Dataverse would.</summary>
        private EntityCollection AnswerEarlierInvoices(QueryExpression q)
        {
            IEnumerable<Entity> rows = EarlierInvoices.Where(r => q.Criteria.Conditions.All(c =>
                r.Contains(c.AttributeName)
                && (r[c.AttributeName] is EntityReference er ? er.Id.Equals(c.Values.Single()) : Equals(r[c.AttributeName], c.Values.Single()))));
            IOrderedEnumerable<Entity>? ordered = null;
            foreach (var order in q.Orders)
            {
                object? Key(Entity e) => order.AttributeName == "sprk_invoiceid" ? e.Id : e.Contains(order.AttributeName) ? e[order.AttributeName] : null;
                ordered = ordered is null
                    ? (order.OrderType == OrderType.Descending ? rows.OrderByDescending(Key) : rows.OrderBy(Key))
                    : (order.OrderType == OrderType.Descending ? ordered.ThenByDescending(Key) : ordered.ThenBy(Key));
            }

            return new EntityCollection((ordered ?? rows).Take(q.TopCount ?? int.MaxValue).Select(Copy).ToList());
        }

        public List<IReadOnlyList<OrganizationRequest>> Transactions { get; } = [];
        public List<Guid> TotalsCalls { get; } = [];
        public List<RecordOwnershipContext> OwnerContexts { get; } = [];
        public Exception? TransactionFault { get; init; }
        public bool CommitDespiteFault { get; init; }
        public Exception? TotalsFault { get; set; }
        public bool SubmissionDeleted { get; init; }

        /// <summary>EB-D-226 (task 095e): the firm record's name (<c>sprk_organizationname</c>) the persister reads before it writes (null: a row with no name).</summary>
        public string? FirmRecordName { get; init; } = "Hartwell and Co LLP";

        /// <summary>EB-D-226 (task 095e): a fault the firm-name read throws.</summary>
        public Exception? FirmNameReadFault { get; init; }
        public RecordOwnerResolution Owner { get; init; } = RecordOwnerResolution.Owned(TeamId);

        /// <summary>EB-D-168a: when set, every owner question is answered by the REAL resolver over this directory (not <see cref="Owner"/>).</summary>
        public Sprk.Bff.Api.Tests.TestInfrastructure.OwnershipDirectory? Ownership { get; init; }

        /// <summary>050a review #1 / #2: the document's live row as a confirm submission's check reads it (null: unlinked, not rejected).</summary>
        public Entity? DocumentRow { get; set; }

        /// <summary>050a review #1: the document no longer exists.</summary>
        public bool DocumentDeleted { get; set; }

        /// <summary>050a review round 2, 2(a): the document's <c>versionnumber</c> as Dataverse keeps it (every read answers it).</summary>
        public long DocumentVersion { get; set; } = 7;

        /// <summary>
        /// 050a review round 3 (uac-r2 F1-b): the isolation facts the persister's existing-document check reads (the REAL synchronizer walk).
        /// By default a world with a Secure Record owner team and no rows: the document reads as not isolated.
        /// </summary>
        public Sprk.Bff.Api.Tests.DataMutation.ExternalAccess.SecureChildShareWorld Isolation { get; set; } =
            Sprk.Bff.Api.Tests.DataMutation.ExternalAccess.SecureChildShareWorld.Standard();

        /// <summary>050a review round 2, 2(a): another writer's slot between the persister's document check and its transaction.</summary>
        public Action<Store>? BeforeTransaction { get; init; }

        /// <summary>Every read of the document row (columns).</summary>
        public List<string[]> DocumentReads { get; } = [];
        public ILogger<InvoiceSubmissionPersister> Logger { get; init; } = NullLogger<InvoiceSubmissionPersister>.Instance;

        /// <summary>The column set of every submission re-read.</summary>
        public List<string[]> SubmissionReadColumns { get; } = [];

        /// <summary>Task 092: the Finance file store (real service, in-memory blob gateway and Dataverse).</summary>
        public StoredFileRig Files { get; } = new();

        /// <summary>Task 092: false, the intake's staged blob is not there (nothing was staged, or it was removed).</summary>
        public bool Staged { get; init; } = true;

        /// <summary>The blob staged for the upload of <see cref="InvoiceSubmissionPersisterTests.Submission"/> (null until <see cref="Build"/>).</summary>
        public StagedBlob? StagedBlob { get; private set; }

        /// <summary>The Stored File's status each time the totals ran (the flip must already have run).</summary>
        public List<StoredFileStatus?> FileStatusAtTotals { get; } = [];

        /// <summary>The Stored File's status now (null: no row).</summary>
        public StoredFileStatus? FileStatus => Files.Dataverse.Rows.TryGetValue(FileId, out var row)
            ? (StoredFileStatus)row.GetAttributeValue<OptionSetValue>(StoredFileSchema.Status).Value
            : null;

        /// <summary>Runs after the transaction committed (before the flip): another writer's slot.</summary>
        public Action<Store>? AfterCommit { get; init; }

        /// <summary>Task 094: every delete the commit gate's undo sent through Dataverse, with how many Stored File rows were left then.</summary>
        public List<(string Table, Guid Id, int FilesLeft)> Deletes { get; } = [];

        /// <summary>uac-r2 F4-1: the copy's Stored File status at each delete the undo sent one at a time (approval, lines).</summary>
        public List<(string Table, StoredFileStatus? CopyStatus)> CopyStatusAtDeletes { get; } = [];

        /// <summary>Task 094: the invoice and approval rows the committed transaction created (the undo deletes them).</summary>
        private HashSet<(string Table, Guid Id)> CreatedRows { get; } = [];

        /// <summary>Task 094: the REAL commit gate the last <see cref="Build"/> composed (over this store's Dataverse, file store and isolation world).</summary>
        public SubmissionCommitGate? Gate { get; private set; }

        /// <summary>Task 094: the copy <see cref="StageSourceCopy"/> staged.</summary>
        public StagedSourceCopy? SourceCopy { get; private set; }

        /// <summary>Task 094: the copy's Stored File status now (null: no row).</summary>
        public StoredFileStatus? CopyStatus => SourceCopy is { } copy && Files.Dataverse.Rows.TryGetValue(copy.Spec.FileId, out var row)
            ? (StoredFileStatus)row.GetAttributeValue<OptionSetValue>(StoredFileSchema.Status).Value
            : null;

        /// <summary>Task 094: whether the copy's staged blob is still there.</summary>
        public bool CopyBlobExists => SourceCopy is { } copy && Files.Gateway.Get(copy.Blob.Container, copy.Blob.BlobPath) is not null;

        /// <summary>
        /// Task 094 (model 9.1 step 2): stages the job's copy of <see cref="Document"/> at <see cref="DocumentVersion"/> under
        /// <see cref="StoredFileIds.ForSourceVersion"/>, with the spec the job builds (Invoice PDF, Firm-visible No, the source ids, version and SHA).
        /// </summary>
        public StagedSourceCopy StageSourceCopy()
        {
            var bytes = "%PDF-1.7 source copy"u8.ToArray();
            var spec = new StoredFileRowSpec
            {
                FileId = StoredFileIds.ForSourceVersion(SourceSubmission, DocumentVersion),
                Purpose = StoredFilePurpose.InvoicePdf,
                Parent = new StoredFileParent(StoredFileParentKind.Invoice, SourceInvoice),
                Name = "invoice.pdf",
                ContentType = "application/pdf",
                FirmVisible = false,
                SourceDocumentId = Document,
                SourceVersion = DocumentVersion,
                SourceSha256 = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes)),
                SubmissionId = SourceSubmission,
            };
            var blob = Files.Service.StageAsync(spec, new MemoryStream(bytes), CancellationToken.None).GetAwaiter().GetResult().Blob!;
            return SourceCopy = new StagedSourceCopy(spec, blob, DocumentVersion);
        }

        private void StageOnce()
        {
            if (!Staged || StagedBlob is not null)
            {
                return;
            }

            var spec = InvoiceSubmissionService.UploadFileSpec(InvoiceSubmissionPersisterTests.Submission, "invoice.pdf", InvoiceSubmissionChannel.Spa);
            StagedBlob = Files.Service.StageAsync(spec, new MemoryStream("%PDF-1.7 persister test"u8.ToArray()), CancellationToken.None)
                .GetAwaiter().GetResult().Blob!;
        }

        public InvoiceSubmissionPersister Build()
        {
            StageOnce();
            var entities = new Mock<IGenericEntityService>(MockBehavior.Strict);
            entities.Setup(e => e.RetrieveAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync((string entity, Guid id, string[] columns, CancellationToken _) => entity switch
                {
                    "sprk_invoicesubmission" when SubmissionDeleted => throw new System.ServiceModel.FaultException<OrganizationServiceFault>(new OrganizationServiceFault { ErrorCode = -2147220969 }, "Does Not Exist"),
                    "sprk_invoicesubmission" when OtherSubmissions.TryGetValue(id, out var other) => Project(columns, Copy(other)),
                    "sprk_invoicesubmission" => Capture(columns, Copy(Submission)),
                    "sprk_invoice" when OldInvoice is { } old && old.Id == id => ReadOldInvoice(columns),
                    "sprk_document" when DocumentDeleted => throw new System.ServiceModel.FaultException<OrganizationServiceFault>(new OrganizationServiceFault { ErrorCode = -2147220969 }, "Does Not Exist"),
                    "sprk_document" => ReadDocument(id, columns),
                    "sprk_organization" when FirmNameReadFault is { } nameFault => throw nameFault,
                    "sprk_organization" => new Entity(entity, id) { ["sprk_organizationname"] = FirmRecordName },
                    _ => new Entity(entity, id) { [RegardingRecordType.GetPrimaryNameField(entity)!] = "Acme v. Roe", ["sprk_matternumber"] = MatterNumber },
                });
            // The lines (the resume's read, the undo's delete loop); task 094: the gate's lineage read of the invoice goes to the isolation world.
            entities.Setup(e => e.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
                .Returns((QueryExpression q, CancellationToken _) =>
                {
                    // 082c-2 fix round 2: an environment without the column - the probe's one-row read of it faults as Dataverse faults.
                    if (ReviewDetailColumnAbsentInDataverse && q.EntityName == "sprk_invoice" && q.ColumnSet.Columns.Contains(InvoiceReviewDetail.Column))
                    {
                        return Task.FromException<EntityCollection>(ColumnAbsentFault());
                    }

                    if (IsEarlierApprovalQuery(q))
                    {
                        return EarlierInvoiceFault is { } approvalFault
                            ? Task.FromException<EntityCollection>(approvalFault)
                            : Task.FromResult(AnswerEarlierApprovals(q));
                    }

                    if (IsSupersededByQuery(q))
                    {
                        return Task.FromResult(AnswerSupersededBy(q));
                    }

                    if (IsEarlierInvoiceQuery(q))
                    {
                        EarlierInvoiceQueries.Add(q);
                        return EarlierInvoiceFault is { } fault
                            ? Task.FromException<EntityCollection>(fault)
                            : Task.FromResult(AnswerEarlierInvoices(q));
                    }

                    // Task 095c-5 review K1: the app-only read of the replaced invoice's firm hold (the invoice's own column; no linked submission).
                    if (q.EntityName == "sprk_invoice" && q.ColumnSet.Columns.Contains(InvoiceFirmHold.InvoiceHoldColumn))
                    {
                        if (HoldReadFault is { } holdFault)
                        {
                            return Task.FromException<EntityCollection>(holdFault);
                        }

                        var asked = q.Criteria.Conditions.SelectMany(c => c.Values).OfType<Guid>().ToHashSet();
                        return Task.FromResult(new EntityCollection(OldInvoice is { } held && asked.Contains(held.Id) ? [Copy(held)] : []));
                    }

                    // The submissions that name an invoice (InvoiceFirmHold's In read; 082c-2 fix round 1: InvoiceProcedureHold's Equal read, which the
                    // supersede undo makes of the old invoice): only OldInvoiceSubmissions, empty unless a test plants one.
                    if (q.EntityName == FinanceBaseValues.SubmissionEntity
                        && q.Criteria.Conditions.Any(c => c.AttributeName == InvoiceSubmissionPersister.SubmissionInvoice
                            && (c.Operator == ConditionOperator.In || c.Operator == ConditionOperator.Equal)))
                    {
                        var named = q.Criteria.Conditions.SelectMany(c => c.Values).OfType<Guid>().ToHashSet();
                        return Task.FromResult(new EntityCollection(OldInvoiceSubmissions
                            .Where(s => s.GetAttributeValue<EntityReference>(InvoiceSubmissionPersister.SubmissionInvoice) is { } r && named.Contains(r.Id))
                            .Select(Copy).ToList()));
                    }

                    return Task.FromResult(q.EntityName == InvoiceSubmissionPersister.LineEntity
                        ? new EntityCollection(StoredLines.ToList())
                        : Isolation.Answer(q));
                });

            // Task 094: the commit gate's writes - the undo's Failed write and its column clear (DBNull.Value clears), and its deletes.
            entities.Setup(e => e.UpdateAsync(FinanceBaseValues.SubmissionEntity, It.IsAny<Guid>(), It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>()))
                .Returns((string _, Guid _, Dictionary<string, object> fields, CancellationToken _) =>
                {
                    foreach (var (column, value) in fields)
                    {
                        if (value is DBNull)
                        {
                            Submission.Attributes.Remove(column);
                        }
                        else
                        {
                            Submission[column] = value;
                        }
                    }

                    return Task.CompletedTask;
                });
            entities.Setup(e => e.DeleteAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
                .Returns((string table, Guid id, CancellationToken _) =>
                {
                    if (DeleteFault == table)
                    {
                        DeleteFault = null;
                        return Task.FromException(new HttpRequestException("Dataverse unavailable"));
                    }

                    var existed = table == InvoiceSubmissionPersister.LineEntity ? StoredLines.RemoveAll(l => l.Id == id) > 0 : CreatedRows.Remove((table, id));
                    if (!existed)
                    {
                        return Task.FromException(new System.ServiceModel.FaultException<OrganizationServiceFault>(new OrganizationServiceFault { ErrorCode = -2147220969 }, "Does Not Exist"));
                    }

                    Deletes.Add((table, id, Files.Dataverse.Rows.Count));
                    CopyStatusAtDeletes.Add((table, CopyStatus));
                    return Task.CompletedTask;
                });
            entities.Setup(e => e.ExecuteTransactionAsync(It.IsAny<IReadOnlyList<OrganizationRequest>>(), It.IsAny<CancellationToken>()))
                .Returns((IReadOnlyList<OrganizationRequest> requests, CancellationToken _) =>
                {
                    if (requests.Count > 0 && requests.All(r => r is DeleteRequest))
                    {
                        return UndoTransaction(requests.Cast<DeleteRequest>().ToList());
                    }

                    if (requests is [UpdateRequest { Target.LogicalName: "sprk_invoice" } reopen])
                    {
                        return OldInvoiceTransaction(reopen);
                    }

                    Transactions.Add(requests);
                    BeforeTransaction?.Invoke(this);

                    // Dataverse's optimistic concurrency inside the transaction: a conditional update of the document at a version the row
                    // no longer has (or of a row that is gone) faults that request, and the whole transaction rolls back (MapTransactionFailure).
                    for (var index = 0; index < requests.Count; index++)
                    {
                        if (requests[index] is UpdateRequest { ConcurrencyBehavior: ConcurrencyBehavior.IfRowVersionMatches } guard
                            && guard.Target.LogicalName == "sprk_document"
                            && (DocumentDeleted || guard.Target.RowVersion != DocumentVersion.ToString(System.Globalization.CultureInfo.InvariantCulture)))
                        {
                            return Task.FromException(new DataverseTransactionException(
                                "ConcurrencyVersionMismatch", failedRequestIndex: index, outcomeUnknown: false, null));
                        }

                        // Task 095c-4 (review K4): the submission update, conditional on the version the persister re-read.
                        if (requests[index] is UpdateRequest { ConcurrencyBehavior: ConcurrencyBehavior.IfRowVersionMatches } link
                            && link.Target.LogicalName == "sprk_invoicesubmission"
                            && link.Target.RowVersion != Submission.GetAttributeValue<long>("versionnumber").ToString(System.Globalization.CultureInfo.InvariantCulture))
                        {
                            return Task.FromException(new DataverseTransactionException(
                                "ConcurrencyVersionMismatch", failedRequestIndex: index, outcomeUnknown: false, null));
                        }

                        // Task 097c: the old invoice's close, conditional on the version the persister read.
                        if (requests[index] is UpdateRequest { ConcurrencyBehavior: ConcurrencyBehavior.IfRowVersionMatches } close
                            && close.Target.LogicalName == "sprk_invoice" && !OldInvoiceMatches(close))
                        {
                            return Task.FromException(new DataverseTransactionException(
                                "ConcurrencyVersionMismatch", failedRequestIndex: index, outcomeUnknown: false, null));
                        }
                    }

                    if (TransactionFault is null || CommitDespiteFault)
                    {
                        Apply(requests);
                        AfterCommit?.Invoke(this);
                    }

                    return TransactionFault is null ? Task.CompletedTask : Task.FromException(TransactionFault);
                });

            var recordTypes = new Mock<ICommunicationDataverseService>();
            recordTypes.Setup(r => r.QueryRecordTypeRefAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new Entity("sprk_recordtype_ref", RecordTypeId) { [RegardingRecordType.RecordNumberFieldColumn] = "sprk_matternumber" });

            var ownership = new Mock<IRecordOwnershipResolver>(MockBehavior.Strict);
            var realOwnership = Ownership?.Resolver();
            ownership.Setup(o => o.ResolveOwnerAsync(It.IsAny<RecordOwnershipContext>(), It.IsAny<CancellationToken>()))
                .Callback((RecordOwnershipContext context, CancellationToken _) => OwnerContexts.Add(context))
                .Returns((RecordOwnershipContext context, CancellationToken token) =>
                    realOwnership is null ? Task.FromResult(Owner) : realOwnership.ResolveOwnerAsync(context, token));

            var totals = new Mock<IInvoiceTotalsService>(MockBehavior.Strict);
            totals.Setup(t => t.RecalculateAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
                .Returns((Guid invoiceId, CancellationToken _) =>
                {
                    TotalsCalls.Add(invoiceId);
                    FileStatusAtTotals.Add(FileStatus);
                    return TotalsFault is { } fault
                        ? Task.FromException<InvoiceTotalsCalculation>(fault)
                        : Task.FromResult(new InvoiceTotalsCalculation(0m, 0m, 0m, 0m, 0m, new Dictionary<Guid, decimal>(), null));
                });

            // Task 094: the core record exists in the isolation world (an ordinary matter unless a test made it Secure), so the gate can walk
            // the committed invoice's roots.
            if (!Isolation.Has("sprk_matter", Matter))
            {
                Isolation.OrdinaryRoot("sprk_matter", Matter);
            }

            Gate = new SubmissionCommitGate(
                entities.Object,
                Files.Service,
                InvoiceSubmissionServiceTests.IsolationOver(() => Isolation),
                Sprk.Bff.Api.Tests.DataMutation.ExternalAccess.SecureChildShareWorld.SynchronizerOver(
                    () => Isolation, new Sprk.Bff.Api.Tests.AccessControl.FakeRecordShareTable()),
                new InvoiceLifecycleService(new Mock<IFieldMappingDataverseService>().Object, NullLogger<InvoiceLifecycleService>.Instance)
                {
                    ReviewDetailProbe = GateReviewDetailProbe,
                },
                NullLogger<SubmissionCommitGate>.Instance,
                Index.Submitter)
            {
                ReviewDetailProbe = GateReviewDetailProbe,
            };

            return new InvoiceSubmissionPersister(
                entities.Object,
                recordTypes.Object,
                ownership.Object,
                new InvoiceLifecycleService(new Mock<IFieldMappingDataverseService>().Object, NullLogger<InvoiceLifecycleService>.Instance)
                {
                    ReviewDetailProbe = ReviewDetailProbe,
                },
                totals.Object,
                InvoiceSubmissionServiceTests.IsolationOver(() => Isolation),
                Files.Service,
                Gate,
                Logger,
                Index.Submitter)
            {
                ReviewDetailProbe = ReviewDetailProbe,
            };
        }

        /// <summary>
        /// The committed transaction's effect on the submission row (the only row a later read looks at) and, task 092, on the file store's
        /// Dataverse: the Stored File create lands there (one Dataverse in production), so the flip finds its row.
        /// </summary>
        private void Apply(IReadOnlyList<OrganizationRequest> requests)
        {
            foreach (var create in requests.OfType<CreateRequest>().Where(c => c.Target.LogicalName == StoredFileSchema.Entity))
            {
                Files.Dataverse.AddRow(Copy(create.Target));
            }

            // Task 094: the rows the undo deletes, and the invoice in the isolation world (filed under its core record, as the transaction files it).
            foreach (var create in requests.OfType<CreateRequest>())
            {
                switch (create.Target.LogicalName)
                {
                    case InvoiceSubmissionPersister.LineEntity:
                        StoredLines.Add(Copy(create.Target));
                        break;
                    case "sprk_invoice":
                        CreatedRows.Add(("sprk_invoice", create.Target.Id));
                        CreatedInvoices[create.Target.Id] = Copy(create.Target);
                        if (CoreLookupOf(create.Target) is { } found)
                        {
                            var (coreColumn, core) = found;
                            if (Isolation.ValueOf<bool>(core.LogicalName, core.Id, "sprk_issecure"))
                            {
                                Isolation.SecureChild("sprk_invoice", create.Target.Id, (coreColumn, core.LogicalName, core.Id));
                            }
                            else
                            {
                                Isolation.OrdinaryChild("sprk_invoice", create.Target.Id, (coreColumn, core.LogicalName, core.Id));
                            }
                        }

                        break;
                    case InvoiceSubmissionPersister.ApprovalEntity:
                        CreatedRows.Add((InvoiceSubmissionPersister.ApprovalEntity, create.Target.Id));
                        break;
                }
            }

            // Task 086: sprk_storedfile is a lineage child of sprk_invoice, so the commit gate walks the copy's roots up from its file rows
            // (SubmissionCommitGate.FileRootsAsync). Each file goes into the isolation world filed under its invoice and owned as the
            // transaction owns it (its own ownerid: the answer of the persister's Stored File question), whatever the invoice's core
            // record is: a matter, a project or a work assignment (CoreLookupOf).
            foreach (var create in requests.OfType<CreateRequest>().Where(c => c.Target.LogicalName == StoredFileSchema.Entity))
            {
                if (create.Target.GetAttributeValue<EntityReference>("sprk_invoice") is not { } invoice
                    || !CreatedInvoices.TryGetValue(invoice.Id, out var created)
                    || CoreLookupOf(created) is null)
                {
                    continue;
                }

                var invoiceLookup = ("sprk_invoice", (object)new EntityReference("sprk_invoice", invoice.Id));
                if (create.Target.GetAttributeValue<EntityReference>("ownerid") is { } owner)
                {
                    var ownerColumn = string.Equals(owner.LogicalName, "team", StringComparison.OrdinalIgnoreCase) ? "owningteam" : "owninguser";
                    Isolation.Add(StoredFileSchema.Entity, create.Target.Id,
                        (ownerColumn, new EntityReference(owner.LogicalName, owner.Id)), invoiceLookup);
                }
                else
                {
                    Isolation.Add(StoredFileSchema.Entity, create.Target.Id, invoiceLookup);
                }
            }

            foreach (var update in requests.OfType<UpdateRequest>().Where(u => u.Target.LogicalName == "sprk_invoice"))
            {
                ApplyToOldInvoice(update);
            }

            foreach (var update in requests.OfType<UpdateRequest>().Where(u => u.Target.LogicalName == "sprk_invoicesubmission"))
            {
                foreach (var (column, value) in update.Target.Attributes)
                {
                    Submission[column] = value;
                }

                BumpSubmission();
            }
        }

        /// <summary>The core record an invoice is filed under, from any of its three core lookups (matter, project, work assignment).</summary>
        private static (string Column, EntityReference Core)? CoreLookupOf(Entity invoice)
        {
            foreach (var column in new[] { "sprk_matter", "sprk_project", CoreAncestorResolver.StampColumnFor("sprk_workassignment") })
            {
                if (invoice.GetAttributeValue<EntityReference>(column) is { } core)
                {
                    return (column, core);
                }
            }

            return null;
        }

        /// <summary>
        /// Fix round (undo order): the undo's one transaction - every Stored File row of the invoice and the invoice - applied all or nothing, as
        /// Dataverse's ExecuteTransaction does. <see cref="UndoTransactionFault"/> (one shot) rolls it back. Each delete is recorded in
        /// <see cref="Deletes"/> with the Stored File rows left after it.
        /// </summary>
        private Task UndoTransaction(IReadOnlyList<DeleteRequest> deletes)
        {
            UndoTransactions.Add(deletes);
            if (UndoTransactionFault is { } fault)
            {
                UndoTransactionFault = null;
                return Task.FromException(fault);
            }

            if (deletes.Any(d => d.Target.LogicalName == StoredFileSchema.Entity ? !Files.Dataverse.Rows.ContainsKey(d.Target.Id) : !CreatedRows.Contains((d.Target.LogicalName, d.Target.Id))))
            {
                return Task.FromException(new DataverseTransactionException("ObjectDoesNotExist", failedRequestIndex: 0, outcomeUnknown: false, null));
            }

            foreach (var delete in deletes)
            {
                if (delete.Target.LogicalName == StoredFileSchema.Entity)
                {
                    Files.Dataverse.Rows.TryRemove(delete.Target.Id, out _);
                }
                else
                {
                    CreatedRows.Remove((delete.Target.LogicalName, delete.Target.Id));
                }

                Deletes.Add((delete.Target.LogicalName, delete.Target.Id, Files.Dataverse.Rows.Count));
            }

            return Task.CompletedTask;
        }

        /// <summary>Fix round: every undo transaction sent (rows and invoice), rolled back or not.</summary>
        public List<IReadOnlyList<DeleteRequest>> UndoTransactions { get; } = [];

        /// <summary>Fix round: the next single-row delete of this table faults (one shot).</summary>
        public string? DeleteFault { get; set; }

        /// <summary>
        /// Review round 5 (uac-r2 F3): the next Stored File write that withdraws a row (status Removed, the undo's withdraw) faults (one
        /// shot), as <see cref="DeleteFault"/> does for a delete. Every other Stored File write is the in-memory Dataverse's own.
        /// </summary>
        public Exception? WithdrawFault { get; set; }

        public Store()
        {
            // Moq matches the latest setup first; once the fault is spent (or for any other write) the rig's own setup answers.
            Files.Dataverse.Mock
                .Setup(e => e.UpdateIfRowVersionMatchesAsync(
                    StoredFileSchema.Entity, It.IsAny<Guid>(), It.IsAny<string>(),
                    It.Is<Dictionary<string, object>>(fields => WithdrawFault != null && fields.ContainsKey(StoredFileSchema.Status)
                        && ((OptionSetValue)fields[StoredFileSchema.Status]).Value == (int)StoredFileStatus.Removed),
                    It.IsAny<CancellationToken>()))
                .Returns(() =>
                {
                    var fault = WithdrawFault!;
                    WithdrawFault = null;
                    return Task.FromException(fault);
                });
        }

        /// <summary>Fix round: the next undo transaction faults and rolls back (one shot).</summary>
        public Exception? UndoTransactionFault { get; set; }

        /// <summary>Fix round: whether the committed invoice row is still there.</summary>
        public bool InvoiceExists => CreatedRows.Any(r => r.Table == "sprk_invoice");

        /// <summary>Task 160 A2: whether a committed transaction left an approval row.</summary>
        public bool ApprovalExists => CreatedRows.Any(r => r.Table == InvoiceSubmissionPersister.ApprovalEntity);

        // ── Task 097c: the invoice a Correction replaces ──

        /// <summary>Task 097c: re-index jobs queued by the persister and the gate.</summary>
        public IndexQueueDouble Index { get; } = new();

        /// <summary>
        /// Task 097c (review F3): reads return only the columns asked for, as Dataverse does, so a column dropped from a read (the gate's
        /// <c>sprk_resubmissionof</c>, the old invoice's status or version) fails the test instead of being answered anyway. Off by default:
        /// the older tests were written against whole rows.
        /// </summary>
        public bool ProjectReads { get; set; }

        /// <summary>Task 097c: other submission rows by id (the earlier submission a Correction names).</summary>
        public Dictionary<Guid, Entity> OtherSubmissions { get; } = [];

        /// <summary>Task 097c: the old invoice as Dataverse keeps it (statecode, statuscode, versionnumber, firm, core lookup); null: none.</summary>
        public Entity? OldInvoice { get; set; }

        /// <summary>082c-2 fix round 1: submission rows that name the old invoice (its stored outcome reason and findings), as the holds read them.</summary>
        public List<Entity> OldInvoiceSubmissions { get; } = [];

        /// <summary>Task 095c-5 review K1: non-null, the app-only read of the replaced invoice's firm hold throws this.</summary>
        public Exception? HoldReadFault { get; set; }

        /// <summary>Task 097c: the old invoice no longer exists.</summary>
        public bool OldInvoiceDeleted { get; set; }

        /// <summary>Task 097c: faults the next N reads of the old invoice.</summary>
        public int OldInvoiceReadFaults { get; set; }

        /// <summary>Task 097c: every read of the old invoice (columns).</summary>
        public List<string[]> OldInvoiceReads { get; } = [];

        /// <summary>Task 097c: every single-request transaction on the old invoice (the undo's reopen), applied or not.</summary>
        public List<UpdateRequest> OldInvoiceWrites { get; } = [];

        /// <summary>Task 097c: another writer's slot between the undo's read of the old invoice and its reopen.</summary>
        public Action<Store>? BeforeOldInvoiceWrite { get; set; }

        /// <summary>Task 097c: other live invoices that supersede the old invoice (another correction's).</summary>
        public List<Guid> OtherSupersedingInvoices { get; } = [];

        /// <summary>Task 097c: the invoices the committed transaction created, by id.</summary>
        private Dictionary<Guid, Entity> CreatedInvoices { get; } = [];

        public int OldInvoiceStatus => OldInvoice!.GetAttributeValue<OptionSetValue>("statuscode").Value;

        public long OldInvoiceVersion => OldInvoice!.GetAttributeValue<long>("versionnumber");

        /// <summary>Task 097c: another writer changes the old invoice (a status move or any edit): its version moves on.</summary>
        public void ChangeOldInvoice(int? statusCode = null, int? stateCode = null)
        {
            if (statusCode is { } status)
            {
                OldInvoice!["statuscode"] = new OptionSetValue(status);
            }

            if (stateCode is { } state)
            {
                OldInvoice!["statecode"] = new OptionSetValue(state);
            }

            OldInvoice!["versionnumber"] = OldInvoiceVersion + 1;
        }

        private Entity ReadOldInvoice(string[] columns)
        {
            OldInvoiceReads.Add(columns);
            if (OldInvoiceDeleted)
            {
                throw new System.ServiceModel.FaultException<OrganizationServiceFault>(new OrganizationServiceFault { ErrorCode = -2147220969 }, "Does Not Exist");
            }

            if (OldInvoiceReadFaults > 0)
            {
                OldInvoiceReadFaults--;
                throw new HttpRequestException("Dataverse unavailable");
            }

            return Project(columns, Copy(OldInvoice!));
        }

        private bool OldInvoiceMatches(UpdateRequest update) =>
            OldInvoice is { } old && !OldInvoiceDeleted && update.Target.Id == old.Id
            && update.Target.RowVersion == OldInvoiceVersion.ToString(System.Globalization.CultureInfo.InvariantCulture);

        private void ApplyToOldInvoice(UpdateRequest update)
        {
            foreach (var (column, value) in update.Target.Attributes)
            {
                OldInvoice![column] = value;
            }

            OldInvoice!["versionnumber"] = OldInvoiceVersion + 1;
        }

        private Task OldInvoiceTransaction(UpdateRequest update)
        {
            BeforeOldInvoiceWrite?.Invoke(this);
            OldInvoiceWrites.Add(update);
            if (ReviewDetailColumnAbsentInDataverse && update.Target.Contains(InvoiceReviewDetail.Column))
            {
                return Task.FromException(ColumnAbsentFault());
            }

            // As Dataverse: only a conditional update is refused at a stale version; an unconditional one overwrites.
            if (update.ConcurrencyBehavior == ConcurrencyBehavior.IfRowVersionMatches && !OldInvoiceMatches(update))
            {
                return Task.FromException(new DataverseTransactionException("ConcurrencyVersionMismatch", failedRequestIndex: 0, outcomeUnknown: false, null));
            }

            ApplyToOldInvoice(update);
            return Task.CompletedTask;
        }

        private static bool IsSupersededByQuery(QueryExpression q) =>
            q.EntityName == "sprk_invoice" && q.Criteria.Conditions.Any(c => c.AttributeName == "sprk_supersedesinvoice");

        private EntityCollection AnswerSupersededBy(QueryExpression q)
        {
            var target = (Guid)q.Criteria.Conditions.Single(c => c.AttributeName == "sprk_supersedesinvoice").Values.Single();
            var live = CreatedInvoices.Values
                .Where(i => CreatedRows.Contains(("sprk_invoice", i.Id)) && i.GetAttributeValue<EntityReference>("sprk_supersedesinvoice")?.Id == target)
                .Select(i => i.Id)
                .Concat(OtherSupersedingInvoices)
                .Select(id => new Entity("sprk_invoice", id));
            return new EntityCollection(live.Take(q.TopCount ?? int.MaxValue).ToList());
        }

        private Entity ReadDocument(Guid id, string[] columns)
        {
            DocumentReads.Add(columns);
            var row = DocumentRow is null ? new Entity("sprk_document", id) : Copy(DocumentRow);
            row["versionnumber"] = DocumentVersion;
            return row;
        }

        private Entity Capture(string[] columns, Entity row)
        {
            SubmissionReadColumns.Add(columns);
            return Project(columns, row);
        }

        private Entity Project(string[] columns, Entity row)
        {
            if (!ProjectReads)
            {
                return row;
            }

            foreach (var column in row.Attributes.Keys.Where(c => !columns.Contains(c)).ToList())
            {
                row.Attributes.Remove(column);
            }

            return row;
        }

        private static Entity Copy(Entity row)
        {
            var copy = new Entity(row.LogicalName, row.Id);
            foreach (var (column, value) in row.Attributes)
            {
                copy[column] = value;
            }

            return copy;
        }
    }
}
