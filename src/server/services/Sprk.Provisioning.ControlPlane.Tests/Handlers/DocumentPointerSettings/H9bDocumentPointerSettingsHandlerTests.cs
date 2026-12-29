// -----------------------------------------------------------------------------
// H9bDocumentPointerSettingsHandlerTests.cs
//
// #4203 item 2 — H9b end to end over the real reader (a fake Dataverse over HTTP) and fake settings. Every path runs
// through FakeSettings, which fails the test on a write of anything but "true" to one of the two settings.
// -----------------------------------------------------------------------------

using System.Net;
using System.Text;
using System.Text.Json;
using Azure.Core;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Sprk.Provisioning.ControlPlane.Enqueue;
using Sprk.Provisioning.ControlPlane.Handlers;
using Sprk.Provisioning.ControlPlane.Handlers.BffDeploy;
using Sprk.Provisioning.ControlPlane.Handlers.BulkAppSettings;
using Sprk.Provisioning.ControlPlane.Handlers.DocumentPointerSettings;
using Sprk.Provisioning.ControlPlane.Handlers.SecureRecordSetup;
using Sprk.Provisioning.ControlPlane.Handlers.UserProvisioning;
using Sprk.Provisioning.ControlPlane.Models;
using Sprk.Provisioning.ControlPlane.Repositories;
using Xunit;
using Codes = Sprk.Provisioning.ControlPlane.Handlers.DocumentPointerSettings.DocumentPointerSettingsRejectionCodes;
using Gates = Sprk.Provisioning.ControlPlane.Handlers.DocumentPointerSettings.DocumentPointerSettingsGates;

namespace Sprk.Provisioning.ControlPlane.Tests.Handlers.DocumentPointerSettings;

public sealed class H9bDocumentPointerSettingsHandlerTests
{
    private const string Backfill = DocumentPointerSettingNames.BackfillComplete;
    private const string Strict = DocumentPointerSettingNames.StrictContainer;
    private const string RunId = "run-1";
    private const string CustomerId = "acme";
    private const string EnvUrl = "https://spaarke-acme.crm.dynamics.com";

    private readonly ProvisioningRun _run = BuildRun();
    private readonly FakeDataverse _dv = new();
    private readonly FakeSettings _settings = new();
    private readonly FakeProbe _probe = new();

    // ---- passes ---------------------------------------------------------------------------------------------------

    [Fact]
    public async Task NoDocuments_TurnsBothOn_BackfillFirst_NamesStickyBeforeAnyValue()
    {
        await SucceedsAsync();

        BothSlots(Backfill).Should().Equal("true", "true");
        BothSlots(Strict).Should().Equal("true", "true");
        _settings.Log.Should().Equal($"sticky {Backfill},{Strict}", $"merge {Backfill}", $"merge {Strict}");
        _run.InterStepState.OwedItems.Should().BeNull();
        Completion().GetProperty("outcome").GetString().Should().Be("completed");
        _probe.Urls.Should().Equal("https://sprk-acme-prod-api.azurewebsites.net/healthz");
    }

    [Fact]
    public async Task AllEqual_TurnsBackfillOn_AndReportsTheOther_AsOwed_NeverAPlainSuccess()
    {
        _dv.Rows.AddRange([("A", "A"), (" B ", "B")]);

        await SucceedsAsync();

        BothSlots(Backfill).Should().Equal("true", "true");
        BothSlots(Strict).Should().Equal(null, null);
        Completion().GetProperty("outcome").GetString().Should().Be("completed, 1 item owed");
        var owed = _run.InterStepState.OwedItems.Should().ContainSingle().Subject;
        owed.Item.Should().Be(Strict);
        owed.Next.Should().Contain("Invoke-DocumentContainerMigration.ps1 -BffBaseUrl ").And.Contain("-ApiScope ").And.Contain("-Verify");
    }

