using System.Text.Json;
using System.Text.RegularExpressions;
using FluentAssertions;
using Sprk.Bff.Api.Api.Ai;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Ai.Narrators;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Services.Ai.Workflows;
using Xunit;

namespace Sprk.Bff.Api.Tests.Contract.Catalog;

/// <summary>
/// The producers of an <c>email</c>-disposition output: the code that writes the envelope's HTML, and the Binding rows that
/// send it. Each listed producer writes its HTML itself and encodes every text it takes from a model or a user. A new
/// producer is added here together with a test of that.
/// </summary>
/// <remarks>
/// <para>The list is of code that names <c>htmlBody</c>. A coded workflow that returns JSON it did not write, such as the
/// JSON of a model, names no <c>htmlBody</c>: no list shows that one.</para>
/// <b>Component Justification (CLAUDE.md §11)</b>: (1) <i>Existing</i>: <c>OutputRouter</c> sends the output of a coded Action
/// only, whatever code wrote it. (2) <i>Extension</i>: what a workflow puts in <c>htmlBody</c> is plain text in a payload, so
/// no type can carry it. (3) <i>Cost of doing nothing</i>: nothing names the code whose HTML the platform sends as an email.
/// </remarks>
public partial class EmailDispositionProducersContractTests
{
    private static readonly string[] Writers =
    [
        "Services/Ai/Narrators/DailyBriefingCompositeService.cs",
        "Services/Ai/Workflows/SendUploadNotificationWorkflow.cs",
    ];

    // It reads the envelope and hands it to the sender.
    private const string Reader = "Services/Ai/OutputRouter.cs";

    // It sets the HTML part of an .eml file, which is no envelope.
    private const string MimeWriter = "Services/Office/OfficeEmailEnricher.cs";

    // An assignment; the name in quotes, as a JSON property has it; a parameter, as a positional record has one; a named argument.
    [GeneratedRegex(
        @"\bhtmlBody\b\s*=(?!=)|""htmlBody\\?""|[\w?>\]]\s+htmlBody\s*(?:[,)]|$)|(?:^|[(,])\s*htmlBody\s*:(?!:)",
        RegexOptions.IgnoreCase)]
    private static partial Regex EnvelopeHtml();

    [Fact]
    public void TheCodeThatWritesTheEnvelopesHtml_IsTheListedCode()
    {
        var folder = Path.Combine(FindRepoRoot(), "src", "server", "api", "Sprk.Bff.Api");

        var found = Directory.EnumerateFiles(folder, "*.cs", SearchOption.AllDirectories)
            .Select(file => (Path: Path.GetRelativePath(folder, file).Replace('\\', '/'), File: file))
            .Where(file => !file.Path.StartsWith("obj/", StringComparison.Ordinal) && !file.Path.StartsWith("bin/", StringComparison.Ordinal))
            .Where(file => File.ReadLines(file.File).Any(NamesEnvelopeHtml))
            .Select(file => file.Path);

        found.Should().BeEquivalentTo([.. Writers, Reader, MimeWriter]);
    }

    [Theory]
    [InlineData("                htmlBody = BuildEmailHtml(response),", true)]
    [InlineData("                HtmlBody = text,", true)]
    [InlineData("""            writer.WriteString("htmlBody", text);""", true)]
    [InlineData("""        var json = "{\"htmlBody\":" + text;""", true)]
    [InlineData("    private sealed record Email(string[] To, string Subject, string HtmlBody);", true)]
    [InlineData("    private sealed record Email(string[] To, string? HtmlBody, string Subject);", true)]
    [InlineData("        string HtmlBody", true)]
    [InlineData("        return new Email(to, subject, HtmlBody: text);", true)]
    [InlineData("            HtmlBody: text);", true)]
    [InlineData("            // subject / htmlBody = the text", false)]
    [InlineData("    /// <c>htmlBody = text</c>", false)]
    [InlineData("        var html = message.HtmlBody;", false)]
    [InlineData("        if (message.HtmlBody == null)", false)]
    [InlineData("        var body = message.TextBody ?? StripHtml(message.HtmlBody);", false)]
    [InlineData("    public required string HtmlBody { get; init; }", false)]
    public void TheScan_FindsCodeThatWritesTheHtml_AndNothingElse(string line, bool isFound) =>
        NamesEnvelopeHtml(line).Should().Be(isFound);

    [Theory]
    [InlineData("infra/dataverse/sprk_playbookconsumer-rows.json", "consumerType", "consumerCode", "disposition")]
    [InlineData("scripts/seed-data/ai-content/sprk_playbookconsumer.json", "sprk_consumertype", "sprk_consumercode", "sprk_disposition")]
    public void TheBindingRowsWithTheEmailDisposition_AreTheDailyBriefings(string path, string type, string code, string disposition)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(FindRepoRoot(), path)));

        doc.RootElement.GetProperty("rows").EnumerateArray()
            .Where(row => row.TryGetProperty(disposition, out var value) && value.ValueKind == JsonValueKind.Number
                          && value.GetInt32() == (int)BindingDisposition.Email)
            .Select(row => $"{row.GetProperty(type).GetString()}/{row.GetProperty(code).GetString()}")
            .Should().Equal($"{ConsumerTypes.DailyBriefingNarrate}/email");
    }

    private const string Markup = "<a href=\"https://example.test/a\">words</a>";
    private const string EncodedMarkup = "&lt;a href=&quot;https://example.test/a&quot;&gt;words&lt;/a&gt;";

    [Fact]
    public void TheDailyBriefing_EncodesEveryTextInItsHtml()
    {
        var html = DailyBriefingCompositeService.BuildEmailHtml(new DailyBriefingNarrateResponse
        {
            Tldr = new TldrResult { Summary = Markup, KeyTakeaways = [Markup] },
            ChannelNarratives = [new ChannelNarrationResult { Category = Markup, Bullets = [new NarrativeBulletDto { Narrative = Markup }] }],
            GeneratedAtUtc = DateTimeOffset.UnixEpoch,
            FailedChannels = [Markup],
        });

        html.Should().NotContain("<a ");
        Regex.Count(html, Regex.Escape(EncodedMarkup)).Should().Be(5);
    }

    [Fact]
    public async Task TheUploadNotification_EncodesTheFileName()
    {
        var output = await new SendUploadNotificationWorkflow().ExecuteAsync(
            new CodedWorkflowContext { ArgumentsJson = JsonSerializer.Serialize(new { fileName = Markup }), ActingUserEmail = "a@example.test" },
            CancellationToken.None);

        JsonSerializer.SerializeToElement(output).GetProperty("email").GetProperty("htmlBody").GetString()
            .Should().Contain(EncodedMarkup).And.NotContain("<a ");
    }

    private static bool NamesEnvelopeHtml(string line) =>
        !line.TrimStart().StartsWith("//", StringComparison.Ordinal) && EnvelopeHtml().IsMatch(line);

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Spaarke.sln")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new InvalidOperationException("Could not locate the repo root (Spaarke.sln).");
    }
}
