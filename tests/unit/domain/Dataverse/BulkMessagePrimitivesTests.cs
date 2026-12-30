using System;
using System.Collections.Generic;
using System.Linq;
using System.ServiceModel;
using System.Threading.Tasks;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Moq;
using Spaarke.Dataverse;
using Xunit;

namespace Sprk.Bff.Api.Tests.Domain.Dataverse;

/// <summary>
/// Domain tests for the bulk primitives on <see cref="IGenericEntityService"/> (spaarke-data-onboarding-r1 task 013, FR-14 / NFR-09):
/// <c>CreateMultipleAsync</c>, <c>UpsertMultipleAsync</c> and <c>ExecuteMultipleContinueOnErrorAsync</c>.
///
/// <para>Same seam as <see cref="BulkUpdateTransactionTests"/> and <see cref="ExecuteTransactionTests"/>: the request is built and the
/// response or fault is mapped to per-row outcomes by pure functions on <see cref="DataverseServiceClientImpl"/>, tested directly from
/// constructed SDK responses and faults, because the <c>ServiceClient</c> is built inside the class and <c>Execute</c> cannot be
/// overridden (ADR-038 B8 / B1; no <c>IServiceClient</c> mock, B2). The I/O wrapper is three calls (build → execute → map) plus the
/// DOP read, reviewed rather than tested; live throughput and hint values are tasks 003/004.</para>
///
/// KEEP path: tests/unit/domain/** (ADR-038 — pure domain logic).
/// </summary>
public class BulkMessagePrimitivesTests
{
    private const string Table = "sprk_landingasset";
    private const string KeyColumn = "sprk_sourcekey";
    private const string RowSecret = "ROW-VALUE-7f3a";

    private const int StringLengthTooLong = unchecked((int)0x80044331);
    private const int PrivilegeDenied = unchecked((int)0x80040220);
    private const int IsvAborted = unchecked((int)0x80040265);
    private const int UnExpected = unchecked((int)0x80040216);
    private const int DuplicateKey = unchecked((int)0x80060892);
    private const int VersionMismatch = unchecked((int)0x80060882);
    private const int Throttle = -2147015902;
    private const int UnknownCode = 0x0BADC0DE;

    private static readonly Guid FirstId = Guid.Parse("11111111-0000-0000-0000-000000000001");
    private static readonly Guid SecondId = Guid.Parse("22222222-0000-0000-0000-000000000002");
    private static readonly Guid ThirdId = Guid.Parse("33333333-0000-0000-0000-000000000003");

    private static List<Entity> NewRows(int count = 3) =>
        Enumerable.Range(0, count).Select(i => new Entity(Table) { ["sprk_name"] = $"{RowSecret}-{i}" }).ToList();

    private static Entity Keyed(string key) =>
        new(Table, new KeyAttributeCollection { [KeyColumn] = key }) { ["sprk_name"] = RowSecret };

    private static FaultException<OrganizationServiceFault> Fault(int errorCode, string message, TimeSpan? retryAfter = null)
    {
        var fault = new OrganizationServiceFault { ErrorCode = errorCode, Message = message };
        if (retryAfter is { } wait)
            fault.ErrorDetails["Retry-After"] = wait;

        return new FaultException<OrganizationServiceFault>(fault, new FaultReason(message));
    }

    // ---- Builders ------------------------------------------------------------------------------------------------------------

