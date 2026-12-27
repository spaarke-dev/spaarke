// -----------------------------------------------------------------------------
// ArmAppServiceSettingsWriterTests.cs
//
// Task 253 (G38) — unit tests for ArmAppServiceSettingsWriter, the ARM write
// that replaced H4b's pwsh run of the generated Configure script. ADR-038
// path #1.
//
// The real Azure.ResourceManager.AppService client runs against the project's
// hand-rolled fake ARM transport (ArmSdkTestFakes — NOT Mock<HttpMessageHandler>,
// which testing.md bans). The wire is the only place that shows what the
// generated script's contract needs:
//   - both the production site AND the staging slot are written;
//   - each whole-dictionary PUT carries every setting already on the slot
//     (merge, never replace — an operator-set AiSpendLimit survives, T254);
//   - a slot that already holds every requested value gets no PUT (no restart);
//   - an ARM refusal is a Failure naming the slot, never a setting value;
//   - a merge naming a setting L2 never writes (ExternalAccess__FlaggedOfficeEdit__Enabled,
//     EmailDocumentFilingAlignment__WritesEnabled — any case, ':' or '__'), or an exclusive list key that would remove
//     one, is refused before any ARM call; H4b's and H11b's own merges are not (must-not-fire).
// -----------------------------------------------------------------------------

using System.Net;
using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Sprk.Provisioning.ControlPlane.Handlers.BulkAppSettings;
using Xunit;

namespace Sprk.Provisioning.ControlPlane.Tests.Handlers;

public sealed class ArmAppServiceSettingsWriterTests
{
    private const string SubscriptionId = "22222222-3333-4444-5555-666666666666";
    private const string ResourceGroupName = "rg-spaarke-acme-prod";
    private const string AppServiceName = "spaarke-bff-acme";
    private const string KeyVaultRef = "@Microsoft.KeyVault(VaultName=sprk-acme-prod-kv;SecretName=AzureOpenAI-Endpoint)";
    private const string SecretLookingValue = "https://acme-cosmos.documents.azure.com/";

