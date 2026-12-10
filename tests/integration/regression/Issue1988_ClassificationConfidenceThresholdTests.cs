using FluentAssertions;
using Sprk.Bff.Api.Services.Jobs;
using Sprk.Bff.Api.Tests.Seam.Finance;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.Regression;

/// <summary>
/// ebilling-r1 DEF-018 (#1988): <c>FinanceOptions.ClassificationConfidenceThreshold</c> was declared (Finance Intelligence MVP,
/// "if confidence &lt; configurable threshold → classify as Unknown, send to review anyway") but never read. A NotInvoice answer
/// skipped review at ANY confidence, so an invoice the model was unsure about was never seen by a person. Now an answer below
/// the threshold is written Unknown with To Review, and the model's own confidence is written unchanged. Runs the REAL handler
/// over the REAL facade and Action runner (the seam harness); only the model output and the threshold vary.
/// </summary>
public sealed class Issue1988_ClassificationConfidenceThresholdTests
{
    private const int ToReview = 100000000;
    private const string ContractText = "Master services agreement between the parties.";
    private const string InvoiceText = "INVOICE INV-7 from Acme LLP. Total due 1250.50 USD.";

    private static string Output(string classification, decimal confidence) =>
        $$"""{"classification":"{{classification}}","confidence":{{confidence.ToString(System.Globalization.CultureInfo.InvariantCulture)}},"hints":null,"reasoning":"r"}""";

    [Theory(DisplayName = "DEF-018: a low-confidence answer is written Unknown and goes to review, with the model's confidence kept")]
    [InlineData("NotInvoice", 0.40)]
    [InlineData("NotInvoice", 0.49)]
    [InlineData("InvoiceCandidate", 0.30)]
    public async Task ProcessAsync_AnswerBelowTheDefaultThreshold_WritesUnknownToReview(string modelSaid, double confidence)
    {
        var h = new AttachmentClassificationJobHandlerTests.Harness(ContractText, Output(modelSaid, (decimal)confidence));

        var outcome = await h.Sut.ProcessAsync(h.Job(), CancellationToken.None);

        outcome.Status.Should().Be(JobStatus.Completed);
        h.Written!["sprk_classification"].Should().Be("Unknown", $"the model said {modelSaid} at {confidence}, below the 0.5 default");
        h.Written["sprk_invoicereviewstatus"].Should().Be(ToReview, "an unsure answer is seen by a person");
        h.Written["sprk_classificationconfidence"].Should().Be((decimal)confidence, "the model's own confidence is kept");
    }

    [Fact(DisplayName = "DEF-018 must-not-fire: a NotInvoice answer at the threshold or above keeps NotInvoice and skips review")]
    public async Task ProcessAsync_NotInvoiceAtTheThreshold_KeepsNotInvoiceWithoutReview()
    {
        var h = new AttachmentClassificationJobHandlerTests.Harness(ContractText, Output("NotInvoice", 0.5m));

        await h.Sut.ProcessAsync(h.Job(), CancellationToken.None);

        h.Written!["sprk_classification"].Should().Be("NotInvoice");
        h.Written.Should().NotContainKey("sprk_invoicereviewstatus");
    }

    [Fact(DisplayName = "DEF-018: the configured threshold is the one read (0.8 sends a 0.7 NotInvoice to review; 0.6 does not)")]
    public async Task ProcessAsync_ConfiguredThreshold_DecidesTheRouting()
    {
        var strict = new AttachmentClassificationJobHandlerTests.Harness(ContractText, Output("NotInvoice", 0.7m), confidenceThreshold: 0.8m);
        await strict.Sut.ProcessAsync(strict.Job(), CancellationToken.None);
        strict.Written!["sprk_classification"].Should().Be("Unknown");
        strict.Written["sprk_invoicereviewstatus"].Should().Be(ToReview);

        var lenient = new AttachmentClassificationJobHandlerTests.Harness(ContractText, Output("NotInvoice", 0.7m), confidenceThreshold: 0.6m);
        await lenient.Sut.ProcessAsync(lenient.Job(), CancellationToken.None);
        lenient.Written!["sprk_classification"].Should().Be("NotInvoice");
        lenient.Written.Should().NotContainKey("sprk_invoicereviewstatus");
    }

    [Fact(DisplayName = "DEF-018 must-not-fire: a confident invoice candidate stays an invoice candidate")]
    public async Task ProcessAsync_ConfidentInvoiceCandidate_StaysInvoiceCandidate()
    {
        var h = new AttachmentClassificationJobHandlerTests.Harness(InvoiceText, Output("InvoiceCandidate", 0.92m));

        await h.Sut.ProcessAsync(h.Job(), CancellationToken.None);

        h.Written!["sprk_classification"].Should().Be("InvoiceCandidate");
        h.Written["sprk_invoicereviewstatus"].Should().Be(ToReview);
    }
}
