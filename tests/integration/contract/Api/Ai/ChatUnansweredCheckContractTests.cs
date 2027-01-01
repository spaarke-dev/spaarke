// Contract tests for POST /api/ai/chat/sessions/{sessionId}/messages when the message check gives no answer and the model calls
// capabilities and tools (KEEP path: endpoint-contract, ADR-038 §2). The host is ChatMessageStreamingFixture's, with the check switched on and
// faked; endpoint, agent factory, middleware, tool loop, capability tool, tool adapter, orchestrator and history
// manager are the production types.

using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Azure.Core;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Models.Ai.Chat;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Ai.Chat;
using Sprk.Bff.Api.Services.Ai.Chat.Middleware;
using Sprk.Bff.Api.Services.Ai.Handlers;
using Sprk.Bff.Api.Services.Ai.Memory;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Services.Ai.Safety;
using Sprk.Bff.Api.Services.Ai.Sessions;
using Sprk.Bff.Api.Services.Identity;
using Sprk.Bff.Api.Tests.TestInfrastructure.SharedHost;
using Xunit;
using AiChatMessage = Microsoft.Extensions.AI.ChatMessage;

namespace Sprk.Bff.Api.Tests.Api.Ai;

public sealed class ChatUnansweredCheckContractTests : SharedHostTest<ChatUnansweredCheckHost>, IClassFixture<ChatUnansweredCheckHost>
{
    private const string Line = PromptShieldChatMiddleware.NotStartedMessage;

    private static readonly ChatUnansweredCheckHost.Call Reads = Capability(ChatUnansweredCheckHost.Reads);
    private static readonly ChatUnansweredCheckHost.Call Writes = Capability(ChatUnansweredCheckHost.Writes);

    /// <summary>One per test: the message rate limit counts per caller.</summary>
    private readonly string _caller = Guid.NewGuid().ToString();

    public ChatUnansweredCheckContractTests(ChatUnansweredCheckHost host)
        : base(host)
    {
    }

    [Fact]
    public async Task ACapabilityThatWrites_IsNotStarted_AndThePersonIsToldWhateverTheModelSays()
    {
        var sessionId = await CreateSessionAsync();
        Fixture.Model.Script("Let me do that.", [Writes], "All done.");

        var answer = await SendAsync(sessionId, ChatUnansweredCheckHost.NoAnswer + " please file this");

        Fixture.Writing.Runs.Should().Be(0);
        Fixture.Model.Results.Should().Equal(BindingCapabilityTool.NotStarted);
        answer.Should().Be("Let me do that.\n\n" + Line + "\n\nAll done.");
        var stored = await ReadSessionAsync(sessionId);
        stored!.Messages[^1].Content.Should().Be(answer);
        (stored.Outputs ?? []).Should().BeEmpty();
        (stored.Gates ?? []).Should().BeEmpty();
    }

    [Fact]
    public async Task SeveralCapabilitiesThatAreNotStarted_GiveOneLine()
    {
        var sessionId = await CreateSessionAsync();
        Fixture.Model.Script(null, [Writes, Writes], "All done.");

        var answer = await SendAsync(sessionId, ChatUnansweredCheckHost.NoAnswer);

        Fixture.Writing.Runs.Should().Be(0);
        Fixture.Model.Results.Should().HaveCount(2).And.AllBe(BindingCapabilityTool.NotStarted);
        answer.Should().Be(Line + "\n\nAll done.");
    }

    [Fact]
    public async Task AModelThatSaysNothing_LeavesTheLine()
    {
        var sessionId = await CreateSessionAsync();
        Fixture.Model.Script(null, [Writes], null);

        (await SendAsync(sessionId, ChatUnansweredCheckHost.NoAnswer)).Trim().Should().Be(Line);

        (await ReadSessionAsync(sessionId))!.Messages[^1].Content.Trim().Should().Be(Line);
    }

    [Fact]
    public async Task ACallInALaterRoundOfTheTurn_IsNotStartedEither_AndTheLineIsSaidOnce()
    {
        var sessionId = await CreateSessionAsync();
        Fixture.Model.ScriptRounds(null, [[Writes], [Writes]], "All done.");

        var answer = await SendAsync(sessionId, ChatUnansweredCheckHost.NoAnswer);

        Fixture.Writing.Runs.Should().Be(0);
        Fixture.Model.Rounds.Should().Be(3, "two rounds with a call, and the answer");
        Fixture.Model.Results.Should().HaveCount(2).And.AllBe(BindingCapabilityTool.NotStarted);
        answer.Should().Be(Line + "\n\nAll done.");
        (await ReadSessionAsync(sessionId))!.Messages[^1].Content.Should().Be(answer);
    }