    [Fact]
    public async Task ASecondRun_WritesNothing_AndReportsTheOwedItemAgain()
    {
        _dv.Rows.Add(("A", "A"));
        await SucceedsAsync();
        _settings.Log.Clear();
        _run.CompletedPhases.Clear();
        _run.InterStepState.OwedItems = null;

        await SucceedsAsync();

        _settings.Log.Should().BeEmpty();
        Completion().GetProperty("written").GetArrayLength().Should().Be(0);
        _run.InterStepState.OwedItems.Should().ContainSingle();
    }

    [Theory]
    [InlineData("production", "staging")]
    [InlineData("staging", "production")]
    public async Task AnExplicitBackfillFalse_IsReplacedWhenAllEqual_AndTheEvidenceSaysWhere(string setSlot, string otherSlot)
    {
        _dv.Rows.Add(("A", "A"));
        _settings.Slots[setSlot][Backfill] = "false";

        await SucceedsAsync();

        BothSlots(Backfill).Should().Equal("true", "true");
        Completion().GetProperty("written").EnumerateArray().Select(w => w.GetString()).Should().BeEquivalentTo(
            $"{Backfill} ({setSlot}, replaced an explicit value other than true)", $"{Backfill} ({otherSlot})");
    }

    [Fact]
    public async Task DocumentsWithoutAnItemId_CountAsNone()
    {
        _dv.Rows.AddRange([(null, null), ("   ", null)]);

        await SucceedsAsync();

        Completion().GetProperty("documentsWithItemId").GetInt32().Should().Be(0);
        BothSlots(Strict).Should().Equal("true", "true");
    }

    [Theory]
    [InlineData("production")]
    [InlineData("staging")]
    public async Task StrictOnInOneSlotOnly_AllEqual_IsCopiedToTheOther(string slot)
    {
        _dv.Rows.Add(("A", "A"));
        _settings.Slots[slot][Strict] = "true";

        await SucceedsAsync();

        BothSlots(Strict).Should().Equal("true", "true");
        _run.InterStepState.OwedItems.Should().BeNull();
    }

    [Theory]
    [InlineData("false", "true", 1)]
    [InlineData("true", "false", 1)]
    [InlineData("false", null, 0)]
    [InlineData("", null, 0)]
    public async Task AnExplicitStrictValue_IsReported_NeverOverwritten(string production, string? staging, int documents)
    {
        if (documents > 0)
        {
            _dv.Rows.Add(("A", "A"));
        }
        _settings.Slots["production"][Strict] = production;
        if (staging is not null)
        {
            _settings.Slots["staging"][Strict] = staging;
        }

        await SucceedsAsync();

        BothSlots(Strict).Should().Equal(production, staging);
        _run.InterStepState.OwedItems.Should().ContainSingle().Which.Next.Should().Contain("explicit value");
        Completion().GetProperty("slots").GetProperty(Strict).GetString().Should().Contain("production: ").And.Contain("staging: ");
    }

    // ---- gate -----------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("A", null, 1, 0)]
    [InlineData("A", "B", 0, 1)]
    [InlineData("AbC", "aBc", 0, 1)]
    public async Task OneBadCopy_StopsAtTheGate_AndWritesNothing(string item, string? bound, int empty, int different)
    {
        _dv.Rows.AddRange([("X", "X"), (item, bound)]);

        await GatesAsync();

        var evidence = _run.GateStates[Gates.DocumentsNeedReview].Evidence!.Value;
        evidence.GetProperty("copiesEmpty").GetInt32().Should().Be(empty);
        evidence.GetProperty("copiesDifferent").GetInt32().Should().Be(different);
        evidence.GetProperty("remedy").GetString().Should().Contain("Invoke-DocumentItemIdBoundBackfill.ps1");
        evidence.GetRawText().Should().NotContain("\"AbC\"").And.NotContain("aBc", "evidence carries counts, never an item id");
        _settings.Log.Should().BeEmpty();
    }

    [Fact]
    public async Task ABadRowOnPageTwo_StopsAtTheGate()
    {
        _dv.PageLength = 2;
        _dv.Rows.AddRange([("A", "A"), ("B", "B"), ("C", null)]);

        await GatesAsync();

        _settings.Log.Should().BeEmpty();
    }

