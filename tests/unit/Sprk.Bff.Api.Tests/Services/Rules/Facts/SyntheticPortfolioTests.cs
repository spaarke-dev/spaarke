using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Sprk.Bff.Api.Infrastructure.DI;
using Microsoft.Extensions.Logging.Abstractions;
using Spaarke.Rules.Evaluation.Cycles;
using Sprk.Bff.Api.Services.Rules.Facts;
using Sprk.Bff.Api.Tests.Shared.RulesFacts;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Rules.Facts;

/// <summary>
/// spaarke-rules-engine-r1, DEV vertical slice before IP task 061: the synthetic IP portfolio and its gate. The selector serves synthetic
/// facts only when <c>Rules:Facts:SyntheticPortfolio:Enabled</c> is true AND this BFF's own Dataverse URL is on the allowlist; every other
/// combination leaves the fact source exactly as it was (fixture in Development/Testing, refused elsewhere).
/// </summary>
public class SyntheticPortfolioTests
{
    private const string Dev = "https://spaarkedev1.crm.dynamics.com";
    private const string Customer = "https://contoso-prod.crm.dynamics.com";

    /// <summary>The synthetic rights (content/docketing/synthetic/dev-portfolio), by name.</summary>
    public static readonly IReadOnlyDictionary<string, Guid> Rights = new Dictionary<string, Guid>
    {
        ["SYNTHETIC-US-PAT-0001"] = Guid.Parse("5e7e71c0-0000-4000-8000-000000000101"),
        ["SYNTHETIC-US-TM-0001"] = Guid.Parse("5e7e71c0-0000-4000-8000-000000000102"),
        ["SYNTHETIC-EP-PAT-0001"] = Guid.Parse("5e7e71c0-0000-4000-8000-000000000103"),
    };

    internal static SyntheticPortfolio Portfolio(bool enabled, string? serviceUrl, params string[] allowed) =>
        new(new SyntheticPortfolioOptions { Enabled = enabled, AllowedEnvironmentUrls = [.. allowed] }, serviceUrl, null, SyntheticPortfolio.EmbeddedDocuments);

    internal static FactResolverSelector Selector(SyntheticPortfolio portfolio, string environment = "Production") =>
        new(
            RulesFactTestSupport.Options(ipAdapterEnabled: false),
            new IpFactResolver(new FakeIpFactSource(), NullLogger<IpFactResolver>.Instance),
            RulesFactTestSupport.FixtureReader(environment: environment),
            portfolio);

    // ----- the three cases the brief names -----

    [Fact]
    public async Task Enabled_with_this_BFFs_Dataverse_URL_on_the_allowlist_serves_synthetic_facts_in_Production()
    {
        var selector = Selector(Portfolio(enabled: true, Dev, Dev));

        selector.Source.Should().Be(FactSource.Synthetic);
        var result = await selector.ResolveAsync(RulesFactTestSupport.Request(Rights["SYNTHETIC-US-PAT-0001"], FactCaller.ForBackgroundRun()));
        result.Status.Should().Be(FactResolutionStatus.Resolved);
        result.Snapshot!.Source.Should().Be(FactSource.Synthetic);
    }

    [Theory]
    [InlineData("Production")]
    [InlineData("Staging")]
    public void Enabled_with_this_BFFs_Dataverse_URL_NOT_on_the_allowlist_is_refused_and_fails_closed(string environment)
    {
        var portfolio = Portfolio(enabled: true, Customer, Dev);

        portfolio.Decision.Should().Be(SyntheticPortfolioDecision.EnvironmentNotAllowed);
        var act = () => Selector(portfolio, environment);
        act.Should().Throw<InvalidOperationException>("outside Development/Testing the selector refuses to be built, exactly as before")
            .Which.Message.Should().Contain("rules.facts.fixtureOutsideTest");
    }

    [Fact]
    public void Enabled_with_this_BFFs_Dataverse_URL_NOT_on_the_allowlist_keeps_the_fixture_reader_in_Testing()
    {
        Selector(Portfolio(enabled: true, Customer, Dev), FixtureFactResolver.TestingEnvironment).Source.Should().Be(FactSource.Fixture);
    }

