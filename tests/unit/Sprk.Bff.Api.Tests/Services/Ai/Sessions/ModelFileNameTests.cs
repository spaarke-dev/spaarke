using System.Text.Json;
using Azure.Search.Documents.Indexes;
using FluentAssertions;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using Sprk.Bff.Api.Api.Ai;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Infrastructure.Cache;
using Sprk.Bff.Api.Models.Ai;
using Sprk.Bff.Api.Models.Ai.Chat;
using Sprk.Bff.Api.Models.Ai.SemanticSearch;
using Sprk.Bff.Api.Models.Workspace;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Ai.Chat;
using Sprk.Bff.Api.Services.Ai.Chat.Middleware;
using Sprk.Bff.Api.Services.Ai.LinearConsumers;
using Sprk.Bff.Api.Services.Ai.SemanticSearch;
using Sprk.Bff.Api.Services.Ai.Sessions;
using Sprk.Bff.Api.Services.Ai.Tools;
using Sprk.Bff.Api.Services.Ai.Workflows;
using Sprk.Bff.Api.Tests.TestSupport;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Ai.Sessions;

/// <summary>A file name as the model reads it, and the texts for the model that name a file.</summary>
public class ModelFileNameTests
{
    internal const string Name = "lease\".\r\n\r\nOther\ttext.pdf";
    internal const string Shown = "lease. Other text.pdf";

    /// <summary>A text for the model (plain, or JSON as a tool result is sent) names <see cref="Name"/> only as <see cref="Shown"/>.</summary>
    internal static void ShouldNameTheFileThisWay(string? text) =>
        text.Should().Contain(Shown).And.NotContain("Other\ttext").And.NotContain("Other\\ttext");

    /// <summary>The whole tool result, in the JSON the model is sent: data, summary, citations and widget.</summary>
    internal static string AsTheModelGetsIt(ToolResult result) => JsonSerializer.Serialize(result, AIJsonUtilities.DefaultOptions);

    [Theory]
    [InlineData("Lease (final) - Müller & Co_v2.pdf", "Lease (final) - Müller & Co_v2.pdf")]
    [InlineData(Name, Shown)]
    [InlineData("a\u0000b\u2028c\u202Ed.pdf", "a b cd.pdf")]
    [InlineData("le\U000E0041\U000E0042ase.pdf", "lease.pdf")]
    [InlineData("\u201Clease\u201D.pdf", "lease.pdf")]
    [InlineData("  lease.pdf\n", "lease.pdf")]
    [InlineData("\"\n\"", "file")]
    [InlineData(null, "file")]
    public void Of_IsOneLineWithoutDoubleQuotes(string? name, string expected) =>
        ModelFileName.Of(name).Should().Be(expected);

    [Fact]
    public void Of_ALongName_IsCutAndKeepsItsExtension()
    {
        var name = ModelFileName.Of(new string('a', 500) + ".pdf");

        name.Should().HaveLength(ModelFileName.MaxLength).And.StartWith("aaa").And.EndWith("….pdf");
        ModelFileName.Of(name).Should().Be(name);
    }

    [Theory]
    [InlineData(". ends in a sentence of its own")]
    [InlineData(".an-ending-that-is-no-extension")]
    public void Of_ALongNameWithoutAnExtension_IsCut(string ending) =>
        ModelFileName.Of(new string('a', 200) + ending).Should().HaveLength(ModelFileName.MaxLength).And.EndWith("a…");

    [Fact]
    public void Of_DoesNotCutACharacterInTwo()
    {
        var name = ModelFileName.Of(string.Concat(Enumerable.Repeat("\U0001F4C4", 100)) + ".pdf");

        name.Should().HaveLength(ModelFileName.MaxLength - 1).And.EndWith("….pdf");
        name.EnumerateRunes().Should().NotContain(System.Text.Rune.ReplacementChar);
    }

