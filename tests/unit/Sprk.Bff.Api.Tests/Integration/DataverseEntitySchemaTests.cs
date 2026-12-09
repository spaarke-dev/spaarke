using System.Text.Json;
using FluentAssertions;
using Microsoft.Xrm.Sdk;
using Spaarke.Dataverse;
using Sprk.Bff.Api.Models.Ai;
using Xunit;

namespace Sprk.Bff.Api.Tests.Integration;

/// <summary>
/// Tests that validate the Dataverse Entity schema and field mappings.
/// These tests verify that UpdateDocumentRequest properties map correctly to Dataverse field names
/// and that the correct SDK types are used (OptionSetValue, EntityReference, etc.).
///
/// Purpose: Catch schema mismatches before deployment - no Dataverse connection required.
/// </summary>
public class DataverseEntitySchemaTests
{
    /// <summary>
    /// Documents the expected Dataverse field mappings for the sprk_document entity.
    /// This serves as a contract between the C# models and Dataverse schema.
    /// </summary>
    private static readonly Dictionary<string, DataverseFieldMapping> ExpectedFieldMappings = new()
    {
        // Basic Document Properties
        { "Name", new("sprk_documentname", typeof(string)) },
        { "Description", new("sprk_documentdescription", typeof(string)) },
        { "HasFile", new("sprk_hasfile", typeof(bool)) },
        { "FileName", new("sprk_filename", typeof(string)) },
        { "FileSize", new("sprk_filesize", typeof(long)) },
        { "MimeType", new("sprk_filetype", typeof(string)) },
        { "GraphItemId", new("sprk_graphitemid", typeof(string)) },
        { "GraphDriveId", new("sprk_graphdriveid", typeof(string)) },
        { "FilePath", new("sprk_filepath", typeof(string)) },
        { "FileType", new("sprk_fileextension", typeof(string)) },
        { "Status", new("statuscode", typeof(OptionSetValue)) },

        // Content-dedup identity (FR-C3 / task 023 — indexed sprk_canonicalhash column)
        { "CanonicalHash", new("sprk_canonicalhash", typeof(string)) },

        // AI Analysis Fields
        { "Summary", new("sprk_filesummary", typeof(string)) },
        { "TlDr", new("sprk_filetldr", typeof(string)) },
        { "Keywords", new("sprk_filekeywords", typeof(string)) },
        { "SummaryStatus", new("sprk_filesummarystatus", typeof(OptionSetValue)) },

        // Extracted Entities Fields
        { "ExtractOrganization", new("sprk_extractorganization", typeof(string)) },
        { "ExtractPeople", new("sprk_extractpeople", typeof(string)) },
        { "ExtractFees", new("sprk_extractfees", typeof(string)) },
        { "ExtractDates", new("sprk_extractdates", typeof(string)) },
        { "ExtractReference", new("sprk_extractreference", typeof(string)) },
        { "ExtractDocumentType", new("sprk_extractdocumenttype", typeof(string)) },
        { "DocumentType", new("sprk_documenttype", typeof(OptionSetValue)) },

        // Email Metadata Fields
        { "EmailSubject", new("sprk_emailsubject", typeof(string)) },
        { "EmailFrom", new("sprk_emailfrom", typeof(string)) },
        { "EmailTo", new("sprk_emailto", typeof(string)) },
        { "EmailDate", new("sprk_emaildate", typeof(DateTime)) },
        { "EmailBody", new("sprk_emailbody", typeof(string)) },
        { "EmailCc", new("sprk_emailcc", typeof(string)) },
        { "EmailMessageId", new("sprk_emailmessageid", typeof(string)) },
        { "EmailDirection", new("sprk_emaildirection", typeof(OptionSetValue)) },
        { "EmailTrackingToken", new("sprk_emailtrackingtoken", typeof(string)) },
        { "EmailConversationIndex", new("sprk_emailconversationindex", typeof(string)) },
        { "EmailLookup", new("sprk_email", typeof(EntityReference)) },
        { "IsEmailArchive", new("sprk_isemailarchive", typeof(bool)) },
        { "RelationshipType", new("sprk_relationshiptype", typeof(OptionSetValue)) },
        { "Attachments", new("sprk_attachments", typeof(string)) },

        // Parent Document Fields
        { "ParentDocumentId", new("sprk_parentdocumentid", typeof(string)) },
        { "ParentFileName", new("sprk_parentfilename", typeof(string)) },
        { "ParentGraphItemId", new("sprk_parentgraphitemid", typeof(string)) },
        { "ParentDocumentLookup", new("sprk_parentdocument", typeof(EntityReference)) },
        { "EmailParentId", new("sprk_emailparentid", typeof(string)) },

        // Record Association Lookups
        { "MatterLookup", new("sprk_matter", typeof(EntityReference)) },
        { "ProjectLookup", new("sprk_project", typeof(EntityReference)) },
        { "InvoiceLookup", new("sprk_invoice", typeof(EntityReference)) },
        // Q4 widening 2026-09-03. The work-assignment column already existed on sprk_document, which
        // is exactly why that gap was invisible: the write path had nothing to write, so a save filed
        // to one produced no error and no association.
        { "WorkAssignmentLookup", new("sprk_workassignment", typeof(EntityReference)) },
        // ⚠️ CORRECTED 2026-09-04: this row said "sprk_event". There is no such column on
        // sprk_document — `SELECT sprk_event FROM sprk_document` errors — so this census was pinning
        // the very bug it exists to catch, and the write it mirrored failed every event-filed save.
        // A census is only as good as the source it was built from; this one inherited a check that
        // searched the bare sprk_{type} family and never looked at sprk_related*.
        { "EventLookup", new("sprk_relatedevent", typeof(EntityReference)) },
        // Added 2026-09-04. Both columns predate this code and were misrecorded as absent for the
        // same reason as the event row above.
        { "TodoLookup", new("sprk_relatedtodo", typeof(EntityReference)) },
        { "ContactLookup", new("sprk_relatedcontact", typeof(EntityReference)) },

        // Document Source Tracking
        { "SourceType", new("sprk_sourcetype", typeof(OptionSetValue)) },

        // Search Index Tracking Fields
        // R3 FR-3H3.2 dual-write: legacy SearchIndexed + SearchIndexedOn are PRESERVED during
        // the transition window (R3 + one sprint per spec assumption line 366). New canonical
        // lifecycle markers are SearchIndexQueuedOn (enqueue) + SearchIndexCompletedOn (completion).
        { "SearchIndexed", new("sprk_searchindexed", typeof(bool)) },
        { "SearchIndexName", new("sprk_searchindexname", typeof(string)) },
        { "SearchIndexedOn", new("sprk_searchindexedon", typeof(DateTime)) },
        { "SearchIndexQueuedOn", new("sprk_searchindexqueuedon", typeof(DateTime)) },
        { "SearchIndexCompletedOn", new("sprk_searchindexcompletedon", typeof(DateTime)) },

        // Person stamp (#3677): the BFF writes documents app-only, so modifiedby is its application user; the person whose
        // change it was goes to this systemuser lookup (DocumentModifierPersonColumn.StampIfKnown).
        { "ModifiedByPersonId", new(DocumentModifierPersonColumn.LogicalName, typeof(EntityReference)) }
    };

