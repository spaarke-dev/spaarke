using System.Text.Json;
using Spaarke.Dataverse.Onboarding;
using Xunit;

namespace Sprk.Bff.Api.Tests.TestInfrastructure;

/// <summary>
/// spaarke-data-onboarding-r1 task 049 (uac-r2 DEF-45): every column of <see cref="ImportBatchSecuredColumns"/>, with a value of its own
/// kind, for the tests that send each one through the generic create, the generic update and a field mapping. The cases come from the
/// production list, so a column added there is tested at once; a column with no value here fails its test.
/// </summary>
internal static class ImportBatchSecuredColumnCases
{
    public const string Table = ImportBatchStore.EntityName;

    private static readonly Guid Target = Guid.Parse("00490000-0000-4000-8000-0000000000e1");

    public static TheoryData<string> All()
    {
        var data = new TheoryData<string>();
        foreach (var column in ImportBatchSecuredColumns.All) data.Add(column);
        return data;
    }

    /// <summary>The column's lookup target, or null when it is not a lookup.</summary>
    public static (string Table, string Set, Guid Id)? LookupOf(string column) => column switch
    {
        ImportBatchStore.ApprovalColumn => ("sprk_decisionrecord", "sprk_decisionrecords", Target),
        ImportBatchStore.LoadedByColumn or ImportBatchStore.FallbackTeamByColumn => ("systemuser", "systemusers", Target),
        ImportBatchStore.FallbackTeamColumn or ImportBatchStore.ApprovedFallbackTeamColumn => ("team", "teams", Target),
        _ => null,
    };

    /// <summary>A stored-form value of a column that is not a lookup.</summary>
    public static object ValueOf(string column) => column switch
    {
        ImportBatchStore.StatusColumn => (int)ImportBatchStatus.Approved,
        ImportBatchStore.MappingVersionColumn or ImportBatchStore.ApprovedMappingVersionColumn => 3,
        ImportBatchStore.ReportHashColumn or ImportBatchStore.ApprovedReportHashColumn or ImportBatchStore.TriggerPolicyHashColumn => new string('a', 64),
        ImportBatchStore.TriggerPolicyColumn or ImportBatchStore.TriggerPolicyRequestColumn => "{}",
        ImportBatchStore.StatusChangedOnColumn => "2026-12-09T08:00:00Z",
        _ => throw new ArgumentOutOfRangeException(nameof(column), column, "Give the new column a value here."),
    };

    /// <summary>The column as a Web API body names it.</summary>
    public static (string Key, object Value) WebApiProperty(string column) =>
        LookupOf(column) is { } lookup ? ($"{column}@odata.bind", $"/{lookup.Set}({lookup.Id:D})") : (column, ValueOf(column));

    /// <summary>The column as a chat tool's item names it.</summary>
    public static (string Column, JsonElement Value) ChatItem(string column) =>
        (column, LookupOf(column) is { } lookup
            ? JsonSerializer.SerializeToElement(new { relatedTable = lookup.Table, recordId = lookup.Id })
            : JsonSerializer.SerializeToElement(ValueOf(column)));
}
