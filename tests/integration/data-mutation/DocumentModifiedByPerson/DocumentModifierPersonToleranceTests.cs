// GitHub #3677, review fixes. The BFF can be deployed before scripts/Set-DocumentModifiedByPersonSchema.ps1 has added
// sprk_document.sprk_modifiedbyperson; every read and write that names the column then faults in Dataverse. These tests pin:
//   - a fault that says the column does not exist is retried once without it (the rest of the read / write lands), and the column is
//     left out for a while so later requests do not each pay a failed round trip; the latch expires (fake clock);
//   - any OTHER fault propagates unchanged;
//   - "Modified by" never shows a SYSTEM / non-interactive account (accessmode 3 / 4) as a person.
//
// What is real: DataverseServiceClientImpl (its query builders, mapping and the retry), DocumentCheckoutService (over a hand-written
// Web API wire), ComposeCreateOnSavePromoter, DocumentModifierPerson, the Office route. Faked at the boundary: Dataverse itself.
//
// The fault texts are Dataverse's own. Confirmed from Microsoft Learn: Web API "$select" -> "Could not find a property named 'x' on
// type 'Microsoft.Dynamics.CRM.sprk_document'"; Web API write binding a navigation property the table does not declare -> "An
// undeclared property ... was found in the payload"; SDK QueryExpression ColumnSet -> error 0x80041103 (QueryBuilderNoAttribute).
// The exact SDK text for an Entity UPDATE / CREATE of an unknown attribute ("'sprk_document' entity doesn't contain attribute with
// Name = 'x' and NameMapping = 'Logical'") is the one this codebase has seen live for a query; for a write it is the same family but
// not confirmed from documentation.

using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.ServiceModel;
using System.Text;
using System.Text.Json;
using Azure.Core;
using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Microsoft.PowerPlatform.Dataverse.Client;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Models.Office;
using Sprk.Bff.Api.Services;
using Sprk.Bff.Api.Services.Ai.Chat;
using Sprk.Bff.Api.Services.Ai.Context;
using Sprk.Bff.Api.Services.Compose;
using Sprk.Bff.Api.Services.Documents;
using Sprk.Bff.Api.Tests.AccessControl;
using Sprk.Bff.Api.Tests.Api.Office;
using Sprk.Bff.Api.Tests.Shared.Office;
using Sprk.Bff.Api.Tests.TestInfrastructure;
using Sprk.Bff.Api.Tests.TestInfrastructure.SharedHost;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration.DataMutation.DocumentModifiedByPerson;

/// <summary>The latch itself: set by a fault that names the column, read by everyone, expiring on the clock.</summary>
public sealed class DocumentModifierPersonAvailabilityTests
{
    private const string MissingColumnText =
        "'sprk_Document' entity doesn't contain attribute with Name = 'sprk_modifiedbyperson' and NameMapping = 'Logical'.";

    private static FaultException<OrganizationServiceFault> Fault(string text, int code = unchecked((int)0x80041103)) =>
        new(new OrganizationServiceFault { ErrorCode = code, Message = text }, new FaultReason(text));

    [Fact]
    public void AFaultNamingTheColumn_Latches_AndTheLatchExpiresOnTheClock()
    {
        var clock = new FakeTimeProvider();
        var sut = new DocumentModifierPersonAvailability(clock);
        sut.IsAbsent.Should().BeFalse();

        sut.OnFault(Fault(MissingColumnText), NullLogger.Instance).Should().BeTrue();

        sut.IsAbsent.Should().BeTrue();
        clock.Advance(TimeSpan.FromMinutes(9));
        sut.IsAbsent.Should().BeTrue("the latch lasts about ten minutes");
        clock.Advance(TimeSpan.FromMinutes(2));
        sut.IsAbsent.Should().BeFalse("it self-heals after the schema script has run");
    }

    [Fact]
    public void AFaultAboutAnotherColumn_OrAnotherProblem_DoesNotLatch()
    {
        var sut = new DocumentModifierPersonAvailability(new FakeTimeProvider());

        sut.OnFault(Fault("'sprk_Document' entity doesn't contain attribute with Name = 'sprk_other' and NameMapping = 'Logical'."), NullLogger.Instance)
            .Should().BeFalse();
        sut.OnFault(new InvalidOperationException("The caller lacks the privilege to write sprk_modifiedbyperson."), NullLogger.Instance)
            .Should().BeFalse("a privilege fault merely mentions the column");

        sut.IsAbsent.Should().BeFalse();
    }

    [Fact]
    public async Task LatchingLogsOncePerLatch_NotOncePerFault()
    {
        var clock = new FakeTimeProvider();
        var sut = new DocumentModifierPersonAvailability(clock);
        var logger = new Mock<ILogger>();
        logger.Setup(l => l.IsEnabled(It.IsAny<LogLevel>())).Returns(true);

        sut.OnFault(Fault(MissingColumnText), logger.Object);
        sut.OnFault(Fault(MissingColumnText), logger.Object);
        await Task.CompletedTask;

        logger.Verify(
            l => l.Log(LogLevel.Warning, DocumentModifierPersonAvailability.MissingColumnEvent, It.IsAny<It.IsAnyType>(),
                It.IsAny<Exception?>(), It.IsAny<Func<It.IsAnyType, Exception?, string>>()),
            Times.Once);

        clock.Advance(TimeSpan.FromMinutes(11));
        sut.OnFault(Fault(MissingColumnText), logger.Object);

        logger.Verify(
            l => l.Log(LogLevel.Warning, DocumentModifierPersonAvailability.MissingColumnEvent, It.IsAny<It.IsAnyType>(),
                It.IsAny<Exception?>(), It.IsAny<Func<It.IsAnyType, Exception?, string>>()),
            Times.Exactly(2));
    }

