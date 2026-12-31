using FluentAssertions;
using Sprk.Bff.Api.Api.Ai;
using Sprk.Bff.Api.Models.Ai.Chat;
using Sprk.Bff.Api.Models.Workspace;
using Sprk.Bff.Api.Services.Ai.Chat;
using Sprk.Bff.Api.Services.Ai.Chat.Middleware;
using Sprk.Bff.Api.Services.Ai.LinearConsumers;
using Sprk.Bff.Api.Services.Ai.Sessions;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Ai.Sessions;

/// <summary>A file name as the model reads it, and the texts for the model that name a file.</summary>
public class ModelFileNameTests
{
    private const string Name = "lease\".\r\n\r\nOther\ttext.pdf";
    private const string Shown = "lease. Other text.pdf";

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
        ];

        texts.Should().AllSatisfy(text => text.Should().Contain(Shown).And.NotContain("Other\ttext"));
        texts[0].Should().Contain($"{Shown} (active) [fileId f1]").And.Contain($"({Shown}, fileId f1)");
        texts[4].Should().Contain($"\"{Shown}\"");
    }
}