    [Fact]
    public async Task ABadRow_WhenBothAreAlreadyOn_StopsAtTheGate_AndTurnsNothingOff()
    {
        _settings.SetEverywhere(Backfill, "true");
        _settings.SetEverywhere(Strict, "true");
        _dv.Rows.Add(("A", null));

        await GatesAsync();

        BothSlots(Backfill).Should().Equal("true", "true");
        BothSlots(Strict).Should().Equal("true", "true");
    }

    [Fact]
    public async Task ABadRow_WhenStrictIsOnInStagingOnly_IsNotCopied_AndTheGateNamesBothSlots()
    {
        _settings.Slots["staging"][Strict] = "true";
        _dv.Rows.Add(("A", "B"));

        await GatesAsync();

        BothSlots(Strict).Should().Equal(null, "true");
        _run.GateStates[Gates.DocumentsNeedReview].Evidence!.Value.GetProperty("slots").GetProperty(Strict).GetString()
            .Should().Be("production: absent; staging: true");
    }

    [Fact]
    public async Task AdvancingTheGate_RunsTheWholeCheckAgain_AndClosesIt()
    {
        _dv.Rows.Add(("A", null));
        await GatesAsync();
        _dv.Rows[0] = ("A", "A");

        await SucceedsAsync();

        _run.GateStates[Gates.DocumentsNeedReview].Status.Should().Be(GateState.Verified);
        BothSlots(Backfill).Should().Equal("true", "true");
    }

    // ---- a document created between the count and the write --------------------------------------------------------

    [Fact]
    public async Task ADocumentCreatedAfterTheCount_WithAnEqualCopy_LeavesStrictOff_AndOwed()
    {
        _settings.AfterMerge = name => { if (name == Backfill) { _dv.Rows.Add(("A", "A")); } };

        await SucceedsAsync();

        BothSlots(Strict).Should().Equal(null, null);
        _run.InterStepState.OwedItems.Should().ContainSingle();
    }

    [Fact]
    public async Task ADocumentCreatedAfterTheCount_WithABadCopy_StopsAtTheGate_BeforeStrict()
    {
        _settings.AfterMerge = name => { if (name == Backfill) { _dv.Rows.Add(("A", null)); } };

        await GatesAsync();

        BothSlots(Strict).Should().Equal(null, null);
        BothSlots(Backfill).Should().Equal("true", "true");
    }

    // ---- refusals -------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("role")]
    [InlineData("other-role")]
    [InlineData("bound-unsecured")]
    [InlineData("drive-unsecured")]
    [InlineData("bound-missing")]
    public async Task WhenTheWorkerCannotBeShownToReadTheCopy_Refuses_WithoutACount(string problem)
    {
        switch (problem)
        {
            case "role": _dv.RoleTemplate = null; break;
            case "other-role": _dv.RoleTemplate = Guid.NewGuid(); break;
            case "bound-unsecured": _dv.Secured[DocumentPointerColumns.BoundItemId] = false; break;
            case "drive-unsecured": _dv.Secured[DocumentPointerColumns.DriveId] = false; break;
            case "bound-missing": _dv.Secured.Remove(DocumentPointerColumns.BoundItemId); break;
        }

        var failure = await RefusesAsync(Codes.CannotReadBoundCopy);

        failure.Diagnostic.Should().Contain("Cannot read the bound copy");
        _dv.DocumentReads.Should().Be(0);
        _settings.Log.Should().BeEmpty();
    }

