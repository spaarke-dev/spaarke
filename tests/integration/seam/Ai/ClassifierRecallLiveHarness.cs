using System.Collections.Concurrent;
using System.Reflection;
using System.Text.Json;
using Azure.Core;
using Azure.Identity;
using FluentAssertions;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Configuration;
using Sprk.Bff.Api.Models.Ai.Communication;
using Sprk.Bff.Api.Services.Ai;
using Sprk.Bff.Api.Services.Ai.LinearConsumers;
using Sprk.Bff.Api.Services.Ai.PublicContracts;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Communication.Engine;
using Sprk.Bff.Api.Services.Communication.Engine.Rungs;
using Sprk.Bff.Api.Services.Communication.Models;
using Xunit;
using Xunit.Abstractions;

namespace Sprk.Bff.Api.Tests.Seam.Ai;

/// <summary>
/// spaarke-ontology-platform-r1 task 074 (D-10 / D-64 / D-116): measures TRIAGE-EMAIL recall on the gated
/// categories against the labelled fixture <c>tests/fixtures/ontology-classifier-recall/labelled-set.json</c>,
/// through the REAL production chain, against live spaarkedev1 rows and the live model.
/// </summary>
/// <remarks>
/// <para>
/// <b>What is real.</b> Every class on the email-triage path is the production class, registered the way the
/// BFF modules register it: rung 5 (<see cref="AiClassificationRung"/> → <see cref="CommunicationClassificationAi"/>),
/// the association mapper that writes the provenance (<see cref="AssociationStatusMapper"/>), the provenance
/// JSON round trip and <see cref="PersistedClassificationSignalReader"/> (what enrichment reads back), then
/// <see cref="CommunicationTriageAi"/> → <see cref="ActionResolver"/> (live <c>sprk_playbookconsumer</c> routing)
/// → <see cref="ActionRunner"/> with the live <c>$choices</c> enum and task-072 guidance
/// (<see cref="LookupChoicesResolver"/>, enabled rows only). Nothing on that path is faked.
/// </para>
/// <para>
/// <b>What differs from a deployed capture</b> (all deliberate, D-64 decision 5): no <c>MatterId</c>, so no RAG
/// grounding; no Dataverse writes; the credential is the operator's <see cref="AzureCliCredential"/> instead of
/// the App Service managed identity (ADR-028 exception E-2: the OpenAI account accepts user tokens); and only
/// rung 5 runs, because the deterministic rungs need real matter/thread context the synthetic items do not have.
/// </para>
/// <para>
/// <b>Cost.</b> Two model calls per item (rung-5 classify + TRIAGE-EMAIL), plus any SDK retries. Opt-in only:
/// unless <see cref="RunEnvVar"/> is <c>1</c> nothing touches the network, so a pass in CI means "skipped".
/// The test fails when the RUN is invalid (a <c>$choices</c> resolution failure, a triage that failed rather than
/// classified, a missing tie-breaker in the live guidance). It does NOT assert the recall floor: the gate is a
/// project decision recorded in <c>notes/classifier-recall-measurement.md</c>, not a CI assertion.
/// </para>
/// <para>
/// <b>Optional inputs</b> (none set = the standard run). <see cref="OverlayEnvVar"/>: JSON
/// <c>{ "rows": [ { "sprk_name", "sprk_classifierguidance" } ] }</c> of PROPOSED <c>sprk_triagecategory</c> rows, added to
/// what the live lookups return (<see cref="TaxonomyOverlayResolver"/>) so a row can be measured before anyone writes it.
/// <see cref="FixturesEnvVar"/>: semicolon-separated extra fixtures appended to the standard set and scored apart from it.
/// <see cref="ParallelEnvVar"/>: items run at once (1 to 8, default 1). Relative paths are from the repo root.
/// </para>
/// </remarks>
[Trait("Category", "Live")]
public sealed class ClassifierRecallLiveHarness
{
    public const string RunEnvVar = "ONTOLOGY_RECALL_LIVE_RUN";
    public const string DataverseUrlEnvVar = "ONTOLOGY_RECALL_DATAVERSE_URL";
    public const string OpenAiEndpointEnvVar = "ONTOLOGY_RECALL_OPENAI_ENDPOINT";
    public const string TenantIdEnvVar = "ONTOLOGY_RECALL_TENANT_ID";
    public const string OutputEnvVar = "ONTOLOGY_RECALL_OUT";
    public const string OverlayEnvVar = "ONTOLOGY_RECALL_OVERLAY";
    public const string FixturesEnvVar = "ONTOLOGY_RECALL_FIXTURES";
    public const string ParallelEnvVar = "ONTOLOGY_RECALL_PARALLEL";

    private const int MaxParallel = 8;

    private static readonly JsonSerializerOptions ProvenanceJsonOptions = new()
    {
        // Same options IncomingAssociationResolver serializes sprk_associationprovenance with.
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false,
    };

    private readonly ITestOutputHelper _output;

    public ClassifierRecallLiveHarness(ITestOutputHelper output) => _output = output;

