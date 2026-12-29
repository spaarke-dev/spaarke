extern alias OnboardingJobHost;

using System.Reflection;
using System.Text.RegularExpressions;
using Microsoft.Crm.Sdk.Messages;
using Microsoft.Xrm.Sdk;
using Microsoft.Xrm.Sdk.Messages;
using Spaarke.Dataverse;
using Spaarke.Dataverse.Onboarding;
using Xunit;
using JobStagingPaths = OnboardingJobHost::Sprk.Onboarding.Job.Staging.StagingPaths;

namespace Spaarke.ArchTests;

/// <summary>
/// spaarke-data-onboarding-r1 task 021 (uac-r2, 2026-12-25): the code of the onboarding job (<c>src/server/services/Sprk.Onboarding.Job</c>)
/// calls no delete, no share and no assign of a Dataverse row outside the agreed owner route.
/// </summary>
/// <remarks>
/// <para><b>Signal.</b> The compiled job (<see cref="IlCallScan"/>): every method it references whose name starts with a barred verb
/// (<see cref="BarredMethod"/>), every request type of those messages it builds, every message name it loads as a string, and every
/// string that names <c>ownerid</c> (writing the owner is an assign). Deletes of files and of staged blobs are not Dataverse rows and
/// are left out by the namespace of the method's type.</para>
/// <para><b>Known limits.</b> The job's own assembly only: what a shared library method does when the job calls it is that library's. A
/// message or column name built at run time is not seen. Enforced by: this guard (ArchTests in CI and the Stop hook).</para>
/// </remarks>
public class OnboardingJobMessageGuardTests
{
    /// <summary>
    /// The members ("Type.Method") of the agreed owner route in the job, which may assign. A member is added with the code that uac-r2 agreed
    /// to; it allows an assign only, never a delete or a share. The two here (task 034 slice 8b) name the owner on a row that the record rules
    /// judge and that is never sent: one sets it, one compares the column of a refusal. The job has no route that writes an owner yet.
    /// </summary>
    private static readonly string[] OwnerRoute = ["InvariantCheck.BindOwnerToJudge", "InvariantCheck.IsOwnerUndecided"];

    private static readonly Regex BarredMethod = new(
        "^(?:(?<assign>Assign|Reassign)|Delete|BulkDelete|Share(?!d)|Unshare|GrantAccess|ModifyAccess|RevokeAccess)", RegexOptions.CultureInvariant);

    private static readonly Regex BarredRequest = new(
        "^(?:(?<assign>Assign|Reassign)|Delete|BulkDelete|GrantAccess|ModifyAccess|RevokeAccess)[A-Za-z]*Request$", RegexOptions.CultureInvariant);

