using System.Data;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Query;
using Moq;
using Spaarke.Core.Auth;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Services.Ai.Membership;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Finance;
using Sprk.Bff.Api.Services.Finance.Files;
using Sprk.Bff.Api.Services.Finance.Models;
using Sprk.Bff.Api.Services.Signals;
using Sprk.Bff.Api.Tests.Finance.Files;
using Sprk.Bff.Api.Tests.Services.Finance;
using Sprk.Bff.Api.Tests.Services.Signals;
using FinAuth = Sprk.Bff.Api.Tests.Api.Finance.FinanceEndpointsAuthorizationContractTests;

namespace Sprk.Bff.Api.Tests.DataMutation.Ebilling;

/// <summary>
/// ebilling-r1 task 150: an in-memory Dataverse and file store for the AP export tests. The REAL <see cref="ApExportService"/>,
/// <see cref="ApExportAuthorization"/>, <see cref="StoredFileService"/> (over the in-memory blob gateway, as the 090 tests build it) and mapping run over
/// it, so a test asserts the stored state (rows, row versions, files, bytes), not the calls made. Substitution is at the seams: Dataverse
/// (<see cref="IGenericEntityService"/>), the blob gateway, the caller-rights data source and the privilege probe, the lifecycle service
/// (a stand-in that moves the row and can be told to fail), the ownership resolver and the settings reader.
/// </summary>
internal sealed class ApExportWorld
{
    public const string CallerToken = "caller-bearer-token";
    public static readonly Guid CallerSystemUser = Guid.Parse("15000000-0000-4000-8000-0000000000a1");
    public static readonly Guid FirmId = Guid.Parse("15000000-0000-4000-8000-0000000000f1");
    public static readonly Guid ApproverContact = Guid.Parse("15000000-0000-4000-8000-0000000000c1");
    public static readonly Guid TeamId = Guid.Parse("15000000-0000-4000-8000-0000000000e1");
    public static readonly Guid Tenant = Guid.Parse("15000000-0000-4000-8000-0000000000d1");

    public ExportDataverse Dataverse { get; } = new();
    public InMemoryBlobGateway Gateway { get; } = new();
    public FinAuth.RecordingAccessDataSource Access { get; } = new();
    public FinAuth.RecordingPrivilegeProbe Probe { get; } = new();
    public Mock<IRecordOwnershipResolver> Owners { get; } = new(MockBehavior.Strict);
    public List<RecordOwnershipContext> OwnerQuestions { get; } = [];
    public Mock<IEbillingSettingsReader> Settings { get; } = new();
    public WorldLifecycle Lifecycle { get; }
    public StoredFileBlobs Blobs { get; }
    public StoredFileService Files { get; }
    public ApExportAuthorization Authorization { get; }
    public ApExportService Service { get; }

    /// <summary>Task 165b-3 part B: the Decision Record writer's harness, whose WhoAmI answers the writer identity
    /// (<see cref="DecisionRecordWriterTests.WriterUser"/>) or, with <c>WhoAmIFault</c> set, faults. The export reads only that identity from it.</summary>
    public DecisionRecordWriterTests.Harness Writer { get; } = new();

    /// <summary>Task 165b-3 part B: the export's log lines (level, rendered message).</summary>
    public ApprovalListLogger<ApExportService> Log { get; } = new();

    /// <summary>When set, the settings mapping JSON (null = the D-56 default).</summary>
    public string? MappingJson { get; set; }

    public bool OwnerRefused { get; set; }

    public bool OwnerThrows { get; set; }

    /// <summary>
    /// The acting user sits in the ROOT business unit (a System Administrator whose systemuser is in the root unit, dev 2026-11-03). Default false: the
    /// caller is in a customer business unit (BU1), where the restricted-content owner team resolves.
    /// </summary>
    public bool CallerInRootBusinessUnit { get; set; }

    /// <summary>
    /// A scripted owner answer (question, how many questions were asked before it, this one included): a non-null answer is returned as is, and it may
    /// throw. Null falls through to <see cref="OwnerThrows"/> / <see cref="CallerInRootBusinessUnit"/> / <see cref="OwnerRefused"/>.
    /// </summary>
    public Func<RecordOwnershipContext, int, RecordOwnerResolution?>? OwnerAnswer { get; set; }

    public InvoiceContextService.InvoiceCaller Caller { get; } = new("caller-oid", CallerToken);

