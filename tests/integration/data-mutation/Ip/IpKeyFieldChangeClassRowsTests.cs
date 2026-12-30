using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Moq;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Ip;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Ip;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.Ip;

/// <summary>
/// spaarke-ip-module-r1 task 051 (FR-12; adversarial review F1): the typed key-field change of a right keeps the rules of the class
/// rows and design items already on it. A change of the right's office or IP type lists them as the caller
/// (<see cref="IpKeyFieldChange.CheckClassRowsAsync"/>) and runs the shared core's <c>IpClassDesign.CheckRightChange</c> over them, so a
/// stored row never ends up on the wrong kind of right, with a US filing basis at another office, or beside a second row at a one-class
/// or one-design office. Over the same scripted caller as <see cref="IpKeyFieldChangeTests"/>.
/// </summary>
public class IpKeyFieldChangeClassRowsTests
{
    private static readonly Guid RightId = Guid.Parse("a0510000-0000-4000-8000-0000000000e1");
    private static readonly Guid OneClassOffice = Guid.Parse("a0510000-0000-4000-8000-0000000000e2");
    private static readonly Guid UsOffice = Guid.Parse("a0510000-0000-4000-8000-0000000000e3");
    private static readonly Guid OneDesignOffice = Guid.Parse("a0510000-0000-4000-8000-0000000000e4");
    private const long Trademark = 659490003;
    private const long Design = 659490002;
    private const long Patent = 659490000;
    private const long Basis1A = 100000000;
    private const long Basis44E = 100000003;

    private readonly IpKeyFieldChangeTests.ScriptedCaller _caller = new();

    private static InvoiceFamilyCoreRecordGuard.RecordLookup Offices => (table, id, _, _) =>
    {
        (string Code, bool OneClass, bool OneDesign)? office =
            id == OneClassOffice ? ("XT", true, false)
            : id == OneDesignOffice ? ("XU", false, true)
            : id == UsOffice ? ("US", false, false)
            : null;
        if (office is not { } o)
            return Task.FromResult<Entity?>(null);

        var row = new Entity(table, id);
        row["sprk_st3code"] = o.Code;
        row["sprk_officekind"] = 1L;
        row["sprk_oneclassperapplication"] = o.OneClass;
        row["sprk_onedesignperapplication"] = o.OneDesign;
        return Task.FromResult<Entity?>(row);
    };
    private void Rows(string entitySet, params object[] rows) =>
        _caller.Rows[entitySet] = new Dictionary<string, object?> { ["value"] = rows };

    private static Dictionary<string, object?> ClassRow(long? basis) => new()
    {
        ["sprk_iptrademarkclassid"] = Guid.NewGuid().ToString("D"),
        ["sprk_filingbasis"] = basis,
    };