    [Fact]
    public async Task OneThatReadsAndOneThatWrites_TheFirstRuns_AndTheLineIsSaidOnce()
    {
        var sessionId = await CreateSessionAsync();
        Fixture.Model.Script(null, [Reads, Writes], "All done.");

        var answer = await SendAsync(sessionId, ChatUnansweredCheckHost.NoAnswer);

        Fixture.Reading.Runs.Should().Be(1);
        Fixture.Writing.Runs.Should().Be(0);
        Fixture.Model.Results.Should().HaveCount(2).And.ContainSingle(r => r == BindingCapabilityTool.NotStarted);
        answer.Should().Be(Line + "\n\nAll done.");
    }

    [Fact]
    public async Task APromptedComposeCapability_IsNotStarted_UntilTheCheckAnswers()
    {
        var sessionId = await CreateSessionAsync();
        var composes = Capability(ChatUnansweredCheckHost.Composes) with { Arguments = new() { ["documentText"] = "a clause" } };
        Fixture.Model.ScriptRounds(null, [[composes], [OpensCompose]], "Done.");

        var frames = await FramesAsync(sessionId, ChatUnansweredCheckHost.NoAnswer);

        Text(frames).Should().Be(Line + "\n\nDone.");
        Fixture.Model.Results.Should().Equal(BindingCapabilityTool.NotStarted, BindingCapabilityTool.NotStarted);
        Fixture.ComposeRuns.Should().Be(0);
        await ShouldHaveOpenedAndStoredNothingAsync(sessionId, frames);

        Fixture.CheckAnswers = true;
        frames = await FramesAsync(sessionId, ChatUnansweredCheckHost.NoAnswer);

        Text(frames).Should().Be("Done.");
        Fixture.ComposeRuns.Should().Be(1);
        TabsOpened(frames).Should().ContainSingle();
        (await ReadSessionAsync(sessionId))!.Outputs.Should().ContainSingle()
            .Which.Disposition.Should().Be(DispositionRoutability.ToLedgerValue(BindingDisposition.Compose));
    }

    [Fact]
    public async Task TheWorkspaceTool_DoesNotRun_UntilTheCheckAnswers()
    {
        var sessionId = await CreateSessionAsync();
        Fixture.Model.Script(null, [OpensCompose], "Done.");

        var frames = await FramesAsync(sessionId, ChatUnansweredCheckHost.NoAnswer);

        Text(frames).Should().Be(Line + "\n\nDone.");
        Fixture.Model.Results.Should().Equal(BindingCapabilityTool.NotStarted);
        await ShouldHaveOpenedAndStoredNothingAsync(sessionId, frames);

        Fixture.CheckAnswers = true;
        frames = await FramesAsync(sessionId, ChatUnansweredCheckHost.NoAnswer);

        Text(frames).Should().Be("Done.");
        TabsOpened(frames).Should().ContainSingle();
        Fixture.Model.Results[^1].Should().Contain("workspace pane");
    }

    [Fact]
    public async Task AToolThatStoresAPin_StoresNothing_UntilTheCheckAnswers()
    {
        var sessionId = await CreateSessionAsync();
        var pin = Tool(ChatUnansweredCheckHost.PinTool, new() { ["action"] = "create", ["pinType"] = "user-preference", ["title"] = "Short answers" });
        Fixture.Model.Script(null, [pin], "Saved.");

        (await SendAsync(sessionId, ChatUnansweredCheckHost.NoAnswer)).Should().Be(Line + "\n\nSaved.");
        Fixture.Model.Results.Should().Equal(BindingCapabilityTool.NotStarted);
        PinsStored().Should().Be(0);

        Fixture.CheckAnswers = true;
        (await SendAsync(sessionId, ChatUnansweredCheckHost.NoAnswer)).Should().Be("Saved.");
        PinsStored().Should().Be(1);

        int PinsStored() => Fixture.Pins.Invocations.Count(i => i.Method.Name == nameof(IPinnedContextRepository.CreateAsync));
    }

    [Fact]
    public async Task AToolThatRunsThePlaybook_DoesNotRun_UntilTheCheckAnswers()
    {
        var sessionId = await CreateSessionAsync();
        Fixture.Model.Script(null, [Tool(ChatUnansweredCheckHost.RerunTool)], "Done.");

        (await SendAsync(sessionId, ChatUnansweredCheckHost.NoAnswer)).Should().Be(Line + "\n\nDone.");
        Fixture.Model.Results.Should().Equal(BindingCapabilityTool.NotStarted);

        Fixture.CheckAnswers = true;
        (await SendAsync(sessionId, ChatUnansweredCheckHost.NoAnswer)).Should().Be("Done.");
        Fixture.Model.Results[^1].Should().Contain("no playbook context", "the handler ran, and this session has no playbook");
    }