    [Theory]
    [InlineData("http-500")]
    [InlineData("cut-json")]
    [InlineData("no-value")]
    [InlineData("foreign-link")]
    [InlineData("loop")]
    [InlineData("missing-link")]
    [InlineData("no-count")]
    public async Task AFailedOrCutOffPage_IsARefusal_NeverAPartialPass(string fault)
    {
        _dv.PageLength = 1;
        _dv.Rows.AddRange([("SECRET-A", "SECRET-A"), ("SECRET-B", null)]);
        _dv.SecondPageFault = fault;

        var failure = await RefusesAsync(Codes.DataverseReadFailed);

        failure.Diagnostic.Should().NotContain("SECRET");
        _settings.Log.Should().BeEmpty();
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"IsSecured":null}""")]
    [InlineData("""{"IsSecured":"true"}""")]
    public async Task ColumnMetadataWithoutABoolean_IsARefusal_WithoutACount(string metadata)
    {
        _dv.AttributeBody = metadata;

        await RefusesAsync(Codes.DataverseReadFailed);

        _dv.DocumentReads.Should().Be(0);
        _settings.Log.Should().BeEmpty();
    }

    [Fact]
    public async Task BackfillWritten_ThenStrictFails_IsResumable_AndAResumeFinishesIt()
    {
        _settings.FailMergeOf = Strict;
        var failure = await RefusesAsync(Codes.SettingsWriteFailed);
        failure.Diagnostic.Should().Contain(Backfill, "the refusal says what was already written");
        BothSlots(Backfill).Should().Equal("true", "true");
        _settings.FailMergeOf = null;
        _settings.Log.Clear();

        await SucceedsAsync();

        _settings.Log.Should().Equal($"merge {Strict}");
    }

    [Fact]
    public async Task AWriteThatDoesNotReadBack_IsARefusal()
    {
        _settings.IgnoreWritesOn = "staging";
        await RefusesAsync(Codes.ReadBackMismatch);
    }

    [Fact]
    public async Task StickyNamesRefused_WritesNoValue()
    {
        _settings.FailSticky = true;
        await RefusesAsync(Codes.SettingsWriteFailed);
        BothSlots(Backfill).Should().Equal(null, null);
    }

    [Fact]
    public async Task AnUnhealthyBff_IsARefusal_AndTheResumeProbesAgain_ThoughNothingIsLeftToWrite()
    {
        _probe.Healthy = false;
        await RefusesAsync(Codes.BffUnhealthy);
        await RefusesAsync(Codes.BffUnhealthy);
        _probe.Healthy = true;
        await SucceedsAsync();
    }

    [Fact]
    public async Task AMissingInput_IsRefused_BeforeAnyCall()
    {
        _run.InterStepState.BffApiUrl = null;
        await RefusesAsync(Codes.MissingInput);
        _dv.Requests.Should().Be(0);
    }

    [Fact]
    public async Task ACompletedPhase_IsANoOp()
    {
        await SucceedsAsync();
        var requests = _dv.Requests;
        await SucceedsAsync();
        _dv.Requests.Should().Be(requests);
    }

    [Fact]
    public async Task EveryReadIsStronglyConsistent_AndTheDocumentReadFiltersOnTheItemIdOnly()
    {
        await SucceedsAsync();
        _dv.AllStrong.Should().BeTrue();
        _dv.FirstDocumentQuery.Should().Be(
            "/api/data/v9.2/sprk_documents?$select=sprk_graphitemid,sprk_graphitemidbound" +
            "&$filter=sprk_graphitemid ne null&$count=true");
    }

    // ---- helpers --------------------------------------------------------------------------------------------------

    private async Task<HandlerResult> RunAsync()
    {
        var reader = new DataverseWebApiDocumentPointerReader(
            new HttpClient(_dv), Options.Create(new H11UserProvisioningOptions()), _ => new FakeCredential());
        var handler = new H9bDocumentPointerSettingsHandler(new FakeRepository(_run), reader, _settings, _settings, _settings, _probe,
            Options.Create(new BffDeployOptions()), TimeProvider.System, NullLogger<H9bDocumentPointerSettingsHandler>.Instance);
        var result = await handler.HandleAsync(
            new HandlerEnvelope { RunId = RunId, CustomerId = CustomerId, HandlerId = "H9b", EnqueuedAt = DateTimeOffset.UtcNow, ParametersJson = "{}" }, CancellationToken.None);
        // Asserted here, not in the fake: the reader turns an exception from the fake into an ordinary refusal.
        _dv.Sent.Should().BeSubsetOf([$"GET {new Uri(EnvUrl).Host}"], "only reads, and only the environment's own host");
        return result;
    }

    private async Task SucceedsAsync()
    {
        (await RunAsync()).Should().BeOfType<HandlerResult.Success>();
        _run.CompletedPhases.Should().ContainSingle(p => p.Phase == "H9b");
    }

    private async Task GatesAsync()
    {
        (await RunAsync()).Should().BeOfType<HandlerResult.Success>();
        _run.Status.Should().Be(RunStatus.WaitingOnGate);
        _run.GateStates[Gates.DocumentsNeedReview].Status.Should().Be(GateState.Pending);
        _run.CompletedPhases.Should().BeEmpty("a gate is not a completion");
    }

    private async Task<HandlerResult.Failure> RefusesAsync(string code)
    {
        var failure = (await RunAsync()).Should().BeOfType<HandlerResult.Failure>().Subject;
        failure.RejectionCode.Should().Be(code);
        failure.Class.Should().Be(FailureClass.Resumable);
        _run.CompletedPhases.Should().BeEmpty();
        return failure;
    }

    private JsonElement Completion() => _run.GateStates[Gates.Completed].Evidence!.Value;

    private string?[] BothSlots(string name)
        => [_settings.Slots["production"].GetValueOrDefault(name), _settings.Slots["staging"].GetValueOrDefault(name)];

    private static ProvisioningRun BuildRun()
    {
        var run = new ProvisioningRun
        {
            RunId = RunId,
            CustomerId = CustomerId,
            EnvironmentId = "env",
            TenancyModel = "Model1",
            Status = RunStatus.Running,
            Profile = "spaarke-hosted-model2",
        };
        run.Parameters.NonSecret["tenantId"] = "11111111-1111-4111-8111-111111111111";
        run.Parameters.NonSecret["subscriptionId"] = "sub";
        run.InterStepState.DataverseEnvUrl = EnvUrl;
        run.InterStepState.ResourceGroupName = "rg";
        run.InterStepState.AppServiceName = "app";
        run.InterStepState.BffApiUrl = "https://sprk-acme-prod-api.azurewebsites.net/";
        return run;
    }

    /// <summary>The environment, over HTTP, so the real reader's queries, paging and error handling run.</summary>
    private sealed class FakeDataverse : HttpMessageHandler
    {
        public List<(string? Item, string? Bound)> Rows { get; } = [];
        public Dictionary<string, bool> Secured { get; } = new(StringComparer.Ordinal)
        {
            [DocumentPointerColumns.BoundItemId] = true,
            [DocumentPointerColumns.DriveId] = true,
        };
        public Guid? RoleTemplate { get; set; } = SecureRecordSetupProcedure.SystemAdministratorRoleTemplateId;
        public int PageLength { get; set; } = 500;
        public string? SecondPageFault { get; set; }
        public string? AttributeBody { get; set; }

        /// <summary>Method and host of every request.</summary>
        public HashSet<string> Sent { get; } = new(StringComparer.Ordinal);
        public int Requests { get; private set; }
        public int DocumentReads { get; private set; }
        public bool AllStrong { get; private set; } = true;
        public string FirstDocumentQuery { get; private set; } = "";

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++;
            Sent.Add($"{request.Method} {request.RequestUri!.Host}");
            AllStrong &= request.Headers.TryGetValues("Consistency", out var c) && c.Single() == "Strong";
            var url = Uri.UnescapeDataString(request.RequestUri.PathAndQuery);
            return Task.FromResult(url switch
            {
                _ when url.Contains("/Attributes(", StringComparison.Ordinal) => Attribute(url),
                _ when url.EndsWith("/WhoAmI", StringComparison.Ordinal) => Json($$"""{"UserId":"{{Guid.NewGuid()}}"}"""),
                _ when url.Contains("systemuserroles_association", StringComparison.Ordinal) => Json(JsonSerializer.Serialize(new
                {
                    value = new[] { new Dictionary<string, object?> { ["roleid"] = Guid.NewGuid(), ["_roletemplateid_value"] = RoleTemplate } },
                })),
                _ when url.Contains("/sprk_documents?", StringComparison.Ordinal) => Documents(url),
                _ => throw new InvalidOperationException($"Unexpected request: {url}"),
            });
        }

        private HttpResponseMessage Attribute(string url)
        {
            if (AttributeBody is { } body)
            {
                return Json(body);
            }
            var known = Secured.Where(s => url.Contains($"'{s.Key}'", StringComparison.Ordinal)).ToList();
            return known.Count == 0
                ? Json("""{"error":{"code":"0x80060888","message":"no such column"}}""", HttpStatusCode.NotFound)
                : Json($$"""{"IsSecured":{{(known[0].Value ? "true" : "false")}}}""");
        }

        private HttpResponseMessage Documents(string url)
        {
            DocumentReads++;
            var rows = Rows.Where(r => r.Item is not null).ToList();   // the query's own filter
            var skip = url.Split("&skip=") is [_, var s] ? int.Parse(s, System.Globalization.CultureInfo.InvariantCulture) : 0;
            if (skip == 0 && FirstDocumentQuery.Length == 0)
            {
                FirstDocumentQuery = url;
            }
            var more = rows.Count > skip + PageLength;
            string? link = more ? $"{EnvUrl}/api/data/v9.2/sprk_documents?$select=x&skip={skip + PageLength}" : null;
            if (SecondPageFault is { } fault)
            {
                if (skip > 0)
                {
                    switch (fault)
                    {
                        case "http-500": return Json("""{"error":{"code":"0x80040216","message":"row SECRET-B"}}""", HttpStatusCode.InternalServerError);
                        case "cut-json": return Json("""{"value":[{"sprk_graphitemid":"SECRET-B" """);
                        case "no-value": return Json("{}");
                    }
                }
                link = fault switch
                {
                    "foreign-link" => "https://elsewhere.example/api/data/v9.2/sprk_documents?skip=SECRET",
                    "loop" => $"{EnvUrl}/api/data/v9.2/sprk_documents?$select=x&skip=1",
                    "missing-link" => null,   // the list just ends, short of its own count
                    _ => link,
                };
            }
            var page = new Dictionary<string, object?>
            {
                ["@odata.count"] = rows.Count,
                ["value"] = rows.Skip(skip).Take(PageLength).Select(r => new Dictionary<string, string?>
                {
                    [DocumentPointerColumns.ItemId] = r.Item,
                    [DocumentPointerColumns.BoundItemId] = r.Bound,
                }),
            };
            if (SecondPageFault == "no-count")
            {
                page.Remove("@odata.count");
            }
            if (link is not null)
            {
                page["@odata.nextLink"] = link;
            }
            return Json(JsonSerializer.Serialize(page));
        }

        private static HttpResponseMessage Json(string body, HttpStatusCode status = HttpStatusCode.OK)
            => new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
    }

    private sealed class FakeSettings : ISlotStickyNameWriter, IAppServiceSettingsWriter, IAppServiceSettingsReader
    {
        private readonly HashSet<string> _sticky = new(StringComparer.Ordinal);

        public Dictionary<string, Dictionary<string, string>> Slots { get; } = new(StringComparer.Ordinal)
        {
            ["production"] = new(StringComparer.Ordinal),
            ["staging"] = new(StringComparer.Ordinal),
        };

        /// <summary>Actual writes only: a call that changes nothing is not logged.</summary>
        public List<string> Log { get; } = [];
        public string? FailMergeOf { get; set; }
        public string? IgnoreWritesOn { get; set; }
        public bool FailSticky { get; set; }
        public Action<string>? AfterMerge { get; set; }

        public void SetEverywhere(string name, string value)
        {
            foreach (var slot in Slots.Values) { slot[name] = value; }
        }

        public Task<SlotStickyAppSettingResult> EnsureStickyNamesAsync(string subscriptionId, string resourceGroupName,
            string appServiceName, IReadOnlyList<string> settingNames, CancellationToken cancellationToken)
        {
            if (FailSticky)
            {
                return Task.FromResult<SlotStickyAppSettingResult>(new SlotStickyAppSettingResult.Failure("409"));
            }
            var added = settingNames.Count(_sticky.Add) > 0;
            if (added) { Log.Add($"sticky {string.Join(",", settingNames)}"); }
            return Task.FromResult<SlotStickyAppSettingResult>(new SlotStickyAppSettingResult.Success(added, false));
        }

        public Task<AppServiceSettingsWriteResult> MergeAsync(AppServiceSettingsWriteRequest request, CancellationToken cancellationToken)
        {
            var (name, value) = request.Settings.Should().ContainSingle("one setting at a time").Subject;
            DocumentPointerSettingNames.All.Should().Contain(name);
            value.Should().Be("true", "H9b writes no other value on any path");
            request.ExclusiveListKeys.Should().BeNullOrEmpty("H9b removes nothing on any path");
            _sticky.Should().Contain(name, "the name is sticky before a value is written");
            if (name == FailMergeOf)
            {
                return Task.FromResult<AppServiceSettingsWriteResult>(new AppServiceSettingsWriteResult.Failure("403"));
            }
            var written = Slots.Where(s => s.Value.GetValueOrDefault(name) != value).Select(s => s.Key).ToList();
            foreach (var slot in written.Where(s => s != IgnoreWritesOn)) { Slots[slot][name] = value; }
            if (written.Count > 0) { Log.Add($"merge {name}"); }
            AfterMerge?.Invoke(name);
            return Task.FromResult<AppServiceSettingsWriteResult>(new AppServiceSettingsWriteResult.Success(written));
        }

        public Task<AppServiceSettingsReadResult> ReadAsync(AppServiceSettingsReadRequest request, CancellationToken cancellationToken)
            => Task.FromResult<AppServiceSettingsReadResult>(new AppServiceSettingsReadResult.Read(Slots.ToDictionary(
                s => s.Key,
                s => (IReadOnlyDictionary<string, string>)s.Value.Where(v => request.Names!.Contains(v.Key)).ToDictionary(v => v.Key, v => v.Value))));
    }

    private sealed class FakeProbe : IHealthProbe
    {
        public bool Healthy { get; set; } = true;
        public List<string> Urls { get; } = [];

        public Task<HealthProbeResult> ProbeAsync(HealthProbeRequest request, CancellationToken cancellationToken)
        {
            Urls.Add(request.TargetUrl);
            return Task.FromResult<HealthProbeResult>(Healthy
                ? new HealthProbeResult.Success(1, TimeSpan.Zero)
                : new HealthProbeResult.Failure(3, "503"));
        }
    }

    private sealed class FakeRepository(ProvisioningRun run) : IProvisioningRunRepository
    {
        public Task<ProvisioningRunReadResult?> ReadRunAsync(string customerId, string runId, CancellationToken ct)
            => Task.FromResult<ProvisioningRunReadResult?>(new ProvisioningRunReadResult(run, "etag"));

        public Task<ProvisioningRunReadResult> CreateRunAsync(ProvisioningRun created, CancellationToken ct) => throw new NotImplementedException();

        public Task<ReplaceRunResult> ReplaceRunAsync(ProvisioningRun written, string ifMatchEtag, CancellationToken ct)
            => Task.FromResult<ReplaceRunResult>(new ReplaceRunResult.Success(written, "etag"));
    }

    private sealed class FakeCredential : TokenCredential
    {
        public override AccessToken GetToken(TokenRequestContext requestContext, CancellationToken cancellationToken)
            => new("token", DateTimeOffset.UtcNow.AddHours(1));

        public override ValueTask<AccessToken> GetTokenAsync(TokenRequestContext requestContext, CancellationToken cancellationToken)
            => new(GetToken(requestContext, cancellationToken));
    }
}
