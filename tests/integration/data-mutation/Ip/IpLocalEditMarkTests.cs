using System.Data;
using System.Net;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Api;
using Sprk.Bff.Api.Api.FieldMappings;
using Sprk.Bff.Api.Infrastructure.Dataverse;
using Sprk.Bff.Api.Services.Ip;
using Sprk.Bff.Api.Tests.Api.FieldMappings;
using Xunit;
using CallerPatch = Sprk.Bff.Api.Services.Dataverse.InvoiceFamilyLockedWrite.CallerPatch;
using CallerPatchKind = Sprk.Bff.Api.Services.Dataverse.InvoiceFamilyLockedWrite.CallerPatchKind;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 035 (FR-13, FR-20): a right's list of local fields is the application's (<see cref="IpLocalFieldMarks"/>). A
/// person's edit adds its names before their own PATCH and has them checked after it; a confirmed push takes a name off only while its column
/// holds the value the push wrote. Every write is on the row version it was decided on. One scripted right serves the person and the
/// application, so the order of the writes and what the row holds are the real ones; the route itself is
/// <c>SecureChildOwnershipAiToolTests.IpEditMarks</c>, and the re-file core is <see cref="IpServerMarksTests"/>.
/// </summary>
public class IpLocalEditMarkTests
{
    private static readonly Guid RightId = Guid.Parse("a0350000-0000-4000-8000-0000000000aa");
    private const string Title = "sprk_title";
    private const string FamilysValue = "The family's";
    private const string PersonsValue = "The person's";

    // ── The order ──────────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task ANewName_IsOnTheListBeforeThePersonsPatch_AndThePatchIsUntouched()
    {
        var right = new ScriptedRight();

        var written = await Edit(right, [Title], right.PatchTitle(PersonsValue));

        written.Kind.Should().Be(CallerPatchKind.Written);
        right.Writes.Should().Equal("list=sprk_title", "patch");
        right.Values[Title].Should().Be(PersonsValue);
    }

    [Fact]
    public async Task ALookupAndTheNamesAlreadyOnTheList_AreKeptTogether()
    {
        var right = new ScriptedRight { List = "sprk_a" };

        await Edit(right, [Title, "sprk_applicantid"], right.PatchTitle(PersonsValue));

        right.List.Should().Be("sprk_a,sprk_applicantid,sprk_title");
    }

    [Fact]
    public async Task NoNewName_MeansNoApplicationWrite_AndThePersonIsNotAsked()
    {
        var right = new ScriptedRight { List = Title };

        await Edit(right, [Title], right.PatchTitle(PersonsValue));

        right.Writes.Should().Equal("patch");
        right.PersonReads.Should().BeEmpty("nothing new is marked, so nothing is asked");
    }

    // ── The person ─────────────────────────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("no write", nameof(IpLocalFieldMarks.Result.Denied))]
    [InlineData("row not theirs", nameof(IpLocalFieldMarks.Result.Denied))]
    [InlineData("disabled", nameof(IpLocalFieldMarks.Result.Denied))]
    [InlineData("read-only access mode", nameof(IpLocalFieldMarks.Result.Denied))]
    [InlineData("rights unanswered", nameof(IpLocalFieldMarks.Result.Unavailable))]
    [InlineData("state unanswered", nameof(IpLocalFieldMarks.Result.Unavailable))]
    [InlineData("identity unanswered", nameof(IpLocalFieldMarks.Result.Unavailable))]
    [InlineData("columns unanswered", nameof(IpLocalFieldMarks.Result.Unavailable))]
    [InlineData("list unreadable", nameof(IpLocalFieldMarks.Result.Unavailable))]
    [InlineData("no row version", nameof(IpLocalFieldMarks.Result.Unavailable))]
    [InlineData("right gone", nameof(IpLocalFieldMarks.Result.NotFound))]
    public async Task APersonWhoMayNotWrite_OrACheckWithoutAnAnswer_WritesNothing(string what, string expected)
    {
        var right = new ScriptedRight();
        switch (what)
        {
            case "no write": right.Rights = "ReadAccess,AppendAccess,AppendToAccess"; break;
            case "row not theirs": right.RightsStatus = 404; break;
            case "disabled": right.Disabled = true; break;
            case "read-only access mode": right.AccessMode = 2; break;
            case "rights unanswered": right.RightsStatus = 503; break;
            case "state unanswered": right.StateFault = new HttpRequestException("x"); break;
            case "identity unanswered": right.WhoAmIStatus = 500; break;
            case "columns unanswered": right.ColumnsStatus = 503; break;
            case "list unreadable": right.OnRead = _ => throw new HttpRequestException("x"); break;
            case "no row version": right.NoVersion = true; break;
            case "right gone": right.Gone = true; break;
        }

        var written = await Edit(right, [Title], right.PatchTitle(PersonsValue));

        right.Writes.Should().BeEmpty();
        written.Kind.Should().Be(CallerPatchKind.ClientFailure);
        written.ClientFailure!.ErrorCode.Should().Be(expected);
    }