    [Fact]
    public async Task MeasureRecall_OnTheLabelledSet_ThroughTheRealTriagePath()
    {
        if (Environment.GetEnvironmentVariable(RunEnvVar) != "1") return;

        var dataverseUrl = Required(DataverseUrlEnvVar);
        var openAiEndpoint = Required(OpenAiEndpointEnvVar);
        var tenantId = Required(TenantIdEnvVar);
        var outPath = Required(OutputEnvVar);

        // All three optional inputs are read and checked before anything touches the network.
        var set = RecallFixture.Load(Environment.GetEnvironmentVariable(FixturesEnvVar));
        var overlay = TaxonomyOverlayResolver.LoadRows(Environment.GetEnvironmentVariable(OverlayEnvVar));
        var parallel = ParseParallel(Environment.GetEnvironmentVariable(ParallelEnvVar));
        var logs = new CapturingLoggerProvider();
        await using var root = BuildServices(dataverseUrl, openAiEndpoint, tenantId, logs, overlay);

        // Pre-flight (no model cost): the live taxonomy and guidance the run will see. The enum must hold every
        // label in the key, and the guidance must carry the Fee/Scope tie-breakers (task 072).
        await using (var preScope = root.CreateAsyncScope())
        {
            var action = await preScope.ServiceProvider.GetRequiredService<IActionResolver>()
                .ResolveAsync(ConsumerTypes.EmailTriage, CancellationToken.None);
            // Resolve the whole per-item graph BEFORE the first model call, so a wiring error costs nothing.
            preScope.ServiceProvider.GetRequiredService<ICommunicationTriageAi>();
            preScope.ServiceProvider.GetRequiredService<ICommunicationClassificationAi>();
            root.GetRequiredService<AiClassificationRung>();
            root.GetRequiredService<AssociationStatusMapper>();
            var choices = await preScope.ServiceProvider.GetRequiredService<LookupChoicesResolver>()
                .ResolveFromJpsAsync(action.SystemPrompt, CancellationToken.None);
            const string choicesRef = "lookup:sprk_triagecategory.sprk_name";
            if (overlay.Count > 0)
            {
                // LookupChoicesResolver swallows read exceptions, so ask the overlaid resolver directly: an overlay name
                // that is already live fails here with its own message.
                var offered = await preScope.ServiceProvider.GetRequiredService<IScopeResolverService>().QueryLookupValuesAsync(
                    TaxonomyOverlayResolver.EntitySet, TaxonomyOverlayResolver.NameField,
                    LookupChoicesResolver.AdditionalFilterFor("sprk_triagecategory"), CancellationToken.None);
                offered.Should().Contain(overlay.Select(r => r.Name), "the overlay rows must reach the classifier");
            }

            choices.Should().ContainKey(choicesRef);
            // An extra fixture may carry a proposed category; without its overlay row those items simply count as missed.
            choices[choicesRef].Should().Contain(RecallFixture.Load().Items.Select(i => i.Label).Distinct(),
                "every label of the standard set must be a live, enabled category the classifier can emit");
            var guidance = choices[LookupChoicesResolver.GuidanceKey(choicesRef)];
            guidance.Should().Contain(l => l.StartsWith("Fee / rate change — ", StringComparison.Ordinal) && l.Contains("Scope / budget change"));
            guidance.Should().Contain(l => l.StartsWith("Scope / budget change — ", StringComparison.Ordinal) && l.Contains("Fee / rate change"));
            _output.WriteLine($"Action {action.Id} ({action.Name}) modelTier={action.ModelTier} temp={action.Temperature}; enum={choices[choicesRef].Length} categories");
        }

        var rung = root.GetRequiredService<AiClassificationRung>();
        var mapper = root.GetRequiredService<AssociationStatusMapper>();
        var results = await RunInOrderAsync(set.Items, parallel, async item =>
        {
            var message = new NormalizedMessage
            {
                Direction = CommunicationDirection.Incoming,
                From = item.From,
                Subject = item.Subject,
                BodyText = item.Body,
            };

            // Rung 5 → provenance → JSON → read back: the exact hand-off enrichment depends on.
            var matches = await rung.EvaluateAsync(message, new AssociationContext(), CancellationToken.None);
            var decision = mapper.Decide(matches, CommunicationDirection.Incoming, tenantKey: null);
            var provenanceJson = JsonSerializer.Serialize(decision.Provenance, ProvenanceJsonOptions);
            var classification = PersistedClassificationSignalReader.TryReadFromProvenanceJson(provenanceJson);

            CommunicationTriageResult? triage = null;
            if (classification is not null)
            {
                await using var scope = root.CreateAsyncScope();
                triage = await scope.ServiceProvider.GetRequiredService<ICommunicationTriageAi>().TriageAsync(
                    new CommunicationTriageRequest
                    {
                        Classification = classification,
                        Subject = message.Subject ?? string.Empty,
                        BodyText = message.BodyText ?? string.Empty,
                        MatterId = null,
                        TenantId = tenantId,
                    },
                    CancellationToken.None);
            }

            _output.WriteLine($"{item.Id} label={item.Label} rung5={classification?.Category ?? "(none)"} predicted={triage?.Category ?? "(none)"}");
            return new RecallItemResult(
                item.Id, item.Label, item.LabelSource,
                Rung5Category: classification?.Category,
                Rung5TriageCategory: classification?.TriageCategory,
                SignalPresent: classification is not null,
                Predicted: triage?.Category,
                Priority: triage?.Priority,
                ReviewOutcome: triage?.ReviewOutcome,
                Summary: triage?.Summary);
        });

        // The standard set comes first, so its gate figures stay comparable between runs whatever extra sets are added.
        var (standard, extra) = SplitStandard(results, RecallFixture.Load().Items.Count);
        var metrics = RecallScorer.Score(standard, RecallFixture.GatedCategories);
        var warnings = logs.Entries.Where(e => e.Level >= LogLevel.Warning).ToList();
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outPath))!);
        await File.WriteAllTextAsync(outPath, JsonSerializer.Serialize(new
        {
            runAtUtc = DateTimeOffset.UtcNow,
            fixture = RecallFixture.RelativePath,
            fixtures = set.Sources,
            overlayRows = overlay.Select(r => r.Name),
            parallel,
            dataverseUrl,
            modelCallsExpected = results.Length + results.Count(r => r.SignalPresent),
            warnings = warnings.Select(w => new { w.Category, level = w.Level.ToString(), w.Message, w.ExceptionType }),
            linearRuns = logs.Entries.Where(e => e.Category.EndsWith(nameof(ActionRunner), StringComparison.Ordinal)
                                                  && e.Message.StartsWith("Linear run:", StringComparison.Ordinal))
                                     .Select(e => e.Message).Distinct().Take(3),
            metrics,
            categories = RecallScorer.ByCategory(standard),
            extraMetrics = extra.Count == 0 ? null : RecallScorer.Score(extra, RecallFixture.GatedCategories),
            extraCategories = extra.Count == 0 ? null : RecallScorer.ByCategory(extra),
            items = results,
        }, new JsonSerializerOptions { WriteIndented = true }));

        _output.WriteLine(JsonSerializer.Serialize(metrics, new JsonSerializerOptions { WriteIndented = true }));

        // Run validity, not the gate: a run with degraded plumbing measures the plumbing, not the classifier.
        RecallRunValidity.Problems(logs.Entries, results)
            .Should().BeEmpty("a run with any Warning-or-higher log entry, or a signal without a rung-5 triage category, did not measure the production path");
    }

    [Fact]
    public void Scorer_ComputesStrictAndPredicateRecallAndPrecision()
    {
        // Hand-computed: Fee 2 (1 caught as Fee, 1 caught as Scope); Scope 2 (1 caught, 1 missed as Invoice);
        // negatives 2 (1 correct, 1 false positive as Fee).
        var rows = new[]
        {
            Row("a", "Fee / rate change", "Fee / rate change"),
            Row("b", "Fee / rate change", "Scope / budget change"),
            Row("c", "Scope / budget change", "Scope / budget change"),
            Row("d", "Scope / budget change", "Invoice / Billing"),
            Row("e", "Invoice / Billing", "Invoice / Billing"),
            Row("f", "Administrative", "Fee / rate change"),
        };

        var m = RecallScorer.Score(rows, RecallFixture.GatedCategories);

        m.Positives.Should().Be(4);
        m.PredicateRecall.Should().Be(0.75);       // a, b, c of 4
        m.PredicatePrecision.Should().Be(0.75);    // a, b, c of {a, b, c, f}
        m.PerCategory["Fee / rate change"].StrictRecall.Should().Be(0.5);
        m.PerCategory["Fee / rate change"].StrictPrecision.Should().Be(0.5); // a of {a, f}
        m.PerCategory["Scope / budget change"].StrictRecall.Should().Be(0.5);
        m.PerCategory["Scope / budget change"].StrictPrecision.Should().Be(0.5); // c of {b, c}
        m.ExactAccuracy.Should().BeApproximately(3.0 / 6, 1e-9);
        m.PredicateMisses.Should().Equal("d");

        static RecallItemResult Row(string id, string label, string predicted) =>
            new(id, label, "test", null, null, true, predicted, null, null, null);
    }

    [Fact]
    public void Validity_FailsOnAnyWarning_AndOnAMissingRung5TriageCategory()
    {
        var ok = new RecallItemResult("a", "Fee / rate change", "test", "Billing", "Fee / rate change", true, "Fee / rate change", null, null, null);
        var cleanLogs = new[] { new CapturingLoggerProvider.Entry("X", LogLevel.Information, "fine", null) };
        RecallRunValidity.Problems(cleanLogs, [ok]).Should().BeEmpty();

        // The two degradations the old guard missed, plus a plain Warning with an unrelated category.
        foreach (var message in new[]
                 {
                     "Failed to parse JPS schema; falling back to flat text rendering",
                     "Communication classification: triage taxonomy lookup:sprk_triagecategory.sprk_name resolved no rows; classifying without it (non-fatal).",
                     "anything else",
                 })
        {
            var logs = cleanLogs.Append(new CapturingLoggerProvider.Entry("Sprk.Bff.Api.Services.Ai.PromptSchemaRenderer", LogLevel.Warning, message, null)).ToList();
            RecallRunValidity.Problems(logs, [ok]).Should().ContainSingle().Which.Should().Contain(message);
        }

        var noTaxonomy = ok with { Id = "b", Rung5TriageCategory = null };
        RecallRunValidity.Problems(cleanLogs, [ok, noTaxonomy]).Should().ContainSingle().Which.Should().StartWith("b:");

        // No signal, no triage category expected.
        RecallRunValidity.Problems(cleanLogs, [noTaxonomy with { SignalPresent = false, Predicted = null }]).Should().BeEmpty();
    }

    [Fact]
    public void Scorer_DoesNotCountADismissedGatedPrediction_AsAPredicateHit()
    {
        var rows = new[]
        {
            Row("a", "Fee / rate change", "Fee / rate change", "Dismiss"),   // gated but dismissed: policy would not fire
            Row("b", "Scope / budget change", "Scope / budget change", "Pending"),
            Row("c", "Administrative", "Fee / rate change", "dismiss"),      // dismissed false positive: not a policy fire
            Row("d", "Administrative", "Scope / budget change", "File"),     // real false positive
        };

        var m = RecallScorer.Score(rows, RecallFixture.GatedCategories);

        m.Positives.Should().Be(2);
        m.PredicateRecall.Should().Be(0.5);                  // b only
        m.PredicateMisses.Should().Equal("a");
        m.PredicatePrecision.Should().Be(0.5);               // b of {b, d}
        m.PredicateFalsePositives.Should().Equal("d");

        static RecallItemResult Row(string id, string label, string predicted, string? outcome) =>
            new(id, label, "test", null, null, true, predicted, null, outcome, null);
    }

    [Fact]
    public async Task Overlay_AddsRowsToTheTriageTaxonomyOnly_InNameOrder()
    {
        var inner = TaxonomyInner(["Administrative", "Scope / budget change"], ("Administrative", "admin text"));
        inner.Setup(s => s.QueryLookupValuesAsync("sprk_mattertype_refs", "sprk_name", It.IsAny<CancellationToken>()))
            .ReturnsAsync(["Litigation"]);
        var overlaid = TaxonomyOverlayResolver.Wrap(inner.Object,
            [new("Request for legal review", "review text"), new("Court / Filing", " ")]);
        var resolver = new LookupChoicesResolver(overlaid, Microsoft.Extensions.Logging.Abstractions.NullLogger<LookupChoicesResolver>.Instance);
        const string choicesRef = "lookup:sprk_triagecategory.sprk_name";

        var resolved = await resolver.ResolveChoicesReferenceAsync(choicesRef);

        resolved[choicesRef].Should().Equal("Administrative", "Court / Filing", "Request for legal review", "Scope / budget change");
        resolved[LookupChoicesResolver.GuidanceKey(choicesRef)].Should().Equal(
            "Administrative — admin text", "Court / Filing", "Request for legal review — review text", "Scope / budget change");
        (await overlaid.QueryLookupValuesAsync("sprk_mattertype_refs", "sprk_name", CancellationToken.None))
            .Should().Equal("Litigation");
    }

    [Fact]
    public async Task Overlay_RefusesANameThatIsAlreadyLive_AndADuplicateInTheFile()
    {
        var overlaid = TaxonomyOverlayResolver.Wrap(
            TaxonomyInner(["Administrative"], ("Administrative", "admin text")).Object, [new("administrative", "again")]);

        await FluentActions.Awaiting(() => overlaid.QueryLookupValuesAsync("sprk_triagecategories", "sprk_name", "sprk_enabled eq true", CancellationToken.None))
            .Should().ThrowAsync<InvalidOperationException>().WithMessage("*already live*");
        await FluentActions.Awaiting(() => overlaid.QueryLookupGuidanceAsync(
                "sprk_triagecategories", "sprk_name", "sprk_classifierguidance", "sprk_enabled eq true", CancellationToken.None))
            .Should().ThrowAsync<InvalidOperationException>().WithMessage("*already live*");

        var path = TempJson("""{ "rows": [ { "sprk_name": "A", "sprk_classifierguidance": "x" }, { "sprk_name": "a", "sprk_classifierguidance": "y" } ] }""");
        try
        {
            FluentActions.Invoking(() => TaxonomyOverlayResolver.LoadRows(path)).Should().Throw<InvalidOperationException>().WithMessage("*twice*");
        }
        finally
        {
            File.Delete(path);
        }

        TaxonomyOverlayResolver.LoadRows(null).Should().BeEmpty();
    }

    [Fact]
    public async Task Token_IsAskedOncePerScope_UntilItIsAboutToExpire()
    {
        var asked = new List<string>();
        var lifetime = TimeSpan.FromHours(1);
        var inner = new Mock<TokenCredential>();
        inner.Setup(c => c.GetTokenAsync(It.IsAny<TokenRequestContext>(), It.IsAny<CancellationToken>()))
            .Returns((TokenRequestContext c, CancellationToken _) =>
            {
                lock (asked) asked.Add(c.Scopes[0]);
                return ValueTask.FromResult(new AccessToken(c.Scopes[0], DateTimeOffset.UtcNow.Add(lifetime)));
            });
        var reused = new ReusedTokenCredential(inner.Object);

        await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => reused.GetTokenAsync(new(["one"]), CancellationToken.None).AsTask()));
        reused.GetToken(new(["two"]), CancellationToken.None).Token.Should().Be("two");
        asked.Should().Equal("one", "two");

        lifetime = TimeSpan.FromMinutes(1);
        await reused.GetTokenAsync(new(["three"]), CancellationToken.None);
        await reused.GetTokenAsync(new(["three"]), CancellationToken.None);
        asked.Should().Equal("one", "two", "three", "three");
    }

    [Fact]
    public async Task Overlay_LeavesAFailedLiveReadEmpty()
    {
        // The live names read returns [] on an HTTP failure; an overlay must not turn that into a one-category enum.
        var overlaid = TaxonomyOverlayResolver.Wrap(TaxonomyInner([]).Object, [new("Request for legal review", "review text")]);

        (await overlaid.QueryLookupValuesAsync("sprk_triagecategories", "sprk_name", "sprk_enabled eq true", CancellationToken.None))
            .Should().BeEmpty();
    }

    [Fact]
    public async Task Overlay_IsTheRegisteredResolver_OnlyWhenRowsAreGiven()
    {
        await using var plain = Build([]);
        await using var overlaid = Build([new("Request for legal review", "review text")]);
        await using var plainScope = plain.CreateAsyncScope();
        await using var overlaidScope = overlaid.CreateAsyncScope();

        plainScope.ServiceProvider.GetRequiredService<IScopeResolverService>().Should().BeOfType<ScopeResolverService>();
        overlaidScope.ServiceProvider.GetRequiredService<IScopeResolverService>().Should().BeAssignableTo<TaxonomyOverlayResolver>();

        static ServiceProvider Build(IReadOnlyList<TaxonomyOverlayResolver.Row> rows) => BuildServices(
            "https://example.invalid", "https://example.invalid/", "00000000-0000-0000-0000-000000000000", new CapturingLoggerProvider(), rows);
    }

    [Fact]
    public void Fixtures_AppendExtraSetsAfterTheStandardOne_AndRefuseADuplicateId()
    {
        var standard = RecallFixture.Load();
        var extra = TempJson("""{ "items": [ { "id": "X001", "subject": "s", "from": "a@b.example", "body": "b", "label": "Request for legal review", "labelSource": "test" } ] }""");
        try
        {
            var combined = RecallFixture.Load($"{extra};");

            combined.Items.Select(i => i.Id).Should().Equal(standard.Items.Select(i => i.Id).Append("X001"));
            combined.Sources.Should().Equal(RecallFixture.RelativePath, extra);
            var (first, rest) = SplitStandard(
                [.. combined.Items.Select(i => new RecallItemResult(i.Id, i.Label, i.LabelSource, null, null, true, i.Label, null, null, null))],
                standard.Items.Count);
            first.Select(r => r.Id).Should().Equal(standard.Items.Select(i => i.Id), "the gate figures come from the standard set alone");
            rest.Select(r => r.Id).Should().Equal("X001");
            standard.Sources.Should().Equal(RecallFixture.RelativePath);
            FluentActions.Invoking(() => RecallFixture.Load($"{extra};{extra}"))
                .Should().Throw<InvalidOperationException>().WithMessage("*X001*");
        }
        finally
        {
            File.Delete(extra);
        }
    }

    [Fact]
    public void Scorer_ReportsEveryCategory_WithMissedAndWronglyGivenIds()
    {
        // Hand-computed: Review a,b (a caught, b given Administrative); Administrative c,d (c caught, d gets no category);
        // Invoice e (given Review). "Court / Filing" is only ever predicted (f, labelled Administrative).
        var rows = new[]
        {
            Row("a", "Request for legal review", "Request for legal review"),
            Row("b", "Request for legal review", "Administrative"),
            Row("c", "Administrative", "Administrative"),
            Row("d", "Administrative", null),
            Row("e", "Invoice / Billing", "Request for legal review"),
            Row("f", "Administrative", "Court / Filing"),
        };

        var c = RecallScorer.ByCategory(rows);

        c.Keys.Should().Equal("Administrative", "Court / Filing", "Invoice / Billing", "Request for legal review");
        Check("Request for legal review", 2, 0.5, 0.5, ["b"], ["e"]);
        Check("Administrative", 3, 1.0 / 3, 0.5, ["d", "f"], ["b"]);
        Check("Invoice / Billing", 1, 0, null, ["e"], []);
        Check("Court / Filing", 0, null, 0, [], ["f"]);

        void Check(string name, int positives, double? recall, double? precision, string[] missed, string[] wrong)
        {
            c[name].Positives.Should().Be(positives, name);
            c[name].StrictRecall.Should().Be(recall, name);
            c[name].StrictPrecision.Should().Be(precision, name);
            c[name].Missed.Should().Equal(missed, name);
            c[name].WronglyGiven.Should().Equal(wrong, name);
        }

        static RecallItemResult Row(string id, string label, string? predicted) =>
            new(id, label, "test", null, null, true, predicted, null, null, null);
    }

    [Fact]
    public async Task Parallel_DefaultsToOne_IsBounded_AndKeepsItemOrder()
    {
        ParseParallel(null).Should().Be(1);
        ParseParallel("8").Should().Be(8);
        foreach (var bad in new[] { "0", "9", "two" })
        {
            FluentActions.Invoking(() => ParseParallel(bad)).Should().Throw<InvalidOperationException>().WithMessage($"*{ParallelEnvVar}*");
        }

        var running = 0;
        var peak = 0;
        var gate = new object();
        // No item finishes until three are running at once, so the peak does not depend on machine load.
        var threeRunning = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var results = await RunInOrderAsync(Enumerable.Range(0, 9).ToList(), 3, async i =>
        {
            lock (gate) peak = Math.Max(peak, ++running);
            if (running == 3) threeRunning.TrySetResult();
            await threeRunning.Task.WaitAsync(TimeSpan.FromSeconds(30));
            await Task.Delay((9 - i) * 5); // later items tend to finish first
            lock (gate) running--;
            return i;
        });

        results.Should().Equal(Enumerable.Range(0, 9));
        peak.Should().Be(3);
    }

    private static Mock<IScopeResolverService> TaxonomyInner(string[] names, params (string Name, string Guidance)[] guidance)
    {
        var inner = new Mock<IScopeResolverService>(MockBehavior.Strict);
        inner.Setup(s => s.QueryLookupValuesAsync("sprk_triagecategories", "sprk_name", "sprk_enabled eq true", It.IsAny<CancellationToken>()))
            .ReturnsAsync(names);
        inner.Setup(s => s.QueryLookupGuidanceAsync(
                "sprk_triagecategories", "sprk_name", "sprk_classifierguidance", "sprk_enabled eq true", It.IsAny<CancellationToken>()))
            .ReturnsAsync(guidance.ToDictionary(g => g.Name, g => g.Guidance, StringComparer.OrdinalIgnoreCase));
        return inner;
    }

    private static string TempJson(string json)
    {
        var path = Path.Combine(Path.GetTempPath(), $"recall-{Guid.NewGuid():N}.json");
        File.WriteAllText(path, json);
        return path;
    }

    private static string Required(string name) =>
        Environment.GetEnvironmentVariable(name) is { Length: > 0 } v
            ? v
            : throw new InvalidOperationException($"{RunEnvVar}=1 requires {name}.");

    /// <summary>The first <paramref name="standardCount"/> results are the standard set's, the rest the extra sets'.</summary>
    private static (IReadOnlyList<RecallItemResult> Standard, IReadOnlyList<RecallItemResult> Extra) SplitStandard(
        IReadOnlyList<RecallItemResult> results, int standardCount) =>
        (results.Take(standardCount).ToList(), results.Skip(standardCount).ToList());

    private static int ParseParallel(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return 1;
        return int.TryParse(value, out var n) && n is >= 1 and <= MaxParallel
            ? n
            : throw new InvalidOperationException($"{ParallelEnvVar} must be a whole number from 1 to {MaxParallel}, not '{value}'.");
    }

    /// <summary>Runs <paramref name="run"/> over the items, at most <paramref name="parallel"/> at once; results keep item order.</summary>
    private static async Task<TOut[]> RunInOrderAsync<TIn, TOut>(IReadOnlyList<TIn> items, int parallel, Func<TIn, Task<TOut>> run)
    {
        var results = new TOut[items.Count];
        await Parallel.ForEachAsync(
            Enumerable.Range(0, items.Count),
            new ParallelOptions { MaxDegreeOfParallelism = parallel },
            async (i, _) => results[i] = await run(items[i]));
        return results;
    }

    /// <summary>
    /// The production registrations for exactly the triage path (AnalysisServicesModule, GraphModule,
    /// RoutingModule, LinearConsumersModule, ToolFrameworkExtensions, CommunicationModule), bound to an
    /// in-memory configuration that mirrors the dev App Service's non-secret settings.
    /// </summary>
    private static ServiceProvider BuildServices(
        string dataverseUrl, string openAiEndpoint, string tenantId, CapturingLoggerProvider logs,
        IReadOnlyList<TaxonomyOverlayResolver.Row> overlay)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Dataverse:ServiceUrl"] = dataverseUrl,
            ["Graph:ManagedIdentity:Enabled"] = "true", // DataverseServiceClientImpl uses the injected TokenCredential
            ["DocumentIntelligence:Enabled"] = "true",
            ["DocumentIntelligence:OpenAiEndpoint"] = openAiEndpoint,
            ["DocumentIntelligence:SummarizeModel"] = "gpt-4o-mini",
            ["DocumentIntelligence:ReasoningModel"] = "gpt-5-reasoning",
            ["Communication:AiClassification:Enabled"] = "true",
            ["TENANT_ID"] = tenantId,
        }).Build();

        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddLogging(b => b.SetMinimumLevel(LogLevel.Information).AddProvider(logs));
        services.AddMemoryCache();
        services.AddSingleton<IHostEnvironment>(new HarnessHostEnvironment("Production")); // dev BFF ASPNETCORE_ENVIRONMENT
        services.AddSingleton<TokenCredential>(new ReusedTokenCredential(new AzureCliCredential(
            new AzureCliCredentialOptions { TenantId = tenantId, ProcessTimeout = TimeSpan.FromMinutes(3) })));
        services.Configure<DocumentIntelligenceOptions>(configuration.GetSection("DocumentIntelligence"));
        services.Configure<AiClassificationOptions>(configuration.GetSection("Communication:AiClassification"));
        services.Configure<AutoFileOptions>(_ => { });

        // AnalysisServicesModule (DocumentIntelligence:Enabled branch) + ToolFrameworkExtensions.
        services.AddSingleton<OpenAiClient>();
        services.AddSingleton<IOpenAiClient>(sp => sp.GetRequiredService<OpenAiClient>());
        services.AddSingleton<PromptSchemaRenderer>();
        services.AddScoped<LookupChoicesResolver>();
        services.AddHttpClient<AnalysisActionService>();
        services.AddHttpClient<AnalysisSkillService>();
        services.AddHttpClient<AnalysisKnowledgeService>();
        services.AddHttpClient<AnalysisToolService>();
        services.AddHttpClient<AnalysisPersonaService>();
        services.AddSingleton<IPlaybookService, NullPlaybookService>(); // ScopeResolverService ctor dep; unused on this path
        services.AddHttpClient<IScopeResolverService, ScopeResolverService>();
        if (overlay.Count > 0)
        {
            // Registered last, so it wins for BOTH taxonomy readers: rung 5 and TRIAGE-EMAIL each get their
            // LookupChoicesResolver from this container, and it takes IScopeResolverService from here.
            services.AddHttpClient<ScopeResolverService>();
            services.AddTransient<IScopeResolverService>(sp =>
                TaxonomyOverlayResolver.Wrap(sp.GetRequiredService<ScopeResolverService>(), overlay));
        }
        services.AddSingleton<IRagService, NullRagService>(); // never called: MatterId is null
        // CommunicationTriageAi ctor dep (uac-r2 task 176). Only the grounding branch uses it, which needs a MatterId;
        // the user client is a STRICT mock, so any call would throw and fail the run rather than pass silently.
        services.AddHttpContextAccessor();
        services.AddSingleton(new Moq.Mock<Sprk.Bff.Api.Infrastructure.Dataverse.IDataverseUserClient>(Moq.MockBehavior.Strict).Object);
        // Task 188 round 3: the trim's external-caller narrowing dependencies, strict the same way (no caller on this path,
        // so none of them may be reached).
        services.AddSingleton(new Moq.Mock<Sprk.Bff.Api.Services.Ai.Context.ICallerSystemUserResolver>(Moq.MockBehavior.Strict).Object);
        services.AddSingleton(new Moq.Mock<Sprk.Bff.Api.Services.Identity.ISystemUserIdentityResolver>(Moq.MockBehavior.Strict).Object);
        services.AddSingleton<Sprk.Bff.Api.Infrastructure.ExternalAccess.AppOnlyDocumentNarrowing>(
            (_, _) => throw new InvalidOperationException("The document narrowing was not expected to run (no caller on this path)."));
        services.AddSingleton<Sprk.Bff.Api.Infrastructure.ExternalAccess.AppOnlyExternalVisibility>(
            (_, _) => throw new InvalidOperationException("The external visibility predicate was not expected to run (no caller on this path)."));
        services.AddScoped<IRetrievalAccessTrim, RetrievalAccessTrim>();
        services.AddScoped<ICommunicationClassificationAi, CommunicationClassificationAi>();
        services.AddScoped<ICommunicationTriageAi, CommunicationTriageAi>();

        // GraphModule: the Dataverse client behind IGenericEntityService.
        services.AddSingleton<IDataverseService>(sp => new DataverseServiceClientImpl(
            sp.GetRequiredService<IConfiguration>(),
            sp.GetRequiredService<ILogger<DataverseServiceClientImpl>>(),
            confidentialClients: null,
            managedIdentityCredential: sp.GetRequiredService<TokenCredential>()));
        services.AddSingleton<IGenericEntityService>(sp => sp.GetRequiredService<IDataverseService>());

        // RoutingModule + LinearConsumersModule.
        services.AddScoped<IConsumerRoutingService, ConsumerRoutingService>();
        services.AddScoped<IActionResolver, ActionResolver>();
        services.AddSingleton<IActionRunner, ActionRunner>();

        // CommunicationModule: rung 5 and the mapper that writes the provenance.
        services.AddSingleton<AutoFileGate>();
        services.AddSingleton<AssociationStatusMapper>();
        services.AddSingleton<AiClassificationRung>();

        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
    }

    /// <summary>
    /// Asks <paramref name="inner"/> once per scope and reuses the token until five minutes before it expires. Every new
    /// ScopeResolverService asks for a token, and on a busy PC one <c>az</c> call can outlast its timeout, which the
    /// resolver then reports as a missing row.
    /// </summary>
    private sealed class ReusedTokenCredential(TokenCredential inner) : TokenCredential
    {
        private readonly SemaphoreSlim _gate = new(1, 1);
        private readonly Dictionary<string, AccessToken> _tokens = new(StringComparer.Ordinal);

        public override AccessToken GetToken(TokenRequestContext requestContext, CancellationToken cancellationToken) =>
            Task.Run(() => GetTokenAsync(requestContext, cancellationToken).AsTask(), cancellationToken).GetAwaiter().GetResult();

        public override async ValueTask<AccessToken> GetTokenAsync(TokenRequestContext requestContext, CancellationToken cancellationToken)
        {
            var key = string.Join(' ', requestContext.Scopes);
            await _gate.WaitAsync(cancellationToken);
            try
            {
                if (!_tokens.TryGetValue(key, out var token) || token.ExpiresOn < DateTimeOffset.UtcNow.AddMinutes(5))
                {
                    _tokens[key] = token = await inner.GetTokenAsync(requestContext, cancellationToken);
                }

                return token;
            }
            finally
            {
                _gate.Release();
            }
        }
    }

    private sealed class HarnessHostEnvironment(string name) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;
        public string ApplicationName { get; set; } = "Sprk.Bff.Api";
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public Microsoft.Extensions.FileProviders.IFileProvider ContentRootFileProvider { get; set; } =
            new Microsoft.Extensions.FileProviders.NullFileProvider();
    }
}