    public ApExportWorld(bool fileStoreConfigured = true)
    {
        Gateway.Now = new DateTimeOffset(2026, 10, 30, 12, 0, 0, TimeSpan.Zero);
        Blobs = new StoredFileBlobs(fileStoreConfigured ? Gateway : null, fileStoreConfigured ? Tenant : Guid.Empty, malwareScanningEnabled: true,
            NullLogger.Instance, timeProvider: new GatewayClock(Gateway));
        Owners.Setup(o => o.ResolveOwnerAsync(It.IsAny<RecordOwnershipContext>(), It.IsAny<CancellationToken>()))
            .Callback((RecordOwnershipContext context, CancellationToken _) => OwnerQuestions.Add(context))
            .Returns((RecordOwnershipContext context, CancellationToken _) =>
            {
                if (OwnerAnswer?.Invoke(context, OwnerQuestions.Count) is { } scripted)
                {
                    return Task.FromResult(scripted);
                }

                if (OwnerThrows)
                {
                    throw new InvalidOperationException("resolver down");
                }

                // The resolver's own contract for a hard-deny row (RecordOwnershipResolver.OrdinaryExitAsync): a caller in the ROOT business unit has no
                // customer business unit, so the restricted-content owner team refuses (AnswerIsRootBusinessUnit); the ordinary question (the batch's) is
                // still answered with the unit's default team, which is how dev's batch was created in the root unit before the file refused.
                if (CallerInRootBusinessUnit && RecordOwnershipResolver.IsRestrictedContentTable(context.ChildEntityLogicalName))
                {
                    return Task.FromResult(RecordOwnerResolution.Refused(
                        RecordOwnerRefusal.RestrictedContentOwnerTeamUnresolved, "the restricted-content owner team cannot be used (AnswerIsRootBusinessUnit)"));
                }

                return Task.FromResult(OwnerRefused ? RecordOwnerResolution.Refused("record_owner_test_refusal", "test refusal") : RecordOwnerResolution.Owned(TeamId));
            });
        Settings.Setup(s => s.GetAsync(It.IsAny<CancellationToken>()))
            .Returns(() => Task.FromResult(new EbillingSettings { ApExportMappingJson = MappingJson }));
        Lifecycle = new WorldLifecycle(Dataverse);
        Files = new StoredFileService(Dataverse.Service, Blobs, new RecordingRightsProbe(), Owners.Object,
            Microsoft.Extensions.DependencyInjection.ServiceCollectionContainerBuilderExtensions.BuildServiceProvider(new Microsoft.Extensions.DependencyInjection.ServiceCollection()),
            Sprk.Bff.Api.Tests.TestInfrastructure.TestLandingColumns.AllPresent(), NullLogger<StoredFileService>.Instance);
        Authorization = new ApExportAuthorization(
            new AuthorizationService(Access, Array.Empty<IAuthorizationRule>(), NullLogger<AuthorizationService>.Instance), Probe,
            NullLogger<ApExportAuthorization>.Instance);
        var recorder = new BillingDecisionRecorder(Writer.Writer, new Mock<IIdentityNormalizationService>().Object, NullLogger<BillingDecisionRecorder>.Instance);
        Service = new ApExportService(
            Dataverse.Service, Lifecycle, Settings.Object, Authorization, Files, Blobs, Owners.Object, recorder, Log);

        Dataverse.Put(new Entity("sprk_organization", FirmId) { ["sprk_organizationname"] = "Acme Law LLP" });
        Dataverse.Put(new Entity("contact", ApproverContact) { ["fullname"] = "Pat Approver" });
    }

    /// <summary>The caller holds Create on the batch table and the decide right (Read + Write) on every invoice so far added.</summary>
    public void GrantEverything()
    {
        Probe.Hold(ApExportAuthorization.CreateBatchPrivilege);
        foreach (var id in Dataverse.IdsOf("sprk_invoice"))
        {
            Access.Grant("sprk_invoices", id, AccessRights.Read | AccessRights.Write);
        }
    }