    [Fact]
    public async Task WithoutAnApplicationWriter_TheEditIsRefused_NothingIsWritten()
    {
        var right = new ScriptedRight { List = Title };

        var written = await Edit(right, [Title], right.PatchTitle(PersonsValue), withApplication: false);

        written.ClientFailure!.ErrorCode.Should().Be(nameof(IpLocalFieldMarks.Result.Unavailable));
        right.Writes.Should().BeEmpty();
    }

    [Fact]
    public async Task ThePersonsOwnFailureOnWhoTheyAre_IsTheirAnswer()
    {
        var right = new ScriptedRight { WhoAmIStatus = 401 };

        var written = await Edit(right, [Title], right.PatchTitle(PersonsValue));

        written.ClientFailure!.StatusCode.Should().Be(401);
        right.Writes.Should().BeEmpty();
    }

    // ── What may enter the list ────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task ANameThatIsNoColumnOfTheRight_WritesNothingToTheList()
    {
        var right = new ScriptedRight();
        right.NotColumns.Add("sprk_nosuchcolumn");

        await Edit(right, ["sprk_nosuchcolumn"], right.Refuse(400));

        right.Writes.Should().BeEmpty();
        right.List.Should().BeNull();
    }

    [Fact]
    public async Task ANameThatIsNoColumn_BesideOneThatIs_LeavesOnlyTheColumn()
    {
        var right = new ScriptedRight();
        right.NotColumns.Add("sprk_nosuchcolumn");
        right.ReadOnlyColumns.Add("modifiedon");

        await Edit(right, ["sprk_nosuchcolumn", "modifiedon", "sprk_localfields", Title], right.PatchTitle(PersonsValue));

        right.List.Should().Be(Title);
    }

    [Fact]
    public async Task AListThatWouldNotFit_RefusesTheEdit_InsteadOfTruncatingTheList()
    {
        var full = string.Join(',', Enumerable.Range(0, 190).Select(i => $"sprk_field_number_{i:D4}"));
        var right = new ScriptedRight { List = full };

        var written = await Edit(right, ["sprk_extra_field_name_x"], right.PatchTitle(PersonsValue));

        written.ClientFailure!.ErrorCode.Should().Be(nameof(IpLocalFieldMarks.Result.TooLong));
        right.Writes.Should().BeEmpty();
        right.List.Should().Be(full);
    }

    // ── The row version ────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task ARowChangedInBetween_IsReadAgain_AndKeepsBothPeoplesNames()
    {
        var right = new ScriptedRight();
        right.BeforeListWrite = attempt =>
        {
            if (attempt == 1)
                right.SetList("sprk_other");
        };

        var written = await Edit(right, [Title], right.PatchTitle(PersonsValue));

        written.Kind.Should().Be(CallerPatchKind.Written);
        right.List.Should().Be("sprk_other,sprk_title");
    }