/// <summary>One item's outcome. <c>Predicted</c> is the category TRIAGE-EMAIL emitted, or null when no triage ran.</summary>
public sealed record RecallItemResult(
    string Id,
    string Label,
    string LabelSource,
    string? Rung5Category,
    string? Rung5TriageCategory,
    bool SignalPresent,
    string? Predicted,
    string? Priority,
    string? ReviewOutcome,
    string? Summary);

public sealed record CategoryMetrics(int Labelled, int Predicted, int Correct, double StrictRecall, double? StrictPrecision);

/// <summary>One category's strict numbers: <c>Missed</c> = labelled it, got something else; <c>WronglyGiven</c> = the reverse.</summary>
public sealed record CategoryBreakdown(
    int Positives,
    int Predicted,
    int Correct,
    double? StrictRecall,
    double? StrictPrecision,
    IReadOnlyList<string> Missed,
    IReadOnlyList<string> WronglyGiven);

public sealed record RecallMetrics(
    int Items,
    int Positives,
    int Negatives,
    double PredicateRecall,
    double PredicateRecallWilsonLow95,
    double PredicateRecallWilsonHigh95,
    double? PredicatePrecision,
    double ExactAccuracy,
    IReadOnlyDictionary<string, CategoryMetrics> PerCategory,
    IReadOnlyList<string> PredicateMisses,
    IReadOnlyList<string> PredicateFalsePositives,
    IReadOnlyDictionary<string, IReadOnlyDictionary<string, int>> Confusion);