    [Fact]
    public async Task AToolWhoseHandlerIsNotClassified_RunsOnlyWhenTheCheckAnswers()
    {
        var sessionId = await CreateSessionAsync();
        Fixture.Model.Script(null, [Tool(ChatUnansweredCheckHost.UnlistedTool)], "Done.");

        (await SendAsync(sessionId, ChatUnansweredCheckHost.NoAnswer)).Should().Be(Line + "\n\nDone.");
        Fixture.Handler.Runs.Should().Be(0);

        Fixture.CheckAnswers = true;
        (await SendAsync(sessionId, ChatUnansweredCheckHost.NoAnswer)).Should().Be("Done.");
        Fixture.Handler.Runs.Should().Be(1);
    }

    [Fact]
    public async Task AToolThatOnlyReads_Runs()
    {
        var sessionId = await CreateSessionAsync();
        Fixture.Model.Script(
            null, [Tool(ChatUnansweredCheckHost.DatesTool, new() { ["text"] = "The lease ends on March 3, 2027." })], "On March 3.");

        (await SendAsync(sessionId, ChatUnansweredCheckHost.NoAnswer)).Should().Be("On March 3.");

        Fixture.Model.Results.Should().ContainSingle().Which.Should().Contain("2027-03-03");
    }

    [Fact]
    public async Task AToolWhoseRowIsOfTier2_AsksForAConfirmation_AndRunsWithoutOneWhenTheCheckAnswers()
    {
        var sessionId = await CreateSessionAsync();
        Fixture.Model.Script(null, [Tool(ChatUnansweredCheckHost.GatedTool)], "Please confirm.");

        (await SendAsync(sessionId, ChatUnansweredCheckHost.NoAnswer)).Should().Be("Please confirm.");

        Fixture.Handler.Runs.Should().Be(0);
        Fixture.Model.Results.Should().ContainSingle().Which.Should().NotBe(BindingCapabilityTool.NotStarted);
        (await ReadSessionAsync(sessionId))!.Gates.Should().ContainSingle(g => g.Status == PendingPlanManager.GateStatusPending);

        Fixture.CheckAnswers = true;
        await SendAsync(sessionId, ChatUnansweredCheckHost.NoAnswer);
        Fixture.Handler.Runs.Should().Be(1);
    }

    [Theory]
    [InlineData(ChatUnansweredCheckHost.MemoryTool)]
    [InlineData(ChatUnansweredCheckHost.EmailTool)]
    public async Task AToolOfTier1_StoresNothing_UntilTheCheckAnswers(string tool)
    {
        var sessionId = await CreateSessionAsync();
        Fixture.Model.Script(null, [Stores(tool)], "All done.");

        var answer = await SendAsync(sessionId, ChatUnansweredCheckHost.NoAnswer);

        Fixture.Stored.Should().BeEmpty();
        Fixture.Model.Results.Should().Equal(BindingCapabilityTool.NotStarted);
        answer.Should().Be(Line + "\n\nAll done.");
        var session = (await ReadSessionAsync(sessionId))!;
        (session.Gates ?? []).Should().BeEmpty();
        (session.Outputs ?? []).Should().BeEmpty();

        Fixture.CheckAnswers = true;
        (await SendAsync(sessionId, ChatUnansweredCheckHost.NoAnswer)).Should().StartWith("All done.").And.NotContain(Line);
        Fixture.Stored.Should().Equal(tool);
    }

    [Fact]
    public async Task SeveralToolsOfTier1_GiveOneLine()
    {
        var sessionId = await CreateSessionAsync();
        Fixture.Model.ScriptRounds(
            null,
            [[Stores(ChatUnansweredCheckHost.MemoryTool), Stores(ChatUnansweredCheckHost.EmailTool)], [Stores(ChatUnansweredCheckHost.MemoryTool)]],
            "All done.");

        (await SendAsync(sessionId, ChatUnansweredCheckHost.NoAnswer)).Should().Be(Line + "\n\nAll done.");

        Fixture.Stored.Should().BeEmpty();
        Fixture.Model.Results.Should().HaveCount(3).And.AllBe(BindingCapabilityTool.NotStarted);
    }

    [Theory]
    [InlineData(ChatUnansweredCheckHost.NoAnswer, "my tasks")] // the nested turn's own check passes
    [InlineData("please", ChatUnansweredCheckHost.NoAnswer)] // only the nested turn's own check gives no answer
    public async Task AToolInANestedTurn_StoresNothing_WhenTheOuterCheckOrItsOwnGaveNoAnswer(string message, string nestedMessage)
    {
        var sessionId = await CreateSessionAsync();
        var advises = Capability(ChatUnansweredCheckHost.Advises) with { Arguments = new() { ["documentText"] = nestedMessage } };
        Fixture.Model.Script(null, [advises], "All done.");
        Fixture.Model.ScriptNested([Tool(ChatUnansweredCheckHost.UnlistedTool), Stores(ChatUnansweredCheckHost.EmailTool)], "Two tasks.");

        (await SendAsync(sessionId, message)).Should().Be(Line + "\n\nAll done.", "the person is told once, by the outer turn");

        Fixture.Handler.Runs.Should().Be(0);
        Fixture.Stored.Should().BeEmpty();
        Fixture.Model.Results.Should().HaveCount(3);
        Fixture.Model.Results.Take(2).Should().AllBe(BindingCapabilityTool.NotStarted);
        (await ReadSessionAsync(sessionId))!.Outputs.Should().ContainSingle()
            .Which.Payload.GetProperty("acknowledgement").GetString().Should().Be("Two tasks.");

        Fixture.CheckAnswers = true;
        (await SendAsync(sessionId, message)).Should().Be("All done.");
        Fixture.Handler.Runs.Should().Be(1);
        Fixture.Stored.Should().Equal(ChatUnansweredCheckHost.EmailTool);
    }

