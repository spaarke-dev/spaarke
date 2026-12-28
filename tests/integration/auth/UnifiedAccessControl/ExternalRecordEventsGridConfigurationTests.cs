// spaarke-SPA-external-access-platform-r4 D-25 (#2960): the "External record events" sprk_gridconfiguration row.
//
// KEEP-path classification (ADR-038 §2 path #1 security-auth): the `grid-configuration` external module admits a STATIC set of
// grid-configuration ids (ExternalAccessModule.OutsideCounselGridConfigurationIds) and refuses every other id, fail closed. Which
// ids an external caller may read is an AUTHORIZATION decision, so this file lives under tests/integration/auth/**. It compiles
// into Sprk.Bff.Api.Tests through the csproj auth glob. It is the twin of ExternalRecordDocumentsGridConfigurationTests (task 023b).
//
// WHAT IS UNDER TEST.
//   • The REAL production registration (ExternalAccessModule) through the REAL single-record pipeline
//     (ExternalModuleDataEndpoints.GetScopedRecordCoreAsync), with a test double for the one thing that cannot run in-process
//     (the app-only Dataverse read). The double counts its calls, so "Dataverse was not read" is asserted, not inferred.
//   • The committed definition (config/external-record-events.gridconfiguration.json): its id, entity, columns and labels, and the fact that
//     sprk_event has NO external module (the grid's rows come from the events route (ExternalEventDto); its column metadata is the SPA's own, typed
//     against that DTO), so a module appearing later is a decision to take, not a silent change.
//
// Must-fire / must-not-fire pairs: the new id is admitted (and the others still are, in ExternalRecordDocumentsGridConfigurationTests'
// exact-set test); an unlisted id and an id one digit off the new one are refused with the same 403 and no read.
//
// Banned-pattern compliance (ADR-038): no Mock<HttpMessageHandler>, no DI-registration assertions, no constructor null-checks.
// Names are {Method}_{Scenario}_{ExpectedResult}.

using System.Text.Json.Nodes;
using System.Xml.Linq;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Sprk.Bff.Api.Api.ExternalAccess;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Tests.Api.ExternalAccess;
using Xunit;

namespace Sprk.Bff.Api.Tests.AccessControl;

public sealed class ExternalRecordEventsGridConfigurationTests : IClassFixture<ExternalAccessContractFixture>
{
    private const string GridConfigurationEntity = "sprk_gridconfiguration";
    private const string ListEntity = "sprk_event";

    /// <summary>The new row's fixed id (config/external-record-events.gridconfiguration.json; the SPA's RECORD_EVENTS_GRID constant).</summary>
    private static readonly Guid RecordEventsGridId = Guid.Parse("2783b41c-d54c-43e2-82f4-52d2d18ca5fa");

    private readonly ExternalAccessContractFixture _fixture;

    public ExternalRecordEventsGridConfigurationTests(ExternalAccessContractFixture fixture)
    {
        _fixture = fixture;
        _fixture.Reset();
    }

    private ExternalModuleRegistry ProductionRegistry() =>
        _fixture.Services.GetRequiredService<ExternalModuleRegistry>();

    /// <summary>A CIAM contact with NO grants at all: the grid-configuration module's set does not depend on the caller, so any
    /// refusal or admission below comes from the static id set alone.</summary>
    private static CallerPrincipal CallerWithNoGrants() => new()
    {
        Plane = CallerPrincipalPlane.CiamContact,
        ContactId = Guid.NewGuid(),
        Email = "external@lawfirm.test",
        Oid = Guid.NewGuid().ToString(),
        ProjectAccess = Array.Empty<CallerProjectAccess>(),
    };

    /// <summary>The app-only single-record read, replaced; records every call.</summary>
    private sealed class RecordDouble
    {
        private readonly IReadOnlyDictionary<string, object?> _record;

        public RecordDouble(IReadOnlyDictionary<string, object?> record) => _record = record;

        public int Calls { get; private set; }

        public Task<IReadOnlyDictionary<string, object?>> Read(string entity, Guid id, string[]? columns, CancellationToken ct)
        {
            Calls++;
            return Task.FromResult(_record);
        }
    }

    private static RecordDouble ConfigRecord(Guid id) => new(new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
    {
        ["sprk_gridconfigurationid"] = id,
        ["sprk_name"] = "External record events",
        ["sprk_configjson"] = "{\"_version\":\"1.0\"}",
    });

    private Task<IResult> ReadConfiguration(Guid id, RecordDouble dataverse) =>
        ExternalModuleDataEndpoints.GetScopedRecordCoreAsync(
            GridConfigurationEntity, id, "sprk_configjson", CallerWithNoGrants(), ProductionRegistry(), dataverse.Read,
            NullLogger.Instance, CancellationToken.None);

    /// <summary>A refusal from the Tier-2 gate is a 403 whose stable code is in the <c>reasonCode</c> extension
    /// (<c>ProblemDetailsHelper.Forbidden</c>); a column refusal uses <c>errorCode</c>.</summary>
    private static void ShouldBeForbidden(IResult result, string reasonCode)
    {
        var problem = result.Should().BeOfType<ProblemHttpResult>().Subject;
        problem.StatusCode.Should().Be(StatusCodes.Status403Forbidden);
        problem.ProblemDetails.Extensions.Should().ContainKey("reasonCode").WhoseValue.Should().Be(reasonCode);
    }