    /// <summary>Adds an invoice (default: Approved, no batch) with one approval and <paramref name="lines"/> lines, and returns it. Task 165b-3 part B:
    /// with <paramref name="approveRecord"/> (the default) an invoice in Approved, Sent to AP or Paid also gets the approve Decision Record the writer
    /// identity created (<see cref="AddApproveRecord"/>), as every approved invoice on dev has.</summary>
    public Entity AddInvoice(
        string number, int status = InvoiceStatusCodes.Approved, decimal approved = 900m, int lines = 2, bool grant = true, Guid? batch = null,
        bool approveRecord = true)
    {
        var id = Guid.NewGuid();
        var invoice = new Entity("sprk_invoice", id)
        {
            ["statuscode"] = new OptionSetValue(status),
            ["statecode"] = new OptionSetValue(InvoiceStatusCodes.StateCodeOf(StatusOf(status))),
            ["sprk_invoicenumber"] = number,
            ["sprk_trackingnumber"] = number + ".1",
            ["sprk_invoicedate"] = new DateTime(2026, 9, 30, 0, 0, 0, DateTimeKind.Utc),
            ["sprk_billingperiodstart"] = new DateTime(2026, 9, 1, 0, 0, 0, DateTimeKind.Utc),
            ["sprk_billingperiodend"] = new DateTime(2026, 9, 30, 0, 0, 0, DateTimeKind.Utc),
            ["sprk_currency"] = "USD",
            // Task 165b-2: the billed total is the requested approved total (no line is decided, so the calculator derives approved = billed); the five
            // derived totals are stored from the lines below (StoreTotalsFromLines), as the totals service stores them.
            ["sprk_totalamount"] = new Money(approved),
            ["sprk_vendororg"] = new EntityReference("sprk_organization", FirmId),
            ["sprk_matter"] = new EntityReference("sprk_matter", Guid.NewGuid()),
            ["sprk_regardingrecordnumber"] = "M-1001",
            ["sprk_regardingrecordname"] = "Smith v. Jones, et al.",
        };
        if (batch is { } b)
        {
            invoice["sprk_billingexport"] = new EntityReference("sprk_billingexport", b);
        }

        Dataverse.Put(invoice);
        for (var i = 1; i <= lines; i++)
        {
            Dataverse.Put(new Entity("sprk_billingevent", Guid.NewGuid())
            {
                ["sprk_invoice"] = new EntityReference("sprk_invoice", id),
                ["sprk_linesequence"] = i,
                ["sprk_eventdate"] = new DateTime(2026, 9, 10 + i, 0, 0, 0, DateTimeKind.Utc),
                ["sprk_costtype"] = new OptionSetValue(100000000),
                ["sprk_timekeeper"] = "T. Keeper",
                ["sprk_quantity"] = 1.5m * i,
                ["sprk_rate"] = new Money(300m),
                ["sprk_amount"] = new Money(450m * i),
                ["sprk_taskcodeasbilled"] = "L110",
            });
        }

        StoreTotalsFromLines(id);
        Dataverse.Put(new Entity("sprk_invoiceapproval", Guid.NewGuid())
        {
            ["sprk_invoice"] = new EntityReference("sprk_invoice", id),
            ["sprk_approvalstatus"] = new OptionSetValue(100000001),
            ["sprk_decidedby"] = new EntityReference("contact", ApproverContact),
            ["sprk_decidedon"] = new DateTime(2026, 10, 20, 15, 0, 0, DateTimeKind.Utc),
        });
        if (grant)
        {
            Access.Grant("sprk_invoices", id, AccessRights.Read | AccessRights.Write);
        }

        if (approveRecord && status is InvoiceStatusCodes.Approved or InvoiceStatusCodes.SentToAp or InvoiceStatusCodes.Paid)
        {
            AddApproveRecord(invoice);
        }

        return invoice;
    }

    /// <summary>Task 165b-3 part B: an approve Decision Record regarding <paramref name="invoice"/>, as Dataverse stores it: <c>createdby</c> is
    /// <paramref name="createdBy"/> (default the writer identity) and <c>createdonbehalfby</c> is <paramref name="onBehalfBy"/> (default empty).
    /// Fix round (uac-r2 F1): its <c>sprk_steps</c> carries the key the writer gives the approval of the invoice's portion
    /// (<see cref="ApprovalKeyOf"/>), or <paramref name="reviewId"/> when given.</summary>
    public Entity AddApproveRecord(Entity invoice, Guid? createdBy = null, Guid? onBehalfBy = null, Guid? reviewId = null)
    {
        var record = new Entity("sprk_decisionrecord", Guid.NewGuid())
        {
            ["sprk_regardinginvoice"] = new EntityReference("sprk_invoice", invoice.Id),
            ["sprk_actioncode"] = "approve-invoice",
            ["createdby"] = new EntityReference("systemuser", createdBy ?? DecisionRecordWriterTests.WriterUser),
            ["sprk_steps"] = $"{{\"reviewId\":\"{reviewId ?? ApprovalKeyOf(invoice):D}\",\"steps\":[{{\"code\":\"approve-invoice\"}}]}}",
        };
        if (onBehalfBy is { } behalf)
        {
            record["createdonbehalfby"] = new EntityReference("systemuser", behalf);
        }

        Dataverse.Put(record);
        return record;
    }