    [Fact]
    public async Task AToolInANestedTurn_ThatOnlyReads_Runs()
    {
        var sessionId = await CreateSessionAsync();
        var advises = Capability(ChatUnansweredCheckHost.Advises) with { Arguments = new() { ["documentText"] = "my dates" } };
        Fixture.Model.Script(null, [advises], "All done.");
        Fixture.Model.ScriptNested(
            [Tool(ChatUnansweredCheckHost.DatesTool, new() { ["text"] = "The lease ends on March 3, 2027." })], "On March 3.");

        (await SendAsync(sessionId, ChatUnansweredCheckHost.NoAnswer)).Should().Be("All done.");

        Fixture.Model.Results[0].Should().Contain("2027-03-03");
    }

    [Fact]
    public async Task ACapabilityThatOnlyReads_Runs_AndThePersonIsToldNothing()
    {
        var sessionId = await CreateSessionAsync();
        Fixture.Model.Script(null, [Reads], "Here it is.");

        (await SendAsync(sessionId, ChatUnansweredCheckHost.NoAnswer)).Should().Be("Here it is.");

        Fixture.Reading.Runs.Should().Be(1);
    }

    [Fact]
    public async Task TheSameMessageSentAgain_RunsWhenTheCheckAnswers()
    {
        var sessionId = await CreateSessionAsync();
        Fixture.Model.Script(null, [Writes], "All done.");
        var message = ChatUnansweredCheckHost.NoAnswer + " please file this";
        await SendAsync(sessionId, message);
        Fixture.Writing.Runs.Should().Be(0);

        Fixture.CheckAnswers = true;
        (await SendAsync(sessionId, message)).Should().Be("All done.");

        Fixture.Writing.Runs.Should().Be(1);
    }

    private static ChatUnansweredCheckHost.Call OpensCompose => Tool(ChatUnansweredCheckHost.WorkspaceTool, new()
    {
        ["widgetType"] = "Workspace",
        ["title"] = "Compose",
        ["widgetData"] = new Dictionary<string, object?> { ["kind"] = "Workspace", ["layoutName"] = "Compose" },
    });

    /// <summary>No tab reached the page or was waited for, and neither the session ledger nor the stored tabs were written.</summary>
    private async Task ShouldHaveOpenedAndStoredNothingAsync(string sessionId, List<JsonElement> frames)
    {
        TabsOpened(frames).Should().BeEmpty();
        frames.Select(f => f.GetProperty("type").GetString()).Should().NotContain("surface_launch");
        Fixture.Acks.Invocations.Should().BeEmpty();
        var session = (await ReadSessionAsync(sessionId))!;
        (session.Outputs ?? []).Should().BeEmpty();
        (session.Gates ?? []).Should().BeEmpty();
        Fixture.Persistence.Invocations.Select(i => i.Method.Name)
            .Should().NotContain(nameof(ISessionPersistenceService.SaveTabsAsync));
    }

    /// <summary>The frames that open a tab on the page.</summary>
    private static IEnumerable<JsonElement> TabsOpened(IEnumerable<JsonElement> frames) => frames.Where(f =>
        f.GetProperty("type").GetString() == "context_event"
        && f.GetProperty("data").GetProperty("contextEventType").GetString() == "workspace_open_tab");

    private static ChatUnansweredCheckHost.Call Capability(string name) => Tool(BindingCapabilityTool.BuildFunctionName(name));

    private static ChatUnansweredCheckHost.Call Tool(string name, Dictionary<string, object?>? arguments = null) => new(name, arguments);

    /// <summary>A complete call of a tool that stores something without asking the person.</summary>
    private static ChatUnansweredCheckHost.Call Stores(string tool) => Tool(tool, tool == ChatUnansweredCheckHost.EmailTool
        ? new() { ["subject"] = "Lease", ["body"] = "The lease ends in March.", ["to"] = new[] { "test@example.com" } }
        : new() { ["scope"] = "user", ["factType"] = "keyFact", ["key"] = "Answers", ["value"] = "Short" });