    [Fact]
    public void Disabled_serves_no_synthetic_facts_even_with_the_URL_on_the_allowlist()
    {
        var portfolio = Portfolio(enabled: false, Dev, Dev);

        portfolio.Decision.Should().Be(SyntheticPortfolioDecision.Disabled);
        portfolio.IsServed.Should().BeFalse();
        ((Action)(() => Selector(portfolio))).Should().Throw<InvalidOperationException>();
        Selector(portfolio, FixtureFactResolver.TestingEnvironment).Source.Should().Be(FactSource.Fixture);
    }

    // ----- the gate, case by case (pure) -----

    [Fact(DisplayName = "405n: each synthetic document has every fact the renewal inputs fingerprint counts, so a renewal plan made from it can be recorded")]
    public async Task Every_document_gives_a_renewal_fingerprint()
    {
        foreach (var (name, right) in Rights)
        {
            var read = await Selector(Portfolio(enabled: true, Dev, Dev)).ResolveAsync(RulesFactTestSupport.Request(right, FactCaller.ForBackgroundRun()));
            var fingerprint = RenewalInputsFingerprint.Compute(new RenewalFingerprintInput
            {
                Slot = "ANY",
                ReleaseContentHash = "sha256:" + new string('1', 64),
                Period = 1,
                Facts = read.Snapshot!.Facts,
                RecordedDate = null,
                PeriodOutcome = RenewalPeriodOutcome.NoOutcome,
                History = RenewalHistory.Of([]),
                ParentHistoryUnreadable = false,
            });
            (fingerprint.Value is not null, fingerprint.NotReadable).Should().Be((true, (string?)null), name);
        }
    }

    [Theory]
    [InlineData(Dev, Dev)]
    [InlineData(Dev + "/", Dev)]
    [InlineData("HTTPS://SPAARKEDEV1.CRM.DYNAMICS.COM", Dev)]
    [InlineData("https://spaarkedev1.api.crm.dynamics.com", Dev)]
    public void Decide_serves_when_the_service_URL_names_a_listed_environment(string serviceUrl, string allowed)
    {
        SyntheticPortfolio.Decide(new SyntheticPortfolioOptions { Enabled = true, AllowedEnvironmentUrls = [allowed] }, serviceUrl, null)
            .Should().Be(SyntheticPortfolioDecision.Served);
    }

    [Theory]
    [InlineData(Customer)]
    [InlineData("https://spaarkedev1.crm.dynamics.com.evil.example")]
    [InlineData("https://spaarkedev10.crm.dynamics.com")]
    [InlineData("https://spaarkedev1.crm4.dynamics.com")]
    [InlineData("https://spaarkedev1.crm.dynamics.com:8443")]
    [InlineData("not a url")]
    [InlineData("")]
    [InlineData(null)]
    public void Decide_refuses_a_service_URL_that_is_not_a_listed_environment(string? serviceUrl)
    {
        SyntheticPortfolio.Decide(new SyntheticPortfolioOptions { Enabled = true, AllowedEnvironmentUrls = [Dev] }, serviceUrl, null)
            .Should().Be(SyntheticPortfolioDecision.EnvironmentNotAllowed);
    }

    [Fact]
    public void Decide_refuses_when_the_allowlist_is_a_bare_domain_or_empty()
    {
        SyntheticPortfolio.Decide(new SyntheticPortfolioOptions { Enabled = true, AllowedEnvironmentUrls = ["https://crm.dynamics.com"] }, Dev, null)
            .Should().Be(SyntheticPortfolioDecision.EnvironmentNotAllowed, "the list names environments, never a domain or a prefix");
        SyntheticPortfolio.Decide(new SyntheticPortfolioOptions { Enabled = true, AllowedEnvironmentUrls = [] }, Dev, null)
            .Should().Be(SyntheticPortfolioDecision.NoAllowlist);
        SyntheticPortfolio.Decide(new SyntheticPortfolioOptions { Enabled = true, AllowedEnvironmentUrls = ["", "  "] }, Dev, null)
            .Should().Be(SyntheticPortfolioDecision.NoAllowlist);
        SyntheticPortfolio.Decide(null, Dev, null).Should().Be(SyntheticPortfolioDecision.Disabled);
    }