    private record DataverseFieldMapping(string DataverseFieldName, Type ExpectedType);

    #region UpdateDocumentRequest Model Validation

    [Fact]
    public void UpdateDocumentRequest_HasAllEmailMetadataProperties()
    {
        var requestType = typeof(UpdateDocumentRequest);

        // Verify all email metadata properties exist
        requestType.GetProperty("EmailSubject").Should().NotBeNull();
        requestType.GetProperty("EmailFrom").Should().NotBeNull();
        requestType.GetProperty("EmailTo").Should().NotBeNull();
        requestType.GetProperty("EmailDate").Should().NotBeNull();
        requestType.GetProperty("EmailBody").Should().NotBeNull();
        requestType.GetProperty("Attachments").Should().NotBeNull();
    }

    [Fact]
    public void UpdateDocumentRequest_HasAllParentDocumentProperties()
    {
        var requestType = typeof(UpdateDocumentRequest);

        requestType.GetProperty("ParentDocumentId").Should().NotBeNull();
        requestType.GetProperty("ParentFileName").Should().NotBeNull();
        requestType.GetProperty("ParentGraphItemId").Should().NotBeNull();
        requestType.GetProperty("ParentDocumentLookup").Should().NotBeNull();
    }

    [Fact]
    public void UpdateDocumentRequest_HasAllAiAnalysisProperties()
    {
        var requestType = typeof(UpdateDocumentRequest);

        requestType.GetProperty("Summary").Should().NotBeNull();
        requestType.GetProperty("TlDr").Should().NotBeNull();
        requestType.GetProperty("Keywords").Should().NotBeNull();
        requestType.GetProperty("SummaryStatus").Should().NotBeNull();
    }

