using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Xrm.Sdk;
using Moq;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.RecordCreation;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Ip;

/// <summary>
/// spaarke-ip-module-r1: a person chooses the first filing right of a family, or leaves it empty, through the typed key-field change. The first filing right belongs to
/// the family. The write is the person's own, on the version of the family that was read before the right was checked.
/// </summary>
public partial class IpKeyFieldChangeTests
{
    private const long ChosenFamilyVersion = 9;
    private const string FirstFilingBind = "sprk_FirstFilingRightId@odata.bind";
    private const string ApplicationReadsTheChosenRight = "[application read: the chosen right]";
    private static readonly Guid Chosen = Guid.Parse("a0210000-0000-4000-8000-0000000000e0");

    /// <summary>What the application reads of the chosen right: its family and its state. An active right of the family by default.</summary>
    private EntityReference? _chosenFamily = new("sprk_ipfamily", Family);
    private int _chosenState;
    private Func<Exception?>? _chosenFault;
    private bool _chosenIsThere = true;

    private Task<IResult> Choose(Guid? right) => ChangeFamily(new Dictionary<string, object?> { ["sprk_firstfilingrightid"] = right?.ToString("D") });

    private Task<IResult> ChangeFamily(Dictionary<string, object?> body)
    {
        _caller.Rows[ChosenRow] = _caller.Rows.GetValueOrDefault(ChosenRow) ?? [];
        _appOnly.Setup(e => e.RetrieveAsync("sprk_ipright", Chosen, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .Returns((string table, Guid id, string[] columns, CancellationToken _) =>
            {
                columns.Should().BeEquivalentTo(["sprk_familyid", "statecode"]);
                _caller.Reads.Add(ApplicationReadsTheChosenRight);
                return _chosenFault?.Invoke() is { } fault ? Task.FromException<Entity>(fault)
                    : Task.FromResult(_chosenIsThere ? new Entity(table, id) { ["sprk_familyid"] = _chosenFamily, ["statecode"] = new OptionSetValue(_chosenState) } : null!);
            });
        return IpKeyFieldChange.ApplyAsync("sprk_ipfamily", Family, JsonSerializer.SerializeToElement(body), _caller, _appOnly.Object, IpJobRows.Configuration,
            _moveLog, "trace-choice", CancellationToken.None, AnyParentMove(), clock: _clock);
    }

    private static string ChosenRow => $"sprk_iprights({Chosen:D})";

    private static bool ReadsTheChosen(string path) => path == $"{ChosenRow}?$select=sprk_iprightid";

    /// <summary>The person's one write of the family, on the version read, and no write of the application.</summary>
    private JsonElement WrittenByThePerson()
    {
        _transactions.Should().BeEmpty("the write is the person's own");
        _jobs.Stored.Should().BeEmpty();
        _parentMoves.Should().BeEmpty();
        var (path, json, version) = _caller.Patches.Should().ContainSingle().Subject;
        (path, version).Should().Be((FamilyRow(Family), ChosenFamilyVersion));
        return JsonDocument.Parse(json).RootElement.Clone();
    }

    // ── What is saved ──────────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>The order is part of the rule: the family's version, the person's Write on it, their Read on the right, the right's family, the write.</summary>
    [Fact]
    public async Task FirstFiling_ARightOfTheFamily_IsSavedByThePerson_OnTheVersionReadBeforeTheRight()
    {
        var before = -1;
        _caller.OnPatch = () => before = _caller.Reads.Count;

        (await Choose(Chosen)).Should().BeOfType<NoContent>();

        var written = WrittenByThePerson();
        written.EnumerateObject().Should().ContainSingle().Which.Name.Should().Be(FirstFilingBind);
        written.GetProperty(FirstFilingBind).GetString().Should().Be($"/sprk_iprights({Chosen:D})");
        int[] order =
        [
            _caller.Reads.FindIndex(r => r.StartsWith($"{FamilyRow(Family)}?$select=", StringComparison.Ordinal) && r.Contains("versionnumber", StringComparison.Ordinal)),
            _caller.Reads.FindIndex(r => AsksRightsOn(r, Family)), _caller.Reads.FindIndex(ReadsTheChosen), _caller.Reads.IndexOf(ApplicationReadsTheChosenRight),
        ];
        order.Should().NotContain(-1).And.BeInAscendingOrder();
        before.Should().Be(_caller.Reads.Count).And.BeGreaterThan(order[^1]);
        _caller.Reads.Count(r => r.StartsWith(FamilyRow(Family), StringComparison.Ordinal)).Should().Be(1, "the version is not read again before the write");
    }

    /// <summary>None needs Write on the family and nothing more: no right is asked about, and no Append.</summary>
    [Fact]
    public async Task FirstFiling_None_IsSaved_WithWriteOnTheFamilyAlone()
    {
        _caller.Rows[FamilyRow(Family)]["_sprk_firstfilingrightid_value"] = Chosen.ToString("D");
        _caller.OnGet = path => AsksRightsOn(path, Family) ? RightsHeld("ReadAccess, WriteAccess") : null;

        (await Choose(null)).Should().BeOfType<NoContent>();

        var written = WrittenByThePerson();
        written.EnumerateObject().Should().ContainSingle().Which.Name.Should().Be(FirstFilingBind);
        written.GetProperty(FirstFilingBind).ValueKind.Should().Be(JsonValueKind.Null);
        _caller.Reads.Should().NotContain(r => r.Contains("sprk_iprights(", StringComparison.Ordinal)).And.NotContain(ApplicationReadsTheChosenRight);
    }

    /// <summary>The IP type of a family changes as before: one read of the family, no question about the person's rights, one write.</summary>
    [Fact]
    public async Task FirstFiling_NotNamed_TheIpTypeAlone_AsksNothingMore()
    {
        (await ChangeFamily(new() { ["sprk_iptype"] = 100000001 })).Should().BeOfType<NoContent>();

        WrittenByThePerson().EnumerateObject().Should().ContainSingle().Which.Name.Should().Be("sprk_iptype");
        _caller.Reads.Should().ContainSingle().Which.Should().StartWith($"{FamilyRow(Family)}?$select=");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FirstFiling_BesideTheIpType_IsOneWrite_OrNone(bool ofTheFamily)
    {
        _chosenFamily = new EntityReference("sprk_ipfamily", ofTheFamily ? Family : OtherFamily);

        var result = await ChangeFamily(new() { ["sprk_iptype"] = 100000001, ["sprk_firstfilingrightid"] = Chosen.ToString("D") });

        if (ofTheFamily)
            WrittenByThePerson().EnumerateObject().Select(p => p.Name).Should().BeEquivalentTo("sprk_iptype", FirstFilingBind);
        else
            Problem(result, StatusCodes.Status400BadRequest, "ip_first_filing_other_family");
        _caller.Patches.Should().HaveCount(ofTheFamily ? 1 : 0);
    }

    [Theory]
    [InlineData("not an id")]
    [InlineData("00000000-0000-0000-0000-000000000000")]
    [InlineData(7)]
    public async Task FirstFiling_AValueThatIsNoId_IsRefused_BeforeAnyRead(object value)
    {
        Problem(await ChangeFamily(new() { ["sprk_firstfilingrightid"] = value }), StatusCodes.Status400BadRequest, IpErrorCodes.KeyChangeInvalid);

        _caller.Reads.Should().BeEmpty();
        NothingWritten();
    }

    // ── What is refused about the right ────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FirstFiling_ARightOfAnotherFamily_IsRefused_WithItsOwnText_AndNothingIsWritten(bool inOne)
    {
        _chosenFamily = inOne ? new EntityReference("sprk_ipfamily", OtherFamily) : null;

        Problem(await Choose(Chosen), StatusCodes.Status400BadRequest, "ip_first_filing_other_family").ProblemDetails.Detail.Should().Be(
            "This IP right belongs to another family, so nothing was changed. Choose a right of this family.");

        NothingWritten();
        _moveLog.Messages.Should().ContainSingle(m => m.Contains("ip_first_filing_other_family", StringComparison.Ordinal)).Which.Should().Contain(Chosen.ToString("D"))
            .And.NotContain(OtherFamily.ToString("D"));
    }

    /// <summary>A right the person can't read, one that is not there and one that is not active have one answer, whichever family it is in. Only the log says which, and a
    /// right the person can't read is not read further.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FirstFiling_AnUnreadable_AMissing_AndAnInactiveRight_HaveOneAnswer(bool ofTheFamily)
    {
        _chosenFamily = new EntityReference("sprk_ipfamily", ofTheFamily ? Family : OtherFamily);
        var answers = new List<string>();
        async Task Refused(string reason, bool readByTheApplication)
        {
            _caller.Reads.Clear();
            var problem = Problem(await Choose(Chosen), StatusCodes.Status404NotFound, IpErrorCodes.RecordNotFound);
            answers.Add(JsonSerializer.Serialize(problem.ProblemDetails));
            _caller.Reads.Contains(ApplicationReadsTheChosenRight).Should().Be(readByTheApplication);
            _moveLog.Messages.Last().Should().Contain($"Reason: {reason} ").And.Contain(Chosen.ToString("D"));
            NothingWritten();
        }

        _caller.Denied.Add(ChosenRow);
        await Refused("not_readable", readByTheApplication: false);
        _caller.Denied.Clear();
        _caller.Missing.Add(ChosenRow);
        await Refused("not_readable", readByTheApplication: false);
        _caller.Missing.Clear();
        _chosenFault = () => IpJobRows.Fault(unchecked((int)0x80040217));
        await Refused("missing", readByTheApplication: true);
        (_chosenFault, _chosenIsThere) = (null, false);
        await Refused("missing", readByTheApplication: true);
        (_chosenIsThere, _chosenState) = (true, 1);
        await Refused("not_active", readByTheApplication: true);

        answers.Distinct().Should().ContainSingle().Which.Should().NotContain(Chosen.ToString("D")).And.NotContain(OtherFamily.ToString("D"));
    }

    [Fact]
    public async Task FirstFiling_WhoseRightIsNotReadByTheApplication_IsCheckFailed_AndNothingIsWritten()
    {
        _chosenFault = () => new TimeoutException("down");

        Problem(await Choose(Chosen), StatusCodes.Status500InternalServerError, IpErrorCodes.CheckFailed).ProblemDetails.Detail.Should().Be(
            "A check could not be completed, so nothing was changed.");

        NothingWritten();
    }

    // ── What the person needs ──────────────────────────────────────────────────────────────────────────────────────

    /// <summary>Without Write on the family nothing is said of the right, whatever it is.</summary>
    [Theory]
    [InlineData("ReadAccess, AppendAccess, AppendToAccess", true)]
    [InlineData("ReadAccess, AppendAccess, AppendToAccess", false)]
    [InlineData("ReadAccess, WriteAccess", true)]
    public async Task FirstFiling_WithoutWriteOrAppendOnTheFamily_IsDenied_BeforeTheRightIsAskedAbout(string held, bool aRight)
    {
        _chosenFamily = new EntityReference("sprk_ipfamily", OtherFamily);
        _caller.OnGet = path => AsksRightsOn(path, Family) ? RightsHeld(held) : null;

        Problem(await Choose(aRight ? Chosen : null), StatusCodes.Status403Forbidden, RecordCreationRefusal.DeniedCode);

        _caller.Reads.Should().NotContain(r => ReadsTheChosen(r)).And.NotContain(ApplicationReadsTheChosenRight);
        NothingWritten();
    }

    [Theory]
    [InlineData("who", 503)]
    [InlineData("who", 401)]
    [InlineData("who", -1)]
    [InlineData("the family", 503)]
    [InlineData("the family", 429)]
    [InlineData("the family", 0)]
    [InlineData("the family", -1)]
    [InlineData("the right", 503)]
    [InlineData("the right", 429)]
    [InlineData("the right", 401)]
    [InlineData("the right", 400)]
    [InlineData("the right", 0)]
    [InlineData("the right", 200)]
    [InlineData("the right", -1)]
    public async Task FirstFiling_AQuestionWithoutAnAnswer_Is503_AndNothingIsWritten(string which, int status)
    {
        var scripted = false;
        _caller.OnGet = path =>
        {
            if (!(which switch { "who" => path == "WhoAmI()", "the family" => AsksRightsOn(path, Family), _ => ReadsTheChosen(path) }))
                return null;
            scripted = true;
            return status switch
            {
                -1 => throw new TimeoutException("down"),
                200 => DataverseUserResponse.Ok(200, null),
                _ => DataverseUserResponse.Fail(status, DataverseUserClientErrorCodes.ServiceError, "Scripted."),
            };
        };

        Problem(await Choose(Chosen), StatusCodes.Status503ServiceUnavailable, RecordCreationRefusal.UpstreamCode);

        scripted.Should().BeTrue();
        _caller.Reads.Should().NotContain(ApplicationReadsTheChosenRight);
        NothingWritten();
    }

    // ── The write itself ───────────────────────────────────────────────────────────────────────────────────────────

    /// <summary>The family changed after its version was read, also when the right left it right after it was checked: the write is a conflict.</summary>
    [Fact]
    public async Task FirstFiling_OfAFamilyThatChangedSinceItWasRead_IsAConflict_AndNothingIsWritten()
    {
        _caller.PatchStatus = StatusCodes.Status412PreconditionFailed;
        _caller.OnPatch = () => _caller.Rows[FamilyRow(Family)]["versionnumber"] = ChosenFamilyVersion + 1;

        Problem(await Choose(Chosen), StatusCodes.Status409Conflict, "ip_change_conflict");

        NothingWritten();
    }

    /// <summary>The person's own write: what Dataverse asks for more, AppendTo on the right, is its to refuse.</summary>
    [Fact]
    public async Task FirstFiling_ThatDataverseRefusesToThePerson_Is403_AndIsNotWrittenByTheApplication()
    {
        _caller.PatchStatus = StatusCodes.Status403Forbidden;

        (await Choose(Chosen)).Should().BeOfType<ProblemHttpResult>().Which.StatusCode.Should().Be(StatusCodes.Status403Forbidden);

        NothingWritten();
    }

    [Fact]
    public async Task FirstFiling_WithoutAnAnswerToItsWrite_IsNotConfirmed()
    {
        _caller.PatchAnswer = DataverseUserResponse.Fail(503, DataverseUserClientErrorCodes.ServiceError, "Scripted.");

        Problem(await Choose(Chosen), StatusCodes.Status503ServiceUnavailable, IpErrorCodes.SaveNotConfirmed).ProblemDetails.Detail.Should().Be(OutcomeUnknown);
    }

    private static DataverseUserResponse RightsHeld(string held) => DataverseUserResponse.Ok(200, JsonSerializer.SerializeToElement(new { AccessRights = held }));
}