    private static IpRuleRow Right(long? ipType, Guid? office)
    {
        var values = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase) { ["sprk_iptype"] = ipType };
        if (office is { } o)
            values["sprk_officeid"] = o;
        return new IpRuleRow("sprk_ipright", values);
    }

    private Task<IResult?> Check(IpRuleRow row) =>
        IpKeyFieldChange.CheckClassRowsAsync(RightId, row, _caller, Offices, "trace-051", CancellationToken.None);

    private static void Refused(IResult? result, int status, string code)
    {
        var problem = result.Should().BeOfType<ProblemHttpResult>().Subject;
        problem.StatusCode.Should().Be(status);
        problem.ProblemDetails.Extensions["errorCode"].Should().Be(code);
    }

    public IpKeyFieldChangeClassRowsTests()
    {
        Rows("sprk_iptrademarkclasses");
        Rows("sprk_ipdesignitems");
    }

    [Fact]
    public async Task ARightWithNoClassRowsOrDesignItems_IsNotChecked_AndTheOfficeIsNeverRead()
    {
        (await Check(Right(Patent, Guid.NewGuid()))).Should().BeNull("an unknown office would fail a read, so it is not read when there is nothing to check");
    }

    [Fact]
    public async Task TwoClassRows_MovedToAOneClassOffice_AreRefused_SingleClassExceeded()
    {
        Rows("sprk_iptrademarkclasses", ClassRow(null), ClassRow(null));

        Refused(await Check(Right(Trademark, OneClassOffice)), StatusCodes.Status400BadRequest, IpErrorCodes.SingleClassExceeded);
    }

    [Fact]
    public async Task OneClassRow_AtAOneClassOffice_IsAdmitted()
    {
        Rows("sprk_iptrademarkclasses", ClassRow(null));

        (await Check(Right(Trademark, OneClassOffice))).Should().BeNull();
    }

    [Fact]
    public async Task TwoUSClassRows_WithDifferentBases_StayAtTheUSOffice_ButNotAtAnother()
    {
        Rows("sprk_iptrademarkclasses", ClassRow(Basis1A), ClassRow(Basis44E));

        (await Check(Right(Trademark, UsOffice))).Should().BeNull();
        Refused(await Check(Right(Trademark, OneDesignOffice)), StatusCodes.Status400BadRequest, IpRefusalCodes.FilingBasisInvalidAtOffice);
        Refused(await Check(Right(Trademark, null)), StatusCodes.Status400BadRequest, IpRefusalCodes.FilingBasisInvalidAtOffice);
    }

    [Fact]
    public async Task ARightWithClassRows_CannotBecomeAPatent_AndOneWithDesignItems_CannotBecomeATrademark()
    {
        Rows("sprk_iptrademarkclasses", ClassRow(null));
        Refused(await Check(Right(Patent, UsOffice)), StatusCodes.Status400BadRequest, IpErrorCodes.IpTypeMismatch);
        Refused(await Check(Right(null, UsOffice)), StatusCodes.Status400BadRequest, IpErrorCodes.IpTypeMismatch);

        Rows("sprk_iptrademarkclasses");
        Rows("sprk_ipdesignitems", new Dictionary<string, object?> { ["sprk_ipdesignitemid"] = Guid.NewGuid().ToString("D") });
        Refused(await Check(Right(Trademark, UsOffice)), StatusCodes.Status400BadRequest, IpErrorCodes.IpTypeMismatch);
        (await Check(Right(Design, UsOffice))).Should().BeNull();
    }

    [Fact]
    public async Task TwoDesignItems_MovedToAOneDesignOffice_AreRefused_SingleDesignExceeded()
    {
        Rows("sprk_ipdesignitems",
            new Dictionary<string, object?> { ["sprk_ipdesignitemid"] = Guid.NewGuid().ToString("D") },
            new Dictionary<string, object?> { ["sprk_ipdesignitemid"] = Guid.NewGuid().ToString("D") });

        Refused(await Check(Right(Design, OneDesignOffice)), StatusCodes.Status400BadRequest, IpErrorCodes.SingleDesignExceeded);
    }

    [Theory]
    [InlineData("sprk_iptrademarkclasses")]
    [InlineData("sprk_ipdesignitems")]
    public async Task AListThatCouldNotBeRead_OrIsPaged_FailsClosed(string failing)
    {
        _caller.Faulted.Add(failing);
        Refused(await Check(Right(Trademark, UsOffice)), StatusCodes.Status500InternalServerError, IpErrorCodes.CheckFailed);

        _caller.Faulted.Clear();
        _caller.Rows[failing] = new Dictionary<string, object?> { ["value"] = Array.Empty<object>(), ["@odata.nextLink"] = "https://x/next" };
        Refused(await Check(Right(Trademark, UsOffice)), StatusCodes.Status500InternalServerError, IpErrorCodes.CheckFailed);
    }

    [Fact]
    public async Task AnOfficeThatCannotBeRead_FailsClosed_WhenRowsExist()
    {
        Rows("sprk_iptrademarkclasses", ClassRow(null));

        Refused(await Check(Right(Trademark, Guid.NewGuid())), StatusCodes.Status500InternalServerError, IpErrorCodes.CheckFailed);
    }

    [Fact]
    public async Task AKeyChangeThatTouchesNeitherOfficeNorIpType_NeverListsTheRows()
    {
        // The whole operation: an application-number change (not class-facing) reads no class row or design item list.
        _caller.Rows[$"sprk_iprights({RightId:D})"] = new Dictionary<string, object?>
        {
            ["_sprk_officeid_value"] = null,
            ["sprk_iptype"] = (int)Trademark,
            ["_sprk_filingtypeid_value"] = null,
            ["sprk_applicationnumber"] = null,
            ["sprk_internationalnumber"] = null,
            ["_sprk_familyid_value"] = Guid.NewGuid().ToString("D"),
            ["_owningteam_value"] = Guid.NewGuid().ToString("D"),
            ["versionnumber"] = 1,
        };
        _caller.Rows["sprk_iprightlinks"] = new Dictionary<string, object?> { ["value"] = Array.Empty<object>() };

        var appOnly = new Mock<IGenericEntityService>();
        _caller.Rows["WhoAmI()"] = new Dictionary<string, object?> { ["UserId"] = Guid.NewGuid().ToString("D") };
        IpKeyFieldChangeTests.ApplicationReadsTheStoredStatus(appOnly, _caller, RightId);
        await IpKeyFieldChange.ApplyAsync("sprk_ipright", RightId,
            JsonSerializer.SerializeToElement(new { sprk_applicationnumber = "XT-2026-0001" }), _caller, appOnly.Object, IpJobRows.Configuration,
            NullLogger.Instance, "trace-051", CancellationToken.None);

        _caller.Reads.Should().NotContain(r => r.StartsWith("sprk_iptrademarkclasses", StringComparison.Ordinal) || r.StartsWith("sprk_ipdesignitems", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ApplyAsync_MovingARightWithTwoClassRows_ToAOneClassOffice_IsRefused_AndWritesNothing()
    {
        _caller.Rows[$"sprk_iprights({RightId:D})"] = new Dictionary<string, object?>
        {
            ["_sprk_officeid_value"] = null,
            ["sprk_iptype"] = (int)Trademark,
            ["_sprk_filingtypeid_value"] = null,
            ["sprk_applicationnumber"] = null,
            ["sprk_internationalnumber"] = null,
            ["_sprk_familyid_value"] = Guid.NewGuid().ToString("D"),
            ["_owningteam_value"] = Guid.NewGuid().ToString("D"),
            ["versionnumber"] = 1,
        };
        _caller.Rows[$"sprk_countryregion_refs({OneClassOffice:D})"] = new Dictionary<string, object?>
        {
            ["sprk_st3code"] = "XT",
            ["sprk_officekind"] = 100000000,
            ["sprk_oneclassperapplication"] = true,
        };
        _caller.Rows["sprk_iprightlinks"] = new Dictionary<string, object?> { ["value"] = Array.Empty<object>() };
        _caller.Rows["sprk_iprights"] = new Dictionary<string, object?> { ["value"] = Array.Empty<object>() };
        Rows("sprk_iptrademarkclasses", ClassRow(null), ClassRow(null));
        var appOnly = new Mock<IGenericEntityService>();
        _caller.Rows["WhoAmI()"] = new Dictionary<string, object?> { ["UserId"] = Guid.NewGuid().ToString("D") };
        IpKeyFieldChangeTests.ApplicationReadsTheStoredStatus(appOnly, _caller, RightId);
        appOnly.Setup(e => e.RetrieveMultipleAsync(It.IsAny<Microsoft.Xrm.Sdk.Query.QueryExpression>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new EntityCollection());

        var result = await IpKeyFieldChange.ApplyAsync("sprk_ipright", RightId,
            JsonSerializer.SerializeToElement(new { sprk_officeid = OneClassOffice.ToString("D") }), _caller, appOnly.Object, IpJobRows.Configuration,
            NullLogger.Instance, "trace-051", CancellationToken.None);

        Refused(result, StatusCodes.Status400BadRequest, IpErrorCodes.SingleClassExceeded);
        _caller.Patches.Should().BeEmpty();
    }
}