    private async Task<string> CreateSessionAsync()
    {
        using var scope = Fixture.Services.CreateScope();
        var session = await scope.ServiceProvider.GetRequiredService<ChatSessionManager>()
            .CreateSessionAsync(ChatMessageStreamingFixture.TenantId, _caller, documentId: null, playbookId: null, hostContext: null);
        return session.SessionId;
    }

    private async Task<ChatSession?> ReadSessionAsync(string sessionId)
    {
        using var scope = Fixture.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<ChatSessionManager>()
            .GetSessionAsync(ChatMessageStreamingFixture.TenantId, sessionId);
    }

    /// <summary>Sends a message and returns the text of the answer's tokens.</summary>
    private async Task<string> SendAsync(string sessionId, string message) => Text(await FramesAsync(sessionId, message));

    private static string Text(IEnumerable<JsonElement> frames) => string.Concat(
        frames.Where(f => f.GetProperty("type").GetString() == "token").Select(f => f.GetProperty("content").GetString()));

    /// <summary>Sends a message and returns the frames of the answer.</summary>
    private async Task<List<JsonElement>> FramesAsync(string sessionId, string message)
    {
        using var client = Fixture.CreateClient();
        client.DefaultRequestHeaders.Authorization = new("Bearer", "test-token");
        client.DefaultRequestHeaders.Add(StreamingFakeAuthHandler.CallerHeader, _caller);
        using var response = await client.PostAsJsonAsync($"/api/ai/chat/sessions/{sessionId}/messages", new { message });
        var frames = (await response.Content.ReadAsStringAsync()).Split("\n\n", StringSplitOptions.RemoveEmptyEntries)
            .Select(frame => JsonDocument.Parse(frame["data: ".Length..]).RootElement.Clone())
            .ToList();
        frames[^1].GetProperty("type").GetString().Should().Be("done");
        return frames;
    }
}

/// <summary>
/// One host for the class, with the message check switched on, two coded capabilities, one that runs a nested turn, and some tools in the
/// catalog. The memory and the email tool have the configuration, schema and class of their rows in infra/dataverse and their real handlers.
/// </summary>
public sealed class ChatUnansweredCheckHost : ISharedHostFixture, IDisposable
{
    /// <summary>In a message: the check gives no answer, unless <see cref="CheckAnswers"/>.</summary>
    public const string NoAnswer = "WITHOUT-AN-ANSWER";

    public const string Reads = "reads-double";
    public const string Writes = "writes-double";
    public const string Advises = "advises-double";
    public const string Composes = "composes-double";

    public const string PinTool = "manage_pinned_context";
    public const string RerunTool = "analysis_rerun";
    public const string DatesTool = "extract_dates";
    public const string UnlistedTool = "unlisted_tool";
    public const string GatedTool = "gated_tool";
    public const string MemoryTool = "memory_write";
    public const string EmailTool = "email_draft";
    public const string WorkspaceTool = "send_workspace_artifact";

    private const string NestedPrompt = "The prompt of the nested turn.";

    private readonly ChatMessageStreamingFixture _base = new();
    private readonly WebApplicationFactory<Program> _host;