    // ═════════════════════════════════════════════════════════════════════════════
    // 1. THE ID ADMISSION (grid-configuration module)
    // ═════════════════════════════════════════════════════════════════════════════

    [Fact]
    public async Task GetScopedRecord_ForTheExternalRecordEventsGridConfiguration_ReadsItsConfigJson()
    {
        var dataverse = ConfigRecord(RecordEventsGridId);

        var result = await ReadConfiguration(RecordEventsGridId, dataverse);

        var record = result.Should().BeOfType<Ok<IReadOnlyDictionary<string, object?>>>().Subject.Value!;
        dataverse.Calls.Should().Be(1);
        record.Should().ContainKey("sprk_configjson", "the shared DataGrid's config load is exactly this read");
    }

    [Fact]
    public async Task GetScopedRecord_ForAnUnlistedGridConfigurationId_RefusesWithoutReading()
    {
        var dataverse = ConfigRecord(Guid.NewGuid());

        var result = await ReadConfiguration(Guid.NewGuid(), dataverse);

        ShouldBeForbidden(result, ExternalModuleDataEndpoints.DenyRecordNotAccessible);
        dataverse.Calls.Should().Be(0, "an id outside the static set is refused before any Dataverse read");
    }

    [Fact]
    public async Task GetScopedRecord_ForAnIdOneDigitOffTheNewOne_RefusesWithoutReading()
    {
        // Pins the exact id: a mistyped or neighbouring id must not be admitted by accident.
        var neighbour = Guid.Parse("2783b41c-d54c-43e2-82f4-52d2d18ca5fb");
        var dataverse = ConfigRecord(neighbour);

        var result = await ReadConfiguration(neighbour, dataverse);

        ShouldBeForbidden(result, ExternalModuleDataEndpoints.DenyRecordNotAccessible);
        dataverse.Calls.Should().Be(0);
    }

    // ═════════════════════════════════════════════════════════════════════════════
    // 2. THE COMMITTED DEFINITION
    // ═════════════════════════════════════════════════════════════════════════════

    private static JsonObject LoadDefinition()
    {
        var path = Path.Combine(RepoRoot(), "config", "external-record-events.gridconfiguration.json");
        return JsonNode.Parse(File.ReadAllText(path))!.AsObject();
    }

    private static string RepoRoot()
    {
        var dir = AppContext.BaseDirectory;
        while (dir is not null)
        {
            var git = Path.Combine(dir, ".git");
            if (Directory.Exists(git) || File.Exists(git))
            {
                return dir;
            }
            dir = Directory.GetParent(dir)?.FullName;
        }
        throw new InvalidOperationException("Repository root not found above " + AppContext.BaseDirectory);
    }

    [Fact]
    public void Definition_NamesTheAdmittedIdTheEntityAndTheListsColumns()
    {
        var def = LoadDefinition();

        Guid.Parse(def["id"]!.GetValue<string>()).Should().Be(RecordEventsGridId, "the file and the BFF set must name the same id");
        def["name"]!.GetValue<string>().Should().Be("External record events");
        def["entity"]!.GetValue<string>().Should().Be(ListEntity);

        var config = def["configJson"]!.AsObject();
        config["_version"]!.GetValue<string>().Should().Be("1.0", "the shared DataGrid reads the v1.0 schema");
        config["source"]!["type"]!.GetValue<string>().Should().Be("inline");
        config["display"]!["truncateWithTooltip"]!.GetValue<bool>().Should().BeTrue();

        var layout = XDocument.Parse(config["source"]!["layoutXml"]!.GetValue<string>());
        layout.Descendants("cell").Select(c => (string)c.Attribute("name")!)
            .Should().Equal("sprk_name", "eventTypeName", "sprk_status", "sprk_priority", "sprk_duedate", "assignedToName", "sprk_description", "createdon");
        config["columns"]!["sprk_name"]!["label"]!.GetValue<string>().Should().Be("Event");
        config["columns"]!["eventTypeName"]!["label"]!.GetValue<string>().Should().Be("Type");
        config["columns"]!["sprk_status"]!["label"]!.GetValue<string>().Should().Be("Status");
        config["columns"]!["sprk_priority"]!["label"]!.GetValue<string>().Should().Be("Priority");
        config["columns"]!["sprk_duedate"]!["label"]!.GetValue<string>().Should().Be("Due");
        config["columns"]!["assignedToName"]!["label"]!.GetValue<string>().Should().Be("Assigned to");
        config["columns"]!["sprk_description"]!["label"]!.GetValue<string>().Should().Be("Description");
        config["columns"]!["createdon"]!["label"]!.GetValue<string>().Should().Be("Added");
        // Owner decision 2026-12-11: all eight columns (the list is full width below the record columns), never the 2026-12-06 three (Event, Status, Due).
        config["columns"]!.AsObject().Select(c => c.Key).Should().Equal("sprk_name", "eventTypeName", "sprk_status", "sprk_priority", "sprk_duedate", "assignedToName", "sprk_description", "createdon");
    }

    [Fact]
    public void ListEntity_HasNoExternalModule_SoTheSpaAnswersItsColumnMetadata()
    {
        // The grid's metadata read goes through the module read seam, which the BFF answers only for an entity that has a module.
        // The Events list is hosted on route DTOs, and the SPA supplies the metadata itself (api/hostGridMetadata.ts). If a module
        // for this entity is ever added, this test fails so the SPA definition can be reconsidered, not silently shadowed.
        ProductionRegistry().FindByEntity(ListEntity).Should().BeNull();
    }
}