    private static readonly IReadOnlyDictionary<string, string> Requested = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["AzureOpenAI__Endpoint"] = KeyVaultRef,
        ["CosmosPersistence__Endpoint"] = SecretLookingValue,
        ["Customer__Id"] = "acme",
    };

    [Fact]
    public async Task MergeAsync_FirstRun_WritesProductionThenStaging_KeepingEverySettingAlreadyThere()
    {
        // The operator set a spend limit with Set-AiSpendLimit.ps1; H4b does not request it this run (T254).
        var arm = new FakeAppServiceArm(
            production: new() { ["WEBSITE_RUN_FROM_PACKAGE"] = "1", ["AiSpendLimit__MonthlyLimitUsd"] = "250" },
            staging: new() { ["Scheduling__RunScheduledJobs"] = "false", ["AiSpendLimit__MonthlyLimitUsd"] = "250" });

        var result = await NewWriter(arm).MergeAsync(NewRequest(), CancellationToken.None);

        result.Should().BeEquivalentTo(new AppServiceSettingsWriteResult.Success(new[] { "production", "staging" }));
        arm.Writes.Select(w => w.Path).Should().Equal(
            $"{SitePath}/config/appsettings",
            $"{SitePath}/slots/staging/config/appsettings");

        arm.Writes[0].Settings.Should().BeEquivalentTo(new Dictionary<string, string>
        {
            ["WEBSITE_RUN_FROM_PACKAGE"] = "1",
            ["AiSpendLimit__MonthlyLimitUsd"] = "250",
            ["AzureOpenAI__Endpoint"] = KeyVaultRef,
            ["CosmosPersistence__Endpoint"] = SecretLookingValue,
            ["Customer__Id"] = "acme",
        }, "the PUT replaces the whole dictionary — every existing production setting must be in it");
        arm.Writes[1].Settings.Should().BeEquivalentTo(new Dictionary<string, string>
        {
            ["Scheduling__RunScheduledJobs"] = "false",
            ["AiSpendLimit__MonthlyLimitUsd"] = "250",
            ["AzureOpenAI__Endpoint"] = KeyVaultRef,
            ["CosmosPersistence__Endpoint"] = SecretLookingValue,
            ["Customer__Id"] = "acme",
        }, "the staging slot gets the same settings so a swap cannot drop one, and keeps its own");
    }

    [Fact]
    public async Task MergeAsync_ASettingHoldsAnotherValue_OverwritesOnlyThatSetting()
    {
        var arm = new FakeAppServiceArm(
            production: new() { ["Customer__Id"] = "someone-else", ["AzureOpenAI__Endpoint"] = KeyVaultRef, ["CosmosPersistence__Endpoint"] = SecretLookingValue },
            staging: new(Requested));

        var result = await NewWriter(arm).MergeAsync(NewRequest(), CancellationToken.None);

        result.Should().BeEquivalentTo(new AppServiceSettingsWriteResult.Success(new[] { "production" }));
        arm.Writes.Should().ContainSingle().Which.Settings["Customer__Id"].Should().Be("acme");
    }

    // ---------- task 255: an exclusive list key — stale indices are removed ----------

    [Fact]
    public void MergeAppSettings_ExclusiveListKey_RemovesEveryOtherChildOfTheList_AndKeepsTheRest()
    {
        var current = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["WorkforceIdentity__CustomerTenantIds__0"] = "tenant-a",
            ["WorkforceIdentity__CustomerTenantIds__1"] = "tenant-dropped",
            ["workforceidentity__customertenantids__5"] = "case-variant",   // .NET binds it too
            ["WorkforceIdentity:CustomerTenantIds:2"] = "colon-form",       // and this
            ["WorkforceIdentity__CustomerTenantIds"] = "bare",              // and the bare key
            ["WorkforceIdentity__Other"] = "kept",                          // a sibling, not under the list
            ["WorkforceIdentity__CustomerTenantIdsExtra"] = "kept",         // a prefix match, not a child
            ["Unrelated"] = "kept",
        };
        var requested = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["WorkforceIdentity__CustomerTenantIds__0"] = "tenant-a",
        };

        var (settings, changed) = ArmAppServiceSettingsWriter.MergeAppSettings(
            current, requested, ["WorkforceIdentity__CustomerTenantIds"]);

        settings.Should().BeEquivalentTo(new Dictionary<string, string>
        {
            ["WorkforceIdentity__CustomerTenantIds__0"] = "tenant-a",
            ["WorkforceIdentity__Other"] = "kept",
            ["WorkforceIdentity__CustomerTenantIdsExtra"] = "kept",
            ["Unrelated"] = "kept",
        }, "a tenant dropped from the list must not keep admitting its employees from a stale index");
        changed.Should().BeEquivalentTo(
            "WorkforceIdentity__CustomerTenantIds__1", "workforceidentity__customertenantids__5",
            "WorkforceIdentity:CustomerTenantIds:2", "WorkforceIdentity__CustomerTenantIds");
    }

    [Fact]
    public void MergeAppSettings_ExclusiveListAlreadyExact_ChangesNothing()
    {
        var current = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["WorkforceIdentity__CustomerTenantIds__0"] = "tenant-a",
            ["Unrelated"] = "kept",
        };

        var (_, changed) = ArmAppServiceSettingsWriter.MergeAppSettings(
            current, new Dictionary<string, string> { ["WorkforceIdentity__CustomerTenantIds__0"] = "tenant-a" },
            ["WorkforceIdentity__CustomerTenantIds"]);

        changed.Should().BeEmpty("a re-run with the same list writes nothing — no restart");
    }

    [Fact]
    public void MergeAppSettings_NoExclusiveListKeys_NeverRemovesAnything()
    {
        var current = new Dictionary<string, string> { ["WorkforceIdentity__CustomerTenantIds__1"] = "x" };

        var (settings, changed) = ArmAppServiceSettingsWriter.MergeAppSettings(current, new Dictionary<string, string>());

        settings.Should().ContainKey("WorkforceIdentity__CustomerTenantIds__1");
        changed.Should().BeEmpty();
    }

    [Fact]
    public async Task MergeAsync_ExclusiveListKey_RemovesStaleIndicesOnBothSlots()
    {
        var arm = new FakeAppServiceArm(
            production: new(Requested) { ["WorkforceIdentity__CustomerTenantIds__1"] = "dropped" },
            staging: new(Requested) { ["WorkforceIdentity__CustomerTenantIds__1"] = "dropped" });

        var result = await NewWriter(arm).MergeAsync(
            NewRequest() with { ExclusiveListKeys = ["WorkforceIdentity__CustomerTenantIds"] }, CancellationToken.None);

        result.Should().BeEquivalentTo(new AppServiceSettingsWriteResult.Success(new[] { "production", "staging" }));
        arm.Writes.Should().HaveCount(2).And.OnlyContain(w => !w.Settings.ContainsKey("WorkforceIdentity__CustomerTenantIds__1"));
    }

    [Fact]
    public async Task MergeAsync_BothSlotsAlreadyMatch_WritesNothing()
    {
        var arm = new FakeAppServiceArm(
            production: new(Requested) { ["Extra"] = "kept" },
            staging: new(Requested));

        var result = await NewWriter(arm).MergeAsync(NewRequest(), CancellationToken.None);

        result.Should().BeEquivalentTo(new AppServiceSettingsWriteResult.Success(Array.Empty<string>()));
        arm.Writes.Should().BeEmpty("a re-run changes nothing — no PUT, so no BFF restart");
    }

    [Fact]
    public async Task MergeAsync_StagingSlotMissing_FailsNamingTheSlot_AfterProductionWasWritten()
    {
        var arm = new FakeAppServiceArm(production: new(), staging: null);

        var result = await NewWriter(arm).MergeAsync(NewRequest(), CancellationToken.None);

        var failure = result.Should().BeOfType<AppServiceSettingsWriteResult.Failure>().Subject;
        failure.Diagnostic.Should().Contain("staging slot").And.Contain(AppServiceName).And.Contain("404")
            .And.Contain("Already written: production");
        arm.Writes.Should().ContainSingle("production was merged before the staging slot was found missing");
    }

    [Fact]
    public async Task MergeAsync_ArmRefusesTheWrite_FailsWithoutLeakingAValue()
    {
        var arm = new FakeAppServiceArm(production: new(), staging: new(), rejectWrites: true);

        var result = await NewWriter(arm).MergeAsync(NewRequest(), CancellationToken.None);

        var failure = result.Should().BeOfType<AppServiceSettingsWriteResult.Failure>().Subject;
        failure.Diagnostic.Should().Contain("production slot").And.Contain("AuthorizationFailed");
        failure.Diagnostic.Should().NotContain(SecretLookingValue, "setting values never reach a diagnostic");
    }

    // ---------- never written: the settings a person sets with the owner's go ----------

    [Theory]
    [InlineData("ExternalAccess__FlaggedOfficeEdit__Enabled")]
    [InlineData("EmailDocumentFilingAlignment__WritesEnabled")]
    [InlineData("externalaccess__flaggedofficeedit__enabled")]
    [InlineData("ExternalAccess:FlaggedOfficeEdit:Enabled")]
    [InlineData("EmailDocumentFilingAlignment:WritesEnabled")]
    public async Task MergeAsync_ASettingL2NeverWrites_IsRefusedBeforeAnyArmCall(string name)
    {
        var arm = new FakeAppServiceArm(production: new(), staging: new());
        var settings = new Dictionary<string, string>(Requested, StringComparer.Ordinal) { [name] = "true" };

        var result = await NewWriter(arm).MergeAsync(NewRequest() with { Settings = settings }, CancellationToken.None);

        var failure = result.Should().BeOfType<AppServiceSettingsWriteResult.Failure>().Subject;
        failure.Diagnostic.Should().Contain("never").And.Contain("Nothing was read or written")
            .And.NotContain(KeyVaultRef, "setting values never reach a diagnostic");
        arm.Calls.Should().Be(0, "the refusal comes before any ARM read or write");
        arm.Writes.Should().BeEmpty();
    }

    [Theory]
    [InlineData("ExternalAccess")]
    [InlineData("ExternalAccess__FlaggedOfficeEdit")]
    [InlineData("EmailDocumentFilingAlignment")]
    public async Task MergeAsync_AnExclusiveListKeyThatWouldRemoveASettingL2NeverWrites_IsRefused(string listKey)
    {
        var arm = new FakeAppServiceArm(production: new(), staging: new());

        var result = await NewWriter(arm).MergeAsync(NewRequest() with { ExclusiveListKeys = [listKey] }, CancellationToken.None);

        result.Should().BeOfType<AppServiceSettingsWriteResult.Failure>();
        arm.Calls.Should().Be(0);
    }

    [Fact]
    public async Task MergeAsync_H11bsThreeSwitches_AndH4bsSettings_AreNotRefused()
    {
        var arm = new FakeAppServiceArm(production: new(), staging: new());
        var switches = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["ExternalAccess__ExternalTeamShare__WritesEnabled"] = "true",
            ["ExternalAccess__ExternalTeamShare__ReownWritesEnabled"] = "true",
            ["ExternalAccess__FlaggedUserPlacement__WritesEnabled"] = "true",
            ["EmailDocumentFilingAlignment__ManualMaxPerRun"] = "50",
        };

        (await NewWriter(arm).MergeAsync(NewRequest() with { Settings = switches }, CancellationToken.None))
            .Should().BeEquivalentTo(new AppServiceSettingsWriteResult.Success(new[] { "production", "staging" }));
        (await NewWriter(arm).MergeAsync(
                NewRequest() with { ExclusiveListKeys = ["WorkforceIdentity__CustomerTenantIds"] }, CancellationToken.None))
            .Should().BeOfType<AppServiceSettingsWriteResult.Success>("must-not-fire control: H4b's own merge");
        arm.Writes.Should().HaveCount(4);
    }

    // ---------- P2-C: the read side (H11b reads back the switches it merges) ----------

    [Fact]
    public async Task ReadAsync_ReturnsOnlyTheNamedSettings_FromBothSlots_AndWritesNothing()
    {
        var arm = new FakeAppServiceArm(
            production: new() { ["Switch__A"] = "true", ["Customer__Id"] = "acme" },
            staging: new() { ["Switch__A"] = "false", ["Switch__B"] = "true" });

        var result = await NewWriter(arm).ReadAsync(
            new AppServiceSettingsReadRequest(SubscriptionId, ResourceGroupName, AppServiceName, ["Switch__A", "Switch__B"]),
            CancellationToken.None);

        var read = result.Should().BeOfType<AppServiceSettingsReadResult.Read>().Subject;
        read.Slots["production"].Should().BeEquivalentTo(new Dictionary<string, string> { ["Switch__A"] = "true" });
        read.Slots["staging"].Should().BeEquivalentTo(new Dictionary<string, string> { ["Switch__A"] = "false", ["Switch__B"] = "true" });
        arm.Writes.Should().BeEmpty("a read never PUTs");
    }

    [Fact]
    public async Task ReadAsync_StagingSlotMissing_FailsNamingTheSlot_WithoutAValue()
    {
        var arm = new FakeAppServiceArm(production: new() { ["Switch__A"] = SecretLookingValue }, staging: null);

        var result = await NewWriter(arm).ReadAsync(
            new AppServiceSettingsReadRequest(SubscriptionId, ResourceGroupName, AppServiceName, ["Switch__A"]), CancellationToken.None);

        var failure = result.Should().BeOfType<AppServiceSettingsReadResult.Failure>().Subject;
        failure.Diagnostic.Should().Contain("staging slot").And.Contain("404").And.NotContain(SecretLookingValue);
    }

    [Fact]
    public async Task ReadAsync_NoNames_ReturnsEverySettingOfBothSlots()
    {
        var arm = new FakeAppServiceArm(
            production: new() { ["Switch__A"] = "false", ["Not__Known__Here"] = "x" }, staging: new() { ["Only__Staging"] = "" });

        var result = await NewWriter(arm).ReadAsync(
            new AppServiceSettingsReadRequest(SubscriptionId, ResourceGroupName, AppServiceName, Names: null), CancellationToken.None);

        var read = result.Should().BeOfType<AppServiceSettingsReadResult.Read>().Subject;
        read.Slots["production"].Should().BeEquivalentTo(new Dictionary<string, string> { ["Switch__A"] = "false", ["Not__Known__Here"] = "x" });
        read.Slots["staging"].Should().BeEquivalentTo(new Dictionary<string, string> { ["Only__Staging"] = "" });
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, "ResourceNotFound", true)]
    [InlineData(HttpStatusCode.NotFound, "ResourceGroupNotFound", true)]
    [InlineData(HttpStatusCode.NotFound, "SubscriptionNotFound", false)]
    [InlineData(HttpStatusCode.Forbidden, "AuthorizationFailed", false)]
    public async Task ReadAsync_MissingAppIsAnswer_LeavesOutOnlyAnAppThatIsNotThere(HttpStatusCode status, string code, bool left)
    {
        var writer = new ArmAppServiceSettingsWriter(
            ArmSdkTestFakes.NewArmClient(ArmSdkTestFakes.NewHandler(_ =>
                ArmSdkTestFakes.JsonResponse(status, ArmSdkTestFakes.ArmErrorBody(code, "refused")))),
            NullLogger<ArmAppServiceSettingsWriter>.Instance);

        var result = await writer.ReadAsync(
            new AppServiceSettingsReadRequest(SubscriptionId, ResourceGroupName, AppServiceName, Names: null, MissingAppIsAnswer: true),
            CancellationToken.None);

        if (left)
        {
            result.Should().BeOfType<AppServiceSettingsReadResult.Read>().Which.Slots.Should().BeEmpty();
        }
        else
        {
            result.Should().BeOfType<AppServiceSettingsReadResult.Failure>().Which.Diagnostic.Should().Contain(code);
        }
    }

    // ---------- names in another casing ----------

    [Fact]
    public async Task Names_AreComparedCaseInsensitively_ByTheReadAndTheMerge()
    {
        var arm = new FakeAppServiceArm(production: new() { ["switch__a"] = "false", ["some__list__9"] = "x" }, staging: new() { ["switch__a"] = "true" });
        var writer = NewWriter(arm);

        var read = (await writer.ReadAsync(new AppServiceSettingsReadRequest(SubscriptionId, ResourceGroupName, AppServiceName, ["Switch__A"]),
            CancellationToken.None)).Should().BeOfType<AppServiceSettingsReadResult.Read>().Subject;
        read.Slots["production"].GetValueOrDefault("Switch__A").Should().Be("false");

        await writer.MergeAsync(new AppServiceSettingsWriteRequest(SubscriptionId, ResourceGroupName, AppServiceName,
            new Dictionary<string, string> { ["Switch__A"] = "true", ["Some__List__9"] = "x" }, ["Some__List"]), CancellationToken.None);
        arm.Writes[0].Settings.Should().BeEquivalentTo(new Dictionary<string, string> { ["switch__a"] = "true", ["some__list__9"] = "x" });
    }

    // ---------- ARM's text stays out ----------

    [Theory]
    [InlineData("read")]
    [InlineData("merge")]
    [InlineData("merge, no answer from ARM")]
    public async Task Failures_KeepStatusCodeSlotAndApp_NeverArmsText(string call)
    {
        const string body = """{"error":{"code":"BadRequest","message":"Some__Name = zq7 and say \"hi\" + <b> are refused."}}""";
        var logger = new TextLogger<ArmAppServiceSettingsWriter>();
        var writer = new ArmAppServiceSettingsWriter(ArmSdkTestFakes.NewArmClient(ArmSdkTestFakes.NewHandler(request =>
            call == "merge, no answer from ARM" ? throw new HttpRequestException("zq7")
            : call == "merge" && request.Method == HttpMethod.Post
                ? ArmSdkTestFakes.JsonResponse(HttpStatusCode.OK, """{"id":"/x","name":"appsettings","type":"Microsoft.Web/sites/config","properties":{}}""")
                : ArmSdkTestFakes.JsonResponse(HttpStatusCode.BadRequest, body))), logger);

        var diagnostic = call == "read"
            ? (await writer.ReadAsync(new AppServiceSettingsReadRequest(SubscriptionId, ResourceGroupName, AppServiceName, null), CancellationToken.None))
                .Should().BeOfType<AppServiceSettingsReadResult.Failure>().Subject.Diagnostic
            : (await writer.MergeAsync(NewRequest(), CancellationToken.None)).Should().BeOfType<AppServiceSettingsWriteResult.Failure>().Subject.Diagnostic;

        diagnostic.Should().Contain("production slot").And.Contain(AppServiceName)
            .And.Contain(call.EndsWith("ARM", StringComparison.Ordinal) ? "HttpRequestException" : "HTTP 400, BadRequest");
        foreach (var text in logger.Texts.Append(diagnostic))
        {
            text.Should().NotContain("zq7").And.NotContain("hi").And.NotContain("refused");
        }
        logger.Texts.Should().NotBeEmpty();
    }

    [Theory]
    [InlineData("Some code with zq7 in it", "HTTP 400, no-error-code")]
    [InlineData(null, "HTTP 400, no-error-code")]
    [InlineData("AuthorizationFailed", "HTTP 400, AuthorizationFailed")]
    public void SettingsCallFault_AnErrorCodeThatIsNotOne_IsLeftOut(string? code, string expected)
        => SettingsCallFault.Of(new Azure.RequestFailedException(400, "zq7", code, new InvalidOperationException("zq7"))).Should().Be(expected);

    // ---------- helpers ----------

    private static string SitePath =>
        $"/subscriptions/{SubscriptionId}/resourceGroups/{ResourceGroupName}/providers/Microsoft.Web/sites/{AppServiceName}";

    private static AppServiceSettingsWriteRequest NewRequest() => new(SubscriptionId, ResourceGroupName, AppServiceName, Requested);

    private static ArmAppServiceSettingsWriter NewWriter(FakeAppServiceArm arm) => new(
        ArmSdkTestFakes.NewArmClient(ArmSdkTestFakes.NewHandler(arm.Respond)),
        NullLogger<ArmAppServiceSettingsWriter>.Instance);

    /// <summary>
    /// Canned ARM for one site and its staging slot (<c>null</c> = no slot): answers the calls the writer makes and
    /// records each PUT's path + settings, in order. Anything else is a 404 so an unexpected call surfaces.
    /// </summary>
    private sealed class FakeAppServiceArm
    {
        private readonly Dictionary<string, string> _production;
        private readonly Dictionary<string, string>? _staging;
        private readonly bool _rejectWrites;

        public FakeAppServiceArm(Dictionary<string, string> production, Dictionary<string, string>? staging, bool rejectWrites = false)
        {
            _production = production;
            _staging = staging;
            _rejectWrites = rejectWrites;
        }

        public List<(string Path, Dictionary<string, string> Settings)> Writes { get; } = new();

        /// <summary>Every ARM request answered, read or write.</summary>
        public int Calls { get; private set; }

        public HttpResponseMessage Respond(HttpRequestMessage request)
        {
            Calls++;
            var path = request.RequestUri!.AbsolutePath;
            var production = $"{SitePath}/config/appsettings";
            var staging = $"{SitePath}/slots/staging/config/appsettings";

            if (Is(path, production + "/list") && request.Method == HttpMethod.Post)
            {
                return Settings(production, _production);
            }
            if (Is(path, $"{SitePath}/slots/staging") && request.Method == HttpMethod.Get)
            {
                return _staging is null
                    ? ArmSdkTestFakes.JsonResponse(HttpStatusCode.NotFound, ArmSdkTestFakes.ArmErrorBody(
                        "ResourceNotFound", "The Resource 'Microsoft.Web/sites/slots/staging' was not found."))
                    : Json(new { id = $"{SitePath}/slots/staging", name = $"{AppServiceName}/staging", location = "westus2", properties = new { } });
            }
            if (Is(path, staging + "/list") && request.Method == HttpMethod.Post && _staging is not null)
            {
                return Settings(staging, _staging);
            }
            if ((Is(path, production) || Is(path, staging)) && request.Method == HttpMethod.Put)
            {
                if (_rejectWrites)
                {
                    return ArmSdkTestFakes.JsonResponse(HttpStatusCode.Forbidden, ArmSdkTestFakes.ArmErrorBody(
                        "AuthorizationFailed", "The client does not have authorization to perform action Microsoft.Web/sites/config/write."));
                }
                var body = request.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
                using var document = JsonDocument.Parse(body);
                var written = document.RootElement.GetProperty("properties").EnumerateObject()
                    .ToDictionary(p => p.Name, p => p.Value.GetString()!, StringComparer.Ordinal);
                Writes.Add((path, written));
                return Settings(path, written);
            }

            return ArmSdkTestFakes.JsonResponse(HttpStatusCode.NotFound,
                ArmSdkTestFakes.ArmErrorBody("NotFound", $"Unexpected {request.Method} {path}"));
        }

        private static bool Is(string path, string expected) => string.Equals(path, expected, StringComparison.OrdinalIgnoreCase);

        private static HttpResponseMessage Settings(string resourceId, Dictionary<string, string> settings)
            => Json(new { id = resourceId, name = "appsettings", type = "Microsoft.Web/sites/config", properties = settings });

        private static HttpResponseMessage Json(object body)
            => ArmSdkTestFakes.JsonResponse(HttpStatusCode.OK, JsonSerializer.Serialize(body));
    }
}