    [Theory]
    [InlineData("Could not find a property named 'sprk_modifiedbyperson' on type 'Microsoft.Dynamics.CRM.sprk_document'.")]
    [InlineData("An undeclared property 'sprk_ModifiedByPerson' which only has property annotations in the payload but no property value was found in the payload. In OData, only declared navigation properties and declared named streams can be represented as properties without values.")]
    [InlineData("Invalid property 'sprk_modifiedbyperson' was found in entity 'Microsoft.Dynamics.CRM.sprk_document'.")]
    public void TheWebApiTexts_ForASelectAndAnUndeclaredBind_AreRecognised(string text)
    {
        DataverseSchemaFaults.IsMissingColumnFault(new InvalidOperationException(text), DocumentModifierPersonColumn.LogicalName)
            .Should().BeTrue();
    }

    [Fact]
    public void TheFaultsDataverseReturnedOnDev_BeforeTheColumnExisted_AreRecognised()
    {
        // Captured from spaarkedev1 on 2026-12-07, before the schema script ran: an SDK update and a Web API bind naming the column.
        var sdk = new FaultException<OrganizationServiceFault>(
            new OrganizationServiceFault
            {
                ErrorCode = unchecked((int)0x80041103),
                Message = "'sprk_document' entity doesn't contain attribute with Name = 'sprk_modifiedbyperson' and NameMapping = 'Logical' (look up attribute by name is case-sensitive).",
            },
            new FaultReason("'sprk_document' entity doesn't contain attribute with Name = 'sprk_modifiedbyperson' and NameMapping = 'Logical' (look up attribute by name is case-sensitive)."));
        var webApi = new HttpRequestException(
            "{\"error\":{\"code\":\"0x80048d19\",\"message\":\"Error identified in Payload provided by the user for Entity :'', For more information on this error please follow this help link https://go.microsoft.com/fwlink/?linkid=2195293  ---->  InnerException : Microsoft.OData.ODataException: An undeclared property 'sprk_ModifiedByPerson' which only has property annotations in the payload but no property value was found in the payload. In OData, only declared navigation properties and declared named streams can be represented as properties without values.\"}}");

        DataverseSchemaFaults.IsMissingColumnFault(sdk, DocumentModifierPersonColumn.LogicalName).Should().BeTrue();
        DataverseSchemaFaults.IsMissingColumnFault(webApi, DocumentModifierPersonColumn.LogicalName).Should().BeTrue();
    }

    [Fact]
    public void AnUndeclaredBindForALongerName_IsNotAFaultForAColumnWhoseNameItMerelyContains()
    {
        var text = "An undeclared property 'sprk_matterlink' which only has property annotations in the payload but no property value was found in the payload.";

        DataverseSchemaFaults.IsMissingColumnFault(new InvalidOperationException(text), "sprk_matter").Should().BeFalse();
        DataverseSchemaFaults.IsMissingColumnFault(new InvalidOperationException(text), "sprk_matterlink").Should().BeTrue();
    }
}

/// <summary>
/// The SDK reads and writes of <c>DataverseServiceClientImpl</c> that name the column, over a mocked organization service.
/// </summary>
public sealed class DocumentModifierPersonSdkToleranceTests
{
    private const string Column = DocumentModifierPersonColumn.LogicalName;
    private static readonly Guid Person = Guid.Parse("3677abab-0000-4000-8000-0000000000a1");
    private static readonly Guid DocumentId = Guid.Parse("3677abab-0000-4000-8000-0000000000d1");

    private static FaultException<OrganizationServiceFault> Fault(string text, int code = unchecked((int)0x80041103)) =>
        new(new OrganizationServiceFault { ErrorCode = code, Message = text }, new FaultReason(text));

    private static FaultException<OrganizationServiceFault> ColumnMissing() =>
        Fault($"'sprk_Document' entity doesn't contain attribute with Name = '{Column}' and NameMapping = 'Logical'.");

    private sealed class StubCredential : TokenCredential
    {
        public override AccessToken GetToken(TokenRequestContext requestContext, CancellationToken cancellationToken) =>
            new("token", DateTimeOffset.UtcNow.AddHours(1));

        public override ValueTask<AccessToken> GetTokenAsync(TokenRequestContext requestContext, CancellationToken cancellationToken) =>
            new(GetToken(requestContext, cancellationToken));
    }

