using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.Cache;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Signals.Actions;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Signals;

/// <summary>
/// Task 167 (D-193): the one resolver of a Choice parameter's <c>OptionsSource</c> (live option-set metadata, active currencies) and of a
/// budget's currency (the matter's business unit, else the organization base currency). Maintain-class (ADR-038,
/// <c>tests/unit/domain/**</c>): the contract is what the wizard offers, what the commit accepts, and that nothing unreadable is guessed.
/// </summary>
public class DecisionParameterSourcesTests
{
    private static readonly Guid MatterId = Guid.Parse("22222222-0000-0000-0000-000000000001");
    private static readonly Guid BusinessUnitId = Guid.Parse("bbbbbbbb-0000-0000-0000-000000000001");
    private static readonly Guid BuCurrencyId = Guid.Parse("cccccccc-0000-0000-0000-000000000001");
    private static readonly Guid BaseCurrencyId = Guid.Parse("cccccccc-0000-0000-0000-000000000002");
    private static readonly Guid CustomerCurrencyId = Guid.Parse("cccccccc-0000-0000-0000-000000000003");
    private static readonly Guid SecureBuId = Guid.Parse("bbbbbbbb-0000-0000-0000-000000000002");
    private static readonly Guid CustomerBuId = Guid.Parse("bbbbbbbb-0000-0000-0000-000000000003");
    private static readonly Guid RootBuId = Guid.Parse("bbbbbbbb-0000-0000-0000-000000000004");
    private const string CategoryPath =
        "EntityDefinitions(LogicalName='sprk_budget')/Attributes(LogicalName='sprk_budgetcategory')/Microsoft.Dynamics.CRM.PicklistAttributeMetadata";

    // ---------------------------------------------------------------------------------------------------------------
    // Fakes
    // ---------------------------------------------------------------------------------------------------------------

    private sealed class FakeUser : IDataverseUserClient
    {
        public List<string> Gets { get; } = new();
        public DataverseUserResponse Response { get; set; } = DataverseUserResponse.Fail(404, "not_found", "no");

        /// <summary>The answer to the caller's read of the matter (<c>sprk_matters(id)</c>); by default a matter the caller cannot see.</summary>
        public DataverseUserResponse MatterResponse { get; set; } = DataverseUserResponse.Fail(404, DataverseUserClientErrorCodes.NotFound, "not visible");

        /// <summary>When set, the caller's read of the matter throws it (a transport fault).</summary>
        public Exception? MatterFault { get; set; }

        /// <summary>Task 192: the caller's <c>WhoAmI()</c> and their own <c>systemusers(id)</c> row (the budget inquiry's closing name); by default unreadable.</summary>
        public DataverseUserResponse WhoAmIResponse { get; set; } = DataverseUserResponse.Fail(404, DataverseUserClientErrorCodes.NotFound, "no");
        public DataverseUserResponse SystemUserResponse { get; set; } = DataverseUserResponse.Fail(404, DataverseUserClientErrorCodes.NotFound, "no");
        public Exception? WhoAmIFault { get; set; }
        public Exception? SystemUserFault { get; set; }

        public List<string> MatterGets => Gets.Where(IsMatterRead).ToList();

        private static bool IsMatterRead(string path) => path.StartsWith("sprk_matters(", StringComparison.Ordinal);

        public Task<DataverseUserResponse> GetAsync(string relativePath, CancellationToken cancellationToken)
        {
            Gets.Add(relativePath);
            if (IsMatterRead(relativePath))
                return MatterFault is { } fault ? Task.FromException<DataverseUserResponse>(fault) : Task.FromResult(MatterResponse);
            if (relativePath == "WhoAmI()")
                return WhoAmIFault is { } whoFault ? Task.FromException<DataverseUserResponse>(whoFault) : Task.FromResult(WhoAmIResponse);
            if (relativePath.StartsWith("systemusers(", StringComparison.Ordinal))
                return SystemUserFault is { } userFault ? Task.FromException<DataverseUserResponse>(userFault) : Task.FromResult(SystemUserResponse);
            return Task.FromResult(Response);
        }

        public Task<DataverseUserResponse> PostAsync(string absoluteApiPath, string jsonBody, CancellationToken cancellationToken) => throw new InvalidOperationException();
        public Task<DataverseUserResponse> PostAsync(string absoluteApiPath, string jsonBody, bool preferRepresentation, CancellationToken cancellationToken) => throw new InvalidOperationException();
        public Task<DataverseUserResponse> PatchAsync(string relativePath, string jsonBody, CancellationToken cancellationToken) => throw new InvalidOperationException();
        public Task<DataverseUserResponse> DeleteAsync(string relativePath, CancellationToken cancellationToken) => throw new InvalidOperationException();
    }