    [Fact]
    public void Decide_refuses_when_the_Dataverse_options_URL_is_set_and_not_listed()
    {
        var options = new SyntheticPortfolioOptions { Enabled = true, AllowedEnvironmentUrls = [Dev] };

        SyntheticPortfolio.Decide(options, Dev, Customer).Should().Be(SyntheticPortfolioDecision.EnvironmentNotAllowed);
        SyntheticPortfolio.Decide(options, Dev, Dev + "/").Should().Be(SyntheticPortfolioDecision.Served);
        SyntheticPortfolio.Decide(options, Dev, "  ").Should().Be(SyntheticPortfolioDecision.Served, "an unset options URL is not checked");
    }

    // ----- the configuration wiring (the real keys the container reads) -----

    [Theory]
    [InlineData("true", Dev, Dev, true)]
    [InlineData("true", Customer, Dev, false)]
    [InlineData("false", Dev, Dev, false)]
    [InlineData(null, Dev, Dev, false)]
    public void Built_from_configuration_serves_only_with_the_switch_and_the_own_service_URL_listed(
        string? enabled, string serviceUrl, string allowed, bool served)
    {
        var values = new Dictionary<string, string?>
        {
            ["Rules:Facts:SyntheticPortfolio:AllowedEnvironmentUrls:0"] = allowed,
            ["Dataverse:ServiceUrl"] = serviceUrl,
        };
        if (enabled is not null)
        {
            values["Rules:Facts:SyntheticPortfolio:Enabled"] = enabled;
        }

        var configuration = new ConfigurationBuilder().AddInMemoryCollection(values).Build();
        var options = new FactResolverOptions();
        configuration.GetSection(FactResolverOptions.SectionName).Bind(options);

        var portfolio = new SyntheticPortfolio(Microsoft.Extensions.Options.Options.Create(options), configuration);

        portfolio.IsServed.Should().Be(served);
        portfolio.Reader.ServesThisEnvironment.Should().Be(served);
    }

    // ----- the container (RulesModule.Evaluation.cs), App Service key form -----

    [Theory]
    [InlineData("true", Dev, Dev, "Production", true)]
    [InlineData("true", Customer, Dev, "Production", false)]
    [InlineData("false", Dev, Dev, "Production", false)]
    [InlineData("true", Customer, Dev, "Testing", false)]
    public void The_container_serves_synthetic_facts_only_with_the_switch_and_the_own_service_URL_listed(
        string enabled, string serviceUrl, string allowed, string environment, bool synthetic)
    {
        // The App Service form (double underscores), read through the environment-variable provider as the deployed BFF reads it.
        var prefix = "SPRK_SYNTH_TEST_" + Guid.NewGuid().ToString("N") + "_";
        var variables = new Dictionary<string, string>
        {
            [prefix + "Rules__Facts__SyntheticPortfolio__Enabled"] = enabled,
            [prefix + "Rules__Facts__SyntheticPortfolio__AllowedEnvironmentUrls__0"] = allowed,
            [prefix + "Dataverse__ServiceUrl"] = serviceUrl,
            [prefix + "Rules__Facts__FixtureDirectory"] = RulesFactTestSupport.FixtureDirectory,
        };
        foreach (var (key, value) in variables)
        {
            System.Environment.SetEnvironmentVariable(key, value);
        }

        try
        {
            var configuration = new ConfigurationBuilder().AddEnvironmentVariables(prefix).Build();
            var services = new ServiceCollection()
                .AddLogging()
                .AddSingleton<IConfiguration>(configuration)
                .AddSingleton<Microsoft.Extensions.Hosting.IHostEnvironment>(RulesFactTestSupport.Environment(environment));
            services.AddRulesModule();
            using var provider = services.BuildServiceProvider();
            using var scope = provider.CreateScope();

            if (!synthetic && environment == "Production")
            {
                var act = () => scope.ServiceProvider.GetRequiredService<IFactResolver>();
                act.Should().Throw<InvalidOperationException>("refused: the selector cannot be built in Production, as before");
                return;
            }

            var selector = scope.ServiceProvider.GetRequiredService<IFactResolver>().Should().BeOfType<FactResolverSelector>().Subject;
            selector.Source.Should().Be(synthetic ? FactSource.Synthetic : FactSource.Fixture);
        }
        finally
        {
            foreach (var key in variables.Keys)
            {
                System.Environment.SetEnvironmentVariable(key, null);
            }
        }
    }