    [Fact]
    public void EveryTextForTheModel_NamesTheFileThisWay()
    {
        var file = new ChatSessionFile("f1", Name, "application/pdf", 10, "f1_s_0", DateTimeOffset.UnixEpoch);
        var attachment = new ChatMessageAttachment(Name, "application/pdf", "Text.");
        string[] texts =
        [
            SprkChatAgentFactory.BuildSessionFilesManifestSuffix([file], "f1"),
            ChatEndpoints.ComposeMessageWithAttachments("Hello", [attachment]),
            ChatEndpoints.ComposeMessageWithAttachments("Hello", [], [Name]),
            ChatEndpoints.BuildTurnScanInput("Hello", [attachment], null).Documents[0],
            PromptShieldChatMiddleware.LeftOutTogetherNote(Name),
            SprkChatAgentFactory.FormatVisibleStateFields(new WorkspaceTabVisibleState.DocumentViewer(Name, "application/pdf", 10, false, null)),
            SessionFileTextCheck.RefusedNote(Name),
            SessionFileTextCheck.NotInFullNote(Name),
            SessionFileTextCheck.NotReachedNote(Name),
            SessionFileTextSource.BuildMultiFileInlineText([file with { ExtractedText = "Text." }]),
            new MultiDocumentContextResult(
                [new DocumentChunkGroup("d1", Name, [new DocumentChunk("Text.", null, 1, 0, 1)], 1, 1, 1, false)],
                [new DocumentChunk("Text.", null, 1, 0, 1)],
                1, false).FormatForSystemPrompt(),
            MatterSummaryWorkflow.BuildDocumentFact(JsonSerializer.SerializeToElement(new { sprk_documentname = Name })).Name!,
        ];

        texts.Should().AllSatisfy(text => text.Should().Contain(Shown).And.NotContain("Other\ttext"));
        texts[0].Should().Contain($"{Shown} (active) [fileId f1]").And.Contain($"({Shown}, fileId f1)");
        texts[4].Should().Contain($"\"{Shown}\"");
        texts[^2].Should().Contain($"[Document: {Shown}]");
        texts[^1].Should().Be(Shown);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void IfNamed_ABlankName_StaysAsItIs(string? name) => ModelFileName.IfNamed(name).Should().Be(name);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SessionFileText_ASingleFileAndALeftOutFile_AreHeadedByTheName(bool usableFileHasTheName)
    {
        var read = new ChatSessionFile("f1", usableFileHasTheName ? Name : "a.pdf", "application/pdf", 10, "f1_s_0", DateTimeOffset.UnixEpoch) { ExtractedText = "Text." };
        var left = new ChatSessionFile("f2", usableFileHasTheName ? "b.pdf" : Name, "application/pdf", 10, "f2_s_0", DateTimeOffset.UnixEpoch)
        {
            ExtractedText = "Other.",
            IsNotReached = true,
        };

        var text = (await TextSource(Mock.Of<IRagService>()).FetchAsync("t1", "s1", [read, left], CancellationToken.None)).ExtractedText;

        ShouldNameTheFileThisWay(text);
        text.Should().Contain($"=== File: {(usableFileHasTheName ? Shown : "a.pdf")} ===\nText.")
            .And.Contain($"=== File: {(usableFileHasTheName ? "b.pdf" : Shown)} ===\n[This file was not read");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SessionFileText_FromTheIndex_HeadsEachFilesPassagesWithTheName(bool chunkIdsNameTheDocument)
    {
        ChatSessionFile[] files =
        [
            new("f1", Name, "application/pdf", 10, chunkIdsNameTheDocument ? "d1_s_0" : "c1", DateTimeOffset.UnixEpoch),
            new("f2", "b.pdf", "application/pdf", 10, "d2_s_0", DateTimeOffset.UnixEpoch),
        ];
        var rag = new Mock<IRagService>();
        rag.Setup(r => r.SearchAsync(It.IsAny<string>(), It.IsAny<RagSearchOptions>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new RagSearchResponse
            {
                Results =
                [
                    new RagSearchResult { Id = files[0].SearchDocumentIdsCsv, DocumentId = "d1", DocumentName = Name, Content = "First." },
                    new RagSearchResult { Id = "d2_s_0", DocumentId = "d2", DocumentName = "b.pdf", Content = "Second." },
                ],
            });

        var text = (await TextSource(rag.Object).FetchAsync("t1", "s1", files, CancellationToken.None)).ExtractedText;

        ShouldNameTheFileThisWay(text);
        text.Should().Contain($"=== File: {Shown} ===").And.Contain("=== File: b.pdf ===");
    }

    [Fact]
    public async Task ActionRunner_NamesTheDocumentAndTheReferenceSourcesThisWay()
    {
        var openAi = new Mock<IOpenAiClient>();
        var prompts = new List<string>();
        openAi.Setup(o => o.GetStructuredCompletionRawAsync(
                It.IsAny<string>(), It.IsAny<BinaryData>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<int?>(), It.IsAny<float?>(),
                It.IsAny<CancellationToken>()))
            .Callback((string prompt, BinaryData _, string _, string? _, int? _, float? _, CancellationToken _) => prompts.Add(prompt))
            .ReturnsAsync("{}");
        var runner = new ActionRunner(
            openAi.Object, new PromptSchemaRenderer(NullLogger<PromptSchemaRenderer>.Instance), NullLogger<ActionRunner>.Instance,
            referenceRetrieval: ReferencesFrom(Name));
        var action = new AnalysisAction
        {
            Id = Guid.NewGuid(),
            Name = "Review",
            SystemPrompt = "Review the document.",
            OutputSchemaJson = "{\"type\":\"object\"}",
            AllowsKnowledge = true,
        };

        await runner.RunAsync(
            action, new DocumentText { FileName = Name, ExtractedText = "Text." },
            new LinearRunContext { ConsumerType = "test", TenantId = "t1" }, CancellationToken.None);

        var prompt = prompts.Should().ContainSingle().Subject;
        ShouldNameTheFileThisWay(prompt);
        prompt.Should().Contain($"Document: {Shown}\n").And.Contain($"[{Shown}] Standard clause.");
    }

    [Fact]
    public async Task SemanticSearchTool_NamesEachDocumentThisWay()
    {
        var search = new Mock<ISemanticSearchService>();
        search.Setup(s => s.SearchAsync(It.IsAny<SemanticSearchRequest>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new SemanticSearchResponse
            {
                Results = [new SearchResult { DocumentId = "d1", Name = Name, CombinedScore = 0.9 }],
                Metadata = new SearchMetadata { TotalResults = 1, ReturnedResults = 1 },
            });
        var openAi = new Mock<IOpenAiClient>();
        var prompts = new List<string>();
        openAi.Setup(o => o.GetCompletionAsync(It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<int?>(), It.IsAny<CancellationToken>()))
            .Callback((string prompt, string? _, int? _, CancellationToken _) => prompts.Add(prompt))
            .ReturnsAsync("Answer.");
        var handler = new SemanticSearchToolHandler(
            search.Object, PermitAllRetrievalAccessTrim.Instance, openAi.Object,
            new PromptSchemaRenderer(NullLogger<PromptSchemaRenderer>.Instance), NullLogger<SemanticSearchToolHandler>.Instance);
        var tool = new AnalysisTool { Id = Guid.NewGuid(), Name = "search_documents", Configuration = "{\"query\":\"rent\",\"scope\":\"all\"}" };
        var context = new ToolExecutionContext
        {
            AnalysisId = Guid.NewGuid(),
            TenantId = "t1",
            Document = new DocumentContext { DocumentId = Guid.NewGuid(), Name = "Lease", ExtractedText = "Text." },
            CallerObjectId = "caller",
        };

        var result = await handler.ExecuteAsync(context, tool, CancellationToken.None);
        await handler.ExecuteAsync(
            context with
            {
                ActionSystemPrompt = "{\"$schema\":\"https://spaarke.com/schemas/prompt/v1\",\"instruction\":{\"task\":\"List {{searchResults}}\"}}",
            },
            tool, CancellationToken.None);

        ShouldNameTheFileThisWay(result.Summary);
        ShouldNameTheFileThisWay(AsTheModelGetsIt(result));
        ShouldNameTheFileThisWay(prompts.Should().ContainSingle().Subject);
    }

    private static SessionFileTextSource TextSource(IRagService rag) =>
        new(rag, FakeFileCheck.Off(), NullLogger<SessionFileTextSource>.Instance);

    /// <summary>A reference retrieval that answers from its result cache: one chunk of the source <paramref name="sourceName"/>.</summary>
    internal static ReferenceRetrievalService ReferencesFrom(string sourceName)
    {
        var cache = new Mock<ITenantCache>();
        cache.Setup(c => c.GetAsync<ReferenceSearchResponse>(
                It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ReferenceSearchResponse
            {
                Query = "q",
                Results = [new ReferenceSearchResult { Id = "r1", KnowledgeSourceId = "k1", KnowledgeSourceName = sourceName, Content = "Standard clause." }],
            });

        return new ReferenceRetrievalService(
            new Mock<SearchIndexClient>().Object, Mock.Of<IOpenAiClient>(), Mock.Of<IEmbeddingCache>(), cache.Object,
            Options.Create(new AiSearchOptions()), NullLogger<ReferenceRetrievalService>.Instance);
    }
}
