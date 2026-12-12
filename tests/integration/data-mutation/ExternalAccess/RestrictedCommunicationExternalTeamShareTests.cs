using System.Text.Json;
using System.Text.RegularExpressions;
using FluentAssertions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Infrastructure.ExternalAccess;
using Sprk.Bff.Api.Services.Access;
using Sprk.Bff.Api.Services.Communication;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Tests.AccessControl;
using Sprk.Bff.Api.Tests.Infrastructure.ExternalAccess;
using Xunit;

namespace Sprk.Bff.Api.Tests.DataMutation.ExternalAccess;

/// <summary>
/// spaarkeai-word-add-in-r1 task 160 (uac-r2 must-fire, fix round 1): <see cref="ExternalVisibility"/>'s document verdicts feed the
/// External-team share synchronizer, so a document shared with the External Collaborators team whose FIRST communication turns
/// Restricted loses that share, and the removal is counted (<see cref="ExternalTeamShareResult.TeamRevokes"/>, the table's
/// <c>RevokeRows</c>) and logged (the synchronizer's per-table outcome line). Mirror: a communication that stays Standard keeps it.
/// </summary>
/// <remarks>
/// <para><b>What runs for real.</b> The REAL <see cref="ExternalTeamShareSynchronizer"/> over <see cref="SecureChildShareWorld"/>
/// and <see cref="FakeRecordShareTable"/> (as in <c>ExternalTeamShareTests</c>), with its visibility seam bound the way
/// <c>AddExternalAccess</c> binds it: the REAL <see cref="ExternalVisibility.DecideAsync"/>, whose document node is decided by the
/// REAL <see cref="ExternalDocumentNarrowing"/> (and so the REAL 065 gate with the task 160 leg). The predicate reads through
/// <see cref="ExternalVisibilityTests.World"/> (the same matter and document ids), whose Web API answers the communication's own
/// <c>sprk_accesspermission</c> as the test sets it. Nothing about the verdict is substituted.</para>
/// <para>The communication is NOT internal-only and on an EXPLICITLY Open thread, and the matter is ordinary, so the
/// communication's own value is the only variable.</para>
/// </remarks>
[Trait("category", "external-access")]
[Trait("status", "new")]
public sealed class RestrictedCommunicationExternalTeamShareTests
{
    private const int ReadAppendTo = 17;
    private const int Open = 100000000;
    private const int Standard = 100000000;
    private const int Restricted = 100000002;

    private static readonly Guid ExternalBu = Guid.Parse("e7000000-0160-4c00-8000-000000000001");
    private static readonly Guid ExternalTeam = Guid.Parse("e7000000-0160-4c00-8000-000000000002");
    private static readonly Guid DirectBu = Guid.Parse("e7000000-0160-4c00-8000-000000000003");
    private static readonly Guid DirectTeam = Guid.Parse("e7000000-0160-4c00-8000-000000000004");

    private readonly FakeRecordShareTable _shares = new();
    private readonly OutcomeLog _log = new();
    private readonly ExternalVisibilityTests.World _visibility = new();
    private readonly Guid _matter;
    private readonly Guid _communication;
    private readonly Guid _document;
    private readonly SecureChildShareWorld _world;
    private int _access = Standard;

    public RestrictedCommunicationExternalTeamShareTests()
    {
        _matter = _visibility.Root();
        _communication = _visibility.Communication(internalOnly: false, _visibility.Thread(Open), _matter);
        _document = _visibility.Document(communication: _communication, matter: _matter);

        _world = SecureChildShareWorld.Standard();
        _world.Add("businessunit", ExternalBu, ("name", "External Collaborators"),
            ("parentbusinessunitid", new EntityReference("businessunit", SecureChildShareWorld.GeneralBu)));
        _world.Team(ExternalTeam, ExternalBu, "External Collaborators", isDefault: true, teamType: 0);
        _world.OrdinaryRoot("sprk_matter", _matter)
            .OrdinaryChild("sprk_document", _document, ("sprk_matter", "sprk_matter", _matter));

        // The document is shared with the External team today (its communication was Standard when it was granted).
        _shares.Seed("sprk_document", _document, DataversePrincipalRef.Team(ExternalTeam), ReadAppendTo);
    }