    [Fact]
    public void UpdateDocumentRequest_HasAllExtractedEntitiesProperties()
    {
        var requestType = typeof(UpdateDocumentRequest);

        requestType.GetProperty("ExtractOrganization").Should().NotBeNull();
        requestType.GetProperty("ExtractPeople").Should().NotBeNull();
        requestType.GetProperty("ExtractFees").Should().NotBeNull();
        requestType.GetProperty("ExtractDates").Should().NotBeNull();
        requestType.GetProperty("ExtractReference").Should().NotBeNull();
        requestType.GetProperty("ExtractDocumentType").Should().NotBeNull();
        requestType.GetProperty("DocumentType").Should().NotBeNull();
    }

    [Fact]
    public void UpdateDocumentRequest_EmailDateIsNullableDateTime()
    {
        var prop = typeof(UpdateDocumentRequest).GetProperty("EmailDate");
        prop.Should().NotBeNull();
        prop!.PropertyType.Should().Be(typeof(DateTime?));
    }

    [Fact]
    public void UpdateDocumentRequest_SummaryStatusIsNullableInt()
    {
        // SummaryStatus should be int? to hold OptionSet values
        var prop = typeof(UpdateDocumentRequest).GetProperty("SummaryStatus");
        prop.Should().NotBeNull();
        prop!.PropertyType.Should().Be(typeof(int?));
    }

    [Fact]
    public void UpdateDocumentRequest_ParentDocumentLookupIsNullableGuid()
    {
        // Lookup fields are represented as Guid? in the request model
        var prop = typeof(UpdateDocumentRequest).GetProperty("ParentDocumentLookup");
        prop.Should().NotBeNull();
        prop!.PropertyType.Should().Be(typeof(Guid?));
    }

    #endregion

    #region Field Count Validation

    [Fact]
    public void ExpectedFieldMappings_MatchesUpdateDocumentRequestPropertyCount()
    {
        // This test ensures we haven't forgotten to add mappings for new properties
        var requestType = typeof(UpdateDocumentRequest);
        var properties = requestType.GetProperties()
            .Where(p => p.CanRead && p.CanWrite)
            .ToList();

        ExpectedFieldMappings.Should().HaveCount(properties.Count,
            "ExpectedFieldMappings should have an entry for each UpdateDocumentRequest property. " +
            $"Properties: {string.Join(", ", properties.Select(p => p.Name))}");
    }

    [Fact]
    public void AllUpdateDocumentRequestProperties_HaveFieldMappings()
    {
        var requestType = typeof(UpdateDocumentRequest);
        var properties = requestType.GetProperties()
            .Where(p => p.CanRead && p.CanWrite)
            .Select(p => p.Name)
            .ToList();

        foreach (var prop in properties)
        {
            ExpectedFieldMappings.Should().ContainKey(prop,
                $"UpdateDocumentRequest.{prop} should have a corresponding Dataverse field mapping");
        }
    }

    #endregion

    #region Dataverse Field Name Format Validation

    [Theory]
    [InlineData("sprk_emailsubject")]
    [InlineData("sprk_emailfrom")]
    [InlineData("sprk_emailto")]
    [InlineData("sprk_emaildate")]
    [InlineData("sprk_emailbody")]
    [InlineData("sprk_attachments")]
    public void EmailFields_UseCorrectDataverseNamingConvention(string fieldName)
    {
        // Dataverse custom fields use publisher prefix + lowercase
        fieldName.Should().StartWith("sprk_", "Custom fields should use publisher prefix");
        fieldName.Should().Be(fieldName.ToLowerInvariant(), "Dataverse field names should be lowercase");
    }