    private static (DataverseServiceClientImpl Sut, Mock<IOrganizationServiceAsync2> Org, FakeTimeProvider Clock) Rig()
    {
        var clock = new FakeTimeProvider();
        var org = new Mock<IOrganizationServiceAsync2>(MockBehavior.Strict);
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Dataverse:ServiceUrl"] = "https://org.crm.dynamics.com",
                ["Graph:ManagedIdentity:Enabled"] = "true",
            })
            .Build();
        var sut = new DataverseServiceClientImpl(
            configuration, NullLogger<DataverseServiceClientImpl>.Instance, null, new StubCredential())
        {
            ModifierColumn = new DocumentModifierPersonAvailability(clock),
            OrganizationServiceOverride = org.Object,
        };
        return (sut, org, clock);
    }

    private static bool Asks(QueryBase query) => query is QueryExpression q && q.ColumnSet.Columns.Contains(Column);

    private static EntityCollection OneDocument() => new(new List<Entity>
    {
        new("sprk_document", DocumentId) { ["sprk_documentname"] = "MSA", ["sprk_filesize"] = 2048 },
    });

    // ── the details read behind index search ─────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task SearchDetails_WhenTheColumnIsMissing_RetriesWithoutIt_AndStillReturnsTheRow()
    {
        var (sut, org, _) = Rig();
        var queries = new List<QueryExpression>();
        org.Setup(o => o.RetrieveMultipleAsync(It.IsAny<QueryBase>(), It.IsAny<CancellationToken>()))
            .Returns((QueryBase q, CancellationToken _) =>
            {
                queries.Add((QueryExpression)q);
                return queries.Count == 1 ? Task.FromException<EntityCollection>(ColumnMissing()) : Task.FromResult(OneDocument());
            });

        var rows = await sut.GetDocumentSearchDetailsAsync([DocumentId]);

        rows.Should().ContainSingle().Which.FileSize.Should().Be(2048, "the size, name and summary of the page survive a missing modifier column");
        queries.Should().HaveCount(2);
        Asks(queries[0]).Should().BeTrue();
        Asks(queries[1]).Should().BeFalse("the retry leaves the column out");
        queries[1].LinkEntities.Should().ContainSingle("the modifiedby user link does not depend on the custom column");
    }

    [Fact]
    public async Task SearchDetails_AnotherFault_Propagates_AndIsNotRetried()
    {
        var (sut, org, _) = Rig();
        org.Setup(o => o.RetrieveMultipleAsync(It.IsAny<QueryBase>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(Fault("Generic SQL error.", unchecked((int)0x80044150)));

        var act = () => sut.GetDocumentSearchDetailsAsync([DocumentId]);

        await act.Should().ThrowAsync<FaultException<OrganizationServiceFault>>().WithMessage("*Generic SQL error*");
        org.Verify(o => o.RetrieveMultipleAsync(It.IsAny<QueryBase>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task SearchDetails_AfterTheFault_SkipsTheColumnWithoutAFailedRoundTrip_UntilTheLatchExpires()
    {
        var (sut, org, clock) = Rig();
        var asked = new List<bool>();
        org.Setup(o => o.RetrieveMultipleAsync(It.IsAny<QueryBase>(), It.IsAny<CancellationToken>()))
            .Returns((QueryBase q, CancellationToken _) =>
            {
                asked.Add(Asks(q));
                return Asks(q) && asked.Count == 1 ? Task.FromException<EntityCollection>(ColumnMissing()) : Task.FromResult(OneDocument());
            });

        await sut.GetDocumentSearchDetailsAsync([DocumentId]); // faults, then retries
        await sut.GetDocumentSearchDetailsAsync([DocumentId]); // latched: one clean call
        clock.Advance(TimeSpan.FromMinutes(11));
        await sut.GetDocumentSearchDetailsAsync([DocumentId]); // expired: the column is asked for again

        asked.Should().Equal(true, false, false, true);
    }

    // ── the associated-only / list read ──────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task DocumentsByRecord_WhenTheColumnIsMissing_RetriesWithoutIt()
    {
        var (sut, org, _) = Rig();
        var asked = new List<bool>();
        org.Setup(o => o.RetrieveMultipleAsync(It.IsAny<QueryBase>(), It.IsAny<CancellationToken>()))
            .Returns((QueryBase q, CancellationToken _) =>
            {
                asked.Add(Asks(q));
                return Asks(q) ? Task.FromException<EntityCollection>(ColumnMissing()) : Task.FromResult(OneDocument());
            });

        var rows = await sut.GetDocumentsByMatterAsync(Guid.NewGuid());

        rows.Should().ContainSingle();
        asked.Should().Equal(true, false);
    }

    [Fact]
    public async Task DocumentsByRecord_AnotherFault_Propagates()
    {
        var (sut, org, _) = Rig();
        org.Setup(o => o.RetrieveMultipleAsync(It.IsAny<QueryBase>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(Fault("Generic SQL error.", unchecked((int)0x80044150)));

        var act = () => sut.GetDocumentsByMatterAsync(Guid.NewGuid());

        await act.Should().ThrowAsync<FaultException<OrganizationServiceFault>>();
    }

    // ── UpdateDocumentAsync ──────────────────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Update_WhenTheColumnIsMissing_RetriesWithoutIt_SoTheRestOfTheUpdateLands()
    {
        var (sut, org, _) = Rig();
        var written = new List<bool>();
        org.Setup(o => o.UpdateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>()))
            .Returns((Entity e, CancellationToken _) =>
            {
                written.Add(e.Contains(Column));
                return e.Contains(Column) ? Task.FromException(ColumnMissing()) : Task.CompletedTask;
            });

        await sut.UpdateDocumentAsync(DocumentId.ToString("D"), new UpdateDocumentRequest { FileSize = 10, ModifiedByPersonId = Person });

        written.Should().Equal(true, false);
    }

    [Fact]
    public async Task Update_AnotherFault_Propagates_AndIsNotRetried()
    {
        var (sut, org, _) = Rig();
        org.Setup(o => o.UpdateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(Fault("The record is locked.", unchecked((int)0x80040237)));

        var act = () => sut.UpdateDocumentAsync(DocumentId.ToString("D"), new UpdateDocumentRequest { FileSize = 10, ModifiedByPersonId = Person });

        await act.Should().ThrowAsync<FaultException<OrganizationServiceFault>>().WithMessage("*locked*");
        org.Verify(o => o.UpdateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Update_AfterTheFault_LeavesTheColumnOut_UntilTheLatchExpires()
    {
        var (sut, org, clock) = Rig();
        var written = new List<bool>();
        org.Setup(o => o.UpdateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>()))
            .Returns((Entity e, CancellationToken _) =>
            {
                written.Add(e.Contains(Column));
                return written.Count == 1 ? Task.FromException(ColumnMissing()) : Task.CompletedTask;
            });
        var request = () => new UpdateDocumentRequest { FileSize = 10, ModifiedByPersonId = Person };

        await sut.UpdateDocumentAsync(DocumentId.ToString("D"), request()); // true (faults), false (lands)
        await sut.UpdateDocumentAsync(DocumentId.ToString("D"), request()); // latched: false
        clock.Advance(TimeSpan.FromMinutes(11));
        await sut.UpdateDocumentAsync(DocumentId.ToString("D"), request()); // expired: true again

        written.Should().Equal(true, false, false, true);
    }

    [Fact]
    public async Task Update_WithNoPerson_NeverWritesTheColumn_AndNeverRetries()
    {
        var (sut, org, _) = Rig();
        org.Setup(o => o.UpdateAsync(It.Is<Entity>(e => !e.Contains(Column)), It.IsAny<CancellationToken>())).Returns(Task.CompletedTask);

        await sut.UpdateDocumentAsync(DocumentId.ToString("D"), new UpdateDocumentRequest { FileSize = 10 });

        org.Verify(o => o.UpdateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    // ── CreateDocumentAsync: a document created on a person's behalf is also last modified by them ───────────────────────

    private static CreateDocumentRequest Create(Guid? createdBy) => new()
    {
        Name = "New",
        ContainerId = "container-1",
        OwningTeamId = Guid.NewGuid(),
        CreatedByPersonId = createdBy,
    };

    [Fact]
    public async Task Create_ForAPerson_StampsThemAsTheModifierToo()
    {
        var (sut, org, _) = Rig();
        Entity? created = null;
        org.Setup(o => o.CreateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>()))
            .Callback((Entity e, CancellationToken _) => created = e)
            .ReturnsAsync(Guid.NewGuid());

        await sut.CreateDocumentAsync(Create(Person));

        created!.GetAttributeValue<EntityReference>(Column).Id.Should().Be(Person);
        created.GetAttributeValue<EntityReference>(RecordCreatorPersonColumn.LogicalName).Id.Should().Be(Person);
    }

    [Fact]
    public async Task Create_ForNobody_StampsNoModifier()
    {
        var (sut, org, _) = Rig();
        Entity? created = null;
        org.Setup(o => o.CreateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>()))
            .Callback((Entity e, CancellationToken _) => created = e)
            .ReturnsAsync(Guid.NewGuid());

        await sut.CreateDocumentAsync(Create(null));

        created!.Contains(Column).Should().BeFalse();
    }

    [Fact]
    public async Task Create_WhenTheColumnIsMissing_RetriesWithoutIt_SoTheDocumentIsStillCreated()
    {
        var (sut, org, _) = Rig();
        var written = new List<bool>();
        org.Setup(o => o.CreateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>()))
            .Returns((Entity e, CancellationToken _) =>
            {
                written.Add(e.Contains(Column));
                return e.Contains(Column) ? Task.FromException<Guid>(ColumnMissing()) : Task.FromResult(Guid.NewGuid());
            });

        var id = await sut.CreateDocumentAsync(Create(Person));

        id.Should().NotBeNullOrEmpty();
        written.Should().Equal(true, false);
    }

    // ── "Modified by" must never be a service account ────────────────────────────────────────────────────────────────────

    private static string Alias(string column) => $"{DataverseServiceClientImpl.ModifierLinkAlias}.{column}";

    /// <summary>A row whose <c>modifiedby</c> link matched a user with the given access mode / application id.</summary>
    private static Entity RowModifiedBy(string name, int? accessMode, bool hasApplicationId, string? stamped)
    {
        var row = new Entity("sprk_document", Guid.NewGuid()) { ["sprk_documentname"] = "x" };
        var id = Guid.NewGuid();
        row["modifiedby"] = new EntityReference("systemuser", id) { Name = name };
        row.FormattedValues["modifiedby"] = name;
        row[Alias("systemuserid")] = new AliasedValue("systemuser", "systemuserid", id);
        row[Alias("fullname")] = new AliasedValue("systemuser", "fullname", name);
        if (accessMode is { } mode)
            row[Alias("accessmode")] = new AliasedValue("systemuser", "accessmode", new OptionSetValue(mode));
        if (hasApplicationId)
            row[Alias("applicationid")] = new AliasedValue("systemuser", "applicationid", Guid.NewGuid());
        if (stamped is not null)
        {
            row[Column] = new EntityReference("systemuser", Person) { Name = stamped };
            row.FormattedValues[Column] = stamped;
        }

        return row;
    }

    [Theory]
    [InlineData(0)] // Read-Write
    [InlineData(1)] // Administrative
    [InlineData(2)] // Read
    public void AnInteractivePerson_WithNoApplicationId_IsShown_EvenWhenDisabled(int accessMode)
    {
        // A disabled person still has no applicationid and an interactive access mode: still a person.
        DataverseServiceClientImpl.MapToDocumentEntity(RowModifiedBy("Pat Person", accessMode, hasApplicationId: false, stamped: "Stamped Sam"))
            .ModifiedBy.Should().Be("Pat Person");
    }

    [Theory]
    [InlineData(3, "Support User")]
    [InlineData(4, "Non-interactive: SYSTEM")]
    public void ASupportOrNonInteractiveAccount_IsNotAPerson_SoTheStampedPersonIsShownInstead(int accessMode, string accountName)
    {
        DataverseServiceClientImpl.MapToDocumentEntity(RowModifiedBy(accountName, accessMode, hasApplicationId: false, stamped: "Stamped Sam"))
            .ModifiedBy.Should().Be("Stamped Sam", "a service account is never shown as who modified a document");
    }

    [Theory]
    [InlineData(3)]
    [InlineData(4)]
    public void ASupportOrNonInteractiveAccount_WithNobodyStamped_ShowsNothing(int accessMode)
    {
        DataverseServiceClientImpl.MapToDocumentEntity(RowModifiedBy("SYSTEM", accessMode, hasApplicationId: false, stamped: null))
            .ModifiedBy.Should().BeNull();
    }

    [Fact]
    public void AnApplicationUser_FallsBackToTheStampedPerson()
    {
        DataverseServiceClientImpl.MapToDocumentEntity(RowModifiedBy("Spaarke BFF Application", 4, hasApplicationId: true, stamped: "Stamped Sam"))
            .ModifiedBy.Should().Be("Stamped Sam");
    }

    [Fact]
    public void AModifierWhoseAccessModeWasNotRead_IsNotTrustedAsAPerson()
    {
        DataverseServiceClientImpl.MapToDocumentEntity(RowModifiedBy("Unknown Mode", accessMode: null, hasApplicationId: false, stamped: "Stamped Sam"))
            .ModifiedBy.Should().Be("Stamped Sam", "fail toward the stamped person, never toward a possible service account");
    }

    [Fact]
    public void TheModifierLink_AsksForTheAccessMode()
    {
        var query = DataverseServiceClientImpl.BuildDocumentSearchDetailsQuery([Guid.NewGuid()]);

        query.LinkEntities.Should().ContainSingle().Which.Columns.Columns.Should().Contain("accessmode");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheBuilders_LeaveTheModifierColumnOut_WhenAskedTo(bool include)
    {
        var details = DataverseServiceClientImpl.BuildDocumentSearchDetailsQuery([Guid.NewGuid()], include);
        var byRecord = DataverseServiceClientImpl.BuildDocumentsByLookupQuery("sprk_matter", Guid.NewGuid(), null, 10, include);

        details.ColumnSet.Columns.Contains(Column).Should().Be(include);
        byRecord.ColumnSet.Columns.Contains(Column).Should().Be(include);
        details.ColumnSet.Columns.Should().Contain("modifiedby");
        byRecord.ColumnSet.Columns.Should().Contain("modifiedby");
    }
}

/// <summary>Check-in, over a hand-written Dataverse Web API wire whose document PATCH can refuse the modifier bind.</summary>
public sealed class CheckInModifierColumnToleranceTests
{
    private const string NavigationBind = "sprk_ModifiedByPerson@odata.bind";
    private static readonly Guid DocumentId = Guid.Parse("3677fedc-0000-4000-8000-0000000000c1");
    private static readonly Guid VersionId = Guid.Parse("3677fedc-0000-4000-8000-0000000000c2");
    private static readonly Guid UserId = Guid.Parse("3677fedc-0000-4000-8000-0000000000c3");
    private static readonly Guid Oid = Guid.Parse("3677fedc-0000-4000-8000-0000000000c4");

    private const string UndeclaredProperty =
        "{\"error\":{\"code\":\"0x0\",\"message\":\"An undeclared property 'sprk_ModifiedByPerson' which only has property annotations in the payload but no property value was found in the payload. In OData, only declared navigation properties and declared named streams can be represented as properties without values.\"}}";

    private static ClaimsPrincipal Caller() =>
        new(new ClaimsIdentity([new Claim("oid", Oid.ToString("D")), new Claim("name", "Cy Checker")], "test"));

    private sealed class StaticCredential : TokenCredential
    {
        public override AccessToken GetToken(TokenRequestContext requestContext, CancellationToken cancellationToken) =>
            new("token", DateTimeOffset.UtcNow.AddHours(1));

        public override ValueTask<AccessToken> GetTokenAsync(TokenRequestContext requestContext, CancellationToken cancellationToken) =>
            new(GetToken(requestContext, cancellationToken));
    }

    private static (DocumentCheckoutService Sut, Wire Wire, FakeTimeProvider Clock) Service(Func<Dictionary<string, JsonElement>, HttpResponseMessage?> refuse)
    {
        var clock = new FakeTimeProvider();
        var wire = new Wire(refuse);
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Dataverse:ServiceUrl"] = "https://org.crm.dynamics.com" })
            .Build();
        var sut = new DocumentCheckoutService(
            new HttpClient(wire), null!, configuration, new StaticCredential(), new RecordOwnershipResolverDouble(),
            NullLogger<DocumentCheckoutService>.Instance, TestRecordContainerResolver.ForBusinessUnitContainers(),
            new DocumentModifierPersonAvailability(clock));
        return (sut, wire, clock);
    }

    private static HttpResponseMessage BadRequest(string body) =>
        new(HttpStatusCode.BadRequest) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private static HttpResponseMessage? RefuseTheBind(Dictionary<string, JsonElement> patch) =>
        patch.ContainsKey(NavigationBind) ? BadRequest(UndeclaredProperty) : null;

    [Fact]
    public async Task CheckIn_WhenTheModifierBindIsRefusedAsUndeclared_RetriesWithoutIt_AndTheDocumentIsCheckedIn()
    {
        var (sut, wire, _) = Service(RefuseTheBind);

        var result = await sut.CheckInAsync(DocumentId, "comment", Caller(), "corr", CancellationToken.None);

        result.Should().BeOfType<SuccessCheckInResult>();
        wire.DocumentPatches.Should().HaveCount(2);
        wire.DocumentPatches[0].Should().ContainKey(NavigationBind);
        wire.DocumentPatches[1].Should().NotContainKey(NavigationBind);
        wire.DocumentPatches[1].Should().ContainKey("sprk_CheckedInBy@odata.bind", "the rest of the check-in is written");
    }

    [Fact]
    public async Task CheckIn_AnotherRefusal_Propagates_AndIsNotRetried()
    {
        var (sut, wire, _) = Service(patch => patch.ContainsKey(NavigationBind)
            ? BadRequest("{\"error\":{\"code\":\"0x80040237\",\"message\":\"The record is being updated by another process.\"}}")
            : null);

        var act = () => sut.CheckInAsync(DocumentId, "comment", Caller(), "corr", CancellationToken.None);

        await act.Should().ThrowAsync<HttpRequestException>();
        wire.DocumentPatches.Should().ContainSingle("a refusal that does not say the column is missing is not retried");
    }

    [Fact]
    public async Task CheckIn_AfterTheRefusal_LeavesTheBindOut_UntilTheLatchExpires()
    {
        var (sut, wire, clock) = Service(RefuseTheBind);

        await sut.CheckInAsync(DocumentId, "c", Caller(), "corr", CancellationToken.None); // bind (refused), retry
        await sut.CheckInAsync(DocumentId, "c", Caller(), "corr", CancellationToken.None); // latched: no bind
        clock.Advance(TimeSpan.FromMinutes(11));
        await sut.CheckInAsync(DocumentId, "c", Caller(), "corr", CancellationToken.None); // expired: bind again

        // The expired latch asks for the bind again; the (still unmigrated) environment refuses it again and the retry lands.
        wire.DocumentPatches.Select(p => p.ContainsKey(NavigationBind)).Should().Equal(true, false, false, true, false);
    }

    private sealed class Wire(Func<Dictionary<string, JsonElement>, HttpResponseMessage?> refuse) : HttpMessageHandler
    {
        public List<Dictionary<string, JsonElement>> DocumentPatches { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = Uri.UnescapeDataString(request.RequestUri!.PathAndQuery);
            if (request.Method == HttpMethod.Get && path.Contains("systemusers?"))
            {
                return Json($"{{\"value\":[{{\"systemuserid\":\"{UserId}\"}}]}}");
            }

            if (request.Method == HttpMethod.Get && path.Contains($"sprk_documents({DocumentId})"))
            {
                return Json(
                    $"{{\"sprk_documentid\":\"{DocumentId}\",\"sprk_documentname\":\"Doc\",\"_sprk_checkedoutby_value\":\"{UserId}\"," +
                    $"\"sprk_checkedoutdate\":\"2026-12-01T00:00:00Z\",\"_sprk_currentversionid_value\":\"{VersionId}\",\"versionnumber\":3}}");
            }

            if (request.Method == HttpMethod.Patch && path.Contains($"sprk_documents({DocumentId})"))
            {
                var body = await request.Content!.ReadAsStringAsync(cancellationToken);
                var patch = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(body)!;
                if (patch.ContainsKey("sprk_checkedoutdate"))
                {
                    DocumentPatches.Add(patch);
                    if (refuse(patch) is { } refusal)
                    {
                        return refusal;
                    }
                }

                return new HttpResponseMessage(HttpStatusCode.NoContent);
            }

            return new HttpResponseMessage(HttpStatusCode.NoContent);
        }

        private static HttpResponseMessage Json(string body) =>
            new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
    }
}

/// <summary>
/// Compose (F4): every save after the first is the existing-row branch and writes app-only, so the saving person is the modifier.
/// </summary>
public sealed class ComposeSaveModifierPersonTests
{
    private const string Column = DocumentModifierPersonColumn.LogicalName;
    private static readonly Guid ExistingId = Guid.Parse("3677c0c0-0000-4000-8000-0000000000e1");
    private static readonly Guid SavingPerson = Guid.Parse("3677c0c0-0000-4000-8000-0000000000e2");

    private readonly Mock<IGenericEntityService> _dataverse = new();
    private readonly List<Dictionary<string, object>> _updates = [];

    private ComposeCreateOnSavePromoter Promoter(ICallerSystemUserResolver? resolver, DocumentModifierPersonAvailability? column = null)
    {
        _dataverse
            .Setup(d => d.RetrieveByAlternateKeyAsync("sprk_document", It.IsAny<KeyAttributeCollection>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Entity("sprk_document", ExistingId));
        var sessions = new Mock<ChatSessionManager>(
            Mock.Of<Sprk.Bff.Api.Infrastructure.Cache.ITenantCache>(), Mock.Of<IChatDataverseRepository>(),
            NullLogger<ChatSessionManager>.Instance, null!, null!);
        var resolution = new ComposeRecordResolution(sessions.Object, _dataverse.Object, NullLogger.Instance, dedupDetector: null);
        return new ComposeCreateOnSavePromoter(
            _dataverse.Object, NullLogger.Instance, dedupDetector: null, resolution, new RecordOwnershipResolverDouble(), resolver, column);
    }

    private static PromoteComposeDocumentRequest Request() => new()
    {
        DocumentSpeId = "spe-item-3677",
        SessionId = string.Empty,
        TenantId = "tenant-3677",
        DisplayName = "Draft",
        FileSize = 4096,
        FilePath = "https://contoso.sharepoint.com/draft.docx",
    };

    private static HttpContext Saver() => new DefaultHttpContext
    {
        User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("oid", Guid.NewGuid().ToString("D"))], "test")),
    };

    private static ICallerSystemUserResolver Resolver(CallerSystemUserResolution answer)
    {
        var resolver = new Mock<ICallerSystemUserResolver>();
        resolver.Setup(r => r.ResolveAsync(It.IsAny<ClaimsPrincipal?>(), It.IsAny<CancellationToken>())).ReturnsAsync(answer);
        return resolver.Object;
    }

    private void CaptureUpdates(Func<Dictionary<string, object>, Exception?>? faultFor = null) =>
        _dataverse
            .Setup(d => d.UpdateAsync("sprk_document", ExistingId, It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>()))
            .Returns((string _, Guid _, Dictionary<string, object> fields, CancellationToken _) =>
            {
                _updates.Add(new Dictionary<string, object>(fields));
                return faultFor?.Invoke(fields) is { } fault ? Task.FromException(fault) : Task.CompletedTask;
            });

    [Fact]
    public async Task ASaveOfAnExistingDocument_StampsTheSavingPersonAsTheModifier_BesideTheMetadataRefresh()
    {
        CaptureUpdates();
        var promoter = Promoter(Resolver(CallerSystemUserResolution.Resolved(SavingPerson.ToString("D"))));

        var result = await promoter.PromoteIfEphemeralAsync(Request(), Saver(), CancellationToken.None);

        result.WasCreated.Should().BeFalse();
        var update = _updates.Should().ContainSingle().Subject;
        update[Column].Should().Be(new EntityReference("systemuser", SavingPerson));
        update.Should().ContainKey(ComposeService.FileSizeAttribute);
    }

    [Fact]
    public async Task ASaveByACallerWhoDoesNotResolve_WritesNoModifier_ButStillRefreshesTheMetadata()
    {
        CaptureUpdates();
        var promoter = Promoter(Resolver(CallerSystemUserResolution.Unresolved("no-matching-systemuser")));

        await promoter.PromoteIfEphemeralAsync(Request(), Saver(), CancellationToken.None);

        var update = _updates.Should().ContainSingle().Subject;
        update.Should().NotContainKey(Column, "unresolvable -> nothing written, never the application user");
        update.Should().ContainKey(ComposeService.FileSizeAttribute);
    }

    [Fact]
    public async Task WhenTheColumnIsMissing_TheRefreshIsRepeatedWithoutIt_AndTheSaveReportsNoStaleMetadata()
    {
        CaptureUpdates(fields => fields.ContainsKey(Column)
            ? new InvalidOperationException($"Failed to update sprk_document record: 'sprk_Document' entity doesn't contain attribute with Name = '{Column}' and NameMapping = 'Logical'.")
            : null);
        var promoter = Promoter(
            Resolver(CallerSystemUserResolution.Resolved(SavingPerson.ToString("D"))), new DocumentModifierPersonAvailability(new FakeTimeProvider()));

        var result = await promoter.PromoteIfEphemeralAsync(Request(), Saver(), CancellationToken.None);

        result.MetadataRefreshFailed.Should().BeFalse("the size and path refresh still landed");
        _updates.Should().HaveCount(2);
        _updates[0].Should().ContainKey(Column);
        _updates[1].Should().NotContainKey(Column);
        _updates[1].Should().ContainKey(ComposeService.FilePathAttribute);
    }

    [Fact]
    public async Task AnotherFault_StillMarksTheMetadataRefreshAsFailed_AndIsNotRetried()
    {
        CaptureUpdates(_ => new InvalidOperationException("Failed to update sprk_document record: the record is locked."));
        var promoter = Promoter(
            Resolver(CallerSystemUserResolution.Resolved(SavingPerson.ToString("D"))), new DocumentModifierPersonAvailability(new FakeTimeProvider()));

        var result = await promoter.PromoteIfEphemeralAsync(Request(), Saver(), CancellationToken.None);

        result.MetadataRefreshFailed.Should().BeTrue();
        _updates.Should().ContainSingle();
    }

    [Fact]
    public async Task AModifierOnlyWriteThatFails_DoesNotReportStaleMetadata_BecauseNoSizeOrPathWasDue()
    {
        CaptureUpdates(_ => new InvalidOperationException("Failed to update sprk_document record: the record is locked."));
        var promoter = Promoter(
            Resolver(CallerSystemUserResolution.Resolved(SavingPerson.ToString("D"))), new DocumentModifierPersonAvailability(new FakeTimeProvider()));
        var request = new PromoteComposeDocumentRequest
        {
            DocumentSpeId = "spe-item-3677",
            SessionId = string.Empty,
            TenantId = "tenant-3677",
            DisplayName = "Draft",
        };

        var result = await promoter.PromoteIfEphemeralAsync(request, Saver(), CancellationToken.None);

        result.MetadataRefreshFailed.Should().BeFalse("only the informational modifier was written; no file metadata went stale");
        _updates.Should().ContainSingle().Which.Keys.Should().Equal(Column);
    }

    [Fact]
    public async Task ABareConstructedPromoter_WithNoResolver_WritesNoModifier()
    {
        CaptureUpdates();
        var promoter = Promoter(resolver: null);

        await promoter.PromoteIfEphemeralAsync(Request(), Saver(), CancellationToken.None);

        _updates.Should().ContainSingle().Which.Should().NotContainKey(Column);
    }
}

/// <summary>K5: a lookup that times out inside, without the caller cancelling, must not fail the change.</summary>
public sealed class DocumentModifierPersonCancellationTests
{
    private static Mock<ICallerSystemUserResolver> Throwing(Exception ex)
    {
        var resolver = new Mock<ICallerSystemUserResolver>();
        resolver.Setup(r => r.ResolveAsync(It.IsAny<ClaimsPrincipal?>(), It.IsAny<CancellationToken>())).ThrowsAsync(ex);
        return resolver;
    }

    [Fact]
    public async Task AnInnerTimeout_TheCallerDidNotCancel_RecordsNobody_AndDoesNotThrow()
    {
        var resolver = Throwing(new OperationCanceledException("the lookup's own timeout"));

        var person = await DocumentModifierPerson.ResolveAsync(resolver.Object, new ClaimsPrincipal(), NullLogger.Instance, CancellationToken.None);

        person.Should().BeNull();
    }

    [Fact]
    public async Task ATaskCanceledInnerTimeout_RecordsNobody()
    {
        var resolver = Throwing(new TaskCanceledException("HttpClient timeout"));

        var person = await DocumentModifierPerson.ResolveAsync(resolver.Object, new ClaimsPrincipal(), NullLogger.Instance, CancellationToken.None);

        person.Should().BeNull();
    }

    [Fact]
    public async Task TheCallersOwnCancellation_Propagates()
    {
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        var resolver = Throwing(new OperationCanceledException(cts.Token));

        var act = () => DocumentModifierPerson.ResolveAsync(resolver.Object, new ClaimsPrincipal(), NullLogger.Instance, cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
    }
}

/// <summary>
/// K7: the Office route resolves the signed-in caller and the version save carries that person to the metadata write
/// (<c>OfficeService</c> -> <c>CompleteVersionSaveAsync</c> -> <c>RecordNewVersionAsync</c>).
/// </summary>
public sealed class OfficeVersionSavePersonWiringTests
    : SharedHostTest<OfficeVersionSaveCallerResolverHost>, IClassFixture<OfficeVersionSaveCallerResolverHost>
{
    // bff-test-host-sharing-r1 task 034: one host for the class; each test takes a fresh world and states the caller the route
    // resolves (OfficeVersionSaveCallerResolverHost.CallerResolver), where the per-test host was derived with WithWebHostBuilder to swap it.
    public OfficeVersionSavePersonWiringTests(OfficeVersionSaveCallerResolverHost fixture)
        : base(fixture)
    {
    }

    private const string SaveContainer = "b!test-office-save-drive";
    private static readonly Guid Person = Guid.Parse("3677d0d0-0000-4000-8000-0000000000f1");
    private static readonly SaveEntityReference Target = new() { EntityType = "matter", EntityId = Guid.NewGuid() };

    private static SaveRequest VersionSaveOf(Guid existingDocumentId, byte[] bytes) => new()
    {
        ContentType = SaveContentType.Document,
        TargetEntity = Target,
        Document = new DocumentMetadata
        {
            FileName = "Brief.docx",
            ContentBase64 = Convert.ToBase64String(bytes),
            IsNewVersion = true,
            ExistingDocumentId = existingDocumentId,
        },
    };

    private sealed class FixedResolver(CallerSystemUserResolution answer) : ICallerSystemUserResolver
    {
        public Task<CallerSystemUserResolution> ResolveAsync(ClaimsPrincipal? caller, CancellationToken ct) => Task.FromResult(answer);
    }

    private async Task<UpdateDocumentRequest> SaveAVersionAsync(CallerSystemUserResolution caller)
    {
        var world = Fixture.UseNewWorld();
        var (documentId, _) = world.SeedDocument(SaveContainer, "Brief.docx", MinimalDocx.Create("draft A"), matterId: Target.EntityId);
        Fixture.CallerResolver.Set(new FixedResolver(caller));
        var client = Fixture.CreateClient();

        var response = await client.PostAsJsonAsync("/api/office/save", VersionSaveOf(documentId, MinimalDocx.Create("draft B")));

        response.StatusCode.Should().Be(HttpStatusCode.Accepted, await response.Content.ReadAsStringAsync());
        return world.DocumentUpdates.Should().ContainSingle(u => u.DocumentId == documentId.ToString("D")).Subject.Update;
    }

    [Fact]
    public async Task AVersionSave_ByAResolvedPerson_CarriesThemToTheVersionMetadataWrite()
    {
        var update = await SaveAVersionAsync(CallerSystemUserResolution.Resolved(Person.ToString("D")));

        update.ModifiedByPersonId.Should().Be(Person);
    }

    [Fact]
    public async Task AVersionSave_ByACallerWhoDoesNotResolve_RecordsNobody()
    {
        var update = await SaveAVersionAsync(CallerSystemUserResolution.Unresolved("no-matching-systemuser"));

        update.ModifiedByPersonId.Should().BeNull();
    }
}

/// <summary>
/// bff-test-host-sharing-r1 task 034: ONE Office version-save host per test class, with the signed-in caller's systemuser resolution
/// (<see cref="ICallerSystemUserResolver"/>) stated per test. It replaces the per-test
/// <c>new OfficeVersionSaveTestWebAppFactory(world).WithWebHostBuilder(... RemoveAll&lt;ICallerSystemUserResolver&gt; ...)</c> of the class that
/// takes it as its class fixture.
/// </summary>
/// <remarks>
/// The resolver is a strict <see cref="Slot{T}"/>: a request that reaches it before the test states the caller fails with
/// <see cref="SlotNotSetException"/> instead of resolving as the previous test's caller. Every test of the class states one. The world, the
/// caches and the ownership double are reset by the base shared mode (<see cref="OfficeVersionSaveTestWebAppFactory()"/>).
/// </remarks>
public sealed class OfficeVersionSaveCallerResolverHost : OfficeVersionSaveTestWebAppFactory
{
    public OfficeVersionSaveCallerResolverHost()
    {
        CallerResolver = SharedHost.CreateSlot<ICallerSystemUserResolver>();
    }

    /// <summary>The resolver the route asks who the signed-in caller is, for the current test.</summary>
    public Slot<ICallerSystemUserResolver> CallerResolver { get; }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<ICallerSystemUserResolver>();
            services.AddSingleton(CallerResolver.Proxy);
        });
    }
}