    [Fact]
    public async Task ARowThatKeepsChanging_IsTriedThreeTimes_ThenTheEditIsRefused_NothingWritten()
    {
        var right = new ScriptedRight();
        right.BeforeListWrite = _ => right.Version++;

        var written = await Edit(right, [Title], right.PatchTitle(PersonsValue));

        written.ClientFailure!.ErrorCode.Should().Be(nameof(IpLocalFieldMarks.Result.Unavailable));
        right.ListAttempts.Should().Be(3);
        right.Writes.Should().BeEmpty();
    }

    // ── After the PATCH ────────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task ARefusedPatch_LeavesTheMark_IsThePersonsOwnAnswer_AndIsLoggedOnce()
    {
        var right = new ScriptedRight();

        var written = await Edit(right, [Title], right.Refuse(403));

        written.ClientFailure!.StatusCode.Should().Be(403);
        right.List.Should().Be(Title);
        var line = right.Log.Should().ContainSingle().Subject;
        line.Message.Should().Contain(RightId.ToString()).And.Contain(Title).And.NotContain(PersonsValue);
    }

    [Theory]
    [InlineData(400)]
    [InlineData(403)]
    [InlineData(404)]
    [InlineData(412)]
    [InlineData(429)]
    public async Task AClearRefusal_IsNotCheckedAfterwards(int status)
    {
        var right = new ScriptedRight { List = Title };

        await Edit(right, [Title], _ =>
        {
            right.SetList(null); // a push took the name off meanwhile
            return right.Refuse(status)(default);
        });

        right.List.Should().BeNull("nothing was edited, so nothing is marked");
    }

    [Theory]
    [InlineData(DataverseUserClientErrorCodes.OboExchangeFailed)]
    [InlineData(DataverseUserClientErrorCodes.UserContextRequired)]
    [InlineData(DataverseUserClientErrorCodes.OboNotConfigured)]
    public async Task ARequestThatWasNeverSent_IsAClearNo_AndIsNotCheckedAfterwards(string code)
    {
        var right = new ScriptedRight { List = Title };

        var written = await Edit(right, [Title], _ =>
        {
            right.SetList(null);
            return Task.FromResult(new CallerPatch(CallerPatchKind.ClientFailure, DataverseUserResponse.Fail(0, code, "Scripted.")));
        });

        written.ClientFailure!.ErrorCode.Should().Be(code);
        right.List.Should().BeNull("nothing was sent, so nothing was edited");
        right.PersonReads.Should().BeEmpty("no check runs after a request that was never sent");
    }

    [Theory]
    [InlineData(200)] // a success status whose body could not be read
    [InlineData(408)]
    [InlineData(500)]
    [InlineData(503)]
    [InlineData(0)]
    public async Task AnUnknownOutcome_PutsTheNameBack(int status)
    {
        var right = new ScriptedRight { List = Title };

        var written = await Edit(right, [Title], _ =>
        {
            right.SetList(null);
            return right.Refuse(status)(default);
        });

        written.ClientFailure!.StatusCode.Should().Be(status);
        right.List.Should().Be(Title);
    }

    [Fact]
    public async Task AnUnknownOutcome_OfAPersonWhoMayNotWrite_PutsNothingBack()
    {
        var right = new ScriptedRight { List = Title, Rights = "ReadAccess" };

        await Edit(right, [Title], _ =>
        {
            right.SetList(null);
            return right.Refuse(500)(default);
        });

        right.List.Should().BeNull();
        right.Log.Should().ContainSingle().Which.Level.Should().Be(LogLevel.Warning);
    }

    [Fact]
    public async Task ACancelledRequest_StillHasItsNamesChecked_AndStaysCancelled()
    {
        var right = new ScriptedRight { List = Title };
        using var request = new CancellationTokenSource();

        var edit = () => Edit(right, [Title], async token =>
        {
            right.SetList(null);
            await request.CancelAsync();
            token.ThrowIfCancellationRequested();
            return CallerPatch.Written;
        }, ct: request.Token);

        await edit.Should().ThrowAsync<OperationCanceledException>();
        right.List.Should().Be(Title);
    }

