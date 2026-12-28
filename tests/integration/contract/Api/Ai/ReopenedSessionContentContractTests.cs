using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.ServiceModel;
using System.Text.Json;
using System.Text.Json.Nodes;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Azure.Cosmos;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api.Ai;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Models;
using Sprk.Bff.Api.Models.Ai.Chat;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Ai.Chat;
using Sprk.Bff.Api.Services.Ai.Context;
using Sprk.Bff.Api.Services.Ai.EventRules;
using Sprk.Bff.Api.Services.Ai.LinearConsumers;
using Sprk.Bff.Api.Services.Ai.PlaybookRuns;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Services.Ai.Sessions;
using Sprk.Bff.Api.Services.Ai.Telemetry;
using Sprk.Bff.Api.Services.Documents;
using Sprk.Bff.Api.Tests.Infrastructure.Cache;
using StackExchange.Redis;
using Xunit;
using static Sprk.Bff.Api.Tests.Api.Ai.ChatContextAuthorizationContractTests;
using static Sprk.Bff.Api.Tests.Api.Ai.PlaybookRouteAuthorizationContractTests;

namespace Sprk.Bff.Api.Tests.Api.Ai;

/// <summary>
/// A reopened chat session: its open tabs (<c>GET/PATCH /sessions/{id}/tabs</c>) and its drafts
/// (<c>GET /sessions/{id}/compose-outputs</c>) are returned with the person's current access.
/// </summary>
/// <remarks>
/// The real routes, filters, authorization stack and tab store run; the access data, the Dataverse rows and the two stores
/// behind the tab store are substituted (<see cref="ChatAuthHost"/>).
/// </remarks>
public sealed class ReopenedSessionContentContractTests : IAsyncLifetime
{
    private const string CallerOid = "6f0c1a52-0000-4000-8000-000000000164";
    private const string Tenant = PlaybookAuthzTestAuthHandler.TenantId;
    private const string DocumentSet = "sprk_documents";
    private const string MatterSet = "sprk_matters";
    private const string RowDrive = "b!RowDriveRowDriveRowDriveRowDrive0123456789";
    private const string RowItem = "01ROWROWROWROWROWROWROWROWROWROW22";
    private const string TabDrive = "b!TabDriveTabDriveTabDriveTabDrive0123456789";
    private const string TabItem = "01TABTABTABTABTABTABTABTABTABTAB33";
    private const string Html = "<p>Dear Acme, we accept.</p>";

    private readonly TrackingTenantCache _tabCache = new();
    private readonly RecordingStubAgentFactory _agents = new(NullLogger<SprkChatAgentFactory>.Instance);
    private ChatAuthHost _host = null!;
    private string _session = null!;

    public async Task InitializeAsync()
    {
        _host = await ChatAuthHost.StartAsync(services: (host, services) =>
        {
            services.AddSingleton<ISessionPersistenceService>(TabStore());
            services.AddSingleton<SprkChatAgentFactory>(_agents);
            services.AddHttpContextAccessor();
            services.AddScoped(Dispatcher);
            services.AddSingleton(new RecordContainerResolver(
                Mock.Of<ISecurableEntityRegistry>(), host.AnalysisRows.Object, NullLogger<RecordContainerResolver>.Instance));
        });
        _session = _host.SeedSession();
    }

    public async Task DisposeAsync() => await _host.DisposeAsync();

    // ── tabs of a stored document ─────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task AComposeTabOfADocument_HasTheStorageIdsOfTheDocumentsOwnRow()
    {
        var document = Document();
        await StoreAsync(ComposeTab(new { sprkDocumentId = document, speDriveItemId = TabItem, speDriveId = TabDrive }));

        var tab = (await ReadTabsAsync()).Single();

        tab.State.Should().BeNull();
        var compose = tab.WidgetData!.Value.GetProperty("compose");
        compose.GetProperty("sprkDocumentId").GetGuid().Should().Be(document);
        compose.GetProperty("speDriveItemId").GetString().Should().Be(RowItem);
        compose.GetProperty("speDriveId").GetString().Should().Be(RowDrive);
    }

    [Fact]
    public async Task AccessRemovedAfterTheSave_TheTabIsUnavailable_WithNoNameOrId()
    {
        var document = Document();
        await SaveAsync(ComposeTab(new { sprkDocumentId = document }));
        (await ReadTabsAsync()).Single().State.Should().BeNull();

        _host.Access.Grant(DocumentSet, document, AccessRights.None);
        var body = await ReadTabsBodyAsync();

        body.Should().NotContain(document.ToString()).And.NotContain(RowItem).And.NotContain("Acme");
        ShouldBe(Tabs(body).Single(), "unavailable");
    }