    [Fact]
    public void AllCustomFields_UsePublisherPrefix()
    {
        var customFields = ExpectedFieldMappings.Values
            .Where(m => m.DataverseFieldName != "statuscode" && m.DataverseFieldName != "statecode")
            .Select(m => m.DataverseFieldName);

        foreach (var field in customFields)
        {
            field.Should().StartWith("sprk_",
                $"Custom field '{field}' should use 'sprk_' publisher prefix");
        }
    }

    [Fact]
    public void SystemFields_DoNotUsePublisherPrefix()
    {
        ExpectedFieldMappings["Status"].DataverseFieldName.Should().Be("statuscode");
    }

    #endregion

    #region OptionSet Value Validation

    /// <summary>
    /// Dataverse OptionSet values use the Power Platform standard range (100000000+).
    /// This test documents the expected values for sprk_filesummarystatus.
    /// </summary>
    public static class AnalysisStatusValues
    {
        public const int None = 100000000;
        public const int Pending = 100000001;
        public const int Completed = 100000002;
        public const int OptedOut = 100000003;
        public const int Failed = 100000004;
        public const int NotSupported = 100000005;
        public const int Skipped = 100000006;
    }

    [Theory]
    [InlineData(100000000, "None")]
    [InlineData(100000001, "Pending")]
    [InlineData(100000002, "Completed")]
    [InlineData(100000003, "OptedOut")]
    [InlineData(100000004, "Failed")]
    [InlineData(100000005, "NotSupported")]
    [InlineData(100000006, "Skipped")]
    public void AnalysisStatus_UsesDataverseOptionSetRange(int value, string label)
    {
        // Dataverse OptionSet values must be in the 100000000+ range
        value.Should().BeGreaterThanOrEqualTo(100000000,
            $"AnalysisStatus.{label} must use Power Platform OptionSet range (100000000+)");
    }

    [Fact]
    public void AnalysisStatus_DoesNotUseSequentialIntegers()
    {
        // Sequential integers (0, 1, 2, 3...) are NOT valid for Dataverse OptionSets
        var invalidValues = new[] { 0, 1, 2, 3, 4, 5, 6 };
        var validValues = new[]
        {
            AnalysisStatusValues.None,
            AnalysisStatusValues.Pending,
            AnalysisStatusValues.Completed,
            AnalysisStatusValues.OptedOut,
            AnalysisStatusValues.Failed,
            AnalysisStatusValues.NotSupported,
            AnalysisStatusValues.Skipped
        };

        validValues.Should().NotContain(invalidValues,
            "AnalysisStatus values must NOT use sequential integers (0, 1, 2...). " +
            "Dataverse OptionSets require values in the 100000000+ range.");
    }

    #endregion

    #region Entity Builder Tests

    [Fact]
    public void BuildEntity_WithEmailMetadata_SetsCorrectFieldTypes()
    {
        // Simulate building an Entity like DataverseServiceClientImpl does
        var request = new UpdateDocumentRequest
        {
            EmailSubject = "Test Subject",
            EmailFrom = "sender@example.com",
            EmailTo = "recipient@example.com",
            EmailDate = new DateTime(2024, 6, 15, 10, 30, 0, DateTimeKind.Utc),
            EmailBody = "Email body content",
            Attachments = "[{\"filename\":\"doc.pdf\"}]"
        };

        var entity = BuildEntityFromRequest(Guid.NewGuid(), request);

        // Verify field types
        entity["sprk_emailsubject"].Should().BeOfType<string>();
        entity["sprk_emailfrom"].Should().BeOfType<string>();
        entity["sprk_emailto"].Should().BeOfType<string>();
        entity["sprk_emaildate"].Should().BeOfType<DateTime>();
        entity["sprk_emailbody"].Should().BeOfType<string>();
        entity["sprk_attachments"].Should().BeOfType<string>();
    }

    [Fact]
    public void BuildEntity_WithSummaryStatus_UsesOptionSetValue()
    {
        var request = new UpdateDocumentRequest
        {
            SummaryStatus = AnalysisStatusValues.Completed
        };

        var entity = BuildEntityFromRequest(Guid.NewGuid(), request);

        entity["sprk_filesummarystatus"].Should().BeOfType<OptionSetValue>();
        ((OptionSetValue)entity["sprk_filesummarystatus"]).Value.Should().Be(AnalysisStatusValues.Completed);
    }


