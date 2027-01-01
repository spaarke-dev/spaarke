using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Services.Ip.Engine;
using Sprk.Bff.Api.Services.RecordCreation;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Ip;

/// <summary>
/// spaarke-ip-module-r1: a key-field change that gives the right another filing date is one write of the application, in a closed set of columns, after the
/// questions Dataverse would ask of the person; a right missing or a question without an answer writes nothing. Where a validation gets another European patent, its
/// creating Action takes the new filing date in the same transaction.
/// </summary>
public partial class IpKeyFieldChangeTests
{
    private const string NoPermissionText = "You do not have permission to make this change, so nothing was changed.";

    // ── One write of the application ───────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task ApplicationWrite_HasTheChangedFields_TheDerivedOnes_TheDate_AndThePerson()
    {
        PhaseWorld(onPhase: true, PctOne, "2023-06-01");

        (await Change(Body(Parent(PctTwo), Type(PhaseType), ("sprk_applicationnumber", "EP 23 123 456.7")))).Should().BeOfType<NoContent>();

        var right = WrittenByTheApplication();
        right.Attributes.Keys.Should().BeEquivalentTo(
            ["sprk_parentrightid", "sprk_applicationnumber", .. IpIdentity.DerivedColumns, "sprk_filingdate", IpKeyChangePerson.Column],
            "the filing type stays, so it is not written");
        right["sprk_parentrightid"].Should().Be(new EntityReference("sprk_ipright", PctTwo));
        right["sprk_applicationnumber"].Should().Be("EP 23 123 456.7");
        right[IpIdentity.IdentityNumberColumn].Should().Be("EP231234567");
        right[IpIdentity.DiscriminatorColumn].Should().Be("UP");
        right["sprk_filingdate"].Should().Be(new DateTime(2023, 7, 1));
        _jobs.Single().Change.PersonId.Should().Be(Caller);
    }

    [Theory]
    [InlineData(100000001)]
    [InlineData(null)]
    public async Task ApplicationWrite_WithThePriorityClaim_CarriesItAsAChoice_AndNamesThePerson(int? option)
    {
        PhaseWorld(onPhase: true, PctOne, "2023-06-01");
        StoredRightRow["sprk_priorityclaim"] = 100000000;

        (await Change(Body(Parent(PctTwo), ("sprk_priorityclaim", option)))).Should().BeOfType<NoContent>();

        var right = WrittenByTheApplication();
        right.Attributes.Keys.Should().Contain(["sprk_priorityclaim", IpKeyChangePerson.Column]);
        right.GetAttributeValue<OptionSetValue>("sprk_priorityclaim")?.Value.Should().Be(option);
        if (option is null)
            right["sprk_priorityclaim"].Should().BeNull();
    }

    [Fact]
    public async Task ApplicationWrite_WhenTheRightChangedInBetween_Is409_AndIsNotSentAgain()
    {
        PhaseWorld(onPhase: true, PctOne, "2023-06-01");
        var sent = 0;
        _caller.OnPatch = () =>
        {
            sent++;
            StoredRightRow["versionnumber"] = Version + 1;
        };

        Problem(await Change(Body(Parent(PctTwo))), StatusCodes.Status409Conflict, IpErrorCodes.ChangeConflict);

        sent.Should().Be(1);
        NothingSaved();
    }