    [Fact]
    public async Task ACheckThatFailsAfterwards_LeavesTheEdit_WithOneWarning()
    {
        var right = new ScriptedRight();

        var written = await Edit(right, [Title], async token =>
        {
            var landed = await right.PatchTitle(PersonsValue)(token);
            right.OnRead = _ => throw new HttpRequestException("x");
            return landed;
        });

        written.Kind.Should().Be(CallerPatchKind.Written);
        var line = right.Log.Should().ContainSingle().Subject;
        line.Level.Should().Be(LogLevel.Warning);
        line.Message.Should().Contain(RightId.ToString()).And.Contain(Title).And.NotContain(PersonsValue);
    }

    // ── A confirmed push and a person's edit of the same field ─────────────────────────────────────────────────────────

    [Fact]
    public async Task APushAndAnEditOfOneField_ThePushTakesTheNameOff_ThenThePatchLands_TheFieldIsLocal()
    {
        var right = new ScriptedRight { List = Title };
        right.Values[Title] = FamilysValue; // the confirmed push wrote the family's value

        await Edit(right, [Title], async token =>
        {
            // The edit found the name and marked nothing; the push's last step runs before the person's PATCH lands.
            await Release(right);
            right.List.Should().BeNull();
            return await right.PatchTitle(PersonsValue)(token);
        });

        right.Values[Title].Should().Be(PersonsValue);
        right.List.Should().Be(Title);
        right.Writes.Should().Equal("list=", "patch", "list=sprk_title");
    }

    [Fact]
    public async Task APushAndAnEditOfOneField_ThePatchLands_ThenThePushChecksTheName_TheFieldIsLocal()
    {
        var right = new ScriptedRight { List = Title };
        right.Values[Title] = FamilysValue;

        await Edit(right, [Title], right.PatchTitle(PersonsValue));
        await Release(right);

        right.Values[Title].Should().Be(PersonsValue);
        right.List.Should().Be(Title);
        right.Writes.Should().Equal("patch");
    }

    [Fact]
    public async Task APush_WhoseLastStepMeetsAnEditBetweenItsReadAndItsWrite_LeavesTheFieldLocal()
    {
        var right = new ScriptedRight { List = Title };
        right.Values[Title] = FamilysValue;
        right.BeforeListWrite = attempt =>
        {
            if (attempt == 1)
                right.SetTitle(PersonsValue);
        };

        await Release(right);

        right.List.Should().Be(Title);
        right.Writes.Should().BeEmpty();
        right.Log.Should().BeEmpty("a field edited again is an ordinary outcome");
    }

    // ── A confirmed push alone ─────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task AConfirmedPush_TakesOffOnlyTheConfirmedName()
    {
        var right = new ScriptedRight { List = "sprk_other,sprk_title" };
        right.Values[Title] = FamilysValue;

        await Release(right);

        right.List.Should().Be("sprk_other");
    }

    [Theory]
    [InlineData("account", true)]
    [InlineData("another account", false)]
    [InlineData("nothing", false)]
    public async Task AConfirmedLookup_ComesOffOnlyWhileItNamesTheRecordThePushWrote(string held, bool comesOff)
    {
        var account = Guid.NewGuid();
        var right = new ScriptedRight { List = "sprk_applicantid" };
        right.Values["_sprk_applicantid_value"] = held switch
        {
            "account" => account.ToString("D"),
            "another account" => Guid.NewGuid().ToString("D"),
            _ => null,
        };

        await FieldMappingPushLocalFields.ReleaseConfirmedAsync(
            right.Application, RightId, ["sprk_applicantid"],
            new Dictionary<string, object?> { ["sprk_ApplicantId@odata.bind"] = $"/accounts({account:D})" }, right);

        right.List.Should().Be(comesOff ? null : "sprk_applicantid");
    }