    /// <summary>The approve record's key for <paramref name="invoice"/>'s one portion: <see cref="BillingDecisionKey.IdOf"/>(<c>sprk_invoice</c>, invoice,
    /// <see cref="InvoiceApprovalService.DecisionIdFor"/>(portion)), as the Decision Record writer stores it.</summary>
    public Guid ApprovalKeyOf(Entity invoice)
    {
        var portion = Dataverse.RowsOf("sprk_invoiceapproval").Single(r => r.GetAttributeValue<EntityReference>("sprk_invoice")?.Id == invoice.Id);
        return BillingDecisionKey.IdOf("sprk_invoice", invoice.Id, InvoiceApprovalService.DecisionIdFor(portion.Id));
    }

    /// <summary>Adds one more line to <paramref name="invoice"/> (cost type: Fee 100000000, Expense 100000001, Adjustment 100000002; state: 0 Active, 1 Inactive).</summary>
    public Entity AddLine(
        Entity invoice, int costType, decimal amount, int sequence, int? state = null, int? status = null, decimal? approvedAmount = null,
        Guid? id = null, string? extraction = null)
    {
        var line = new Entity("sprk_billingevent", id ?? Guid.NewGuid())
        {
            ["sprk_invoice"] = new EntityReference("sprk_invoice", invoice.Id),
            ["sprk_linesequence"] = sequence,
            ["sprk_eventdate"] = new DateTime(2026, 9, 20, 0, 0, 0, DateTimeKind.Utc),
            ["sprk_costtype"] = new OptionSetValue(costType),
            ["sprk_amount"] = new Money(amount),
        };
        if (state is { } s)
        {
            line["statecode"] = new OptionSetValue(s);
        }

        if (status is { } st)
        {
            line["sprk_linestatus"] = new OptionSetValue(st);
        }

        if (approvedAmount is { } approved)
        {
            line["sprk_approvedamount"] = new Money(approved);
        }

        if (extraction is not null)
        {
            line["sprk_extractionconfidence"] = extraction;
        }

        if (costType == (int)InvoiceLineCostType.Adjustment)
        {
            // Task 165b-2: an Adjustment line as the adjustment service writes it: a Fixed adjustment whose value is its computed amount, so the
            // calculator accepts it (a line with no method or value is refused) and the stored totals derive from the lines.
            line["sprk_adjustmentmethod"] = new OptionSetValue((int)InvoiceAdjustmentMethod.Fixed);
            line["sprk_adjustmentvalue"] = amount;
        }

        Dataverse.Put(line);
        StoreTotalsFromLines(invoice.Id);
        return line;
    }

    /// <summary>
    /// Task 165b-2: stores the invoice's five derived totals as the totals service does after every line change: <see cref="InvoiceTotalsCalculator"/>
    /// over the invoice's counted lines with its stored billed total. A refused calculation stores nothing (as the service). A test that sets a stored total
    /// afterwards (<see cref="ExportDataverse.Touch"/>) makes it differ from the lines.
    /// </summary>
    public void StoreTotalsFromLines(Guid invoiceId)
    {
        var lines = Dataverse.RowsOf("sprk_billingevent")
            .Where(l => l.GetAttributeValue<EntityReference>("sprk_invoice")?.Id == invoiceId && InvoiceTotalsService.IsCounted(l))
            .Select(InvoiceTotalsService.ToRow).ToList();
        var calculation = InvoiceTotalsCalculator.Calculate(Invoice(invoiceId).GetAttributeValue<Money>("sprk_totalamount")?.Value, lines);
        if (calculation.IsRefused)
        {
            return;
        }

        Dataverse.Touch("sprk_invoice", invoiceId, new Dictionary<string, object>
        {
            ["sprk_feestotal"] = new Money(calculation.FeesTotal),
            ["sprk_expensestotal"] = new Money(calculation.ExpensesTotal),
            ["sprk_lineadjustmentstotal"] = new Money(calculation.LineAdjustmentsTotal),
            ["sprk_invoiceadjustmentstotal"] = new Money(calculation.InvoiceAdjustmentsTotal),
            ["sprk_approvedtotal"] = new Money(calculation.ApprovedTotal),
        });
    }