    public ChatUnansweredCheckHost()
    {
        var advises = BindingOf(Advises) with { ActionKind = ActionKind.Prompted, WorkflowClass = null };
        var composes = BindingOf(Composes) with
        {
            ActionKind = ActionKind.Prompted,
            WorkflowClass = null,
            Disposition = BindingDisposition.Compose,
        };
        Binding[] bindings = [BindingOf(Reads), BindingOf(Writes), advises, composes];
        _host = _base.WithWebHostBuilder(builder =>
        {
            builder.UseSetting(PromptShieldChatMiddleware.ChatPipelineEnabledConfigKey, "true");
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<IPromptShieldService>();
                services.AddSingleton<IPromptShieldService>(new Shield(this));
                services.RemoveAll<IChatClient>();
                services.AddSingleton<IChatClient>(new ChatClientBuilder(Model).UseFunctionInvocation().Build());
                services.AddScoped<ICodedWorkflow>(_ => Reading);
                services.AddScoped<ICodedWorkflow>(_ => Writing);

                var completions = new Mock<IOpenAiClient>(MockBehavior.Loose);
                completions.Setup(m => m.GetStructuredCompletionRawAsync(
                        It.IsAny<string>(), It.IsAny<BinaryData>(), It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<int?>(),
                        It.IsAny<float?>(), It.IsAny<CancellationToken>()))
                    .ReturnsAsync(() =>
                    {
                        ComposeRuns++;
                        return """{"answer":"A drafted clause."}""";
                    });
                services.RemoveAll<IOpenAiClient>();
                services.AddSingleton(completions.Object);

                var scopes = new Mock<IScopeResolverService>(MockBehavior.Loose);
                scopes.Setup(s => s.GetActionAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
                    .ReturnsAsync((Guid id, CancellationToken _) => id == composes.ActionId
                        ? new AnalysisAction
                        {
                            Id = id,
                            Name = "Compose double",
                            SystemPrompt = "Draft.",
                            OutputSchemaJson = """{"type":"object","properties":{"answer":{"type":"string"}},"required":["answer"],"additionalProperties":false}""",
                        }
                        : id == advises.ActionId
                        ? new AnalysisAction
                        {
                            Id = id,
                            Name = "Advisory double",
                            SystemPrompt = NestedPrompt,
                            GroundedToolAllowList = [UnlistedTool, EmailTool, DatesTool],
                        }
                        : new AnalysisAction { Id = id, Name = "Coded double" });
                services.RemoveAll<IScopeResolverService>();
                services.AddSingleton(scopes.Object);

                var routing = new Mock<IConsumerRoutingService>(MockBehavior.Loose);
                routing.Setup(r => r.ListTextProjectableBindingsAsync(It.IsAny<string?>(), It.IsAny<CancellationToken>()))
                    .ReturnsAsync(bindings);
                routing.Setup(r => r.GetBindingByIdAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
                    .ReturnsAsync((Guid id, CancellationToken _) => bindings.SingleOrDefault(b => b.BindingId == id));
                services.RemoveAll<IConsumerRoutingService>();
                services.AddSingleton(routing.Object);

                services.RemoveAll<IGenericEntityService>();
                services.AddSingleton(ComposeLayout());
                Acks.Setup(a => a.WaitForAckAsync(
                        It.IsAny<string>(), It.IsAny<string>(), It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()))
                    .ReturnsAsync(UiActionAckOutcome.Acknowledged);
                services.RemoveAll<IUiActionAckCoordinator>();
                services.AddSingleton(Acks.Object);
                services.RemoveAll<ISessionPersistenceService>();
                services.AddSingleton(Persistence.Object);

                services.AddScoped<IToolHandler>(_ => Handler);
                services.RemoveAll<IPinnedContextRepository>();
                services.AddSingleton(Pins.Object);
                services.RemoveAll<IMemoryItemStore>();
                services.AddSingleton(MemoryStore());
                services.RemoveAll<ISystemUserIdentityResolver>();
                services.AddSingleton(Mock.Of<ISystemUserIdentityResolver>(r =>
                    r.ResolveSystemUserIdAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()) == Task.FromResult<Guid?>(Guid.NewGuid())));
                services.RemoveAll<IDataverseUserClient>();
                services.AddSingleton(CallerDataverse());
                var tools = new Mock<AnalysisToolService>(
                    MockBehavior.Loose,
                    new HttpClient { BaseAddress = new Uri("https://test.crm.dynamics.com/api/data/v9.2/") },
                    new ConfigurationBuilder().AddInMemoryCollection(
                        new Dictionary<string, string?> { ["Dataverse:ServiceUrl"] = "https://test.crm.dynamics.com" }).Build(),
                    Mock.Of<TokenCredential>(),
                    Mock.Of<ILogger<AnalysisToolService>>());
                tools.Setup(s => s.ListToolsAsync(It.IsAny<ScopeListOptions>(), It.IsAny<CancellationToken>()))
                    .ReturnsAsync(new ScopeListResult<AnalysisTool>
                    {
                        Items =
                        [
                            Row(PinTool, nameof(ManagePinnedContextHandler)),
                            Row(RerunTool, nameof(AnalysisExecutionHandler), ToolSideEffectClass.Read) with { Configuration = """{"method":"rerun"}""" },
                            Row(DatesTool, nameof(DateExtractorHandler)),
                            Row(UnlistedTool, HandlerDouble.Id, ToolSideEffectClass.Read),
                            SeedRow("dataverse-create-record", GatedTool) with { HandlerClass = HandlerDouble.Id, JsonSchema = Row(GatedTool, HandlerDouble.Id).JsonSchema },
                            SeedRow("memory-write", MemoryTool),
                            SeedRow("email-draft", EmailTool),
                            WorkspaceRow(),
                        ],
                    });
                services.RemoveAll<AnalysisToolService>();
                services.AddScoped(_ => tools.Object);
            });
        });

