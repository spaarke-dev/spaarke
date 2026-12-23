using System.Reflection;
using System.Text.RegularExpressions;
using Spaarke.Rules.Runs;
using Xunit;

namespace Spaarke.ArchTests;

/// <summary>
/// What the rules job may reach (spaarke-rules-engine-r1 piece 414b, D-DK-19). It will read restricted rights, so its identity gets exactly the
/// roles below, and its results are deleted on the owner's dates.
/// </summary>
public sealed class RulesJobAccessTests
{
    private const string Receiver = "serviceBusDataReceiverRoleId";
    private const string Sender = "serviceBusDataSenderRoleId";

    [Fact(DisplayName = "414b: the rules job references neither the BFF nor a Dataverse library (ADR-052)")]
    public void TheJobReferencesNoBffAndNoDataverse()
    {
        var references = Assembly.Load("Sprk.Rules.Job").GetReferencedAssemblies().Select(a => a.Name!).ToList();

        Assert.Contains("Spaarke.Rules", references);
        Assert.DoesNotContain(references, n => n == "Sprk.Bff.Api" || n.Contains("Dataverse", StringComparison.Ordinal));
    }

    [Fact(DisplayName = "414b: the job's identity receives requests and sends completions, and has no other Service Bus role")]
    public void TheJobIdentityHasExactlyTwoServiceBusRoles() =>
        Assert.Equal(
            [("completionQueue", Sender), ("requestQueue", Receiver)],
            Grants(Module("rules-job.bicep"), "identityPrincipalId"));

    [Fact(DisplayName = "414b: the grant reader sees an extra role (control)")]
    public void TheGrantReaderSeesAnExtraRole() =>
        Assert.Equal(
            [("requestQueue", Sender)],
            Grants(
                """
                resource extra 'Microsoft.Authorization/roleAssignments@2022-04-01' = {
                  scope: requestQueue
                  name: guid(requestQueue.id, identityPrincipalId, serviceBusDataSenderRoleId)
                  properties: {
                    roleDefinitionId: subscriptionResourceId('Microsoft.Authorization/roleDefinitions', serviceBusDataSenderRoleId)
                    principalId: identityPrincipalId
                  }
                }
                """,
                "identityPrincipalId"));

    [Fact(DisplayName = "414b: runs are deleted 30 and 90 days after creation, soft delete included, in the folders the contract uses")]
    public void RunsAreDeletedOnTheOwnersDates()
    {
        var storage = Module("rules-run-storage.bicep");

        Assert.Contains("param previewRetentionDays int = 30", storage);
        Assert.Contains("param docketRetentionDays int = 90", storage);
        Assert.Contains("{ name: 'previews', days: previewRetentionDays - softDeleteDays }", storage);
        Assert.Contains("{ name: 'dockets', days: docketRetentionDays - softDeleteDays }", storage);
        Assert.Equal("previews", RulesRunContract.FolderOf(RulesRunContract.NoopKind));

        // The one place the stamp sets the days: no override of the owner's numbers.
        var stamp = File.ReadAllText(Path.Combine(SourceScan.RepoRoot, "infrastructure", "bicep", "customer.bicep"));
        Assert.DoesNotContain("previewRetentionDays", stamp);
        Assert.DoesNotContain("docketRetentionDays", stamp);
    }

    private static string Module(string name) =>
        File.ReadAllText(Path.Combine(SourceScan.RepoRoot, "infrastructure", "bicep", "modules", name)).ReplaceLineEndings("\n");

    /// <summary>(scope, role) of every role assignment to a principal, sorted.</summary>
    private static List<(string Scope, string Role)> Grants(string bicep, string principal) =>
        Regex.Matches(bicep.ReplaceLineEndings("\n"), @"^resource \w+ 'Microsoft\.Authorization/roleAssignments@[^\n]*\n(?<body>.*?)^\}", RegexOptions.Multiline | RegexOptions.Singleline)
            .Select(m => m.Groups["body"].Value)
            .Where(body => Regex.IsMatch(body, $@"^\s*principalId: {principal}\s*$", RegexOptions.Multiline))
            .Select(body => (
                Regex.Match(body, @"^\s*scope: (\w+)", RegexOptions.Multiline).Groups[1].Value,
                Regex.Match(body, @"roleDefinitions', (\w+)\)").Groups[1].Value))
            .Order()
            .ToList();
}