    private static InvoiceLifecycleStatus StatusOf(int statuscode) =>
        InvoiceStatusCodes.TryFromStatusCode(statuscode, out var s) ? s : InvoiceLifecycleStatus.InReview;

    public Entity Invoice(Guid id) => Dataverse.Get("sprk_invoice", id);

    public int StatusOfInvoice(Guid id) => Invoice(id).GetAttributeValue<OptionSetValue>("statuscode").Value;

    public Guid? BatchOfInvoice(Guid id) => Invoice(id).GetAttributeValue<EntityReference>("sprk_billingexport")?.Id;

    public List<Entity> Batches() => Dataverse.RowsOf("sprk_billingexport");

    public List<Entity> StoredFiles() => Dataverse.RowsOf(StoredFileSchema.Entity);

    /// <summary>The bytes of a stored file row's blob.</summary>
    public string TextOf(Entity file)
    {
        var path = file.GetAttributeValue<string>(StoredFileSchema.BlobPath);
        var blob = Gateway.Get(StoredFileSchema.ContainerOf(StoredFilePurpose.ExportFile), path)
                   ?? throw new InvalidOperationException($"No blob at {path}.");
        return Encoding.UTF8.GetString(blob.Content);
    }

    public Entity FileOf(Guid batchId, string contentType) =>
        StoredFiles().Single(f => f.GetAttributeValue<EntityReference>("sprk_billingexport")?.Id == batchId
                                  && f.GetAttributeValue<string>(StoredFileSchema.ContentType) == contentType);

    /// <summary>Every invoice that names a batch which is not Completed (the claim a failed batch must never leave behind).</summary>
    public IEnumerable<Guid> InvoicesClaimedByANonCompletedBatch() =>
        Dataverse.RowsOf("sprk_invoice")
            .Where(i => i.GetAttributeValue<EntityReference>("sprk_billingexport") is { } r
                        && Dataverse.Get("sprk_billingexport", r.Id).GetAttributeValue<OptionSetValue>("sprk_exportstatus").Value != ApExportService.StatusCompleted)
            .Select(i => i.Id);

    public static ApExportRequest Select(params Entity[] invoices) => new(invoices.Select(i => i.Id).ToList(), null);

    public Task<ApExportResult> ExportAsync(params Entity[] invoices) =>
        Service.CreateBatchAsync(Select(invoices), Caller, CallerSystemUser, CancellationToken.None);
}

/// <summary>An in-memory <see cref="IGenericEntityService"/> with row versions, optimistic concurrency, evaluated queries and fault / interleaving hooks.</summary>
internal sealed class ExportDataverse
{
    private readonly object _gate = new();
    private readonly Dictionary<(string Table, Guid Id), Entity> _rows = new();
    private long _version = 5000;