/// <summary>
/// Run validity: pure so it is unit-testable offline. Any captured log entry at Warning or above is a degradation
/// (renderer flat-text fallback, rung-5 taxonomy resolved no rows, $choices failure, Dataverse/OpenAI error, ...),
/// and every item that produced a classification signal must carry a rung-5 triage category (a base without the
/// taxonomy code, or an empty taxonomy, yields none).
/// </summary>
internal static class RecallRunValidity
{
    public static IReadOnlyList<string> Problems(IReadOnlyList<CapturingLoggerProvider.Entry> entries, IReadOnlyList<RecallItemResult> results)
    {
        var problems = new List<string>();
        problems.AddRange(entries.Where(e => e.Level >= LogLevel.Warning)
            .Select(e => $"[{e.Level}] {e.Category}: {e.Message}{(e.ExceptionType is null ? "" : $" ({e.ExceptionType})")}"));
        problems.AddRange(results.Where(r => r.SignalPresent && string.IsNullOrWhiteSpace(r.Rung5TriageCategory))
            .Select(r => $"{r.Id}: classification signal present but rung-5 TriageCategory is null"));
        problems.AddRange(results.Where(r => r.SignalPresent && r.Predicted is null)
            .Select(r => $"{r.Id}: TriageAsync returned no category for an item that had a classification signal"));
        return problems;
    }
}