    private static readonly Regex BarredString = new(
        @"^(?:Microsoft\.Dynamics\.CRM\.)?(?:(?<assign>Assign)|Delete|DeleteMultiple|BulkDelete|GrantAccess|ModifyAccess|RevokeAccess)$|(?<assign>(?<![A-Za-z_{])ownerid(?![A-Za-z]))",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    /// <summary>Types whose deletes are of files or staged blobs.</summary>
    private static bool IsFileStore(Type? type) =>
        type?.Namespace is { } ns && (ns.StartsWith("System.IO", StringComparison.Ordinal) || ns.StartsWith("Azure.Storage", StringComparison.Ordinal));

    /// <summary>The findings in the compiled bodies of <paramref name="types"/>; those of <paramref name="ownerRoute"/> may assign.</summary>
    internal static List<string> Findings(IReadOnlyCollection<Type> types, IReadOnlyCollection<string> ownerRoute)
    {
        var findings = new List<string>();
        void Judge(Type caller, MethodBase method, Match match, string what)
        {
            var member = $"{IlCallScan.Outermost(caller).Name}.{IlCallScan.SourceMethodName(caller, method)}";
            if (match.Success && !(match.Groups["assign"].Success && ownerRoute.Contains(member)))
            {
                findings.Add($"{member}: {what}");
            }
        }

        foreach (var (caller, method, target) in IlCallScan.MethodReferences(types))
        {
            var type = target.DeclaringType;
            if (target.IsConstructor)
            {
                Judge(caller, method, BarredRequest.Match(type?.Name ?? string.Empty), $"builds {type?.Name}");
            }
            else if (!IsFileStore(type) && type?.Assembly != caller.Assembly)
            {
                // A method of the job's own is judged by what its body does, not by its name.
                var name = target.Name.StartsWith("get_", StringComparison.Ordinal) && type == typeof(HttpMethod) ? target.Name["get_".Length..] : target.Name;
                Judge(caller, method, BarredMethod.Match(name), $"calls {type?.Name}.{target.Name}");
            }
        }

        foreach (var (caller, method, value) in IlCallScan.StringLoads(types))
        {
            Judge(caller, method, BarredString.Match(value), $"names \"{value}\"");
        }

        return findings;
    }

    [Fact(DisplayName = "Task 021: the onboarding job deletes, shares and assigns nothing outside the agreed owner route")]
    public void TheJob_DeletesSharesAndAssignsNothing()
    {
        var types = typeof(JobStagingPaths).Assembly.GetTypes();
        Assert.Contains(IlCallScan.MethodReferences(types), r => r.Target.DeclaringType == typeof(ImportBatchSignalFacts)); // the scan reads the bodies

        var findings = Findings(types, OwnerRoute);

        Assert.True(findings.Count == 0,
            "The onboarding job calls no delete, no share and no assign outside the agreed owner route (uac-r2, 2026-12-25):\n" + string.Join("\n", findings));
    }

    [Fact(DisplayName = "Task 021: every member of the owner route is a method of the job")]
    public void TheOwnerRoute_NamesMethodsOfTheJob()
    {
        var members = typeof(JobStagingPaths).Assembly.GetTypes()
            .SelectMany(t => IlCallScan.DeclaredBodies(t).Select(m => $"{t.Name}.{m.Name}")).ToHashSet(StringComparer.Ordinal);

        Assert.Empty(OwnerRoute.Where(member => !members.Contains(member)));
    }

    [Theory(DisplayName = "Task 021 guard control (must fire): a delete, a share and an assign, by each spelling")]
    [InlineData(typeof(DeletesThroughTheSeam))]
    [InlineData(typeof(DeletesInALambda))]
    [InlineData(typeof(SendsADeleteRequest))]
    [InlineData(typeof(SendsADeleteByName))]
    [InlineData(typeof(SendsAnHttpDelete))]
    [InlineData(typeof(UsesTheHttpVerb))]
    [InlineData(typeof(Shares))]
    [InlineData(typeof(ModifiesAShare))]
    [InlineData(typeof(RevokesByName))]
    [InlineData(typeof(Assigns))]
    [InlineData(typeof(WritesTheOwner))]
    [InlineData(typeof(BindsTheOwner))]
    public void Control_ABarredCall_IsFound(Type job) => Assert.NotEmpty(Findings([.. IlCallScan.WithNested(job)], []));

    [Fact(DisplayName = "Task 021 guard control: the owner route may assign, and may not delete or share")]
    public void Control_TheOwnerRoute_AssignsOnly()
    {
        static string[] Route(Type job) => [$"{nameof(OnboardingJobMessageGuardTests)}.{job.Name}.Run"];

        Assert.Empty(Findings([typeof(Assigns)], Route(typeof(Assigns))));
        Assert.Empty(Findings([typeof(WritesTheOwner)], Route(typeof(WritesTheOwner))));
        Assert.NotEmpty(Findings([typeof(Assigns)], Route(typeof(WritesTheOwner))));
        Assert.NotEmpty(Findings([typeof(Shares)], Route(typeof(Shares))));
        Assert.NotEmpty(Findings([typeof(SendsADeleteRequest)], Route(typeof(SendsADeleteRequest))));
    }

    [Theory(DisplayName = "Task 021 guard control (must not fire): a create, an update, a read of the owner, a file delete and a log text")]
    [InlineData(typeof(CreatesAndUpdates))]
    [InlineData(typeof(DeletesAFile))]
    [InlineData(typeof(LogsAnOwner))]
    public void Control_OtherCalls_AreNotFound(Type job) => Assert.Empty(Findings([.. IlCallScan.WithNested(job)], []));

    // The samples are compiled, never run.
    private static class DeletesThroughTheSeam { internal static async Task Run(IGenericEntityService rows, Guid id) => await rows.DeleteAsync("sprk_matter", id); }

    private static class DeletesInALambda { internal static Func<Guid, Task> Run(IGenericEntityService rows) => id => rows.DeleteAsync("sprk_matter", id); }

    private static class SendsADeleteRequest { internal static OrganizationRequest Run(EntityReference row) => new DeleteRequest { Target = row }; }

    private static class SendsADeleteByName { internal static OrganizationRequest Run() => new("Delete"); }

    private static class SendsAnHttpDelete { internal static Task Run(HttpClient http) => http.DeleteAsync(new Uri("https://example.test/")); }

    private static class UsesTheHttpVerb { internal static HttpRequestMessage Run() => new(HttpMethod.Delete, "https://example.test/"); }

    private static class Shares { internal static OrganizationRequest Run(EntityReference row) => new GrantAccessRequest { Target = row }; }

    private static class ModifiesAShare { internal static OrganizationRequest Run(EntityReference row) => new ModifyAccessRequest { Target = row }; }

    private static class RevokesByName { internal static string Run() => "Microsoft.Dynamics.CRM.RevokeAccess"; }

    private static class Assigns { internal static OrganizationRequest Run(EntityReference row, EntityReference owner) => new AssignRequest { Target = row, Assignee = owner }; }

    private static class WritesTheOwner { internal static void Run(Entity row, EntityReference owner) => row[ImportBatchStore.OwnerColumn] = owner; }

    private static class BindsTheOwner { internal static string Run(Guid team) => $"{{\"ownerid@odata.bind\":\"/teams({team})\"}}"; }

    private static class CreatesAndUpdates
    {
        internal static async Task Run(IGenericEntityService rows, Entity row)
        {
            var id = await rows.CreateAsync(row);
            await rows.UpdateAsync(row.LogicalName, id, new Dictionary<string, object> { ["sprk_name"] = "x", ["sprk_deletedon"] = "Deleted" });
            _ = await rows.RetrieveAsync(row.LogicalName, id, ["_ownerid_value"]);
        }
    }

    private static class DeletesAFile { internal static void Run(string path) => File.Delete(path); }

    private static class LogsAnOwner { internal static string Run() => "Row {RowId} keeps {OwnerId}"; }
}