    [Theory]
    [InlineData("fault")]
    [InlineData("keeps changing")]
    [InlineData("gone")]
    public async Task ALastStepThatFails_KeepsTheName_NeverThrows_AndIsOneWarning(string what)
    {
        var right = new ScriptedRight { List = Title };
        right.Values[Title] = FamilysValue;
        switch (what)
        {
            case "fault": right.OnRead = _ => throw new HttpRequestException("x"); break;
            case "keeps changing": right.BeforeListWrite = _ => right.Version++; break;
            case "gone": right.Gone = true; break;
        }

        await Release(right);

        right.List.Should().Be(Title);
        var line = right.Log.Should().ContainSingle().Subject;
        line.Level.Should().Be(LogLevel.Warning);
        line.Message.Should().Contain(RightId.ToString()).And.Contain(Title).And.NotContain(FamilysValue);
    }

    // ── What "still holds the pushed value" means for each shape the record read returns ───────────────────────────────

    // Each held value is the JSON Dataverse sends; the production reader turns it into the value the push compares (a whole number or a
    // choice as a long, a yes/no as a bool, a date-only value as its text, an empty lookup as null). The written value is the push's.
    [Theory]
    [InlineData("sprk_claimscount", 12, "12", true)]
    [InlineData("sprk_claimscount", 12, "13", false)]
    [InlineData("sprk_isdivisional", true, "true", true)]
    [InlineData("sprk_isdivisional", true, "false", false)]
    [InlineData("sprk_isdivisional", false, "false", true)]
    [InlineData("sprk_isdivisional", false, "true", false)]
    [InlineData("sprk_filingdate", "2026-01-15", "\"2026-01-15\"", true)]
    [InlineData("sprk_filingdate", "2026-01-15", "\"2026-01-16\"", false)]
    [InlineData("sprk_righttype", 100000001, "100000001", true)]
    [InlineData("sprk_righttype", 100000001, "100000002", false)]
    [InlineData("sprk_ApplicantId@odata.bind", null, "null", true)]
    [InlineData("sprk_ApplicantId@odata.bind", null, "\"a0350000-0000-4000-8000-0000000000cc\"", false)]
    public async Task AConfirmedName_ComesOffOnlyWhileTheRecordReadStillHoldsThePushedValue(
        string key, object? written, string heldJson, bool comesOff)
    {
        var column = FieldMappingPushLocalFields.ColumnOfKey(key);
        var property = FieldMappingPushLocalFields.IsBind(key) ? $"_{column}_value" : column;
        var server = new RecordReadServer(column, property, heldJson);
        var log = new ScriptedRight();

        await FieldMappingPushLocalFields.ReleaseConfirmedAsync(
            new OfflineWebApiService(server), RightId, [column], new Dictionary<string, object?> { [key] = written }, log);

        server.RowReads.Should().Be(1);
        server.ListWrites.Should().Equal(comesOff ? ["{\"sprk_localfields\":null}"] : Array.Empty<string>());
        log.Log.Should().BeEmpty("a value held or edited again is an ordinary outcome, not a failed last step");
    }

    /// <summary>Dataverse as the application's record read and conditional write of one right see it.</summary>
    private sealed class RecordReadServer(string column, string property, string heldJson) : HttpMessageHandler
    {
        public int RowReads { get; private set; }
        public List<string> ListWrites { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = Uri.UnescapeDataString(request.RequestUri!.PathAndQuery);
            if (path.Contains("EntityDefinitions(LogicalName='sprk_ipright')", StringComparison.Ordinal))
                return Json("{\"EntitySetName\":\"sprk_iprights\"}");

            path.Should().Contain($"sprk_iprights({RightId})");
            if (request.Method == HttpMethod.Patch)
            {
                request.Headers.IfMatch.ToString().Should().Be("W/\"7\"");
                ListWrites.Add(await request.Content!.ReadAsStringAsync(cancellationToken));
                return new HttpResponseMessage(HttpStatusCode.NoContent);
            }

            path.Should().EndWith($"$select=sprk_localfields,versionnumber,{property}");
            RowReads++;
            return Json($"{{\"versionnumber\":7,\"sprk_localfields\":\"{column}\",\"{property}\":{heldJson}}}");
        }