    [Fact]
    public void ApplicationWrite_AColumnOutsideTheClosedSet_OrAValueOfAnotherKind_HasNoRow()
    {
        Entity? Row(string column, object value) => IpKeyFieldChange.RowForApplication(RightId, Version, new Dictionary<string, object> { ["sprk_filingdate"] = DBNull.Value, [column] = value });

        foreach (var column in new[] { "sprk_stageid", "sprk_lifecycle", "sprk_nationalphaseentrydate", "ownerid", "sprk_name" })
            Row(column, "x").Should().BeNull($"{column} is not the application's to write here");
        Row("sprk_parentrightid", "x").Should().BeNull();
        Row("sprk_iptype", "x").Should().BeNull();

        var row = Row("sprk_parentrightid", PctTwo)!;
        row["sprk_parentrightid"].Should().Be(new EntityReference("sprk_ipright", PctTwo));
        row["sprk_filingdate"].Should().BeNull();
        row.RowVersion.Should().Be(Version.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    // ── What the person needs for it ────────────────────────────────────────────────────────────────────────────────────

    private static bool AsksRightsOn(string path, Guid id) =>
        path.Contains("RetrievePrincipalAccess", StringComparison.Ordinal) && path.Contains(id.ToString("D"), StringComparison.OrdinalIgnoreCase);

    [Theory]
    [InlineData("AppendAccess, WriteAccess, AppendToAccess")]
    [InlineData("ReadAccess, AppendAccess, AppendToAccess")]
    [InlineData("ReadAccess, WriteAccess, AppendToAccess")]
    public async Task ApplicationWrite_WithoutReadWriteOrAppendOnTheRight_IsDenied_AndNothingIsWritten(string held)
    {
        PhaseWorld(onPhase: true, PctOne, "2023-06-01");
        var asked = 0;
        // The first question is the earlier one of every key-field change; this is the one before the application's write.
        _caller.OnGet = path => AsksRightsOn(path, RightId) && ++asked == 2
            ? DataverseUserResponse.Ok(200, System.Text.Json.JsonSerializer.SerializeToElement(new { AccessRights = held }))
            : null;

        Denied(await Change(Body(Parent(PctTwo))));
        asked.Should().Be(2);
    }

    [Theory]
    [InlineData("parent")]
    [InlineData("type")]
    public async Task ApplicationWrite_WithoutAppendToOnANewTarget_IsDenied_AndNothingIsWritten(string which)
    {
        PhaseWorld(onPhase: which == "parent", PctOne, "2023-05-01");
        _caller.NoAppendTo.Add(which == "parent" ? PctTwo : PhaseType);

        Denied(await Change(which == "parent" ? Body(Parent(PctTwo)) : Body(Type(PhaseType))));
    }

    [Fact]
    public async Task ApplicationWrite_WithAnotherSecuredColumn_IsDenied_AndNothingIsWritten()
    {
        foreach (var column in new[] { IpIdentity.DiscriminatorColumn, IpIdentity.IdentityNumberColumn })
        {
            PhaseWorld(onPhase: true, PctOne, "2023-06-01");
            _caller.Secured.Clear();
            _caller.Secured.UnionWith(["sprk_filingdate", "sprk_filingtypeid", "sprk_parentrightid", column]);

            Denied(await Change(Body(Parent(PctTwo))));
        }
    }

    [Fact]
    public async Task ApplicationWrite_WithTheColumnsThisRouteDecidesSecured_IsSaved()
    {
        PhaseWorld(onPhase: true, PctOne, "2023-06-01");
        _caller.Secured.UnionWith(["sprk_filingdate", "sprk_nationalphaseentrydate", "sprk_filingtypeid", "sprk_parentrightid", IpKeyChangePerson.Column]);

        (await Change(Body(Parent(PctTwo)))).Should().BeOfType<NoContent>();

        WrittenFilingDate().Should().Be("2023-07-01");
        ScriptedCaller.ColumnsAsked(_caller.Reads.Should().ContainSingle(r => r.Contains(")/Attributes?", StringComparison.Ordinal)).Subject)
            .Should().BeEquivalentTo(IpIdentity.DerivedColumns);
    }

    /// <summary>A question without an answer is not a missing right: 503, and nothing is written.</summary>
    [Theory]
    [InlineData("the right", 503)]
    [InlineData("the right", 0)]
    [InlineData("the right", 401)]
    [InlineData("the right", 400)]
    [InlineData("the right", 204)]
    [InlineData("the parent", 500)]
    [InlineData("the parent", 429)]
    [InlineData("the parent", 401)]
    [InlineData("the parent", 400)]
    [InlineData("the parent", 204)]
    [InlineData("append to the parent", 401)]
    [InlineData("append to the parent", 400)]
    [InlineData("the earlier parent", 503)]
    [InlineData("the earlier parent", 0)]
    [InlineData("append to the parent", 503)]
    [InlineData("append to the parent", -1)]
    [InlineData("the columns", 503)]
    [InlineData("the columns", -1)]
    [InlineData("a column is not named", 200)]
    public async Task ApplicationWrite_AQuestionWithoutAnAnswer_Is503_AndNothingIsWritten(string which, int status)
    {
        PhaseWorld(onPhase: true, PctOne, "2023-06-01");
        var (asked, scripted) = (0, false);
        _caller.OnGet = path =>
        {
            scripted |= which switch
            {
                "the right" => AsksRightsOn(path, RightId) && ++asked == 2,
                "the parent" => path == $"{RightRow(PctTwo)}?$select=sprk_iprightid",
                "the earlier parent" => path == $"{RightRow(PctOne)}?$select=sprk_iprightid",
                "append to the parent" => AsksRightsOn(path, PctTwo),
                _ => path.Contains(")/Attributes?", StringComparison.Ordinal),
            };
            if (!scripted)
                return null;
            _caller.OnGet = null;
            return status switch
            {
                -1 => throw new TimeoutException("down"),
                204 => DataverseUserResponse.Ok(200, null),
                200 => DataverseUserResponse.Ok(200, System.Text.Json.JsonSerializer.SerializeToElement(
                    new { value = new[] { new { LogicalName = "sprk_parentrightid", IsSecured = false } } })),
                _ => DataverseUserResponse.Fail(status, DataverseUserClientErrorCodes.ServiceError, "Scripted."),
            };
        };

        var problem = Problem(await Change(Body(Parent(PctTwo))), StatusCodes.Status503ServiceUnavailable, RecordCreationRefusal.UpstreamCode);

        scripted.Should().BeTrue();
        problem.ProblemDetails.Detail.Should().Contain("nothing was changed");
        NothingSaved();
    }

    /// <summary>The rights on a record of a table that has none on its records are refused with a 400: the privilege on the table is the answer then, also a "no". On any other
    /// table that 400 is no answer.</summary>
    [Theory]
    [InlineData("OrganizationOwned", true)]
    [InlineData("OrganizationOwned", false)]
    [InlineData("UserOwned", false)]
    public async Task ApplicationWrite_ATableWithoutRightsOnItsRecords_IsAnsweredByItsPrivilege(string ownership, bool held)
    {
        PhaseWorld(onPhase: false, parent: PctOne, filingDate: "2023-06-01");
        const string privilege = "prvAppendTosprk_ipfilingtype_ref";
        static DataverseUserResponse Ok(object body) => DataverseUserResponse.Ok(200, System.Text.Json.JsonSerializer.SerializeToElement(body));
        _caller.OnGet = path =>
        {
            if (AsksRightsOn(path, PhaseType))
                return DataverseUserResponse.Fail(400, DataverseUserClientErrorCodes.BadRequest, "Scripted.");
            if (path.StartsWith("EntityDefinitions(LogicalName='sprk_ipfilingtype_ref')?", StringComparison.Ordinal))
                return Ok(new { EntitySetName = "sprk_ipfilingtype_refs", OwnershipType = ownership, PrimaryIdAttribute = "sprk_ipfilingtype_refid", Privileges = new[] { new { PrivilegeType = "AppendTo", Name = privilege } } });
            return path.Contains("RetrieveUserSetOfPrivilegesByNames", StringComparison.Ordinal)
                ? Ok(new { RolePrivileges = held ? new[] { new { Depth = "Global", BusinessUnitId = Guid.NewGuid(), PrivilegeName = privilege } } : [] })
                : null;
        };

        var result = await Change(Body(Type(PhaseType)));

        if (held)
        {
            result.Should().BeOfType<NoContent>();
            return;
        }

        if (ownership == "UserOwned")
            Problem(result, StatusCodes.Status503ServiceUnavailable, RecordCreationRefusal.UpstreamCode);
        else
            Denied(result);
        NothingSaved();
    }

    private const string FilingTypePrivilege = "prvAppendTosprk_ipfilingtype_ref";

    /// <summary>Each question about the person in a change of the filing type, whose table is organization-owned, and of the parent, with the shape its answer must have.</summary>
    private static IReadOnlyDictionary<string, (Func<string, bool> Is, string Answer)> QuestionsAboutThePerson => new Dictionary<string, (Func<string, bool>, string)>
    {
        ["who"] = (path => path == "WhoAmI()", $$"""{"UserId":"{{Caller:D}}"}"""),
        ["the rights"] = (path => AsksRightsOn(path, RightId), """{"AccessRights":"ReadAccess, WriteAccess, AppendAccess"}"""),
        ["the filing type"] = (path => path == $"sprk_ipfilingtype_refs({PhaseType:D})?$select=sprk_ipfilingtype_refid", $$"""{"sprk_ipfilingtype_refid":"{{PhaseType:D}}"}"""),
        ["the parent"] = (path => path == $"{RightRow(PctTwo)}?$select=sprk_iprightid", $$"""{"sprk_iprightid":"{{PctTwo:D}}"}"""),
        ["the earlier parent"] = (path => path == $"{RightRow(PctOne)}?$select=sprk_iprightid", $$"""{"sprk_iprightid":"{{PctOne:D}}"}"""),
        ["the table"] = (path => path == "EntityDefinitions(LogicalName='sprk_ipfilingtype_ref')?$select=LogicalName,OwnershipType,PrimaryIdAttribute,Privileges",
            $$"""{"OwnershipType":"OrganizationOwned","PrimaryIdAttribute":"sprk_ipfilingtype_refid","Privileges":[{"PrivilegeType":"AppendTo","Name":"{{FilingTypePrivilege}}"}]}"""),
        ["the privilege"] = (path => path.Contains("RetrieveUserSetOfPrivilegesByNames", StringComparison.Ordinal),
            $$"""{"RolePrivileges":[{"Depth":"Global","PrivilegeName":"{{FilingTypePrivilege}}"}]}"""),
        ["the columns"] = (path => path.Contains(")/Attributes?", StringComparison.Ordinal), """{"value":[]}"""),
    };

    /// <summary>Changes the filing type and the parent, each question answered in the shape it must have but <paramref name="which"/>, which gets <paramref name="body"/>.</summary>
    private async Task<(IResult Result, HashSet<string> Asked)> ChangeWithAnswers(string? which, string? body)
    {
        PhaseWorld(onPhase: false, parent: PctOne, filingDate: "2023-06-01");
        var asked = new HashSet<string>();
        _caller.OnGet = path =>
        {
            if (AsksRightsOn(path, PhaseType))
                return DataverseUserResponse.Fail(400, DataverseUserClientErrorCodes.BadRequest, "Scripted.");
            var (name, question) = QuestionsAboutThePerson.FirstOrDefault(q => q.Value.Is(path));
            if (name is null)
                return null;
            asked.Add(name);
            if (name == "the columns" && which != name)
                return null; // the script names each column asked
            return DataverseUserResponse.Ok(200, System.Text.Json.JsonDocument.Parse(name == which ? body! : question.Answer).RootElement.Clone());
        };

        return (await Change(Body(Type(PhaseType), Parent(PctTwo))), asked);
    }

    [Fact]
    public async Task ApplicationWrite_EachQuestionAnsweredWithWhatItAskedFor_IsSaved()
    {
        var (result, asked) = await ChangeWithAnswers(null, null);

        result.Should().BeOfType<NoContent>();
        asked.Should().BeEquivalentTo(QuestionsAboutThePerson.Keys);
    }

    /// <summary>A success is an answer only with the content that was asked for: else 503, and nothing is written.</summary>
    [Theory]
    [InlineData("who", "{}")]
    [InlineData("who", """{"UserId":"x"}""")]
    [InlineData("the rights", "{}")]
    [InlineData("the filing type", "{}")]
    [InlineData("the parent", "{}")]
    [InlineData("the parent", """{"sprk_iprightid":null}""")]
    [InlineData("the earlier parent", "{}")]
    [InlineData("the table", "{}")]
    [InlineData("the table", """{"OwnershipType":null}""")]
    [InlineData("the privilege", "{}")]
    [InlineData("the privilege", """{"RolePrivileges":[{}]}""")]
    [InlineData("the columns", "{}")]
    public async Task ApplicationWrite_ASuccessNeedsWhatWasAskedFor_Else503_AndNothingIsWritten(string which, string body)
    {
        var (result, asked) = await ChangeWithAnswers(which, body);

        Problem(result, StatusCodes.Status503ServiceUnavailable, RecordCreationRefusal.UpstreamCode);
        asked.Should().Contain(which);
        NothingSaved();
    }

    /// <summary>After rights without AppendTo the definition of the table is asked: a "no" needs a definition that says how the table is owned, with the
    /// privileges it was asked for.</summary>
    [Theory]
    [InlineData("{}", false)]
    [InlineData("""{"OwnershipType":null}""", false)]
    [InlineData("""{"OwnershipType":"UserOwned"}""", false)]
    [InlineData("""{"OwnershipType":"UserOwned","Privileges":[]}""", true)]
    public async Task ApplicationWrite_WithoutAppendTo_IsDeniedOnlyWhenTheTableSaysHowItIsOwned(string definition, bool denied)
    {
        PhaseWorld(onPhase: true, PctOne, "2023-06-01");
        _caller.NoAppendTo.Add(PctTwo);
        var asked = 0;
        _caller.OnGet = path =>
        {
            if (path != "EntityDefinitions(LogicalName='sprk_ipright')?$select=LogicalName,OwnershipType,PrimaryIdAttribute,Privileges")
                return null;
            asked++;
            return DataverseUserResponse.Ok(200, System.Text.Json.JsonDocument.Parse(definition).RootElement.Clone());
        };

        var result = await Change(Body(Parent(PctTwo)));

        asked.Should().Be(1);
        if (denied)
            Denied(result);
        else
            Problem(result, StatusCodes.Status503ServiceUnavailable, RecordCreationRefusal.UpstreamCode);
        NothingSaved();
    }

    /// <summary>A parent that is cleared needs Write and Append on the right, and Read of that parent: no right to append to it.</summary>
    [Fact]
    public async Task ApplicationWrite_AClearedParent_AsksOnlyToReadIt()
    {
        PhaseWorld(onPhase: true, PctOne, "2023-06-01");
        _caller.NoAppendTo.Add(PctOne);

        (await Change(Body(Parent(null), Filed("2024-01-01")))).Should().BeOfType<NoContent>();

        WrittenByTheApplication()["sprk_parentrightid"].Should().BeNull();
        _caller.Reads.Should().NotContain(r => AsksRightsOn(r, PctOne));
    }

    /// <summary>Another parent or filing type without another date is the application's write too, after the same questions, and names no date.</summary>
    [Theory]
    [InlineData("parent")]
    [InlineData("type")]
    public async Task ApplicationWrite_OfAnotherParentOrFilingTypeAlone_IsTheSameWrite_AndNamesNoDate(string which)
    {
        PhaseWorld(onPhase: which == "parent", PctOne, "2023-06-01");
        _caller.Secured.UnionWith(["sprk_filingtypeid", "sprk_parentrightid"]);
        _caller.Rows[RightRow(PctTwo)]["sprk_filingdate"] = "2023-06-01";

        (await Change(which == "parent" ? Body(Parent(PctTwo)) : Body(Type(PhaseType)))).Should().BeOfType<NoContent>();

        WrittenByTheApplication().Attributes.Keys.Should().BeEquivalentTo(
            [which == "parent" ? "sprk_parentrightid" : "sprk_filingtypeid", .. IpIdentity.DerivedColumns, IpKeyChangePerson.Column]);
        _transactions.Single().Select(r => r.GetType()).Should().Equal(typeof(UpdateRequest), typeof(CreateRequest));
        _jobs.Single().Change.Should().BeEquivalentTo(new IpFactsChange(RightId, [which == "parent" ? IpFactsChangeKind.Parent : IpFactsChangeKind.FilingType], Caller));
        _caller.Reads.Count(r => AsksRightsOn(r, RightId)).Should().Be(2, "the earlier question of every key-field change, and the one before the application's write");
        _caller.Reads.Should().ContainSingle(r => r.Contains(")/Attributes?", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("parent")]
    [InlineData("type")]
    public async Task ApplicationWrite_OfAnotherParentOrFilingTypeAlone_WithoutAppendToOnIt_IsDenied_AndNothingIsWritten(string which)
    {
        PhaseWorld(onPhase: which == "parent", PctOne, "2023-06-01");
        _caller.Rows[RightRow(PctTwo)]["sprk_filingdate"] = "2023-06-01";
        _caller.NoAppendTo.Add(which == "parent" ? PctTwo : PhaseType);

        Denied(await Change(which == "parent" ? Body(Parent(PctTwo)) : Body(Type(PhaseType))));
    }

    /// <summary>What became of the application's write of another filing type alone, in every outcome it can have.</summary>
    [Theory]
    [InlineData("the right changed", StatusCodes.Status409Conflict, IpErrorCodes.ChangeConflict)]
    [InlineData("the number is taken", StatusCodes.Status409Conflict, IpErrorCodes.IdentityDuplicate)]
    [InlineData("refused", StatusCodes.Status500InternalServerError, IpErrorCodes.CheckFailed)]
    [InlineData("no answer", StatusCodes.Status503ServiceUnavailable, IpErrorCodes.SaveNotConfirmed)]
    public async Task ApplicationWrite_OfAnotherFilingTypeAlone_ThatFails_HasTheAnswerOfItsOutcome(string what, int status, string code)
    {
        PhaseWorld(onPhase: false, PctOne, "2023-06-01");
        _caller.OnPatch = what switch
        {
            "the right changed" => () => StoredRightRow["versionnumber"] = Version + 1,
            "the number is taken" => () => throw new Spaarke.Dataverse.DataverseTransactionException("scripted", 0, false,
                new System.ServiceModel.FaultException<OrganizationServiceFault>(new OrganizationServiceFault { ErrorCode = unchecked((int)0x80060892) }, "scripted")),
            "refused" => () => throw new Spaarke.Dataverse.DataverseTransactionException("scripted", 0, false, null),
            _ => () => throw new Spaarke.Dataverse.DataverseTransactionException("scripted", null, true, new TimeoutException()),
        };

        Problem(await Change(Body(Type(PhaseType))), status, code);
        NothingSaved();
    }

    /// <summary>A change that touches neither the parent, the filing type nor the filing date is the person's own write, and asks none of this.</summary>
    [Fact]
    public async Task ApplicationWrite_NotForAChangeOfOtherFields()
    {
        PhaseWorld(onPhase: true, PctOne, "2023-06-01");
        _caller.Secured.UnionWith(["sprk_filingtypeid", "sprk_parentrightid"]);

        (await Change(Body(("sprk_applicationnumber", "EP 23 123 456.7"), Parent(PctOne), Type(PhaseType)))).Should().BeOfType<NoContent>();

        _transactions.Should().BeEmpty();
        _jobs.Stored.Should().BeEmpty();
        _caller.Reads.Should().NotContain(r => r.Contains(")/Attributes?", StringComparison.Ordinal));
        var (_, json, version) = _caller.Patches.Should().ContainSingle().Subject;
        version.Should().Be(Version);
        json.Should().Contain("sprk_applicationnumber").And.NotContain(IpKeyChangePerson.Column).And.NotContainEquivalentOf("sprk_parentrightid").And.NotContainEquivalentOf("sprk_filingtypeid");
    }

    // ── A value Dataverse does not accept ───────────────────────────────────────────────────────────────────────────────

    private const int PicklistValueOutOfRange = unchecked((int)0x8004431A);
    private const long UnknownOption = 100000099;

    /// <summary>The application's transaction fails as Dataverse's client reports it: at the request <paramref name="at"/> picks, or naming none.</summary>
    private List<IReadOnlyList<OrganizationRequest>> RefuseTheWrite(int code, Func<IReadOnlyList<OrganizationRequest>, int?> at)
    {
        var sent = new List<IReadOnlyList<OrganizationRequest>>();
        _appOnly.Setup(e => e.ExecuteTransactionAsync(It.IsAny<IReadOnlyList<OrganizationRequest>>(), It.IsAny<CancellationToken>()))
            .Returns((IReadOnlyList<OrganizationRequest> requests, CancellationToken _) =>
            {
                sent.Add(requests);
                var fault = at(requests) is { } index
                    ? new ExecuteTransactionFault { ErrorCode = code, FaultedRequestIndex = index }
                    : new OrganizationServiceFault { ErrorCode = code };
                return Task.FromException(Spaarke.Dataverse.DataverseServiceClientImpl.MapTransactionFailure(
                    requests, new System.ServiceModel.FaultException<OrganizationServiceFault>(fault, "scripted")));
            });
        return sent;
    }

    private static int IndexOf(IReadOnlyList<OrganizationRequest> requests, Func<OrganizationRequest, bool> which) =>
        requests.ToList().FindIndex(r => which(r));

    private static int? TheRightsRow(IReadOnlyList<OrganizationRequest> requests) =>
        IndexOf(requests, r => r is UpdateRequest u && u.Target.Id == RightId);

    /// <summary>The answer the person's own write gives for a value Dataverse does not accept, its code included. The log names Dataverse's code and never the value.</summary>
    [Theory]
    [InlineData("parent", "sprk_entitysize", 0x8004431Au)]
    [InlineData("type", "sprk_entitysize", 0x8004431Au)]
    [InlineData("parent", "sprk_register", 0x80044331u)]
    [InlineData("parent", "sprk_register", 0x80073001u)]
    [InlineData("parent", "sprk_register", 0x80040278u)]
    public async Task ApplicationWrite_AValueOfTheRightThatIsNotAccepted_Is400_AsThePersonsOwnWrite(string with, string column, uint code)
    {
        PhaseWorld(onPhase: with == "parent", PctOne, "2023-06-01");
        const string tooLong = "REGISTER-VALUE-THAT-DATAVERSE-FINDS-TOO-LONG";
        object value = column == "sprk_register" ? tooLong : UnknownOption;
        var sent = RefuseTheWrite(unchecked((int)code), TheRightsRow);

        var result = await Move(Body(with == "parent" ? Parent(PctTwo) : Type(PhaseType), (column, value)), AnyParentMove());

        Problem(result, StatusCodes.Status400BadRequest, DataverseUserClientErrorCodes.BadRequest).ProblemDetails.Detail
            .Should().Be("Dataverse refused the change as written, so nothing was changed.");
        sent.Should().ContainSingle().Which.OfType<UpdateRequest>().Single(u => u.Target.Id == RightId).Target.Attributes.Keys.Should().Contain(column);
        NothingSaved();
        _moveLog.Messages.Should().Contain(m => m.Contains($"0x{code:X8}", StringComparison.Ordinal));
        _moveLog.Messages.Should().NotContain(m => m.Contains(tooLong, StringComparison.Ordinal) || m.Contains($"{UnknownOption}", StringComparison.Ordinal));
    }

    /// <summary>A family is changed on its own, so no option goes with it: the same refusal of the right's row, inside the reparent.</summary>
    [Fact]
    public async Task ApplicationWrite_OfAnotherFamily_WhoseRightsRowIsNotAccepted_Is400()
    {
        var sent = RefuseTheWrite(PicklistValueOutOfRange, TheRightsRow);

        Problem(await Move(Body(("sprk_familyid", OtherFamily.ToString("D"))), AnyParentMove()), StatusCodes.Status400BadRequest, DataverseUserClientErrorCodes.BadRequest);

        sent.Should().ContainSingle();
        NothingSaved();
    }

    [Theory]
    [InlineData("another code", StatusCodes.Status500InternalServerError, IpErrorCodes.CheckFailed)]
    [InlineData("the change request row", StatusCodes.Status500InternalServerError, IpErrorCodes.CheckFailed)]
    [InlineData("the Action", StatusCodes.Status500InternalServerError, IpErrorCodes.CheckFailed)]
    [InlineData("the family the right leaves", StatusCodes.Status500InternalServerError, IpErrorCodes.CheckFailed)]
    [InlineData("a fault that names no request", StatusCodes.Status503ServiceUnavailable, IpErrorCodes.SaveNotConfirmed)]
    public async Task ApplicationWrite_AnyOtherRefusal_IsNotAnsweredAsAValueNotAccepted(string what, int status, string code)
    {
        var body = Body(Parent(PctTwo));
        if (what == "the Action")
            ValidationWithItsAction();
        else if (what == "the family the right leaves")
            body = Body(("sprk_familyid", OtherFamily.ToString("D")));
        else
            PhaseWorld(onPhase: true, PctOne, "2023-06-01");
        int? named = -1;
        var sent = RefuseTheWrite(what == "another code" ? unchecked((int)0x80040265) : PicklistValueOutOfRange, requests => what switch
        {
            "another code" => named = TheRightsRow(requests),
            "the change request row" => named = IndexOf(requests, r => r is CreateRequest),
            "the Action" => named = IndexOf(requests, r => r is UpdateRequest u && u.Target.LogicalName == "sprk_event"),
            "the family the right leaves" => named = IndexOf(requests, r => r is UpdateRequest u && u.Target.LogicalName == "sprk_ipfamily"),
            _ => null,
        });

        Problem(await Move(body, AnyParentMove()), status, code);

        sent.Should().ContainSingle();
        if (what != "a fault that names no request")
            named.Should().BeGreaterThanOrEqualTo(0, "the refusal names a request the transaction holds");
        NothingSaved();
    }

    private void Denied(IResult result)
    {
        Problem(result, StatusCodes.Status403Forbidden, RecordCreationRefusal.DeniedCode).ProblemDetails.Detail.Should().Be(NoPermissionText);
        NothingSaved();
    }

    // ── The creating Action of a validation that gets another European patent ───────────────────────────────────────────

    /// <summary>A validation under the first European patent with its creating Action, which runs from the date the right holds.</summary>
    private Entity ValidationWithItsAction(DateTime? runsFrom = null, long? version = 5)
    {
        PartWorld(isPart: true, PctOne, "2023-06-01", active: true);
        var action = new Entity("sprk_event", IpCreatingActionWriter.ActionIdOf(RightId, IpCreatingTrigger.Created, FilingActionCode))
        {
            ["createdby"] = new EntityReference("systemuser", Application),
            ["sprk_regardingipright"] = new EntityReference("sprk_ipright", RightId),
            ["sprk_eventtypecode"] = FilingActionCode,
            ["sprk_basedate"] = runsFrom ?? new DateTime(2023, 6, 1),
        };
        if (version is { } v)
            action["versionnumber"] = v;
        ActionRows(action);
        return action;
    }

    private Entity[] _actionRows = [];

    private void ActionRows(params Entity[] rows)
    {
        _actionRows = rows;
        _appOnly.Setup(e => e.RetrieveMultipleAsync(It.Is<QueryExpression>(q => q.EntityName == "sprk_event"), It.IsAny<CancellationToken>()))
            .ReturnsAsync((QueryExpression query, CancellationToken _) =>
            {
                var asked = IpCreatingActionRaiseTests.EventIdsAsked(query).ToList();
                return new EntityCollection([.. rows.Where(row => asked.Contains(row.Id))]);
            });
    }

    [Fact]
    public async Task ActionTakenAlong_TheRight_TheAction_AndTheRow_AreOneTransaction()
    {
        var action = ValidationWithItsAction();

        (await Change(Body(Parent(PctTwo)))).Should().BeOfType<NoContent>();

        WrittenByTheApplication().Attributes.Should().BeEquivalentTo(new Dictionary<string, object>
        {
            ["sprk_parentrightid"] = new EntityReference("sprk_ipright", PctTwo),
            ["sprk_filingdate"] = new DateTime(2023, 7, 1),
            [IpKeyChangePerson.Column] = new EntityReference("systemuser", Caller),
        }, "the parent, the date and the person: nothing else");
        var requests = _transactions.Single();
        requests.Should().HaveCount(3);
        var moved = requests[1].Should().BeOfType<UpdateRequest>().Subject.Target;
        (moved.LogicalName, moved.Id, moved.RowVersion).Should().Be(("sprk_event", action.Id, "5"));
        moved.Attributes.Should().BeEquivalentTo(new Dictionary<string, object> { ["sprk_basedate"] = new DateTime(2023, 7, 1) });
        requests[2].Should().BeOfType<CreateRequest>().Which.Target.LogicalName.Should().Be("sprk_processingjob");
        _jobs.Single().Change.Should().BeEquivalentTo(new IpFactsChange(RightId, [IpFactsChangeKind.Parent, IpFactsChangeKind.FilingDate], Caller, new DateOnly(2023, 6, 1)));
    }

    /// <summary>An Action that was created between the read of the right's Actions and the write runs from the replaced date: the saved answer says so, and it is
    /// not moved.</summary>
    [Theory]
    [InlineData("the replaced date", "ip_filing_type.action_other_date")]
    [InlineData("a fault", "ip_filing_type.action_other_date")]
    [InlineData("another date", null)]
    [InlineData("none", null)]
    [InlineData("a first date", null)]
    public async Task AnActionCreatedInBetween_FromTheReplacedDate_IsSpokenOf_AndStaysAsItIs(string what, string? code)
    {
        var action = ValidationWithItsAction(what == "another date" ? new DateTime(2020, 1, 1) : null);
        if (what == "a first date")
            StoredRightRow["sprk_filingdate"] = null;
        ActionRows();
        _caller.OnPatch = () =>
        {
            if (what != "none")
                ActionRows(action);
            if (what == "a fault")
                _appOnly.Setup(e => e.RetrieveMultipleAsync(It.Is<QueryExpression>(q => q.EntityName == "sprk_event"), It.IsAny<CancellationToken>()))
                    .ThrowsAsync(new TimeoutException("down"));
        };
        var runsFrom = action["sprk_basedate"];

        var result = await Change(Body(Parent(PctTwo)));

        if (code is null)
            result.Should().BeOfType<NoContent>();
        else
            Says(result, (code, OtherDate));
        WrittenFilingDate().Should().Be("2023-07-01");
        action["sprk_basedate"].Should().Be(runsFrom);
        _transactions.Should().ContainSingle();
    }

    /// <summary>The same for an Action of the filing type the right had.</summary>
    [Fact]
    public async Task AnActionOfTheEarlierFilingType_CreatedInBetween_IsSpokenOf_AndStaysAsItIs()
    {
        var action = ValidationWithItsAction();
        ActionRows();
        _caller.OnPatch = () => ActionRows(action);
        _caller.Rows[TypeRow(FilingType)]["sprk_creatingactioncode"] = "NONE";

        Says(await Change(Body(Type(FilingType), Filed("2025-02-01"))), ("ip_filing_type.action_left", LeftNoneNeeded));

        action["sprk_basedate"].Should().Be(new DateTime(2023, 6, 1));
        _transactions.Should().ContainSingle();
    }

    [Theory]
    [InlineData("two Actions")]
    [InlineData("another code's Action beside it")]
    [InlineData("runs from another date")]
    [InlineData("someone else's")]
    [InlineData("without a version")]
    [InlineData("the filing type changes too")]
    [InlineData("the number changes too")]
    public async Task ActionTakenAlong_OnlyWhereTheOneActionIsAsItShouldBe_AndTheParentAloneChanges(string what)
    {
        var action = ValidationWithItsAction(what == "runs from another date" ? new DateTime(2023, 6, 2) : null, what == "without a version" ? null : 5);
        var body = Body(Parent(PctTwo));
        switch (what)
        {
            case "two Actions":
            case "another code's Action beside it":
                var code = what == "two Actions" ? FilingActionCode : EntryActionCode;
                var second = new Entity("sprk_event", IpCreatingActionWriter.ActionIdOf(RightId, IpCreatingTrigger.Confirmed, code));
                foreach (var (column, value) in action.Attributes)
                    second[column] = value;
                second["sprk_eventtypecode"] = code;
                ActionRows(action, second);
                break;
            case "someone else's":
                action["createdby"] = new EntityReference("systemuser", Caller);
                break;
            case "the filing type changes too":
                _caller.Rows[TypeRow(NumberTestFilingType)] = new Dictionary<string, object?>(_caller.Rows[TypeRow(PhaseType)]);
                body = Body(Parent(PctTwo), Type(NumberTestFilingType));
                break;
            case "the number changes too":
                body = Body(Parent(PctTwo), ("sprk_applicationnumber", "EP 23 123 456.7"));
                break;
        }

        var result = await Change(body);

        if (what == "without a version")
            Refused(result, IpErrorCodes.CheckFailed, StatusCodes.Status500InternalServerError);
        else
            Refused(result, "ip_filing_date_has_action").ProblemDetails.Detail.Should().Be(FromParentHasActionText);
        NothingSaved();
    }

    /// <summary>The right's or the Action's version is another one at the write, or the row can't be written: none of the three is.</summary>
    [Theory]
    [InlineData("the Action", StatusCodes.Status409Conflict, IpErrorCodes.ChangeConflict)]
    [InlineData("the right", StatusCodes.Status409Conflict, IpErrorCodes.ChangeConflict)]
    [InlineData("the row", StatusCodes.Status503ServiceUnavailable, IpErrorCodes.SaveNotConfirmed)] // a fault that names no request
    [InlineData("the row, by its number", StatusCodes.Status500InternalServerError, IpErrorCodes.CheckFailed)]
    [InlineData("the row, by its number in the SDK's fault", StatusCodes.Status500InternalServerError, IpErrorCodes.CheckFailed)]
    [InlineData("no answer", StatusCodes.Status503ServiceUnavailable, IpErrorCodes.SaveNotConfirmed)]
    [InlineData("no owner team", StatusCodes.Status503ServiceUnavailable, "ip_change_not_available")]
    [InlineData("the team can't be read", StatusCodes.Status500InternalServerError, IpErrorCodes.CheckFailed)]
    public async Task ActionTakenAlong_AFaultOfOne_StoresNone(string what, int status, string code)
    {
        var action = ValidationWithItsAction();
        switch (what)
        {
            case "the Action": _actionVersions[action.Id] = "6"; break;
            case "the right": _caller.OnPatch = () => StoredRightRow["versionnumber"] = Version + 1; break;
            case "the row": _caller.OnPatch = () => throw IpJobRows.Fault(unchecked((int)0x80040265)); break;
            case "the row, by its number": _caller.OnPatch = () => throw new Spaarke.Dataverse.DataverseTransactionException("scripted", 2, false, null); break;
            case "the row, by its number in the SDK's fault":
                _caller.OnPatch = () => throw new System.ServiceModel.FaultException<OrganizationServiceFault>(
                    new ExecuteTransactionFault { ErrorCode = unchecked((int)0x80040265), FaultedRequestIndex = 2 }, "scripted");
                break;
            case "no answer": _caller.OnPatch = () => throw new Spaarke.Dataverse.DataverseTransactionException("scripted", null, true, new TimeoutException()); break;
            case "no owner team": _jobs.Teams.Clear(); break;
            default: _jobs.TeamReadFault = new TimeoutException("down"); break;
        }

        Problem(await Change(Body(Parent(PctTwo))), status, code);
        NothingSaved();
    }

    [Fact]
    public async Task ActionTakenAlong_WithoutAppendToOnTheNewParent_NothingIsWritten()
    {
        ValidationWithItsAction();
        _caller.NoAppendTo.Add(PctTwo);

        Denied(await Change(Body(Parent(PctTwo))));
    }

    /// <summary>A European patent the person can't open and one that is not there get the same answer, which names no date.</summary>
    [Fact]
    public async Task ActionTakenAlong_ANewParentThePersonCantOpen_AndOneThatIsMissing_GetTheSameRefusal()
    {
        var answers = new List<string>();
        foreach (var denied in new[] { true, false })
        {
            ValidationWithItsAction();
            _caller.Denied.Remove(RightRow(PctTwo));
            _caller.Missing.Remove(RightRow(PctTwo));
            (denied ? _caller.Denied : _caller.Missing).Add(RightRow(PctTwo));

            var problem = (await Change(Body(Parent(PctTwo)))).Should().BeOfType<ProblemHttpResult>().Subject;
            answers.Add(System.Text.Json.JsonSerializer.Serialize(problem.ProblemDetails));
            NothingSaved();
        }

        answers.Distinct().Should().ContainSingle().Which.Should().NotContain("2023-");
    }

    /// <summary>A right with a date of its own changes it on the date route, with its Action.</summary>
    [Fact]
    public async Task ActionTakenAlong_NotForARightWithADateOfItsOwn()
    {
        ValidationWithItsAction();
        _caller.Rows[TypeRow(PhaseType)]["sprk_route"] = 659490000L;

        Refused(await Change(Body(Parent(PctTwo), Filed("2023-07-01"))), "ip_filing_date_has_action");
    }
}