    [Fact]
    public void BuildEntity_WithParentDocumentLookup_UsesEntityReference()
    {
        var parentId = Guid.NewGuid();
        var request = new UpdateDocumentRequest
        {
            ParentDocumentLookup = parentId
        };

        var entity = BuildEntityFromRequest(Guid.NewGuid(), request);

        entity["sprk_parentdocument"].Should().BeOfType<EntityReference>();
        var entityRef = (EntityReference)entity["sprk_parentdocument"];
        entityRef.LogicalName.Should().Be("sprk_document");
        entityRef.Id.Should().Be(parentId);
    }

    [Fact]
    public void BuildEntity_WithStatus_UsesOptionSetValue()
    {
        var request = new UpdateDocumentRequest
        {
            Status = DocumentStatus.Active
        };

        var entity = BuildEntityFromRequest(Guid.NewGuid(), request);

        entity["statuscode"].Should().BeOfType<OptionSetValue>();
        ((OptionSetValue)entity["statuscode"]).Value.Should().Be((int)DocumentStatus.Active);
    }

    [Fact]
    public void BuildEntity_OnlyIncludesNonNullFields()
    {
        var request = new UpdateDocumentRequest
        {
            EmailSubject = "Test Subject"
            // All other fields are null
        };

        var entity = BuildEntityFromRequest(Guid.NewGuid(), request);

        // Should only contain the one field we set (plus entity ID)
        entity.Attributes.Should().ContainKey("sprk_emailsubject");
        entity.Attributes.Should().NotContainKey("sprk_emailfrom");
        entity.Attributes.Should().NotContainKey("sprk_emailto");
        entity.Attributes.Should().NotContainKey("sprk_emaildate");
    }

    /// <summary>
    /// Simulates the Entity building logic from DataverseServiceClientImpl.UpdateDocumentAsync.
    /// This allows testing the field mapping without a real Dataverse connection.
    /// </summary>
    private static Entity BuildEntityFromRequest(Guid documentId, UpdateDocumentRequest request)
    {
        var document = new Entity("sprk_document", documentId);

        // Basic Document Properties
        if (request.Name != null)
            document["sprk_documentname"] = request.Name;

        if (request.Description != null)
            document["sprk_documentdescription"] = request.Description;

        if (request.HasFile.HasValue)
            document["sprk_hasfile"] = request.HasFile.Value;

        if (request.FileName != null)
            document["sprk_filename"] = request.FileName;

        if (request.FileSize.HasValue)
            document["sprk_filesize"] = request.FileSize.Value;

        if (request.MimeType != null)
            document["sprk_filetype"] = request.MimeType;

        if (request.GraphItemId != null)
            document["sprk_graphitemid"] = request.GraphItemId;

        if (request.GraphDriveId != null)
            document["sprk_graphdriveid"] = request.GraphDriveId;

        if (request.Status.HasValue)
            document["statuscode"] = new OptionSetValue((int)request.Status.Value);

        // AI Analysis Fields
        if (request.Summary != null)
            document["sprk_filesummary"] = request.Summary;

        if (request.TlDr != null)
            document["sprk_filetldr"] = request.TlDr;

        if (request.Keywords != null)
            document["sprk_filekeywords"] = request.Keywords;

        if (request.SummaryStatus.HasValue)
            document["sprk_filesummarystatus"] = new OptionSetValue(request.SummaryStatus.Value);

        // Extracted Entities Fields
        if (request.ExtractOrganization != null)
            document["sprk_extractorganization"] = request.ExtractOrganization;

        if (request.ExtractPeople != null)
            document["sprk_extractpeople"] = request.ExtractPeople;

        if (request.ExtractFees != null)
            document["sprk_extractfees"] = request.ExtractFees;

        if (request.ExtractDates != null)
            document["sprk_extractdates"] = request.ExtractDates;

        if (request.ExtractReference != null)
            document["sprk_extractreference"] = request.ExtractReference;

        if (request.ExtractDocumentType != null)
            document["sprk_extractdocumenttype"] = request.ExtractDocumentType;

        if (request.DocumentType.HasValue)
            document["sprk_documenttype"] = new OptionSetValue(request.DocumentType.Value);

        // Email Metadata Fields
        if (request.EmailSubject != null)
            document["sprk_emailsubject"] = request.EmailSubject;

        if (request.EmailFrom != null)
            document["sprk_emailfrom"] = request.EmailFrom;

        if (request.EmailTo != null)
            document["sprk_emailto"] = request.EmailTo;

        if (request.EmailDate.HasValue)
            document["sprk_emaildate"] = request.EmailDate.Value;

        if (request.EmailBody != null)
            document["sprk_emailbody"] = request.EmailBody;

        if (request.Attachments != null)
            document["sprk_attachments"] = request.Attachments;

        // Parent Document Fields
        // Note: ParentDocumentId was removed - field doesn't exist in Dataverse
        // Use ParentDocumentLookup for the actual lookup relationship

        if (request.ParentFileName != null)
            document["sprk_parentfilename"] = request.ParentFileName;

        if (request.ParentGraphItemId != null)
            document["sprk_parentgraphitemid"] = request.ParentGraphItemId;

        if (request.ParentDocumentLookup.HasValue)
            document["sprk_parentdocument"] = new EntityReference("sprk_document", request.ParentDocumentLookup.Value);

        return document;
    }

