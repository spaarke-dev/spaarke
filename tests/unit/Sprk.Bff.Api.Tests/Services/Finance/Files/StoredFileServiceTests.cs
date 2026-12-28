using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Azure;
using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Moq;
using Sprk.Bff.Api.Services.Dataverse;
using Sprk.Bff.Api.Services.Finance.Files;
using Sprk.Bff.Api.Tests.Finance.Files;
using Xunit;

namespace Sprk.Bff.Api.Tests.Services.Finance.Files;

/// <summary>
/// The Finance file store's contracts and service (ebilling-r1 task 090; procedure-and-file-model 4.1-4.3, 9.1): ids, the canonical
/// source version, the checked size, the blob-name rule, staging, BuildRow, the verified flip, the caller upload, the app create, the
/// job read and the scan verdict. Blob, Dataverse and caller rights are fakes (StoredFileFakes.cs); step 0 is the REAL definition over
/// the shared step-0 Dataverse seam (StatedCaller).
/// </summary>
public sealed class StoredFileServiceTests
{
    private static readonly Guid Submission = Guid.Parse("50b00000-0000-4000-8000-000000000001");
    private static readonly Guid InvoiceId = Guid.Parse("1a000000-0000-4000-8000-000000000001");
    private static readonly StoredFileParent Invoice = new(StoredFileParentKind.Invoice, InvoiceId);
    private static readonly byte[] Pdf = Encoding.UTF8.GetBytes("%PDF-1.7 test invoice");