/// <summary>
/// Pure scoring. Predicate = "labelled Fee OR Scope → predicted Fee OR Scope AND review outcome is not Dismiss"
/// (D-64 gate + the POL-COMMIT-BUDGET filter <c>sprk_reviewoutcome &lt;&gt; Dismiss</c>); strict = same category.
/// No triage result counts as a miss, exactly as production leaves the category unset.
/// </summary>
public static class RecallScorer
{
    public static RecallMetrics Score(IReadOnlyList<RecallItemResult> rows, IReadOnlyList<string> gated)
    {
        bool IsGated(string? c) => c is not null && gated.Contains(c);

        var positives = rows.Where(r => IsGated(r.Label)).ToList();
        // POL-COMMIT-BUDGET (notes/004-seed-policy-rows.md) fires on a gated category AND sprk_reviewoutcome <> Dismiss.
        bool IsHit(RecallItemResult r) => IsGated(r.Predicted) && !IsDismiss(r.ReviewOutcome);

        var predictedPositive = rows.Where(IsHit).ToList();
        var caught = positives.Count(IsHit);

        var per = gated.ToDictionary(g => g, g =>
        {
            var labelled = rows.Count(r => r.Label == g);
            var predicted = rows.Count(r => r.Predicted == g);
            var correct = rows.Count(r => r.Label == g && r.Predicted == g);
            return new CategoryMetrics(labelled, predicted, correct,
                labelled == 0 ? 0 : (double)correct / labelled,
                predicted == 0 ? null : (double)correct / predicted);
        });

        var recall = positives.Count == 0 ? 0 : (double)caught / positives.Count;
        var (lo, hi) = Wilson(caught, positives.Count);

        var confusion = rows
            .GroupBy(r => r.Label)
            .OrderBy(g => g.Key, StringComparer.Ordinal)
            .ToDictionary(
                g => g.Key,
                g => (IReadOnlyDictionary<string, int>)g
                    .GroupBy(r => r.Predicted ?? "(none)")
                    .OrderBy(x => x.Key, StringComparer.Ordinal)
                    .ToDictionary(x => x.Key, x => x.Count()));

        return new RecallMetrics(
            Items: rows.Count,
            Positives: positives.Count,
            Negatives: rows.Count - positives.Count,
            PredicateRecall: recall,
            PredicateRecallWilsonLow95: lo,
            PredicateRecallWilsonHigh95: hi,
            PredicatePrecision: predictedPositive.Count == 0 ? null : (double)predictedPositive.Count(r => IsGated(r.Label)) / predictedPositive.Count,
            ExactAccuracy: rows.Count == 0 ? 0 : (double)rows.Count(r => r.Label == r.Predicted) / rows.Count,
            PerCategory: per,
            PredicateMisses: positives.Where(r => !IsHit(r)).Select(r => r.Id).ToList(),
            PredicateFalsePositives: predictedPositive.Where(r => !IsGated(r.Label)).Select(r => r.Id).ToList(),
            Confusion: confusion);
    }