        SharedHost = new SharedHostFixture(GetType());
        SharedHost.Register(() =>
        {
            Reading.Runs = 0;
            Writing.Runs = 0;
            ComposeRuns = 0;
            CheckAnswers = false;
            Handler.Runs = 0;
            Pins.Invocations.Clear();
            Acks.Invocations.Clear();
            Persistence.Invocations.Clear();
            Stored.Clear();
            Model.Results.Clear();
            Model.Rounds = 0;
        });
    }

    public SharedHostFixture SharedHost { get; }

    public ToolCallingModel Model { get; } = new();

    public WorkflowDouble Reading { get; } = new(Reads, onlyReads: true);

    public WorkflowDouble Writing { get; } = new(Writes, onlyReads: false);

    /// <summary>A tool handler that <see cref="ChatToolHandlerReads"/> does not list.</summary>
    public HandlerDouble Handler { get; } = new();

    public Mock<IPinnedContextRepository> Pins { get; } = new();

    /// <summary>The wait for the page to say that a tab is open.</summary>
    public Mock<IUiActionAckCoordinator> Acks { get; } = new();

    /// <summary>The stored session, which holds the tabs.</summary>
    public Mock<ISessionPersistenceService> Persistence { get; } = new(MockBehavior.Loose);

    /// <summary>The tools that stored a memory item or a draft, in order.</summary>
    public List<string> Stored { get; } = [];

    public bool CheckAnswers { get; set; }

    /// <summary>Runs of the model for the prompted compose capability.</summary>
    public int ComposeRuns { get; private set; }

    public IServiceProvider Services => _host.Services;

    public HttpClient CreateClient() => _host.CreateClient();

    public void Dispose()
    {
        _host.Dispose();
        _base.Dispose();
    }

    private static Binding BindingOf(string name) => new()
    {
        BindingId = Guid.NewGuid(),
        ConsumerType = name,
        ActionId = Guid.NewGuid(),
        ActionKind = ActionKind.Coded,
        WorkflowClass = name,
        Disposition = BindingDisposition.Informational,
        ToolDescription = "A capability of the test.",
    };

    private static AnalysisTool Row(string name, string handler, ToolSideEffectClass? sideEffectClass = null) => new()
    {
        Id = Guid.NewGuid(),
        Name = name,
        Description = "A tool of the test.",
        HandlerClass = handler,
        AvailableInContexts = ToolAvailabilityContext.Chat,
        JsonSchema = """{"type":"object","properties":{"text":{"type":"string"}}}""",
        OwnerType = ScopeOwnerType.System,
        SideEffectClass = sideEffectClass,
    };

    /// <summary>The row of the workspace tool, with the handler and the schema of its file in infra/dataverse. It declares no class.</summary>
    private static AnalysisTool WorkspaceRow()
    {
        using var json = RowFile("send-workspace-artifact");
        var row = json.RootElement;
        return Row(WorkspaceTool, row.GetProperty("sprk_handlerclass").GetString()!) with
        {
            JsonSchema = row.GetProperty("sprk_jsonschema").GetRawText(),
        };
    }

    private static JsonDocument RowFile(string file)
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(root.FullName, "Spaarke.sln")))
        {
            root = root.Parent ?? throw new InvalidOperationException("The repository root was not found.");
        }

        return JsonDocument.Parse(
            File.ReadAllText(Path.Combine(root.FullName, "infra", "dataverse", $"sprk_analysistool-{file}-row.json")));
    }

    /// <summary>A row with the configuration, the schema, the class and the handler of its file in infra/dataverse.</summary>
    private static AnalysisTool SeedRow(string file, string name)
    {
        using var json = RowFile(file);
        var row = json.RootElement;
        return Row(name, row.GetProperty("sprk_handlerclass").GetString()!, row.GetProperty("sprk_sideeffectclass").GetInt32() switch
        {
            100000001 => ToolSideEffectClass.Write,
            100000002 => ToolSideEffectClass.Communicate,
            var other => throw new InvalidOperationException($"The row {file} has the class {other}."),
        }) with
        {
            Configuration = row.GetProperty("sprk_configuration").GetRawText(),
            JsonSchema = row.GetProperty("sprk_jsonschema").GetRawText(),
        };
    }

    /// <summary>The Dataverse rows of the workspace layouts: one, named Compose.</summary>
    private static IGenericEntityService ComposeLayout()
    {
        var layout = new Entity("sprk_workspacelayout", Guid.NewGuid()) { ["sprk_name"] = "Compose", ["sprk_issystem"] = true };
        var entities = new Mock<IGenericEntityService>(MockBehavior.Loose);
        entities.Setup(e => e.RetrieveMultipleAsync(
                It.Is<QueryExpression>(q => q.EntityName == "sprk_workspacelayout"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new EntityCollection([layout]));
        return entities.Object;
    }

    private IMemoryItemStore MemoryStore()
    {
        var store = new Mock<IMemoryItemStore>();
        store.Setup(s => s.UpsertAsync(It.IsAny<MemoryItem>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((MemoryItem item, string _, CancellationToken _) =>
            {
                Stored.Add(MemoryTool);
                return item;
            });
        return store.Object;
    }

    private IDataverseUserClient CallerDataverse()
    {
        var client = new Mock<IDataverseUserClient>();
        client.Setup(c => c.GetAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(DataverseUserResponse.Ok(200, JsonSerializer.SerializeToElement(
                new { EntitySetName = "sprk_communications", PrimaryIdAttribute = "sprk_communicationid" })));
        client.Setup(c => c.PostAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<bool>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() =>
            {
                Stored.Add(EmailTool);
                return DataverseUserResponse.Ok(201, JsonSerializer.SerializeToElement(new { sprk_communicationid = Guid.NewGuid() }));
            });
        return client.Object;
    }

    private sealed class Shield(ChatUnansweredCheckHost host) : IPromptShieldService
    {
        public Task<PromptShieldResult> ScanAsync(PromptShieldRequest request, CancellationToken ct = default) =>
            Task.FromResult(!host.CheckAnswers && request.UserMessage.Contains(NoAnswer, StringComparison.Ordinal)
                ? PromptShieldResult.FailOpen(1)
                : PromptShieldResult.Safe(1));
    }

    public sealed class WorkflowDouble(string classRef, bool onlyReads) : ICodedWorkflow
    {
        public int Runs { get; set; }

        public string WorkflowClassRef => classRef;

        public bool PutsArgumentsInPrompt => false;

        public bool OnlyReads => onlyReads;

        public Task<object?> ExecuteAsync(CodedWorkflowContext context, CancellationToken cancellationToken)
        {
            Runs++;
            return Task.FromResult<object?>(new { ok = true });
        }
    }

    public sealed class HandlerDouble : IToolHandler
    {
        public const string Id = "HandlerOfTheTest";

        public int Runs { get; set; }

        public string HandlerId => Id;

        public ToolHandlerMetadata Metadata { get; } = new("Handler of the test", "Counts its runs.", "1.0.0", ["text/plain"], []);

        public IReadOnlyList<ToolType> SupportedToolTypes { get; } = [ToolType.Custom];

        public InvocationContextKind SupportedInvocationContexts => InvocationContextKind.Chat;

        public ToolValidationResult Validate(ToolExecutionContext context, AnalysisTool tool) => ToolValidationResult.Failure("Chat only.");

        public Task<ToolResult> ExecuteAsync(ToolExecutionContext context, AnalysisTool tool, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public ToolValidationResult ValidateChat(ChatInvocationContext context, AnalysisTool tool) => ToolValidationResult.Success();

        public Task<ToolResult> ExecuteChatAsync(ChatInvocationContext context, AnalysisTool tool, CancellationToken cancellationToken)
        {
            Runs++;
            return Task.FromResult(ToolResult.Ok(HandlerId, tool.Id, tool.Name, new { ok = true }, "Ran."));
        }
    }

    /// <summary>One call of the model: the name of a function, and its arguments.</summary>
    public sealed record Call(string Name, Dictionary<string, object?>? Arguments);

    /// <summary>A model that makes the scripted calls, round by round, and answers when it has the results of the last.</summary>
    public sealed class ToolCallingModel : IChatClient
    {
        private string? _before;
        private Call[][] _rounds = [];
        private string? _after;
        private (Call[][] Rounds, string? After) _nested = ([], null);

        /// <summary>What the calls returned to the model.</summary>
        public List<string> Results { get; } = [];

        /// <summary>How often the model was asked.</summary>
        public int Rounds { get; set; }

        public void Script(string? before, Call[] calls, string? after) => ScriptRounds(before, [calls], after);

        public void ScriptRounds(string? before, Call[][] rounds, string? after) => (_before, _rounds, _after) = (before, rounds, after);

        /// <summary>What the model does in the nested turn of <see cref="Advises"/>.</summary>
        public void ScriptNested(Call[] calls, string after) => _nested = ([calls], after);

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<AiChatMessage> messages,
            ChatOptions? options = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await Task.Yield();
            Rounds++;
            var (before, rounds, after) = messages.Any(m => m.Role == ChatRole.System && m.Text.Contains(NestedPrompt, StringComparison.Ordinal))
                ? (null, _nested.Rounds, _nested.After)
                : (_before, _rounds, _after);
            var results = messages.Reverse().TakeWhile(m => m.Role != ChatRole.User).Where(m => m.Role == ChatRole.Tool).ToList();
            if (results.Count > 0)
            {
                Results.AddRange(results[0].Contents.OfType<FunctionResultContent>().Select(r => r.Result!.ToString()!));
            }

            var text = results.Count == 0 ? before : results.Count == rounds.Length ? after : null;
            if (text is not null)
            {
                yield return new ChatResponseUpdate(ChatRole.Assistant, text);
            }

            if (results.Count < rounds.Length)
            {
                yield return new ChatResponseUpdate(ChatRole.Assistant,
                    [.. rounds[results.Count].Select((c, n) => (AIContent)new FunctionCallContent($"call-{results.Count}-{n}", c.Name, c.Arguments))]);
            }
        }

        public Task<ChatResponse> GetResponseAsync(
            IEnumerable<AiChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("A turn streams its answer.");

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose()
        {
        }
    }
}