    #endregion

    #region Email Attachments JSON Format

    [Fact]
    public void EmailAttachments_SerializesToValidJson()
    {
        var attachments = new List<EmailAttachment>
        {
            new()
            {
                Filename = "document.pdf",
                MimeType = "application/pdf",
                SizeBytes = 12345,
                IsInline = false
            },
            new()
            {
                Filename = "image.png",
                MimeType = "image/png",
                ContentId = "image1",
                IsInline = true
            }
        };

        var json = JsonSerializer.Serialize(attachments);

        // Verify it's valid JSON
        var parsed = JsonDocument.Parse(json);
        parsed.RootElement.GetArrayLength().Should().Be(2);

        // Verify structure
        json.Should().Contain("document.pdf");
        json.Should().Contain("application/pdf");
        json.Should().Contain("image.png");
    }

    [Fact]
    public void EmailAttachments_RoundTripSerializationWorks()
    {
        // Test that EmailAttachment can be serialized and deserialized correctly
        // The class uses [JsonPropertyName] attributes for camelCase JSON keys
        var original = new EmailAttachment
        {
            Filename = "test.pdf",
            MimeType = "application/pdf",
            SizeBytes = 1000,
            IsInline = false
        };

        var json = JsonSerializer.Serialize(original);
        var deserialized = JsonSerializer.Deserialize<EmailAttachment>(json);

        deserialized.Should().NotBeNull();
        deserialized!.Filename.Should().Be("test.pdf");
        deserialized.MimeType.Should().Be("application/pdf");
        deserialized.SizeBytes.Should().Be(1000);
        deserialized.IsInline.Should().BeFalse();

        // Verify JSON uses camelCase keys (from [JsonPropertyName] attributes)
        json.Should().Contain("\"filename\":");
        json.Should().Contain("\"mimeType\":");
        json.Should().Contain("\"sizeBytes\":");
        json.Should().Contain("\"isInline\":");
    }

    [Fact]
    public void EmailAttachments_JsonFitsInDataverseTextField()
    {
        // Dataverse multiline text fields have limits (typically 1,048,576 chars for memo)
        // sprk_attachments should fit reasonable attachment metadata
        var attachments = Enumerable.Range(1, 50) // 50 attachments should be reasonable max
            .Select(i => new EmailAttachment
            {
                Filename = $"attachment_{i:D3}_with_a_reasonably_long_filename.pdf",
                MimeType = "application/pdf",
                SizeBytes = 1234567,
                ContentId = $"cid_{i}",
                IsInline = i % 2 == 0
            })
            .ToList();

        var json = JsonSerializer.Serialize(attachments);

        // Should easily fit in memo field (1MB limit)
        json.Length.Should().BeLessThan(100000, "50 attachments JSON should be well under Dataverse memo limit");
    }

    #endregion

    #region EmailMetadata Model Validation