    /// <summary>Every category that is labelled or predicted, not only the gated two.</summary>
    public static IReadOnlyDictionary<string, CategoryBreakdown> ByCategory(IReadOnlyList<RecallItemResult> rows) =>
        new SortedDictionary<string, CategoryBreakdown>(
            rows.Select(r => r.Label).Concat(rows.Select(r => r.Predicted).OfType<string>()).Distinct().ToDictionary(c => c, c =>
            {
                var positives = rows.Count(r => r.Label == c);
                var predicted = rows.Count(r => r.Predicted == c);
                var correct = rows.Count(r => r.Label == c && r.Predicted == c);
                return new CategoryBreakdown(positives, predicted, correct,
                    positives == 0 ? null : (double)correct / positives,
                    predicted == 0 ? null : (double)correct / predicted,
                    rows.Where(r => r.Label == c && r.Predicted != c).Select(r => r.Id).ToList(),
                    rows.Where(r => r.Label != c && r.Predicted == c).Select(r => r.Id).ToList());
            }),
            StringComparer.Ordinal);

    private static bool IsDismiss(string? reviewOutcome) =>
        string.Equals(reviewOutcome?.Trim(), "Dismiss", StringComparison.OrdinalIgnoreCase); // same map as CommunicationEnrichmentService

    private static (double Low, double High) Wilson(int successes, int n)
    {
        if (n == 0) return (0, 0);
        const double z = 1.959963984540054;
        var p = (double)successes / n;
        var denom = 1 + z * z / n;
        var centre = (p + z * z / (2 * n)) / denom;
        var half = z * Math.Sqrt(p * (1 - p) / n + z * z / (4.0 * n * n)) / denom;
        return (Math.Max(0, centre - half), Math.Min(1, centre + half));
    }
}