    public ExportDataverse()
    {
        Mock.Setup(e => e.RetrieveAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .Returns((string table, Guid id, string[] _, CancellationToken _) => Run("retrieve", table, id, () => Copy(Find(table, id))));
        Mock.Setup(e => e.CreateAsync(It.IsAny<Entity>(), It.IsAny<CancellationToken>()))
            .Returns((Entity entity, CancellationToken _) => Run("create", entity.LogicalName, entity.Id, () =>
            {
                Put(Copy(entity));
                return entity.Id;
            }));
        Mock.Setup(e => e.UpdateAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>()))
            .Returns((string table, Guid id, Dictionary<string, object> fields, CancellationToken _) => Run("update", table, id, () =>
            {
                Apply(Find(table, id), fields);
                return true;
            }));
        Mock.Setup(e => e.UpdateIfRowVersionMatchesAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<Dictionary<string, object>>(), It.IsAny<CancellationToken>()))
            .Returns((string table, Guid id, string version, Dictionary<string, object> fields, CancellationToken _) =>
            {
                BeforeConditionalUpdate?.Invoke(table, id);
                return Run("update-if", table, id, () =>
                {
                    var row = Find(table, id);
                    if (!string.Equals(row.RowVersion, version, StringComparison.Ordinal))
                    {
                        throw new DBConcurrencyException("ConcurrencyVersionMismatch");
                    }

                    Apply(row, fields);
                    return true;
                });
            });
        Mock.Setup(e => e.RetrieveMultipleAsync(It.IsAny<QueryExpression>(), It.IsAny<CancellationToken>()))
            .Returns((QueryExpression q, CancellationToken _) =>
            {
                lock (_gate)
                {
                    Log.Add($"query {q.EntityName}");
                    if (FaultOn?.Invoke("query", q.EntityName, Guid.Empty) is { } fault)
                    {
                        return Task.FromException<EntityCollection>(fault);
                    }

                    // Dataverse caps TopCount and a page at 5,000; a larger number fails the call (so a regression of the cap fails a test here).
                    if (q.TopCount > DataverseRowCap || q.PageInfo is { Count: > DataverseRowCap })
                    {
                        return Task.FromException<EntityCollection>(new InvalidOperationException(
                            $"Dataverse caps TopCount and the page size at {DataverseRowCap} (asked: TopCount {q.TopCount}, page {q.PageInfo?.Count})."));
                    }

                    var matches = _rows.Values.Where(r => r.LogicalName == q.EntityName && Evaluate(r, q.Criteria)).ToList();
                    foreach (var order in q.Orders.Reverse())
                    {
                        matches = (order.OrderType == OrderType.Ascending
                            ? matches.OrderBy(r => r.Contains(order.AttributeName) ? r[order.AttributeName] : null, Comparer<object?>.Create(CompareValues))
                            : matches.OrderByDescending(r => r.Contains(order.AttributeName) ? r[order.AttributeName] : null, Comparer<object?>.Create(CompareValues))).ToList();
                    }

                    if (q.TopCount is { } top)
                    {
                        matches = matches.Take(top).ToList();
                    }

                    var more = false;
                    if (q.PageInfo is { Count: > 0 } paging)
                    {
                        var rest = matches.Skip((Math.Max(paging.PageNumber, 1) - 1) * paging.Count).ToList();
                        more = rest.Count > paging.Count;
                        matches = rest.Take(paging.Count).ToList();
                    }

                    return Task.FromResult(new EntityCollection(matches.Select(Copy).ToList()) { MoreRecords = more });
                }
            });
        Mock.Setup(e => e.DeleteAsync(It.IsAny<string>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .Returns((string table, Guid id, CancellationToken _) => Run("delete", table, id, () =>
            {
                _rows.Remove((table, id));
                return true;
            }));
    }

    public Mock<IGenericEntityService> Mock { get; } = new(MockBehavior.Strict);

    public IGenericEntityService Service => Mock.Object;

    /// <summary>Every call, as "op table".</summary>
    public List<string> Log { get; } = [];

    /// <summary>Runs before a conditional update, outside the lock: lets a rival write between this caller's read and its claim.</summary>
    public Action<string, Guid>? BeforeConditionalUpdate { get; set; }

    /// <summary>Returns a fault to throw AFTER the write for (op, table, id) was applied (the write committed, the answer was lost), or null.</summary>
    public Func<string, string, Guid, Exception?>? FaultAfterCommit { get; set; }

    /// <summary>Returns a fault to throw for (op, table, id), or null.</summary>
    public Func<string, string, Guid, Exception?>? FaultOn { get; set; }

    public int Writes
    {
        get
        {
            lock (_gate)
            {
                return Log.Count(l => l.StartsWith("create", StringComparison.Ordinal) || l.StartsWith("update", StringComparison.Ordinal) || l.StartsWith("delete", StringComparison.Ordinal));
            }
        }
    }

    public int WritesTo(string table)
    {
        lock (_gate)
        {
            return Log.Count(l => (l.StartsWith("create ", StringComparison.Ordinal) || l.StartsWith("update", StringComparison.Ordinal)) && l.EndsWith(" " + table, StringComparison.Ordinal));
        }
    }

    public void Put(Entity row)
    {
        lock (_gate)
        {
            row.RowVersion = (++_version).ToString(System.Globalization.CultureInfo.InvariantCulture);
            row["versionnumber"] = _version;
            _rows[(row.LogicalName, row.Id)] = row;
        }
    }

    public Entity Get(string table, Guid id)
    {
        lock (_gate)
        {
            return Copy(Find(table, id));
        }
    }

    public List<Entity> RowsOf(string table)
    {
        lock (_gate)
        {
            return _rows.Values.Where(r => r.LogicalName == table).Select(Copy).ToList();
        }
    }

    public List<Guid> IdsOf(string table) => RowsOf(table).Select(r => r.Id).ToList();

    /// <summary>Changes a row out of band (a rival writer): the row version moves.</summary>
    public void Touch(string table, Guid id, Dictionary<string, object> fields)
    {
        lock (_gate)
        {
            Apply(Find(table, id), fields);
        }
    }

    private Task<T> Run<T>(string op, string table, Guid id, Func<T> body)
    {
        lock (_gate)
        {
            Log.Add($"{op} {table}");
            if (FaultOn?.Invoke(op, table, id) is { } fault)
            {
                return Task.FromException<T>(fault);
            }

            try
            {
                var result = body();
                // The write COMMITTED and then the call faults (a lost response).
                return FaultAfterCommit?.Invoke(op, table, id) is { } lost ? Task.FromException<T>(lost) : Task.FromResult(result);
            }
            catch (Exception ex)
            {
                return Task.FromException<T>(ex);
            }
        }
    }

    private Entity Find(string table, Guid id) =>
        _rows.TryGetValue((table, id), out var row) ? row : throw StoredFileDataverse.NotFound();

    /// <summary>
    /// A Money column's range as configured on the live table: a write outside it fails, as Dataverse fails it. The batch total is -922337203685477 ..
    /// 1,000,000,000 once <c>Deploy-EbillingInvoiceTotalsRange.ps1</c> has run (docs/data-model/sprk_billingexport.md); these literals are the environment,
    /// NOT the code under test.
    /// </summary>
    public Dictionary<(string Table, string Column), (decimal Min, decimal Max)> MoneyRanges { get; } = new()
    {
        [("sprk_billingexport", "sprk_totalamount")] = (-922_337_203_685_477m, 1_000_000_000m),
    };

    private void Apply(Entity row, Dictionary<string, object> fields)
    {
        foreach (var (key, value) in fields)
        {
            if (value is Money money && MoneyRanges.TryGetValue((row.LogicalName, key), out var range) && (money.Value < range.Min || money.Value > range.Max))
            {
                throw new InvalidOperationException($"{row.LogicalName}.{key} = {money.Value} is outside the column's range {range.Min} .. {range.Max}.");
            }
        }

        foreach (var (key, value) in fields)
        {
            if (value is DBNull)
            {
                row.Attributes.Remove(key);
            }
            else
            {
                row[key] = value;
            }
        }

        row.RowVersion = (++_version).ToString(System.Globalization.CultureInfo.InvariantCulture);
        row["versionnumber"] = _version;
    }

    private static Entity Copy(Entity source)
    {
        var copy = new Entity(source.LogicalName, source.Id) { RowVersion = source.RowVersion };
        foreach (var attribute in source.Attributes)
        {
            copy[attribute.Key] = attribute.Value;
        }

        return copy;
    }

    /// <summary>The most rows Dataverse returns for a TopCount or a page.</summary>
    internal const int DataverseRowCap = 5000;

    /// <summary>A filter, as Dataverse evaluates it: its conditions AND its nested filters, combined with its operator (And, or Or).</summary>
    private static bool Evaluate(Entity row, FilterExpression filter)
    {
        var parts = filter.Conditions.Select(c => Matches(row, c)).Concat(filter.Filters.Select(f => Evaluate(row, f)));
        return filter.FilterOperator == LogicalOperator.Or ? parts.Any(p => p) : parts.All(p => p);
    }

    private static bool Matches(Entity row, ConditionExpression condition)
    {
        // A row's primary key ({table}id) is its id, as Dataverse filters it (task 095c-5: the invoice-side firm hold is read by sprk_invoiceid In ...).
        var isKey = condition.AttributeName == row.LogicalName + "id";
        var has = isKey || (row.Contains(condition.AttributeName) && row[condition.AttributeName] is not null);
        var value = isKey ? row.Id : has ? Comparable(row[condition.AttributeName]) : null;
        if (!has && condition.AttributeName == "statecode")
        {
            // Every Dataverse row has a statecode; a row put here without one is Active.
            has = true;
            value = 0;
        }

        return condition.Operator switch
        {
            ConditionOperator.Null => !has,
            ConditionOperator.NotNull => has,
            // SQL semantics, as Dataverse: a row with no value is not "not equal" to anything (hence the explicit Null condition callers add).
            ConditionOperator.NotEqual => has && !condition.Values.Any(v => Equals(value, Comparable(v))),
            ConditionOperator.Equal => has && condition.Values.Any(v => Equals(value, Comparable(v))),
            ConditionOperator.In => has && condition.Values.Any(v => Equals(value, Comparable(v))),
            _ => throw new NotSupportedException($"Condition operator {condition.Operator} is not modelled."),
        };
    }

    private static object? Comparable(object? raw) => raw switch
    {
        EntityReference r => r.Id,
        OptionSetValue o => o.Value,
        Money m => m.Value,
        _ => raw,
    };

    private static int CompareValues(object? a, object? b)
    {
        a = Comparable(a);
        b = Comparable(b);
        if (a is null || b is null)
        {
            return a is null && b is null ? 0 : a is null ? -1 : 1;
        }

        return a is IComparable c && a.GetType() == b.GetType() ? c.CompareTo(b) : 0;
    }
}

/// <summary>A lifecycle stand-in over the world: Approved to Sent to AP moves the row (version bumped); named invoices can be made to fail.</summary>
internal sealed class WorldLifecycle(ExportDataverse dataverse) : IInvoiceLifecycleService
{
    public HashSet<Guid> Fails { get; } = [];