        private static HttpResponseMessage Json(string body) =>
            new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
    }

    // ── The route's answers ────────────────────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(nameof(IpLocalFieldMarks.Result.Denied), 403, ChildRecordEndpoints.DeniedCode)]
    [InlineData(nameof(IpLocalFieldMarks.Result.NotFound), 404, ChildRecordEndpoints.NotFoundCode)]
    [InlineData(nameof(IpLocalFieldMarks.Result.TooLong), 400, ChildRecordEndpoints.InvalidPayloadCode)]
    [InlineData(nameof(IpLocalFieldMarks.Result.Unavailable), 503, IpErrorCodes.CheckFailed)]
    public void ARefusal_HasTheRoutesStatusAndCode(string result, int status, string code)
    {
        var answer = ChildRecordEndpoints.IpMarksRefused(Enum.Parse<IpLocalFieldMarks.Result>(result), "sprk_ipright");

        (answer.StatusCode, answer.ErrorCode).Should().Be((status, code));
        answer.IsSuccess.Should().BeFalse();
    }

    private static Task<CallerPatch> Edit(
        ScriptedRight right, string[] names, Func<CancellationToken, Task<CallerPatch>> patch, bool withApplication = true, CancellationToken ct = default) =>
        IpLocalFieldMarks.AroundPatchAsync(
            new IpLocalFieldMarks.Edit(
                right, withApplication ? right.Application : null, "sprk_iprights", RightId, names,
                result => DataverseUserResponse.Fail(499, result.ToString(), "refused"), right, "trace"),
            patch, ct);

    private static Task Release(ScriptedRight right) =>
        FieldMappingPushLocalFields.ReleaseConfirmedAsync(
            right.Application, RightId, [Title], new Dictionary<string, object?> { [Title] = FamilysValue, ["sprk_other"] = "x" }, right);

    /// <summary>One right as the person and the application see it: its list, its values and its version, and every write in order.</summary>
    private sealed class ScriptedRight : IDataverseUserClient, ILogger
    {
        private static readonly Guid Me = Guid.Parse("a0350000-0000-4000-8000-0000000000ee");