    /// <summary>A cache backed by a dictionary: what was set is what comes back, keyed as the real one is.</summary>
    private static (Mock<ITenantCache> Cache, Dictionary<string, object> Store) Cache()
    {
        var store = new Dictionary<string, object>(StringComparer.Ordinal);
        var cache = new Mock<ITenantCache>();
        cache.Setup(c => c.GetAsync<DecisionParameterOption[]>(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns((string tenant, string resource, string id, int _, string _, CancellationToken _) =>
                Task.FromResult(store.TryGetValue($"{tenant}|{resource}|{id}", out var hit) ? (DecisionParameterOption[]?)hit : null));
        cache.Setup(c => c.SetAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int>(), It.IsAny<DecisionParameterOption[]>(), It.IsAny<TimeSpan?>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Returns((string tenant, string resource, string id, int _, DecisionParameterOption[] value, TimeSpan? _, string _, CancellationToken _) =>
            {
                store[$"{tenant}|{resource}|{id}"] = value;
                return Task.CompletedTask;
            });
        return (cache, store);
    }

    private static HttpContext Http(string? tenant = "tenant-1")
    {
        var http = new DefaultHttpContext();
        if (tenant is not null)
            http.User = new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity([new System.Security.Claims.Claim("tid", tenant)], "test"));
        return http;
    }

    private static DataverseUserResponse Picklist(params (int Value, string Label, bool Hidden)[] options) =>
        DataverseUserResponse.Ok(200, JsonSerializer.SerializeToElement(new
        {
            LogicalName = "sprk_budgetcategory",
            OptionSet = new
            {
                Options = options.Select(o => new
                {
                    o.Value,
                    IsHidden = o.Hidden,
                    Label = new { UserLocalizedLabel = new { Label = o.Label }, LocalizedLabels = new[] { new { Label = o.Label } } },
                }).ToArray(),
            },
        }));

    /// <summary>The deployment's <c>ExternalAccess:CustomerBusinessUnitId</c>. Records every read, so a test can prove it was never asked.</summary>
    private static Mock<IOptionsMonitor<ExternalAccessOptions>> Options(Guid? customerBusinessUnitId)
    {
        var options = new Mock<IOptionsMonitor<ExternalAccessOptions>>();
        options.SetupGet(o => o.CurrentValue).Returns(new ExternalAccessOptions { CustomerBusinessUnitId = customerBusinessUnitId });
        return options;
    }

    /// <summary>Keeps what was logged, so the unconfigured-customer-unit Warning can be asserted.</summary>
    private sealed class CapturingLogger : ILogger<DecisionParameterSources>
    {
        public List<(LogLevel Level, string Message)> Entries { get; } = new();
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Entries.Add((logLevel, formatter(state, exception)));
    }

    private static DecisionParameterSources Build(
        FakeUser? user = null, Mock<IGenericEntityService>? entities = null, Mock<ITenantCache>? cache = null,
        Mock<IOptionsMonitor<ExternalAccessOptions>>? options = null, ILogger<DecisionParameterSources>? logger = null) =>
        new(user ?? new FakeUser(), (entities ?? new Mock<IGenericEntityService>()).Object, (cache ?? Cache().Cache).Object,
            new ConfigurationBuilder().Build(), (options ?? Options(CustomerBuId)).Object,
            logger ?? NullLogger<DecisionParameterSources>.Instance);

    // ---------------------------------------------------------------------------------------------------------------
    // Options: live option-set metadata
    // ---------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Options_Metadata_ReturnsTheLiveOptionsWithTheirLabels_NeverAHardCodedList()
    {
        var user = new FakeUser { Response = Picklist((100000000, "Fees", false), (100000001, "Expenses", false), (100000002, "Retired", true)) };

        var options = await Build(user).OptionsAsync(Http(), "metadata:sprk_budget.sprk_budgetcategory", CancellationToken.None);

        options.Should().NotBeNull();
        options!.Select(o => (o.Value, o.Label)).Should().Equal(("100000000", "Fees"), ("100000001", "Expenses"));
        user.Gets.Should().ContainSingle().Which.Should().StartWith(CategoryPath);
    }

    [Fact]
    public async Task Options_Metadata_IsReadOncePerColumn_AndAShortTtlCacheServesTheRest()
    {
        var user = new FakeUser { Response = Picklist((0, "Annual", false)) };
        var (cache, store) = Cache();
        var sources = Build(user, cache: cache);

        await sources.OptionsAsync(Http(), "metadata:sprk_budget.sprk_budgetperiod", CancellationToken.None);
        var second = await sources.OptionsAsync(Http(), "metadata:sprk_budget.sprk_budgetperiod", CancellationToken.None);

        second!.Select(o => o.Label).Should().Equal("Annual");
        user.Gets.Should().HaveCount(1, "one metadata read per (table, column) inside the TTL");
        store.Should().ContainKey("tenant-1|decision-options|metadata:sprk_budget.sprk_budgetperiod");
        cache.Verify(c => c.SetAsync("tenant-1", "decision-options", "metadata:sprk_budget.sprk_budgetperiod", It.IsAny<int>(),
            It.IsAny<DecisionParameterOption[]>(), It.Is<TimeSpan?>(t => t != null && t.Value <= TimeSpan.FromMinutes(10)), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Once,
            "a short TTL, so an owner relabel shows up");
    }

    [Fact]
    public async Task Options_Metadata_WithNoTenantClaim_StillReads_AndNeverCaches()
    {
        var user = new FakeUser { Response = Picklist((0, "Annual", false)) };
        var (cache, store) = Cache();

        var options = await Build(user, cache: cache).OptionsAsync(Http(tenant: null), "metadata:sprk_budget.sprk_budgetperiod", CancellationToken.None);

        options!.Should().ContainSingle();
        store.Should().BeEmpty();
    }

    [Fact]
    public async Task Options_Metadata_WhenTheReadFailsOrIsUnparseable_IsNull_NotAnEmptyList()
    {
        var failed = await Build(new FakeUser()).OptionsAsync(Http(), "metadata:sprk_budget.sprk_budgetcategory", CancellationToken.None);
        var garbled = await Build(new FakeUser { Response = DataverseUserResponse.Ok(200, JsonSerializer.SerializeToElement(new { nothing = 1 })) })
            .OptionsAsync(Http(), "metadata:sprk_budget.sprk_budgetcategory", CancellationToken.None);

        failed.Should().BeNull("an unreadable list is not an empty one: the commit must not refuse every value, nor accept any");
        garbled.Should().BeNull();
    }

    [Theory]
    [InlineData("metadata:sprk_budget")]
    [InlineData("metadata:sprk_budget.sprk_x')/Attributes")]
    [InlineData("metadata:..")]
    [InlineData("nonsense")]
    [InlineData("")]
    public async Task Options_AnUnknownOrMalformedSource_IsNull_AndNothingIsAsked(string source)
    {
        var user = new FakeUser();
        var entities = new Mock<IGenericEntityService>(MockBehavior.Strict);

        (await Build(user, entities).OptionsAsync(Http(), source, CancellationToken.None)).Should().BeNull();

        user.Gets.Should().BeEmpty("a source string is never spliced into a request unless it is table.column");
    }

    // ---------------------------------------------------------------------------------------------------------------
    // Options: active currencies
    // ---------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Options_ActiveCurrencies_AreTheActiveRowsOnly_LabelledWithTheirIsoCode()
    {
        QueryExpression? asked = null;
        var entities = new Mock<IGenericEntityService>();
        entities.Setup(e => e.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .Callback<QueryExpression, CancellationToken>((q, _) => asked = q)
            .ReturnsAsync(new EntityCollection(new List<Entity>
            {
                Currency(BuCurrencyId, "US Dollar", "USD"),
                Currency(BaseCurrencyId, "Canadian Dollar", "CAD"),
            }));

        var options = await Build(entities: entities).OptionsAsync(Http(), DecisionParameterSources.ActiveCurrencies, CancellationToken.None);

        options!.Select(o => (o.Value, o.Label)).Should().Equal((BuCurrencyId.ToString("D"), "US Dollar (USD)"), (BaseCurrencyId.ToString("D"), "Canadian Dollar (CAD)"));
        asked!.EntityName.Should().Be("transactioncurrency");
        asked.Criteria.Conditions.Should().ContainSingle(c => c.AttributeName == "statecode" && Equals(c.Values.Single(), 0));
    }

    private static Entity Currency(Guid id, string name, string iso)
    {
        var e = new Entity("transactioncurrency", id);
        e["currencyname"] = name;
        e["isocurrencycode"] = iso;
        return e;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // The budget's currency
    // ---------------------------------------------------------------------------------------------------------------

    private static DataverseUserResponse MatterOwnedBy(Guid? businessUnit) =>
        DataverseUserResponse.Ok(200, JsonSerializer.SerializeToElement(new Dictionary<string, object?>
        {
            ["_owningbusinessunit_value"] = businessUnit?.ToString("D"),
        }));

    private sealed class CurrencyWorld
    {
        public Mock<IGenericEntityService> Entities { get; } = new();
        public FakeUser User { get; } = new();
        public List<QueryExpression> Queries { get; } = new();

        public Mock<IOptionsMonitor<ExternalAccessOptions>> CustomerOption { get; set; } = Options(CustomerBuId);
        public CapturingLogger Log { get; } = new();

        /// <summary>The business units carrying the Secure Record name (one: unambiguous; two: ambiguous; none: this environment has none).</summary>
        public Guid[] SecureUnits { get; set; } = [SecureBuId];

        /// <summary>The configured customer business unit's row (null: no such row).</summary>
        public Entity? CustomerUnit { get; set; }

        public DecisionParameterSources Build() => DecisionParameterSourcesTests.Build(User, Entities, options: CustomerOption, logger: Log);

        /// <summary>Gives the customer business unit a row: its Default Currency and its parent (null parent: it is the root).</summary>
        public CurrencyWorld WithCustomerUnit(Guid? currency, Guid? parent = null, Guid? id = null)
        {
            var unit = new Entity("businessunit", id ?? CustomerBuId);
            if (currency is { } c) unit["transactioncurrencyid"] = new EntityReference("transactioncurrency", c);
            if (parent is { } p) unit["parentbusinessunitid"] = new EntityReference("businessunit", p);
            CustomerUnit = unit;
            return this;
        }

        /// <summary>The matter is owned by the Secure Record business unit.</summary>
        public CurrencyWorld OwnedBySecure()
        {
            User.MatterResponse = MatterOwnedBy(SecureBuId);
            return this;
        }

        /// <param name="buCurrency">The business unit's Default Currency (null: none).</param>
        /// <param name="baseCurrency">The organization's base currency (null: none).</param>
        /// <param name="activeCurrencies">The currencies that exist and are active.</param>
        public CurrencyWorld(Guid? buCurrency, Guid? baseCurrency, params (Guid Id, string Iso)[] activeCurrencies)
        {
            // The matter is record data: its owning business unit is read AS THE CALLER (through the user client), never app-only.
            User.MatterResponse = MatterOwnedBy(BusinessUnitId);

            var bu = new Entity("businessunit", BusinessUnitId);
            if (buCurrency is { } c) bu["transactioncurrencyid"] = new EntityReference("transactioncurrency", c);
            Entities.Setup(e => e.RetrieveAsync("businessunit", BusinessUnitId, It.IsAny<string[]>(), It.IsAny<CancellationToken>())).ReturnsAsync(bu);
            // The Secure Record unit has no Default Currency (dev fact 2026-10-28).
            Entities.Setup(e => e.RetrieveAsync("businessunit", SecureBuId, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(new Entity("businessunit", SecureBuId));

            Entities.Setup(e => e.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
                .Returns((QueryExpression q, CancellationToken _) =>
                {
                    Queries.Add(q);
                    if (q.EntityName == "organization")
                    {
                        var org = new Entity("organization", Guid.NewGuid());
                        if (baseCurrency is { } b) org["basecurrencyid"] = new EntityReference("transactioncurrency", b);
                        return Task.FromResult(new EntityCollection(new List<Entity> { org }));
                    }

                    if (q.EntityName == "businessunit")
                    {
                        if (q.Criteria.Conditions.Any(x => x.AttributeName == "name"))
                            return Task.FromResult(new EntityCollection(SecureUnits.Select(id => new Entity("businessunit", id)).ToList()));
                        var asked = q.Criteria.Conditions.Single(x => x.AttributeName == "businessunitid").Values.Single();
                        return Task.FromResult(new EntityCollection(CustomerUnit is { } unit && Equals(unit.Id, asked) ? new List<Entity> { unit } : new List<Entity>()));
                    }

                    var wanted = q.Criteria.Conditions.Single(x => x.AttributeName == "transactioncurrencyid").Values.Single();
                    var hit = activeCurrencies.Where(a => Equals(a.Id, wanted)).Select(a => Currency(a.Id, "name", a.Iso)).ToList();
                    return Task.FromResult(new EntityCollection(hit));
                });
        }
    }

    [Fact]
    public async Task Currency_Omitted_IsTheMattersBusinessUnitsDefaultCurrency_WithItsIsoCode()
    {
        var world = new CurrencyWorld(BuCurrencyId, BaseCurrencyId, (BuCurrencyId, "EUR"), (BaseCurrencyId, "USD"));

        var currency = await world.Build().ResolveBudgetCurrencyAsync(MatterId, null, CancellationToken.None);

        currency.Refusal.Should().BeNull();
        currency.Id.Should().Be(BuCurrencyId);
        currency.IsoCode.Should().Be("EUR");
        world.Queries.Should().NotContain(q => q.EntityName == "organization", "the base currency is read only when the business unit has none");
    }

    [Fact]
    public async Task Currency_Omitted_WhenTheBusinessUnitHasNone_FallsBackToTheOrganizationBaseCurrency()
    {
        var world = new CurrencyWorld(buCurrency: null, BaseCurrencyId, (BaseCurrencyId, "USD"));

        var currency = await world.Build().ResolveBudgetCurrencyAsync(MatterId, null, CancellationToken.None);

        currency.Refusal.Should().BeNull();
        (currency.Id, currency.IsoCode).Should().Be((BaseCurrencyId, "USD"));
    }

    [Fact]
    public async Task Currency_Omitted_WhenNoCurrencyCanBeDetermined_FailsClosed_NeverABlank()
    {
        var world = new CurrencyWorld(buCurrency: null, baseCurrency: null);

        var currency = await world.Build().ResolveBudgetCurrencyAsync(MatterId, null, CancellationToken.None);

        currency.Refusal.Should().NotBeNullOrWhiteSpace();
        currency.Id.Should().BeNull();
        currency.IsoCode.Should().BeNull();
    }

    [Fact]
    public async Task Currency_Explicit_IsUsedWhenItIsAnActiveCurrency_AndTheBusinessUnitIsNotAsked()
    {
        var chosen = Guid.Parse("cccccccc-0000-0000-0000-000000000009");
        var world = new CurrencyWorld(BuCurrencyId, BaseCurrencyId, (chosen, "GBP"));

        var currency = await world.Build().ResolveBudgetCurrencyAsync(MatterId, chosen.ToString("D"), CancellationToken.None);

        (currency.Id, currency.IsoCode, currency.Refusal).Should().Be((chosen, "GBP", null));
        world.Entities.Verify(e => e.RetrieveAsync("businessunit", It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()), Times.Never);
        var query = world.Queries.Single();
        query.Criteria.Conditions.Should().Contain(c => c.AttributeName == "statecode" && Equals(c.Values.Single(), 0), "an inactive currency is refused");
    }

    [Theory]
    [InlineData("cccccccc-0000-0000-0000-00000000dead")]  // a currency that does not exist, or is inactive: the active-only query finds nothing
    [InlineData("not-a-guid")]
    [InlineData("00000000-0000-0000-0000-000000000000")]
    public async Task Currency_Explicit_NotAnExistingActiveCurrency_IsRefused(string requested)
    {
        var world = new CurrencyWorld(BuCurrencyId, BaseCurrencyId, (BuCurrencyId, "EUR"));

        var currency = await world.Build().ResolveBudgetCurrencyAsync(MatterId, requested, CancellationToken.None);

        currency.Refusal.Should().NotBeNullOrWhiteSpace();
        currency.Id.Should().BeNull();
        currency.IsoCode.Should().BeNull();
    }

    [Fact]
    public async Task Currency_Omitted_WhenTheDefaultCurrencyIsInactive_IsRefusedWithAMessageThatDoesNotBlameAChoice_F43()
    {
        // The business unit's currency exists but is not among the active ones: the active-only query finds nothing.
        var world = new CurrencyWorld(BuCurrencyId, BaseCurrencyId);

        var defaulted = await world.Build().ResolveBudgetCurrencyAsync(MatterId, null, CancellationToken.None);
        var chosen = await world.Build().ResolveBudgetCurrencyAsync(MatterId, BuCurrencyId.ToString("D"), CancellationToken.None);

        defaulted.IsResolved.Should().BeFalse("it still fails closed");
        defaulted.Refusal.Should().Be("This matter's business-unit currency is inactive; choose a currency.");
        chosen.IsResolved.Should().BeFalse();
        chosen.Refusal.Should().Be("That is not an existing, active currency. Choose one of the listed currencies.",
            "must not fire: a currency the user chose keeps the original message");
    }

    [Fact]
    public async Task Currency_AResolvedAnswer_IsReadOncePerRequestPerMatterAndRequestedCurrency_F42()
    {
        var world = new CurrencyWorld(BuCurrencyId, BaseCurrencyId, (BuCurrencyId, "EUR"), (BaseCurrencyId, "USD"));
        var sources = world.Build();

        var first = await sources.ResolveBudgetCurrencyAsync(MatterId, null, CancellationToken.None);
        var second = await sources.ResolveBudgetCurrencyAsync(MatterId, null, CancellationToken.None);
        var third = await sources.ResolveBudgetCurrencyAsync(MatterId, "  ", CancellationToken.None);

        second.Should().BeSameAs(first);
        third.Should().BeSameAs(first, "blank is the same question as omitted");
        world.Queries.Should().ContainSingle(q => q.EntityName == "transactioncurrency", "one currency read for three asks");
        world.User.MatterGets.Should().ContainSingle("the matter is read once for three asks");
        world.Entities.Verify(e => e.RetrieveAsync("businessunit", BusinessUnitId, It.IsAny<string[]>(), It.IsAny<CancellationToken>()), Times.Once);

        // must not fire: a different requested currency is a different question, and it is read.
        var other = await sources.ResolveBudgetCurrencyAsync(MatterId, BaseCurrencyId.ToString("D"), CancellationToken.None);
        other.Id.Should().Be(BaseCurrencyId);
        world.Queries.Count(q => q.EntityName == "transactioncurrency").Should().Be(2);
    }

    [Fact]
    public async Task Currency_ARefusalIsNeverRemembered_SoALaterAskReadsAgain_F42()
    {
        var world = new CurrencyWorld(BuCurrencyId, BaseCurrencyId);
        var sources = world.Build();

        await sources.ResolveBudgetCurrencyAsync(MatterId, null, CancellationToken.None);
        await sources.ResolveBudgetCurrencyAsync(MatterId, null, CancellationToken.None);

        world.Queries.Count(q => q.EntityName == "transactioncurrency").Should().Be(2, "a failure is not cached");
    }

    [Fact]
    public async Task Currency_ACurrencyWithNoIsoCode_IsRefused_NeverABlankSprkCurrency()
    {
        var world = new CurrencyWorld(BuCurrencyId, BaseCurrencyId, (BuCurrencyId, ""));

        var currency = await world.Build().ResolveBudgetCurrencyAsync(MatterId, null, CancellationToken.None);

        currency.Refusal.Should().NotBeNullOrWhiteSpace();
        currency.IsoCode.Should().BeNull();
    }

    [Fact]
    public async Task Currency_WhenDataverseCannotBeRead_Throws_SoTheCommitAnswers503_NotAGuessedCurrency()
    {
        var entities = new Mock<IGenericEntityService>();
        entities.Setup(e => e.RetrieveAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new TimeoutException("no answer"));
        entities.Setup(e => e.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>())).ReturnsAsync(new EntityCollection()); // the Secure Record unit lookup: none here
        var user = new FakeUser { MatterResponse = MatterOwnedBy(BusinessUnitId) };

        var act = () => Build(user, entities).ResolveBudgetCurrencyAsync(MatterId, null, CancellationToken.None);

        await act.Should().ThrowAsync<TimeoutException>();
    }

    [Fact]
    public async Task Currency_Omitted_ReadsTheMattersBusinessUnitAsTheCaller_AndNeverReadsTheMatterAppOnly_D193()
    {
        var world = new CurrencyWorld(BuCurrencyId, BaseCurrencyId, (BuCurrencyId, "EUR"));

        await world.Build().ResolveBudgetCurrencyAsync(MatterId, null, CancellationToken.None);

        world.User.MatterGets.Should().ContainSingle().Which.Should().Be($"sprk_matters({MatterId:D})?$select=_owningbusinessunit_value");
        world.Entities.Verify(e => e.RetrieveAsync("sprk_matter", It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()), Times.Never);
        world.Entities.Verify(e => e.RetrieveAsync("businessunit", BusinessUnitId, It.IsAny<string[]>(), It.IsAny<CancellationToken>()), Times.Once,
            "the business unit's Default Currency is organization configuration and stays app-only");
    }

    [Theory]
    [InlineData(403, DataverseUserClientErrorCodes.AccessDenied)]
    [InlineData(404, DataverseUserClientErrorCodes.NotFound)]
    [InlineData(0, DataverseUserClientErrorCodes.UserContextRequired)] // no caller could be established: a refusal, not a fault
    public async Task Currency_Omitted_WhenTheCallerReadIsRefused_FallsBackToTheBaseCurrency_WithoutAnAppOnlyMatterRead_D193(int status, string code)
    {
        var world = new CurrencyWorld(BuCurrencyId, BaseCurrencyId, (BuCurrencyId, "EUR"), (BaseCurrencyId, "USD"));
        world.User.MatterResponse = DataverseUserResponse.Fail(status, code, "refused");

        var currency = await world.Build().ResolveBudgetCurrencyAsync(MatterId, null, CancellationToken.None);

        (currency.Id, currency.IsoCode, currency.Refusal).Should().Be((BaseCurrencyId, "USD", null));
        world.Entities.Verify(e => e.RetrieveAsync("sprk_matter", It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()), Times.Never);
        world.Entities.Verify(e => e.RetrieveAsync("businessunit", It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()), Times.Never,
            "no business unit is known, so none is asked");
    }

    [Fact]
    public async Task Currency_Omitted_WhenTheCallerReadReturnsNoBusinessUnit_FallsBackToTheBaseCurrency_D193()
    {
        var world = new CurrencyWorld(BuCurrencyId, BaseCurrencyId, (BaseCurrencyId, "USD"));
        world.User.MatterResponse = MatterOwnedBy(null);

        var currency = await world.Build().ResolveBudgetCurrencyAsync(MatterId, null, CancellationToken.None);

        (currency.Id, currency.Refusal).Should().Be((BaseCurrencyId, null));
        world.Entities.Verify(e => e.RetrieveAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Currency_Omitted_WhenTheCallerReadIsRefusedAndThereIsNoBaseCurrency_FailsClosed_D193()
    {
        var world = new CurrencyWorld(BuCurrencyId, baseCurrency: null);
        world.User.MatterResponse = DataverseUserResponse.Fail(403, DataverseUserClientErrorCodes.AccessDenied, "refused");

        var currency = await world.Build().ResolveBudgetCurrencyAsync(MatterId, null, CancellationToken.None);

        currency.IsResolved.Should().BeFalse();
        currency.Refusal.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public async Task Currency_Omitted_WhenTheCallerReadFaults_Throws_SoTheCommitAnswers503_NeverAnAppOnlyFallback_D193()
    {
        var world = new CurrencyWorld(BuCurrencyId, BaseCurrencyId, (BuCurrencyId, "EUR"), (BaseCurrencyId, "USD"));
        world.User.MatterResponse = DataverseUserResponse.Fail(503, DataverseUserClientErrorCodes.ServiceError, "down");

        var act = () => world.Build().ResolveBudgetCurrencyAsync(MatterId, null, CancellationToken.None);
        await act.Should().ThrowAsync<HttpRequestException>();

        world.User.MatterFault = new TimeoutException("no answer");
        var thrown = () => world.Build().ResolveBudgetCurrencyAsync(MatterId, null, CancellationToken.None);
        await thrown.Should().ThrowAsync<TimeoutException>();

        world.Entities.Verify(e => e.RetrieveAsync("sprk_matter", It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Theory]
    [InlineData(400, DataverseUserClientErrorCodes.BadRequest)]
    [InlineData(429, DataverseUserClientErrorCodes.RateLimited)]
    [InlineData(503, DataverseUserClientErrorCodes.ServiceError)]
    [InlineData(0, DataverseUserClientErrorCodes.OboExchangeFailed)]
    [InlineData(0, DataverseUserClientErrorCodes.OboNotConfigured)]
    public async Task Currency_Omitted_EveryCallerReadFaultThatIsNotARefusal_Throws_NeverAFallbackCurrency_D193(int status, string code)
    {
        // Review F3 (#2414): a genuine fault must answer 503, never silently prefill the base currency.
        var world = new CurrencyWorld(BuCurrencyId, BaseCurrencyId, (BuCurrencyId, "EUR"), (BaseCurrencyId, "USD"));
        world.User.MatterResponse = DataverseUserResponse.Fail(status, code, "fault");

        var act = () => world.Build().ResolveBudgetCurrencyAsync(MatterId, null, CancellationToken.None);

        await act.Should().ThrowAsync<HttpRequestException>();
        world.Entities.Verify(e => e.RetrieveAsync("sprk_matter", It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // D-198 (task 167c): a secure matter's budget currency is the customer business unit's
    // ---------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Currency_Omitted_ASecureMatter_GetsTheCustomerBusinessUnitsCurrency_NotTheBaseCurrency_D198()
    {
        var world = new CurrencyWorld(buCurrency: null, BaseCurrencyId, (CustomerCurrencyId, "EUR"), (BaseCurrencyId, "USD"))
            .WithCustomerUnit(CustomerCurrencyId, RootBuId).OwnedBySecure();

        var currency = await world.Build().ResolveBudgetCurrencyAsync(MatterId, null, CancellationToken.None);

        (currency.Id, currency.IsoCode, currency.Refusal).Should().Be((CustomerCurrencyId, "EUR", null));
        world.Queries.Should().NotContain(q => q.EntityName == "organization", "the base currency is read only when there is nothing better");
        world.Entities.Verify(e => e.RetrieveAsync("businessunit", It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()), Times.Never,
            "the Secure Record unit's own currency is never taken as the customer's");
        world.User.MatterGets.Should().ContainSingle("the owning unit is still read once, as the caller");
        world.Entities.Verify(e => e.RetrieveAsync("sprk_matter", It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Currency_Omitted_ASecureMatter_WhenTheCustomerUnitIsNotConfigured_FallsBackToTheBaseCurrency_AndWarns_D198()
    {
        var world = new CurrencyWorld(buCurrency: null, BaseCurrencyId, (BaseCurrencyId, "USD"))
            .WithCustomerUnit(CustomerCurrencyId, RootBuId).OwnedBySecure();
        world.CustomerOption = Options(null);

        var currency = await world.Build().ResolveBudgetCurrencyAsync(MatterId, null, CancellationToken.None);

        (currency.Id, currency.IsoCode, currency.Refusal).Should().Be((BaseCurrencyId, "USD", null));
        world.Log.Entries.Should().Contain(e => e.Level == LogLevel.Warning && e.Message.Contains("CustomerBusinessUnitId"));
        world.Queries.Should().NotContain(q => q.EntityName == "businessunit" && q.Criteria.Conditions.Any(c => c.AttributeName == "businessunitid"),
            "an unset customer unit is not read");
    }

    [Theory]
    [InlineData("secure")]  // the customer unit IS the Secure Record unit: its currency is never the customer's
    [InlineData("root")]    // the customer unit is the root (no parent): the root's currency is not the customer's
    public async Task Currency_Omitted_ASecureMatter_WhenTheCustomerUnitIsTheSecureUnitOrTheRoot_FallsBackToTheBaseCurrency_AndWarns_D198(string which)
    {
        var world = new CurrencyWorld(buCurrency: null, BaseCurrencyId, (CustomerCurrencyId, "EUR"), (BaseCurrencyId, "USD")).OwnedBySecure();
        if (which == "secure")
        {
            world.CustomerOption = Options(SecureBuId);
            world.WithCustomerUnit(CustomerCurrencyId, RootBuId, id: SecureBuId);
        }
        else
        {
            world.WithCustomerUnit(CustomerCurrencyId, parent: null); // has a currency, but no parent: the root
        }

        var currency = await world.Build().ResolveBudgetCurrencyAsync(MatterId, null, CancellationToken.None);

        (currency.Id, currency.IsoCode, currency.Refusal).Should().Be((BaseCurrencyId, "USD", null));
        world.Log.Entries.Should().Contain(e => e.Level == LogLevel.Warning && e.Message.Contains("CustomerBusinessUnitId"));
    }

    [Fact]
    public async Task Currency_Omitted_ANonSecureMatter_NeverReadsTheCustomerBusinessUnit_AndKeepsItsOwnUnitsCurrency_D198()
    {
        // must not fire: the customer unit is configured and has a currency, but this matter is not secure.
        var own = new CurrencyWorld(BuCurrencyId, BaseCurrencyId, (BuCurrencyId, "GBP"), (CustomerCurrencyId, "EUR"), (BaseCurrencyId, "USD"))
            .WithCustomerUnit(CustomerCurrencyId, RootBuId);
        var ownResult = await own.Build().ResolveBudgetCurrencyAsync(MatterId, null, CancellationToken.None);

        // and an ordinary unit with no currency still ends at the base currency, not the customer's.
        var none = new CurrencyWorld(buCurrency: null, BaseCurrencyId, (CustomerCurrencyId, "EUR"), (BaseCurrencyId, "USD"))
            .WithCustomerUnit(CustomerCurrencyId, RootBuId);
        var noneResult = await none.Build().ResolveBudgetCurrencyAsync(MatterId, null, CancellationToken.None);

        (ownResult.Id, ownResult.IsoCode).Should().Be((BuCurrencyId, "GBP"));
        (noneResult.Id, noneResult.IsoCode).Should().Be((BaseCurrencyId, "USD"));
        foreach (var world in new[] { own, none })
        {
            world.CustomerOption.VerifyGet(o => o.CurrentValue, Times.Never);
            world.Queries.Should().NotContain(q => q.EntityName == "businessunit" && q.Criteria.Conditions.Any(c => c.AttributeName == "businessunitid"));
        }
    }

    [Theory]
    [InlineData(2)]  // two business units carry the Secure Record name: ambiguous, so undeterminable
    [InlineData(0)]  // none does: this environment has no Secure Record unit, so no unit is it
    public async Task Currency_Omitted_WhenTheSecureUnitIsAmbiguousOrUnresolved_TheMatterIsNotSecure_D198(int named)
    {
        var world = new CurrencyWorld(buCurrency: null, BaseCurrencyId, (CustomerCurrencyId, "EUR"), (BaseCurrencyId, "USD"))
            .WithCustomerUnit(CustomerCurrencyId, RootBuId).OwnedBySecure();
        world.SecureUnits = named == 0 ? [] : [SecureBuId, Guid.Parse("bbbbbbbb-0000-0000-0000-0000000000ff")];

        var currency = await world.Build().ResolveBudgetCurrencyAsync(MatterId, null, CancellationToken.None);

        (currency.Id, currency.IsoCode).Should().Be((BaseCurrencyId, "USD"), "treated as not secure: its own unit's currency (none), then the base currency");
        world.CustomerOption.VerifyGet(o => o.CurrentValue, Times.Never);
    }

    [Theory]
    [InlineData("no-currency")]  // the customer unit exists but has no Default Currency
    [InlineData("no-row")]       // the configured id names no business unit: invalid
    public async Task Currency_Omitted_ASecureMatter_WhenTheCustomerUnitHasNoCurrencyOrDoesNotExist_FallsBackToTheBaseCurrency_D198(string which)
    {
        var world = new CurrencyWorld(buCurrency: null, BaseCurrencyId, (BaseCurrencyId, "USD")).OwnedBySecure();
        if (which == "no-currency")
            world.WithCustomerUnit(currency: null, RootBuId);

        var currency = await world.Build().ResolveBudgetCurrencyAsync(MatterId, null, CancellationToken.None);

        (currency.Id, currency.IsoCode, currency.Refusal).Should().Be((BaseCurrencyId, "USD", null));
    }

    [Fact]
    public async Task Currency_Omitted_ASecureMatter_WhenTheCustomerUnitCannotBeRead_Throws_NeverAFallbackCurrency_D198()
    {
        // The new reads keep the rule that every Dataverse fault here throws, so the commit answers 503 (a fault is not a refusal).
        var world = new CurrencyWorld(buCurrency: null, BaseCurrencyId, (BaseCurrencyId, "USD")).OwnedBySecure();
        world.Entities.Setup(e => e.RetrieveMultipleAsync(
                It.Is<QueryExpression>(q => q.EntityName == "businessunit" && q.Criteria.Conditions.Any(c => c.AttributeName == "businessunitid")),
                It.IsAny<CancellationToken>()))
            .ThrowsAsync(new TimeoutException("no answer"));

        var act = () => world.Build().ResolveBudgetCurrencyAsync(MatterId, null, CancellationToken.None);

        await act.Should().ThrowAsync<TimeoutException>();
    }

    // ---------------------------------------------------------------------------------------------------------------
    // What the plan route gets
    // ---------------------------------------------------------------------------------------------------------------

    private static ResolvedDecisionPlan PlanOf(params string[] codes) =>
        new(codes.Select(c => { DecisionActionCatalog.TryGet(c, out var d); return d; }).ToList(), [], []);

    /// <summary>#4478: a resolved internal caller, as <c>NarrowedCaller.Narrowed</c> answers for one.</summary>
    private static Lazy<Task<bool>> Internal() => new(() => Task.FromResult(false));

    /// <summary>A matter whose business unit has a currency, with every option list readable.</summary>
    private static CurrencyWorld WorldWithADefaultAndItsOptions()
    {
        var world = new CurrencyWorld(BuCurrencyId, BaseCurrencyId, (BuCurrencyId, "EUR"));
        world.User.Response = Picklist((100000000, "Fees", false));
        world.Entities.Setup(e => e.RetrieveMultipleAsync(It.Is<QueryExpression>(q => q.EntityName == "transactioncurrency" && q.Criteria.Conditions.All(c => c.AttributeName != "transactioncurrencyid")), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new EntityCollection(new List<Entity> { Currency(BuCurrencyId, "Euro", "EUR") }));
        return world;
    }

    [Fact(DisplayName = "4478: a narrowed caller has no currency default, nothing is read for one, and the options are the same")]
    public async Task ForPlan_ANarrowedCaller_HasNoCurrencyDefault_AndTheSameOptions()
    {
        var world = WorldWithADefaultAndItsOptions();
        var asked = 0;

        var facts = await Build(world.User, world.Entities).ForPlanAsync(
            Http(), PlanOf("create-budget"), MatterId, new(() => { asked++; return Task.FromResult(true); }), CancellationToken.None);

        facts.DefaultsBySource.Should().BeEmpty();
        facts.OptionsBySource.Should().HaveCount(3);
        facts.OptionsBySource[DecisionParameterSources.ActiveCurrencies].Select(o => o.Label).Should().Equal("Euro (EUR)");
        asked.Should().Be(1);
        world.User.Gets.Should().NotContain(g => g.Contains("_owningbusinessunit_value"));
        world.Entities.Verify(e => e.RetrieveAsync("businessunit", It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()), Times.Never);
        world.Entities.Verify(e => e.RetrieveMultipleAsync(It.Is<QueryExpression>(q => q.EntityName == "businessunit" || q.EntityName == "organization"), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact(DisplayName = "4478: the tenant's option cache holds the lists alone, whichever caller filled it")]
    public async Task ForPlan_TheOptionCache_IsTheSame_WhicheverCallerFilledIt()
    {
        var alone = await PlanAfterAsync();
        var after = await PlanAfterAsync(narrowedFirst: true);

        after.Facts.Should().BeEquivalentTo(alone.Facts, "a narrowed caller's plan read changes nothing for the next caller");
        after.Facts.DefaultsBySource.Should().ContainKey(DecisionParameterSources.MatterCurrencyDefault);
        after.Stored.Should().Be(alone.Stored);

        static async Task<(DecisionParameterFacts Facts, string Stored)> PlanAfterAsync(bool narrowedFirst = false)
        {
            var world = WorldWithADefaultAndItsOptions();
            var (cache, store) = Cache();
            var sources = Build(world.User, world.Entities, cache);
            if (narrowedFirst)
                await sources.ForPlanAsync(Http(), PlanOf("create-budget"), MatterId, new(() => Task.FromResult(true)), CancellationToken.None);
            var facts = await sources.ForPlanAsync(Http(), PlanOf("create-budget"), MatterId, Internal(), CancellationToken.None);
            return (facts, System.Text.Json.JsonSerializer.Serialize(store.OrderBy(kv => kv.Key, StringComparer.Ordinal)));
        }
    }

    [Fact(DisplayName = "4478: a plan with no currency default asks nothing about the caller")]
    public async Task ForPlan_WithNoCurrencyDefault_AsksNothingAboutTheCaller()
    {
        var asked = 0;

        await Build(new FakeUser(), new Mock<IGenericEntityService>()).ForPlanAsync(
            Http(), PlanOf("revise-budget", "approve-variance"), MatterId, new(() => { asked++; return Task.FromResult(true); }), CancellationToken.None);

        asked.Should().Be(0);
    }

    [Fact]
    public async Task ForPlan_CreateBudget_ResolvesBothOptionLists_AndTheCurrencyDefault()
    {
        var world = new CurrencyWorld(BuCurrencyId, null, (BuCurrencyId, "EUR"));
        var user = world.User;
        user.Response = Picklist((100000000, "Fees", false));
        world.Entities.Setup(e => e.RetrieveMultipleAsync(It.Is<QueryExpression>(q => q.EntityName == "transactioncurrency" && q.Criteria.Conditions.All(c => c.AttributeName != "transactioncurrencyid")), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new EntityCollection(new List<Entity> { Currency(BuCurrencyId, "Euro", "EUR") }));

        var facts = await Build(user, world.Entities).ForPlanAsync(Http(), PlanOf("create-budget", "approve-variance"), MatterId, Internal(), CancellationToken.None);

        facts.OptionsBySource.Keys.Should().BeEquivalentTo(
            "metadata:sprk_budget.sprk_budgetcategory", "metadata:sprk_budget.sprk_budgetperiod", DecisionParameterSources.ActiveCurrencies);
        facts.OptionsBySource[DecisionParameterSources.ActiveCurrencies].Select(o => o.Label).Should().Equal("Euro (EUR)");
        facts.DefaultsBySource.Should().Contain(DecisionParameterSources.MatterCurrencyDefault, BuCurrencyId.ToString("D"));
    }

    [Fact]
    public async Task ForPlan_AnUnreadableList_IsEmpty_AndTheDefaultIsAbsent_NeverAFailedPlan()
    {
        var entities = new Mock<IGenericEntityService>();
        entities.Setup(e => e.RetrieveAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>())).ThrowsAsync(new TimeoutException());
        entities.Setup(e => e.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>())).ThrowsAsync(new TimeoutException());

        var facts = await Build(new FakeUser(), entities).ForPlanAsync(Http(), PlanOf("create-budget"), MatterId, Internal(), CancellationToken.None);

        facts.OptionsBySource.Values.Should().OnlyContain(v => v.Count == 0);
        facts.DefaultsBySource.Should().BeEmpty();
    }

    [Fact]
    public async Task ForPlan_APlanWithNoSourcedParameters_AsksNothing_MustNotFire()
    {
        var user = new FakeUser();
        var entities = new Mock<IGenericEntityService>(MockBehavior.Strict);

        var facts = await Build(user, entities).ForPlanAsync(Http(), PlanOf("revise-budget", "approve-variance", "send-reminder"), MatterId, Internal(), CancellationToken.None);

        facts.OptionsBySource.Should().BeEmpty();
        facts.DefaultsBySource.Should().BeEmpty();
        user.Gets.Should().BeEmpty();
    }

    [Fact]
    public async Task ForPlan_WithNoMatter_HasNoCurrencyDefault()
    {
        var user = new FakeUser { Response = Picklist((0, "Annual", false)) };
        var entities = new Mock<IGenericEntityService>();
        entities.Setup(e => e.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>())).ReturnsAsync(new EntityCollection());

        var facts = await Build(user, entities).ForPlanAsync(Http(), PlanOf("create-budget"), null, Internal(), CancellationToken.None);

        facts.DefaultsBySource.Should().BeEmpty();
        entities.Verify(e => e.RetrieveAsync("sprk_matter", It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    // ---------------------------------------------------------------------------------------------------------------
    // The budget inquiry's default text (task 192, D-224)
    // ---------------------------------------------------------------------------------------------------------------

    private static readonly Guid CallerId = Guid.Parse("dddddddd-0000-0000-0000-000000000001");

    private const string InquiryMatterPath = "sprk_matters(22222222-0000-0000-0000-000000000001)?$select=sprk_mattername,sprk_matternumber";

    private const string ExpectedSubject = "Budget inquiry: MTR-00042 Acme v. Beta";

    // The owner-approved wording (D-224, 2026-11-14), written out here on purpose: the test pins the text, not the code that builds it.
    private const string ExpectedBody =
        "Hello,\n\n"
        + "We received notice of a fee or scope change on Acme v. Beta (MTR-00042). The matter's budget has not been revised to reflect it.\n\n"
        + "Please send us a revised budget estimate, or confirm that the change does not affect the current budget.\n\n"
        + "Thank you,\n"
        + "Dana Whitfield";

    private static DataverseUserResponse Row(object row) => DataverseUserResponse.Ok(200, JsonSerializer.SerializeToElement(row));

    /// <summary>A caller who can read the matter and whose own name reads back; each test then breaks one read.</summary>
    private static FakeUser InquiryUser(string? name = "Acme v. Beta", string? number = "MTR-00042", string? fullName = "Dana Whitfield") =>
        new()
        {
            MatterResponse = Row(new { sprk_mattername = name, sprk_matternumber = number }),
            WhoAmIResponse = Row(new { UserId = CallerId }),
            SystemUserResponse = Row(new { fullname = fullName }),
        };

    private static Task<DecisionParameterFacts> InquiryFactsAsync(
        FakeUser user, Guid? matterId = null, ILogger<DecisionParameterSources>? logger = null, Mock<IGenericEntityService>? entities = null) =>
        Build(user, entities ?? new Mock<IGenericEntityService>(MockBehavior.Strict), logger: logger)
            .ForPlanAsync(Http(), PlanOf("send-budget-inquiry", "approve-variance"), matterId ?? MatterId, Internal(), CancellationToken.None);

    [Fact]
    public async Task ForPlan_BudgetInquiry_ReturnsTheApprovedSubjectAndMessage_ReadAsTheCaller_D224()
    {
        var user = InquiryUser();
        var entities = new Mock<IGenericEntityService>(MockBehavior.Strict);

        var facts = await InquiryFactsAsync(user, entities: entities);

        facts.DefaultsBySource[DecisionParameterSources.BudgetInquirySubjectDefault].Should().Be(ExpectedSubject);
        facts.DefaultsBySource[DecisionParameterSources.BudgetInquiryBodyDefault].Should().Be(ExpectedBody);
        facts.OptionsBySource.Should().BeEmpty();
        // As the caller only: the matter, who they are, their own name. Never an app-only read (the strict mock throws on any call).
        user.Gets.Should().Equal(InquiryMatterPath, "WhoAmI()", $"systemusers({CallerId:D})?$select=fullname");
        entities.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task ForPlan_BudgetInquiry_TheMessageIsPlainTextWithLineBreaks_AndNoMarkup_D224()
    {
        var facts = await InquiryFactsAsync(InquiryUser());

        var body = facts.DefaultsBySource[DecisionParameterSources.BudgetInquiryBodyDefault];

        body.Split('\n').Should().HaveCount(8);
        body.Should().NotContain("\r").And.NotContain("<");
        body.Should().EndWith("Thank you,\nDana Whitfield");
    }

    [Fact]
    public async Task ForPlan_BudgetInquiry_WhenTheCallersNameCannotBeRead_EndsThankYouWithNoNameLine_AndKeepsTheSubject_D224()
    {
        // Every way the name read can go wrong: refused, not found, an empty name, WhoAmI refused, a thrown fault.
        var broken = new Action<FakeUser>[]
        {
            u => u.SystemUserResponse = DataverseUserResponse.Fail(403, DataverseUserClientErrorCodes.AccessDenied, "no read on systemuser"),
            u => u.SystemUserResponse = DataverseUserResponse.Fail(404, DataverseUserClientErrorCodes.NotFound, "none"),
            u => u.SystemUserResponse = Row(new { fullname = "   " }),
            u => u.SystemUserResponse = Row(new { fullname = (string?)null }),
            u => u.WhoAmIResponse = DataverseUserResponse.Fail(403, DataverseUserClientErrorCodes.AccessDenied, "no identity"),
            u => u.WhoAmIResponse = Row(new { UserId = Guid.Empty }),
            u => u.WhoAmIFault = new TimeoutException("no answer"),
            u => u.SystemUserFault = new HttpRequestException("503"),
        };
        foreach (var breakIt in broken)
        {
            var user = InquiryUser();
            breakIt(user);

            var facts = await InquiryFactsAsync(user);

            facts.DefaultsBySource[DecisionParameterSources.BudgetInquirySubjectDefault].Should().Be(ExpectedSubject);
            var body = facts.DefaultsBySource[DecisionParameterSources.BudgetInquiryBodyDefault];
            body.Should().Be(ExpectedBody[..ExpectedBody.LastIndexOf("\nDana Whitfield", StringComparison.Ordinal)]);
            body.Should().EndWith("Thank you,", "no name line, and nothing after the comma");
        }
    }

    [Fact]
    public async Task ForPlan_BudgetInquiry_WhenTheMatterCannotBeRead_HasNoDefault_AndTheReadStillSucceeds_D224()
    {
        // Denied, not found, a service error and a thrown transport fault: the plan read still answers, with nothing to prefill.
        var broken = new Action<FakeUser>[]
        {
            u => u.MatterResponse = DataverseUserResponse.Fail(403, DataverseUserClientErrorCodes.AccessDenied, "no read"),
            u => u.MatterResponse = DataverseUserResponse.Fail(404, DataverseUserClientErrorCodes.NotFound, "not visible"),
            u => u.MatterResponse = DataverseUserResponse.Fail(503, DataverseUserClientErrorCodes.ServiceError, "down"),
            u => u.MatterFault = new TimeoutException("no answer"),
            u => u.MatterResponse = Row(new { sprk_mattername = (string?)null, sprk_matternumber = (string?)"  " }),
        };
        foreach (var breakIt in broken)
        {
            var user = InquiryUser();
            breakIt(user);

            var facts = await InquiryFactsAsync(user);

            facts.DefaultsBySource.Should().BeEmpty();
            user.Gets.Should().NotContain("WhoAmI()", "the caller's name is not read for a text that cannot be built");
        }
    }

    [Fact]
    public async Task ForPlan_BudgetInquiry_LogsAWarning_NeverTheMatterOrPersonName_D224()
    {
        var logger = new CapturingLogger();
        var nameless = InquiryUser();
        nameless.SystemUserResponse = DataverseUserResponse.Fail(403, DataverseUserClientErrorCodes.AccessDenied, "no read on systemuser");
        var denied = InquiryUser();
        denied.MatterResponse = DataverseUserResponse.Fail(403, DataverseUserClientErrorCodes.AccessDenied, "no read");

        await InquiryFactsAsync(nameless, logger: logger);
        await InquiryFactsAsync(denied, logger: logger);
        await InquiryFactsAsync(InquiryUser(), logger: logger);

        logger.Entries.Should().Contain(e => e.Level == LogLevel.Warning, "a read that failed is a Warning");
        logger.Entries.Should().OnlyContain(e => e.Level == LogLevel.Warning, "nothing else is logged above Warning for a default that could not be built");
        logger.Entries.Select(e => e.Message).Should().NotContain(m => m.Contains("Acme") || m.Contains("MTR-00042") || m.Contains("Dana"));
    }

    [Fact]
    public async Task ForPlan_BudgetInquiry_ForACoreThatIsNotAMatter_HasNoDefault_AndReadsNothing_D224()
    {
        var user = InquiryUser();

        var facts = await Build(user, new Mock<IGenericEntityService>(MockBehavior.Strict))
            .ForPlanAsync(Http(), PlanOf("send-budget-inquiry"), matterId: null, Internal(), CancellationToken.None);

        facts.DefaultsBySource.Should().BeEmpty();
        user.Gets.Should().BeEmpty();
    }

    [Fact]
    public async Task ForPlan_AReminderPlan_GetsNoSubjectOrMessageDefault_AndReadsNothing_MustNotFire_D224()
    {
        var user = InquiryUser();

        var facts = await Build(user, new Mock<IGenericEntityService>(MockBehavior.Strict))
            .ForPlanAsync(Http(), PlanOf("send-reminder"), MatterId, Internal(), CancellationToken.None);

        facts.DefaultsBySource.Should().BeEmpty();
        user.Gets.Should().BeEmpty();
    }

    [Theory]
    [InlineData("Acme v. Beta", null, "Budget inquiry: Acme v. Beta", "on Acme v. Beta.")]
    [InlineData(null, "MTR-00042", "Budget inquiry: MTR-00042", "on MTR-00042.")]
    [InlineData("  Acme\r\n v.   Beta ", " MTR-00042 ", ExpectedSubject, "on Acme v. Beta (MTR-00042).")]
    public async Task ForPlan_BudgetInquiry_AMatterWithOnlyOneOfNameOrNumber_ShowsThatOne_AndABreakInANameNeverBreaksALine_D224(
        string? name, string? number, string subject, string matterPhrase)
    {
        var facts = await InquiryFactsAsync(InquiryUser(name, number));

        facts.DefaultsBySource[DecisionParameterSources.BudgetInquirySubjectDefault].Should().Be(subject);
        facts.DefaultsBySource[DecisionParameterSources.BudgetInquiryBodyDefault].Should().Contain(matterPhrase);
        facts.DefaultsBySource[DecisionParameterSources.BudgetInquiryBodyDefault].Split('\n').Should().HaveCount(8);
    }
}