    /// <summary>Invoices whose move COMMITS and then faults (a lost response).</summary>
    public HashSet<Guid> FailsAfterMove { get; } = [];

    /// <summary>Runs after an invoice has moved (a test cancels the request here).</summary>
    public Action<Guid>? AfterMove { get; set; }

    public List<Guid> Sent { get; } = [];

    /// <summary>Invoices the service answers "already in the target status" for, without moving them (a no-op the batch did not cause).</summary>
    public HashSet<Guid> ReportsAlreadyInTarget { get; } = [];

    /// <summary>Runs first on every transition call (a test changes the invoice behind the batch's back here).</summary>
    public Action<Guid>? BeforeTransition { get; set; }

    public Task<InvoiceTransitionResult> TransitionAsync(Guid invoiceId, InvoiceLifecycleStatus target, CancellationToken ct = default)
    {
        BeforeTransition?.Invoke(invoiceId);
        if (ReportsAlreadyInTarget.Contains(invoiceId))
        {
            return Task.FromResult(new InvoiceTransitionResult(InvoiceTransitionOutcome.AlreadyInTarget, target, target, null));
        }

        if (Fails.Contains(invoiceId))
        {
            throw new InvalidOperationException("dataverse down");
        }

        var row = dataverse.Get("sprk_invoice", invoiceId);
        var current = row.GetAttributeValue<OptionSetValue>("statuscode").Value;
        if (target != InvoiceLifecycleStatus.SentToAp || current != InvoiceStatusCodes.Approved)
        {
            return Task.FromResult(InvoiceTransitionResultFactory.Refused(target, invoiceId));
        }

        dataverse.Touch("sprk_invoice", invoiceId, new Dictionary<string, object>
        {
            ["statuscode"] = new OptionSetValue(InvoiceStatusCodes.SentToAp),
            ["statecode"] = new OptionSetValue(InvoiceStatusCodes.StateActive),
        });
        Sent.Add(invoiceId);
        AfterMove?.Invoke(invoiceId);
        if (FailsAfterMove.Contains(invoiceId))
        {
            throw new InvalidOperationException("response lost");
        }

        return Task.FromResult(InvoiceTransitionResultFactory.Moved());
    }