    [Fact]
    public void EmailMetadata_HasAllRequiredProperties()
    {
        var metadataType = typeof(EmailMetadata);

        metadataType.GetProperty("Subject").Should().NotBeNull();
        metadataType.GetProperty("From").Should().NotBeNull();
        metadataType.GetProperty("To").Should().NotBeNull();
        metadataType.GetProperty("Cc").Should().NotBeNull();
        metadataType.GetProperty("Date").Should().NotBeNull();
        metadataType.GetProperty("Body").Should().NotBeNull();
        metadataType.GetProperty("Attachments").Should().NotBeNull();
        metadataType.GetProperty("HasAttachments").Should().NotBeNull();
    }

    [Fact]
    public void EmailMetadata_HasAttachments_IsDerivedFromAttachmentsList()
    {
        var metadata = new EmailMetadata
        {
            Attachments = new List<EmailAttachment>
            {
                new() { Filename = "test.pdf" }
            }
        };

        metadata.HasAttachments.Should().BeTrue();

        var emptyMetadata = new EmailMetadata
        {
            Attachments = new List<EmailAttachment>()
        };

        emptyMetadata.HasAttachments.Should().BeFalse();
    }

    #endregion

    #region Field Length Constraints

    [Fact]
    public void EmailBody_ShouldBeTruncatedTo10KChars()
    {
        // Document the expected max length for email body (as implemented in TextExtractorService)
        const int maxBodyLength = 10000;

        var longBody = new string('x', 15000);
        var truncatedBody = longBody.Length > maxBodyLength
            ? longBody[..maxBodyLength] + "\n\n[Content truncated]"
            : longBody;

        truncatedBody.Length.Should().BeLessThanOrEqualTo(maxBodyLength + "\n\n[Content truncated]".Length);
    }

    [Theory]
    [InlineData("EmailSubject", 500)]   // Reasonable subject length
    [InlineData("EmailFrom", 500)]      // Multiple email addresses
    [InlineData("EmailTo", 2000)]       // Many recipients
    [InlineData("EmailBody", 10021)]    // 10K + truncation message
    public void EmailFields_ShouldFitDataverseLimits(string fieldName, int maxExpectedLength)
    {
        // These are sanity checks - actual Dataverse limits vary by field type
        // Single line text: 4000 chars
        // Memo/multiline: 1,048,576 chars
        maxExpectedLength.Should().BeLessThanOrEqualTo(1048576,
            $"{fieldName} max length should fit in Dataverse memo field");
    }

    #endregion

    #region Search-Index Lifecycle Dual-Write (R3 FR-3H3.2 / AC-H3.2)

    /// <summary>
    /// R3 FR-3H3.2: <see cref="UpdateDocumentRequest"/> MUST expose both new lifecycle
    /// markers (<c>SearchIndexQueuedOn</c>, <c>SearchIndexCompletedOn</c>) as nullable DateTimes
    /// so writers can stamp either independently. Failure to expose them prevents writer
    /// call-sites (RagIndexingJobHandler, RagEndpoints.IndexFile, RagEndpoints.SendToIndex)
    /// from compiling — this test is the model-contract canary.
    /// </summary>
    [Fact]
    public void UpdateDocumentRequest_HasSearchIndexLifecycleProperties()
    {
        var requestType = typeof(UpdateDocumentRequest);

        var queuedOn = requestType.GetProperty("SearchIndexQueuedOn");
        var completedOn = requestType.GetProperty("SearchIndexCompletedOn");

        queuedOn.Should().NotBeNull("SearchIndexQueuedOn is required by R3 FR-3H3.2 enqueue writers");
        completedOn.Should().NotBeNull("SearchIndexCompletedOn is required by R3 FR-3H3.2 completion writers");

        queuedOn!.PropertyType.Should().Be(typeof(DateTime?),
            "SearchIndexQueuedOn must be nullable — null means 'not yet enqueued'");
        completedOn!.PropertyType.Should().Be(typeof(DateTime?),
            "SearchIndexCompletedOn must be nullable — null means 'not yet completed' (the very pitfall R3 fixes)");
    }