/// <summary>Loads the committed labelled set (the repeatable fixture).</summary>
public static class RecallFixture
{
    public const string RelativePath = "tests/fixtures/ontology-classifier-recall/labelled-set.json";
    public static readonly IReadOnlyList<string> GatedCategories = ["Fee / rate change", "Scope / budget change"];

    public sealed record Item(string Id, string Subject, string From, string Body, string Label, string LabelSource);
    public sealed record Set(IReadOnlyList<Item> Items, IReadOnlyList<string> Sources);

    /// <summary>The standard set, then each of the semicolon-separated <paramref name="extraPaths"/> in order.</summary>
    public static Set Load(string? extraPaths = null)
    {
        var sources = new List<string> { RelativePath };
        sources.AddRange((extraPaths ?? string.Empty).Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        var items = sources.SelectMany(Read).ToList();

        var duplicates = items.GroupBy(i => i.Id, StringComparer.Ordinal).Where(g => g.Count() > 1).Select(g => g.Key).ToList();
        return duplicates.Count == 0
            ? new Set(items, sources)
            : throw new InvalidOperationException($"Duplicate fixture ids across {string.Join(", ", sources)}: {string.Join(", ", duplicates)}");
    }

    /// <summary>Resolves a path from the repo root (an absolute path is returned as it is).</summary>
    public static string FullPath(string path)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Spaarke.sln"))) dir = dir.Parent;
        if (dir is null) throw new InvalidOperationException("Repo root (Spaarke.sln) not found from the test output directory.");
        return Path.Combine(dir.FullName, path);
    }

