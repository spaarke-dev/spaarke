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
using Sprk.Bff.Api.Infrastructure.Cache;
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
using Sprk.Bff.Api.Tests.TestSupport;
using StackExchange.Redis;
using Xunit;
using AIFunctionArguments = Microsoft.Extensions.AI.AIFunctionArguments;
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

    [Theory]
    [InlineData("analysisId")]
    [InlineData("sprkDocumentId")]
    public async Task ASaveOfADraftThatNamesSomethingByNoId_IsRefused_AndNothingOfItIsStored(string member)
    {
        await SaveAsync(ListTab("t1"));

        var response = await SendTabsAsync(new
        {
            tabs = new object[]
            {
                new { id = "t2", widgetType = "matters-list", displayName = "Matters" },
                new { id = "c1", widgetType = "compose", displayName = "Compose", widgetData = new { compose = new Dictionary<string, object> { [member] = "Acme review", ["draft"] = new { html = Html } } } },
            },
            activeTabId = "home",
        });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ErrorCodeAsync(response)).Should().Be("session.tab-reference-invalid");
        (await StoredAsync()).Tabs.Select(tab => tab.Id).Should().Equal("t1");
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
    public async Task ATabTheSavingWindowDoesNotKnow_Stays_AndOneItKnowsAndLeavesOut_IsRemoved()
    {
        object Matters(string id) => new { id, widgetType = "matters-list", displayName = "Matters" };
        await StoreAsync(
            new StoredWorkspaceTab("m1", "matters-list", null, "Matters"),
            new StoredWorkspaceTab("m2", "matters-list", null, "Matters"));

        (await SendTabsAsync(new { tabs = new[] { Matters("m3") }, activeTabId = "m3", knownTabIds = new[] { "m1" } }))
            .StatusCode.Should().Be(HttpStatusCode.NoContent);

        (await StoredAsync()).Tabs.Select(tab => tab.Id).Should().Equal("m3", "m2");
    }

    [Theory]
    [InlineData("closedTabIds")]
    [InlineData("knownTabIds")]
    public async Task AListOfTabIdsThatIsNoList_IsRefused_AndNothingIsStored(string member)
    {
        await StoreAsync(new StoredWorkspaceTab("t1", "matters-list", null, "Matters"));

        var response = await SendTabsAsync(new Dictionary<string, object> { ["tabs"] = Array.Empty<object>(), [member] = "t1" });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await StoredAsync()).Tabs.Select(tab => tab.Id).Should().Equal("t1");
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
            services.AddScoped(Dispatcher);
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

    // ── a ledger row keeps what it was stored with ────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("document", "document", false)]
    [InlineData("document", "document", true)]
    [InlineData("file", "document", false)]
    [InlineData("file", "document", true)]
    [InlineData("analysis", "document", false)]
    [InlineData("analysis", "document", true)]
    [InlineData("analysis", "analysis", false)]
    [InlineData("analysis", "analysis", true)]
    [InlineData("analysis", "unsupported host", false)]
    [InlineData("analysis", "unsupported host", true)]
    [InlineData("document host", "unsupported host", true)]
    [InlineData("matter", "matter", false)]
    [InlineData("matter", "matter", true)]
    [InlineData("matter", "document", true)]
    [InlineData("matter", "unsupported host", false)]
    [InlineData("matter", "unsupported host", true)]
    public async Task ARowOfSomethingThePersonMayNoLongerRead_StaysHeldBack_WhenTheSessionIsSwitched(string about, string switchedTo, bool storedWithoutAValue)
    {
        var (session, removeAccess) = SessionAbout(about);
        await LedgerAsync(session, LedgerDraft(null));
        if (!storedWithoutAValue)
        {
            await _host.ChangeSessionAsync(_session, stored => stored);
        }

        (await ReadDraftsAsync()).Single().State.Should().BeNull();
        removeAccess();

        await SwitchAsync(switchedTo switch
        {
            "document" => new { documentId = Document().ToString("D"), hostContext = new { entityType = "sprk_unknown", entityId = Guid.NewGuid() } },
            "analysis" => new { hostContext = new { entityType = "sprk_analysis", entityId = _host.Analysis(("sprk_regardingmatter", _host.Readable(MatterSet))) } },
            "matter" => new { hostContext = new { entityType = "sprk_matter", entityId = _host.Readable(MatterSet) } },
            _ => new { hostContext = new { entityType = "sprk_unknown", entityId = Guid.NewGuid() } },
        });

        await ShouldHoldBackAsync("unavailable");
        (await SendMessageAsync()).Prompt.Should().NotContain("Dear Acme");
        (await DispatchAsync("loop@t1")).Should().NotContain("Acme");
        _operands.Should().BeEmpty();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ARowThePersonMayRead_StaysReadable_WhenTheSessionIsSwitchedToADocumentThatIsRefused(bool storedWithoutAValue)
    {
        var (session, _) = SessionAbout("document");
        await LedgerAsync(session, LedgerDraft(null));
        if (!storedWithoutAValue)
        {
            await _host.ChangeSessionAsync(_session, stored => stored);
        }

        var next = Document();
        await SwitchAsync(new { documentId = next.ToString("D") });
        _host.Access.Grant(DocumentSet, next, AccessRights.None);

        (await ReadDraftsAsync()).Single().Payload.GetProperty("html").GetString().Should().Be(Html);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public async Task ARowOfTwoDocuments_NeedsReadOnBoth(int refused)
    {
        var documents = new[] { Document(), Document() };
        await LedgerAsync(session => session with
        {
            DocumentId = documents[0].ToString("D"),
            ActiveDocument = new ActiveDocumentIdentity(ActiveDocumentIdentity.SourceStored, SprkDocumentId: documents[1].ToString("D")),
        }, LedgerDraft(null));
        (await ReadDraftsAsync()).Single().State.Should().BeNull();

        _host.Access.Grant(DocumentSet, documents[refused], AccessRights.None);

        await ShouldHoldBackAsync("unavailable");
    }

    [Theory]
    [InlineData("")]
    [InlineData("Acme review")]
    [InlineData("analysis:")]
    [InlineData("analysis:Acme review")]
    [InlineData("spe:|01TABTABTABTABTABTABTABTABTABTAB33")]
    [InlineData("spe:b!TabDrive")]
    [InlineData("none;none")]
    [InlineData("record:")]
    [InlineData("record:sprk_matter")]
    [InlineData("record:sprk_matter|")]
    [InlineData("record:sprk_matter|Acme review")]
    [InlineData("record:sprk_matter|7c9e6679-7425-40de-944b-e07fc1f90ae7|7c9e6679-7425-40de-944b-e07fc1f90ae7")]
    [InlineData("record:contact|7c9e6679-7425-40de-944b-e07fc1f90ae7")]
    [InlineData(SessionLedger.UnreadableHost)]
    [InlineData(SessionLedger.TooManySources)]
    public async Task ARowWhoseValueCannotBeRead_IsHeldBack(string documentRef)
    {
        await LedgerAsync(session => session, LedgerDraft(documentRef));

        await ShouldHoldBackAsync("unavailable");
        (await SendMessageAsync()).Prompt.Should().NotContain("Dear Acme");
    }

    [Theory]
    [InlineData("sprk_matter", "sprk_matters")]
    [InlineData("sprk_project", "sprk_projects")]
    [InlineData("sprk_workassignment", "sprk_workassignments")]
    [InlineData("sprk_invoice", "sprk_invoices")]
    public async Task ARowOfARecord_NeedsReadOnThatRecord_WhereverItIsUsed(string table, string entitySet)
    {
        var record = _host.Readable(entitySet);
        await LedgerAsync(session => session with { HostContext = new ChatHostContext(table, record.ToString("D")) }, LedgerDraft(null));
        await SwitchAsync(new { hostContext = new { entityType = "sprk_unknown", entityId = Guid.NewGuid() } });
        (await RowsAsync()).Single().DocumentRef.Should().Be($"record:{table}|{record:D}");

        _host.Access.Grant(entitySet, record, AccessRights.None);
        await ShouldHoldBackAsync("unavailable");
        (await SendMessageAsync()).Prompt.Should().NotContain("Dear Acme");
        (await DispatchAsync("loop@t1")).Should().Contain("could not resolve its inputs");
        _operands.Should().BeEmpty();

        _host.Access.Grant(entitySet, record, AccessRights.Read);
        (await ReadDraftsAsync()).Single().State.Should().BeNull();
        (await SendMessageAsync()).Prompt.Should().Contain("Dear Acme");
        await DispatchAsync("loop@t1");
        _operands.Should().ContainSingle().Which.Should().Contain("Dear Acme");
    }

    [Fact]
    public async Task ARowOfARecordThatCannotBeCheckedNow_SaysTryAgain()
    {
        await LedgerAsync(session => session, LedgerDraft($"record:sprk_matter|{_host.Readable(MatterSet):D}"));
        _host.Access.ThrowOnRecordCalls = new InvalidOperationException("Dataverse did not answer");

        await ShouldHoldBackAsync("try-again");
    }

    [Theory]
    [InlineData("the document")]
    [InlineData("an additional document")]
    [InlineData("the matter")]
    [InlineData("the matter of the analysis")]
    public async Task ARow_NeedsReadOnEverythingTheSessionIsAbout(string refused)
    {
        var (document, additional, matter) = (Document(), Document(), _host.Readable(MatterSet));
        var host = refused == "the matter of the analysis"
            ? new ChatHostContext("sprk_analysis", _host.Analysis(("sprk_regardingmatter", matter)).ToString("D"))
            : new ChatHostContext("sprk_matter", matter.ToString("D"));
        await LedgerAsync(session => session with
        {
            DocumentId = document.ToString("D"),
            AdditionalDocumentIds = [additional.ToString("D")],
            HostContext = host,
        }, LedgerDraft(null));
        (await ReadDraftsAsync()).Single().State.Should().BeNull();

        var (set, id) = refused switch
        {
            "the document" => (DocumentSet, document),
            "an additional document" => (DocumentSet, additional),
            _ => (MatterSet, matter),
        };
        _host.Access.Grant(set, id, AccessRights.None);

        await ShouldHoldBackAsync("unavailable");
    }

    // ── a ledger row made from other rows, or in a turn on another document ───────────────────────────────────────

    [Fact]
    public async Task ARowMadeFromAnotherRow_IsHeldBack_WhenThatRowsDocumentCannotBeReadAnyMore()
    {
        var (session, removeAccess) = SessionAbout("document");
        _actionDisposition = BindingDisposition.Compose;
        await LedgerAsync(session, LedgerDraft(null));
        var next = Document();
        await SwitchAsync(new { documentId = next.ToString("D") });
        await DispatchAsync("loop@t1");
        (await ReadDraftsAsync()).Select(draft => draft.State).Should().Equal(null, null);

        removeAccess();

        (await ReadDraftsAsync()).Select(draft => draft.State).Should().Equal("unavailable", "unavailable");
        (await SendMessageAsync()).Prompt.Should().NotContain("Shorter.").And.NotContain("Dear Acme");
        _operands.Clear();
        (await DispatchAsync($"{ActionBinding}@t2")).Should().Contain("could not resolve its inputs");
        _operands.Should().BeEmpty();
    }

    [Fact]
    public async Task ARowMadeFromAnOutputOfNoDocument_BelongsToTheSessionsDocumentOnly()
    {
        var document = Document();
        await LedgerAsync(session => session with { DocumentId = document.ToString("D") }, LedgerDraft(SessionLedger.NoDocument));

        await DispatchAsync("loop@t1");

        (await RowsAsync())[^1].DocumentRef.Should().Be(document.ToString("D"));
    }

    [Theory]
    [InlineData("the message's document")]
    [InlineData("an additional document")]
    [InlineData("a row of the prompt")]
    public async Task ARowATurnWrites_BelongsToEverythingTheTurnUses_AndNeedsReadOnAllOfIt(string used)
    {
        var (own, other) = (Document(), Document());
        var row = Summary("sum@t1") with { DocumentRef = used == "a row of the prompt" ? other.ToString("D") : SessionLedger.NoDocument };
        await LedgerAsync(session => session with
        {
            DocumentId = own.ToString("D"),
            AdditionalDocumentIds = used == "an additional document" ? [other.ToString("D")] : null,
        }, row);
        _agents.DuringTurn = WriteARowAsync;

        await SendMessageAsync(used == "the message's document" ? other : null);

        _written!.DocumentRef.Should().Be(SessionLedger.Join([own.ToString("D"), other.ToString("D")]));
        await LedgerAsync(session => session, _written);
        foreach (var refused in new[] { own, other })
        {
            _host.Access.Grant(DocumentSet, refused, AccessRights.None);
            (await ReadDraftsAsync()).Single().State.Should().Be("unavailable");
            _host.Access.Grant(DocumentSet, refused, AccessRights.Read);
        }

        (await ReadDraftsAsync()).Single().State.Should().BeNull();
    }

    [Fact]
    public async Task ARowATurnWrites_DoesNotBelongToARowThatWasLeftOutOfItsPrompt()
    {
        var (own, unreadable) = (Document(), Document());
        _host.Access.Grant(DocumentSet, unreadable, AccessRights.None);
        await LedgerAsync(session => session with { DocumentId = own.ToString("D") }, Summary("sum@t1") with { DocumentRef = unreadable.ToString("D") });
        _agents.DuringTurn = WriteARowAsync;

        await SendMessageAsync();

        _written!.DocumentRef.Should().Be(own.ToString("D"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ARowATurnWritesToTheDocumentsOwnSession_BelongsToTheChatSessionsDocumentToo(bool switchedDuringTheTurn)
    {
        var (own, active) = (Document(), Document());
        var documentSession = _host.SeedSession();
        await _host.ChangeSessionAsync(documentSession, session => session with
        {
            DocumentId = active.ToString("D"),
            Outputs = [Summary("sum@t1") with { DocumentRef = SessionLedger.NoDocument }],
        });
        await LedgerAsync(session => session with
        {
            DocumentId = own.ToString("D"),
            ActiveDocument = new ActiveDocumentIdentity(ActiveDocumentIdentity.SourceStored, SprkDocumentId: active.ToString("D"), DocumentSessionId: documentSession),
        });
        _actionDisposition = BindingDisposition.Compose;
        _agents.DuringTurn = async () =>
        {
            if (switchedDuringTheTurn)
            {
                await SwitchAsync(new { documentId = Document().ToString("D") });
            }

            await new BindingCapabilityTool(
                new Binding { BindingId = ActionBinding, ConsumerType = "shorten", ToolDescription = "Shortens a text.", Disposition = BindingDisposition.Compose },
                new HttpContextAccessor().HttpContext!.RequestServices, Tenant, _session, NullLogger.Instance)
                .InvokeAsync(new AIFunctionArguments { ["ledger_resolution"] = new { key = "sum@t1" } });
        };

        await SendMessageAsync();

        var row = (await _host.ReadSessionAsync(documentSession))!.Outputs!.Should().HaveCount(2).And.Subject.Last();
        row.DocumentRef.Should().Be(SessionLedger.Join([own.ToString("D"), active.ToString("D")]));
    }

    /// <summary>A dispatch into the document session asks what the dispatch route asks about that session, as the caller.</summary>
    [Theory]
    [InlineData("readable", true)]
    [InlineData("read withdrawn", false)]
    [InlineData("no answer", false)]
    [InlineData("additional document withdrawn", false)]
    [InlineData("drive item readable", true)]
    [InlineData("drive item not readable", false)]
    [InlineData("no document", true)]
    [InlineData("the same record", true)]
    public async Task ACallOfATurnInTheDocumentsOwnSession_AsksForTheDocumentOfThatSession(string state, bool dispatched)
    {
        const string item = "01DOCUMENTSESSIONITEM";
        var (document, additional, matter) = (Document(), Document(), _host.Readable(MatterSet));
        var documentSession = _host.SeedSession();
        await _host.ChangeSessionAsync(documentSession, session => session with
        {
            DocumentId = state == "no document" ? null : state.StartsWith("drive item", StringComparison.Ordinal) ? item : document.ToString("D"),
            DocumentDriveId = state.StartsWith("drive item", StringComparison.Ordinal) ? "b!drive" : null,
            AdditionalDocumentIds = state.StartsWith("additional", StringComparison.Ordinal) ? [additional.ToString("D")] : null,
            HostContext = state == "the same record" ? new ChatHostContext("matter", matter.ToString("D")) : null,
            Outputs = [Summary("sum@t1") with { DocumentRef = SessionLedger.NoDocument }],
        });
        await LedgerAsync(session => session with
        {
            HostContext = state == "the same record" ? new ChatHostContext("sprk_matter", matter.ToString("B").ToUpperInvariant()) : session.HostContext,
            ActiveDocument = new ActiveDocumentIdentity(ActiveDocumentIdentity.SourceComposeDirect, SessionFileId: "file-1", DocumentSessionId: documentSession),
        });
        if (state == "drive item readable")
        {
            _host.Files.Setup(f => f.GetFileMetadataAsUserAsync(It.IsAny<HttpContext>(), "b!drive", item, It.IsAny<CancellationToken>()))
                .ReturnsAsync(new FileHandleDto(item, "a.docx", null, 1, DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch, null, false, null));
        }

        _actionDisposition = BindingDisposition.Compose;
        object? answer = null;
        _agents.DuringTurn = async () =>
        {
            switch (state)
            {
                case "read withdrawn": _host.Access.Grant(DocumentSet, document, AccessRights.None); break;
                case "additional document withdrawn": _host.Access.Grant(DocumentSet, additional, AccessRights.None); break;
                case "no answer": _host.Access.ThrowOnEveryCall = new HttpRequestException("no answer"); break;
            }

            answer = await new BindingCapabilityTool(
                new Binding { BindingId = ActionBinding, ConsumerType = "shorten", ToolDescription = "Shortens a text.", Disposition = BindingDisposition.Compose },
                new HttpContextAccessor().HttpContext!.RequestServices, Tenant, _session, NullLogger.Instance)
                .InvokeAsync(new AIFunctionArguments { ["ledger_resolution"] = new { key = "sum@t1" } });
        };

        await SendMessageAsync();

        (await _host.ReadSessionAsync(documentSession))!.Outputs!.Should().HaveCount(dispatched ? 2 : 1);
        (answer!.ToString() == BindingCapabilityTool.DocumentNotAvailable).Should().Be(!dispatched);
    }

    [Theory]
    [InlineData("confirmed in the dialog")]
    [InlineData("confirmed with the chip")]
    [InlineData("completed in the wizard")]
    [InlineData("answered in a turn")]
    public async Task ARowOfACallThatWaitedForThePerson_BelongsToWhatTheSessionWasAboutWhenItWasMade(string resumed)
    {
        var (before, after) = (Document(), Document());
        await LedgerAsync(session => session with { DocumentId = before.ToString("D") }, Summary("sum@t1") with { DocumentRef = SessionLedger.NoDocument });
        var args = new { ledger_resolution = new { key = "sum@t1" }, confirmGateId = "gate-1" };
        await _host.WithServicesAsync(services => services.GetRequiredService<PendingPlanManager>().SuspendInvocationAsync(new PendingInvocation
        {
            GateId = "gate-1",
            Kind = resumed.StartsWith("confirmed", StringComparison.Ordinal) ? PendingPlanManager.GateKindConfirmation : PendingPlanManager.GateKindElicitation,
            SessionId = _session,
            TenantId = Tenant,
            ToolId = "shorten",
            BindingId = ActionBinding.ToString(),
            MissingFields = ["tone"],
            ArgsJson = JsonSerializer.Serialize(new { args.ledger_resolution }),
        }));
        await SwitchAsync(new { documentId = after.ToString("D") });

        if (resumed == "confirmed in the dialog")
        {
            var resolve = Request(HttpMethod.Post, "gates/gate-1/resolve");
            resolve.Content = JsonContent.Create(new { approved = true });
            (await _host.SendAsync(resolve)).StatusCode.Should().Be(HttpStatusCode.OK);
        }
        else if (resumed == "answered in a turn")
        {
            _agents.DuringTurn = WriteARowAsync;
            await SendMessageAsync();
        }
        else
        {
            await DispatchAsync(resumed == "confirmed with the chip" ? args : new { args.ledger_resolution });
        }

        var row = _written ?? (await RowsAsync()).Should().HaveCount(2).And.Subject.Last();
        row.DocumentRef.Should().Be(SessionLedger.Join([before.ToString("D"), after.ToString("D")]));
    }

    // ── the end of a turn ─────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task WhatIsWrittenToTheSessionDuringATurn_StaysWhenTheTurnIsSaved()
    {
        await LedgerAsync(session => session with { Title = "New chat", DocumentId = Document().ToString("D") });
        var next = Document();
        _agents.DuringTurn = async () =>
        {
            await WriteARowAsync();
            await new HttpContextAccessor().HttpContext!.RequestServices.GetRequiredService<PendingPlanManager>().SuspendInvocationAsync(new PendingInvocation
            {
                GateId = "gate-1",
                Kind = PendingPlanManager.GateKindElicitation,
                SessionId = _session,
                TenantId = Tenant,
                ToolId = "shorten",
                BindingId = ActionBinding.ToString(),
                MissingFields = ["tone"],
                ArgsJson = "{}",
            });
            var rename = Request(HttpMethod.Patch, "");
            rename.Content = JsonContent.Create(new { title = "Acme lease" });
            (await _host.SendAsync(rename)).StatusCode.Should().Be(HttpStatusCode.NoContent);
            await SwitchAsync(new { documentId = next.ToString("D") });
            await _host.ChangeSessionAsync(_session, session => session with
            {
                UploadedFiles = [new ChatSessionFile("file-1", "Acme.docx", "text/plain", 1, "", DateTimeOffset.UnixEpoch)],
                Messages = [new ChatMessage("m1", _session, ChatMessageRole.Assistant, "The gate is open.", 1, DateTimeOffset.UnixEpoch, 1)],
            });
        };

        await SendMessageAsync();

        var stored = (await _host.ReadSessionAsync(_session))!;
        stored.Outputs.Should().ContainSingle().Which.Key.Should().Be(_written!.Key);
        stored.Gates.Should().ContainSingle(gate => gate.GateId == "gate-1");
        stored.Title.Should().Be("Acme lease");
        stored.DocumentId.Should().Be(next.ToString("D"));
        stored.UploadedFiles.Should().ContainSingle(file => file.FileId == "file-1");
        stored.Messages.Select(message => (message.SequenceNumber, message.Content)).Should().Equal(
            (1, "The gate is open."), (2, "Shorter, please."), (3, ChatAgentRouteProofFixture.AgentAnswer));
    }

    [Fact]
    public async Task WhatIsSavedToTheSessionWhileTheMessagesOfATurnAreRecorded_StaysTogetherWithThem()
    {
        await LedgerAsync(session => session with { DocumentId = Document().ToString("D") });
        var next = Document();
        _host.Repo.Setup(r => r.AddMessageAsync(It.IsAny<ChatMessage>(), It.IsAny<CancellationToken>()))
            .Returns((ChatMessage message, CancellationToken _) => _host.ChangeSessionAsync(_session, session => message.Role == ChatMessageRole.User
                ? session with { UploadedFiles = [new ChatSessionFile("file-1", "Acme.docx", "text/plain", 1, "", DateTimeOffset.UnixEpoch)] }
                : session with
                {
                    DocumentId = next.ToString("D"),
                    Outputs = [Summary("sum@t1") with { DocumentRef = SessionLedger.NoDocument }],
                }));

        await SendMessageAsync();

        var stored = (await _host.ReadSessionAsync(_session))!;
        stored.UploadedFiles.Should().ContainSingle(file => file.FileId == "file-1");
        stored.DocumentId.Should().Be(next.ToString("D"));
        stored.Outputs.Should().ContainSingle(output => output.Key == "sum@t1");
        stored.Title.Should().Be("Shorter, please.");
        stored.Messages.Select(message => (message.SequenceNumber, message.Role, message.Content)).Should().Equal(
            (1, ChatMessageRole.User, "Shorter, please."), (2, ChatMessageRole.Assistant, ChatAgentRouteProofFixture.AgentAnswer));
    }

    [Fact]
    public async Task ATurn_RunsOnTheDocumentItStartedWith_WhenTheSessionIsSwitchedWhileItsMatterIsRecorded()
    {
        var (before, after) = (Document(), Document());
        await LedgerAsync(session => session with
        {
            DocumentId = before.ToString("D"),
            HostContext = new ChatHostContext("matter", _host.Readable(MatterSet).ToString("D")),
        });
        _host.Repo.Setup(r => r.AddMessageAsync(It.IsAny<ChatMessage>(), It.IsAny<CancellationToken>()))
            .Returns((ChatMessage message, CancellationToken _) => message.Role == ChatMessageRole.System
                ? _host.ChangeSessionAsync(_session, session => session with { DocumentId = after.ToString("D") })
                : Task.CompletedTask);

        await SendMessageAsync();

        _agents.CreatedFor.Should().Equal(before.ToString("D"));
        var stored = (await _host.ReadSessionAsync(_session))!;
        stored.DocumentId.Should().Be(after.ToString("D"));
        stored.Messages.Select(message => (message.SequenceNumber, message.Role)).Should().Equal(
            (1, ChatMessageRole.System), (2, ChatMessageRole.User), (3, ChatMessageRole.Assistant));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ASessionThatIsGoneAtTheEndOfATurn_IsNotCreatedAgain_AndIsReportedAsDeletedOnlyWhenMarked(bool markedDeleted)
    {
        _agents.DuringTurn = async () =>
        {
            _host.Repo.Setup(r => r.GetSessionAsync(Tenant, _session, It.IsAny<CancellationToken>())).ReturnsAsync((ChatSession?)null);
            var redis = new HttpContextAccessor().HttpContext!.RequestServices.GetRequiredService<ITenantCache>();
            await redis.RemoveAsync(Tenant, "session", _session, 1);
            await redis.SetAsync(Tenant, "deleted-session", _session, 1, markedDeleted, TimeSpan.FromMinutes(5));
        };
        var message = Request(HttpMethod.Post, "messages");
        message.Content = JsonContent.Create(new { message = "Shorter, please." });

        var response = await _host.SendAsync(message);

        var stream = await response.Content.ReadAsStringAsync();
        stream.Should().Contain("\"type\":\"error\"");
        stream.Contains("[session.deleted]", StringComparison.Ordinal).Should().Be(markedDeleted);
        (await _host.ReadSessionAsync(_session)).Should().BeNull();
        _host.Repo.Verify(r => r.AddMessageAsync(It.IsAny<ChatMessage>(), It.IsAny<CancellationToken>()), Times.Never());
    }

    [Theory]
    [InlineData("answers 503")]
    [InlineData("times out")]
    [InlineData("cancels the read itself")]
    public async Task AStoreThatCannotBeReadAtTheEndOfATurn_FailsTheTurn_AndIsNotReportedAsADeletedSession(string store)
    {
        await using var host = await StartWithAStoredSessionAsync();
        _agents.DuringTurn = async () =>
        {
            WarmStoreAnswers(host, store switch
            {
                "times out" => new TaskCanceledException("test", new TimeoutException()),
                "cancels the read itself" => new OperationCanceledException("test"),
                _ => new CosmosException("test", HttpStatusCode.ServiceUnavailable, 0, "", 0)
            });
            var redis = new HttpContextAccessor().HttpContext!.RequestServices.GetRequiredService<ITenantCache>();
            await redis.RemoveAsync(Tenant, "session", _session, 1);
            await redis.RemoveAsync(Tenant, "stored-session", _session, 1);
        };
        var message = Request(HttpMethod.Post, "messages");
        message.Content = JsonContent.Create(new { message = "Shorter, please." });

        var stream = await (await host.SendAsync(message)).Content.ReadAsStringAsync();

        stream.Should().Contain("\"type\":\"error\"").And.NotContain("session.deleted");
        host.SessionStore.Verify(c => c.UpsertItemAsync(
            It.IsAny<StoredSession>(), It.IsAny<PartitionKey?>(), It.IsAny<ItemRequestOptions>(), It.IsAny<CancellationToken>()), Times.Never());
        host.Repo.Verify(r => r.AddMessageAsync(It.IsAny<ChatMessage>(), It.IsAny<CancellationToken>()), Times.Never());
    }

    // ── ledger rows in a turn's prompt ───────────────────────────────────────────────────────────────────────────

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

    [Theory]
    [InlineData("informational")]
    [InlineData("work_product")]
    [InlineData("record")]
    public async Task ARowOfAnyKind_AboutADocumentThePersonMayNoLongerRead_IsInNeitherAPromptNorAnAction(string disposition)
    {
        var document = Document();
        var row = Summary("sum@t1") with { DocumentRef = document.ToString("D"), Disposition = disposition };
        await LedgerAsync(session => session, row, Summary("sum@t2") with { Payload = Element("The term is five years.") });
        _host.Access.Grant(DocumentSet, document, AccessRights.None);

        var (_, prompt) = await SendMessageAsync();
        var stream = await DispatchAsync("sum@t1");

        prompt.Should().NotContain("The rent is due monthly.").And.NotContain("sum@t1").And.Contain("The term is five years.");
        _operands.Should().BeEmpty();
        stream.Should().Contain("could not resolve its inputs").And.NotContain("rent");
    }

    [Fact]
    public async Task ATurn_ChecksADocumentOnce_HoweverManyRowsBelongToIt()
    {
        var (one, other) = (Document(), Document());
        await LedgerAsync(session => session, [
            .. Enumerable.Range(1, 5).Select(n => Summary($"sum@t{n}") with { DocumentRef = one.ToString("D") }),
            Summary("sum@t6") with { DocumentRef = other.ToString("D") }]);

        await SendMessageAsync();

        _host.Access.Calls.Should().HaveCount(2);
    }

    [Fact]
    public async Task ATurnOnAMatter_ChecksTheMatterForItsRowsOnce_HoweverManyThereAre()
    {
        var matter = _host.Readable(MatterSet);
        var host = new ChatHostContext("sprk_matter", matter.ToString("D"));
        await LedgerAsync(session => session with { HostContext = host });
        await SendMessageAsync();
        _host.Access.Calls.Should().ContainSingle("the turn itself is checked");
        _host.Access.Calls.Clear();
        await LedgerAsync(session => session, [.. Enumerable.Range(1, 5).Select(n => Summary($"sum@t{n}"))]);

        (await SendMessageAsync()).Prompt.Should().Contain("The rent is due monthly.");

        _host.Access.Calls.Should().HaveCount(2).And.OnlyContain(call => call.Id == matter);
    }

    [Fact]
    public async Task ATurnsPrompt_ChecksOnlyTheRowsItWouldInclude()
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

    [Fact]
    public async Task WhatIsSavedToTheSessionWhileAnActionRuns_StaysWhenItsResultIsSaved()
    {
        await LedgerAsync(session => session with { Title = "New chat" }, Summary("sum@t1") with { DocumentRef = SessionLedger.NoDocument });
        var next = Document();
        _duringAction = async () =>
        {
            var rename = Request(HttpMethod.Patch, "");
            rename.Content = JsonContent.Create(new { title = "Acme lease" });
            (await _host.SendAsync(rename)).StatusCode.Should().Be(HttpStatusCode.NoContent);
            await SwitchAsync(new { documentId = next.ToString("D") });
            await _host.ChangeSessionAsync(_session, session => session with
            {
                UploadedFiles = [new ChatSessionFile("file-1", "Acme.docx", "text/plain", 1, "", DateTimeOffset.UnixEpoch)],
                Messages = [new ChatMessage("m1", _session, ChatMessageRole.User, "And the deposit?", 1, DateTimeOffset.UnixEpoch, 1)],
            });
        };

        await DispatchAsync("sum@t1");

        var stored = (await _host.ReadSessionAsync(_session))!;
        stored.Outputs!.Select(output => output.Key).Should().Equal("sum@t1", $"{ActionBinding}@t2");
        stored.Messages.Should().ContainSingle(message => message.Content == "And the deposit?");
        stored.Title.Should().Be("Acme lease");
        stored.DocumentId.Should().Be(next.ToString("D"));
        stored.UploadedFiles.Should().ContainSingle(file => file.FileId == "file-1");
        stored.ContextFingerprints.Should().NotBeNullOrEmpty();
    }

    [Fact]
    public async Task AnActionThatEndsWhileAnotherRuns_KeepsItsResult()
    {
        await LedgerAsync(session => session, Summary("sum@t1") with { DocumentRef = SessionLedger.NoDocument });
        _duringAction = async () =>
        {
            _duringAction = () => Task.CompletedTask;
            await DispatchAsync("sum@t1");
        };

        await DispatchAsync("sum@t1");

        (await OutputKeysAsync()).Should().Equal("sum@t1", $"{ActionBinding}@t2", $"{ActionBinding}@t3");
    }

    [Theory]
    [InlineData("document")]
    [InlineData("additional document")]
    [InlineData("host record")]
    [InlineData("analysis")]
    public async Task TheResultOfAnAction_BelongsToWhatTheSessionWasAboutWhenTheActionStarted(string about)
    {
        var (before, after) = (Document(), Document());
        await LedgerAsync(session => about switch
        {
            "document" => session with { DocumentId = before.ToString("D") },
            "additional document" => session with { AdditionalDocumentIds = [before.ToString("D")] },
            "host record" => session with { HostContext = new ChatHostContext("sprk_matter", _host.Readable(MatterSet).ToString("D")) },
            _ => session with
            {
                HostContext = new ChatHostContext("sprk_analysis", _host.Analysis(("sprk_regardingmatter", _host.Readable(MatterSet))).ToString("D")),
            },
        }, Summary("sum@t1") with { DocumentRef = SessionLedger.NoDocument });
        var started = SessionLedger.DocumentRefOf((await _host.ReadSessionAsync(_session))!);
        _duringAction = () => _host.ChangeSessionAsync(_session, session => session with
        {
            DocumentId = after.ToString("D"),
            AdditionalDocumentIds = null,
            HostContext = null,
        });

        await DispatchAsync("sum@t1");

        started.Should().NotBe(SessionLedger.NoDocument);
        (await RowsAsync()).Should().HaveCount(2).And.Subject.Last().DocumentRef.Should().Be(started);
    }

    [Fact]
    public async Task ASessionDeletedWhileAnActionRuns_StaysDeleted_AndTheActionAnswers404()
    {
        await using var host = await StartWithAStoredSessionAsync();
        await host.ChangeSessionAsync(_session, session => session with { Outputs = [Summary("sum@t1") with { DocumentRef = SessionLedger.NoDocument }] });
        _duringAction = async () =>
        {
            (await host.SendAsync(Request(HttpMethod.Delete, ""))).StatusCode.Should().Be(HttpStatusCode.NoContent);
            host.SessionStore.Invocations.Clear();
        };

        var response = await host.SendAsync(ActionOver("sum@t1"));

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        VerifyNothingSaved(host);
        (await host.SendAsync(Request(HttpMethod.Get, "tabs"))).StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Theory]
    [InlineData("answers 503")]
    [InlineData("times out")]
    [InlineData("cancels the read itself")]
    public async Task AStoreThatCannotBeReadWhenAnActionEnds_FailsTheAction_AndIsNotReportedAsAMissingSession(string store)
    {
        await using var host = await StartWithAStoredSessionAsync();
        await host.ChangeSessionAsync(_session, session => session with { Outputs = [Summary("sum@t1") with { DocumentRef = SessionLedger.NoDocument }] });
        _duringAction = async () =>
        {
            await StoreFailsAsync(host, store);
            host.SessionStore.Invocations.Clear();
        };

        var response = await host.SendAsync(ActionOver("sum@t1"));

        response.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        (await ErrorCodeAsync(response)).Should().Be("session.store-unavailable");
        VerifyNothingSaved(host);
    }

    private static void VerifyNothingSaved(ChatAuthHost host) => host.SessionStore.Verify(c => c.UpsertItemAsync(
        It.IsAny<StoredSession>(), It.IsAny<PartitionKey?>(), It.IsAny<ItemRequestOptions>(), It.IsAny<CancellationToken>()), Times.Never());

    /// <summary>The session is in neither Redis entry any more and the warm store fails as <paramref name="store"/> says.</summary>
    private async Task StoreFailsAsync(ChatAuthHost host, string store)
    {
        WarmStoreAnswers(host, store switch
        {
            "times out" => new TaskCanceledException("test", new TimeoutException()),
            "cancels the read itself" => new OperationCanceledException("test"),
            _ => new CosmosException("test", HttpStatusCode.ServiceUnavailable, 0, "", 0)
        });
        await host.WithServicesAsync(async services =>
        {
            var redis = services.GetRequiredService<ITenantCache>();
            await redis.RemoveAsync(Tenant, "session", _session, 1);
            await redis.RemoveAsync(Tenant, "stored-session", _session, 1);
        });
    }

    // ── helpers ───────────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>What happens to the session while the model of an action works.</summary>
    private Func<Task> _duringAction = () => Task.CompletedTask;

    private static readonly Guid ActionBinding = Guid.Parse("5d0c1a52-0000-4000-8000-000000004636");

    private readonly List<string> _operands = [];

    private readonly List<Entity> _runRows = [];

    private BindingDisposition _actionDisposition = BindingDisposition.Informational;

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
            Disposition = _actionDisposition,
        });
        var scopes = new Mock<IScopeResolverService>();
        scopes.Setup(s => s.GetActionAsync(action.Id, It.IsAny<CancellationToken>())).ReturnsAsync(action);
        var runner = new Mock<IActionRunner>(MockBehavior.Strict);
        runner.Setup(r => r.RunAsync(
                It.IsAny<AnalysisAction>(), It.IsAny<BoundInputs>(), It.IsAny<LinearRunContext>(), It.IsAny<CancellationToken>()))
            .Callback((AnalysisAction _, BoundInputs inputs, LinearRunContext _, CancellationToken _) =>
                _operands.Add(TextIn(inputs.Operand.Input!.Value)))
            .Returns(async () =>
            {
                await _duringAction();
                return Element(new { summary = "Shorter." });
            });
        var runRows = new Mock<IGenericEntityService>();
        runRows.Setup(d => d.UpsertAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>()))
            .Callback((Entity row, CancellationToken _) => _runRows.Add(row))
            .ReturnsAsync((Entity row, CancellationToken _) => (row.Id, true));
        var sessions = services.GetRequiredService<ChatSessionManager>();
        return new SessionDispatchOrchestrator(
            sessions, routing.Object, scopes.Object, runner.Object,
            new ContextBinder(sessions, NullLogger<ContextBinder>.Instance),
            Mock.Of<ICodedWorkflowRegistry>(), Mock.Of<ISessionFileTextSource>(),
            Router(sessions),
            services.GetRequiredService<PendingPlanManager>(),
            FakeFileCheck.SentTextsUnchecked,
            Options.Create(new EventRulesOptions { ReadinessProbeAttempts = 1, ReadinessProbeDelayMs = 0 }),
            services.GetRequiredService<Sprk.Bff.Api.Telemetry.AiTelemetry>(),
            NullLogger<SessionDispatchOrchestrator>.Instance,
            runRecords: new PlaybookRunRecordStore(runRows.Object),
            httpContextAccessor: services.GetRequiredService<IHttpContextAccessor>());
    }

    private static OutputRouter Router(ChatSessionManager sessions) =>
        new(sessions, NullLogger<OutputRouter>.Instance, httpContextAccessor: new HttpContextAccessor());

    private SessionOutput? _written;

    /// <summary>Writes a draft to the session ledger, as a tool of the turn does.</summary>
    private async Task WriteARowAsync()
    {
        var sessions = new HttpContextAccessor().HttpContext!.RequestServices.GetRequiredService<ChatSessionManager>();
        var routed = await Router(sessions).RouteAsync(
            (await sessions.GetSessionAsync(Tenant, _session))!,
            new Binding { BindingId = Guid.NewGuid(), ConsumerType = "draft", Disposition = BindingDisposition.Compose },
            Element(new { html = Html }));
        _written = routed.Entry;
    }

    private async Task<IReadOnlyList<SessionOutput>> RowsAsync() => (await _host.ReadSessionAsync(_session))!.Outputs!;

    private static string TextIn(JsonElement operand) =>
        operand.ValueKind == JsonValueKind.Object
            ? string.Join('\n', operand.EnumerateObject().Select(member => member.Value.ToString()))
            : operand.ToString();

    /// <summary>Runs the action over the ledger row <paramref name="key"/> through the route and returns the stream.</summary>
    private Task<string> DispatchAsync(string key) => DispatchAsync(new { ledger_resolution = new { key } });

    private HttpRequestMessage ActionOver(string key) => Action(new { ledger_resolution = new { key } });

    private HttpRequestMessage Action(object args)
    {
        var request = Request(HttpMethod.Post, "dispatch");
        request.Content = JsonContent.Create(new { bindingId = ActionBinding, args });
        return request;
    }

    private async Task<string> DispatchAsync(object args)
    {
        var response = await _host.SendAsync(Action(args));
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

    /// <summary>A session about something the caller may read, and what removes that access.</summary>
    private (Func<ChatSession, ChatSession> Session, Action RemoveAccess) SessionAbout(string about)
    {
        if (about == "file")
        {
            var read = _host.Files.Setup(f => f.GetFileMetadataAsUserAsync(It.IsAny<HttpContext>(), TabDrive, TabItem, It.IsAny<CancellationToken>()));
            read.ReturnsAsync(new FileHandleDto(TabItem, "draft.docx", null, 10, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, null, false, null));
            return (session => session with { DocumentId = TabItem, DocumentDriveId = TabDrive },
                () => _host.Files.Setup(f => f.GetFileMetadataAsUserAsync(It.IsAny<HttpContext>(), TabDrive, TabItem, It.IsAny<CancellationToken>()))
                    .ReturnsAsync((FileHandleDto?)null));
        }

        if (about == "analysis")
        {
            var matter = _host.Readable(MatterSet);
            var analysis = _host.Analysis(("sprk_regardingmatter", matter));
            return (session => session with { HostContext = new ChatHostContext("sprk_analysis", analysis.ToString("D")) },
                () => _host.Access.Grant(MatterSet, matter, AccessRights.None));
        }

        if (about == "matter")
        {
            var matter = _host.Readable(MatterSet);
            return (session => session with { HostContext = new ChatHostContext("sprk_matter", matter.ToString("D")) },
                () => _host.Access.Grant(MatterSet, matter, AccessRights.None));
        }

        var document = Document();
        return (session => about == "document host"
                ? session with { HostContext = new ChatHostContext("sprk_document", document.ToString("D")) }
                : session with { DocumentId = document.ToString("D") },
            () => _host.Access.Grant(DocumentSet, document, AccessRights.None));
    }

    /// <summary>Changes what the session is about through the route.</summary>
    private async Task SwitchAsync(object context)
    {
        var request = Request(HttpMethod.Patch, "context");
        request.Content = JsonContent.Create(context);
        (await _host.SendAsync(request)).StatusCode.Should().Be(HttpStatusCode.NoContent);
    }

    /// <summary>Sends one message and returns what the turn got of the ledger.</summary>
    private async Task<(IReadOnlyList<SessionOutput>? Ledger, string Prompt)> SendMessageAsync(Guid? documentId = null)
    {
        var request = Request(HttpMethod.Post, "messages");
        request.Content = JsonContent.Create(new { message = "Shorter, please.", documentId });
        var turns = _agents.Turns.Count;
        var response = await _host.SendAsync(request);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        await response.Content.ReadAsStringAsync();

        _agents.Turns.Should().HaveCount(turns + 1);
        var turn = _agents.Turns[^1];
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
