using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Tests.Integration.DataMutation.CoreAncestorStamping;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 021 (owner 2026-12-08, E1): the typed key-field change (<see cref="IpKeyFieldChange.ApplyAsync"/>,
/// the handler of <c>PATCH /api/ip/{table}/{id}/key-fields</c>) over the caller's Dataverse. It reads the row as the caller, runs
/// the IP cores on the row as it will be, derives the identity again and writes ONCE, conditional on the version it read; every
/// refusal writes nothing.
/// </summary>
/// <remarks>The caller's client is the module boundary: a scripted <see cref="IDataverseUserClient"/> that answers by path and
/// records each write. The app-only reader is asked only to tell a missing record from a hidden one.</remarks>
public partial class IpKeyFieldChangeTests
{
    private static readonly Guid RightId = Guid.Parse("a0210000-0000-4000-8000-0000000000d1");
    private static readonly Guid Office = Guid.Parse("a0210000-0000-4000-8000-0000000000d2");
    private static readonly Guid FilingType = Guid.Parse("a0210000-0000-4000-8000-0000000000d3");
    private static readonly Guid Family = Guid.Parse("a0210000-0000-4000-8000-0000000000d4");
    private static readonly Guid MissingFilingType = Guid.Parse("a0210000-0000-4000-8000-0000000000d5");
    private static readonly Guid OtherOffice = Guid.Parse("a0210000-0000-4000-8000-0000000000d6");
    private static readonly Guid Stage = Guid.Parse("a0210000-0000-4000-8000-0000000000d7");
    private const long Version = 4711;
    private const long Patent = 100000000;

    /// <summary>The application's own identity.</summary>
    private static readonly Guid Application = Guid.Parse("a0210000-0000-4000-8000-0000000000ee");

    private readonly ScriptedCaller _caller = new();

    /// <summary>How many rights below the right the application lists beside the scripted ones, which are the ones the caller can open.</summary>
    private int UnopenedChildren { get; set; }
    private readonly Mock<IGenericEntityService> _appOnly = new(MockBehavior.Strict);
    private readonly IpJobRows _jobs;

    public IpKeyFieldChangeTests()
    {
        _caller.Rows[$"sprk_iprights({RightId:D})"] = new Dictionary<string, object?>
        {
            ["_sprk_officeid_value"] = Office.ToString("D"),
            ["sprk_iptype"] = 100000000,
            ["_sprk_filingtypeid_value"] = FilingType.ToString("D"),
            ["sprk_applicationnumber"] = null,
            ["sprk_internationalnumber"] = null,
            ["_sprk_familyid_value"] = Family.ToString("D"),
            ["_owningteam_value"] = OldFamilyTeam.ToString("D"),
            ["versionnumber"] = Version,
        };
        // Task 022: the classification rules read the filing type (here valid at the listed office only), the offices and the right's links.
        _caller.Rows[$"sprk_ipfilingtype_refs({FilingType:D})"] = FilingTypeRow("TEST-PAT-UP", requiredFacts: null);
        _caller.Rows[$"sprk_countryregion_refs({Office:D})"] = OfficeRow("TT");
        _caller.Rows[$"sprk_countryregion_refs({OtherOffice:D})"] = OfficeRow("TX");
        // Task 023: the status rules read the stage row whole (code, IP type, lifecycle, ST.27): here the patent stage Filed (Pending).
        _caller.Rows[$"sprk_ipstage_refs({Stage:D})"] = new Dictionary<string, object?>
        {
            ["sprk_code"] = "FILED",
            ["sprk_iptype"] = Patent,
            ["sprk_lifecycle"] = 659490001,
            ["sprk_st27state"] = 659490000,
            ["sprk_st27stage"] = 659490000,
        };
        // The family the right is in and the one it can move to; the first names no first filing right.
        foreach (var family in new[] { Family, OtherFamily })
            _caller.Rows[FamilyRow(family)] = new Dictionary<string, object?> { ["sprk_iptype"] = Patent, ["versionnumber"] = 9L };
        _appOnly.Setup(e => e.RetrieveAsync("sprk_ipfamily", Family, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .Returns((string table, Guid id, string[] columns, CancellationToken _) =>
            {
                columns.Should().Equal("sprk_firstfilingrightid", "versionnumber");
                _firstFilingReads++;
                var row = new Entity(table, id) { [columns[0]] = _firstFiling };
                if (_familyVersion is { } version)
                    row[columns[1]] = version;
                return _familyReadFault is { } fault ? Task.FromException<Entity>(fault) : Task.FromResult(_familyIsRead ? row : null!);
            });
        // The first filing right of the family a right was moved to: looked at after a move whose owner was not settled.
        _appOnly.Setup(e => e.RetrieveAsync("sprk_ipfamily", It.Is<Guid>(id => id == OtherFamily || id == SecureFamily || id == OrdinaryFamily), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .Returns((string table, Guid id, string[] columns, CancellationToken token) =>
            {
                columns.Should().Equal("sprk_firstfilingrightid");
                token.IsCancellationRequested.Should().BeFalse("the look does not end with the request");
                _newFamilyReads++;
                _onNewFamilyRead?.Invoke();
                return _newFamilyFault is { } fault
                    ? Task.FromException<Entity>(fault)
                    : Task.FromResult(new Entity(table, id) { [columns[0]] = _newFamilysFirstFiling });
            });
        _caller.Rows["sprk_iprightlinks"] = new Dictionary<string, object?> { ["value"] = Array.Empty<object>() };
        // Task 051: an office or IP type change lists the right's class rows and design items (none here).
        _caller.Rows["sprk_iptrademarkclasses"] = new Dictionary<string, object?> { ["value"] = Array.Empty<object>() };
        _caller.Rows["sprk_ipdesignitems"] = new Dictionary<string, object?> { ["value"] = Array.Empty<object>() };
        // Task 023: a filing-type or office change reads the rights filed under this one (none here).
        _caller.Rows["sprk_iprights"] = new Dictionary<string, object?> { ["value"] = Array.Empty<object>() };
        _appOnly.Setup(e => e.RetrieveMultipleAsync(It.IsAny<Microsoft.Xrm.Sdk.Query.QueryExpression>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new EntityCollection());
        // The application's list of the rights below: the scripted ones, and the ones the caller can't open (none by default).
        _appOnly.Setup(e => e.RetrieveMultipleAsync(It.Is<Microsoft.Xrm.Sdk.Query.QueryExpression>(q => q.EntityName == "sprk_ipright"), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Microsoft.Xrm.Sdk.Query.QueryExpression query, CancellationToken _) => ListedAsApplication(query, RightId,
                [.. (IEnumerable<Dictionary<string, object?>>)(_caller.Rows["sprk_iprights"]["value"] as Dictionary<string, object?>[] ?? []),
                    .. Enumerable.Range(1, UnopenedChildren).Select(n => new Dictionary<string, object?> { ["sprk_iprightid"] = Unopened(n).ToString("D") })]));
        ApplicationReadsTheParentsAbove();
        // The right's creating Actions, at its ids: none by default.
        _appOnly.Setup(e => e.RetrieveMultipleAsync(It.Is<Microsoft.Xrm.Sdk.Query.QueryExpression>(q => q.EntityName == "sprk_event"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(() => new EntityCollection());
        _appOnly.Setup(e => e.GetCurrentIdentityIdAsync(It.IsAny<CancellationToken>())).ReturnsAsync(Application);
        _appOnly.Setup(e => e.RetrieveAsync("sprk_ipfilingtype_ref", MissingFilingType, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .Returns(Task.FromResult<Entity>(null!));
        // DEF-40 (c): before any rule, who the caller is and their Write on the right, then the application's read of the stored status.
        _caller.Rows["WhoAmI()"] = new Dictionary<string, object?> { ["UserId"] = Caller.ToString("D") };
        ApplicationReadsTheStoredStatus(_appOnly, _caller, RightId);
        _jobs = new IpJobRows(_appOnly, Application);
        // The application's one transaction: a change that gives the right another filing date.
        _appOnly.Setup(e => e.ExecuteTransactionAsync(It.IsAny<IReadOnlyList<OrganizationRequest>>(), It.IsAny<CancellationToken>()))
            .Returns((IReadOnlyList<OrganizationRequest> requests, CancellationToken token) => TransactionAsync(requests, token));
    }

    /// <summary>The committed transactions of the application, each with its requests in order.</summary>
    private readonly List<IReadOnlyList<OrganizationRequest>> _transactions = [];

    /// <summary>What follows a committed transaction of the right.</summary>
    private Action<IReadOnlyList<OrganizationRequest>>? _committed;

    /// <summary>The version each creating Action has when the transaction comes to it; one that is not here has the version its update names.</summary>
    private readonly Dictionary<Guid, string> _actionVersions = [];

    /// <summary>As Dataverse: all of it or nothing, each update on the version it names. What a test does at the write (<see cref="ScriptedCaller.OnPatch"/>,
    /// <see cref="ScriptedCaller.OnSend"/>, <see cref="ScriptedCaller.PatchStatus"/>) holds for the application's write as for the caller's own.</summary>
    private async Task TransactionAsync(IReadOnlyList<OrganizationRequest> requests, CancellationToken token)
    {
        _caller.OnPatch?.Invoke();
        if ((_caller.OnSend is { } send ? await send(token) : _caller.PatchAnswer) is { IsSuccess: false } answer)
        {
            throw answer.StatusCode switch
            {
                StatusCodes.Status412PreconditionFailed => new System.Data.DBConcurrencyException("ConcurrencyVersionMismatch"),
                StatusCodes.Status403Forbidden or StatusCodes.Status404NotFound => new DataverseTransactionException("Scripted.", 0, false, null),
                _ => new DataverseTransactionException("Scripted.", null, true, null),
            };
        }

        if (_caller.PatchStatus == StatusCodes.Status412PreconditionFailed)
            throw new System.Data.DBConcurrencyException("ConcurrencyVersionMismatch");
        if (_caller.PatchStatus >= 400)
            throw new InvalidOperationException($"Scripted {_caller.PatchStatus}.");
        foreach (var update in requests.OfType<UpdateRequest>())
        {
            update.ConcurrencyBehavior.Should().Be(ConcurrencyBehavior.IfRowVersionMatches);
            var stored = update.Target.Id == RightId
                ? Convert.ToString(_caller.Rows[$"sprk_iprights({RightId:D})"]["versionnumber"], System.Globalization.CultureInfo.InvariantCulture)
                : update.Target.Id == Family ? _familyVersion?.ToString(System.Globalization.CultureInfo.InvariantCulture)
                : _actionVersions.GetValueOrDefault(update.Target.Id, update.Target.RowVersion);
            if (update.Target.RowVersion != stored)
                throw new System.Data.DBConcurrencyException("ConcurrencyVersionMismatch");
        }

        _jobs.Commit(requests);
        _transactions.Add(requests);
        if (requests.OfType<UpdateRequest>().Any(u => u.Target.Id == Family))
            _familyVersion++;
        if (requests.OfType<UpdateRequest>().Any(u => u.Target.Id == RightId))
            _committed?.Invoke(requests);
        foreach (var moved in requests.OfType<UpdateRequest>().Select(r => r.Target).Where(t => t.LogicalName == "sprk_event"))
        {
            foreach (var action in _actionRows.Where(a => a.Id == moved.Id))
                action["sprk_basedate"] = moved["sprk_basedate"];
        }

        if (_afterCommit?.Invoke() is { } fault)
            throw fault;
    }

    /// <summary>Runs once the transaction is stored; what it gives is thrown to the sender.</summary>
    private Func<Exception?>? _afterCommit;

    /// <summary>The right as the one committed transaction writes it, by the application, on the version read, with the person who asked for it.</summary>
    private Entity WrittenByTheApplication()
    {
        _caller.Patches.Should().BeEmpty("the one write is the application's");
        var right = _transactions.Should().ContainSingle().Subject.OfType<UpdateRequest>().Select(u => u.Target)
            .Should().ContainSingle(t => t.LogicalName == "sprk_ipright").Subject;
        right.Id.Should().Be(RightId);
        right.RowVersion.Should().Be(Version.ToString(System.Globalization.CultureInfo.InvariantCulture));
        right[IpKeyChangePerson.Column].Should().Be(new EntityReference("systemuser", Caller));
        return right;
    }

    /// <summary>No write of a record, by the caller or by the application.</summary>
    private void NothingWritten()
    {
        _caller.Patches.Should().BeEmpty();
        _transactions.Should().BeEmpty();
    }

    /// <summary>A new change in the same test: what was written before it is not counted.</summary>
    private void ForgetWrites()
    {
        _caller.Patches.Clear();
        _transactions.Clear();
        _jobs.Stored.Clear();
        _jobs.Order.Clear();
    }

    /// <summary>The application's read of right <paramref name="id"/>: the row as stored (<see cref="ScriptedCaller.Rows"/>, never what a column
    /// profile hides from the caller), in the SDK's types. Recorded among the caller's reads as <see cref="ApplicationRead"/>, for the order.</summary>
    /// <remarks>Any other scripted right is read the same way (a right below it that takes its date).</remarks>
    internal static void ApplicationReadsTheStoredStatus(Mock<IGenericEntityService> application, ScriptedCaller caller, Guid id) =>
        application.Setup(e => e.RetrieveAsync("sprk_ipright", It.Is<Guid>(right => right == id || caller.Rows.ContainsKey($"sprk_iprights({right:D})")), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .Returns((string table, Guid right, string[] columns, CancellationToken _) =>
            {
                caller.Reads.Add(ApplicationRead);
                return Task.FromResult(StoredAsApplication(caller, table, right, columns));
            });

    internal const string ApplicationRead = "[application read: the stored status]";

    internal static Entity StoredAsApplication(ScriptedCaller caller, string table, Guid id, string[] columns)
    {
        string[] status = ["sprk_stageid", "sprk_lifecycle", "sprk_closedreasonid", "versionnumber"], dates = ["sprk_filingdate", "sprk_nationalphaseentrydate"],
            place = ["sprk_filingtypeid", "sprk_parentrightid"], compared = [.. place, "sprk_familyid"];
        new string[][]
        {
            [.. status, .. compared, .. dates], status, ["sprk_filingdate", "versionnumber"], ["sprk_nationalphaseentrydate", "versionnumber"],
            ["sprk_filingdate"], ["sprk_nationalphaseentrydate"], dates,
            [.. place, "sprk_filingdate", "versionnumber"], [.. place, "sprk_familyid", "sprk_filingdate", "versionnumber"], ["sprk_filingtypeid"],
        }.Any(columns.ToHashSet().SetEquals).Should().BeTrue(
            "the comparison with the stored dates, the status after a write without an answer, the dates a refused write named, the date a right holds, what a right below takes its date by, a right whose owner was not settled, and whether a parent has a filing type: nothing else");
        var stored = caller.Rows[$"sprk_iprights({id:D})"];
        object? Of(string name) => stored.TryGetValue(name, out var value) ? value : null;
        var row = new Entity(table, id) { ["versionnumber"] = Convert.ToInt64(stored["versionnumber"], System.Globalization.CultureInfo.InvariantCulture) };
        // An empty column is absent from the SDK's row, as Dataverse returns it.
        if (Of("_sprk_stageid_value") is string stage)
            row["sprk_stageid"] = new EntityReference("sprk_ipstage_ref", Guid.Parse(stage));
        if (Of("_sprk_closedreasonid_value") is string reason)
            row["sprk_closedreasonid"] = new EntityReference("sprk_ipclosedreason_ref", Guid.Parse(reason));
        if (columns.Contains("sprk_filingtypeid") && Of("_sprk_filingtypeid_value") is string filingType)
            row["sprk_filingtypeid"] = new EntityReference("sprk_ipfilingtype_ref", Guid.Parse(filingType));
        if (columns.Contains("sprk_parentrightid") && Of("_sprk_parentrightid_value") is string parent)
            row["sprk_parentrightid"] = new EntityReference("sprk_ipright", Guid.Parse(parent));
        if (columns.Contains("sprk_familyid") && Of("_sprk_familyid_value") is string heldFamily)
            row["sprk_familyid"] = new EntityReference("sprk_ipfamily", Guid.Parse(heldFamily));
        if (Of("sprk_lifecycle") is { } lifecycle)
            row["sprk_lifecycle"] = new OptionSetValue(Convert.ToInt32(lifecycle, System.Globalization.CultureInfo.InvariantCulture));
        foreach (var column in dates.Intersect(columns))
        {
            if (Of(column) is { } value)
                row[column] = DateTime.TryParseExact(value as string, "yyyy-MM-dd", null, System.Globalization.DateTimeStyles.None, out var date) ? date : value;
        }

        return row;
    }

    private static Guid Unopened(int n) => Guid.Parse($"a0210000-0000-4000-8000-0000000001{n:x2}");

    /// <summary>The application's answer to its list of the rights below <paramref name="parent"/>, from rows as the Web API names their columns.</summary>
    internal static EntityCollection ListedAsApplication(Microsoft.Xrm.Sdk.Query.QueryExpression query, Guid parent, IEnumerable<Dictionary<string, object?>> rows)
    {
        var condition = query.Criteria.Conditions.Should().ContainSingle().Subject;
        condition.AttributeName.Should().Be("sprk_parentrightid");
        condition.Values.Should().Equal(parent);
        query.ColumnSet.Columns.Should().BeEquivalentTo(["sprk_filingtypeid", "sprk_officeid"]);
        return new EntityCollection([.. rows.Select(r =>
        {
            var row = new Entity("sprk_ipright", Guid.Parse((string)r["sprk_iprightid"]!));
            foreach (var column in query.ColumnSet.Columns)
            {
                if (r.GetValueOrDefault($"_{column}_value") is string id)
                    row[column] = new EntityReference(column, Guid.Parse(id));
            }

            return row;
        })]);
    }

    /// <summary>A filing type valid at the office TT only (a code list), for a patent, with no parent rule.</summary>
    internal static Dictionary<string, object?> FilingTypeRow(string code, string? requiredFacts, string? requiredLinks = null, long ipType = Patent) => new()
    {
        ["sprk_code"] = code,
        ["sprk_iptype"] = ipType,
        ["sprk_officecodes"] = "TT",
        ["sprk_treatygroup"] = 659490005,
        ["sprk_route"] = 659490000,
        ["sprk_parentrule"] = 659490000,
        ["sprk_allowedparentcodes"] = null,
        ["sprk_parentsameoffice"] = false,
        ["sprk_requiredlinktypes"] = requiredLinks,
        ["sprk_requiredfacts"] = requiredFacts,
        ["sprk_identitydiscriminator"] = "UP",
    };

    internal static Dictionary<string, object?> OfficeRow(string code) => new()
    {
        ["sprk_st3code"] = code,
        ["sprk_officekind"] = 100000000,
        ["sprk_treatypct"] = true,
    };

    private readonly Microsoft.Extensions.Time.Testing.FakeTimeProvider _clock = new();

    private Task<IResult> Change(object body, string table = "sprk_ipright") =>
        IpKeyFieldChange.ApplyAsync(table, RightId, JsonSerializer.SerializeToElement(body), _caller, _appOnly.Object, IpJobRows.Configuration,
            NullLogger.Instance, "trace-021", CancellationToken.None, AnyParentMove(), clock: _clock);

    private static ProblemHttpResult Problem(IResult result, int status, string code)
    {
        var problem = result.Should().BeOfType<ProblemHttpResult>().Subject;
        problem.StatusCode.Should().Be(status);
        problem.ProblemDetails.Extensions["errorCode"].Should().Be(code);
        return problem;
    }

    [Fact]
    public async Task ApplyAsync_APlannedRightReceivesItsApplicationNumber_WritesItOnce_WithTheIdentityDerived_ConditionalOnTheVersionRead()
    {
        var result = await Change(new { sprk_applicationnumber = "EP 23 123 456.7" });

        result.Should().BeOfType<NoContent>();
        var (path, json, version) = _caller.Patches.Should().ContainSingle().Subject;
        path.Should().Be($"sprk_iprights({RightId:D})");
        version.Should().Be(Version, "a write in between must answer 412, never be overwritten");
        using var written = JsonDocument.Parse(json);
        written.RootElement.GetProperty("sprk_applicationnumber").GetString().Should().Be("EP 23 123 456.7");
        written.RootElement.GetProperty(IpIdentity.IdentityNumberColumn).GetString().Should().Be("EP231234567");
        written.RootElement.GetProperty(IpIdentity.DiscriminatorColumn).GetString().Should().Be("UP", "the stored filing type's part");
        written.RootElement.TryGetProperty("sprk_OfficeId@odata.bind", out _).Should().BeFalse("only the fields the change names, and the derived ones");
    }

    [Fact]
    public async Task ApplyAsync_ChangingTheFilingTypeOrTheFamily_WritesNoReferenceNumberColumn_BecauseANumberNeverChangesAutomatically()
    {
        // Task 024 (FR-15, AC 4): the key-field change runs the IP cores on the row as it will be and never the number allocator, so
        // a right's reference number is the number it was created with whatever its filing type or family becomes.
        _caller.Rows[$"sprk_ipfilingtype_refs({NumberTestFilingType:D})"] = FilingTypeRow("TEST-PAT-CON", requiredFacts: null);

        foreach (var body in new object[] { new { sprk_filingtypeid = NumberTestFilingType.ToString("D") }, new { sprk_familyid = OtherFamily.ToString("D") } })
        {
            ForgetWrites();
            (await Change(body)).Should().BeOfType<NoContent>();

            WrittenByTheApplication().Attributes.Keys.Should().NotContain(["sprk_referencenumber", "sprk_referencenumbernorm", "sprk_referencenumberalias"], "a number is the creation's, never a change's")
                .And.Contain(body.GetType().GetProperties().Single().Name);
        }
    }

    private static readonly Guid NumberTestFilingType = Guid.Parse("a0240000-0000-4000-8000-0000000000d8");

    // ── Task 030: a family move moves the right's access ────────────────────────────────────────────────────────────

    private static string FamilyRow(Guid id) => $"sprk_ipfamilies({id:D})";

    /// <summary>What the application reads of the family the right is in: its first filing right.</summary>
    private EntityReference? _firstFiling;

    /// <summary>The first filing right of the other family, the fault of its read, and how often it was read.</summary>
    private EntityReference? _newFamilysFirstFiling;

    private Exception? _newFamilyFault;

    private int _newFamilyReads;

    private Action? _onNewFamilyRead;

    /// <summary>The version of that family as stored; <c>null</c>: a read that shows none.</summary>
    private long? _familyVersion = 81;
    private bool _familyIsRead = true;
    private Exception? _familyReadFault;
    private int _firstFilingReads;

    private static readonly Guid OtherFamily = Guid.Parse("a0210000-0000-4000-8000-0000000000d9");
    private static readonly Guid Caller = Guid.Parse("a0300000-0000-4000-8000-0000000000ca");
    private static readonly Guid OtherFamilyTeam = Guid.Parse("a0300000-0000-4000-8000-0000000000f2");
    private static readonly Guid OldFamilyTeam = Guid.Parse("a0300000-0000-4000-8000-0000000000f3");

    /// <summary>Every query the after-re-file step made (its Dataverse is empty): the proof it ran, and on what.</summary>
    private readonly List<Microsoft.Xrm.Sdk.Query.QueryExpression> _afterRefileQueries = [];

    /// <summary>The ids each after-re-file query asked about.</summary>
    private IEnumerable<object> AfterRefileIds() =>
        _afterRefileQueries.SelectMany(q => q.Criteria.Conditions.Concat(q.Criteria.Filters.SelectMany(f => f.Conditions)))
            .SelectMany(c => c.Values);

    private static readonly Guid EventUnderTheRight = Guid.Parse("a0300000-0000-4000-8000-0000000000e1");

    /// <summary>
    /// The stamp world the move's restamper reads: the right as the write leaves it (in <see cref="OtherFamily"/>) and an event
    /// filed under it still carrying the old family's stamp — so a restamp that runs patches the event, and one that does not
    /// leaves it alone.
    /// </summary>
    private readonly StampWorld _stamps = MovedRightWorld();

    private static StampWorld MovedRightWorld()
    {
        var world = new StampWorld()
            .WithColumn("sprk_ipright", "sprk_familyid").WithColumn("sprk_ipright", IpFamilyInvariant.StampColumn)
            .WithColumn("sprk_event", "sprk_regardingipright").WithColumn("sprk_event", IpFamilyInvariant.StampColumn);
        return world
            .Row("sprk_ipright", RightId, [("sprk_familyid", "sprk_ipfamily", OtherFamily), (IpFamilyInvariant.StampColumn, "sprk_ipfamily", OtherFamily)])
            .Row("sprk_event", EventUnderTheRight, [("sprk_regardingipright", "sprk_ipright", RightId), (IpFamilyInvariant.StampColumn, "sprk_ipfamily", Family)]);
    }

    /// <summary>The event's stamp writes the move's restamp made.</summary>
    private IEnumerable<Guid> EventRestamps() =>
        _stamps.PatchesTo("sprk_event", EventUnderTheRight)
            .Select(p => p.Fields.TryGetValue(IpFamilyInvariant.StampColumn, out var v) && v is EntityReference r ? r.Id : Guid.Empty);

    /// <summary>The stamp writes there were when the step after a re-file asked its first question.</summary>
    private IReadOnlyList<Guid> _restampedBeforeTheStep = [];

    /// <summary>A real after-re-file step over an empty Dataverse: it runs and never throws (its own tests are the reconciler's).</summary>
    private Sprk.Bff.Api.Services.Access.SecureChildReconciler Children()
    {
        var configuration = new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build();
        var entities = new Mock<IGenericEntityService>();
        entities.Setup(e => e.RetrieveMultipleAsync(It.IsAny<Microsoft.Xrm.Sdk.Query.QueryExpression>(), It.IsAny<CancellationToken>()))
            .Callback((Microsoft.Xrm.Sdk.Query.QueryExpression query, CancellationToken _) =>
            {
                if (_afterRefileQueries.Count == 0)
                    _restampedBeforeTheStep = [.. EventRestamps()];
                _afterRefileQueries.Add(query);
            })
            .ReturnsAsync(new EntityCollection());
        var synchronizer = new Sprk.Bff.Api.Services.Access.SecureChildShareSynchronizer(entities.Object,
            new Sprk.Bff.Api.Tests.AccessControl.FakeRecordShareTable(),
            Sprk.Bff.Api.Tests.DataMutation.ExternalAccess.SecureChildShareWorld.NobodyWalled(), configuration,
            NullLogger<Sprk.Bff.Api.Services.Access.SecureChildShareSynchronizer>.Instance);
        return new Sprk.Bff.Api.Services.Access.SecureChildReconciler(entities.Object, new Mock<IRecordOwnershipResolver>().Object,
            synchronizer, null!, configuration, NullLogger<Sprk.Bff.Api.Services.Access.SecureChildReconciler>.Instance,
            new Sprk.Bff.Api.Tests.Services.Signals.GateSharingWorld().Sharing);
    }

    /// <summary>How often the reparent mock got past its owner step.</summary>
    private int _ownersSettled;

    /// <summary>
    /// A family move over a reparent mock. <paramref name="runsTheWrite"/>: whether it runs the caller's write (as an owner it
    /// decided does; a refusal decided BEFORE the write never does). <paramref name="after"/>: what it throws after the write.
    /// </summary>
    private (IpKeyFieldChange.FamilyMove Move, List<RecordReparent> Reparents) FamilyMove(
        RecordOwnerResolution resolution, bool runsTheWrite = true, Exception? after = null)
    {
        _caller.Rows["WhoAmI()"] = new Dictionary<string, object?> { ["UserId"] = Caller.ToString("D") };
        var reparents = new List<RecordReparent>();
        var ownership = new Mock<IRecordOwnershipResolver>(MockBehavior.Strict);
        ownership
            .Setup(o => o.ReparentAsync(It.IsAny<RecordReparent>(), It.IsAny<Func<CancellationToken, Task>>(), It.IsAny<CancellationToken>()))
            .Returns(async (RecordReparent request, Func<CancellationToken, Task> apply, CancellationToken token) =>
            {
                reparents.Add(request);
                if (runsTheWrite)
                    await apply(token);
                if (after is not null)
                    throw after;
                // The owner step, as the resolver takes it: with the token it was given.
                token.ThrowIfCancellationRequested();
                _ownersSettled++;
                return resolution;
            });
        return (new IpKeyFieldChange.FamilyMove(ownership.Object, _stamps.Restamper, Children(), null), reparents);
    }

    private Task<IResult> ChangeWith(object body, IpKeyFieldChange.FamilyMove? move, CancellationToken ct = default) =>
        IpKeyFieldChange.ApplyAsync("sprk_ipright", RightId, JsonSerializer.SerializeToElement(body), _caller, _appOnly.Object, IpJobRows.Configuration,
            NullLogger.Instance, "trace-030", ct, move);

    [Fact]
    public async Task ApplyAsync_MovingARightToAnotherFamily_WritesTheFamilyAndItsStampOnce_InsideTheReparent_AndRestampsItsRows()
    {
        var (move, reparents) = FamilyMove(RecordOwnerResolution.Owned(OtherFamilyTeam));

        (await ChangeWith(new { sprk_familyid = OtherFamily.ToString("D") }, move)).Should().BeOfType<NoContent>();

        var written = WrittenByTheApplication();
        written["sprk_familyid"].Should().Be(new EntityReference("sprk_ipfamily", OtherFamily));
        written["sprk_regardingipfamily"].Should().Be(new EntityReference("sprk_ipfamily", OtherFamily), "the family stamp moves in the same write as the family (ADR-034; FR-09)");

        var reparent = reparents.Should().ContainSingle("the owner follows the new family through the ONE reparent").Subject;
        reparent.EntityLogicalName.Should().Be("sprk_ipright");
        reparent.RecordId.Should().Be(RightId);
        reparent.CallerSystemUserId.Should().Be(Caller);
        reparent.SecureExitCaller.Should().NotBeNull("a move out of a secure family asks the caller's F3 limit");
        reparent.ParentChanges.Keys.Should().BeEquivalentTo([IpFamilyInvariant.FamilyColumn, IpFamilyInvariant.StampColumn]);
        reparent.ParentChanges.Values.Should().AllSatisfy(r => r!.Id.Should().Be(OtherFamily));
        EventRestamps().Should().Equal([OtherFamily], "the event filed under the right follows its new family in one hop");
        AfterRefileIds().Should().Contain(RightId, "the ONE after-re-file step (#2091) runs on the moved right");
    }

    [Fact]
    public async Task ApplyAsync_AFamilyMoveTheOwnerDecisionRefusesBeforeTheWrite_IsRefused_WritesNothing_AndRestampsNothing()
    {
        var (move, _) = FamilyMove(RecordOwnerResolution.Refused("secure_owner_team_unavailable", "no secure owner team"),
            runsTheWrite: false);

        var result = await ChangeWith(new { sprk_familyid = OtherFamily.ToString("D") }, move);

        Problem(result, StatusCodes.Status500InternalServerError, IpErrorCodes.CheckFailed).ProblemDetails.Detail.Should().Be("A check could not be completed, so nothing was changed.");
        NothingSaved();
        EventRestamps().Should().BeEmpty("nothing moved, so nothing under the right is re-stamped");
        AfterRefileIds().Should().NotContain(RightId, "nothing was re-filed");
    }

    [Fact]
    public async Task ApplyAsync_AFamilyMoveWhoseOwnerCannotBeSettledAfterTheWrite_Is409_AndStillRestampsTheRowsUnderIt()
    {
        // The resolver documents that the filing can stay written when the owner cannot be settled: the rows under the right
        // must not keep the old family's stamp.
        var (move, _) = FamilyMove(RecordOwnerResolution.Owned(OtherFamilyTeam),
            after: new RecordOwnerUnsettledException("sprk_ipright", RightId, "Test: the owner kept changing."));

        var result = await ChangeWith(new { sprk_familyid = OtherFamily.ToString("D") }, move);

        Unsettled(result);
        _transactions.Should().ContainSingle();
        EventRestamps().Should().Equal([OtherFamily]);
    }

    [Fact]
    public async Task ApplyAsync_AFaultAfterTheMovesWrite_Is409_AndStillRestampsTheRowsUnderIt()
    {
        var (move, _) = FamilyMove(RecordOwnerResolution.Owned(OtherFamilyTeam), after: new TimeoutException("Test: the owner read timed out."));

        Unsettled(await ChangeWith(new { sprk_familyid = OtherFamily.ToString("D") }, move));
        EventRestamps().Should().Equal([OtherFamily]);
    }

    [Fact]
    public async Task ApplyAsync_AMoveToAFamilyTheCallerCannotAppendTo_IsDenied_BeforeTheOwnerDecision()
    {
        var (move, reparents) = FamilyMove(RecordOwnerResolution.Owned(OtherFamilyTeam));
        _caller.NoAppendTo.Add(OtherFamily);

        Denied(await ChangeWith(new { sprk_familyid = OtherFamily.ToString("D") }, move));
        reparents.Should().BeEmpty();
        EventRestamps().Should().BeEmpty();
    }

    [Fact]
    public async Task ApplyAsync_AFamilyMoveWithoutTheReparentAndRestamper_FailsClosed_AndWritesNothing()
    {
        Problem(await ChangeWith(new { sprk_familyid = OtherFamily.ToString("D") }, null), StatusCodes.Status500InternalServerError,
            IpErrorCodes.CheckFailed);
        NothingSaved();
    }

    [Fact]
    public async Task ApplyAsync_NamingTheFamilyTheRightHolds_IsNoMove_AndNeedsNoReparent()
    {
        (await ChangeWith(new { sprk_familyid = Family.ToString("D") }, null)).Should().BeOfType<NoContent>();

        using var written = JsonDocument.Parse(_caller.Patches.Single().Json);
        written.RootElement.EnumerateObject().Should().NotContain(p => p.Name.Contains("family", StringComparison.OrdinalIgnoreCase), "the person's own write names neither the family nor its stamp");
        _transactions.Should().BeEmpty();
    }

    [Fact]
    public async Task ApplyAsync_AFamilyMoveWhoseWriteAnswers412_IsAConflict_AndNoOwnerIsDecidedAfterIt()
    {
        var (move, _) = FamilyMove(RecordOwnerResolution.Owned(OtherFamilyTeam));
        _caller.PatchStatus = StatusCodes.Status412PreconditionFailed;
        _caller.OnPatch = () => _caller.Rows[$"sprk_iprights({RightId:D})"]["versionnumber"] = Version + 1;

        Problem(await ChangeWith(new { sprk_familyid = OtherFamily.ToString("D") }, move), StatusCodes.Status409Conflict,
            IpErrorCodes.ChangeConflict);
        EventRestamps().Should().BeEmpty("a 412 wrote nothing, so nothing under the right is re-stamped");
    }

    [Fact]
    public async Task ApplyAsync_ClearingARightsFamily_Is400FamilyMissing_AndWritesNothing()
    {
        // FR-09 criterion 2: no right exists without a family after a refused write (a generic update is refused earlier, as
        // fixed after create; this typed change is where ip_family_missing is the answer).
        Problem(await Change(new Dictionary<string, object?> { ["sprk_familyid"] = null }), StatusCodes.Status400BadRequest,
            IpErrorCodes.FamilyMissing);
        _caller.Patches.Should().BeEmpty();
    }

    [Fact]
    public async Task ApplyAsync_WhenTheWriteAnswers412AndTheRowIsUnchanged_Is409IdentityDuplicate()
    {
        _caller.PatchStatus = StatusCodes.Status412PreconditionFailed;

        Problem(await Change(new { sprk_applicationnumber = "17/123,456" }), StatusCodes.Status409Conflict, IpErrorCodes.IdentityDuplicate);
    }

    [Fact]
    public async Task ApplyAsync_WhenTheWriteAnswers412AndTheRowChanged_Is409ChangeConflict()
    {
        _caller.PatchStatus = StatusCodes.Status412PreconditionFailed;
        _caller.OnPatch = () => _caller.Rows[$"sprk_iprights({RightId:D})"]["versionnumber"] = Version + 1;

        Problem(await Change(new { sprk_applicationnumber = "17/123,456" }), StatusCodes.Status409Conflict, IpErrorCodes.ChangeConflict);
    }

    [Fact]
    public async Task ApplyAsync_ARowTheCallerCannotRead_Is404_AndWritesNothing()
    {
        _caller.Denied.Add($"sprk_iprights({RightId:D})");

        Problem(await Change(new { sprk_applicationnumber = "17/123,456" }), StatusCodes.Status404NotFound, IpErrorCodes.RecordNotFound);
        _caller.Patches.Should().BeEmpty();
    }

    [Fact]
    public async Task ApplyAsync_AFilingTypeThatDoesNotExist_Is404_AndWritesNothing()
    {
        _caller.Missing.Add($"sprk_ipfilingtype_refs({MissingFilingType:D})");

        Problem(await Change(new { sprk_filingtypeid = MissingFilingType.ToString("D") }), StatusCodes.Status404NotFound,
            IpErrorCodes.RecordNotFound);
        _caller.Patches.Should().BeEmpty();
    }

    [Fact]
    public async Task ApplyAsync_TheLifecycle_Is400_AndNothingIsReadOrWritten()
    {
        Problem(await Change(new { sprk_lifecycle = 100000001 }), StatusCodes.Status400BadRequest, IpErrorCodes.LifecycleWrittenDirectly);
        _caller.Reads.Should().BeEmpty();
        _caller.Patches.Should().BeEmpty();
    }

    [Fact]
    public async Task ApplyAsync_WhenTheFilingTypeReadFaults_Is500CheckFailed_AndWritesNothing()
    {
        _caller.Faulted.Add("sprk_ipfilingtype_refs(");

        Problem(await Change(new { sprk_applicationnumber = "17/123,456" }), StatusCodes.Status500InternalServerError, IpErrorCodes.CheckFailed);
        _caller.Patches.Should().BeEmpty();
    }

    [Fact]
    public async Task ApplyAsync_WhenDataverseRefusesTheCallersWrite_Is403_WithNoDataverseText()
    {
        _caller.PatchStatus = StatusCodes.Status403Forbidden;

        var result = await Change(new { sprk_applicationnumber = "17/123,456" });

        var problem = result.Should().BeOfType<ProblemHttpResult>().Subject;
        problem.StatusCode.Should().Be(StatusCodes.Status403Forbidden, "the caller's own Write privilege decides");
        problem.ProblemDetails.Detail.Should().NotContain("Precondition failed", "Dataverse's text never reaches the caller");
    }

    [Fact]
    public async Task ApplyAsync_AFamilysIpType_IsWrittenOnce_ConditionalOnTheVersionRead_WithNoRightIdentityDerived()
    {
        _caller.Rows[$"sprk_ipfamilies({RightId:D})"] = new Dictionary<string, object?> { ["sprk_iptype"] = 100000000, ["versionnumber"] = Version };

        (await Change(new { sprk_iptype = 100000001 }, "sprk_ipfamily")).Should().BeOfType<NoContent>();

        var (path, json, version) = _caller.Patches.Should().ContainSingle().Subject;
        path.Should().Be($"sprk_ipfamilies({RightId:D})");
        version.Should().Be(Version);
        using var written = JsonDocument.Parse(json);
        written.RootElement.GetProperty("sprk_iptype").GetInt64().Should().Be(100000001);
        written.RootElement.TryGetProperty(IpIdentity.IdentityNumberColumn, out _).Should().BeFalse("a family carries no right identity");
    }

    // =====================================================================================
    // Task 022 (FR-08): the classification rules run on the row as it will be
    // =====================================================================================

    [Fact]
    public async Task ApplyAsync_MovingARightToAnOfficeWhereItsFilingTypeIsInvalid_Is400_AndWritesNothing()
    {
        Problem(await Change(new { sprk_officeid = OtherOffice.ToString("D") }), StatusCodes.Status400BadRequest,
            IpErrorCodes.FilingTypeInvalidAtOffice);
        _caller.Patches.Should().BeEmpty();
    }

    [Fact]
    public async Task ApplyAsync_ChangingTheIpTypeToOneThatTheFilingTypeIsNotFor_Is400_AndWritesNothing()
    {
        Problem(await Change(new { sprk_iptype = 100000003 }), StatusCodes.Status400BadRequest, IpErrorCodes.IpTypeMismatch);
        _caller.Patches.Should().BeEmpty();
    }

    [Fact]
    public async Task ApplyAsync_ReadsTheColumnsTheClassificationNeeds_WithTheRight()
    {
        (await Change(new { sprk_applicationnumber = "17/123,456" })).Should().BeOfType<NoContent>();

        var select = _caller.Reads.Should().Contain(r => r.StartsWith($"sprk_iprights({RightId:D})?$select=", StringComparison.Ordinal)).Subject;
        select.Should().Contain("_sprk_stageid_value").And.Contain("_sprk_parentrightid_value").And.Contain("sprk_entitysize");
        using var written = JsonDocument.Parse(_caller.Patches.Single().Json);
        written.RootElement.TryGetProperty("sprk_entitysize", out _).Should().BeFalse("context columns are read, never written");
    }

    [Fact]
    public async Task ApplyAsync_ARequiredFactMissingOnAPendingRight_Is400_AndTheStoredFactLetsTheChangeThrough()
    {
        _caller.Rows[$"sprk_ipfilingtype_refs({FilingType:D})"] = FilingTypeRow("TEST-PAT-UP", requiredFacts: "entitySize");
        _caller.Rows[$"sprk_iprights({RightId:D})"]["_sprk_stageid_value"] = Stage.ToString("D");
        _caller.Rows[$"sprk_iprights({RightId:D})"]["sprk_lifecycle"] = 659490001;

        Problem(await Change(new { sprk_applicationnumber = "17/123,456" }), StatusCodes.Status400BadRequest, IpErrorCodes.RequiredFactMissing);
        _caller.Patches.Should().BeEmpty();

        _caller.Rows[$"sprk_iprights({RightId:D})"]["sprk_entitysize"] = 100000001;
        (await Change(new { sprk_applicationnumber = "17/123,456" })).Should().BeOfType<NoContent>();
    }

    [Fact]
    public async Task ApplyAsync_ARequiredFactMissingOnAPlannedRight_IsAdmitted()
    {
        _caller.Rows[$"sprk_ipfilingtype_refs({FilingType:D})"] = FilingTypeRow("TEST-PAT-UP", requiredFacts: "entitySize");
        _caller.Rows[$"sprk_iprights({RightId:D})"]["_sprk_stageid_value"] = Stage.ToString("D");
        _caller.Rows[$"sprk_iprights({RightId:D})"]["sprk_lifecycle"] = 659490000;
        _caller.Rows[$"sprk_ipstage_refs({Stage:D})"]["sprk_lifecycle"] = 659490000;

        (await Change(new { sprk_applicationnumber = "17/123,456" })).Should().BeOfType<NoContent>();
    }

    [Fact]
    public async Task ApplyAsync_ARequiredLinkIsReadFromTheStoredLinks_AMissingOneRefusesTheChange()
    {
        _caller.Rows[$"sprk_ipfilingtype_refs({FilingType:D})"] = FilingTypeRow("TEST-PAT-UP", requiredFacts: null, requiredLinks: "MADRID_BASIC");
        _caller.Rows[$"sprk_iprights({RightId:D})"]["_sprk_stageid_value"] = Stage.ToString("D");
        _caller.Rows[$"sprk_iprights({RightId:D})"]["sprk_lifecycle"] = 659490001;

        Problem(await Change(new { sprk_applicationnumber = "17/123,456" }), StatusCodes.Status400BadRequest, IpErrorCodes.RequiredLinkMissing);
        _caller.Patches.Should().BeEmpty();
        _caller.Reads.Should().Contain(r => r.StartsWith("sprk_iprightlinks?", StringComparison.Ordinal) && r.Contains($"_sprk_fromrightid_value eq {RightId:D}"));

        _caller.Rows["sprk_iprightlinks"]["value"] = new[]
        {
            new Dictionary<string, object?> { ["sprk_LinkTypeId"] = new Dictionary<string, object?> { ["sprk_code"] = "MADRID_BASIC" } },
        };
        (await Change(new { sprk_applicationnumber = "17/123,456" })).Should().BeOfType<NoContent>();
    }

    [Fact]
    public async Task ApplyAsync_WhenTheLinksCannotBeRead_Is503_AndWritesNothing()
    {
        _caller.Faulted.Add("sprk_iprightlinks");

        (await Change(new { sprk_applicationnumber = "17/123,456" })).Should().BeOfType<ProblemHttpResult>().Which.StatusCode
            .Should().Be(StatusCodes.Status503ServiceUnavailable, "a failed read of the links is never taken as no links");
        _caller.Patches.Should().BeEmpty();
    }

    // =====================================================================================
    // Coordinator 2026-12-08: a generic filing type where the office has its own
    // =====================================================================================

    private static readonly Guid GenericFilingType = Guid.Parse("a0210000-0000-4000-8000-0000000000d8");
    private static readonly Guid OwnFilingType = Guid.Parse("a0210000-0000-4000-8000-0000000000d9");

    /// <summary>A filing type with the route, kind and subtype the generic-shadow comparison reads (valid at any national office).</summary>
    private static Dictionary<string, object?> GenericRow(string code, string? officeCodes) => new()
    {
        ["sprk_ipfilingtype_refid"] = (code.StartsWith("XX-", StringComparison.Ordinal) ? GenericFilingType : OwnFilingType).ToString("D"),
        ["sprk_code"] = code,
        ["sprk_iptype"] = Patent,
        ["sprk_officecodes"] = officeCodes,
        ["sprk_treatygroup"] = 659490005,
        ["sprk_parentrule"] = 659490000,
        ["sprk_parentsameoffice"] = false,
        ["sprk_route"] = 659490000,
        ["sprk_filingkind"] = 659490000,
        ["sprk_subtype"] = 659490000,
        ["sprk_ishidden"] = false,
        ["statecode"] = 0,
    };

    private void ScriptGenericAndOwn(Action<Dictionary<string, object?>>? change = null)
    {
        _caller.Rows[$"sprk_ipfilingtype_refs({GenericFilingType:D})"] = GenericRow("XX-PAT-APP", null);
        var own = GenericRow("TT-PAT-APP", "TT");
        change?.Invoke(own);
        _caller.Rows["sprk_ipfilingtype_refs"] = new Dictionary<string, object?> { ["value"] = new[] { own } };
    }

    [Fact]
    public async Task ApplyAsync_MovingARightToAGenericFilingTypeWhereTheOfficeHasItsOwn_Is400GenericShadowed_AndWritesNothing()
    {
        ScriptGenericAndOwn();

        var problem = Problem(await Change(new { sprk_filingtypeid = GenericFilingType.ToString("D") }), StatusCodes.Status400BadRequest,
            IpErrorCodes.FilingTypeGenericShadowed);
        problem.ProblemDetails.Detail.Should().Contain("TT-PAT-APP", "the refusal names the code to use instead");
        _caller.Patches.Should().BeEmpty();
        _caller.Reads.Should().Contain(r => r.StartsWith("sprk_ipfilingtype_refs?", StringComparison.Ordinal)
                                            && r.Contains("sprk_iptype eq 100000000") && r.Contains("not startswith(sprk_code,'XX-')"));
    }

    [Theory]
    [InlineData("sprk_ishidden", true)]
    [InlineData("statecode", 1)]
    public async Task ApplyAsync_AGenericFilingTypeWhoseOwnReplacementIsHiddenOrInactive_IsAdmitted(string column, object value)
    {
        ScriptGenericAndOwn(own => own[column] = value);

        (await Change(new { sprk_filingtypeid = GenericFilingType.ToString("D") })).Should().BeOfType<NoContent>();
        WrittenByTheApplication();
    }

    [Fact]
    public async Task ApplyAsync_AGenericFilingTypeWithNoOwnReplacement_IsAdmitted()
    {
        _caller.Rows[$"sprk_ipfilingtype_refs({GenericFilingType:D})"] = GenericRow("XX-PAT-APP", null);
        _caller.Rows["sprk_ipfilingtype_refs"] = new Dictionary<string, object?> { ["value"] = Array.Empty<object>() };

        (await Change(new { sprk_filingtypeid = GenericFilingType.ToString("D") })).Should().BeOfType<NoContent>();
    }

    [Fact]
    public async Task ApplyAsync_WhenTheListOfTheOfficesOwnFilingTypesCannotBeRead_Is500CheckFailed_AndWritesNothing()
    {
        // No answer is scripted for the list (the caller's Dataverse answers 404): never taken as "no replacement".
        _caller.Rows[$"sprk_ipfilingtype_refs({GenericFilingType:D})"] = GenericRow("XX-PAT-APP", null);

        Problem(await Change(new { sprk_filingtypeid = GenericFilingType.ToString("D") }), StatusCodes.Status500InternalServerError,
            IpErrorCodes.CheckFailed);
        _caller.Patches.Should().BeEmpty();
    }

    // =====================================================================================
    // Task 023 (DEF-8): the parent and the facts are key fields; a parent's filing type or office is checked on its children
    // =====================================================================================

    private static readonly Guid ParentRight = Guid.Parse("a0230000-0000-4000-8000-0000000000c1");
    private static readonly Guid ChildRight = Guid.Parse("a0230000-0000-4000-8000-0000000000c2");
    private static readonly Guid ChildFilingType = Guid.Parse("a0230000-0000-4000-8000-0000000000c3");
    private static readonly Guid OtherFilingType = Guid.Parse("a0230000-0000-4000-8000-0000000000c4");

    [Fact]
    public async Task ApplyAsync_AFact_IsAKeyField_WrittenAsItsChoiceNumber_AndAClearIsANull()
    {
        (await Change(new { sprk_entitysize = 100000001 })).Should().BeOfType<NoContent>();
        using (var written = JsonDocument.Parse(_caller.Patches.Single().Json))
            written.RootElement.GetProperty("sprk_entitysize").GetInt64().Should().Be(100000001);

        _caller.Patches.Clear();
        (await Change(new { sprk_entitysize = (long?)null })).Should().BeOfType<NoContent>();
        using var cleared = JsonDocument.Parse(_caller.Patches.Single().Json);
        cleared.RootElement.GetProperty("sprk_entitysize").ValueKind.Should().Be(JsonValueKind.Null);
    }

    // ── The priority claim: a key field no rule reads, read only when the change names it ────────────────────────────

    [Theory]
    [InlineData(100000000)]
    [InlineData(100000001)]
    [InlineData(null)]
    public async Task ApplyAsync_ThePriorityClaim_IsReadAndWritten_AsItsChoiceNumber_AndAClearIsANull(int? option)
    {
        _caller.Rows[$"sprk_iprights({RightId:D})"]["sprk_priorityclaim"] = option == 100000000 ? 100000001 : 100000000;

        (await Change(new { sprk_priorityclaim = option })).Should().BeOfType<NoContent>();

        _caller.Reads.Should().Contain(r => r.StartsWith($"sprk_iprights({RightId:D})?$select=", StringComparison.Ordinal)
                                            && r.Contains("sprk_priorityclaim", StringComparison.Ordinal));
        using var written = JsonDocument.Parse(_caller.Patches.Single().Json);
        written.RootElement.EnumerateObject().Select(p => p.Name).Should().Contain("sprk_priorityclaim");
        var value = written.RootElement.GetProperty("sprk_priorityclaim");
        (value.ValueKind == JsonValueKind.Null ? (int?)null : value.GetInt32()).Should().Be(option);
    }

    [Fact]
    public async Task ApplyAsync_AChangeThatDoesNotNameThePriorityClaim_NeverAsksForTheColumn()
    {
        (await Change(new { sprk_entitysize = 100000001 })).Should().BeOfType<NoContent>();

        _caller.Reads.Should().NotContain(r => r.Contains("sprk_priorityclaim", StringComparison.Ordinal),
            "an environment without the column still answers every other change");
    }

    /// <summary>The options are Dataverse's to hold, as for every choice of the right: its 400 is the route's 400.</summary>
    [Fact]
    public async Task ApplyAsync_APriorityClaimDataverseDoesNotKnow_Is400()
    {
        _caller.PatchStatus = StatusCodes.Status400BadRequest;

        var result = await Change(new { sprk_priorityclaim = 100000007 });

        var problem = result.Should().BeOfType<ProblemHttpResult>().Subject;
        problem.StatusCode.Should().Be(StatusCodes.Status400BadRequest);
        problem.ProblemDetails.Detail.Should().Be("Dataverse refused the change as written, so nothing was changed.");
    }

    [Fact]
    public async Task ApplyAsync_APriorityClaimThatIsNotANumber_Is400_AndNothingIsReadOrWritten()
    {
        Problem(await Change(new { sprk_priorityclaim = "Priority claimed" }), StatusCodes.Status400BadRequest, IpErrorCodes.KeyChangeInvalid);

        _caller.Reads.Should().BeEmpty();
        _caller.Patches.Should().BeEmpty();
    }

    [Fact]
    public async Task ApplyAsync_AParentOnAFilingTypeThatTakesNone_Is400ParentNotAllowed_AndWritesNothing()
    {
        _caller.Rows[$"sprk_iprights({ParentRight:D})"] = new Dictionary<string, object?>
        {
            ["_sprk_filingtypeid_value"] = FilingType.ToString("D"),
            ["_sprk_officeid_value"] = Office.ToString("D"),
        };

        Problem(await Change(new { sprk_parentrightid = ParentRight.ToString("D") }), StatusCodes.Status400BadRequest, IpErrorCodes.ParentNotAllowed);
        _caller.Patches.Should().BeEmpty();
    }

    [Fact]
    public async Task ApplyAsync_AParentTheFilingTypeAllows_IsWritten_ThePositiveControl()
    {
        var own = FilingTypeRow("TEST-PAT-UP", requiredFacts: null);
        own["sprk_parentrule"] = 659490001; // Optional
        own["sprk_allowedparentcodes"] = "TEST-PAT-UP";
        _caller.Rows[$"sprk_ipfilingtype_refs({FilingType:D})"] = own;
        _caller.Rows[$"sprk_iprights({ParentRight:D})"] = new Dictionary<string, object?>
        {
            ["_sprk_filingtypeid_value"] = FilingType.ToString("D"),
            ["_sprk_officeid_value"] = Office.ToString("D"),
        };

        (await Change(new { sprk_parentrightid = ParentRight.ToString("D") })).Should().BeOfType<NoContent>();

        WrittenByTheApplication()["sprk_parentrightid"].Should().Be(new EntityReference("sprk_ipright", ParentRight));
    }

    /// <summary>A new parent the caller opens and whose filing type is not in their read: with one stored, or no answer to whether one is, it is a parent they can't
    /// open; with none stored the rule decides on a parent without a type. The type is in no answer and no log.</summary>
    [Theory]
    [InlineData("stored")]
    [InlineData("fault")]
    [InlineData("none")]
    public async Task ApplyAsync_AParentWhoseFilingTypeIsNotInTheCallersRead_IsNeverAParentWithoutOne(string what)
    {
        var type = FilingTypeRow("TEST-PAT-CON", requiredFacts: null);
        type["sprk_parentrule"] = 659490001;
        type["sprk_allowedparentcodes"] = "TEST-PAT-NP";
        _caller.Rows[$"sprk_ipfilingtype_refs({FilingType:D})"] = type;
        _caller.Rows[$"sprk_ipfilingtype_refs({OtherFilingType:D})"] = FilingTypeRow("TEST-PAT-NP", requiredFacts: null);
        _caller.Rows[$"sprk_iprights({ParentRight:D})"] = new Dictionary<string, object?>
        {
            ["_sprk_filingtypeid_value"] = what == "none" ? null : OtherFilingType.ToString("D"),
            ["_sprk_officeid_value"] = Office.ToString("D"),
            ["versionnumber"] = 3L,
        };
        _caller.MaskedOn.Add(($"sprk_iprights({ParentRight:D})", "_sprk_filingtypeid_value"));
        if (what == "fault")
            _appOnly.Setup(e => e.RetrieveAsync("sprk_ipright", ParentRight, It.IsAny<string[]>(), It.IsAny<CancellationToken>())).ThrowsAsync(new TimeoutException("down"));
        var log = new IpCreatingActionRaiseTests.ListLogger<object>();

        var result = await IpKeyFieldChange.ApplyAsync("sprk_ipright", RightId, JsonSerializer.SerializeToElement(new { sprk_parentrightid = ParentRight.ToString("D") }),
            _caller, _appOnly.Object, IpJobRows.Configuration, log, "trace-021", CancellationToken.None);

        var problem = result.Should().BeOfType<ProblemHttpResult>().Subject;
        if (what == "none")
            problem.ProblemDetails.Extensions["errorCode"].Should().Be(IpErrorCodes.ParentNotAllowed);
        else
            problem.ProblemDetails.Extensions["errorCode"].Should().NotBe(IpErrorCodes.ParentNotAllowed);
        string.Join("\n", log.Entries.Select(e => e.Message).Append(JsonSerializer.Serialize(problem.ProblemDetails)))
            .Should().NotContain("TEST-PAT-NP").And.NotContainEquivalentOf(OtherFilingType.ToString("D"));
        NothingWritten();
    }

    [Fact]
    public async Task ApplyAsync_AContinuationReParentedToAProvisional_Is400ParentNotAllowed_AndWritesNothing()
    {
        // The right's filing type is a continuation: its parents may be non-provisional applications only; the new parent is a provisional.
        var continuation = FilingTypeRow("TEST-PAT-CON", requiredFacts: null);
        continuation["sprk_parentrule"] = 659490002; // Required
        continuation["sprk_allowedparentcodes"] = "TEST-PAT-NP";
        _caller.Rows[$"sprk_ipfilingtype_refs({FilingType:D})"] = continuation;
        _caller.Rows[$"sprk_ipfilingtype_refs({OtherFilingType:D})"] = FilingTypeRow("TEST-PAT-PROV", requiredFacts: null);
        _caller.Rows[$"sprk_iprights({ParentRight:D})"] = new Dictionary<string, object?>
        {
            ["_sprk_filingtypeid_value"] = OtherFilingType.ToString("D"),
            ["_sprk_officeid_value"] = Office.ToString("D"),
        };

        Problem(await Change(new { sprk_parentrightid = ParentRight.ToString("D") }), StatusCodes.Status400BadRequest, IpErrorCodes.ParentNotAllowed);
        _caller.Patches.Should().BeEmpty();
    }

    private static readonly Guid Child = Guid.Parse("a0210000-0000-4000-8000-0000000000de");

    /// <summary>The right is the PARENT of a child whose filing type allows parents of <paramref name="allowedParentCodes"/> only.</summary>
    private void ScriptChild(string allowedParentCodes)
    {
        var child = FilingTypeRow("CHILD-PAT-CON", requiredFacts: null);
        child["sprk_parentrule"] = 659490001;
        child["sprk_allowedparentcodes"] = allowedParentCodes;
        _caller.Rows[$"sprk_ipfilingtype_refs({ChildFilingType:D})"] = child;
        _caller.Rows[$"sprk_ipfilingtype_refs({OtherFilingType:D})"] = FilingTypeRow("OTHER-PAT-UP", requiredFacts: null);
        _caller.Rows["sprk_iprights"] = new Dictionary<string, object?>
        {
            ["value"] = new[]
            {
                new Dictionary<string, object?>
                {
                    ["sprk_iprightid"] = Child.ToString("D"), ["_sprk_filingtypeid_value"] = ChildFilingType.ToString("D"), ["_sprk_officeid_value"] = Office.ToString("D"),
                },
            },
        };
    }

    [Fact]
    public async Task ApplyAsync_ChangingAParentsFilingTypeToOneItsChildDoesNotAllow_Is400ParentNotAllowed_AndWritesNothing()
    {
        ScriptChild(allowedParentCodes: "TEST-PAT-UP");

        Problem(await Change(new { sprk_filingtypeid = OtherFilingType.ToString("D") }), StatusCodes.Status400BadRequest, IpErrorCodes.ParentNotAllowed);

        _caller.Patches.Should().BeEmpty();
        _caller.Reads.Should().Contain(r => r.StartsWith("sprk_iprights?", StringComparison.Ordinal) && r.Contains($"sprk_iprightid eq {Child:D}"));
    }

    [Fact]
    public async Task ApplyAsync_ChangingAParentsFilingTypeToOneItsChildAllows_IsWritten_ThePositiveControl()
    {
        ScriptChild(allowedParentCodes: "TEST-PAT-UP,OTHER-PAT-UP");

        (await Change(new { sprk_filingtypeid = OtherFilingType.ToString("D") })).Should().BeOfType<NoContent>();
        WrittenByTheApplication();
    }

    [Fact]
    public async Task ApplyAsync_ChangingAParentsFilingType_WhenAChildTheCallerCannotReadExists_Is500CheckFailed_AndWritesNothing()
    {
        ScriptChild(allowedParentCodes: "TEST-PAT-UP,OTHER-PAT-UP");
        UnopenedChildren = 1;

        Problem(await Change(new { sprk_filingtypeid = OtherFilingType.ToString("D") }), StatusCodes.Status500InternalServerError, IpErrorCodes.CheckFailed);
        _caller.Patches.Should().BeEmpty();
    }

    /// <summary>A child the caller can't open, one whose read did not answer and a list that is not complete refuse alike in kind: nothing is changed, and neither
    /// the answer nor the log says which or how many.</summary>
    [Theory]
    [InlineData(1, "Some rights filed under this one could not be checked, so nothing was changed.")]
    [InlineData(3, "Some rights filed under this one could not be checked, so nothing was changed.")]
    public async Task ApplyAsync_AChildTheCallerCantOpen_RefusesWithOneText_WithoutAnIdOrACount(int unopened, string text)
    {
        ScriptChild(allowedParentCodes: "TEST-PAT-UP,OTHER-PAT-UP");
        UnopenedChildren = unopened;
        var log = new IpCreatingActionRaiseTests.ListLogger<object>();

        var result = await IpKeyFieldChange.ApplyAsync("sprk_ipright", RightId, JsonSerializer.SerializeToElement(new { sprk_filingtypeid = OtherFilingType.ToString("D") }),
            _caller, _appOnly.Object, IpJobRows.Configuration, log, "trace-021", CancellationToken.None);

        var problem = Problem(result, StatusCodes.Status500InternalServerError, IpErrorCodes.CheckFailed);
        problem.ProblemDetails.Detail.Should().Be(text);
        var said = string.Join("\n", log.Entries.Select(e => e.Message).Append(JsonSerializer.Serialize(problem.ProblemDetails)));
        for (var n = 1; n <= unopened; n++)
            said.Should().NotContainEquivalentOf(Unopened(n).ToString("D"));
        said.Should().NotContain($" {unopened} ");
        NothingWritten();
    }

    [Theory]
    [InlineData("the list faults")]
    [InlineData("the list has a next page")]
    [InlineData("the caller's question faults")]
    public async Task ApplyAsync_ChildrenThatCouldNotAllBeAsked_AreCheckFailed_AndNothingIsWritten(string what)
    {
        ScriptChild(allowedParentCodes: "TEST-PAT-UP,OTHER-PAT-UP");
        var list = _appOnly.Setup(e => e.RetrieveMultipleAsync(It.Is<Microsoft.Xrm.Sdk.Query.QueryExpression>(q => q.EntityName == "sprk_ipright" && what != "the caller's question faults"), It.IsAny<CancellationToken>()));
        if (what == "the list faults")
            list.ThrowsAsync(new TimeoutException("down"));
        else
            list.ReturnsAsync(new EntityCollection { MoreRecords = true });
        if (what == "the caller's question faults")
            _caller.OnGet = path => path.StartsWith("sprk_iprights?", StringComparison.Ordinal) ? DataverseUserResponse.Fail(503, "x", "down") : null;

        Problem(await Change(new { sprk_filingtypeid = OtherFilingType.ToString("D") }), StatusCodes.Status500InternalServerError, IpErrorCodes.CheckFailed)
            .ProblemDetails.Detail.Should().Be("The rights filed under this one could not all be read, so nothing was changed.");
        NothingWritten();
    }

    /// <summary>The caller's answer to the question about the children holds no filing type; the rule goes by the application's list.</summary>
    [Fact]
    public async Task ApplyAsync_AChildIsCheckedByTheFilingTypeTheApplicationReads()
    {
        ScriptChild(allowedParentCodes: "TEST-PAT-UP");
        _caller.OnGet = path => path.StartsWith("sprk_iprights?", StringComparison.Ordinal)
            ? DataverseUserResponse.Ok(200, JsonSerializer.SerializeToElement(new { value = new[] { new { sprk_iprightid = Child } } }))
            : null;

        Problem(await Change(new { sprk_filingtypeid = OtherFilingType.ToString("D") }), StatusCodes.Status400BadRequest, IpErrorCodes.ParentNotAllowed);
        NothingWritten();
    }

    [Fact]
    public async Task ApplyAsync_AChangeThatTouchesNeitherFilingTypeNorOffice_ReadsNoChildren()
    {
        ScriptChild(allowedParentCodes: "TEST-PAT-UP");

        (await Change(new { sprk_applicationnumber = "17/123,456" })).Should().BeOfType<NoContent>();
        _caller.Reads.Should().NotContain(r => r.StartsWith("sprk_iprights?", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ApplyAsync_WhenTheChildrenCannotAllBeRead_Is500CheckFailed_AndWritesNothing()
    {
        ScriptChild(allowedParentCodes: "TEST-PAT-UP,OTHER-PAT-UP");
        _caller.Rows["sprk_iprights"]["@odata.nextLink"] = "https://example.invalid/next";

        Problem(await Change(new { sprk_filingtypeid = OtherFilingType.ToString("D") }), StatusCodes.Status500InternalServerError, IpErrorCodes.CheckFailed);
        _caller.Patches.Should().BeEmpty();
    }

    [Fact]
    public async Task ApplyAsync_ChangingAnyKeyField_OfARightWithAStoredStatus_IsAdmitted_AndNeverWritesTheDerivedStatus()
    {
        // The stored lifecycle agrees with the stage (Filed = Pending): the status check passes, and the status is not rewritten.
        _caller.Rows[$"sprk_iprights({RightId:D})"]["_sprk_stageid_value"] = Stage.ToString("D");
        _caller.Rows[$"sprk_iprights({RightId:D})"]["sprk_lifecycle"] = 659490001;

        (await Change(new { sprk_applicationnumber = "17/123,456" })).Should().BeOfType<NoContent>();

        using var written = JsonDocument.Parse(_caller.Patches.Single().Json);
        written.RootElement.TryGetProperty("sprk_lifecycle", out _).Should().BeFalse();
        written.RootElement.TryGetProperty("sprk_st27state", out _).Should().BeFalse();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("not a number")]
    public async Task ApplyAsync_ARightWithAStageButNoReadableLifecycle_IsCheckFailed_BeforeAnyRule_AndWritesNothing(string? lifecycle)
    {
        // DEF-40 (c): the one read every IP change shares refuses it, so this change, the stage change and the base-date change all stop here.
        _caller.Rows[$"sprk_iprights({RightId:D})"]["_sprk_stageid_value"] = Stage.ToString("D");
        _caller.Rows[$"sprk_iprights({RightId:D})"]["sprk_lifecycle"] = lifecycle;

        Problem(await Change(new { sprk_applicationnumber = "17/123,456" }), StatusCodes.Status500InternalServerError, IpErrorCodes.CheckFailed);

        _caller.Patches.Should().BeEmpty();
        _caller.Reads.Should().ContainSingle("only the right itself was read: no link, no rule");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("not an id")]
    public async Task ApplyAsync_ARightWithALifecycleButNoReadableStage_IsCheckFailed_BeforeAnyRule_AndWritesNothing(string? stage)
    {
        // The other direction: every writer sets the stage and the lifecycle together, so one without the other is not "no stage yet".
        _caller.Rows[$"sprk_iprights({RightId:D})"]["_sprk_stageid_value"] = stage;
        _caller.Rows[$"sprk_iprights({RightId:D})"]["sprk_lifecycle"] = 659490000;

        Problem(await Change(new { sprk_applicationnumber = "17/123,456" }), StatusCodes.Status500InternalServerError, IpErrorCodes.CheckFailed)
            .ProblemDetails.Detail.Should().StartWith("The record has a lifecycle but its stage could not be read, so nothing was changed.");

        _caller.Patches.Should().BeEmpty();
        _caller.Reads.Should().ContainSingle("only the right itself was read: no link, no rule");
    }

    [Fact]
    public async Task ApplyAsync_ARightWithNoStageAtAll_HasNoLifecycle_AndIsChangedAsUsual()
    {
        _caller.Rows[$"sprk_iprights({RightId:D})"]["_sprk_stageid_value"] = null;
        _caller.Rows[$"sprk_iprights({RightId:D})"]["sprk_lifecycle"] = null;

        (await Change(new { sprk_applicationnumber = "17/123,456" })).Should().BeOfType<NoContent>();
    }

    // ── Task 023 c4 slice C: the key-field change and a non-routine close ───────────────────────────────────────────────

    private static readonly Guid ClosedStage = Guid.Parse("a0230000-0000-4000-8000-0000000000b1");
    private static readonly Guid AbandonedReason = Guid.Parse("a0230000-0000-4000-8000-0000000000b2");

    private void StoredNonRoutineClose()
    {
        _caller.Rows[$"sprk_ipstage_refs({ClosedStage:D})"] = new Dictionary<string, object?>
        {
            ["sprk_code"] = "CLOSED",
            ["sprk_iptype"] = Patent,
            ["sprk_lifecycle"] = 659490003,
            ["sprk_st27state"] = 659490003,
            ["sprk_st27stage"] = 659490005,
        };
        _caller.Rows[$"sprk_ipclosedreason_refs({AbandonedReason:D})"] = new Dictionary<string, object?>
        {
            ["sprk_code"] = "ABANDONED",
            ["sprk_nonroutine"] = true,
            ["sprk_st27state"] = 659490001,
            ["sprk_continuedinlaterfilings"] = false,
        };
        _caller.Rows[$"sprk_iprights({RightId:D})"]["_sprk_stageid_value"] = ClosedStage.ToString("D");
        _caller.Rows[$"sprk_iprights({RightId:D})"]["_sprk_closedreasonid_value"] = AbandonedReason.ToString("D");
        _caller.Rows[$"sprk_iprights({RightId:D})"]["sprk_lifecycle"] = 659490003;
    }

    [Fact]
    public async Task ApplyAsync_AKeyField_OfARightTheStageRouteClosedNonRoutinely_IsAdmitted_AndWritesNoStatus()
    {
        // The close and its Decision Record were written by the stage route; this change neither sets nor clears them, so it is not
        // refused (it was 500 ip_check_failed before slice C, and would have been the create's 400 with the wrong advice).
        StoredNonRoutineClose();

        (await Change(new { sprk_applicationnumber = "17/123,456" })).Should().BeOfType<NoContent>();

        using var written = JsonDocument.Parse(_caller.Patches.Single().Json);
        written.RootElement.TryGetProperty("sprk_lifecycle", out _).Should().BeFalse();
        written.RootElement.TryGetProperty("sprk_ClosedReasonId@odata.bind", out _).Should().BeFalse();
        written.RootElement.TryGetProperty("sprk_StageId@odata.bind", out _).Should().BeFalse();
    }

    [Fact]
    public async Task ApplyAsync_TheClosedReason_IsNotAKeyField_Refused400_NothingWritten()
    {
        // The key-field change cannot SET a (non-routine) closed reason: the column is context only, so a change naming it is refused.
        StoredNonRoutineClose();

        Problem(await Change(new { sprk_closedreasonid = AbandonedReason.ToString("D") }), StatusCodes.Status400BadRequest, IpErrorCodes.KeyChangeInvalid);
        _caller.Patches.Should().BeEmpty();
    }

    /// <summary>The caller's Dataverse: rows by path, entity sets for the IP tables, and every conditional write.</summary>
    internal sealed class ScriptedCaller : IDataverseUserClient
    {
        private static readonly Dictionary<string, string> EntitySets = new()
        {
            ["sprk_ipright"] = "sprk_iprights",
            ["sprk_ipfamily"] = "sprk_ipfamilies",
            ["sprk_ipfilingtype_ref"] = "sprk_ipfilingtype_refs",
            ["sprk_countryregion_ref"] = "sprk_countryregion_refs",
            ["sprk_ipstage_ref"] = "sprk_ipstage_refs",
            ["sprk_ipclosedreason_ref"] = "sprk_ipclosedreason_refs",
            ["contact"] = "contacts",
            ["systemuser"] = "systemusers",
        };

        /// <summary>How Dataverse says the tables the stage change binds are owned (DEF-40 (c)). RetrievePrincipalAccess refuses every one of
        /// them that is not user-owned (400 0x80040800); AppendTo there is the table's privilege. The other tables keep the plain answer.</summary>
        private static readonly Dictionary<string, string> Ownership = new()
        {
            ["sprk_ipstage_ref"] = "OrganizationOwned",
            ["sprk_ipclosedreason_ref"] = "OrganizationOwned",
            ["systemuser"] = "BusinessOwned",
            ["contact"] = "UserOwned",
        };

        /// <summary>The business unit every grant is anchored at and a <c>systemusers</c> row may name (<c>_businessunitid_value</c>).</summary>
        public static readonly Guid RootBusinessUnit = Guid.Parse("a0230000-0000-4000-8000-0000000000bb");

        /// <summary>Tables whose AppendTo privilege the caller does not hold.</summary>
        public HashSet<string> NoAppendToPrivilege { get; } = new();

        /// <summary>Answers or throws ahead of the script, by path; <c>null</c> lets the script answer.</summary>
        public Func<string, DataverseUserResponse?>? OnGet { get; set; }

        public Dictionary<string, Dictionary<string, object?>> Rows { get; } = new();

        /// <summary>Records the caller may not append to (RetrievePrincipalAccess answers read only).</summary>
        public HashSet<Guid> NoAppendTo { get; } = new();

        /// <summary>The columns whose definition says they are field-secured.</summary>
        public HashSet<string> Secured { get; } = new();
        public HashSet<string> Denied { get; } = new();

        /// <summary>Right columns (their Web API names) a column profile keeps from the caller: null in their answer, with no error.</summary>
        public HashSet<string> Masked { get; } = new();

        /// <summary>As <see cref="Masked"/>, for one row.</summary>
        public HashSet<(string Row, string Column)> MaskedOn { get; } = new();
        public HashSet<string> Missing { get; } = new();
        public List<string> Faulted { get; } = new();
        public List<string> Reads { get; } = new();
        public List<(string Path, string Json, long Version)> Patches { get; } = new();
        public int PatchStatus { get; set; } = StatusCodes.Status204NoContent;
        public Action? OnPatch { get; set; }

        /// <summary>The write's own answer (a failure without a status included); <c>null</c>: <see cref="PatchStatus"/> decides.</summary>
        public DataverseUserResponse? PatchAnswer { get; set; }

        /// <summary>Answers the write, given the token it was sent with; <c>null</c>: the script does.</summary>
        public Func<CancellationToken, Task<DataverseUserResponse>>? OnSend { get; set; }

        public Task<DataverseUserResponse> GetAsync(string relativePath, CancellationToken cancellationToken)
        {
            Reads.Add(relativePath);
            if (OnGet?.Invoke(relativePath) is { } scripted)
                return Task.FromResult(scripted);
            if (relativePath.StartsWith("EntityDefinitions(LogicalName='", StringComparison.Ordinal) && relativePath.Contains(")/Attributes?", StringComparison.Ordinal))
            {
                return Task.FromResult(DataverseUserResponse.Ok(200, JsonSerializer.SerializeToElement(new
                {
                    value = ColumnsAsked(relativePath).Select(c => new { LogicalName = c, IsSecured = Secured.Contains(c) }),
                })));
            }

            if (relativePath.StartsWith("EntityDefinitions(LogicalName='", StringComparison.Ordinal))
            {
                var table = relativePath["EntityDefinitions(LogicalName='".Length..relativePath.IndexOf('\'', "EntityDefinitions(LogicalName='".Length)];
                return Task.FromResult(DataverseUserResponse.Ok(200, Ownership.TryGetValue(table, out var ownership)
                    ? JsonSerializer.SerializeToElement(new
                    {
                        EntitySetName = EntitySets[table],
                        OwnershipType = ownership,
                        PrimaryIdAttribute = table + "id",
                        Privileges = new[] { new { PrivilegeType = "AppendTo", Name = "prvAppendTo" + table } },
                    })
                    : JsonSerializer.SerializeToElement(new { EntitySetName = EntitySets[table], OwnershipType = "UserOwned", Privileges = Array.Empty<object>() })));
            }

            if (relativePath.Contains("RetrieveUserSetOfPrivilegesByNames", StringComparison.Ordinal))
            {
                var asked = Uri.UnescapeDataString(relativePath[(relativePath.IndexOf("@p1=", StringComparison.Ordinal) + 4)..]);
                var held = Ownership.Keys.Where(t => asked.Contains($"\"prvAppendTo{t}\"", StringComparison.Ordinal) && !NoAppendToPrivilege.Contains(t));
                return Task.FromResult(DataverseUserResponse.Ok(200, JsonSerializer.SerializeToElement(new
                {
                    RolePrivileges = held.Select(t => new { Depth = "Global", BusinessUnitId = RootBusinessUnit, PrivilegeName = "prvAppendTo" + t }),
                })));
            }

            if (relativePath.Contains("RetrievePrincipalAccess", StringComparison.Ordinal))
            {
                var target = Uri.UnescapeDataString(relativePath[(relativePath.IndexOf("@p1=", StringComparison.Ordinal) + 4)..]);
                if (Ownership.Any(o => o.Value != "UserOwned" && target.Contains($"\"{EntitySets[o.Key]}(", StringComparison.Ordinal)))
                {
                    return Task.FromResult(DataverseUserResponse.Fail(400, DataverseUserClientErrorCodes.BadRequest,
                        "0x80040800: the 'RetrievePrincipalAccess' method does not support entities of this type."));
                }

                var hidden = NoAppendTo.Any(id => target.Contains(id.ToString("D"), StringComparison.OrdinalIgnoreCase));
                return Task.FromResult(DataverseUserResponse.Ok(200, JsonSerializer.SerializeToElement(new
                {
                    AccessRights = hidden ? "ReadAccess" : "ReadAccess, WriteAccess, AppendAccess, AppendToAccess",
                })));
            }

            var row = relativePath.Split('?')[0];
            if (Faulted.Any(f => row.StartsWith(f, StringComparison.Ordinal)))
                return Task.FromResult(DataverseUserResponse.Fail(503, DataverseUserClientErrorCodes.BadRequest, "Scripted fault."));
            if (Denied.Contains(row))
                return Task.FromResult(DataverseUserResponse.Fail(403, DataverseUserClientErrorCodes.AccessDenied, "No read."));
            if (Missing.Contains(row) || !Rows.TryGetValue(row, out var values))
                return Task.FromResult(DataverseUserResponse.Fail(404, DataverseUserClientErrorCodes.NotFound, "Does not exist."));
            if (Masked.Count + MaskedOn.Count > 0 && row.StartsWith("sprk_iprights(", StringComparison.Ordinal))
                values = values.ToDictionary(v => v.Key, v => Masked.Contains(v.Key) || MaskedOn.Contains((row, v.Key)) ? null : v.Value);
            // As Dataverse: one row always names its own id, whatever columns are asked.
            if (EntitySets.FirstOrDefault(s => row.StartsWith(s.Value + "(", StringComparison.Ordinal)).Key is { } named && !values.ContainsKey(named + "id"))
                values = new Dictionary<string, object?>(values) { [named + "id"] = row[(row.IndexOf('(') + 1)..^1] };
            return Task.FromResult(DataverseUserResponse.Ok(200, JsonSerializer.SerializeToElement(values)));
        }

        /// <summary>The columns a question about column definitions names.</summary>
        public static List<string> ColumnsAsked(string path) =>
            [.. System.Text.RegularExpressions.Regex.Matches(Uri.UnescapeDataString(path[path.IndexOf("$filter=", StringComparison.Ordinal)..]), "LogicalName eq '([^']+)'")
                .Select(m => m.Groups[1].Value)];

        public Task<DataverseUserResponse> PatchAsync(string relativePath, string jsonBody, long expectedVersion, CancellationToken cancellationToken)
        {
            OnPatch?.Invoke();
            if (OnSend is { } send)
                return send(cancellationToken);
            if (PatchAnswer is { } answer)
                return Task.FromResult(answer);
            if (PatchStatus >= 400)
                return Task.FromResult(DataverseUserResponse.Fail(PatchStatus, DataverseUserClientErrorCodes.BadRequest, "Precondition failed."));
            Patches.Add((relativePath, jsonBody, expectedVersion));
            return Task.FromResult(DataverseUserResponse.Ok(204, null));
        }

        public Task<DataverseUserResponse> GetWithFormattedValuesAsync(string relativePath, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<DataverseUserResponse> PostAsync(string absoluteApiPath, string jsonBody, CancellationToken cancellationToken) =>
            throw new NotSupportedException("the key-field change never creates");

        public Task<DataverseUserResponse> PostAsync(string absoluteApiPath, string jsonBody, bool preferRepresentation, CancellationToken cancellationToken) =>
            throw new NotSupportedException("the key-field change never creates");

        public Task<DataverseUserResponse> PatchAsync(string relativePath, string jsonBody, CancellationToken cancellationToken) =>
            throw new NotSupportedException("the key-field change writes only conditionally on the version it read");

        public Task<DataverseUserResponse> DeleteAsync(string relativePath, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }
}