    private static List<Item> Read(string path)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(FullPath(path)));
        return doc.RootElement.GetProperty("items").EnumerateArray().Select(e => new Item(
            e.GetProperty("id").GetString()!,
            e.GetProperty("subject").GetString()!,
            e.GetProperty("from").GetString()!,
            e.GetProperty("body").GetString()!,
            e.GetProperty("label").GetString()!,
            e.GetProperty("labelSource").GetString()!)).ToList();
    }
}

/// <summary>
/// Test-only decorator: adds PROPOSED <c>sprk_triagecategory</c> rows to what the two live taxonomy lookups (names and
/// classifier guidance) return, so a row can be measured before it is written. Every other call goes to the real
/// resolver unchanged, and nothing is written. An overlay row counts as active and enabled.
/// </summary>
public class TaxonomyOverlayResolver : DispatchProxy
{
    public const string EntitySet = "sprk_triagecategories";
    public const string NameField = "sprk_name";
    private const string GuidanceField = "sprk_classifierguidance";

    public sealed record Row(string Name, string? Guidance);

    private IScopeResolverService _inner = null!;
    private IReadOnlyList<Row> _rows = [];

    public static IScopeResolverService Wrap(IScopeResolverService inner, IReadOnlyList<Row> rows)
    {
        var proxy = Create<IScopeResolverService, TaxonomyOverlayResolver>();
        var self = (TaxonomyOverlayResolver)(object)proxy;
        self._inner = inner;
        self._rows = rows;
        return proxy;
    }

    /// <summary>The rows of an overlay file; none when <paramref name="path"/> is blank.</summary>
    public static IReadOnlyList<Row> LoadRows(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return [];

        using var doc = JsonDocument.Parse(File.ReadAllText(RecallFixture.FullPath(path)));
        var rows = doc.RootElement.GetProperty("rows").EnumerateArray().Select(e => new Row(
            e.GetProperty(NameField).GetString() is { } name && !string.IsNullOrWhiteSpace(name)
                ? name
                : throw new InvalidOperationException($"Overlay {path}: a row has a blank {NameField}."),
            e.GetProperty(GuidanceField).GetString())).ToList();

        if (rows.Count == 0) throw new InvalidOperationException($"Overlay {path} has no rows.");
        var twice = rows.GroupBy(r => r.Name, StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1);
        return twice is null ? rows : throw new InvalidOperationException($"Overlay {path} names '{twice.Key}' twice.");
    }

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        var result = targetMethod!.Invoke(_inner, BindingFlags.DoNotWrapExceptions, binder: null, args, culture: null);
        if (args is not [string entitySet, string field, ..]
            || !string.Equals(entitySet, EntitySet, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(field, NameField, StringComparison.OrdinalIgnoreCase))
        {
            return result;
        }

        return targetMethod.Name switch
        {
            nameof(IScopeResolverService.QueryLookupValuesAsync) => AddNamesAsync((Task<string[]>)result!),
            nameof(IScopeResolverService.QueryLookupGuidanceAsync) when args[2] is GuidanceField
                => AddGuidanceAsync((Task<IReadOnlyDictionary<string, string>>)result!),
            _ => result,
        };
    }

    /// <summary>Live order is kept as the server sent it; each overlay name goes in before the first name that sorts after it.</summary>
    private async Task<string[]> AddNamesAsync(Task<string[]> live)
    {
        var names = (await live).ToList();
        if (names.Count == 0) return []; // a failed or empty live read stays one

        foreach (var row in _rows)
        {
            RefuseIfLive(names, row.Name);
            var at = names.FindIndex(n => StringComparer.InvariantCultureIgnoreCase.Compare(n, row.Name) > 0);
            names.Insert(at < 0 ? names.Count : at, row.Name);
        }

        return names.ToArray();
    }

    private async Task<IReadOnlyDictionary<string, string>> AddGuidanceAsync(Task<IReadOnlyDictionary<string, string>> live)
    {
        var guidance = new Dictionary<string, string>(await live, StringComparer.OrdinalIgnoreCase);
        foreach (var row in _rows)
        {
            RefuseIfLive(guidance.Keys, row.Name);
            if (!string.IsNullOrWhiteSpace(row.Guidance)) guidance[row.Name] = row.Guidance; // blank is omitted, as live
        }

        return guidance;
    }

    private static void RefuseIfLive(IEnumerable<string> live, string name)
    {
        if (live.Contains(name, StringComparer.OrdinalIgnoreCase))
            throw new InvalidOperationException($"Overlay row '{name}' is already live in sprk_triagecategory; remove it from the overlay.");
    }
}

/// <summary>Records log entries so the harness can tell a degraded run from a measured one.</summary>
internal sealed class CapturingLoggerProvider : ILoggerProvider
{
    public sealed record Entry(string Category, LogLevel Level, string Message, string? ExceptionType);

    private readonly ConcurrentQueue<Entry> _entries = new();
    public IReadOnlyList<Entry> Entries => _entries.ToArray();

    public ILogger CreateLogger(string categoryName) => new Logger(categoryName, _entries);
    public void Dispose() { }

    private sealed class Logger(string category, ConcurrentQueue<Entry> sink) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Information;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel)) return;
            sink.Enqueue(new Entry(category, logLevel, formatter(state, exception), exception?.GetType().FullName));
        }
    }
}