    [Fact]
    public void BuildCreateMultipleRequest_ForThreeRows_HoldsThemInOrder_WithNoBypassParameter()
    {
        var rows = NewRows();

        var request = DataverseServiceClientImpl.BuildCreateMultipleRequest(rows, suppressFlows: false);

        request.Targets.EntityName.Should().Be(Table);
        request.Targets.Entities.Should().Equal(rows, "the rows keep their order and identity");
        request.Parameters.Keys.Should().NotContain(
            new[] { "BypassBusinessLogicExecution", "BypassCustomPluginExecution", "SuppressDuplicateDetection" },
            "ADR-002: no bypass parameter is sent by default");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void BuildCreateMultipleRequest_StopsTheCloudFlows_OnlyWhenTheCallerSaysSo(bool suppressFlows)
    {
        var parameters = DataverseServiceClientImpl.BuildCreateMultipleRequest(NewRows(), suppressFlows).Parameters;

        parameters.Contains("SuppressCallbackRegistrationExpanderJob").Should().Be(suppressFlows);
        if (suppressFlows)
        {
            parameters["SuppressCallbackRegistrationExpanderJob"].Should().Be(true);
        }
    }

    [Fact]
    public void BuildUpsertMultipleRequest_ForDistinctKeys_HoldsTheRowsInOrder()
    {
        var rows = new List<Entity> { Keyed("A-1"), Keyed("A-2") };

        var request = DataverseServiceClientImpl.BuildUpsertMultipleRequest(rows);

        request.Targets.EntityName.Should().Be(Table);
        request.Targets.Entities.Should().Equal(rows);
        request.Parameters.Keys.Should().NotContain(new[] { "BypassBusinessLogicExecution", "BypassCustomPluginExecution", "SuppressDuplicateDetection" });
    }

    [Theory]
    [InlineData("A-1", "A-1")]
    [InlineData("A-1", "a-1")]
    public void BuildUpsertMultipleRequest_ForTwoRowsSharingAKey_ThrowsBeforeAnyIo_NamingTheRowsNotTheKey(string first, string second)
    {
        var rows = new List<Entity> { Keyed(first), Keyed("B-9"), Keyed(second) };

        var act = () => DataverseServiceClientImpl.BuildUpsertMultipleRequest(rows);

        act.Should().Throw<ArgumentException>()
            .WithParameterName("targets")
            .Where(e => e.Message.Contains("index 0 and 2") && !e.Message.Contains(first, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void BuildUpsertMultipleRequest_ForARowWithoutKeys_Throws()
    {
        var act = () => DataverseServiceClientImpl.BuildUpsertMultipleRequest([Keyed("A-1"), new Entity(Table)]);

        act.Should().Throw<ArgumentException>().WithMessage("*index 1*no key attributes*");
    }

    public static TheoryData<string, List<Entity>> InvalidPayloads() => new()
    {
        { "empty", [] },
        { "over 1,000 rows", NewRows(DataverseServiceClientImpl.MaxBulkMessageRows + 1) },
        { "two tables", [new Entity(Table), new Entity("sprk_matter")] },
        { "a null row", [new Entity(Table), null!] },
    };

    [Theory]
    [MemberData(nameof(InvalidPayloads))]
    public void BuildCreateAndUpsertMultipleRequest_ForAnInvalidPayload_ThrowBeforeAnyIo(string why, List<Entity> rows)
    {
        var create = () => DataverseServiceClientImpl.BuildCreateMultipleRequest(rows, suppressFlows: false);
        var upsert = () => DataverseServiceClientImpl.BuildUpsertMultipleRequest(rows);

        create.Should().Throw<ArgumentException>(why).WithParameterName("targets");
        upsert.Should().Throw<ArgumentException>(why).WithParameterName("targets");
    }

    [Fact]
    public void BuildCreateMultipleRequest_ForExactly1000Rows_IsAccepted()
    {
        var request = DataverseServiceClientImpl.BuildCreateMultipleRequest(NewRows(DataverseServiceClientImpl.MaxBulkMessageRows), suppressFlows: false);

        request.Targets.Entities.Should().HaveCount(1000);
    }

    [Fact]
    public void BuildExecuteMultipleRequest_ContinuesOnError_ReturnsResponses_AndKeepsOrder()
    {
        var requests = new List<OrganizationRequest>
        {
            new CreateRequest { Target = new Entity(Table) },
            new UpsertRequest { Target = Keyed("A-1") },
            new UpdateRequest { Target = new Entity(Table, ThirdId) },
        };

        var batch = DataverseServiceClientImpl.BuildExecuteMultipleContinueOnErrorRequest(requests, out var table);

        table.Should().Be(Table);
        batch.Settings.ContinueOnError.Should().BeTrue();
        batch.Settings.ReturnResponses.Should().BeTrue("each row's outcome is read from its response");
        batch.Requests.Should().Equal(requests);
        batch.Parameters.Keys.Should().NotContain(new[] { "BypassBusinessLogicExecution", "BypassCustomPluginExecution", "SuppressDuplicateDetection" });
    }

    public static TheoryData<string, List<OrganizationRequest>> InvalidBatches() => new()
    {
        { "empty", [] },
        { "over 1,000 requests", Enumerable.Range(0, 1001).Select(_ => (OrganizationRequest)new CreateRequest { Target = new Entity(Table) }).ToList() },
        { "two tables", [new CreateRequest { Target = new Entity(Table) }, new CreateRequest { Target = new Entity("sprk_matter") }] },
        { "a delete", [new DeleteRequest { Target = new EntityReference(Table, FirstId) }] },
        { "a nested transaction", [new ExecuteTransactionRequest { Requests = new OrganizationRequestCollection() }] },
        { "no target", [new CreateRequest()] },
    };

    [Theory]
    [MemberData(nameof(InvalidBatches))]
    public void BuildExecuteMultipleRequest_ForAnInvalidBatch_ThrowsBeforeAnyIo(string why, List<OrganizationRequest> requests)
    {
        var act = () => DataverseServiceClientImpl.BuildExecuteMultipleContinueOnErrorRequest(requests, out _);

        act.Should().Throw<ArgumentException>(why).WithParameterName("requests");
    }

    [Theory]
    [InlineData("BypassBusinessLogicExecution")]
    [InlineData("BypassCustomPluginExecution")]
    [InlineData("SuppressDuplicateDetection")]
    [InlineData("bypasscustompluginexecution")]
    [InlineData("SUPPRESSDUPLICATEDETECTION")]
    public void BuildExecuteMultipleRequest_ForAnInnerRequestCarryingABypassParameter_Throws_NamingTheIndexAndParameter(string key)
    {
        var smuggler = new UpdateRequest { Target = new Entity(Table, ThirdId) };
        smuggler.Parameters[key] = true;
        var requests = new List<OrganizationRequest>
        {
            new CreateRequest { Target = new Entity(Table) },
            smuggler,
        };

        var act = () => DataverseServiceClientImpl.BuildExecuteMultipleContinueOnErrorRequest(requests, out _);

        act.Should().Throw<ArgumentException>().WithParameterName("requests")
            .Which.Message.Should().Contain("index 1").And.ContainEquivalentOf(key);
    }

    [Fact]
    public void BuildExecuteMultipleRequest_ForCleanInnerRequests_DoesNotThrow()
    {
        var clean = new CreateRequest { Target = new Entity(Table) };
        clean.Parameters["SomeOtherParameter"] = "x";

        var act = () => DataverseServiceClientImpl.BuildExecuteMultipleContinueOnErrorRequest([clean], out _);

        act.Should().NotThrow();
    }

    // ---- Success mapping ------------------------------------------------------------------------------------------------------

    [Fact]
    public void MapCreateMultipleResponse_ForThreeIds_IsThreeCreatedRowsInInputOrder_EachWithItsId()
    {
        var response = new CreateMultipleResponse();
        response.Results["Ids"] = new[] { FirstId, SecondId, ThirdId };

        var result = DataverseServiceClientImpl.MapCreateMultipleResponse(Table, 3, response);

        result.Rows.Should().Equal(
            new BulkRowOutcome(0, BulkRowOutcomeKind.Created, FirstId),
            new BulkRowOutcome(1, BulkRowOutcomeKind.Created, SecondId),
            new BulkRowOutcome(2, BulkRowOutcomeKind.Created, ThirdId));
        result.MessageName.Should().Be("CreateMultiple");
        result.RequestFaultCode.Should().BeNull();
        result.RequestRolledBack.Should().BeFalse();
        result.OutcomeUnknown.Should().BeFalse();
    }

    [Fact]
    public void MapCreateMultipleResponse_WhenTheIdsDoNotMatchTheRows_ReportsNoRowCreated_OutcomeUnknown()
    {
        var response = new CreateMultipleResponse();
        response.Results["Ids"] = new[] { FirstId, SecondId };

        var result = DataverseServiceClientImpl.MapCreateMultipleResponse(Table, 3, response);

        result.Rows.Should().OnlyContain(r => r.Kind == BulkRowOutcomeKind.Failed && r.FaultCode == BulkFaultCodes.OutcomeUnknown);
        result.OutcomeUnknown.Should().BeTrue();
        result.CreatedCount.Should().Be(0, "a row Dataverse's answer cannot be matched to is never reported created");
    }

    [Fact]
    public void MapUpsertMultipleResponse_ForRecordCreatedTrueThenFalse_IsCreatedThenUpdated()
    {
        var response = new UpsertMultipleResponse();
        ((OrganizationResponse)response).Results["Results"] = new[] { Upserted(FirstId, created: true), Upserted(SecondId, created: false) };

        var result = DataverseServiceClientImpl.MapUpsertMultipleResponse(Table, 2, response);

        result.Rows.Should().Equal(
            new BulkRowOutcome(0, BulkRowOutcomeKind.Created, FirstId),
            new BulkRowOutcome(1, BulkRowOutcomeKind.Updated, SecondId));
        result.CreatedCount.Should().Be(1);
        result.UpdatedCount.Should().Be(1);
    }

    [Fact]
    public void MapExecuteMultipleResponse_WhenRow2Of3Faults_RowsOneAndThreeSucceed_AndRowTwoCarriesTheFault()
    {
        var requests = new List<OrganizationRequest>
        {
            new CreateRequest { Target = new Entity(Table) },
            new CreateRequest { Target = new Entity(Table) },
            new UpsertRequest { Target = Keyed("A-3") },
        };
        var created = new CreateResponse();
        created.Results["id"] = FirstId;
        var response = Batch(
            new ExecuteMultipleResponseItem { RequestIndex = 0, Response = created },
            new ExecuteMultipleResponseItem
            {
                RequestIndex = 1,
                Fault = new OrganizationServiceFault { ErrorCode = -2147220891, Message = "A validation error" },
            },
            new ExecuteMultipleResponseItem { RequestIndex = 2, Response = Upserted(ThirdId, created: false) });

        var result = DataverseServiceClientImpl.MapExecuteMultipleResponse(Table, requests, response);

        result.Rows.Should().Equal(
            new BulkRowOutcome(0, BulkRowOutcomeKind.Created, FirstId),
            new BulkRowOutcome(1, BulkRowOutcomeKind.Failed, null, BulkFaultCodes.RowFaulted, -2147220891, "A validation error"),
            new BulkRowOutcome(2, BulkRowOutcomeKind.Updated, ThirdId));
        result.RequestFaultCode.Should().BeNull("one faulted row does not fail the continue-on-error request");
        result.RequestRolledBack.Should().BeFalse();
    }

    [Fact]
    public void MapExecuteMultipleResponse_ForAnUpdate_IsUpdatedWithTheTargetId_AndARowWithoutResponse_IsNotSent()
    {
        var requests = new List<OrganizationRequest>
        {
            new UpdateRequest { Target = new Entity(Table, SecondId) },
            new CreateRequest { Target = new Entity(Table) },
        };
        var response = Batch(new ExecuteMultipleResponseItem { RequestIndex = 0, Response = new UpdateResponse() });

        var result = DataverseServiceClientImpl.MapExecuteMultipleResponse(Table, requests, response);

        result.Rows[0].Should().Be(new BulkRowOutcome(0, BulkRowOutcomeKind.Updated, SecondId));
        result.Rows[1].Kind.Should().Be(BulkRowOutcomeKind.NotSent);
        result.Rows[1].FaultCode.Should().Be(BulkFaultCodes.NoResponse);
    }

    [Fact]
    public void MapExecuteMultipleResponse_ForAResponseOfTheWrongKind_IsNeverReportedWritten()
    {
        var requests = new List<OrganizationRequest> { new CreateRequest { Target = new Entity(Table) } };
        var response = Batch(new ExecuteMultipleResponseItem { RequestIndex = 0, Response = new UpdateResponse() });

        var result = DataverseServiceClientImpl.MapExecuteMultipleResponse(Table, requests, response);

        result.Rows.Single().Kind.Should().Be(BulkRowOutcomeKind.Failed);
        result.Rows.Single().FaultCode.Should().Be(BulkFaultCodes.OutcomeUnknown);
    }

    /// <summary>A fault that is not about the row's own data wins wherever it stands in the chain; a data fault counts when every
    /// other fault is one too or says nothing (no code, <c>UnExpected</c>).</summary>
    [Theory]
    [InlineData(StringLengthTooLong, new[] { StringLengthTooLong })]
    [InlineData(StringLengthTooLong, new[] { UnExpected, StringLengthTooLong })]
    [InlineData(StringLengthTooLong, new[] { 0, UnExpected, StringLengthTooLong })]
    [InlineData(StringLengthTooLong, new[] { StringLengthTooLong, UnExpected })]
    [InlineData(PrivilegeDenied, new[] { StringLengthTooLong, PrivilegeDenied })]
    [InlineData(PrivilegeDenied, new[] { PrivilegeDenied, StringLengthTooLong })]
    [InlineData(PrivilegeDenied, new[] { UnExpected, StringLengthTooLong, PrivilegeDenied })]
    [InlineData(IsvAborted, new[] { IsvAborted, StringLengthTooLong })]
    [InlineData(UnknownCode, new[] { StringLengthTooLong, UnknownCode })]
    [InlineData(Throttle, new[] { StringLengthTooLong, Throttle })]
    [InlineData(Throttle, new[] { PrivilegeDenied, DuplicateKey, Throttle })]
    [InlineData(DuplicateKey, new[] { StringLengthTooLong, DuplicateKey })]
    [InlineData(DuplicateKey, new[] { IsvAborted, DuplicateKey })]
    [InlineData(VersionMismatch, new[] { UnExpected, VersionMismatch })]
    [InlineData(UnExpected, new[] { UnExpected })]
    [InlineData(0, new[] { 0 })]
    public void MapExecuteMultipleResponse_ForAFaultWithInnerFaults_CarriesTheCodeAndTextOfTheDecidingOne(int expected, int[] chain)
    {
        var fault = chain.Reverse().Aggregate(
            (OrganizationServiceFault?)null,
            (inner, code) => new OrganizationServiceFault { ErrorCode = code, Message = $"Text of {code}", InnerFault = inner });
        var requests = new List<OrganizationRequest> { new CreateRequest { Target = new Entity(Table) } };

        var result = DataverseServiceClientImpl.MapExecuteMultipleResponse(
            Table, requests, Batch(new ExecuteMultipleResponseItem { RequestIndex = 0, Fault = fault }));

        result.Rows.Should().Equal(
            new BulkRowOutcome(0, BulkRowOutcomeKind.Failed, null, BulkFaultCodes.RowFaulted, expected, $"Text of {expected}"));
    }

    // ---- Failure mapping ------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("CreateMultiple")]
    [InlineData("UpsertMultiple")]
    public void MapBulkMessageFailure_ForAStandardTableFault_FailsEveryRow_AndSaysTheRequestRolledBack(string message)
    {
        var failure = Fault(-2147220891, "A validation error");

        var result = DataverseServiceClientImpl.MapBulkMessageFailure(message, Table, 3, transactional: true, failure);

        result.Rows.Should().HaveCount(3).And.OnlyContain(r =>
            r.Kind == BulkRowOutcomeKind.Failed && r.FaultCode == BulkFaultCodes.BulkRequestFaulted
            && r.ErrorCode == -2147220891 && r.Message == "A validation error");
        result.Rows.Select(r => r.Index).Should().Equal(0, 1, 2);
        result.CreatedCount.Should().Be(0);
        result.UpdatedCount.Should().Be(0);
        result.RequestRolledBack.Should().BeTrue();
        result.RequestFaultCode.Should().Be(BulkFaultCodes.BulkRequestFaulted);
        result.OutcomeUnknown.Should().BeFalse();
    }

    /// <summary>Task 014 review F2: a duplicate key may be the row an earlier attempt of the same create wrote before its reply was
    /// lost, so the rows' state is unknown — never "rolled back", which would invite a blind re-create.</summary>
    [Theory]
    [InlineData("CreateMultiple", -2147220937)]
    [InlineData("CreateMultiple", -2147088238)]
    [InlineData("UpsertMultiple", -2147012606)]
    public void MapBulkMessageFailure_ForADuplicateKeyFault_IsOutcomeUnknown_NotRolledBack(string message, int errorCode)
    {
        var duplicate = new OrganizationServiceFault { ErrorCode = errorCode, Message = "Duplicate key" };
        var failure = new FaultException<OrganizationServiceFault>(
            new OrganizationServiceFault { ErrorCode = -2147220970, Message = "Outer", InnerFault = duplicate }, new FaultReason("Outer"));

        var result = DataverseServiceClientImpl.MapBulkMessageFailure(message, Table, 2, transactional: true, failure);

        result.RequestRolledBack.Should().BeFalse();
        result.OutcomeUnknown.Should().BeTrue();
        result.RequestFaultCode.Should().Be(BulkFaultCodes.OutcomeUnknown);
        result.Rows.Should().HaveCount(2).And.OnlyContain(r =>
            r.Kind == BulkRowOutcomeKind.Failed && r.FaultCode == BulkFaultCodes.OutcomeUnknown && r.ErrorCode == errorCode);
    }

    [Fact]
    public void MapBulkMessageFailure_ForAnUnsupportedMessageFault_HasItsOwnStableCode_EvenWhenWrapped()
    {
        var fault = Fault(-2147220970,
            "The 'CreateMultiple' method does not support entities of type 'account'. MessageProcessorCache returned MessageProcessor.Empty.");
        var wrapped = new InvalidOperationException("SDK wrapper", fault);

        var result = DataverseServiceClientImpl.MapBulkMessageFailure("CreateMultiple", "account", 2, transactional: true, wrapped);

        result.RequestFaultCode.Should().Be(BulkFaultCodes.MessageNotSupported);
        result.Rows.Should().OnlyContain(r => r.Kind == BulkRowOutcomeKind.Failed && r.FaultCode == BulkFaultCodes.MessageNotSupported);
        result.RequestRolledBack.Should().BeTrue("nothing of an unsupported request was applied");
    }

    [Fact]
    public void MapBulkMessageFailure_ForAServiceProtectionFault_IsNotSent_AndRecordsTheRetryAfter()
    {
        var failure = Fault(-2147015903, "Combined execution time of incoming requests exceeded limit", TimeSpan.FromSeconds(42));

        var result = DataverseServiceClientImpl.MapBulkMessageFailure("UpsertMultiple", Table, 2, transactional: true, failure);

        result.Rows.Should().OnlyContain(r => r.Kind == BulkRowOutcomeKind.NotSent && r.FaultCode == BulkFaultCodes.Throttled);
        result.RetryAfterWaits.Should().Equal(TimeSpan.FromSeconds(42));
        result.RetryAfterTotal.Should().Be(TimeSpan.FromSeconds(42));
        result.RequestRolledBack.Should().BeFalse();
        result.OutcomeUnknown.Should().BeFalse("service protection refuses a request before it runs");
    }

    [Fact]
    public void MapBulkMessageFailure_WithoutAnyFault_IsOutcomeUnknown_NeverRolledBackOrWritten()
    {
        var result = DataverseServiceClientImpl.MapBulkMessageFailure(
            "CreateMultiple", Table, 2, transactional: true, new TimeoutException("The request channel timed out"));

        result.OutcomeUnknown.Should().BeTrue();
        result.RequestRolledBack.Should().BeFalse("a timeout can land after the commit");
        result.Rows.Should().OnlyContain(r => r.Kind == BulkRowOutcomeKind.Failed && r.FaultCode == BulkFaultCodes.OutcomeUnknown);
    }

    [Fact]
    public void MapBulkMessageFailure_ForAWholeExecuteMultipleFault_IsOutcomeUnknown_BecauseTheBatchIsNotTransactional()
    {
        var result = DataverseServiceClientImpl.MapBulkMessageFailure(
            "ExecuteMultiple", Table, 2, transactional: false, Fault(-2147220891, "Generic failure"));

        result.OutcomeUnknown.Should().BeTrue();
        result.RequestRolledBack.Should().BeFalse();
        result.Rows.Should().OnlyContain(r => r.Kind == BulkRowOutcomeKind.Failed && r.FaultCode == BulkFaultCodes.OutcomeUnknown);
    }

    // ---- Throttling facts, DOP hint and logs ------------------------------------------------------------------------------------

    [Theory]
    [InlineData(0, null)]
    [InlineData(-1, null)]
    [InlineData(24, 24)]
    public void NormaliseDegreesOfParallelism_KeepsOnlyAPositiveHint(int hint, int? expected)
    {
        DataverseServiceClientImpl.NormaliseDegreesOfParallelism(hint).Should().Be(expected);
    }

    [Fact]
    public void LogBulkMessageResult_WritesCountsCodesDurationsAndTheHint_ButNoRowValueOrFaultText()
    {
        var failure = Fault(-2147015902, $"Number of requests exceeded the limit for {RowSecret}", TimeSpan.FromSeconds(5));
        var result = DataverseServiceClientImpl.MapBulkMessageFailure("CreateMultiple", Table, 2, transactional: true, failure) with
        {
            RecommendedDegreesOfParallelism = 16,
            Elapsed = TimeSpan.FromMilliseconds(1234),
        };
        var logger = new CapturingLogger();

        DataverseServiceClientImpl.LogBulkMessageResult(logger, result);

        var line = logger.Lines.Should().ContainSingle().Subject;
        line.Should().Contain("CreateMultiple").And.Contain(Table).And.Contain(BulkFaultCodes.Throttled)
            .And.Contain("1234").And.Contain("5000").And.Contain("DOP 16");
        line.Should().NotContain(RowSecret, "a fault text can quote row values and is never logged (NFR-07)");
        logger.Exceptions.Should().BeEmpty("an exception's message can quote row values");
    }

    // ---- Default interface bodies -------------------------------------------------------------------------------------------

    [Fact]
    public async Task ASubstituteThatDoesNotModelBulkMessages_FailsLoudly_ForEachPrimitive()
    {
        // CallBase runs the interface's default body: the contract for any fake that does not override the method.
        var substitute = new Mock<IGenericEntityService> { CallBase = true };

        var create = async () => await substitute.Object.CreateMultipleAsync(NewRows(), suppressFlows: false);
        var upsert = async () => await substitute.Object.UpsertMultipleAsync([Keyed("A-1")]);
        var batch = async () => await substitute.Object.ExecuteMultipleContinueOnErrorAsync([new CreateRequest { Target = new Entity(Table) }]);

        await create.Should().ThrowAsync<NotSupportedException>().WithMessage("*CreateMultipleAsync*DataverseServiceClientImpl*");
        await upsert.Should().ThrowAsync<NotSupportedException>().WithMessage("*UpsertMultipleAsync*DataverseServiceClientImpl*");
        await batch.Should().ThrowAsync<NotSupportedException>().WithMessage("*ExecuteMultipleContinueOnErrorAsync*DataverseServiceClientImpl*");
    }

    // ---- Helpers --------------------------------------------------------------------------------------------------------------

    private static UpsertResponse Upserted(Guid id, bool created)
    {
        var response = new UpsertResponse();
        response.Results["RecordCreated"] = created;
        response.Results["Target"] = new EntityReference(Table, id);
        return response;
    }

    private static ExecuteMultipleResponse Batch(params ExecuteMultipleResponseItem[] items)
    {
        var collection = new ExecuteMultipleResponseItemCollection();
        collection.AddRange(items);
        var response = new ExecuteMultipleResponse();
        response.Results["Responses"] = collection;
        response.Results["IsFaulted"] = items.Any(i => i.Fault is not null);
        return response;
    }

    private sealed class CapturingLogger : ILogger
    {
        public List<string> Lines { get; } = [];
        public List<Exception> Exceptions { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            Lines.Add(formatter(state, exception));
            if (exception is not null)
                Exceptions.Add(exception);
        }
    }
}