    // ----- the reader over the embedded portfolio -----

    [Fact]
    public async Task The_embedded_portfolio_holds_the_three_synthetic_rights_and_each_resolves()
    {
        var documents = SyntheticPortfolio.EmbeddedDocuments().ToList();
        documents.Select(d => d.Name).Should().BeEquivalentTo(Rights.Keys.Select(name => name + ".json"));

        var portfolio = Portfolio(enabled: true, Dev, Dev);
        portfolio.Reader.RightCount.Should().Be(3);
        foreach (var (name, rightId) in Rights)
        {
            var result = await portfolio.Reader.ResolveAsync(RulesFactTestSupport.Request(rightId, FactCaller.ForBackgroundRun()));
            result.Snapshot.Should().NotBeNull(name);
            result.Snapshot!.Source.Should().Be(FactSource.Synthetic);
            result.Snapshot.Facts.TryGet("asset.numbers.applicationNormalised", out var number).Should().BeTrue();
            number.Text.Should().Be(name, "every name in the portfolio is plainly synthetic");
        }
    }

    [Fact]
    public void Synthetic_right_ids_never_collide_with_the_golden_fixtures()
    {
        var golden = RulesFactTestSupport.FixtureNames().Select(RulesFactTestSupport.RightIdOf).ToHashSet();
        Rights.Values.Should().NotIntersectWith(golden);
    }

    [Fact]
    public async Task The_synthetic_reader_refuses_every_read_when_the_gate_does_not_hold()
    {
        var reader = Portfolio(enabled: true, Customer, Dev).Reader;

        var act = () => reader.ResolveAsync(RulesFactTestSupport.Request(Rights["SYNTHETIC-US-PAT-0001"]));

        (await act.Should().ThrowAsync<InvalidOperationException>()).Which.Message.Should().Contain("rules.facts.syntheticRefused");
    }

    [Fact]
    public async Task A_portfolio_document_not_marked_synthetic_fails_the_first_read()
    {
        var unmarked = SyntheticPortfolio.EmbeddedDocuments()
            .Select(d => (d.Name, Json: Unmark(d.Json)))
            .ToList();
        var portfolio = new SyntheticPortfolio(
            new SyntheticPortfolioOptions { Enabled = true, AllowedEnvironmentUrls = [Dev] }, Dev, null, () => unmarked);

        var act = () => portfolio.Reader.ResolveAsync(RulesFactTestSupport.Request(Rights["SYNTHETIC-US-PAT-0001"]));

        (await act.Should().ThrowAsync<InvalidOperationException>()).Which.Message.Should().Contain("_fixture.synthetic");
    }

    [Fact]
    public async Task A_portfolio_with_no_documents_fails_the_first_read()
    {
        var portfolio = new SyntheticPortfolio(
            new SyntheticPortfolioOptions { Enabled = true, AllowedEnvironmentUrls = [Dev] }, Dev, null, () => []);

        var act = () => portfolio.Reader.ResolveAsync(RulesFactTestSupport.Request(Rights["SYNTHETIC-US-PAT-0001"]));

        (await act.Should().ThrowAsync<InvalidOperationException>()).Which.Message.Should().Contain("holds no documents");
    }

    [Fact]
    public void The_IP_adapter_flag_wins_over_the_synthetic_portfolio()
    {
        var selector = new FactResolverSelector(
            RulesFactTestSupport.Options(ipAdapterEnabled: true),
            new IpFactResolver(new FakeIpFactSource(), NullLogger<IpFactResolver>.Instance),
            RulesFactTestSupport.FixtureReader(environment: "Production"),
            Portfolio(enabled: true, Dev, Dev));

        selector.Source.Should().Be(FactSource.Ip);
    }

    private static string Unmark(string json)
    {
        var node = System.Text.Json.Nodes.JsonNode.Parse(json)!;
        node["_fixture"]!["synthetic"] = false;
        return node.ToJsonString(new JsonSerializerOptions());
    }
}