        public ScriptedRight()
        {
            var application = new Mock<IFieldMappingDataverseService>(MockBehavior.Strict);
            application
                .Setup(a => a.RetrieveRecordFieldsAsync("systemuser", Me, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
                .Returns(() => StateFault is { } fault
                    ? Task.FromException<Dictionary<string, object?>>(fault)
                    : Task.FromResult(new Dictionary<string, object?> { ["isdisabled"] = Disabled, ["accessmode"] = (long)AccessMode }));
            application
                .Setup(a => a.RetrieveRecordFieldsAsync("sprk_ipright", RightId, It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
                .Returns(async (string _, Guid _, string[] asked, CancellationToken token) =>
                {
                    await Task.Yield();
                    token.ThrowIfCancellationRequested();
                    OnRead?.Invoke(asked);
                    if (Gone)
                        return new Dictionary<string, object?>();
                    return asked.ToDictionary(c => c, c => c switch
                    {
                        "sprk_localfields" => List,
                        "versionnumber" => NoVersion ? null : (object?)Version,
                        _ => Values.GetValueOrDefault(c),
                    });
                });
            application
                .Setup(a => a.UpdateRecordFieldsIfUnchangedAsync(
                    "sprk_ipright", RightId, It.IsAny<Dictionary<string, object?>>(), It.IsAny<long>(), It.IsAny<CancellationToken>()))
                .Returns(async (string _, Guid _, Dictionary<string, object?> fields, long version, CancellationToken token) =>
                {
                    await Task.Yield();
                    token.ThrowIfCancellationRequested();
                    BeforeListWrite?.Invoke(++ListAttempts);
                    if (version != Version)
                        throw new DBConcurrencyException();
                    fields.Keys.Should().Equal("sprk_localfields");
                    SetList((string?)fields["sprk_localfields"]);
                    Writes.Add($"list={List}");
                });
            Application = application.Object;
        }

        public IFieldMappingDataverseService Application { get; }

        public string? List { get; set; }
        public long Version { get; set; } = 7;
        public Dictionary<string, object?> Values { get; } = new() { [Title] = "Before" };
        public List<string> Writes { get; } = [];
        public List<(LogLevel Level, string Message)> Log { get; } = [];
        public List<string> PersonReads { get; } = [];
        public int ListAttempts { get; private set; }

        public string Rights { get; set; } = "ReadAccess,WriteAccess";
        public int RightsStatus { get; set; } = 200;
        public int WhoAmIStatus { get; set; } = 200;
        public int ColumnsStatus { get; set; } = 200;
        public bool Disabled { get; set; }
        public int AccessMode { get; set; }
        public Exception? StateFault { get; set; }
        public bool Gone { get; set; }
        public bool NoVersion { get; set; }
        public HashSet<string> NotColumns { get; } = [];
        public HashSet<string> ReadOnlyColumns { get; } = [];
        public Action<string[]>? OnRead { get; set; }
        public Action<int>? BeforeListWrite { get; set; }

        public void SetList(string? list) => (List, Version) = (list, Version + 1);

        public void SetTitle(string value)
        {
            Values[Title] = value;
            Version++;
        }

        public Func<CancellationToken, Task<CallerPatch>> PatchTitle(string value) => _ =>
        {
            SetTitle(value);
            Writes.Add("patch");
            return Task.FromResult(CallerPatch.Written);
        };

        public Func<CancellationToken, Task<CallerPatch>> Refuse(int status) => _ =>
            Task.FromResult(new CallerPatch(CallerPatchKind.ClientFailure, Failed(status)));

        private static DataverseUserResponse Failed(int status) =>
            DataverseUserResponse.Fail(status, DataverseUserClientErrorCodes.ServiceError, "Scripted.");

        public Task<DataverseUserResponse> GetAsync(string relativePath, CancellationToken cancellationToken)
        {
            var path = Uri.UnescapeDataString(relativePath);
            PersonReads.Add(path);
            if (path.StartsWith("WhoAmI", StringComparison.Ordinal))
                return Answer(WhoAmIStatus, new { UserId = Me });
            if (path.Contains("RetrievePrincipalAccess", StringComparison.Ordinal))
                return Answer(RightsStatus, new { AccessRights = Rights });
            if (path.StartsWith("EntityDefinitions(LogicalName='sprk_ipright')/Attributes?", StringComparison.Ordinal))
            {
                var asked = System.Text.RegularExpressions.Regex.Matches(path, "LogicalName eq '([^']+)'").Select(m => m.Groups[1].Value);
                return Answer(ColumnsStatus, new
                {
                    value = asked.Where(c => !NotColumns.Contains(c)).Select(c => new { LogicalName = c, IsValidForUpdate = !ReadOnlyColumns.Contains(c) }),
                });
            }

            throw new InvalidOperationException($"unexpected read: {path}");
        }

        private static Task<DataverseUserResponse> Answer(int status, object body) =>
            Task.FromResult(status >= 400 ? Failed(status) : DataverseUserResponse.Ok(200, JsonSerializer.SerializeToElement(body)));

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        void ILogger.Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Log.Add((logLevel, formatter(state, exception)));

        public Task<DataverseUserResponse> GetWithFormattedValuesAsync(string relativePath, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<DataverseUserResponse> PostAsync(string absoluteApiPath, string jsonBody, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<DataverseUserResponse> PostAsync(string absoluteApiPath, string jsonBody, bool preferRepresentation, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<DataverseUserResponse> PatchAsync(string relativePath, string jsonBody, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<DataverseUserResponse> PatchAsync(string relativePath, string jsonBody, long expectedVersion, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Task<DataverseUserResponse> DeleteAsync(string relativePath, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