    [Fact]
    public async Task ADocumentWhoseCommunicationTurnsRestricted_LosesItsExternalTeamShare_AndTheRemovalIsCountedAndLogged()
    {
        var whileStandard = await Sync();
        _shares.MaskOf("sprk_document", _document, DataversePrincipalRef.Team(ExternalTeam)).Should().Be(ReadAppendTo);
        whileStandard.TeamRevokes.Should().Be(0);
        _shares.WriteLog.Should().BeEmpty("a visible, already shared document needs no write");

        _access = Restricted;
        var result = await Sync();

        _shares.MaskOf("sprk_document", _document, DataversePrincipalRef.Team(ExternalTeam)).Should().BeNull(
            "the document's first communication is Restricted, so the predicate hides it and the team share ends");
        _shares.WriteLog.Should().ContainSingle().Which.Action.Should().Be("RevokeAccess");
        result.Status.Should().Be(ExternalTeamShareStatus.Completed);
        result.TeamRevokes.Should().Be(1, "the removal is counted");
        result.Tables.Should().ContainSingle(t => t.Table == "sprk_document")
            .Which.RevokeRows.Should().Equal(_document);
        _log.Lines.Should().ContainSingle(l => l.Contains("table=sprk_document") && l.Contains("teamRevokes=1"))
            .Which.Should().Contain("applied").And.Contain(_document.ToString(), "the removal is logged with its row");
    }

    [Fact]
    public async Task Mirror_ADocumentWhoseCommunicationStaysStandard_KeepsItsExternalTeamShare()
    {
        await Sync();
        var result = await Sync();

        _shares.MaskOf("sprk_document", _document, DataversePrincipalRef.Team(ExternalTeam)).Should().Be(ReadAppendTo);
        _shares.WriteLog.Should().BeEmpty();
        result.TeamRevokes.Should().Be(0);
        _log.Lines.Should().NotContain(l => l.Contains("teamRevokes=1"));
    }

    // ── The engine, bound as AddExternalAccess binds it ──────────────────────────────────────────────────────────

    private Task<ExternalTeamShareResult> Sync() =>
        Engine().SyncRowsAsync([("sprk_document", _document)], "test", CancellationToken.None);

    private ExternalTeamShareSynchronizer Engine()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["SecureRecord:BusinessUnitName"] = SecureChildShareWorld.SecureBuName,
            ["SecureRecord:OwnerTeamName"] = SecureChildShareWorld.SecureOwnerTeamName,
            [ExternalTeamShareSynchronizer.WritesEnabledConfigKey] = "true",
        }).Build();
        var entities = SecureChildShareWorld.EntitiesOver(() => _world).Object;
        var readers = Readers();
        return new ExternalTeamShareSynchronizer(
            entities, _shares, (rows, ct) => ExternalVisibility.DecideAsync(rows, readers, ct), configuration, _log,
            ownership: new RecordOwnershipResolver(entities, configuration, NullLogger<RecordOwnershipResolver>.Instance))
        {
            DirectTeamIdentity = _ => Task.FromResult(new DirectMessageOwnerTeamIdentity(DirectBu, DirectTeam, null, null)),
        };
    }

    /// <summary>The predicate's readers, with the communication's own value answered as <see cref="_access"/> on every
    /// communication read that selects it, and the document narrowing reading through the same query.</summary>
    private ExternalVisibility.Readers Readers()
    {
        async Task<IReadOnlyList<Dictionary<string, JsonElement>>> Query(string set, string odata, CancellationToken ct)
        {
            var rows = await _visibility.Query(set, odata, ct);
            if (set != CommunicationOpenThreadGate.CommunicationSet
                || !Regex.Match(odata, @"\$select=([^&]*)").Groups[1].Value.Split(',').Contains("sprk_accesspermission"))
                return rows;
            foreach (var row in rows.Where(r => r["sprk_communicationid"].GetString() == _communication.ToString()))
                row["sprk_accesspermission"] = JsonSerializer.SerializeToElement(_access);
            return rows;
        }

        return _visibility.Readers() with
        {
            Query = Query,
            Documents = (ids, ct) => ExternalDocumentNarrowing.ReadAndDecideAsync(ids, Query, ct),
        };
    }

    /// <summary>Keeps every formatted log line the synchronizer writes.</summary>
    private sealed class OutcomeLog : ILogger<ExternalTeamShareSynchronizer>
    {
        private readonly List<string> _lines = [];

        public IReadOnlyList<string> Lines { get { lock (_lines) return _lines.ToList(); } }

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            lock (_lines) _lines.Add(formatter(state, exception));
        }
    }
}