    private static string Sha(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    private static StoredFileRowSpec Spec(Guid? fileId = null, StoredFilePurpose purpose = StoredFilePurpose.InvoicePdf, StoredFileParent? parent = null) => new()
    {
        FileId = fileId ?? Guid.Parse("f1000000-0000-4000-8000-000000000001"),
        Purpose = purpose,
        Parent = parent ?? Invoice,
        Name = "invoice.pdf",
        ContentType = "application/pdf",
    };

    // =============================================================================================================================
    // 088 retype: sizebytes (uac-r2 asked to be pointed here)
    // =============================================================================================================================

    [Theory(DisplayName = "088 retype must-fire: a length of int.MaxValue + 1 or a negative length has no column value (refused, never cast or clamped)")]
    [InlineData((long)int.MaxValue + 1)]
    [InlineData(long.MaxValue)]
    [InlineData(-1L)]
    [InlineData(long.MinValue)]
    public void Size_OutOfRange_IsRefused(long length)
    {
        StoredFileSize.TryToColumnValue(length, out var value).Should().BeFalse();
        value.Should().Be(0);
    }

    [Theory(DisplayName = "088 retype must-not-fire: 0, 1 and int.MaxValue itself are written exactly")]
    [InlineData(0L)]
    [InlineData(1L)]
    [InlineData((long)int.MaxValue)]
    public void Size_InRange_IsWrittenExactly(long length)
    {
        StoredFileSize.TryToColumnValue(length, out var value).Should().BeTrue();
        ((long)value).Should().Be(length);
    }

    [Fact(DisplayName = "088 retype must-fire: staging a stream of int.MaxValue + 1 bytes is refused before any storage call, and nothing is read")]
    public async Task Stage_OverIntMax_RefusedBeforeAnyStorageCall()
    {
        var rig = new StoredFileRig();
        var stream = new FakeLengthStream((long)int.MaxValue + 1);

        var result = await rig.Service.StageAsync(Spec(), stream, CancellationToken.None);

        result.RefusalCode.Should().Be(StoredFileRefusal.SizeOutOfRange);
        rig.Gateway.StorageCalls.Should().Be(0);
        stream.Reads.Should().Be(0, "the size is checked before hashing");
    }

    [Fact(DisplayName = "088 retype must-fire: a negative remaining length (position past the end) is refused before any storage call")]
    public async Task Stage_NegativeLength_RefusedBeforeAnyStorageCall()
    {
        var rig = new StoredFileRig();
        var stream = new MemoryStream(Pdf) { Position = Pdf.Length + 10 };

        var result = await rig.Service.StageAsync(Spec(), stream, CancellationToken.None);

        result.RefusalCode.Should().Be(StoredFileRefusal.SizeOutOfRange);
        rig.Gateway.StorageCalls.Should().Be(0);
    }

    [Fact(DisplayName = "088 retype must-fire: the app create of an over-limit file writes no blob and no row")]
    public async Task CreateForApp_OverIntMax_NoBlobNoRow()
    {
        var rig = new StoredFileRig();

        var result = await rig.Service.CreateForAppAsync(Spec(purpose: StoredFilePurpose.InvoiceSupportingFile), new FakeLengthStream((long)int.MaxValue + 1), requestedBy: null, CancellationToken.None);

        result.RefusalCode.Should().Be(StoredFileRefusal.SizeOutOfRange);
        rig.Gateway.Names.Should().BeEmpty();
        rig.Dataverse.Rows.Should().BeEmpty();
        rig.Dataverse.Writes.Should().Be(0);
    }

    [Fact(DisplayName = "088 retype must-not-fire: BuildRow writes int.MaxValue as sprk_sizebytes exactly; one byte more throws (no wrap)")]
    public void BuildRow_SizeAtIntMax_Written_AndOneMoreThrows()
    {
        var rig = new StoredFileRig();
        var spec = Spec();
        var path = StoredFileBlobName.Build(StoredFileRig.Tenant, Invoice, spec.FileId);

        var create = rig.Service.BuildRow(spec, new StagedBlob("invoice-files", path, Sha(Pdf), int.MaxValue, false), RecordOwnerResolution.Owned(StoredFileRig.TeamId), null);
        create.Target[StoredFileSchema.SizeBytes].Should().Be(int.MaxValue);

        var act = () => rig.Service.BuildRow(spec, new StagedBlob("invoice-files", path, Sha(Pdf), (long)int.MaxValue + 1, false), RecordOwnerResolution.Owned(StoredFileRig.TeamId), null);
        act.Should().Throw<ArgumentOutOfRangeException>();
    }

    /// <summary>
    /// A narrowing cast to int of a size-bearing identifier (one ending in size, length, bytes or total), unless it is the operand of
    /// <c>checked(</c> (a whole word: <c>unchecked(</c> is NOT exempt). Spacing inside the cast, <c>Int32</c> and a parenthesised
    /// operand are all seen (uac-r2 round 1 F3).
    /// </summary>
    private static readonly Regex UncheckedSizeCast = new(
        @"(?<!\bchecked\()\(\s*(int|Int32)\s*\)\s*\(?\s*[\w.]*(size|length|bytes|total)\b", RegexOptions.IgnoreCase);

    [Fact(DisplayName = "088 retype: no unchecked (int) cast of a size or length exists in the file store's source")]
    public void NoUncheckedIntCastOfASize()
    {
        var dir = Path.Combine(RepoRoot(), "src", "server", "api", "Sprk.Bff.Api", "Services", "Finance", "Files");
        var files = Directory.GetFiles(dir, "*.cs");
        files.Should().NotBeEmpty();
        foreach (var file in files)
        {
            var offenders = File.ReadAllLines(file).Where(l => UncheckedSizeCast.IsMatch(l)).ToList();
            offenders.Should().BeEmpty($"{Path.GetFileName(file)} must convert sizes only through StoredFileSize.TryToColumnValue");
        }
    }

    [Theory(DisplayName = "088 retype must-fire (uac-r2 round 1 F3): the size-cast scan sees unchecked(, spacing, Int32, a parenthesised operand and a total")]
    [InlineData("var v = (int)length;")]
    [InlineData("var v = unchecked((int)length);")]
    [InlineData("var v = (int)(length);")]
    [InlineData("var v = ( int )length;")]
    [InlineData("var v = (Int32)length;")]
    [InlineData("var v = (int)total;")]
    [InlineData("var v = (int)blob.SizeBytes;")]
    [InlineData("var v = (int) stream.Length;")]
    public void SizeCastScan_MustFire(string line) => UncheckedSizeCast.IsMatch(line).Should().BeTrue(line);

    [Theory(DisplayName = "088 retype must-not-fire (uac-r2 round 1 F3): checked((int)length) and casts of non-size values pass the scan")]
    [InlineData("value = checked((int)length);")]
    [InlineData("var p = ((int)purpose).ToString();")]
    [InlineData("var m = (int)alertAfter.TotalMinutes;")]
    [InlineData("var s = (int)StoredFileStatus.NotYetServable;")]
    public void SizeCastScan_MustNotFire(string line) => UncheckedSizeCast.IsMatch(line).Should().BeFalse(line);

    // =============================================================================================================================
    // 088 retype: the ONE canonical source-version string
    // =============================================================================================================================

    // Pins the FORMAT: plain digits, no separator or padding, the same string stored and hashed. It cannot fail on culture, since
    // long.ToString() gives the same ASCII digits under every culture; the cultures stay only as a cheap tripwire (uac-r2 round 1).
    [Theory(DisplayName = "088 retype: pins the source-version format - sprk_sourceversion and the string ForSourceVersion hashes are the same plain digits")]
    [InlineData("")]
    [InlineData("de-DE")]
    [InlineData("ar-SA")]
    [InlineData("fa-IR")]
    public void SourceVersion_StoredEqualsHashed_PinsTheFormat(string culture)
    {
        var previous = CultureInfo.CurrentCulture;
        try
        {
            var info = string.IsNullOrEmpty(culture) ? CultureInfo.InvariantCulture : CultureInfo.GetCultureInfo(culture);
            CultureInfo.CurrentCulture = info;
            CultureInfo.CurrentUICulture = info;
            const long version = 1234567890123;

            var rig = new StoredFileRig();
            var fileId = StoredFileIds.ForSourceVersion(Submission, version);
            var spec = Spec(fileId) with { SourceDocumentId = Guid.NewGuid(), SourceVersion = version };
            var path = StoredFileBlobName.Build(StoredFileRig.Tenant, Invoice, fileId);
            var stored = (string)rig.Service.BuildRow(spec, new StagedBlob("invoice-files", path, Sha(Pdf), Pdf.Length, false), RecordOwnerResolution.Owned(StoredFileRig.TeamId), null)
                .Target[StoredFileSchema.SourceVersion];

            stored.Should().Be("1234567890123", "invariant digits, no group separator, no padding");
            stored.Should().Be(StoredFileSourceVersion.ToCanonical(version));
            fileId.Should().Be(InvoiceSubmissionKey($"ebilling-storedfile-version-{Submission:D}-{stored}"),
                "the id is derived from exactly the stored string");
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
            CultureInfo.CurrentUICulture = previous;
        }
    }

    [Theory(DisplayName = "088 retype: a row version that does not fit 20 characters, or is not plain digits, is refused")]
    [InlineData("123456789012345678901")] // 21 digits
    [InlineData("99999999999999999999")] // 20 digits, over long
    [InlineData("-5")]
    [InlineData("1,234")]
    [InlineData(" 12")]
    [InlineData("")]
    [InlineData(null)]
    public void RowVersion_Unusable_IsRefused(string? raw) =>
        StoredFileSourceVersion.TryParseRowVersion(raw, out _).Should().BeFalse();

    [Fact(DisplayName = "088 retype: a row version string with leading zeros reads to the canonical string (no padding); negatives throw")]
    public void RowVersion_LeadingZeros_Canonicalised()
    {
        StoredFileSourceVersion.TryParseRowVersion("000123", out var v).Should().BeTrue();
        StoredFileSourceVersion.ToCanonical(v).Should().Be("123");
        StoredFileSourceVersion.ToCanonical(long.MaxValue).Length.Should().BeLessThanOrEqualTo(StoredFileSourceVersion.MaxLength);
        ((Action)(() => StoredFileSourceVersion.ToCanonical(-1))).Should().Throw<ArgumentOutOfRangeException>();
    }

    // =============================================================================================================================
    // Ids
    // =============================================================================================================================

    [Fact(DisplayName = "StoredFileIds are deterministic and distinct across the three kinds for one submission; New() is fresh")]
    public void Ids_DeterministicAndDistinct()
    {
        var version = StoredFileIds.ForSourceVersion(Submission, 0);
        var attachment = StoredFileIds.ForAttachment(Submission, "0");
        var upload = StoredFileIds.ForUpload(Submission);

        StoredFileIds.ForSourceVersion(Submission, 0).Should().Be(version);
        StoredFileIds.ForAttachment(Submission, "0").Should().Be(attachment);
        StoredFileIds.ForUpload(Submission).Should().Be(upload);
        new[] { version, attachment, upload }.Should().OnlyHaveUniqueItems();
        StoredFileIds.ForUpload(Guid.NewGuid()).Should().NotBe(upload);
        StoredFileIds.New().Should().NotBe(StoredFileIds.New());
        ((Action)(() => StoredFileIds.ForUpload(Guid.Empty))).Should().Throw<ArgumentException>();
        ((Action)(() => StoredFileIds.ForAttachment(Submission, " "))).Should().Throw<ArgumentException>();
    }

    // =============================================================================================================================
    // Name rule
    // =============================================================================================================================

    [Theory(DisplayName = "Name rule: a separator, '..', a non-GUID or non-canonical id, an unknown table, or another tenant is refused")]
    [InlineData("{T}/sprk_invoice/1a000000-0000-4000-8000-000000000001/../f1000000-0000-4000-8000-000000000001")]
    [InlineData("{T}/sprk_invoice/../f1000000-0000-4000-8000-000000000001")]
    [InlineData("{T}/sprk_invoice/1a000000-0000-4000-8000-000000000001/f1000000-0000-4000-8000-000000000001/x")]
    [InlineData("{T}/sprk_invoice/not-a-guid/f1000000-0000-4000-8000-000000000001")]
    [InlineData("{T}/sprk_invoice/1A000000-0000-4000-8000-000000000001/f1000000-0000-4000-8000-000000000001")]
    [InlineData("{T}/sprk_invoice/{1a000000-0000-4000-8000-000000000001}/f1000000-0000-4000-8000-000000000001")]
    [InlineData("{T}/sprk_matter/1a000000-0000-4000-8000-000000000001/f1000000-0000-4000-8000-000000000001")]
    [InlineData("{T}/SPRK_INVOICE/1a000000-0000-4000-8000-000000000001/f1000000-0000-4000-8000-000000000001")]
    [InlineData("{T}//1a000000-0000-4000-8000-000000000001/f1000000-0000-4000-8000-000000000001")]
    [InlineData("/{T}/sprk_invoice/1a000000-0000-4000-8000-000000000001/f1000000-0000-4000-8000-000000000001")]
    [InlineData("{T}\\sprk_invoice\\1a000000-0000-4000-8000-000000000001\\f1000000-0000-4000-8000-000000000001")]
    [InlineData("00000000-0000-0000-0000-000000000000/sprk_invoice/1a000000-0000-4000-8000-000000000001/f1000000-0000-4000-8000-000000000001")]
    [InlineData("0ff1e000-0000-4000-8000-000000000999/sprk_invoice/1a000000-0000-4000-8000-000000000001/f1000000-0000-4000-8000-000000000001")]
    public void NameRule_Refuses(string template)
    {
        var name = template.Replace("{T}", StoredFileRig.Tenant.ToString("D"), StringComparison.Ordinal);
        StoredFileBlobName.TryParseForTenant(name, StoredFileRig.Tenant, out _, out _).Should().BeFalse();
    }

    [Fact(DisplayName = "Name rule must-not-fire: a built name parses back to its tenant, parent and file")]
    public void NameRule_RoundTrips()
    {
        var file = Guid.NewGuid();
        var name = StoredFileBlobName.Build(StoredFileRig.Tenant, Invoice, file);

        name.Should().Be($"{StoredFileRig.Tenant:D}/sprk_invoice/{InvoiceId:D}/{file:D}");
        StoredFileBlobName.TryParseForTenant(name, StoredFileRig.Tenant, out var parent, out var parsed).Should().BeTrue();
        parent.Should().Be(Invoice);
        parsed.Should().Be(file);
    }

    [Fact(DisplayName = "Entity set names are the live ones (never pluralized)")]
    public void EntitySets_AreTheLiveOnes()
    {
        StoredFileSchema.EntitySet.Should().Be("sprk_storedfiles");
        new StoredFileParent(StoredFileParentKind.ProcedureVersion, Guid.NewGuid()).EntitySet.Should().Be("sprk_procedureversions");
        new StoredFileParent(StoredFileParentKind.Invoice, Guid.NewGuid()).EntitySet.Should().Be("sprk_invoices");
        new StoredFileParent(StoredFileParentKind.BillingExport, Guid.NewGuid()).EntitySet.Should().Be("sprk_billingexports");
        StoredFileSchema.DocumentEntitySet.Should().Be("sprk_documents");
    }

    [Fact(DisplayName = "Import batch (data-onboarding task 011): its entity set is the one the create script verifies live; confirm after the DEV apply")]
    public void ImportBatch_EntitySet_IsThePinnedOne()
    {
        new StoredFileParent(StoredFileParentKind.ImportBatch, Guid.NewGuid()).EntitySet.Should().Be("sprk_importbatches");
    }

    [Fact(DisplayName = "Every parent kind is a registered parent lookup of the row: the reconcile reads exactly these, so an unregistered kind would make its files orphans")]
    public void EveryParentKind_IsARegisteredLookup_AndRoundTrips()
    {
        foreach (var kind in Enum.GetValues<StoredFileParentKind>())
        {
            var table = StoredFileSchema.TableOf(kind);
            StoredFileSchema.ParentLookups.Should().Contain(table, $"{kind} must be in ParentLookups or the reconcile treats its files as parentless");
            StoredFileSchema.ReadColumns.Should().Contain(table);
            StoredFileSchema.TryKindOfTable(table, out var back).Should().BeTrue();
            back.Should().Be(kind);
            StoredFileSchema.EntitySetOf(kind).Should().NotBeNullOrEmpty();
        }

        StoredFileSchema.ParentLookups.Should().HaveCount(Enum.GetValues<StoredFileParentKind>().Length);
        foreach (var purpose in Enum.GetValues<StoredFilePurpose>())
        {
            StoredFileSchema.Containers.Should().Contain(StoredFileSchema.ContainerOf(purpose));
            Enum.IsDefined(StoredFileSchema.ParentKindOf(purpose)).Should().BeTrue();
        }

        StoredFileSchema.ContainerOf(StoredFilePurpose.ImportReport).Should().Be("onboarding-reports");
        ((int)StoredFilePurpose.ImportReport).Should().Be(100000004);
    }

    // =============================================================================================================================
    // The import batch lookup, which an environment may not have yet
    // =============================================================================================================================

    /// <summary>Every read of the store that returns whole rows, over one invoice file and one Procedure source.</summary>
    private static async Task<List<StoredFileRow>> EveryRowReadAsync(StoredFileRig rig, StoredFileParent version, Guid pdf, Guid source)
    {
        rig.Dataverse.ApplyQueryFilters = true;
        return
        [
            (await rig.Service.ReadRowAsync(pdf, CancellationToken.None))!,
            (await rig.Service.ReadRowAsync(source, CancellationToken.None))!,
            .. await rig.Service.ReadRowsForInvoiceAsync(InvoiceId, 10, CancellationToken.None),
            .. await rig.Service.ReadFirmVisibleRowsForInvoiceAsync(InvoiceId, 10, CancellationToken.None),
            .. await rig.Service.ReadRowsForProcedureVersionAsync(version.Id, StoredFilePurpose.ProcedureSource, CancellationToken.None),
        ];
    }

    private static (StoredFileRig Rig, StoredFileParent Version, Guid Pdf, Guid Source) TwoFiles()
    {
        var rig = new StoredFileRig();
        var version = new StoredFileParent(StoredFileParentKind.ProcedureVersion, Guid.NewGuid());
        var (pdf, source) = (Guid.NewGuid(), Guid.NewGuid());
        rig.SeedFile(pdf, Invoice, Pdf)[StoredFileSchema.FirmVisible] = true;
        rig.SeedFile(source, version, Pdf, purpose: StoredFilePurpose.ProcedureSource);
        return (rig, version, pdf, source);
    }

    [Fact(DisplayName = "Batch lookup absent in the environment: every row read works, asks every other column, and finds every other parent")]
    public async Task BatchLookupAbsent_EveryReadWorks_AndFindsTheOtherParents()
    {
        var (rig, version, pdf, source) = TwoFiles();
        rig.Dataverse.AbsentColumns.Add(StoredFileSchema.ImportBatchTable);

        var rows = await EveryRowReadAsync(rig, version, pdf, source);

        rows.Select(r => (r.FileId, r.Parent)).Should().Equal((pdf, Invoice), (source, version), (pdf, Invoice), (pdf, Invoice), (source, version));
        rig.Dataverse.StoredFileColumnsRead.Should().HaveCount(5).And.AllSatisfy(
            columns => columns.Should().Equal(StoredFileSchema.ReadColumns.Where(c => c != StoredFileSchema.ImportBatchTable)));
    }

    [Fact(DisplayName = "Batch lookup present: it is asked on every row read, and an onboarding report's parent is its batch")]
    public async Task BatchLookupPresent_IsAsked_AndTheBatchIsTheParent()
    {
        var (rig, version, pdf, source) = TwoFiles();
        var batch = new StoredFileParent(StoredFileParentKind.ImportBatch, Guid.NewGuid());
        var report = Guid.NewGuid();
        rig.SeedFile(report, batch, Pdf, purpose: StoredFilePurpose.ImportReport);

        await EveryRowReadAsync(rig, version, pdf, source);
        var row = await rig.Service.ReadRowAsync(report, CancellationToken.None);

        row!.Parent.Should().Be(batch);
        rig.Dataverse.StoredFileColumnsRead.Should().HaveCount(6).And.AllSatisfy(columns => columns.Should().Equal(StoredFileSchema.ReadColumns));
    }

    [Fact(DisplayName = "The metadata read faults: the batch lookup is asked, so where it is absent the read fails and never reports a file without a parent")]
    public async Task BatchLookup_ProbeFault_FailsTheRead()
    {
        var (rig, _, pdf, _) = TwoFiles();
        rig.Dataverse.AbsentColumns.Add(StoredFileSchema.ImportBatchTable);
        rig.Dataverse.MetadataFault = new TimeoutException("metadata read timed out");

        var one = () => rig.Service.ReadRowAsync(pdf, CancellationToken.None);
        var many = () => rig.Service.ReadRowsForInvoiceAsync(InvoiceId, 10, CancellationToken.None);

        await one.Should().ThrowAsync<System.ServiceModel.FaultException<OrganizationServiceFault>>().WithMessage("*sprk_importbatch*");
        await many.Should().ThrowAsync<System.ServiceModel.FaultException<OrganizationServiceFault>>().WithMessage("*sprk_importbatch*");
    }

    // =============================================================================================================================
    // Stage
    // =============================================================================================================================

    [Theory(DisplayName = "Stage writes to the purpose's container at the stated name, with sha256, purpose and submission metadata")]
    [InlineData(StoredFilePurpose.ProcedureSource, StoredFileParentKind.ProcedureVersion, "procedures", "sprk_procedureversion")]
    [InlineData(StoredFilePurpose.InvoicePdf, StoredFileParentKind.Invoice, "invoice-files", "sprk_invoice")]
    [InlineData(StoredFilePurpose.InvoiceSupportingFile, StoredFileParentKind.Invoice, "invoice-files", "sprk_invoice")]
    [InlineData(StoredFilePurpose.ExportFile, StoredFileParentKind.BillingExport, "billing-exports", "sprk_billingexport")]
    [InlineData(StoredFilePurpose.ImportReport, StoredFileParentKind.ImportBatch, "onboarding-reports", "sprk_importbatch")]
    public async Task Stage_WritesTheStatedName(StoredFilePurpose purpose, StoredFileParentKind kind, string container, string table)
    {
        var rig = new StoredFileRig();
        var parent = new StoredFileParent(kind, InvoiceId);
        var spec = Spec(purpose: purpose, parent: parent) with { SubmissionId = Submission };

        var result = await rig.Service.StageAsync(spec, new MemoryStream(Pdf), CancellationToken.None);

        var expected = $"{StoredFileRig.Tenant:D}/{table}/{InvoiceId:D}/{spec.FileId:D}";
        var blob = rig.Gateway.Get(container, expected)!;
        result.Blob.Should().BeEquivalentTo(new StagedBlob(container, expected, Sha(Pdf), Pdf.Length, false, blob.ETag), "the create's ETag rides on the StagedBlob (DEF-044)");
        blob.Content.Should().Equal(Pdf);
        blob.Metadata.Should().Contain("sha256", Sha(Pdf)).And.Contain("purpose", ((int)purpose).ToString(CultureInfo.InvariantCulture))
            .And.Contain("submissionid", Submission.ToString("D")).And.Contain("environment", StoredFileBlobs.TestEnvironment);
        blob.Tags.Should().BeEmpty("the store never writes index tags");
    }

    [Theory(DisplayName = "The environment marker is the lower-case Dataverse host; an unusable URL gives none (no row-less blob is then ever deleted)")]
    [InlineData("https://SpaarkeDev1.crm.dynamics.com/", "spaarkedev1.crm.dynamics.com")]
    [InlineData(" https://org.crm4.dynamics.com ", "org.crm4.dynamics.com")]
    [InlineData("", null)]
    [InlineData(null, null)]
    [InlineData("not a url", null)]
    public void EnvironmentMarker(string? url, string? expected) =>
        StoredFileBlobs.EnvironmentMarkerOf(url).Should().Be(expected);

    // =============================================================================================================================
    // The name segment is this Dataverse environment's OrganizationId (uac-r2 round 1)
    // =============================================================================================================================

    [Fact(DisplayName = "OrganizationId must-not-fire: a segment equal to the environment's OrganizationId works, and the organization is read ONCE")]
    public async Task Organization_Match_ReadOnce()
    {
        var reads = 0;
        var rig = new StoredFileRig(organizationId: _ => { Interlocked.Increment(ref reads); return Task.FromResult(StoredFileRig.Tenant); });
        var spec = Spec();

        (await rig.Service.StageAsync(spec, new MemoryStream(Pdf), CancellationToken.None)).Blob.Should().NotBeNull();
        (await rig.Service.StageAsync(spec, new MemoryStream(Pdf), CancellationToken.None)).Blob!.Reused.Should().BeTrue();
        var path = StoredFileBlobName.Build(StoredFileRig.Tenant, Invoice, spec.FileId);
        (await rig.Blobs.GetScanStateAsync("invoice-files", path, CancellationToken.None)).Should().NotBeNull();
        (await rig.Blobs.DeleteAsync("invoice-files", path, CancellationToken.None)).Should().BeTrue();

        reads.Should().Be(1, "the answer is cached for the process");
    }

    [Fact(DisplayName = "OrganizationId must-fire: a segment that is not the environment's OrganizationId refuses every operation before any storage call")]
    public async Task Organization_Mismatch_RefusesEverything()
    {
        var reads = 0;
        var otherEnvironment = Guid.Parse("0e900000-0000-4000-8000-000000000001");
        var rig = new StoredFileRig(organizationId: _ => { Interlocked.Increment(ref reads); return Task.FromResult(otherEnvironment); });
        var path = StoredFileBlobName.Build(StoredFileRig.Tenant, Invoice, Guid.NewGuid());

        (await rig.Service.StageAsync(Spec(), new MemoryStream(Pdf), CancellationToken.None)).RefusalCode.Should().Be(StoredFileRefusal.NotConfigured);
        await rig.Blobs.Invoking(b => b.GetScanStateAsync("invoice-files", path, CancellationToken.None)).Should().ThrowAsync<InvalidOperationException>();
        await rig.Blobs.Invoking(b => b.GetPropertiesAsync("invoice-files", path, CancellationToken.None)).Should().ThrowAsync<InvalidOperationException>();
        await rig.Blobs.Invoking(b => b.VerifyAsync("invoice-files", path, null, CancellationToken.None)).Should().ThrowAsync<InvalidOperationException>();
        await rig.Blobs.Invoking(b => b.OpenReadAsync("invoice-files", path, default, CancellationToken.None)).Should().ThrowAsync<InvalidOperationException>();
        await rig.Blobs.Invoking(b => b.ReadAllAsync("invoice-files", path, default, CancellationToken.None)).Should().ThrowAsync<InvalidOperationException>();
        await rig.Blobs.Invoking(b => b.DeleteAsync("invoice-files", path, CancellationToken.None)).Should().ThrowAsync<InvalidOperationException>();
        var list = async () =>
        {
            await foreach (var _ in rig.Blobs.ListAllAsync(CancellationToken.None))
            {
            }
        };
        await list.Should().ThrowAsync<InvalidOperationException>();

        rig.Gateway.StorageCalls.Should().Be(0);
        reads.Should().Be(1, "a mismatch is cached: the setting is per deployment");
    }

    [Fact(DisplayName = "OrganizationId: a fault reading the organization is not cached; the next operation asks again")]
    public async Task Organization_Fault_NotCached()
    {
        var reads = 0;
        var rig = new StoredFileRig(organizationId: _ => Interlocked.Increment(ref reads) == 1
            ? Task.FromException<Guid>(new TimeoutException("Dataverse slow"))
            : Task.FromResult(StoredFileRig.Tenant));

        await rig.Service.Invoking(s => s.StageAsync(Spec(), new MemoryStream(Pdf), CancellationToken.None)).Should().ThrowAsync<TimeoutException>();
        rig.Gateway.StorageCalls.Should().Be(0);

        (await rig.Service.StageAsync(Spec(), new MemoryStream(Pdf), CancellationToken.None)).Blob.Should().NotBeNull();
        reads.Should().Be(2);
    }

    [Fact(DisplayName = "OrganizationId: the production reader takes the id of the one organization row; no row throws")]
    public async Task Organization_ReaderReadsTheOrganizationRow()
    {
        var organization = Guid.Parse("0e900000-0000-4000-8000-0000000000aa");
        var entities = new Mock<Spaarke.Dataverse.IGenericEntityService>(MockBehavior.Strict);
        Microsoft.Xrm.Sdk.Query.QueryExpression? asked = null;
        entities.Setup(e => e.RetrieveMultipleAsync(It.IsAny<Microsoft.Xrm.Sdk.Query.QueryExpression>(), It.IsAny<CancellationToken>()))
            .Callback<Microsoft.Xrm.Sdk.Query.QueryExpression, CancellationToken>((q, _) => asked = q)
            .ReturnsAsync(new EntityCollection([new Entity("organization", organization) { ["organizationid"] = organization }]));

        (await StoredFileBlobs.ReadOrganizationIdAsync(entities.Object, CancellationToken.None)).Should().Be(organization);
        asked!.EntityName.Should().Be("organization");

        entities.Setup(e => e.RetrieveMultipleAsync(It.IsAny<Microsoft.Xrm.Sdk.Query.QueryExpression>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new EntityCollection());
        var empty = () => StoredFileBlobs.ReadOrganizationIdAsync(entities.Object, CancellationToken.None);
        await empty.Should().ThrowAsync<InvalidOperationException>();
    }

    [Fact(DisplayName = "OrganizationId must-fire (uac-r2 round 2): the PRODUCTION constructor wires the organization check; another environment's id refuses before any storage call")]
    public async Task Organization_ProductionConstructor_WiresTheCheck()
    {
        var configured = Guid.Parse("0e900000-0000-4000-8000-0000000000c1");
        var otherEnvironment = Guid.Parse("0e900000-0000-4000-8000-0000000000c2");
        var entities = new Mock<Spaarke.Dataverse.IGenericEntityService>(MockBehavior.Strict);
        entities.Setup(e => e.RetrieveMultipleAsync(It.IsAny<Microsoft.Xrm.Sdk.Query.QueryExpression>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new EntityCollection([new Entity("organization", otherEnvironment) { ["organizationid"] = otherEnvironment }]));

        // A Strict credential: any token request (the first step of any storage call) would throw, so no network call is made.
        var credential = new Mock<Azure.Core.TokenCredential>(MockBehavior.Strict);
        var blobs = new StoredFileBlobs(
            Microsoft.Extensions.Options.Options.Create(new Sprk.Bff.Api.Configuration.FinanceOptions
            {
                FileStore = new Sprk.Bff.Api.Configuration.FinanceFileStoreOptions
                {
                    BlobEndpoint = "https://stfilestoretest.blob.core.windows.net",
                    TenantId = configured.ToString(),
                },
            }),
            Microsoft.Extensions.Options.Options.Create(new Sprk.Bff.Api.Configuration.DataverseOptions { EnvironmentUrl = "https://spaarke-test.crm.dynamics.com" }),
            credential.Object,
            entities.Object,
            TimeProvider.System,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<StoredFileBlobs>.Instance);

        blobs.IsConfigured.Should().BeTrue();
        var staged = await blobs.StageAsync(StoredFilePurpose.InvoicePdf, Invoice, Guid.NewGuid(), new MemoryStream(Pdf), "application/pdf", null, CancellationToken.None);
        staged.RefusalCode.Should().Be(StoredFileRefusal.NotConfigured);
        await blobs.Invoking(b => b.EnsureEnvironmentAsync(CancellationToken.None)).Should().ThrowAsync<InvalidOperationException>().WithMessage("*OrganizationId*");

        entities.Verify(e => e.RetrieveMultipleAsync(
            It.Is<Microsoft.Xrm.Sdk.Query.QueryExpression>(q => q.EntityName == "organization"), It.IsAny<CancellationToken>()), Times.Once);
        credential.VerifyNoOtherCalls();
    }

    [Fact(DisplayName = "Stage: a purpose under the wrong parent is refused before any storage call")]
    public async Task Stage_WrongParent_Refused()
    {
        var rig = new StoredFileRig();

        var result = await rig.Service.StageAsync(Spec(purpose: StoredFilePurpose.ProcedureSource), new MemoryStream(Pdf), CancellationToken.None);

        result.RefusalCode.Should().Be(StoredFileRefusal.InvalidRequest);
        rig.Gateway.StorageCalls.Should().Be(0);
    }

    // =============================================================================================================================
    // DEF-044 (owner option B, 2026-11-05): a reuse REWRITES the same verified bytes under If-Match
    // =============================================================================================================================

    private const string InvoiceFilesContainer = "invoice-files";

    private static string PathOf(StoredFileRowSpec spec) => StoredFileBlobName.Build(StoredFileRig.Tenant, spec.Parent, spec.FileId);

    private static StoredFileRowSpec SourcedSpec() => Spec(StoredFileIds.ForSourceVersion(Submission, 7)) with
    {
        SourceDocumentId = Guid.Parse("d0c00000-0000-4000-8000-000000000001"),
        SourceCommunicationId = Guid.Parse("c0aa0000-0000-4000-8000-000000000001"),
        SourceAttachmentIdentity = "eml-part-0",
        SourceVersion = 7,
        SubmissionId = Submission,
    };

    [Fact(DisplayName = "DEF-044 must-fire: reusing a staged blob rewrites the same bytes: the ETag and Last-Modified move, the StagedBlob carries the new ETag, and no metadata or content type is dropped")]
    public async Task Stage_Reuse_RewritesTheSameBytes_ETagMoves_MetadataKept()
    {
        var rig = new StoredFileRig();
        var spec = SourcedSpec();
        var first = (await rig.Service.StageAsync(spec, new MemoryStream(Pdf), CancellationToken.None)).Blob!;
        var path = PathOf(spec);
        var stored = rig.Gateway.Get(InvoiceFilesContainer, path)!;
        first.Reused.Should().BeFalse();
        first.ETag.Should().Be(stored.ETag, "the create's ETag rides on the StagedBlob");
        var etagBefore = stored.ETag;
        var metadataBefore = new Dictionary<string, string>(stored.Metadata);
        metadataBefore.Keys.Should().Contain([StoredFileBlobs.MetadataSha256, StoredFileBlobs.MetadataPurpose, StoredFileBlobs.MetadataSubmission,
            StoredFileBlobs.MetadataEnvironment, StoredFileBlobs.MetadataSourceDocument, StoredFileBlobs.MetadataSourceCommunication,
            StoredFileBlobs.MetadataSourceAttachment, StoredFileBlobs.MetadataSourceVersion], "the stage wrote them");
        var modifiedBefore = stored.LastModified;
        rig.Gateway.Now = rig.Gateway.Now.AddHours(30);

        var again = (await rig.Service.StageAsync(spec, new MemoryStream(Pdf), CancellationToken.None)).Blob!;

        again.Reused.Should().BeTrue();
        var after = rig.Gateway.Get(InvoiceFilesContainer, path)!;
        after.ETag.Should().NotBe(etagBefore, "the rewrite moves the ETag, so a delete judged on the old one is refused");
        again.ETag.Should().Be(after.ETag, "the rewrite's ETag rides on the StagedBlob");
        after.LastModified.Should().BeAfter(modifiedBefore).And.Be(rig.Gateway.Now);
        after.Content.Should().Equal(Pdf);
        after.ContentType.Should().Be("application/pdf");
        after.Metadata.Should().BeEquivalentTo(metadataBefore, "the SHA-256, purpose, submission, environment marker and source facts survive the rewrite");
        rig.Gateway.Calls.Count(c => c.StartsWith("overwrite ", StringComparison.Ordinal)).Should().Be(1);
    }

    [Fact(DisplayName = "DEF-044 must-not-fire: a first stage writes once (create only, no rewrite) and answers the create's ETag")]
    public async Task Stage_FirstStage_NoRewrite()
    {
        var rig = new StoredFileRig();
        var spec = Spec();

        var staged = (await rig.Service.StageAsync(spec, new MemoryStream(Pdf), CancellationToken.None)).Blob!;

        staged.Reused.Should().BeFalse();
        staged.ETag.Should().Be(rig.Gateway.Get(InvoiceFilesContainer, PathOf(spec))!.ETag);
        rig.Gateway.Calls.Should().NotContain(c => c.StartsWith("overwrite ", StringComparison.Ordinal));
    }

    [Fact(DisplayName = "DEF-044 A3: after a reuse the scan rule reads Pending (the old verdict predates the new Last-Modified) until a scan newer than it lands, then Clean")]
    public async Task Stage_Reuse_ScanRule_PendingUntilTheRescan_ThenClean()
    {
        var rig = new StoredFileRig();
        var spec = Spec();
        var first = (await rig.Service.StageAsync(spec, new MemoryStream(Pdf), CancellationToken.None)).Blob!;
        var path = PathOf(spec);
        rig.Gateway.Get(InvoiceFilesContainer, path)!.Tags = StoredFileRig.CleanTags(rig.Gateway.Now.AddMinutes(1));
        (await rig.Blobs.GetScanStateAsync(InvoiceFilesContainer, path, CancellationToken.None))!.Value.State
            .Should().Be(StoredFileScanState.Clean, "scanned after it was written");

        rig.Gateway.Now = rig.Gateway.Now.AddHours(3);
        (await rig.Service.StageAsync(spec, new MemoryStream(Pdf), CancellationToken.None)).Blob!.Reused.Should().BeTrue();

        (await rig.Blobs.GetScanStateAsync(InvoiceFilesContainer, path, CancellationToken.None))!.Value.State
            .Should().Be(StoredFileScanState.Pending, "the verdict read is older than the rewrite's Last-Modified: no clean scan of THIS content yet");
        rig.Gateway.Get(InvoiceFilesContainer, path)!.Tags = StoredFileRig.CleanTags(rig.Gateway.Now.AddMinutes(1));
        (await rig.Blobs.GetScanStateAsync(InvoiceFilesContainer, path, CancellationToken.None))!.Value.State
            .Should().Be(StoredFileScanState.Clean, "the rescan landed after the rewrite");
        first.ETag.Should().NotBe(rig.Gateway.Get(InvoiceFilesContainer, path)!.ETag);
    }

    [Fact(DisplayName = "DEF-044 A3: with scanning disabled (MalwareScanningEnabled=false) a reused file is servable exactly like a fresh one, with no tag at all")]
    public async Task Stage_Reuse_ScanningDisabled_ServableLikeAFreshOne()
    {
        var rig = new StoredFileRig(malwareScanningEnabled: false);
        var spec = UploadSpec();
        await rig.Service.StageAsync(spec, new MemoryStream(Pdf), CancellationToken.None);
        var path = PathOf(spec);
        (await rig.Service.OpenStagedForProcessingAsync(StoredFilePurpose.InvoicePdf, Invoice, spec.FileId, CancellationToken.None))
            .Outcome.Should().Be(StoredFileProcessingOutcome.Ok, "a fresh stage with scanning off is servable with no tag");

        rig.Gateway.Now = rig.Gateway.Now.AddHours(3);
        (await rig.Service.StageAsync(spec, new MemoryStream(Pdf), CancellationToken.None)).Blob!.Reused.Should().BeTrue();

        rig.Gateway.Get(InvoiceFilesContainer, path)!.Tags.Should().BeEmpty("nothing scans a blob when scanning is off");
        (await rig.Blobs.GetScanStateAsync(InvoiceFilesContainer, path, CancellationToken.None))!.Value.State.Should().Be(StoredFileScanState.NotScanned);
        var read = await rig.Service.OpenStagedForProcessingAsync(StoredFilePurpose.InvoicePdf, Invoice, spec.FileId, CancellationToken.None);
        read.Outcome.Should().Be(StoredFileProcessingOutcome.Ok, "the same answer as the fresh stage");
        read.Content!.ToArray().Should().Equal(Pdf);
    }

    [Theory(DisplayName = "DEF-044 A4: a reuse whose existing blob differs in SHA-256, in length or in source is refused as today and NO rewrite is made")]
    [InlineData("sha")]
    [InlineData("length")]
    [InlineData("source")]
    public async Task Stage_Reuse_DifferentBytesOrSource_Conflict_NoRewrite(string differs)
    {
        var rig = new StoredFileRig();
        var spec = SourcedSpec();
        var path = PathOf(spec);
        var metadata = new Dictionary<string, string>
        {
            [StoredFileBlobs.MetadataSha256] = Sha(Pdf),
            [StoredFileBlobs.MetadataSourceDocument] = spec.SourceDocumentId!.Value.ToString("D"),
            [StoredFileBlobs.MetadataSourceCommunication] = spec.SourceCommunicationId!.Value.ToString("D"),
            [StoredFileBlobs.MetadataSourceAttachment] = "eml-part-0",
        };
        byte[] content = Pdf;
        switch (differs)
        {
            case "sha":
                content = Encoding.UTF8.GetBytes("%PDF-1.7 another file");
                metadata[StoredFileBlobs.MetadataSha256] = Sha(content);
                break;
            case "length":
                content = Pdf[..^1]; // recorded SHA-256 of the full file, but the stored bytes are one short
                break;
            default:
                metadata[StoredFileBlobs.MetadataSourceDocument] = Guid.NewGuid().ToString("D");
                break;
        }

        var seeded = rig.Gateway.Seed(InvoiceFilesContainer, path, content, metadata);
        var etag = seeded.ETag;
        var modified = seeded.LastModified;

        var result = await rig.Service.StageAsync(spec, new MemoryStream(Pdf), CancellationToken.None);

        result.RefusalCode.Should().Be(StoredFileRefusal.ContentConflict);
        rig.Gateway.Calls.Should().NotContain(c => c.StartsWith("overwrite ", StringComparison.Ordinal), "different bytes or another source are never rewritten");
        var kept = rig.Gateway.Get(InvoiceFilesContainer, path)!;
        kept.ETag.Should().Be(etag);
        kept.LastModified.Should().Be(modified);
        kept.Content.Should().Equal(content);
    }

    [Fact(DisplayName = "DEF-044 A5: a 412 on the rewrite reads the blob again and rewrites once more; the result is the second rewrite's ETag")]
    public async Task Stage_Reuse_412OnTheRewrite_RetriesOnce()
    {
        var rig = new StoredFileRig();
        var spec = Spec();
        await rig.Service.StageAsync(spec, new MemoryStream(Pdf), CancellationToken.None);
        var path = PathOf(spec);
        var fired = 0;
        rig.Gateway.BeforeOp = (op, name) =>
        {
            if (op == "overwrite" && fired++ == 0)
            {
                rig.Gateway.Overwrite(InvoiceFilesContainer, path, Pdf, rig.Gateway.Now); // another retry reused it first: same bytes, new ETag
            }
        };

        var staged = (await rig.Service.StageAsync(spec, new MemoryStream(Pdf), CancellationToken.None)).Blob!;

        staged.Reused.Should().BeTrue();
        staged.ETag.Should().Be(rig.Gateway.Get(InvoiceFilesContainer, path)!.ETag);
        rig.Gateway.Calls.Count(c => c.StartsWith("overwrite ", StringComparison.Ordinal)).Should().Be(2, "one 412, one retry");
        rig.Gateway.Get(InvoiceFilesContainer, path)!.Content.Should().Equal(Pdf);
    }

    [Fact(DisplayName = "DEF-044 A5: a second 412 is the stage's retryable failure (an exception, not a refusal or a Reused answer); the blob is intact")]
    public async Task Stage_Reuse_412Twice_IsTheRetryableFailure()
    {
        var rig = new StoredFileRig();
        var spec = Spec();
        await rig.Service.StageAsync(spec, new MemoryStream(Pdf), CancellationToken.None);
        var path = PathOf(spec);
        rig.Gateway.BeforeOp = (op, _) =>
        {
            if (op == "overwrite")
            {
                rig.Gateway.Overwrite(InvoiceFilesContainer, path, Pdf, rig.Gateway.Now); // a writer that always gets there first
            }
        };

        var act = () => rig.Service.StageAsync(spec, new MemoryStream(Pdf), CancellationToken.None);

        (await act.Should().ThrowAsync<InvalidOperationException>()).WithMessage("*retry*");
        rig.Gateway.Calls.Count(c => c.StartsWith("overwrite ", StringComparison.Ordinal)).Should().Be(2, "one retry, no more");
        rig.Gateway.Get(InvoiceFilesContainer, path)!.Content.Should().Equal(Pdf);
    }

    [Fact(DisplayName = "DEF-044 A4/A5: a 412 because the blob now holds OTHER bytes is judged again and refused as a conflict, with no further rewrite")]
    public async Task Stage_Reuse_412ThenOtherBytes_IsAConflict()
    {
        var rig = new StoredFileRig();
        var spec = Spec();
        await rig.Service.StageAsync(spec, new MemoryStream(Pdf), CancellationToken.None);
        var path = PathOf(spec);
        var other = Encoding.UTF8.GetBytes("different bytes written meanwhile");
        rig.Gateway.BeforeOp = (op, _) =>
        {
            if (op == "overwrite")
            {
                rig.Gateway.Overwrite(InvoiceFilesContainer, path, other, rig.Gateway.Now);
            }
        };

        var result = await rig.Service.StageAsync(spec, new MemoryStream(Pdf), CancellationToken.None);

        result.RefusalCode.Should().Be(StoredFileRefusal.ContentConflict);
        rig.Gateway.Calls.Count(c => c.StartsWith("overwrite ", StringComparison.Ordinal)).Should().Be(1);
        rig.Gateway.Get(InvoiceFilesContainer, path)!.Content.Should().Equal(other, "the blob that was found is left as it was");
    }

    [Theory(DisplayName = "DEF-044 A5: a blob deleted between the read and the rewrite is created afresh (as the first write: Reused false, with the create's ETag)")]
    [InlineData("overwrite-answers-404")]
    [InlineData("overwrite-answers-412-then-gone")]
    public async Task Stage_Reuse_BlobVanishedBeforeTheRewrite_CreatesAfresh(string how)
    {
        var rig = new StoredFileRig();
        var spec = Spec();
        await rig.Service.StageAsync(spec, new MemoryStream(Pdf), CancellationToken.None);
        var path = PathOf(spec);
        var removed = false;
        rig.Gateway.BeforeOp = (op, _) =>
        {
            if (how == "overwrite-answers-404" && op == "overwrite" && !removed)
            {
                removed = rig.Gateway.Remove(InvoiceFilesContainer, path);
            }

            if (how == "overwrite-answers-412-then-gone")
            {
                if (op == "overwrite" && !removed)
                {
                    rig.Gateway.Overwrite(InvoiceFilesContainer, path, Pdf, rig.Gateway.Now); // 412 ...
                }
                else if (op == "props" && !removed && rig.Gateway.Calls.Count(c => c.StartsWith("overwrite ", StringComparison.Ordinal)) == 1)
                {
                    removed = rig.Gateway.Remove(InvoiceFilesContainer, path); // ... and the blob is gone at the read that follows
                }
            }
        };

        var staged = (await rig.Service.StageAsync(spec, new MemoryStream(Pdf), CancellationToken.None)).Blob!;

        removed.Should().BeTrue("the blob really vanished mid-stage");
        staged.Reused.Should().BeFalse("nothing was reused: this stage wrote the blob");
        var blob = rig.Gateway.Get(InvoiceFilesContainer, path)!;
        staged.ETag.Should().Be(blob.ETag);
        blob.Content.Should().Equal(Pdf);
        blob.Metadata.Should().ContainKey(StoredFileBlobs.MetadataSha256).WhoseValue.Should().Be(Sha(Pdf));
        blob.Metadata.Should().ContainKey(StoredFileBlobs.MetadataEnvironment, "a fresh create carries the stage's own metadata");
    }

    [Fact(DisplayName = "Stage: re-staging the same bytes reuses the blob; different bytes under the id are refused and the blob is unchanged (write-once per content)")]
    public async Task Stage_WriteOnce()
    {
        var rig = new StoredFileRig();
        var spec = Spec();
        (await rig.Service.StageAsync(spec, new MemoryStream(Pdf), CancellationToken.None)).Blob!.Reused.Should().BeFalse();

        var again = await rig.Service.StageAsync(spec, new MemoryStream(Pdf), CancellationToken.None);
        again.Blob!.Reused.Should().BeTrue();

        var other = Encoding.UTF8.GetBytes("different bytes");
        var conflict = await rig.Service.StageAsync(spec, new MemoryStream(other), CancellationToken.None);
        conflict.RefusalCode.Should().Be(StoredFileRefusal.ContentConflict);
        rig.Gateway.Get("invoice-files", again.Blob.BlobPath)!.Content.Should().Equal(Pdf);
    }

    [Theory(DisplayName = "Stage: the same bytes under the id from another source document, communication or eml part are refused; the same source is reused")]
    [InlineData("document")]
    [InlineData("communication")]
    [InlineData("attachment")]
    [InlineData("attachment-absent")]
    public async Task Stage_SameBytesFromAnotherSource_IsRefused(string differs)
    {
        var rig = new StoredFileRig();
        var spec = Spec() with
        {
            SourceDocumentId = Guid.NewGuid(),
            SourceCommunicationId = Guid.NewGuid(),
            SourceAttachmentIdentity = "eml-part-0",
            SourceVersion = 7,
        };
        var first = (await rig.Service.StageAsync(spec, new MemoryStream(Pdf), CancellationToken.None)).Blob!;
        (await rig.Service.StageAsync(spec with { SourceVersion = 8 }, new MemoryStream(Pdf), CancellationToken.None)).Blob!.Reused
            .Should().BeTrue("the same source at another version is a retry");

        var other = differs switch
        {
            "document" => spec with { SourceDocumentId = Guid.NewGuid() },
            "communication" => spec with { SourceCommunicationId = Guid.NewGuid() },
            "attachment" => spec with { SourceAttachmentIdentity = "eml-part-1" },
            _ => spec with { SourceAttachmentIdentity = null },
        };
        var refused = await rig.Service.StageAsync(other, new MemoryStream(Pdf), CancellationToken.None);

        refused.RefusalCode.Should().Be(StoredFileRefusal.ContentConflict);
        rig.Gateway.Get("invoice-files", first.BlobPath)!.Metadata[StoredFileBlobs.MetadataSourceDocument]
            .Should().Be(spec.SourceDocumentId!.Value.ToString("D"), "the blob is left unchanged");
    }

    [Fact(DisplayName = "Stage: a non-seekable stream is buffered and staged; not configured refuses with no call")]
    public async Task Stage_NonSeekable_AndNotConfigured()
    {
        var rig = new StoredFileRig();
        var result = await rig.Service.StageAsync(Spec(), new NonSeekable(Pdf), CancellationToken.None);
        result.Blob!.Sha256.Should().Be(Sha(Pdf));
        result.Blob.SizeBytes.Should().Be(Pdf.Length);

        var off = new StoredFileRig(configured: false);
        (await off.Service.StageAsync(Spec(), new MemoryStream(Pdf), CancellationToken.None)).RefusalCode.Should().Be(StoredFileRefusal.NotConfigured);
        off.Gateway.StorageCalls.Should().Be(0);
    }

    [Fact(DisplayName = "Stage: a firm-visible copy (a source set) is refused; a firm-visible supporting file too")]
    public async Task Stage_FirmVisibleRule()
    {
        var rig = new StoredFileRig();
        (await rig.Service.StageAsync(Spec() with { FirmVisible = true, SourceDocumentId = Guid.NewGuid() }, new MemoryStream(Pdf), CancellationToken.None))
            .RefusalCode.Should().Be(StoredFileRefusal.InvalidRequest);
        (await rig.Service.StageAsync(Spec(purpose: StoredFilePurpose.InvoiceSupportingFile) with { FirmVisible = true }, new MemoryStream(Pdf), CancellationToken.None))
            .RefusalCode.Should().Be(StoredFileRefusal.InvalidRequest);
        (await rig.Service.StageAsync(Spec() with { FirmVisible = true }, new MemoryStream(Pdf), CancellationToken.None)).IsStaged.Should().BeTrue();
        rig.Gateway.Names.Should().HaveCount(1);
    }

    // =============================================================================================================================
    // BuildRow
    // =============================================================================================================================

    [Fact(DisplayName = "BuildRow sets Not yet servable and every authorization column, the owner and the creator person")]
    public void BuildRow_SetsEveryAuthorizationColumn()
    {
        var rig = new StoredFileRig();
        var doc = Guid.NewGuid();
        var comm = Guid.NewGuid();
        var person = Guid.NewGuid();
        var spec = Spec() with
        {
            SourceDocumentId = doc,
            SourceCommunicationId = comm,
            SourceAttachmentIdentity = "part-2",
            SourceVersion = 77,
            SourceSha256 = Sha(Pdf),
        };
        var path = StoredFileBlobName.Build(StoredFileRig.Tenant, Invoice, spec.FileId);

        var row = rig.Service.BuildRow(spec, new StagedBlob("invoice-files", path, Sha(Pdf), Pdf.Length, false), RecordOwnerResolution.Owned(StoredFileRig.TeamId), person).Target;

        row.LogicalName.Should().Be("sprk_storedfile");
        row.Id.Should().Be(spec.FileId);
        row.GetAttributeValue<OptionSetValue>("sprk_filestatus").Value.Should().Be(100000000);
        row.GetAttributeValue<OptionSetValue>("sprk_purpose").Value.Should().Be(100000001);
        row.GetAttributeValue<bool>("sprk_firmvisible").Should().BeFalse();
        row.GetAttributeValue<EntityReference>("sprk_invoice").Should().BeEquivalentTo(new EntityReference("sprk_invoice", InvoiceId));
        row.Contains("sprk_procedureversion").Should().BeFalse();
        row.Contains("sprk_billingexport").Should().BeFalse();
        row.GetAttributeValue<EntityReference>("sprk_sourcedocument").Id.Should().Be(doc);
        row.GetAttributeValue<EntityReference>("sprk_sourcecommunication").Id.Should().Be(comm);
        row["sprk_sourceattachmentidentity"].Should().Be("part-2");
        row["sprk_sourceversion"].Should().Be("77");
        row["sprk_sourcesha256"].Should().Be(Sha(Pdf));
        row["sprk_sha256"].Should().Be(Sha(Pdf));
        row["sprk_contenttype"].Should().Be("application/pdf");
        row["sprk_sizebytes"].Should().Be(Pdf.Length);
        row["sprk_blobpath"].Should().Be(path);
        row.GetAttributeValue<EntityReference>("ownerid").Should().BeEquivalentTo(new EntityReference("team", StoredFileRig.TeamId));
        row.GetAttributeValue<EntityReference>("sprk_createdbyperson").Id.Should().Be(person);
    }

    [Fact(DisplayName = "BuildRow refuses a refused owner and a blob that is not the spec's")]
    public void BuildRow_Refuses()
    {
        var rig = new StoredFileRig();
        var spec = Spec();
        var path = StoredFileBlobName.Build(StoredFileRig.Tenant, Invoice, spec.FileId);

        ((Action)(() => rig.Service.BuildRow(spec, new StagedBlob("invoice-files", path, Sha(Pdf), 1, false), RecordOwnerResolution.Refused("x", "y"), null)))
            .Should().Throw<ArgumentException>();
        ((Action)(() => rig.Service.BuildRow(spec, new StagedBlob("procedures", path, Sha(Pdf), 1, false), RecordOwnerResolution.Owned(StoredFileRig.TeamId), null)))
            .Should().Throw<ArgumentException>();
        var otherFile = StoredFileBlobName.Build(StoredFileRig.Tenant, Invoice, Guid.NewGuid());
        ((Action)(() => rig.Service.BuildRow(spec, new StagedBlob("invoice-files", otherFile, Sha(Pdf), 1, false), RecordOwnerResolution.Owned(StoredFileRig.TeamId), null)))
            .Should().Throw<ArgumentException>();
    }

    // =============================================================================================================================
    // Flip
    // =============================================================================================================================

    [Fact(DisplayName = "Flip: present and equal → one IfRowVersionMatches update to Servable")]
    public async Task Flip_PresentAndEqual_Flips()
    {
        var rig = new StoredFileRig();
        var file = Guid.NewGuid();
        var version = rig.SeedFile(file, Invoice, Pdf, StoredFileStatus.NotYetServable).RowVersion;

        var result = await rig.Service.FlipToServableAsync(file, CancellationToken.None);

        result.Outcome.Should().Be(StoredFileFlipOutcome.Flipped);
        rig.Dataverse.Rows[file].GetAttributeValue<OptionSetValue>("sprk_filestatus").Value.Should().Be(100000001);
        rig.Dataverse.Mock.Verify(e => e.UpdateIfRowVersionMatchesAsync("sprk_storedfile", file, version, It.Is<Dictionary<string, object>>(f => f.Count == 1), It.IsAny<CancellationToken>()), Moq.Times.Once);
    }

    [Fact(DisplayName = "Flip: missing blob → definitive, no update")]
    public async Task Flip_Missing_Definitive()
    {
        var rig = new StoredFileRig();
        var file = Guid.NewGuid();
        rig.SeedFile(file, Invoice, Pdf, StoredFileStatus.NotYetServable);
        await rig.Gateway.DeleteIfExistsAsync("invoice-files", StoredFileBlobName.Build(StoredFileRig.Tenant, Invoice, file), ifMatch: null, CancellationToken.None);

        var result = await rig.Service.FlipToServableAsync(file, CancellationToken.None);

        result.Should().Be(new StoredFileFlipResult(StoredFileFlipOutcome.Definitive, StoredFileRefusal.BlobMissing));
        rig.Dataverse.Calls.Should().NotContain(c => c.StartsWith("update", StringComparison.Ordinal));
    }

    [Fact(DisplayName = "Flip: SHA different → definitive, no update")]
    public async Task Flip_Mismatch_Definitive()
    {
        var rig = new StoredFileRig();
        var file = Guid.NewGuid();
        rig.SeedFile(file, Invoice, Pdf, StoredFileStatus.NotYetServable);
        rig.Gateway.Overwrite("invoice-files", StoredFileBlobName.Build(StoredFileRig.Tenant, Invoice, file), Encoding.UTF8.GetBytes("tampered"), rig.Gateway.Now);

        var result = await rig.Service.FlipToServableAsync(file, CancellationToken.None);

        result.Should().Be(new StoredFileFlipResult(StoredFileFlipOutcome.Definitive, StoredFileRefusal.HashMismatch));
        rig.Dataverse.Calls.Should().NotContain(c => c.StartsWith("update", StringComparison.Ordinal));
    }

    [Fact(DisplayName = "Flip: row version changed → concurrency result, nothing written")]
    public async Task Flip_Concurrency()
    {
        var rig = new StoredFileRig();
        var file = Guid.NewGuid();
        rig.SeedFile(file, Invoice, Pdf, StoredFileStatus.NotYetServable);
        rig.Dataverse.BumpVersionBeforeNextUpdate = true;

        var result = await rig.Service.FlipToServableAsync(file, CancellationToken.None);

        result.Outcome.Should().Be(StoredFileFlipOutcome.Concurrency);
        rig.Dataverse.Rows[file].GetAttributeValue<OptionSetValue>("sprk_filestatus").Value.Should().Be(100000000);
    }

    [Fact(DisplayName = "Flip: a storage fault throws (the caller retries)")]
    public async Task Flip_StorageFault_Throws()
    {
        var rig = new StoredFileRig();
        var file = Guid.NewGuid();
        rig.SeedFile(file, Invoice, Pdf, StoredFileStatus.NotYetServable);
        rig.Gateway.FailEverything = new RequestFailedException(500, "storage down");

        var act = () => rig.Service.FlipToServableAsync(file, CancellationToken.None);

        await act.Should().ThrowAsync<RequestFailedException>();
        rig.Dataverse.Calls.Should().NotContain(c => c.StartsWith("update", StringComparison.Ordinal));
    }

    [Fact(DisplayName = "Flip: a path that is not the row's own, a Removed row and an unknown row are definitive, no storage read; Servable is a no-op")]
    public async Task Flip_NotFlippable()
    {
        var rig = new StoredFileRig();
        var foreign = Guid.NewGuid();
        rig.SeedFile(foreign, Invoice, Pdf, StoredFileStatus.NotYetServable,
            blobPathOverride: StoredFileBlobName.Build(StoredFileRig.Tenant, new StoredFileParent(StoredFileParentKind.Invoice, Guid.NewGuid()), foreign));
        var removed = Guid.NewGuid();
        rig.SeedFile(removed, Invoice, Pdf, StoredFileStatus.Removed);
        var servable = Guid.NewGuid();
        rig.SeedFile(servable, Invoice, Pdf, StoredFileStatus.Servable);
        var before = rig.Gateway.StorageCalls;

        (await rig.Service.FlipToServableAsync(foreign, CancellationToken.None)).RefusalCode.Should().Be(StoredFileRefusal.RowNotFlippable);
        (await rig.Service.FlipToServableAsync(removed, CancellationToken.None)).RefusalCode.Should().Be(StoredFileRefusal.RowNotFlippable);
        (await rig.Service.FlipToServableAsync(Guid.NewGuid(), CancellationToken.None)).RefusalCode.Should().Be(StoredFileRefusal.RowNotFlippable);
        (await rig.Service.FlipToServableAsync(servable, CancellationToken.None)).Outcome.Should().Be(StoredFileFlipOutcome.AlreadyServable);
        rig.Gateway.StorageCalls.Should().Be(before);
        rig.Dataverse.Calls.Should().NotContain(c => c.StartsWith("update", StringComparison.Ordinal));
    }

    // =============================================================================================================================
    // Upload and app create
    // =============================================================================================================================

    [Theory(DisplayName = "Upload must-fire: a caller step 0 refuses is refused before any read or write")]
    [InlineData(StepZeroCallerKind.FlagTrue)]
    [InlineData(StepZeroCallerKind.NoSystemUserRow)]
    [InlineData(StepZeroCallerKind.FlagReadFault)]
    [InlineData(StepZeroCallerKind.LookupFault)]
    public async Task Upload_StepZeroRefuses_BeforeAnything(StepZeroCallerKind kind)
    {
        var rig = new StoredFileRig(stepZero: kind);
        rig.Probe.Grant("sprk_invoices", InvoiceId, Spaarke.Dataverse.AccessRights.Read | Spaarke.Dataverse.AccessRights.Write);

        var result = await rig.Service.UploadForCallerAsync(StoredFileRig.Caller(), "token", StoredFilePurpose.InvoiceSupportingFile, Invoice, "a.pdf", "application/pdf", new MemoryStream(Pdf), CancellationToken.None);

        result.RefusalCode.Should().Be(StoredFileRefusal.CallerNotInternal);
        rig.Probe.Calls.Should().BeEmpty();
        rig.Gateway.StorageCalls.Should().Be(0);
        rig.Dataverse.Calls.Should().BeEmpty();
    }

    [Fact(DisplayName = "094 InvoicePdf writer guard (must fire): the caller upload and the app create refuse an InvoicePdf onto an existing invoice - no blob, no row")]
    public async Task InvoicePdf_OutsideTheCommit_IsRefused_NothingWritten()
    {
        var rig = new StoredFileRig();
        rig.Probe.Grant("sprk_invoices", InvoiceId, Spaarke.Dataverse.AccessRights.Read | Spaarke.Dataverse.AccessRights.Write);

        var upload = await rig.Service.UploadForCallerAsync(StoredFileRig.Caller(), "token", StoredFilePurpose.InvoicePdf, Invoice, "a.pdf", "application/pdf", new MemoryStream(Pdf), CancellationToken.None);
        var app = await rig.Service.CreateForAppAsync(Spec(), new MemoryStream(Pdf), requestedBy: null, CancellationToken.None);

        upload.RefusalCode.Should().Be(StoredFileRefusal.InvalidRequest);
        app.RefusalCode.Should().Be(StoredFileRefusal.InvalidRequest);
        rig.Gateway.StorageCalls.Should().Be(0);
        rig.Dataverse.Writes.Should().Be(0);
        rig.Owners.Verify(o => o.ResolveOwnerAsync(It.IsAny<RecordOwnershipContext>(), It.IsAny<CancellationToken>()), Moq.Times.Never);
    }

    [Fact(DisplayName = "094 InvoicePdf writer guard (must not fire): the caller upload of a supporting file onto the invoice is created")]
    public async Task SupportingFile_OntoTheInvoice_IsCreated()
    {
        var rig = new StoredFileRig();
        rig.Probe.Grant("sprk_invoices", InvoiceId, Spaarke.Dataverse.AccessRights.Write);

        var upload = await rig.Service.UploadForCallerAsync(StoredFileRig.Caller(), "token", StoredFilePurpose.InvoiceSupportingFile, Invoice, "a.pdf", "application/pdf", new MemoryStream(Pdf), CancellationToken.None);

        upload.IsCreated.Should().BeTrue();
    }

    [Fact(DisplayName = "Upload must-fire: no Write on the parent → refused, no blob, no row")]
    public async Task Upload_NoWrite_Refused()
    {
        var rig = new StoredFileRig();
        rig.Probe.Grant("sprk_invoices", InvoiceId, Spaarke.Dataverse.AccessRights.Read);

        var result = await rig.Service.UploadForCallerAsync(StoredFileRig.Caller(), "token", StoredFilePurpose.InvoiceSupportingFile, Invoice, "a.pdf", "application/pdf", new MemoryStream(Pdf), CancellationToken.None);

        result.RefusalCode.Should().Be(StoredFileRefusal.NoWriteOnParent);
        rig.Probe.Calls.Should().ContainSingle().Which.Should().Be(("sprk_invoices", InvoiceId, "token"));
        rig.Gateway.StorageCalls.Should().Be(0);
        rig.Dataverse.Writes.Should().Be(0);
    }

    [Fact(DisplayName = "Upload must-fire: a failed row write deletes the staged blob and rethrows")]
    public async Task Upload_RowWriteFails_BlobDeleted()
    {
        var rig = new StoredFileRig();
        rig.Probe.Grant("sprk_invoices", InvoiceId, Spaarke.Dataverse.AccessRights.Write);
        rig.Dataverse.CreateFault = new InvalidOperationException("Dataverse refused the create");

        var act = () => rig.Service.UploadForCallerAsync(StoredFileRig.Caller(), "token", StoredFilePurpose.InvoiceSupportingFile, Invoice, "a.pdf", "application/pdf", new MemoryStream(Pdf), CancellationToken.None);

        await act.Should().ThrowAsync<InvalidOperationException>();
        rig.Gateway.Names.Should().BeEmpty();
        rig.Gateway.Calls.Should().Contain(c => c.StartsWith("delete invoice-files/", StringComparison.Ordinal));
    }

    [Fact(DisplayName = "Upload must-not-fire: an internal caller with Write gets a Servable, not firm-visible row owned through the resolver, stamped with the caller")]
    public async Task Upload_Succeeds()
    {
        var rig = new StoredFileRig();
        rig.Probe.Grant("sprk_invoices", InvoiceId, Spaarke.Dataverse.AccessRights.Write);

        var result = await rig.Service.UploadForCallerAsync(StoredFileRig.Caller(), "token", StoredFilePurpose.InvoiceSupportingFile, Invoice, "a.pdf", "application/pdf", new MemoryStream(Pdf), CancellationToken.None);

        result.IsCreated.Should().BeTrue();
        var row = rig.Dataverse.Rows[result.FileId!.Value];
        row.GetAttributeValue<OptionSetValue>("sprk_filestatus").Value.Should().Be(100000001);
        row.GetAttributeValue<bool>("sprk_firmvisible").Should().BeFalse();
        row.GetAttributeValue<EntityReference>("sprk_createdbyperson").Id.Should().Be(StatedCaller.SystemUserId);
        rig.Owners.Verify(o => o.ResolveOwnerAsync(It.Is<RecordOwnershipContext>(c => c.TargetEntityLogicalName == "sprk_invoice" && c.TargetRecordId == InvoiceId), It.IsAny<CancellationToken>()), Moq.Times.Once);
    }

    [Fact(DisplayName = "App create: stage → row → flip; a retry with the same deterministic id completes without a second row or blob")]
    public async Task CreateForApp_RetryIsIdempotent()
    {
        var rig = new StoredFileRig();
        var spec = Spec(StoredFileIds.ForUpload(Submission), StoredFilePurpose.InvoiceSupportingFile) with { SubmissionId = Submission };

        (await rig.Service.CreateForAppAsync(spec, new MemoryStream(Pdf), requestedBy: null, CancellationToken.None)).IsCreated.Should().BeTrue();

        // The retry meets the row (create answers "exists") and the blob (reused).
        rig.Dataverse.CreateFault = new InvalidOperationException("duplicate key");
        (await rig.Service.CreateForAppAsync(spec, new MemoryStream(Pdf), requestedBy: null, CancellationToken.None)).IsCreated.Should().BeTrue();
        rig.Dataverse.Rows.Should().HaveCount(1);
        rig.Gateway.Names.Should().HaveCount(1);
    }

    [Fact(DisplayName = "Must-fire (review F3): a failed create whose re-read ALSO faults keeps the blob (the row may have committed)")]
    public async Task CreateFails_RereadFaults_BlobKept()
    {
        var rig = new StoredFileRig();
        rig.Dataverse.CreateFault = new TimeoutException("response lost");
        rig.Dataverse.RetrieveFault = new TimeoutException("Dataverse slow");
        var spec = Spec(purpose: StoredFilePurpose.InvoiceSupportingFile);

        var act = () => rig.Service.CreateForAppAsync(spec, new MemoryStream(Pdf), requestedBy: null, CancellationToken.None);

        await act.Should().ThrowAsync<TimeoutException>();
        rig.Gateway.Get("invoice-files", StoredFileBlobName.Build(StoredFileRig.Tenant, Invoice, spec.FileId)).Should().NotBeNull();
        rig.Gateway.Calls.Should().NotContain(c => c.StartsWith("delete", StringComparison.Ordinal));
    }

    [Fact(DisplayName = "Must-fire (#4484): a timeout of that re-read (a cancellation the caller did not ask for) is 'not known': the create's own fault is thrown and the blob is kept")]
    public async Task CreateFails_RereadTimesOut_TheCreateFaultIsThrown_BlobKept()
    {
        var rig = new StoredFileRig();
        rig.Dataverse.CreateFault = new InvalidOperationException("Dataverse refused the create");
        rig.Dataverse.RetrieveFault = new TaskCanceledException("simulated Dataverse timeout");
        var spec = Spec(purpose: StoredFilePurpose.InvoiceSupportingFile);

        var act = () => rig.Service.CreateForAppAsync(spec, new MemoryStream(Pdf), requestedBy: null, CancellationToken.None);

        await act.Should().ThrowAsync<InvalidOperationException>();
        rig.Gateway.Get("invoice-files", StoredFileBlobName.Build(StoredFileRig.Tenant, Invoice, spec.FileId)).Should().NotBeNull();
        rig.Gateway.Calls.Should().NotContain(c => c.StartsWith("delete", StringComparison.Ordinal));
    }

    [Fact(DisplayName = "Must-not-fire (#4484): the caller's own cancellation during that re-read is a cancellation")]
    public async Task CreateFails_CallerCancelsDuringTheReread_IsThrown()
    {
        var rig = new StoredFileRig();
        using var cts = new CancellationTokenSource();
        rig.Dataverse.CreateFault = new InvalidOperationException("Dataverse refused the create");
        rig.Dataverse.Mock.Setup(e => e.RetrieveAsync("sprk_storedfile", It.IsAny<Guid>(), It.IsAny<string[]>(), It.IsAny<CancellationToken>()))
            .Returns(() =>
            {
                cts.Cancel();
                return Task.FromException<Entity>(new OperationCanceledException(cts.Token));
            });

        var act = () => rig.Service.CreateForAppAsync(Spec(purpose: StoredFilePurpose.InvoiceSupportingFile), new MemoryStream(Pdf), requestedBy: null, cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact(DisplayName = "Must-fire (review F3): a failed create over a REUSED blob (another attempt's) never deletes it")]
    public async Task CreateFails_ReusedBlob_Kept()
    {
        var rig = new StoredFileRig();
        var spec = Spec(StoredFileIds.ForUpload(Submission), StoredFilePurpose.InvoiceSupportingFile) with { SubmissionId = Submission };
        (await rig.Service.StageAsync(spec, new MemoryStream(Pdf), CancellationToken.None)).IsStaged.Should().BeTrue(); // the other attempt
        rig.Dataverse.CreateFault = new TimeoutException("transient");

        var act = () => rig.Service.CreateForAppAsync(spec, new MemoryStream(Pdf), requestedBy: null, CancellationToken.None);

        await act.Should().ThrowAsync<TimeoutException>();
        rig.Gateway.Get("invoice-files", StoredFileBlobName.Build(StoredFileRig.Tenant, Invoice, spec.FileId)).Should().NotBeNull();
    }

    [Fact(DisplayName = "App create: a refused owner writes nothing")]
    public async Task CreateForApp_OwnerRefused_NothingWritten()
    {
        var rig = new StoredFileRig { OwnerAnswer = RecordOwnerResolution.Refused("record_owner_no_source", "none") };

        var result = await rig.Service.CreateForAppAsync(Spec(purpose: StoredFilePurpose.InvoiceSupportingFile), new MemoryStream(Pdf), requestedBy: null, CancellationToken.None);

        result.RefusalCode.Should().Be(StoredFileRefusal.OwnerUnresolved);
        rig.Gateway.StorageCalls.Should().Be(0);
        rig.Dataverse.Writes.Should().Be(0);
    }

    [Fact(DisplayName = "Official release file (Q-700-1): a rules release bundle under a rule set is asked the Official release question, never its own")]
    public async Task CreateOfficialRulesReleaseFile_AsksTheOfficialQuestion()
    {
        var rig = new StoredFileRig();
        var spec = Spec(purpose: StoredFilePurpose.RulesReleaseBundle, parent: new StoredFileParent(StoredFileParentKind.RuleSet, Guid.NewGuid()))
            with
        { ContentType = "application/json", Name = "bundle.json" };
        var admin = Guid.NewGuid();

        var result = await rig.Service.CreateOfficialRulesReleaseFileAsync(spec, new MemoryStream(Pdf), admin, CancellationToken.None);

        result.IsCreated.Should().BeTrue();
        rig.OwnerContexts.Should().ContainSingle();
        rig.OwnerContexts[0].OfficialRulesRelease.Should().BeTrue();
        rig.OwnerContexts[0].ChildEntityLogicalName.Should().Be("sprk_storedfile");
        rig.OwnerContexts[0].RequestedBy!.SystemUserId.Should().Be(admin);
    }

    [Fact(DisplayName = "Official release file (Q-700-1, must not fire): any other file is refused before any read or write")]
    public async Task CreateOfficialRulesReleaseFile_RefusesEveryOtherFile()
    {
        var ruleSet = new StoredFileParent(StoredFileParentKind.RuleSet, Guid.NewGuid());
        var bundle = Spec(purpose: StoredFilePurpose.RulesReleaseBundle, parent: ruleSet) with { ContentType = "application/json", Name = "bundle.json" };
        var others = new[]
        {
            Spec(purpose: StoredFilePurpose.InvoiceSupportingFile),
            bundle with { Parent = new StoredFileParent(StoredFileParentKind.RuleSimulation, Guid.NewGuid()) },
            bundle with { FirmVisible = true },
            bundle with { SourceDocumentId = Guid.NewGuid() },
        };

        foreach (var spec in others)
        {
            var rig = new StoredFileRig();
            var result = await rig.Service.CreateOfficialRulesReleaseFileAsync(spec, new MemoryStream(Pdf), Guid.NewGuid(), CancellationToken.None);
            result.RefusalCode.Should().Be(StoredFileRefusal.InvalidRequest);
            rig.OwnerContexts.Should().BeEmpty();
            rig.Gateway.StorageCalls.Should().Be(0);
            rig.Dataverse.Writes.Should().Be(0);
        }
    }

    [Fact(DisplayName = "App create (Q-700-1, must not fire): a rules release bundle through the generic create keeps the row's own question")]
    public async Task CreateForApp_RulesReleaseBundle_KeepsItsOwnQuestion()
    {
        var rig = new StoredFileRig();
        var spec = Spec(purpose: StoredFilePurpose.RulesReleaseBundle, parent: new StoredFileParent(StoredFileParentKind.RuleSet, Guid.NewGuid()))
            with
        { ContentType = "application/json", Name = "bundle.json" };

        await rig.Service.CreateForAppAsync(spec, new MemoryStream(Pdf), Guid.NewGuid(), CancellationToken.None);

        rig.OwnerContexts.Should().ContainSingle().Which.OfficialRulesRelease.Should().BeFalse();
    }

    private static StoredFileRowSpec ChangeSetReportSpec() =>
        Spec(purpose: StoredFilePurpose.RulesSimulationReport, parent: new StoredFileParent(StoredFileParentKind.RuleSimulation, Guid.NewGuid()))
            with
        { ContentType = "application/json", Name = "recalculation.json" };

    [Fact(DisplayName = "413a-2b (D6): a change-set report is asked the change-set question (no parent, no caller), never its own; the requester is only recorded")]
    public async Task CreateRulesChangeSetReportFile_AsksTheChangeSetQuestion()
    {
        var rig = new StoredFileRig();
        var requester = Guid.NewGuid();

        var result = await rig.Service.CreateRulesChangeSetReportFileAsync(ChangeSetReportSpec(), new MemoryStream(Pdf), requester, CancellationToken.None);

        result.IsCreated.Should().BeTrue();
        var question = rig.OwnerContexts.Should().ContainSingle().Subject;
        question.RulesChangeSet.Should().BeTrue();
        question.OfficialRulesRelease.Should().BeFalse();
        question.ChildEntityLogicalName.Should().Be("sprk_storedfile");
        question.Parents.Should().BeEmpty();
        question.CallerSystemUserId.Should().BeNull("the requester's business unit decides nothing (D6)");
        question.CallerObjectId.Should().BeNull();
        question.RequestedBy!.SystemUserId.Should().Be(requester);
    }

    [Fact(DisplayName = "413a-2b (D6, must not fire): any other file is refused before any read or write")]
    public async Task CreateRulesChangeSetReportFile_RefusesEveryOtherFile()
    {
        var report = ChangeSetReportSpec();
        var others = new[]
        {
            Spec(purpose: StoredFilePurpose.InvoiceSupportingFile),
            report with { Purpose = StoredFilePurpose.RulesReleaseBundle },
            report with { Parent = new StoredFileParent(StoredFileParentKind.RuleSet, Guid.NewGuid()) },
            report with { FirmVisible = true },
            report with { SourceDocumentId = Guid.NewGuid() },
        };

        foreach (var spec in others)
        {
            var rig = new StoredFileRig();
            var result = await rig.Service.CreateRulesChangeSetReportFileAsync(spec, new MemoryStream(Pdf), Guid.NewGuid(), CancellationToken.None);
            result.RefusalCode.Should().Be(StoredFileRefusal.InvalidRequest);
            rig.OwnerContexts.Should().BeEmpty();
            rig.Gateway.StorageCalls.Should().Be(0);
            rig.Dataverse.Writes.Should().Be(0);
        }
    }

    // uac-r2 pass 1 F3: the remaining refusal clauses of CreateRulesChangeSetReportFileAsync, one case each. Every case is a report
    // spec that passes StoredFileRowSpec.Invalid() and every other clause, so only its own clause can refuse it (the first case, an
    // empty file id, is the Invalid() clause itself).
    [Theory(DisplayName = "413a-2b (D6, must fire): each remaining refusal clause of the change-set report create refuses on its own, before any read or write")]
    [InlineData("invalid spec (no file id)")]
    [InlineData("source communication")]
    [InlineData("source attachment identity")]
    [InlineData("source version")]
    [InlineData("source SHA-256")]
    [InlineData("submission id")]
    public async Task CreateRulesChangeSetReportFile_RefusesEachRemainingClause(string clause)
    {
        var report = ChangeSetReportSpec();
        var spec = clause switch
        {
            "invalid spec (no file id)" => report with { FileId = Guid.Empty },
            "source communication" => report with { SourceCommunicationId = Guid.NewGuid() },
            "source attachment identity" => report with { SourceAttachmentIdentity = "attachment-1" },
            "source version" => report with { SourceVersion = 1 },
            "source SHA-256" => report with { SourceSha256 = new string('a', 64) },
            "submission id" => report with { SubmissionId = Guid.NewGuid() },
            _ => throw new ArgumentOutOfRangeException(nameof(clause), clause, null),
        };
        if (clause != "invalid spec (no file id)")
            spec.Invalid().Should().BeNull("the case must reach its own clause, not the spec check");
        var rig = new StoredFileRig();

        var result = await rig.Service.CreateRulesChangeSetReportFileAsync(spec, new MemoryStream(Pdf), Guid.NewGuid(), CancellationToken.None);

        result.RefusalCode.Should().Be(StoredFileRefusal.InvalidRequest);
        rig.OwnerContexts.Should().BeEmpty();
        rig.Gateway.StorageCalls.Should().Be(0);
        rig.Dataverse.Writes.Should().Be(0);
    }

    [Fact(DisplayName = "413a-2b (D6, must not fire): a change-set report through the generic create keeps the row's own question")]
    public async Task CreateForApp_RulesSimulationReport_KeepsItsOwnQuestion()
    {
        var rig = new StoredFileRig();

        await rig.Service.CreateForAppAsync(ChangeSetReportSpec(), new MemoryStream(Pdf), Guid.NewGuid(), CancellationToken.None);

        rig.OwnerContexts.Should().ContainSingle().Which.RulesChangeSet.Should().BeFalse();
    }

    // =============================================================================================================================
    // Job read
    // =============================================================================================================================

    [Fact(DisplayName = "OpenForProcessing: Servable and staged rows with a clean scan return the bytes; Pending, Malicious and Missing are typed")]
    public async Task OpenForProcessing_Outcomes()
    {
        var rig = new StoredFileRig();
        var clean = Guid.NewGuid();
        rig.SeedFile(clean, Invoice, Pdf, StoredFileStatus.Servable);
        var staged = Guid.NewGuid();
        rig.SeedFile(staged, Invoice, Pdf, StoredFileStatus.NotYetServable);
        var pending = Guid.NewGuid();
        rig.SeedFile(pending, Invoice, Pdf, tags: new Dictionary<string, string>());
        var malicious = Guid.NewGuid();
        rig.SeedFile(malicious, Invoice, Pdf, tags: new Dictionary<string, string> { [StoredFileBlobs.ScanResultTagKey] = "Malicious" });
        var removed = Guid.NewGuid();
        rig.SeedFile(removed, Invoice, Pdf, StoredFileStatus.Removed);

        var ok = await rig.Service.OpenForProcessingAsync(clean, CancellationToken.None);
        ok.Outcome.Should().Be(StoredFileProcessingOutcome.Ok);
        ok.Content!.ToArray().Should().Equal(Pdf);
        ok.ContentType.Should().Be("application/pdf");
        (await rig.Service.OpenForProcessingAsync(staged, CancellationToken.None)).Outcome.Should().Be(StoredFileProcessingOutcome.Ok);
        (await rig.Service.OpenForProcessingAsync(pending, CancellationToken.None)).Outcome.Should().Be(StoredFileProcessingOutcome.Pending);
        (await rig.Service.OpenForProcessingAsync(malicious, CancellationToken.None)).Outcome.Should().Be(StoredFileProcessingOutcome.Malicious);
        (await rig.Service.OpenForProcessingAsync(removed, CancellationToken.None)).Outcome.Should().Be(StoredFileProcessingOutcome.Missing);
        (await rig.Service.OpenForProcessingAsync(Guid.NewGuid(), CancellationToken.None)).Outcome.Should().Be(StoredFileProcessingOutcome.Missing);
    }

    // ── 092: the staged read (no row yet) ──

    private static StoredFileRowSpec UploadSpec() => new()
    {
        FileId = StoredFileIds.ForUpload(Submission),
        Purpose = StoredFilePurpose.InvoicePdf,
        Parent = Invoice,
        Name = "invoice.pdf",
        ContentType = "application/pdf",
        FirmVisible = true,
        SubmissionId = Submission,
    };

    /// <summary>Stages <see cref="UploadSpec"/> through the real stage and marks it scanned clean.</summary>
    private static async Task<StagedBlob> StageCleanAsync(StoredFileRig rig, byte[]? bytes = null)
    {
        var staged = (await rig.Service.StageAsync(UploadSpec(), new MemoryStream(bytes ?? Pdf), CancellationToken.None)).Blob!;
        rig.Gateway.Get(staged.Container, staged.BlobPath)!.Tags = StoredFileRig.CleanTags(rig.Gateway.Now.AddMinutes(1));
        return staged;
    }

    [Fact(DisplayName = "092 staged read must-not-fire: a staged blob with no row, scanned clean, returns its bytes and the stage's content type")]
    public async Task OpenStaged_NoRow_CleanBlob_ReturnsBytes()
    {
        var rig = new StoredFileRig();
        await StageCleanAsync(rig);

        var read = await rig.Service.OpenStagedForProcessingAsync(StoredFilePurpose.InvoicePdf, Invoice, UploadSpec().FileId, CancellationToken.None);

        read.Outcome.Should().Be(StoredFileProcessingOutcome.Ok);
        read.Content!.ToArray().Should().Equal(Pdf);
        read.ContentType.Should().Be("application/pdf");
        rig.Dataverse.Writes.Should().Be(0, "the read writes nothing");
    }

    [Fact(DisplayName = "092 staged read must-fire: no blob → Missing; no scan verdict → Pending; Malicious → Malicious; bytes that differ from the staged hash → Missing")]
    public async Task OpenStaged_NoRow_TypedOutcomes()
    {
        var fileId = UploadSpec().FileId;
        var none = new StoredFileRig();
        (await none.Service.OpenStagedForProcessingAsync(StoredFilePurpose.InvoicePdf, Invoice, fileId, CancellationToken.None))
            .Outcome.Should().Be(StoredFileProcessingOutcome.Missing);

        var pending = new StoredFileRig();
        await pending.Service.StageAsync(UploadSpec(), new MemoryStream(Pdf), CancellationToken.None);
        (await pending.Service.OpenStagedForProcessingAsync(StoredFilePurpose.InvoicePdf, Invoice, fileId, CancellationToken.None))
            .Outcome.Should().Be(StoredFileProcessingOutcome.Pending, "a freshly staged blob has no scan verdict yet");

        var malicious = new StoredFileRig();
        var bad = await StageCleanAsync(malicious);
        malicious.Gateway.Get(bad.Container, bad.BlobPath)!.Tags = new Dictionary<string, string> { [StoredFileBlobs.ScanResultTagKey] = StoredFileBlobs.ScanMaliciousValue };
        (await malicious.Service.OpenStagedForProcessingAsync(StoredFilePurpose.InvoicePdf, Invoice, fileId, CancellationToken.None))
            .Outcome.Should().Be(StoredFileProcessingOutcome.Malicious);

        var tampered = new StoredFileRig();
        var blob = await StageCleanAsync(tampered);
        tampered.Gateway.Get(blob.Container, blob.BlobPath)!.Content = Encoding.UTF8.GetBytes("other bytes");
        (await tampered.Service.OpenStagedForProcessingAsync(StoredFilePurpose.InvoicePdf, Invoice, fileId, CancellationToken.None))
            .Outcome.Should().Be(StoredFileProcessingOutcome.Missing);

        var noHash = new StoredFileRig();
        var unhashed = await StageCleanAsync(noHash);
        noHash.Gateway.Get(unhashed.Container, unhashed.BlobPath)!.Metadata.Remove(StoredFileBlobs.MetadataSha256);
        (await noHash.Service.OpenStagedForProcessingAsync(StoredFilePurpose.InvoicePdf, Invoice, fileId, CancellationToken.None))
            .Outcome.Should().Be(StoredFileProcessingOutcome.Missing, "a blob with no staged hash cannot be checked");
    }

    [Fact(DisplayName = "092 staged read: once the row exists the row's rule answers (a Removed row is Missing even with a clean blob)")]
    public async Task OpenStaged_RowExists_RowRuleAnswers()
    {
        var rig = new StoredFileRig();
        var fileId = UploadSpec().FileId;
        rig.SeedFile(fileId, Invoice, Pdf, StoredFileStatus.Removed);

        (await rig.Service.OpenStagedForProcessingAsync(StoredFilePurpose.InvoicePdf, Invoice, fileId, CancellationToken.None))
            .Outcome.Should().Be(StoredFileProcessingOutcome.Missing);
    }

    [Fact(DisplayName = "092 review K6 must-fire: a row under the id whose parent or purpose is not the one asked for is Missing, even Servable and clean")]
    public async Task OpenStaged_RowWithAnotherParentOrPurpose_IsMissing()
    {
        var fileId = UploadSpec().FileId;

        var otherParent = new StoredFileRig();
        otherParent.SeedFile(fileId, new StoredFileParent(StoredFileParentKind.Invoice, Guid.NewGuid()), Pdf);
        (await otherParent.Service.OpenStagedForProcessingAsync(StoredFilePurpose.InvoicePdf, Invoice, fileId, CancellationToken.None))
            .Outcome.Should().Be(StoredFileProcessingOutcome.Missing);

        var otherPurpose = new StoredFileRig();
        otherPurpose.SeedFile(fileId, Invoice, Pdf, purpose: StoredFilePurpose.InvoiceSupportingFile);
        (await otherPurpose.Service.OpenStagedForProcessingAsync(StoredFilePurpose.InvoicePdf, Invoice, fileId, CancellationToken.None))
            .Outcome.Should().Be(StoredFileProcessingOutcome.Missing);
        otherPurpose.Gateway.Calls.Should().NotContain(c => c.StartsWith("open ", StringComparison.Ordinal), "no bytes are read for a mismatched row");
    }

    [Fact(DisplayName = "092 review K6 must-not-fire: a row with the asked parent and purpose, Servable and clean, returns its bytes")]
    public async Task OpenStaged_MatchingRow_ReturnsBytes()
    {
        var rig = new StoredFileRig();
        var fileId = UploadSpec().FileId;
        rig.SeedFile(fileId, Invoice, Pdf);

        var read = await rig.Service.OpenStagedForProcessingAsync(StoredFilePurpose.InvoicePdf, Invoice, fileId, CancellationToken.None);

        read.Outcome.Should().Be(StoredFileProcessingOutcome.Ok);
        read.Content!.ToArray().Should().Equal(Pdf);
    }

    [Fact(DisplayName = "092 staged read: a purpose under the wrong parent is Missing with no storage call; an unconfigured store throws (the job retries)")]
    public async Task OpenStaged_WrongParent_AndNotConfigured()
    {
        var rig = new StoredFileRig();
        (await rig.Service.OpenStagedForProcessingAsync(StoredFilePurpose.ProcedureSource, Invoice, Guid.NewGuid(), CancellationToken.None))
            .Outcome.Should().Be(StoredFileProcessingOutcome.Missing);
        rig.Gateway.StorageCalls.Should().Be(0);

        var off = new StoredFileRig(configured: false);
        var act = () => off.Service.OpenStagedForProcessingAsync(StoredFilePurpose.InvoicePdf, Invoice, Guid.NewGuid(), CancellationToken.None);
        await act.Should().ThrowAsync<InvalidOperationException>();
    }

    [Fact(DisplayName = "092 GetStaged: returns the stage's facts (same name, hash and size as the stage answered); the row it builds flips to Servable")]
    public async Task GetStaged_MatchesStage_AndRowFlips()
    {
        var rig = new StoredFileRig();
        var staged = await StageCleanAsync(rig);

        var read = await rig.Service.GetStagedAsync(UploadSpec(), CancellationToken.None);

        read.Should().NotBeNull();
        read!.Container.Should().Be(staged.Container);
        read.BlobPath.Should().Be(staged.BlobPath);
        read.Sha256.Should().Be(staged.Sha256);
        read.SizeBytes.Should().Be(staged.SizeBytes);

        var create = rig.Service.BuildRow(UploadSpec(), read, RecordOwnerResolution.Owned(StoredFileRig.TeamId), creatorPersonId: null);
        await rig.Dataverse.Service.CreateAsync(create.Target, CancellationToken.None);
        (await rig.Service.FlipToServableAsync(UploadSpec().FileId, CancellationToken.None)).Outcome.Should().Be(StoredFileFlipOutcome.Flipped);
    }

    [Fact(DisplayName = "092 GetStaged must-fire: no blob, or a blob whose metadata hash is not lower-case hex, is null")]
    public async Task GetStaged_NoBlobOrBadHash_IsNull()
    {
        var rig = new StoredFileRig();
        (await rig.Service.GetStagedAsync(UploadSpec(), CancellationToken.None)).Should().BeNull();

        var staged = await StageCleanAsync(rig);
        rig.Gateway.Get(staged.Container, staged.BlobPath)!.Metadata[StoredFileBlobs.MetadataSha256] = staged.Sha256.ToUpperInvariant();
        (await rig.Service.GetStagedAsync(UploadSpec(), CancellationToken.None)).Should().BeNull();
    }

    [Fact(DisplayName = "092 DeleteStaged must-not-fire: a staged blob no row references is deleted by its name")]
    public async Task DeleteStaged_NoRow_DeletesTheBlob()
    {
        var rig = new StoredFileRig();
        var staged = await StageCleanAsync(rig);

        (await rig.Service.DeleteStagedAsync(UploadSpec(), CancellationToken.None)).Should().BeTrue();

        rig.Gateway.Get(staged.Container, staged.BlobPath).Should().BeNull();
        rig.Dataverse.Writes.Should().Be(0);
    }

    [Fact(DisplayName = "092 DeleteStaged must-fire: a row that references the blob, or a row read that faults, keeps it; an unconfigured store deletes nothing")]
    public async Task DeleteStaged_RowOrUnknown_KeepsTheBlob()
    {
        var withRow = new StoredFileRig();
        withRow.SeedFile(UploadSpec().FileId, Invoice, Pdf, StoredFileStatus.NotYetServable);
        var path = StoredFileBlobName.Build(withRow.TenantId, Invoice, UploadSpec().FileId);
        (await withRow.Service.DeleteStagedAsync(UploadSpec(), CancellationToken.None)).Should().BeFalse();
        withRow.Gateway.Get(StoredFileSchema.ContainerOf(StoredFilePurpose.InvoicePdf), path).Should().NotBeNull("a row references it");

        var unknown = new StoredFileRig();
        var staged = await StageCleanAsync(unknown);
        unknown.Dataverse.RetrieveFault = new TimeoutException("throttled");
        (await unknown.Service.DeleteStagedAsync(UploadSpec(), CancellationToken.None)).Should().BeFalse();
        unknown.Gateway.Get(staged.Container, staged.BlobPath).Should().NotBeNull("an unknown row state keeps the blob for the detector");

        var off = new StoredFileRig(configured: false);
        (await off.Service.DeleteStagedAsync(UploadSpec(), CancellationToken.None)).Should().BeFalse();
        off.Gateway.StorageCalls.Should().Be(0);
    }

    // =============================================================================================================================
    // DEF-044: the cleanup deletes are pinned to the version they judged
    // =============================================================================================================================

    /// <summary>Runs <paramref name="reuse"/> the moment the gateway is asked to delete <paramref name="path"/>: a retry that lands after the delete was decided.</summary>
    private static void ReuseJustBeforeTheDelete(StoredFileRig rig, string path, Action reuse) =>
        rig.Gateway.BeforeOp = (op, name) =>
        {
            if (op == "delete" && name == InvoiceFilesContainer + "/" + path)
            {
                rig.Gateway.Now = rig.Gateway.Now.AddMinutes(5);
                reuse();
            }
        };

    [Fact(DisplayName = "DEF-044 must-fire (A1b): a failed row write whose own staged blob a concurrent retry REUSED since is kept: the delete is pinned to the staged ETag (412), the retry's bytes intact")]
    public async Task CreateFails_BlobReusedByAConcurrentRetry_Kept()
    {
        var rig = new StoredFileRig();
        var spec = Spec(StoredFileIds.ForUpload(Submission), StoredFilePurpose.InvoiceSupportingFile) with { SubmissionId = Submission };
        var path = PathOf(spec);
        rig.Dataverse.CreateFault = new InvalidOperationException("Dataverse refused the create");
        StagedBlob? retry = null;
        ReuseJustBeforeTheDelete(rig, path,
            () => retry = rig.Service.StageAsync(spec, new MemoryStream(Pdf), CancellationToken.None).GetAwaiter().GetResult().Blob);

        var act = () => rig.Service.CreateForAppAsync(spec, new MemoryStream(Pdf), requestedBy: null, CancellationToken.None);

        (await act.Should().ThrowAsync<InvalidOperationException>()).WithMessage("Dataverse refused the create");
        retry.Should().NotBeNull();
        retry!.Reused.Should().BeTrue("the concurrent retry reused (rewrote) the blob this attempt had staged");
        var blob = rig.Gateway.Get(InvoiceFilesContainer, path);
        blob.Should().NotBeNull("a delete judged on the version this attempt wrote must not take the retry's blob");
        blob!.ETag.Should().Be(retry.ETag);
        blob.Content.Should().Equal(Pdf);
        rig.Gateway.Calls.Should().Contain("delete " + InvoiceFilesContainer + "/" + path, "the delete was attempted, and refused");
    }

    [Fact(DisplayName = "DEF-044 must-not-fire (A2b): a failed row write over a blob THIS attempt wrote, and nobody reused, still deletes it (the pinned delete matches) and rethrows")]
    public async Task CreateFails_OwnBlobNotReused_StillDeleted()
    {
        var rig = new StoredFileRig();
        var spec = Spec(StoredFileIds.ForUpload(Submission), StoredFilePurpose.InvoiceSupportingFile) with { SubmissionId = Submission };
        rig.Dataverse.CreateFault = new InvalidOperationException("Dataverse refused the create");

        var act = () => rig.Service.CreateForAppAsync(spec, new MemoryStream(Pdf), requestedBy: null, CancellationToken.None);

        (await act.Should().ThrowAsync<InvalidOperationException>()).WithMessage("Dataverse refused the create");
        rig.Gateway.Get(InvoiceFilesContainer, PathOf(spec)).Should().BeNull("this attempt's own blob is removed");
        rig.Gateway.Calls.Count(c => c.StartsWith("delete ", StringComparison.Ordinal)).Should().Be(1);
        rig.Gateway.Calls.Should().NotContain(c => c.StartsWith("overwrite ", StringComparison.Ordinal), "a first stage is a create, never a rewrite");
    }

    [Fact(DisplayName = "DEF-044 must-fire (A1c): DeleteStagedAsync that races a reuse (a retry rewrote the blob after its properties were read) is refused (412): false, the blob kept")]
    public async Task DeleteStaged_RacesAReuse_Kept()
    {
        var rig = new StoredFileRig();
        var staged = await StageCleanAsync(rig);
        var spec = UploadSpec();
        StagedBlob? retry = null;
        ReuseJustBeforeTheDelete(rig, staged.BlobPath,
            () => retry = rig.Service.StageAsync(spec, new MemoryStream(Pdf), CancellationToken.None).GetAwaiter().GetResult().Blob);

        var deleted = await rig.Service.DeleteStagedAsync(spec, CancellationToken.None);

        deleted.Should().BeFalse("a blob changed since it was judged is kept");
        retry.Should().NotBeNull();
        retry!.Reused.Should().BeTrue();
        var blob = rig.Gateway.Get(staged.Container, staged.BlobPath);
        blob.Should().NotBeNull("the retry's blob survives");
        blob!.ETag.Should().Be(retry.ETag);
        blob.Content.Should().Equal(Pdf);
        var calls = rig.Gateway.Calls.ToList();
        calls.IndexOf("props " + staged.Container + "/" + staged.BlobPath).Should().BeGreaterThanOrEqualTo(0)
            .And.BeLessThan(calls.IndexOf("delete " + staged.Container + "/" + staged.BlobPath), "the version is read BEFORE the delete is decided");
    }

    [Fact(DisplayName = "DEF-044 must-not-fire (A2): DeleteStagedAsync deletes a blob nobody reused with the ETag it read; a blob already gone is not an error and nothing is deleted")]
    public async Task DeleteStaged_NoReuse_Deletes_AndGoneIsFalse()
    {
        var rig = new StoredFileRig();
        var staged = await StageCleanAsync(rig);

        (await rig.Service.DeleteStagedAsync(UploadSpec(), CancellationToken.None)).Should().BeTrue();
        rig.Gateway.Get(staged.Container, staged.BlobPath).Should().BeNull();

        var callsBefore = rig.Gateway.Calls.Count(c => c.StartsWith("delete ", StringComparison.Ordinal));
        (await rig.Service.DeleteStagedAsync(UploadSpec(), CancellationToken.None)).Should().BeFalse("nothing was there");
        rig.Gateway.Calls.Count(c => c.StartsWith("delete ", StringComparison.Ordinal)).Should().Be(callsBefore, "no delete is attempted for a blob that was not there at the read");
    }

    [Fact(DisplayName = "DEF-044 F1 must-fire: DeleteStagedAsync(stagedETag: E1) after a newer run REUSED the blob (E2) and with no row yet keeps it (412): the lock-expiry case; the read-time pin alone would have deleted it")]
    public async Task DeleteStaged_PinnedToTheStagedETag_NewerReuse_Kept()
    {
        var rig = new StoredFileRig();
        var spec = UploadSpec();
        var first = (await rig.Service.StageAsync(spec, new MemoryStream(Pdf), CancellationToken.None)).Blob!;
        first.ETag.Should().NotBeNull();
        var newer = (await rig.Service.StageAsync(spec, new MemoryStream(Pdf), CancellationToken.None)).Blob!;
        newer.Reused.Should().BeTrue("the newer run reuses (rewrites) the blob");
        newer.ETag.Should().NotBe(first.ETag);

        var deleted = await rig.Service.DeleteStagedAsync(spec, CancellationToken.None, first.ETag);

        deleted.Should().BeFalse("the blob is no longer the version this run staged");
        var blob = rig.Gateway.Get(first.Container, first.BlobPath);
        blob.Should().NotBeNull("the newer run's blob survives");
        blob!.ETag.Should().Be(newer.ETag);
        blob.Content.Should().Equal(Pdf);
        rig.Gateway.Calls.Should().Contain("delete " + first.Container + "/" + first.BlobPath, "the delete was attempted, and refused");

        // The read-time pin alone (no stagedETag) reads the newer ETag and would delete it: the gap this closes.
        (await rig.Service.DeleteStagedAsync(spec, CancellationToken.None)).Should().BeTrue();
    }

    [Fact(DisplayName = "DEF-044 F1 must-not-fire: DeleteStagedAsync(stagedETag: E1) over a blob nobody reused deletes it; without a stagedETag the read-time pin is unchanged")]
    public async Task DeleteStaged_PinnedToTheStagedETag_NoReuse_Deleted()
    {
        var rig = new StoredFileRig();
        var staged = (await rig.Service.StageAsync(UploadSpec(), new MemoryStream(Pdf), CancellationToken.None)).Blob!;

        (await rig.Service.DeleteStagedAsync(UploadSpec(), CancellationToken.None, staged.ETag)).Should().BeTrue();
        rig.Gateway.Get(staged.Container, staged.BlobPath).Should().BeNull();

        // A row still keeps the blob whatever ETag is given.
        var withRow = new StoredFileRig();
        var rowStaged = (await withRow.Service.StageAsync(UploadSpec(), new MemoryStream(Pdf), CancellationToken.None)).Blob!;
        withRow.SeedFile(UploadSpec().FileId, Invoice, Pdf, StoredFileStatus.NotYetServable);
        (await withRow.Service.DeleteStagedAsync(UploadSpec(), CancellationToken.None, rowStaged.ETag)).Should().BeFalse();
        withRow.Gateway.Get(rowStaged.Container, rowStaged.BlobPath).Should().NotBeNull();
    }

    // =============================================================================================================================
    // Scan verdict (091 condition 3)
    // =============================================================================================================================

    private static readonly DateTimeOffset Modified = new(2026, 10, 22, 12, 0, 0, TimeSpan.Zero);

    /// <summary>The store's clock in the verdict tests: an hour after the content was written.</summary>
    private static readonly DateTimeOffset ScanNow = Modified.AddHours(1);

    [Fact(DisplayName = "Scan-time pin (091 condition 3): tagged clean, then Last-Modified later, then refused (Pending)")]
    public void Scan_CleanThenModifiedLater_IsRefused()
    {
        var tags = StoredFileRig.CleanTags(Modified);
        StoredFileBlobs.ClassifyScan(tags, Modified, ScanNow).Should().Be(StoredFileScanState.Clean, "a scan at the content's own time is clean");

        StoredFileBlobs.ClassifyScan(tags, Modified.AddSeconds(1), ScanNow).Should().Be(StoredFileScanState.Pending,
            "content written after the scan has no verdict yet, whatever the result tag says");
    }

    [Theory(DisplayName = "Scan verdict: absent, other, conflicting, unparseable, offset-less, future or missing scan time → Pending; Malicious anywhere → Malicious")]
    [InlineData(null, null, StoredFileScanState.Pending)]
    [InlineData("Not scanned", "2026-10-22T12:05:00Z", StoredFileScanState.Pending)]
    [InlineData("Error", "2026-10-22T12:05:00Z", StoredFileScanState.Pending)]
    [InlineData("SAM259201: Scan timed out", "2026-10-22T12:05:00Z", StoredFileScanState.Pending)]
    [InlineData("no threats found", "2026-10-22T12:05:00Z", StoredFileScanState.Pending)] // values compare exactly
    [InlineData("No threats found", null, StoredFileScanState.Pending)]
    [InlineData("No threats found", "yesterday", StoredFileScanState.Pending)]
    [InlineData("No threats found", "2026-10-22T11:59:59Z", StoredFileScanState.Pending)]
    // uac-r2 round 1 F2 must-fire: a lenient parse read each of these as a time (today 12:30, 5 Nov or 11 May, 23 Oct): never Clean.
    [InlineData("No threats found", "12:30", StoredFileScanState.Pending)]
    [InlineData("No threats found", "11/05/2026 10:00:00", StoredFileScanState.Pending)]
    [InlineData("No threats found", "Oct 23", StoredFileScanState.Pending)]
    [InlineData("No threats found", "2026-10-22 12:05:00", StoredFileScanState.Pending)] // no offset designator
    [InlineData("No threats found", "2026-10-22T12:05:00", StoredFileScanState.Pending)] // no offset designator
    [InlineData("No threats found", " 2026-10-22 12:05:00Z", StoredFileScanState.Pending)] // surrounding white space
    [InlineData("No threats found", "2026-10-22T13:05:01Z", StoredFileScanState.Pending)] // after now + skew: a future scan
    [InlineData("No threats found", "2026-10-23T12:05:00Z", StoredFileScanState.Pending)] // a day ahead
    // must-not-fire: the format Defender was observed writing (az storage blob tag list), round-trip, offsets, and inside the skew.
    [InlineData("No threats found", "2026-10-22 12:05:38Z", StoredFileScanState.Clean)]
    [InlineData("No threats found", "2026-10-22T12:05:00.1234567+00:00", StoredFileScanState.Clean)]
    [InlineData("No threats found", "2026-10-22T14:05:00+02:00", StoredFileScanState.Clean)]
    [InlineData("No threats found", "2026-10-22T13:05:00Z", StoredFileScanState.Clean)] // exactly now + skew
    [InlineData("Malicious", "2026-10-22T12:05:00Z", StoredFileScanState.Malicious)]
    [InlineData("Malicious", null, StoredFileScanState.Malicious)]
    [InlineData("No threats found", "2026-10-22T12:00:00Z", StoredFileScanState.Clean)]
    [InlineData("No threats found", "2026-10-22T12:05:00.1234567Z", StoredFileScanState.Clean)]
    public void Scan_Verdicts(string? result, string? time, StoredFileScanState expected)
    {
        var tags = new Dictionary<string, string>();
        if (result is not null) tags[StoredFileBlobs.ScanResultTagKey] = result;
        if (time is not null) tags[StoredFileBlobs.ScanTimeTagKey] = time;

        StoredFileBlobs.ClassifyScan(tags, Modified, ScanNow).Should().Be(expected);
    }

    [Fact(DisplayName = "Scan verdict must-not-fire (uac-r2 round 1 F2): the real Defender sample '2026-04-17 17:40:38Z' is a clean scan time")]
    public void Scan_RealDefenderSample_IsClean()
    {
        // Observed value of "Malware Scanning scan time UTC" (az storage blob tag list, April 2026; Learn states no format).
        const string sample = "2026-04-17 17:40:38Z";
        StoredFileBlobs.TryParseScanTime(sample, out var parsed).Should().BeTrue();
        parsed.Should().Be(new DateTimeOffset(2026, 4, 17, 17, 40, 38, TimeSpan.Zero));

        var written = new DateTimeOffset(2026, 4, 17, 17, 40, 30, TimeSpan.Zero);
        StoredFileBlobs.ClassifyScan(new Dictionary<string, string>
        {
            [StoredFileBlobs.ScanResultTagKey] = StoredFileBlobs.ScanCleanValue,
            [StoredFileBlobs.ScanTimeTagKey] = sample,
        }, written, written.AddMinutes(2)).Should().Be(StoredFileScanState.Clean);
    }

    [Fact(DisplayName = "Scan verdict (uac-r2 round 1 F2): the download path reads the store's clock; a scan time past it plus the skew is Pending")]
    public async Task Scan_FutureAgainstStoreClock_IsPending()
    {
        var rig = new StoredFileRig();
        var file = Guid.NewGuid();
        rig.SeedFile(file, Invoice, Pdf, tags: StoredFileRig.CleanTags(rig.Gateway.Now.AddHours(2)));
        var path = StoredFileBlobName.Build(StoredFileRig.Tenant, Invoice, file);

        (await rig.Blobs.GetScanStateAsync("invoice-files", path, CancellationToken.None))!.Value.State.Should().Be(StoredFileScanState.Pending);

        rig.Gateway.Now = rig.Gateway.Now.AddHours(1); // the store's clock moves past the scan time
        (await rig.Blobs.GetScanStateAsync("invoice-files", path, CancellationToken.None))!.Value.State.Should().Be(StoredFileScanState.Clean);
    }

    [Fact(DisplayName = "Scan verdict: the key is matched ignoring case (Learn and the lab spell it differently); conflicting keys are Pending, Malicious wins")]
    public void Scan_KeyCaseAndConflicts()
    {
        StoredFileBlobs.ClassifyScan(new Dictionary<string, string>
        {
            ["Malware scanning scan result"] = "No threats found",
            ["malware scanning scan time utc"] = "2026-10-22T12:01:00Z",
        }, Modified, ScanNow).Should().Be(StoredFileScanState.Clean);

        StoredFileBlobs.ClassifyScan(new Dictionary<string, string>
        {
            ["Malware scanning scan result"] = "No threats found",
            ["Malware Scanning scan result"] = "Error",
            [StoredFileBlobs.ScanTimeTagKey] = "2026-10-22T12:01:00Z",
        }, Modified, ScanNow).Should().Be(StoredFileScanState.Pending);

        StoredFileBlobs.ClassifyScan(new Dictionary<string, string>
        {
            ["Malware scanning scan result"] = "No threats found",
            ["Malware Scanning scan result"] = "Malicious",
        }, Modified, ScanNow).Should().Be(StoredFileScanState.Malicious);
    }

    [Fact(DisplayName = "Scan verdict: only an explicit MalwareScanningEnabled=false yields NotScanned; absent means enabled")]
    public async Task Scan_OnlyExplicitFalseIsNotScanned()
    {
        foreach (var (setting, expected) in new (bool?, StoredFileScanState)[] { (false, StoredFileScanState.NotScanned), (null, StoredFileScanState.Pending), (true, StoredFileScanState.Pending) })
        {
            var rig = new StoredFileRig(malwareScanningEnabled: setting);
            var file = Guid.NewGuid();
            rig.SeedFile(file, Invoice, Pdf, tags: new Dictionary<string, string>());

            var scan = await rig.Blobs.GetScanStateAsync("invoice-files", StoredFileBlobName.Build(StoredFileRig.Tenant, Invoice, file), CancellationToken.None);

            scan!.Value.State.Should().Be(expected, $"MalwareScanningEnabled = {setting?.ToString() ?? "absent"}");
        }
    }

    // =============================================================================================================================

    private static Guid InvoiceSubmissionKey(string key) => Sprk.Bff.Api.Services.Finance.Submission.InvoiceSubmissionPersister.IdOf(key);

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "src", "server", "api", "Sprk.Bff.Api")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new DirectoryNotFoundException("repo root not found");
    }

    private sealed class NonSeekable(byte[] bytes) : Stream
    {
        private readonly MemoryStream _inner = new(bytes);
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => _inner.Read(buffer, offset, count);
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