    [Theory]
    [InlineData("gone")]
    [InlineData("no file")]
    [InlineData("another item")]
    public async Task ADocumentRowThatGivesNoUsableFile_TheTabIsUnavailable(string row)
    {
        var document = Document(entity =>
        {
            if (row == "no file")
            {
                entity["sprk_graphitemid"] = null;
            }
            else if (row == "another item")
            {
                entity["sprk_graphitemidbound"] = TabItem;
            }
        });
        if (row == "gone")
        {
            _host.AnalysisRows.Setup(r => r.RetrieveAsync("sprk_document", document, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
                .ThrowsAsync(new FaultException<OrganizationServiceFault>(new OrganizationServiceFault { ErrorCode = unchecked((int)0x80040217) }));
        }

        await StoreAsync(ComposeTab(new { sprkDocumentId = document }));

        ShouldBe((await ReadTabsAsync()).Single(), "unavailable");
    }

    [Theory]
    [InlineData("access")]
    [InlineData("row")]
    [InlineData("move")]
    [InlineData("unreadable move")]
    public async Task ADocumentThatCannotBeOpenedNow_TheTabSaysTryAgain(string reason)
    {
        var document = Document(entity => entity["sprk_relocationpending"] = reason switch
        {
            "move" => new DocumentContainerRelocator.RelocationLedger(
                [new() { SourceDrive = TabDrive, SourceItem = TabItem }]).Serialize(),
            "unreadable move" => "{",
            _ => null,
        });
        if (reason == "access")
        {
            _host.Access.FaultedDocuments.Add(document);
        }
        else if (reason == "row")
        {
            _host.AnalysisRows.Setup(r => r.RetrieveAsync("sprk_document", document, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
                .ThrowsAsync(new TimeoutException());
        }

        await StoreAsync(ComposeTab(new { sprkDocumentId = document }));

        ShouldBe((await ReadTabsAsync()).Single(), "try-again");
    }

    [Fact]
    public async Task StorageIdsWithoutADocumentRecord_GoBackAsTheyAre()
    {
        await StoreAsync(ComposeTab(new { speDriveItemId = TabItem, speDriveId = TabDrive }));

        var tab = (await ReadTabsAsync()).Single();

        tab.State.Should().BeNull();
        tab.WidgetData!.Value.GetProperty("compose").GetProperty("speDriveItemId").GetString().Should().Be(TabItem);
        _host.Access.Calls.Should().BeEmpty("the route that opens the file checks the caller itself");
    }

    // ── stored content that is outside the table ───────────────────────────────────────────────────────────────────

    [Fact]
    public async Task StoredTabs_AreReturnedWithThePermittedMembersAndGeneralTitlesOnly()
    {
        await StoreAsync(
            new StoredWorkspaceTab("t1", "matters-list", Element(new { configId = Guid.Empty, title = "Acme v Beta", pageSize = 25 }), "Acme v Beta"),
            new StoredWorkspaceTab("t2", "SearchResults", Element(new { query = "leases", results = new[] { new { title = "Acme lease" } } }), "Acme search"),
            new StoredWorkspaceTab("t3", "not-a-widget", Element(new { a = "Acme" }), "Acme"));

        var body = await ReadTabsBodyAsync();

        body.Should().NotContain("Acme");
        var tabs = Tabs(body);
        tabs.Select(t => (t.Id, t.DisplayName)).Should().Equal(("t1", "Matters"), ("t2", "Search Results"));
        tabs[0].WidgetData!.Value.GetRawText().Should().Be("""{"pageSize":25}""");
        tabs[1].WidgetData!.Value.GetRawText().Should().Be("""{"query":"leases"}""");
    }

    [Fact]
    public async Task ATabThatWasLeftOutOfTheReturn_IsNotTakenForClosed()
    {
        await StoreAsync(new StoredWorkspaceTab("t0", "not-a-widget", null, "Acme"), ListTab("t1"));
        await ReadTabsAsync();

        await SaveAsync(ListTab("t1"));

        (await StoredAsync()).Tabs.Select(t => t.Id).Should().Equal("t1", "t0");
    }

    [Fact]
    public async Task ATabOfATypeWithoutMembers_ComesBackWithItsEmptyObject()
    {
        await SaveAsync(new StoredWorkspaceTab("d1", "docketing", Element(new { }), "Docketing"));

        var tab = (await ReadTabsAsync()).Single();

        tab.WidgetData!.Value.GetRawText().Should().Be("{}");
        tab.State.Should().BeNull();
        tab.DisplayName.Should().Be("Docketing");
    }

    // ── unsaved drafts ────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task AnUnsavedDraftOfNoDocumentAndNoAnalysis_ComesBack()
    {
        await SaveAsync(ComposeTab(new { draft = new { html = Html } }));

        DraftOf((await ReadTabsAsync()).Single()).Should().Be(Html);
    }

    [Theory]
    [InlineData("document")]
    [InlineData("storage")]
    [InlineData("ledger")]
    public async Task ADraftThatBelongsToSomethingLoadedByItsOwnId_IsReturnedWithoutItsText(string kind)
    {
        await StoreAsync(kind switch
        {
            "document" => ComposeTab(new { sprkDocumentId = Document(), draft = new { html = Html } }),
            "storage" => ComposeTab(new { speDriveItemId = TabItem, speDriveId = TabDrive, draft = new { html = Html } }),
            _ => ComposeTab(new { draft = new { ledgerRef = "loop@t1", html = Html } }),
        });

        var body = await ReadTabsBodyAsync();

        body.Should().NotContain("Dear Acme");
        Tabs(body).Single().WidgetData.Should().NotBeNull();
    }

    [Theory]
    [InlineData("access removed", "unavailable")]
    [InlineData("fault", "try-again")]
    public async Task ADraftHeldBackForItsAnalysis_SurvivesTheNextSaves_AndComesBackWithTheAccess(string reason, string state)
    {
        var matter = _host.Readable(MatterSet);
        var analysis = _host.Analysis(("sprk_regardingmatter", matter));
        await SaveAsync(ComposeTab(new { analysisId = analysis, draft = new { html = Html } }));
        DraftOf((await ReadTabsAsync()).Single()).Should().Be(Html, "the caller can read the Analysis");

        if (reason == "fault")
        {
            _host.Access.ThrowOnEveryCall = new HttpRequestException("no answer");
        }
        else
        {
            _host.Access.Grant(MatterSet, matter, AccessRights.None);
        }

        var body = await ReadTabsBodyAsync();
        body.Should().NotContain("Dear Acme").And.NotContain(analysis.ToString());
        ShouldBe(Tabs(body).Single(), state);

        // The browser saves the empty tab it was given, and then a snapshot without it.
        await SaveAsync(new StoredWorkspaceTab("c1", "compose", null, "Compose"), ListTab("t1"));
        await SaveAsync(ListTab("t1"));

        _host.Access.ThrowOnEveryCall = null;
        _host.Access.Grant(MatterSet, matter, AccessRights.Read);
        DraftOf((await ReadTabsAsync()).Single(t => t.Id == "c1")).Should().Be(Html);
    }

    [Fact]
    public async Task ADraftWithAMalformedAnalysisId_IsHeldBack()
    {
        await StoreAsync(ComposeTab(new { analysisId = "Acme review", draft = new { html = Html } }));

        ShouldBe((await ReadTabsAsync()).Single(), "unavailable");
    }

    [Fact]
    public async Task AWithheldTabThePersonClosed_IsRemoved()
    {
        await StoreAsync(ComposeTab(new { analysisId = _host.Analysis(("sprk_regardingmatter", Guid.NewGuid())), draft = new { html = Html } }));
        ShouldBe((await ReadTabsAsync()).Single(), "unavailable");

        (await SendTabsAsync(new { tabs = Array.Empty<object>(), activeTabId = "home", closedTabIds = new[] { "c1" } }))
            .StatusCode.Should().Be(HttpStatusCode.NoContent);

        (await StoredAsync()).Tabs.Should().BeEmpty();
    }

    [Fact]
    public async Task WhenItCannotBeRecordedWhatWasWithheld_NoTabsAreReturned()
    {
        await StoreAsync(new StoredWorkspaceTab("t0", "not-a-widget", null, "Acme"));
        _tabCache.SetThrows = new TimeoutException();
        _warmStoreDown = true;

        var response = await _host.SendAsync(Request(HttpMethod.Get, "tabs"));

        response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        (await ErrorCodeAsync(response)).Should().Be("session.tabs-not-recorded");
    }

    [Fact]
    public async Task ADraftOverTheLimit_FailsTheSave_AndNothingOfItIsStored()
    {
        await SaveAsync(ListTab("t1"));

        var response = await SendTabsAsync(new
        {
            tabs = new object[]
            {
                new { id = "t2", widgetType = "matters-list", displayName = "Matters" },
                new { id = "c1", widgetType = "compose", displayName = "Compose", widgetData = new { compose = new { draft = new { html = new string('x', SessionTabMerge.MaxDraftHtmlBytes + 1) } } } },
            },
        });

        response.StatusCode.Should().Be(HttpStatusCode.RequestEntityTooLarge);
        (await ErrorCodeAsync(response)).Should().Be("session.tab-draft-too-large");
        (await StoredAsync()).Tabs.Select(t => t.Id).Should().Equal("t1");
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"compose":{}}""")]
    [InlineData("""{"compose":{"analysisId":"7c9e6679-7425-40de-944b-e07fc1f90ae7"}}""")]
    public async Task ASaveWithoutTheText_CannotDetachADraftFromItsAnalysis(string sentData)
    {
        var matter = _host.Readable(MatterSet);
        await SaveAsync(ComposeTab(new { analysisId = _host.Analysis(("sprk_regardingmatter", matter)), draft = new { html = Html } }));

        await SaveAsync(new StoredWorkspaceTab("c1", "compose", JsonDocument.Parse(sentData).RootElement, "Compose"));

        _host.Access.Grant(MatterSet, matter, AccessRights.None);
        ShouldBe((await ReadTabsAsync()).Single(), "unavailable");
        _host.Access.Grant(MatterSet, matter, AccessRights.Read);
        DraftOf((await ReadTabsAsync()).Single()).Should().Be(Html);
    }

    [Fact]
    public async Task AWindowWithTheEmptyTab_DoesNotRemoveTheDraft_AfterAnotherWindowGotItInFull()
    {
        var matter = _host.Readable(MatterSet);
        await SaveAsync(ComposeTab(new { analysisId = _host.Analysis(("sprk_regardingmatter", matter)), draft = new { html = Html } }));
        _host.Access.Grant(MatterSet, matter, AccessRights.None);
        ShouldBe((await ReadTabsAsync()).Single(), "unavailable");
        _host.Access.Grant(MatterSet, matter, AccessRights.Read);
        DraftOf((await ReadTabsAsync()).Single()).Should().Be(Html);

        await SaveAsync(new StoredWorkspaceTab("c1", "compose", null, "Compose"));
        await SaveAsync(ListTab("t1"));

        DraftOf((await ReadTabsAsync()).Single(t => t.Id == "c1")).Should().Be(Html);
    }

    [Fact]
    public async Task ADraftUnderAnIdAnotherWindowUses_StaysInATabOfItsOwn_UntilThatTabIsClosed()
    {
        await SaveAsync(ComposeTab(new { draft = new { html = Html } }));
        await SaveAsync(ComposeTab(new { draft = new { html = "<p>Second</p>" } }));
        await SaveAsync(ComposeTab(new { draft = new { html = "<p>Second</p>" } }));

        var tabs = await ReadTabsAsync();
        tabs.Select(DraftOf).Should().Equal("<p>Second</p>", Html);

        await SendTabsAsync(new { tabs = tabs.Take(1), activeTabId = "home", closedTabIds = new[] { tabs[1].Id } });
        (await ReadTabsAsync()).Select(DraftOf).Should().Equal("<p>Second</p>");
    }

    [Fact]
    public async Task ADraftSavedAsADocument_IsRemoved_WithDiscardedDraftTabIds()
    {
        await SaveAsync(ComposeTab(new { draft = new { html = Html } }));

        await SendTabsAsync(new
        {
            tabs = new[] { new { id = "c1", widgetType = "compose", displayName = "Compose", widgetData = new { compose = new { sprkDocumentId = Document() } } } },
            activeTabId = "c1",
            discardedDraftTabIds = new[] { "c1" },
        });

        (await StoredAsync()).Tabs.Should().ContainSingle().Which.WidgetData!.Value.GetRawText().Should().NotContain("Dear Acme");
    }

    [Theory]
    [InlineData('x', HttpStatusCode.NoContent)]
    [InlineData('"', HttpStatusCode.RequestEntityTooLarge)]
    public async Task DraftsThatMakeTheStoredSessionTooLarge_FailTheSave_AndNothingOfItIsStored(char content, HttpStatusCode expected)
    {
        // Two drafts within the limit of one draft: 0.9 MB of text, twice that when every character is escaped.
        await SaveAsync(ListTab("t1"));
        var html = new string(content, 450 * 1024);

        var response = await SendTabsAsync(new
        {
            tabs = new[] { "c1", "c2" }.Select(id => new { id, widgetType = "compose", displayName = "Compose", widgetData = new { compose = new { draft = new { html } } } }),
        });

        response.StatusCode.Should().Be(expected);
        if (expected == HttpStatusCode.RequestEntityTooLarge)
        {
            (await ErrorCodeAsync(response)).Should().Be("session.tabs-too-large");
            (await StoredAsync()).Tabs.Select(t => t.Id).Should().Equal("t1");
        }
    }

    [Fact]
    public async Task AStoredSessionOverTheLimit_ComesBack_AndCanBeSavedWhenItsTabsDoNotGrow()
    {
        var html = new string('x', SessionPersistenceService.MaxSessionBytes + 1);
        await StoreAsync(ComposeTab(new { draft = new { html } }) with { DisplayName = "Compose" });

        DraftOf((await ReadTabsAsync()).Single()).Should().Be(html);

        await SaveAsync(ComposeTab(new { draft = new { html } }));
        (await StoredAsync()).Tabs.Should().ContainSingle();
    }

    [Theory]
    [InlineData(60, 50, HttpStatusCode.NoContent)]
    [InlineData(60, 51, HttpStatusCode.BadRequest)]
    [InlineData(199, 2, HttpStatusCode.BadRequest)]
    public async Task TheTabLimit_CountsTheTabsThatAreNotStored(int stored, int added, HttpStatusCode expected)
    {
        await StoreAsync([.. Enumerable.Range(0, stored).Select(n => ListTab($"s{n}"))]);

        var response = await SendTabsAsync(new
        {
            tabs = Enumerable.Range(0, stored).Select(n => $"s{n}").Concat(Enumerable.Range(0, added).Select(n => $"n{n}"))
                .Select(id => new { id, widgetType = "matters-list", displayName = "Matters" }),
        });

        response.StatusCode.Should().Be(expected);
        if (expected == HttpStatusCode.BadRequest)
        {
            (await ErrorCodeAsync(response)).Should().Be("session.too-many-tabs");
        }
    }

    // ── a store that does not answer ──────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("GET", true)]
    [InlineData("PATCH", true)]
    [InlineData("GET", false)]
    [InlineData("PATCH", false)]
    public async Task ATabStoreThatCannotBeRead_Is503_AndASessionThatIsNotThereIs404(string method, bool fault)
    {
        _warmStoreDown = fault;

        var response = await (method == "GET"
            ? _host.SendAsync(Request(HttpMethod.Get, "tabs"))
            : SendTabsAsync(new { tabs = Array.Empty<object>() }));

        response.StatusCode.Should().Be(fault ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.NotFound);
        if (fault)
        {
            (await ErrorCodeAsync(response)).Should().Be("session.store-unavailable");
        }
    }

    [Fact]
    public async Task ASaveThatNeitherStoreTook_Is503()
    {
        await StoreAsync(ListTab("t1"));
        _tabCache.SetThrows = new TimeoutException();
        _warmStoreDown = true;

        var response = await SendTabsAsync(new { tabs = Array.Empty<object>() });

        response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        (await ErrorCodeAsync(response)).Should().Be("session.store-unavailable");
    }

    [Fact]
    public async Task ASaveAfterWhichAnOlderCopyWouldBeRead_Is503()
    {
        await StoreAsync(ListTab("t1"));
        _tabCache.SetThrows = _tabCache.RemoveThrows = new TimeoutException();

        var response = await SendTabsAsync(new { tabs = Array.Empty<object>() });

        response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        (await ErrorCodeAsync(response)).Should().Be("session.store-unavailable");
    }

    [Theory]
    [InlineData("GET", HttpStatusCode.ServiceUnavailable, "session.store-unavailable")]
    [InlineData("PATCH", HttpStatusCode.ServiceUnavailable, "session.store-unavailable")]
    [InlineData("GET", HttpStatusCode.NotFound, "session.not-found-or-not-owned")]
    [InlineData("PATCH", HttpStatusCode.NotFound, "session.not-found-or-not-owned")]
    public async Task TheOwnerCheckOfTheTabRoutes_TellsAStoreFaultFromAMissingSession(string method, HttpStatusCode store, string errorCode)
    {
        await using var host = await ChatAuthHost.StartAsync(sessionStore: true);
        host.SessionStore.Setup(c => c.ReadItemAsync<StoredSession>(
                It.IsAny<string>(), It.IsAny<PartitionKey>(), It.IsAny<ItemRequestOptions>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new CosmosException("test", store, 0, "", 0));
        _session = Guid.NewGuid().ToString("N");
        var request = Request(new HttpMethod(method), "tabs");
        request.Content = method == "GET" ? null : JsonContent.Create(new { tabs = Array.Empty<object>() });

        var response = await host.SendAsync(request);

        response.StatusCode.Should().Be(store);
        (await ErrorCodeAsync(response)).Should().Be(errorCode);
    }

    [Theory]
    [InlineData("DELETE", "", true, HttpStatusCode.ServiceUnavailable)]
    [InlineData("DELETE", "", false, HttpStatusCode.ServiceUnavailable)]
    [InlineData("GET", "compose-outputs", true, HttpStatusCode.OK)]
    [InlineData("GET", "compose-outputs", false, HttpStatusCode.ServiceUnavailable)]
    [InlineData("GET", "tabs", true, HttpStatusCode.OK)]
    [InlineData("GET", "tabs", false, HttpStatusCode.ServiceUnavailable)]
    public async Task WhenRedisCannotBeReached_TheOtherStoreAnswers_OrTheRouteIs503(
        string method, string route, bool warmStoreAnswers, HttpStatusCode expected)
    {
        var fault = new RedisConnectionException(ConnectionFailureType.UnableToConnect, "test");
        await using var host = await ChatAuthHost.StartAsync(
            sessionStore: true, tenantCache: new TrackingTenantCache { GetThrows = fault, SetThrows = fault, RemoveThrows = fault });
        WarmStoreAnswers(host, warmStoreAnswers ? null : new CosmosException("test", HttpStatusCode.ServiceUnavailable, 0, "", 0));

        var response = await host.SendAsync(SessionRequest(method, route));

        response.StatusCode.Should().Be(expected);
        if (expected == HttpStatusCode.ServiceUnavailable)
        {
            (await ErrorCodeAsync(response)).Should().Be("session.store-unavailable");
        }

        host.SessionStore.Verify(c => c.DeleteItemAsync<StoredSession>(
            It.IsAny<string>(), It.IsAny<PartitionKey>(), It.IsAny<ItemRequestOptions>(), It.IsAny<CancellationToken>()), Times.Never());
    }

    [Theory]
    [InlineData("DELETE", "")]
    [InlineData("GET", "compose-outputs")]
    [InlineData("GET", "tabs")]
    public async Task AnExceptionThatIsNoStoreFault_IsNotAnsweredAsOne(string method, string route)
    {
        await using var host = await ChatAuthHost.StartAsync(sessionStore: true, tenantCache: new TrackingTenantCache());
        WarmStoreAnswers(host, new InvalidOperationException("a defect"));

        var send = () => host.SendAsync(SessionRequest(method, route));

        await send.Should().ThrowAsync<InvalidOperationException>("this host has no exception handler, so the exception reaches the caller");
    }

    [Fact]
    public async Task ASessionDeletedWhileATurnRuns_StaysDeleted_AndTheTurnSaysItWasNotSaved()
    {
        await using var host = await StartWithAStoredSessionAsync();
        _agents.DuringTurn = async () =>
            (await host.SendAsync(Request(HttpMethod.Delete, ""))).StatusCode.Should().Be(HttpStatusCode.NoContent);
        var message = Request(HttpMethod.Post, "messages");
        message.Content = JsonContent.Create(new { message = "Shorter, please." });

        var response = await host.SendAsync(message);

        (await response.Content.ReadAsStringAsync()).Should().Contain("[session.deleted]");
        host.SessionStore.Verify(c => c.UpsertItemAsync(
            It.IsAny<StoredSession>(), It.IsAny<PartitionKey?>(), It.IsAny<ItemRequestOptions>(), It.IsAny<CancellationToken>()), Times.Never());
        (await host.SendAsync(Request(HttpMethod.Get, "tabs"))).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task AfterADeleteThatAnswered503_TheTabsAreSaved_AndDeletingAgainAnswers204()
    {
        await using var host = await StartWithAStoredSessionAsync();
        _deleteFault = new CosmosException("test", HttpStatusCode.ServiceUnavailable, 0, "", 0);
        (await host.SendAsync(Request(HttpMethod.Delete, ""))).StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        _deleteFault = null;

        var save = Request(HttpMethod.Patch, "tabs");
        save.Content = JsonContent.Create(new { tabs = new[] { new { id = "t1", widgetType = "matters-list", displayName = "Matters" } }, activeTabId = "t1" });
        (await host.SendAsync(save)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await host.SendAsync(Request(HttpMethod.Delete, ""))).StatusCode.Should().Be(HttpStatusCode.NoContent);
        (await host.SendAsync(Request(HttpMethod.Get, "tabs"))).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    private CosmosException? _deleteFault;

    /// <summary>A host whose Cosmos DB container holds a session of the caller until it is deleted.</summary>
    private async Task<ChatAuthHost> StartWithAStoredSessionAsync()
    {
        var host = await ChatAuthHost.StartAsync(sessionStore: true, tenantCache: new TrackingTenantCache(), services: (_, services) =>
        {
            services.AddSingleton<SprkChatAgentFactory>(_agents);
            services.AddHttpContextAccessor();
        });
        _session = Guid.NewGuid().ToString("N");
        WarmStoreAnswers(host, null);
        host.SessionStore.Setup(c => c.UpsertItemAsync(
                It.IsAny<StoredSession>(), It.IsAny<PartitionKey?>(), It.IsAny<ItemRequestOptions>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Mock.Of<ItemResponse<StoredSession>>());
        host.SessionStore.Setup(c => c.DeleteItemAsync<StoredSession>(
                It.IsAny<string>(), It.IsAny<PartitionKey>(), It.IsAny<ItemRequestOptions>(), It.IsAny<CancellationToken>()))
            .Returns(() =>
            {
                if (_deleteFault is not null)
                {
                    throw _deleteFault;
                }

                WarmStoreAnswers(host, new CosmosException("test", HttpStatusCode.NotFound, 0, "", 0));
                return Task.FromResult(Mock.Of<ItemResponse<StoredSession>>());
            });
        return host;
    }

    private HttpRequestMessage SessionRequest(string method, string route)
    {
        _session = Guid.NewGuid().ToString("N");
        return Request(new HttpMethod(method), route);
    }

    /// <summary>The Cosmos DB container of <paramref name="host"/> answers with a session of the caller, or with <paramref name="fault"/>.</summary>
    private static void WarmStoreAnswers(ChatAuthHost host, Exception? fault) =>
        host.SessionStore.Setup(c => c.ReadItemAsync<StoredSession>(
                It.IsAny<string>(), It.IsAny<PartitionKey>(), It.IsAny<ItemRequestOptions>(), It.IsAny<CancellationToken>()))
            .Returns((string id, PartitionKey _, ItemRequestOptions _, CancellationToken _) =>
            {
                var response = new Mock<ItemResponse<StoredSession>>();
                response.SetupGet(r => r.Resource).Returns(
                    new StoredSession { Id = id, SessionId = id, TenantId = Tenant, OwnerOid = CallerOid });
                return fault is null ? Task.FromResult(response.Object) : Task.FromException<ItemResponse<StoredSession>>(fault);
            });

    [Fact]
    public async Task ALargerDraftThatIsAlreadyStored_ComesBack()
    {
        var html = new string('x', SessionTabMerge.MaxDraftHtmlBytes + 1);
        await StoreAsync(ComposeTab(new { draft = new { html } }));

        DraftOf((await ReadTabsAsync()).Single()).Should().Be(html);
    }

    // ── drafts in the session ledger ──────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task ALedgerDraftOfADocument_IsReturnedOnlyWithReadOnThatDocument_AndTheRowStays()
    {
        var document = Document();
        await LedgerAsync(session => session, LedgerDraft(document.ToString("D")));
        (await ReadDraftsAsync()).Single().State.Should().BeNull();

        _host.Access.Grant(DocumentSet, document, AccessRights.None);
        await ShouldHoldBackAsync("unavailable");

        _host.Access.FaultedDocuments.Add(document);
        await ShouldHoldBackAsync("try-again");
        (await _host.ReadSessionAsync(_session))!.Outputs.Should().ContainSingle("the ledger entry stays");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ALedgerDraftWithoutADocumentReference_IsDecidedByTheSessionsDocument(bool readable)
    {
        var document = Document();
        _host.Access.Grant(DocumentSet, document, readable ? AccessRights.Read : AccessRights.None);
        await LedgerAsync(session => session with { DocumentId = document.ToString("D") }, LedgerDraft(null));

        (await ReadDraftsAsync()).Single().State.Should().Be(readable ? null : "unavailable");
    }

    [Theory]
    [InlineData("sprk_analysis", true)]
    [InlineData("sprk_analysis", false)]
    [InlineData("sprk_analysisoutput", false)]
    public async Task ALedgerDraftWithoutADocumentReference_InASessionWithoutADocument_IsDecidedByTheSessionsAnalysis(string host, bool readable)
    {
        var matter = _host.Readable(MatterSet);
        var analysis = _host.Analysis(("sprk_regardingmatter", matter));
        _host.Access.Grant(MatterSet, matter, readable ? AccessRights.Read : AccessRights.None);
        await LedgerAsync(session => session with { HostContext = new ChatHostContext(host, analysis.ToString("D")) }, LedgerDraft(null));

        (await ReadDraftsAsync()).Single().State.Should().Be(readable ? null : "unavailable");
    }

    [Fact]
    public async Task ALedgerDraftOfNoDocument_IsNotDecidedByTheDocumentTheSessionHasNow()
    {
        var unreadable = Document();
        _host.Access.Grant(DocumentSet, unreadable, AccessRights.None);
        await LedgerAsync(session => session with { DocumentId = unreadable.ToString("D") }, LedgerDraft(SessionLedger.NoDocument));

        (await ReadDraftsAsync()).Single().State.Should().BeNull();
    }

    [Fact]
    public async Task ALedgerDraftWithoutADocumentReference_InASessionWithNeither_IsTheOwners()
    {
        await LedgerAsync(session => session, LedgerDraft(null));

        (await ReadDraftsAsync()).Single().Payload.GetProperty("html").GetString().Should().Be(Html);
    }

    [Theory]
    [InlineData("readable", null)]
    [InlineData("not found", "unavailable")]
    [InlineData("refused", "unavailable")]
    [InlineData("fault", "try-again")]
    public async Task ALedgerDraftOfAFileBackedSession_TellsARefusalFromAFault(string file, string? state)
    {
        var read = _host.Files.Setup(f => f.GetFileMetadataAsUserAsync(It.IsAny<HttpContext>(), TabDrive, TabItem, It.IsAny<CancellationToken>()));
        _ = file switch
        {
            "readable" => read.ReturnsAsync(new FileHandleDto(TabItem, "draft.docx", null, 10, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, null, false, null)),
            "not found" => read.ReturnsAsync((FileHandleDto?)null),
            "refused" => read.ThrowsAsync(new UnauthorizedAccessException()),
            _ => read.ThrowsAsync(new InvalidOperationException("Graph did not answer")),
        };
        await LedgerAsync(session => session with { DocumentId = TabItem, DocumentDriveId = TabDrive }, LedgerDraft(null));

        (await ReadDraftsAsync()).Single().State.Should().Be(state);
    }

    [Theory]
    [InlineData("fault")]
    [InlineData("hidden")]
    public async Task ALedgerDraftOfAFileBackedSession_OfAnExternalCaller_IsDecidedByTheDocumentsOnTheFile(string documents)
    {
        _host.NarrowingMode = Sprk.Bff.Api.Tests.AccessControl.NarrowingCallerMode.External;
        _host.Files.Setup(f => f.GetFileMetadataAsUserAsync(It.IsAny<HttpContext>(), TabDrive, TabItem, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new FileHandleDto(TabItem, "draft.docx", null, 10, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, null, false, null));
        var hidden = Document();
        _host.Access.Grant(DocumentSet, hidden, AccessRights.None);
        if (documents == "fault")
        {
            _host.Access.FaultedDocuments.Add(hidden);
        }

        _host.UserClient.Setup(c => c.GetAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(DataverseUserResponse.Ok(200, JsonDocument.Parse($$"""{"value":[{"sprk_documentid":"{{hidden}}"}]}""").RootElement));
        await LedgerAsync(session => session with { DocumentId = TabItem, DocumentDriveId = TabDrive }, LedgerDraft(null));

        (await ReadDraftsAsync()).Single().State.Should().Be(documents == "fault" ? "try-again" : "unavailable");
    }

    // ── ledger drafts in a turn's prompt ───────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("readable", true)]
    [InlineData("access removed", false)]
    [InlineData("fault", false)]
    public async Task ATurnsPrompt_HasALedgerDraftOnlyWhenThePersonMayHaveItNow(string access, bool included)
    {
        var document = Document();
        if (access != "readable")
        {
            _host.Access.Grant(DocumentSet, document, AccessRights.None);
        }

        if (access == "fault")
        {
            _host.Access.FaultedDocuments.Add(document);
        }

        await LedgerAsync(session => session, Summary("sum@t1"), LedgerDraft(document.ToString("D")));

        var (ledger, prompt) = await SendMessageAsync();

        prompt.Contains("Dear Acme").Should().Be(included);
        prompt.Contains("loop@t1").Should().Be(included);
        prompt.Should().Contain("The rent is due monthly.", "the other outputs stay");
        ledger!.Select(o => o.Key).Should().Equal("sum@t1", "loop@t1");
        (ledger![1].Payload.ValueKind == JsonValueKind.Null).Should().Be(!included);
    }

    [Fact]
    public async Task ATurnsPrompt_ChecksOnlyTheDraftsItWouldInclude()
    {
        var document = Document();
        await LedgerAsync(session => session, [
            LedgerDraft(document.ToString("D")),
            .. Enumerable.Range(1, ConversationContextProducer.MaxContextOutputs).Select(n => Summary($"sum@t{n}"))]);

        var (_, prompt) = await SendMessageAsync();

        prompt.Should().NotContain("Dear Acme");
        _host.Access.Calls.Should().BeEmpty();
    }

    // ── an action over a stored output ────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task AnActionOverALedgerDraft_RunsOnItsText_WhenThePersonMayHaveItNow()
    {
        await LedgerAsync(session => session, LedgerDraft(Document().ToString("D")));

        var stream = await DispatchAsync("loop@t1");

        _operands.Should().ContainSingle().Which.Should().Contain("Dear Acme");
        stream.Should().Contain("Shorter.");
        _runRows.Should().ContainSingle().Which.LogicalName.Should().Be("sprk_playbookrun");
        (await OutputKeysAsync()).Should().Equal("loop@t1", $"{ActionBinding}@t2");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnActionOverALedgerDraftThePersonMayNotHaveNow_IsRefused_AndDoesNotRun(bool fault)
    {
        var document = Document();
        _host.Access.Grant(DocumentSet, document, AccessRights.None);
        if (fault)
        {
            _host.Access.FaultedDocuments.Add(document);
        }

        await LedgerAsync(session => session, LedgerDraft(document.ToString("D")));

        var stream = await DispatchAsync("loop@t1");

        _operands.Should().BeEmpty();
        _runRows.Should().BeEmpty("no run started");
        stream.Should().Contain("could not resolve its inputs").And.NotContain("Acme").And.NotContain(document.ToString("D"));
        (await OutputKeysAsync()).Should().Equal("loop@t1");
    }

    [Fact]
    public async Task AnActionOverAnotherOutput_ChecksNoDraft()
    {
        var document = Document();
        _host.Access.Grant(DocumentSet, document, AccessRights.None);
        await LedgerAsync(session => session, LedgerDraft(document.ToString("D")), Summary("sum@t1"));

        await DispatchAsync("sum@t1");

        _operands.Should().ContainSingle().Which.Should().Contain("The rent is due monthly.");
        _host.Access.Calls.Should().BeEmpty();
    }

    // ── helpers ───────────────────────────────────────────────────────────────────────────────────────────────────

    private static readonly Guid ActionBinding = Guid.Parse("5d0c1a52-0000-4000-8000-000000004636");

    private readonly List<string> _operands = [];

    private readonly List<Entity> _runRows = [];

    private bool _warmStoreDown;

    /// <summary>The real dispatch, input binder and output router; the catalog rows and the model run are substituted.</summary>
    private SessionDispatchOrchestrator Dispatcher(IServiceProvider services)
    {
        var action = new AnalysisAction { Id = Guid.NewGuid(), Name = "Shorten", SystemPrompt = "Shorten the input." };
        var routing = new Mock<IConsumerRoutingService>();
        routing.Setup(r => r.GetBindingByIdAsync(ActionBinding, It.IsAny<CancellationToken>())).ReturnsAsync(new Binding
        {
            BindingId = ActionBinding,
            ConsumerType = "shorten",
            ActionId = action.Id,
            ActionKind = ActionKind.Prompted,
            Disposition = BindingDisposition.Informational,
        });
        var scopes = new Mock<IScopeResolverService>();
        scopes.Setup(s => s.GetActionAsync(action.Id, It.IsAny<CancellationToken>())).ReturnsAsync(action);
        var runner = new Mock<IActionRunner>(MockBehavior.Strict);
        runner.Setup(r => r.RunAsync(
                It.IsAny<AnalysisAction>(), It.IsAny<BoundInputs>(), It.IsAny<LinearRunContext>(), It.IsAny<CancellationToken>()))
            .Callback((AnalysisAction _, BoundInputs inputs, LinearRunContext _, CancellationToken _) =>
                _operands.Add(TextIn(inputs.Operand.Input!.Value)))
            .ReturnsAsync(Element(new { summary = "Shorter." }));
        var runRows = new Mock<IGenericEntityService>();
        runRows.Setup(d => d.UpsertAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>()))
            .Callback((Entity row, CancellationToken _) => _runRows.Add(row))
            .ReturnsAsync((Entity row, CancellationToken _) => (row.Id, true));
        var sessions = services.GetRequiredService<ChatSessionManager>();
        return new SessionDispatchOrchestrator(
            sessions, routing.Object, scopes.Object, runner.Object,
            new ContextBinder(sessions, NullLogger<ContextBinder>.Instance),
            Mock.Of<ICodedWorkflowRegistry>(), Mock.Of<ISessionFileTextSource>(),
            new OutputRouter(sessions, NullLogger<OutputRouter>.Instance),
            services.GetRequiredService<PendingPlanManager>(),
            Options.Create(new EventRulesOptions { ReadinessProbeAttempts = 1, ReadinessProbeDelayMs = 0 }),
            services.GetRequiredService<Sprk.Bff.Api.Telemetry.AiTelemetry>(),
            NullLogger<SessionDispatchOrchestrator>.Instance,
            runRecords: new PlaybookRunRecordStore(runRows.Object),
            httpContextAccessor: services.GetRequiredService<IHttpContextAccessor>());
    }

    private static string TextIn(JsonElement operand) =>
        operand.ValueKind == JsonValueKind.Object
            ? string.Join('\n', operand.EnumerateObject().Select(member => member.Value.ToString()))
            : operand.ToString();

    /// <summary>Runs the action over the ledger row <paramref name="key"/> through the route and returns the stream.</summary>
    private async Task<string> DispatchAsync(string key)
    {
        var request = Request(HttpMethod.Post, "dispatch");
        request.Content = JsonContent.Create(new { bindingId = ActionBinding, args = new { ledger_resolution = new { key } } });
        var response = await _host.SendAsync(request);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        return await response.Content.ReadAsStringAsync();
    }

    private async Task<IEnumerable<string>> OutputKeysAsync()
    {
        IReadOnlyList<SessionOutput>? outputs = null;
        await _host.ChangeSessionAsync(_session, session =>
        {
            outputs = session.Outputs;
            return session;
        });
        return outputs!.Select(output => output.Key);
    }

    private SessionPersistenceService TabStore()
    {
        var container = new Mock<Container>();
        container.Setup(c => c.ReadItemAsync<StoredSession>(
                It.IsAny<string>(), It.IsAny<PartitionKey>(), It.IsAny<ItemRequestOptions>(), It.IsAny<CancellationToken>()))
            .Returns(() => throw new CosmosException(
                "test", _warmStoreDown ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.NotFound, 0, "", 0));
        container.Setup(c => c.UpsertItemAsync(
                It.IsAny<StoredSession>(), It.IsAny<PartitionKey?>(), It.IsAny<ItemRequestOptions>(), It.IsAny<CancellationToken>()))
            .Returns((StoredSession _, PartitionKey? _, ItemRequestOptions _, CancellationToken _) =>
            {
                return _warmStoreDown ? throw new TimeoutException() : Task.FromResult(Mock.Of<ItemResponse<StoredSession>>());
            });
        var cosmos = new Mock<CosmosClient>();
        cosmos.Setup(c => c.GetContainer(It.IsAny<string>(), It.IsAny<string>())).Returns(container.Object);
        return new SessionPersistenceService(
            _tabCache, cosmos.Object, new ConfigurationBuilder().AddInMemoryCollection([new("CosmosPersistence:DatabaseName", "test")]).Build(), NullLogger<SessionPersistenceService>.Instance, Mock.Of<IContextEventEmitter>());
    }

    /// <summary>A document the caller may read, with its file reference on its own row.</summary>
    private Guid Document(Action<Entity>? change = null)
    {
        var id = _host.Readable(DocumentSet);
        var row = new Entity("sprk_document", id)
        {
            ["sprk_documentname"] = "Acme lease.docx",
            ["sprk_graphdriveid"] = RowDrive,
            ["sprk_graphitemid"] = RowItem,
            ["sprk_graphitemidbound"] = RowItem,
        };
        change?.Invoke(row);
        _host.AnalysisRows.Setup(r => r.RetrieveAsync("sprk_document", id, It.IsAny<string[]>(), It.IsAny<CancellationToken>())).ReturnsAsync(row);
        return id;
    }

    /// <summary>The stored tabs, written past the save.</summary>
    private Task StoreAsync(params StoredWorkspaceTab[] tabs) => _tabCache.SetAsync(
        Tenant, "stored-session", _session, 1,
        new StoredSession { Id = _session, SessionId = _session, TenantId = Tenant, Tabs = [.. tabs] });

    private async Task<StoredSession> StoredAsync() =>
        (await _tabCache.GetAsync<StoredSession>(Tenant, "stored-session", _session, 1))!;

    /// <summary>Saves through the route, as the browser does; the stored session is created when there is none.</summary>
    private async Task SaveAsync(params StoredWorkspaceTab[] tabs)
    {
        if (await _tabCache.GetAsync<StoredSession>(Tenant, "stored-session", _session, 1) is null)
        {
            await StoreAsync();
        }

        var response = await SendTabsAsync(new
        {
            tabs = tabs.Select(t => new { id = t.Id, widgetType = t.WidgetType, widgetData = t.WidgetData, displayName = t.DisplayName }),
            activeTabId = "home",
        });
        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
    }

    private Task<HttpResponseMessage> SendTabsAsync(object body)
    {
        var request = Request(HttpMethod.Patch, "tabs");
        request.Content = JsonContent.Create(body);
        return _host.SendAsync(request);
    }

    private async Task<string> ReadTabsBodyAsync()
    {
        var response = await _host.SendAsync(Request(HttpMethod.Get, "tabs"));
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        return await response.Content.ReadAsStringAsync();
    }

    private async Task<IReadOnlyList<SessionTabDto>> ReadTabsAsync() => Tabs(await ReadTabsBodyAsync());

    private static IReadOnlyList<SessionTabDto> Tabs(string body) => JsonSerializer.Deserialize<SessionTabsResponse>(body)!.Tabs;

    private async Task<IReadOnlyList<ComposeLedgerOutputDto>> ReadDraftsAsync()
    {
        var response = await _host.SendAsync(Request(HttpMethod.Get, "compose-outputs"));
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        return (await response.Content.ReadFromJsonAsync<List<ComposeLedgerOutputDto>>())!;
    }

    private async Task ShouldHoldBackAsync(string state)
    {
        var draft = (await ReadDraftsAsync()).Single();
        draft.State.Should().Be(state);
        draft.Payload.ValueKind.Should().BeOneOf(JsonValueKind.Null, JsonValueKind.Undefined);
    }

    private Task LedgerAsync(Func<ChatSession, ChatSession> session, params SessionOutput[] drafts) =>
        _host.ChangeSessionAsync(_session, stored => session(stored) with { Outputs = drafts });

    /// <summary>Sends one message and returns what the turn got of the ledger.</summary>
    private async Task<(IReadOnlyList<SessionOutput>? Ledger, string Prompt)> SendMessageAsync()
    {
        var request = Request(HttpMethod.Post, "messages");
        request.Content = JsonContent.Create(new { message = "Shorter, please." });
        var response = await _host.SendAsync(request);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        await response.Content.ReadAsStringAsync();

        var turn = _agents.Turns.Should().ContainSingle().Subject;
        return (turn.Ledger, string.Join('\n', turn.History.Select(message => message.Text)));
    }

    private static SessionOutput Summary(string key) => new()
    {
        Key = key,
        BindingId = "sum",
        UcId = "summarize",
        Turn = 1,
        Disposition = "informational",
        Payload = Element("The rent is due monthly."),
        CreatedAt = DateTimeOffset.UtcNow,
    };

    private static SessionOutput LedgerDraft(string? documentRef) => new()
    {
        Key = "loop@t1",
        BindingId = "loop",
        UcId = "draft",
        Turn = 1,
        Disposition = "compose",
        Payload = Element(new { html = Html }),
        DocumentRef = documentRef,
        CreatedAt = DateTimeOffset.UtcNow,
    };

    private static void ShouldBe(SessionTabDto tab, string state)
    {
        tab.State.Should().Be(state);
        tab.WidgetData.Should().BeNull();
        tab.DisplayName.Should().Be("Compose");
    }

    private static string? DraftOf(SessionTabDto tab) =>
        tab.WidgetData?.GetProperty("compose").GetProperty("draft").GetProperty("html").GetString();

    private static StoredWorkspaceTab ComposeTab(object compose) => new("c1", "compose", Element(new { compose }), "Acme lease.docx");

    private static StoredWorkspaceTab ListTab(string id) => new(id, "matters-list", null, "Matters");

    private static JsonElement Element(object value) => JsonSerializer.SerializeToElement(value);

    private static async Task<string?> ErrorCodeAsync(HttpResponseMessage response) =>
        JsonNode.Parse(await response.Content.ReadAsStringAsync())!["errorCode"]?.GetValue<string>();

    private HttpRequestMessage Request(HttpMethod method, string route)
    {
        var request = new HttpRequestMessage(method, $"/api/ai/chat/sessions/{_session}/{route}");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "caller-token");
        request.Headers.Add(PlaybookAuthzTestAuthHandler.CallerHeader, CallerOid);
        return request;
    }
}