    /// <summary>Task 095f-2a: the AP export never names a decision note; a call that does is a defect this double surfaces.</summary>
    public Task<InvoiceTransitionResult> TransitionAsync(Guid invoiceId, InvoiceLifecycleStatus target, string? decisionNote, CancellationToken ct = default) =>
        decisionNote is null
            ? TransitionAsync(invoiceId, target, ct)
            : throw new NotSupportedException("The AP export moves invoices without a decision note.");

    public InvoiceCreateRequestResult BuildInvoiceCreateRequest(Entity invoice, InvoiceLifecycleStatus initialStatus) =>
        throw new NotSupportedException();

    public InvoiceTransitionRequestResult BuildSupersedeRequest(Guid invoiceId, InvoiceLifecycleStatus current, long rowVersion) =>
        throw new NotSupportedException();

    public InvoiceTransitionRequestResult BuildSupersedeUndoRequest(Guid invoiceId, InvoiceLifecycleStatus current, long rowVersion, int? reviewDetail = null) =>
        throw new NotSupportedException();
}

/// <summary>The result record's factories are internal to the BFF; the BFF's own results are built here through the real service's contract.</summary>
internal static class InvoiceTransitionResultFactory
{
    public static InvoiceTransitionResult Moved() =>
        new(InvoiceTransitionOutcome.Transitioned, InvoiceLifecycleStatus.SentToAp, InvoiceLifecycleStatus.Approved, null);

    public static InvoiceTransitionResult Refused(InvoiceLifecycleStatus target, Guid _) =>
        new(InvoiceTransitionOutcome.Refused, target, null, InvoiceTransitionReasons.NotAllowed);
}