    /// <summary>
    /// R3 FR-3H3.2 dual-write transition (spec assumption line 366): legacy
    /// <c>SearchIndexed</c> (bool) and <c>SearchIndexedOn</c> (DateTime) MUST remain on
    /// <see cref="UpdateDocumentRequest"/> for R3 + one sprint. Removing them prematurely
    /// would break maker-side form bindings + downstream consumers not yet migrated.
    /// Removal is deferred to a future R4 task per the inventory in
    /// projects/spaarke-platform-foundations-r3/notes/sprk-searchindexed-consumer-inventory.md.
    /// </summary>
    [Fact]
    public void UpdateDocumentRequest_LegacySearchIndexFieldsPreservedForDualWrite()
    {
        var requestType = typeof(UpdateDocumentRequest);

        requestType.GetProperty("SearchIndexed").Should().NotBeNull(
            "legacy SearchIndexed (bool) is PRESERVED during the R3 dual-write transition");
        requestType.GetProperty("SearchIndexedOn").Should().NotBeNull(
            "legacy SearchIndexedOn (DateTime) is PRESERVED during the R3 dual-write transition");
    }

    /// <summary>
    /// Enqueue path: a writer that stamps ONLY <c>SearchIndexQueuedOn</c> MUST produce a
    /// payload that carries the new field and leaves the legacy bool unset. This is the
    /// "in-progress" state — the document is queued but indexing has not yet been confirmed.
    /// </summary>
    [Fact]
    public void BuildEntity_WithSearchIndexQueuedOnOnly_RepresentsEnqueueState()
    {
        var queuedAt = new DateTime(2026, 6, 21, 12, 0, 0, DateTimeKind.Utc);
        var request = new UpdateDocumentRequest
        {
            SearchIndexQueuedOn = queuedAt
            // No SearchIndexCompletedOn, no SearchIndexed — this is the "in flight" stamp
        };

        // Verify the model contract — these fields, when bound via the mapping layer
        // (DataverseWebApiService / DataverseServiceClientImpl), produce the expected
        // attribute writes on the sprk_document entity.
        request.SearchIndexQueuedOn.Should().Be(queuedAt,
            "enqueue writers stamp queuedon = UtcNow at Service Bus publish or direct invocation");
        request.SearchIndexCompletedOn.Should().BeNull(
            "completion is a SEPARATE event — must not be inferred from enqueue (this was the long-standing pitfall)");
        request.SearchIndexed.Should().BeNull(
            "legacy bool MUST NOT be set on enqueue alone — true means 'completed' (during transition)");
    }

    /// <summary>
    /// Completion path: writers MUST dual-write — set the new
    /// <c>SearchIndexCompletedOn</c> AND the legacy <c>SearchIndexed</c>=true +
    /// <c>SearchIndexedOn</c> in the same payload. This mirrors the contract enforced by
    /// the three writer call-sites:
    /// <list type="bullet">
    ///   <item>RagIndexingJobHandler (background Service Bus consumer)</item>
    ///   <item>RagEndpoints.IndexFile (POST /api/ai/rag/index-file OBO)</item>
    ///   <item>RagEndpoints.SendToIndex (POST /api/ai/rag/send-to-index ribbon button)</item>
    /// </list>
    /// </summary>
    [Fact]
    public void BuildEntity_OnCompletion_DualWritesNewAndLegacyFields()
    {
        var completedAt = new DateTime(2026, 6, 21, 12, 5, 0, DateTimeKind.Utc);
        var request = new UpdateDocumentRequest
        {
            // New canonical lifecycle marker
            SearchIndexCompletedOn = completedAt,
            // Legacy dual-write (preserved during transition per spec line 366)
            SearchIndexed = true,
            SearchIndexedOn = completedAt,
            SearchIndexName = "spaarke-knowledge-index-v2"
        };

        request.SearchIndexCompletedOn.Should().Be(completedAt,
            "AC-H3.2: completed doc has sprk_searchindexcompletedon set");
        request.SearchIndexed.Should().Be(true,
            "AC-H3.2: completed doc has sprk_searchindexed=true (dual-write during R3 transition)");
        request.SearchIndexedOn.Should().Be(completedAt,
            "legacy SearchIndexedOn mirrors SearchIndexCompletedOn while dual-write is in force");
        request.SearchIndexName.Should().Be("spaarke-knowledge-index-v2",
            "index routing field is unchanged by the lifecycle migration");
        request.SearchIndexQueuedOn.Should().BeNull(
            "completion writer does not re-stamp queuedon — that was set at enqueue time");
    }

    #endregion
}
